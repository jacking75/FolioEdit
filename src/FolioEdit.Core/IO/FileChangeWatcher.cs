namespace FolioEdit.Core.IO;

/// <summary>
/// Event-based change detection without UI: one FileSystemWatcher per folder that contains a
/// watched file (no polling). Events for watched files are coalesced with a one-shot timer and
/// raised on a thread-pool thread; the host marshals them to its own thread.
/// </summary>
public sealed class FileChangeWatcher : IDisposable
{
    private readonly int _coalesceMs;
    private readonly DirectoryWatchSet _set = new();
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<object, string> _registered = [];
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private readonly Timer _timer;
    private bool _armed;
    private bool _overflow;
    private bool _disposed;

    /// <summary>Changed file paths, or null after a watcher overflow/error (check everything).</summary>
    public event Action<IReadOnlyCollection<string>?>? Changed;

    public FileChangeWatcher(int coalesceMs = 300)
    {
        _coalesceMs = coalesceMs;
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public int WatcherCount { get { lock (_gate) return _watchers.Count; } }

    /// <summary>Sets the file watched for <paramref name="owner"/> (null stops watching it).</summary>
    public void Watch(object owner, string? path)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _registered.TryGetValue(owner, out string? have);
            if (string.Equals(path, have, StringComparison.OrdinalIgnoreCase)) return;
            if (have is not null)
            {
                _registered.Remove(owner);
                if (!IsRegistered(have) && _set.Remove(have) is { } dir && _watchers.Remove(dir, out var w)) w.Dispose();
            }
            if (path is not null)
            {
                bool shared = IsRegistered(path);
                _registered[owner] = path;
                if (!shared && _set.Add(path) is { } dir) StartWatcher(dir);
            }
        }
    }

    private bool IsRegistered(string path)
    {
        foreach (var p in _registered.Values)
            if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void StartWatcher(string dir)
    {
        try
        {
            var w = new FileSystemWatcher(dir)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            w.Changed += OnEvent;
            w.Created += OnEvent;
            w.Deleted += OnEvent;
            w.Renamed += (_, e) => { Queue(e.OldFullPath); Queue(e.FullPath); };
            w.Error += (_, _) => { lock (_gate) { _overflow = true; ArmLocked(); } };
            w.EnableRaisingEvents = true;
            _watchers[dir] = w;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Unwatchable folder (network share without notifications, removed drive): activation re-checks still apply.
        }
    }

    private void OnEvent(object? sender, FileSystemEventArgs e) => Queue(e.FullPath);

    private void Queue(string path)
    {
        lock (_gate)
        {
            if (_disposed || !_set.Contains(path)) return;
            _pending.Add(path);
            ArmLocked();
        }
    }

    private void ArmLocked()
    {
        if (_armed || _disposed) return;
        _armed = true;
        _timer.Change(_coalesceMs, Timeout.Infinite);
    }

    private void Flush()
    {
        string[] paths;
        bool overflow;
        lock (_gate)
        {
            _armed = false;
            if (_disposed) return;
            paths = [.. _pending];
            _pending.Clear();
            overflow = _overflow;
            _overflow = false;
        }
        Changed?.Invoke(overflow ? null : paths);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
        }
        _timer.Dispose();
    }
}
