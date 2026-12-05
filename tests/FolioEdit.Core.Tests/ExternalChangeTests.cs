using FolioEdit.Core.IO;
using FolioEdit.Core.Text;

namespace FolioEdit.Core.Tests;

/// <summary>Real files in a temp folder: watcher event → coalesced notification → status → decision (no UI).</summary>
public class ExternalChangeTests
{
    private static FileStamp StampOf(string path)
    {
        var p = FileStamp.Probe(path)!.Value;
        return new FileStamp(p.Length, p.LastWriteUtcTicks, SourceChange.HashFile(path));
    }

    private static async Task<IReadOnlyCollection<string>?> NextChange(FileChangeWatcher w, Action act, int timeoutMs = 5000)
    {
        var tcs = new TaskCompletionSource<IReadOnlyCollection<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(IReadOnlyCollection<string>? p) => tcs.TrySetResult(p);
        w.Changed += Handler;
        try
        {
            act();
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            return done == tcs.Task ? tcs.Task.Result : throw new TimeoutException("no change notification");
        }
        finally { w.Changed -= Handler; }
    }

    [Fact]
    public async Task Clean_document_changed_externally_is_reloaded()
    {
        using var dir = new TempDir();
        string f = dir.File("a.txt");
        File.WriteAllText(f, "one");
        var saved = StampOf(f);
        using var w = new FileChangeWatcher(100);
        var owner = new object();
        w.Watch(owner, f);
        Assert.Equal(1, w.WatcherCount);

        var paths = await NextChange(w, () => File.WriteAllText(f, "two, longer"));
        Assert.NotNull(paths);
        Assert.Contains(paths!, p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase));
        var status = await ExternalChangePolicy.CheckSettledAsync(f, saved);
        Assert.Equal(SourceStatus.Changed, status);
        Assert.Equal(ExternalAction.Reload, ExternalChangePolicy.Decide(status, edited: false, sourceMissing: false));
        Assert.Equal(ExternalAction.Ask, ExternalChangePolicy.Decide(status, edited: true, sourceMissing: false));
    }

    [Fact]
    public async Task Atomic_replace_is_a_change_not_a_deletion()
    {
        using var dir = new TempDir();
        string f = dir.File("b.md");
        File.WriteAllText(f, "original");
        var saved = StampOf(f);
        using var w = new FileChangeWatcher(100);
        w.Watch(this, f);

        var paths = await NextChange(w, () =>
        {
            string tmp = dir.File("b.md.tmp");
            File.WriteAllText(tmp, "replaced content");
            File.Delete(f);
            // The "other editor" renames its temp file a little later than our check would run.
            _ = Task.Run(async () => { await Task.Delay(250); File.Move(tmp, f); });
        });
        Assert.NotNull(paths);
        var status = await ExternalChangePolicy.CheckSettledAsync(f, saved);
        Assert.Equal(SourceStatus.Changed, status);
        // A clean document must not turn into an unsaved ("●") one.
        Assert.Equal(ExternalAction.Reload, ExternalChangePolicy.Decide(status, edited: false, sourceMissing: false));
    }

    [Fact]
    public async Task Deleted_file_is_kept_as_unsaved_after_grace()
    {
        using var dir = new TempDir();
        string f = dir.File("c.txt");
        File.WriteAllText(f, "x");
        var saved = StampOf(f);
        using var w = new FileChangeWatcher(100);
        w.Watch(this, f);
        await NextChange(w, () => File.Delete(f));
        var status = await ExternalChangePolicy.CheckSettledAsync(f, saved, graceMs: 200);
        Assert.Equal(SourceStatus.Missing, status);
        Assert.Equal(ExternalAction.KeepAsUnsaved, ExternalChangePolicy.Decide(status, false, false));
        // Already reported missing: nothing more to do until it comes back.
        Assert.Equal(ExternalAction.None, ExternalChangePolicy.Decide(status, false, true));
        File.WriteAllText(f, "x");
        File.SetLastWriteTimeUtc(f, new DateTime(saved.LastWriteUtcTicks, DateTimeKind.Utc));
        Assert.Equal(ExternalAction.Restored, ExternalChangePolicy.Decide(SourceChange.Check(f, saved), false, true));
    }

    [Fact]
    public async Task Unwatched_sibling_and_stopped_files_are_not_reported()
    {
        using var dir = new TempDir();
        string a = dir.File("a.txt"), b = dir.File("b.txt");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");
        using var w = new FileChangeWatcher(100);
        var owner = new object();
        w.Watch(owner, a);
        var paths = await NextChange(w, () => { File.WriteAllText(b, "bb"); File.WriteAllText(a, "aa"); });
        Assert.DoesNotContain(paths!, p => p.EndsWith("b.txt", StringComparison.OrdinalIgnoreCase));

        w.Watch(owner, null);
        Assert.Equal(0, w.WatcherCount);
        await Assert.ThrowsAsync<TimeoutException>(() => NextChange(w, () => File.WriteAllText(a, "aaa"), 700));
    }

    [Fact]
    public async Task Burst_of_writes_is_coalesced()
    {
        using var dir = new TempDir();
        string f = dir.File("d.txt");
        File.WriteAllText(f, "0");
        using var w = new FileChangeWatcher(200);
        w.Watch(this, f);
        int count = 0;
        w.Changed += _ => Interlocked.Increment(ref count);
        for (int i = 0; i < 10; i++) File.WriteAllText(f, new string('x', i + 2));
        await Task.Delay(800);
        Assert.InRange(count, 1, 2);
    }

    [Fact]
    public void Own_save_is_not_an_external_change()
    {
        using var dir = new TempDir();
        string f = dir.File("e.txt");
        var stamp = AtomicFileWriter.Write(f, s => s.Write("saved"u8));
        Assert.Equal(ExternalAction.None, ExternalChangePolicy.Decide(SourceChange.Check(f, stamp), true, false));
    }
}
