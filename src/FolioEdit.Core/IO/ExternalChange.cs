using FolioEdit.Core.Text;

namespace FolioEdit.Core.IO;

public enum ExternalAction
{
    /// <summary>The file matches the loaded or saved version (including our own saves).</summary>
    None,
    /// <summary>Clean document: reload silently, keeping the view state.</summary>
    Reload,
    /// <summary>Edited document: let the user choose between the disk version and the draft.</summary>
    Ask,
    /// <summary>The file is gone: keep the text as unsaved content.</summary>
    KeepAsUnsaved,
    /// <summary>A file reported missing is back with the saved content: clear the missing flag.</summary>
    Restored,
}

public static class ExternalChangePolicy
{
    /// <summary>How long a missing file may stay missing before it counts as deleted (atomic saves delete then rename).</summary>
    public const int MissingGraceMs = 700;

    public static ExternalAction Decide(SourceStatus status, bool dirty) => status switch
    {
        SourceStatus.Unchanged => ExternalAction.None,
        SourceStatus.Missing => ExternalAction.KeepAsUnsaved,
        _ => dirty ? ExternalAction.Ask : ExternalAction.Reload,
    };

    /// <summary>
    /// Full decision. <paramref name="edited"/> means the user's own unsaved edits (not the
    /// "source missing" flag itself); <paramref name="sourceMissing"/> means the file was already
    /// reported gone.
    /// </summary>
    public static ExternalAction Decide(SourceStatus status, bool edited, bool sourceMissing)
    {
        if (sourceMissing)
        {
            return status switch
            {
                SourceStatus.Missing => ExternalAction.None,
                SourceStatus.Unchanged => ExternalAction.Restored,
                _ => edited ? ExternalAction.Ask : ExternalAction.Reload,
            };
        }
        return Decide(status, edited);
    }

    /// <summary>
    /// Checks the file, giving a "missing" result a short grace period: editors that save by
    /// writing a temp file and renaming it over the original make the file vanish briefly.
    /// </summary>
    public static async Task<SourceStatus> CheckSettledAsync(string path, FileStamp saved, int graceMs = MissingGraceMs, CancellationToken ct = default)
    {
        var status = SourceChange.Check(path, saved);
        int waited = 0;
        const int step = 100;
        while (status == SourceStatus.Missing && waited < graceMs)
        {
            await Task.Delay(step, ct).ConfigureAwait(false);
            waited += step;
            status = SourceChange.Check(path, saved);
        }
        return status;
    }
}

/// <summary>
/// Reference-counts watched directories so one watcher serves every open file in a folder.
/// Add/Remove return the directory whose watcher must be created/disposed, or null.
/// </summary>
public sealed class DirectoryWatchSet
{
    private readonly Dictionary<string, int> _dirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);

    public int DirectoryCount => _dirs.Count;

    public bool Contains(string filePath) => _files.ContainsKey(filePath);

    public string? Add(string filePath)
    {
        if (_files.ContainsKey(filePath)) return null;
        string? dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir)) return null;
        _files[filePath] = dir;
        _dirs.TryGetValue(dir, out int n);
        _dirs[dir] = n + 1;
        return n == 0 ? dir : null;
    }

    public string? Remove(string filePath)
    {
        if (!_files.Remove(filePath, out string? dir)) return null;
        int n = _dirs[dir] - 1;
        if (n > 0)
        {
            _dirs[dir] = n;
            return null;
        }
        _dirs.Remove(dir);
        return dir;
    }
}
