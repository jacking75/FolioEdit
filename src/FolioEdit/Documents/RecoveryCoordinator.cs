using FolioEdit.Core.Recovery;
using FolioEdit.Core.Session;

namespace FolioEdit.Documents;

internal enum RecoveryHealth
{
    Ok,
    Failed,
    Disabled,
}

/// <summary>
/// Collects editor deltas and turns them into checkpoints. A one-shot timer is armed by the first
/// change (so a checkpoint follows within ~2 s); nothing runs while the user is idle. Snapshots are
/// taken on the UI thread, disk writes happen on a serialized background chain.
/// </summary>
internal sealed class RecoveryCoordinator : IDisposable
{
    private const int CheckpointDelayMs = 2000;
    private const int RetryDelayMs = 10000;
    private const int MaxPendingBytes = 4 * 1024 * 1024;
    private const long MinCompactionBytes = 1024 * 1024;

    private readonly DocumentManager _docs;
    private readonly RecoveryStore? _store;
    private readonly Func<SessionState> _buildSession;
    private readonly Control _ui;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Lock _gate = new();
    private Task _tail = Task.CompletedTask;
    private bool _sessionDirty;
    private bool _viewDirty;

    public RecoveryHealth Health { get; private set; }
    public event Action? HealthChanged;

    public RecoveryCoordinator(DocumentManager docs, RecoveryStore? store, Func<SessionState> buildSession, Control ui)
    {
        _docs = docs;
        _store = store;
        _buildSession = buildSession;
        _ui = ui;
        Health = store is null ? RecoveryHealth.Disabled : RecoveryHealth.Ok;
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Checkpoint();
        };
    }

    public bool Enabled => _store is not null;

    public void OnModified(DocumentBuffer doc, int type, long position, long length, ReadOnlySpan<byte> text)
    {
        if (_store is null) return;
        if (doc.Mode == RecoveryMode.Incremental)
        {
            var pending = doc.Pending;
            if ((type & Editor.Sci.SC_MOD_INSERTTEXT) != 0) pending.AddInsert(position, text);
            else pending.AddDelete(position, length);
            if (pending.Length > MaxPendingBytes)
            {
                pending.Clear();
                doc.Mode = RecoveryMode.NeedsBase;
            }
        }
        doc.RecoveryDirty = true;
        Arm(CheckpointDelayMs);
    }

    public void MarkDocumentChanged(DocumentBuffer doc)
    {
        doc.RecoveryDirty = true;
        _sessionDirty = true;
        Arm(CheckpointDelayMs);
    }

    /// <summary>
    /// Active tab, focus, divider position and similar view-only changes: nothing is written for
    /// them alone; they ride along with the next content/layout checkpoint or the exit flush.
    /// </summary>
    public void MarkViewChanged() => _viewDirty = true;

    /// <summary>Tab, split or workspace structure changed: commit the session soon.</summary>
    public void MarkSessionChanged()
    {
        _sessionDirty = true;
        Arm(CheckpointDelayMs);
    }

    private void Arm(int delay)
    {
        if (_store is null || _timer.Enabled) return;
        _timer.Interval = delay;
        _timer.Start();
    }

    /// <summary>Takes a checkpoint now and queues it for writing.</summary>
    public void Checkpoint()
    {
        var batch = CreateBatch(forceSession: false);
        if (batch is null) return;
        lock (_gate)
        {
            _tail = _tail.ContinueWith(static (_, state) =>
            {
                var (self, b) = ((RecoveryCoordinator, Batch))state!;
                self.Execute(b, fromExit: false);
            }, (this, batch), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Blocks until queued writes are done.</summary>
    public void WaitIdle()
    {
        Task t;
        lock (_gate) t = _tail;
        try { t.Wait(); } catch (AggregateException) { }
    }

    /// <summary>Writes everything synchronously before exit. Returns the error when recovery data could not be stored.</summary>
    public Exception? FlushForExit()
    {
        if (_store is null) return null;
        _timer.Stop();
        WaitIdle();
        foreach (var d in _docs.Documents)
            if (d.IsDirty) d.RecoveryDirty = true;
        var batch = CreateBatch(forceSession: true);
        return batch is null ? null : Execute(batch, fromExit: true);
    }

    private sealed class Batch
    {
        public readonly List<(string Id, int Gen, NativeSnapshot Data)> Bases = [];
        public readonly List<(string Id, int Gen, long Offset, byte[] Data)> Appends = [];
        public readonly List<DocumentBuffer> Touched = [];
        public SessionState? Session;
    }

    private Batch? CreateBatch(bool forceSession)
    {
        if (_store is null) return null;
        var batch = new Batch();
        bool commit = forceSession || _sessionDirty;
        foreach (var doc in _docs.Documents)
        {
            if (!doc.RecoveryDirty) continue;
            doc.RecoveryDirty = false;
            if (!doc.IsDirty)
            {
                if (doc.Mode != RecoveryMode.None) commit = true;
                doc.Mode = RecoveryMode.None;
                if (doc.HasPending) doc.Pending.Clear();
                continue;
            }
            if (!doc.IsLoaded) continue;

            bool needsBase = doc.Mode != RecoveryMode.Incremental
                || doc.RecoveryLogLength > Math.Max(MinCompactionBytes, doc.LastBaseLength);
            if (needsBase)
            {
                int gen = ++doc.LastGeneration;
                long t0 = Diagnostics.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var snapshot = _docs.Snapshot(doc);
                if (t0 != 0) Diagnostics.Write($"snapshot_ms={System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F1} bytes={snapshot.Length}");
                batch.Bases.Add((doc.Id, gen, snapshot));
                doc.RecoveryGeneration = gen;
                doc.RecoveryLogLength = DeltaLog.HeaderLength;
                doc.LastBaseLength = snapshot.Length;
                if (doc.HasPending) doc.Pending.Clear();
                doc.Mode = RecoveryMode.Incremental;
                batch.Touched.Add(doc);
                commit = true;
            }
            else if (doc.HasPending)
            {
                byte[] records = doc.Pending.Drain();
                batch.Appends.Add((doc.Id, doc.RecoveryGeneration, doc.RecoveryLogLength, records));
                doc.RecoveryLogLength += records.Length;
                batch.Touched.Add(doc);
            }
        }
        if (_viewDirty && (batch.Bases.Count > 0 || batch.Appends.Count > 0)) commit = true;
        if (commit)
        {
            batch.Session = _buildSession();
            _sessionDirty = false;
            _viewDirty = false;
        }
        if (batch.Session is null && batch.Bases.Count == 0 && batch.Appends.Count == 0) return null;
        return batch;
    }

    private Exception? Execute(Batch batch, bool fromExit)
    {
        try
        {
            foreach (var (id, gen, data) in batch.Bases) _store!.WriteBase(id, gen, data);
            foreach (var (id, gen, offset, data) in batch.Appends) _store!.AppendLog(id, gen, offset, data);
            if (batch.Session is { } s) _store!.CommitSession(s);
            if (Health == RecoveryHealth.Failed && !fromExit) _ui.BeginInvoke(() => SetHealth(RecoveryHealth.Ok));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (fromExit)
            {
                MarkFailed(batch);
                return ex;
            }
            if (!_ui.IsDisposed) _ui.BeginInvoke(() => MarkFailed(batch));
            return ex;
        }
        finally
        {
            foreach (var (_, _, data) in batch.Bases) data.Dispose();
        }
    }

    private void MarkFailed(Batch batch)
    {
        foreach (var doc in batch.Touched)
        {
            doc.Mode = RecoveryMode.NeedsBase;
            doc.RecoveryDirty = true;
        }
        _sessionDirty = true;
        SetHealth(RecoveryHealth.Failed);
        Arm(RetryDelayMs);
    }

    private void SetHealth(RecoveryHealth h)
    {
        if (Health == h) return;
        Health = h;
        HealthChanged?.Invoke();
    }

    public void Dispose() => _timer.Dispose();
}
