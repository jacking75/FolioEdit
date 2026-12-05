using FolioEdit.Core.IO;

namespace FolioEdit.Documents;

/// <summary>
/// UI adapter over <see cref="FileChangeWatcher"/> (Core): decides which documents are watched and
/// delivers coalesced change notifications on the UI thread.
/// </summary>
internal sealed class FileWatchHub : IDisposable
{
    private readonly Control _ui;
    private readonly FileChangeWatcher _watcher = new();

    /// <summary>Changed file paths (or null after a watcher overflow: check everything). UI thread.</summary>
    public event Action<IReadOnlyCollection<string>?>? Changed;

    public int WatcherCount => _watcher.WatcherCount;

    public FileWatchHub(Control ui)
    {
        _ui = ui;
        _watcher.Changed += paths =>
        {
            if (_ui.IsDisposed || !_ui.IsHandleCreated) return;
            try { _ui.BeginInvoke(() => Changed?.Invoke(paths)); }
            catch (InvalidOperationException) { } // closing
        };
    }

    /// <summary>Starts or stops watching <paramref name="doc"/> according to its current state.</summary>
    public void Update(DocumentBuffer doc)
    {
        bool watch = !doc.IsClosed && doc.Storage == "local" && (doc.IsLoaded || doc.IsHtml);
        _watcher.Watch(doc, watch ? doc.Path : null);
    }

    public void Dispose() => _watcher.Dispose();
}
