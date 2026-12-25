using System.IO.Hashing;
using FolioEdit.Core.Text;

namespace FolioEdit.Core.IO;

public enum SourceStatus
{
    Unchanged,
    Changed,
    Missing,
}

/// <summary>Compares a file on disk with the version recorded at the last load or save.</summary>
public static class SourceChange
{
    public static FileStamp? ReadStamp(string path) => FileStamp.Probe(path) is { } info
        ? new FileStamp(info.Length, info.LastWriteUtcTicks, HashFile(path)) : null;

    public static SourceStatus Check(string path, FileStamp saved)
    {
        try
        {
            if (FileStamp.Probe(path) is not { } now) return SourceStatus.Missing;
            if (now.Length != saved.Length) return SourceStatus.Changed;
            if (now.LastWriteUtcTicks == saved.LastWriteUtcTicks) return SourceStatus.Unchanged;
            return HashFile(path) == saved.Hash ? SourceStatus.Unchanged : SourceStatus.Changed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SourceStatus.Changed;
        }
    }

    public static ulong HashFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        var hash = new XxHash3();
        hash.Append(fs);
        return hash.GetCurrentHashAsUInt64();
    }
}
