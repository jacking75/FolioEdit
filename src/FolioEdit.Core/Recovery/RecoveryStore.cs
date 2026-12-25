using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using FolioEdit.Core.Session;
using FolioEdit.Core.Text;

namespace FolioEdit.Core.Recovery;

public sealed class RecoveryLockedException(string message, Exception? inner) : IOException(message, inner);

public sealed record SessionLoadResult(SessionState? State, int Generation, int SkippedDamaged);

public sealed record RecoveredDocument(GapBuffer Content, int Generation, long ValidLogLength, bool Damaged);

/// <summary>
/// On-disk recovery data: one base copy plus an append-only change log per document generation, and
/// generational session manifests. A manifest is written only after the document data it references
/// is on disk, and is swapped in by rename. Only one process may write (lock file).
/// </summary>
public sealed class RecoveryStore : IDisposable
{
    public const int KeptGenerations = 3;
    private const string SessionPrefix = "session.";
    private const string SessionSuffix = ".json";
    private static ReadOnlySpan<byte> BaseMagic => "FEBASE01"u8;
    private const int BaseHeaderLength = 24;

    private readonly FileStream _lock;
    private readonly string _docsDir;
    private int _lastGeneration;
    private readonly List<HashSet<(string, int)>> _recentRefs = [];

    public string Directory { get; }

    /// <summary>The writer lock reserves a whole profile. Reuse the lowest free number, including after a crash.</summary>
    public static RecoveryStore OpenAvailable(DataPaths primary, out DataPaths active)
    {
        for (int number = 1; ; number++)
        {
            active = number == 1 ? primary : new DataPaths(primary.Root, number);
            try { return Open(active.Recovery); }
            catch (RecoveryLockedException) { }
        }
    }

    private RecoveryStore(string directory, FileStream lockFile)
    {
        Directory = directory;
        _docsDir = Path.Combine(directory, "docs");
        _lock = lockFile;
    }

    /// <summary>Opens the store and takes the single-writer lock.</summary>
    /// <exception cref="RecoveryLockedException">Another process holds the lock.</exception>
    public static RecoveryStore Open(string directory)
    {
        System.IO.Directory.CreateDirectory(directory);
        FileStream lockFile;
        try
        {
            lockFile = new FileStream(Path.Combine(directory, "writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
        {
            throw new RecoveryLockedException("The recovery store is in use by another process.", ex);
        }
        var store = new RecoveryStore(directory, lockFile);
        store.DeleteStaleTemporaryFiles();
        return store;
    }

    public void Dispose() => _lock.Dispose();

    // ---------------------------------------------------------------- session manifests

    public SessionLoadResult LoadSession()
    {
        var gens = ListSessionGenerations();
        _lastGeneration = gens.Count > 0 ? gens[0] : 0;
        SessionState? chosen = null;
        int chosenGen = 0, skipped = 0;
        _recentRefs.Clear();
        foreach (int gen in gens)
        {
            var state = TryReadSession(SessionPath(gen));
            if (state is null)
            {
                if (chosen is null) skipped++;
                continue;
            }
            if (chosen is null) { chosen = state; chosenGen = gen; }
            _recentRefs.Add(CollectRefs(state));
            if (_recentRefs.Count >= KeptGenerations) break;
        }
        return new SessionLoadResult(chosen, chosenGen, skipped);
    }

    /// <summary>Atomically publishes a new manifest generation, then drops unreferenced data.</summary>
    public void CommitSession(SessionState state)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(state, CoreJsonContext.Default.SessionState);
        uint crc = Crc32.HashToUInt32(json);
        byte[] header = Encoding.ASCII.GetBytes($"FESESSION1 {crc:x8} {json.Length}\n");
        int gen = ++_lastGeneration;
        string final = SessionPath(gen);
        string temp = final + ".tmp";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096))
        {
            fs.Write(header);
            fs.Write(json);
            fs.Flush(flushToDisk: true);
        }
        File.Move(temp, final, overwrite: true);

        foreach (int old in ListSessionGenerations())
            if (old <= gen - KeptGenerations) TryDelete(SessionPath(old));

        var refs = CollectRefs(state);
        bool changed = _recentRefs.Count == 0 || !_recentRefs[0].SetEquals(refs);
        _recentRefs.Insert(0, refs);
        if (_recentRefs.Count > KeptGenerations)
        {
            _recentRefs.RemoveRange(KeptGenerations, _recentRefs.Count - KeptGenerations);
            changed = true;
        }
        if (changed) CollectGarbage();
    }

    internal static SessionState? TryReadSession(string path)
    {
        try
        {
            byte[] data = File.ReadAllBytes(path);
            int nl = Array.IndexOf(data, (byte)'\n');
            if (nl <= 0) return null;
            string[] parts = Encoding.ASCII.GetString(data, 0, nl).Split(' ');
            if (parts.Length != 3 || parts[0] != "FESESSION1") return null;
            if (!uint.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint crc)) return null;
            if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int len)) return null;
            var json = data.AsSpan(nl + 1);
            if (json.Length != len || Crc32.HashToUInt32(json) != crc) return null;
            var state = JsonSerializer.Deserialize(json, CoreJsonContext.Default.SessionState);
            return state is { Workspaces.Count: > 0 } ? state : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private List<int> ListSessionGenerations()
    {
        var result = new List<int>();
        foreach (string file in System.IO.Directory.EnumerateFiles(Directory, SessionPrefix + "*" + SessionSuffix))
        {
            string name = Path.GetFileName(file);
            var mid = name.AsSpan(SessionPrefix.Length, name.Length - SessionPrefix.Length - SessionSuffix.Length);
            if (int.TryParse(mid, NumberStyles.None, CultureInfo.InvariantCulture, out int g)) result.Add(g);
        }
        result.Sort((a, b) => b.CompareTo(a));
        return result;
    }

    private string SessionPath(int gen) => Path.Combine(Directory, SessionPrefix + gen.ToString("D8", CultureInfo.InvariantCulture) + SessionSuffix);

    private static HashSet<(string, int)> CollectRefs(SessionState state)
    {
        var set = new HashSet<(string, int)>();
        foreach (var d in state.Documents)
            if (d.Recovery is { } r) set.Add((d.Id, r.Generation));
        return set;
    }

    private void CollectGarbage()
    {
        if (!System.IO.Directory.Exists(_docsDir)) return;
        var keep = new HashSet<(string, int)>();
        foreach (var s in _recentRefs) keep.UnionWith(s);
        foreach (string dir in System.IO.Directory.EnumerateDirectories(_docsDir))
        {
            string docId = Path.GetFileName(dir);
            bool any = false;
            foreach (string file in System.IO.Directory.EnumerateFiles(dir))
            {
                if (TryParseDocFile(Path.GetFileName(file), out int gen) && keep.Contains((docId, gen))) { any = true; continue; }
                TryDelete(file);
            }
            if (!any)
            {
                try { System.IO.Directory.Delete(dir, recursive: false); } catch (IOException) { }
            }
        }
    }

    private static bool TryParseDocFile(string name, out int gen)
    {
        gen = 0;
        // base.{gen}.bin | log.{gen}.bin
        int first = name.IndexOf('.');
        int last = name.LastIndexOf('.');
        if (first < 0 || last <= first || !name.EndsWith(".bin", StringComparison.Ordinal)) return false;
        return int.TryParse(name.AsSpan(first + 1, last - first - 1), NumberStyles.None, CultureInfo.InvariantCulture, out gen);
    }

    // ---------------------------------------------------------------- documents

    public void WriteBase(string docId, int generation, IUtf8Content content)
    {
        string dir = DocDir(docId);
        System.IO.Directory.CreateDirectory(dir);
        using (var fs = new FileStream(BasePath(docId, generation), FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
        {
            Span<byte> header = stackalloc byte[BaseHeaderLength];
            header.Clear();
            fs.Write(header);
            var crc = new Crc32();
            long length = 0;
            for (int i = 0; i < content.SegmentCount; i++)
            {
                var seg = content.GetSegment(i);
                crc.Append(seg);
                fs.Write(seg);
                length += seg.Length;
            }
            BaseMagic.CopyTo(header);
            BinaryPrimitives.WriteInt64LittleEndian(header[8..], length);
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], crc.GetCurrentHashAsUInt32());
            fs.Position = 0;
            fs.Write(header);
            fs.Flush(flushToDisk: true);
        }
        using (var log = new FileStream(LogPath(docId, generation), FileMode.Create, FileAccess.Write, FileShare.None, 4096))
        {
            log.Write(DeltaLog.Header);
            log.Flush(flushToDisk: true);
        }
    }

    /// <summary>Writes records at <paramref name="offset"/> (dropping any torn tail beyond it) and flushes.</summary>
    public void AppendLog(string docId, int generation, long offset, ReadOnlySpan<byte> records)
    {
        using var fs = new FileStream(LogPath(docId, generation), FileMode.Open, FileAccess.Write, FileShare.None, 4096);
        if (fs.Length < offset) throw new IOException("Recovery log is shorter than expected.");
        if (fs.Length > offset) fs.SetLength(offset);
        fs.Position = offset;
        fs.Write(records);
        fs.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Reconstructs document content: base copy of <paramref name="generation"/> (or the newest older
    /// intact generation) plus every intact log record.
    /// </summary>
    public RecoveredDocument? ReadDocument(string docId, int generation, long committedLogLength)
    {
        for (int g = generation; g >= 1 && g > generation - 8; g--)
        {
            var content = TryReadBase(BasePath(docId, g));
            if (content is null) continue;
            long valid = DeltaLog.HeaderLength;
            bool damaged = g != generation;
            string log = LogPath(docId, g);
            if (File.Exists(log))
            {
                byte[] data = File.ReadAllBytes(log);
                var r = DeltaLog.Replay(data, content);
                valid = r.ValidLength;
                if (g == generation && valid < committedLogLength) damaged = true;
            }
            else if (g == generation && committedLogLength > DeltaLog.HeaderLength)
            {
                damaged = true;
            }
            return new RecoveredDocument(content, g, valid, damaged);
        }
        return null;
    }

    private static GapBuffer? TryReadBase(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            Span<byte> header = stackalloc byte[BaseHeaderLength];
            if (fs.ReadAtLeast(header, BaseHeaderLength, throwOnEndOfStream: false) != BaseHeaderLength) return null;
            if (!header[..8].SequenceEqual(BaseMagic)) return null;
            long length = BinaryPrimitives.ReadInt64LittleEndian(header[8..]);
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
            if (length < 0 || length > int.MaxValue - 65536 || fs.Length != BaseHeaderLength + length) return null;
            var buffer = GapBuffer.Allocate((int)length);
            var span = buffer.InitialSpan;
            if (fs.ReadAtLeast(span, span.Length, throwOnEndOfStream: false) != span.Length) return null;
            if (Crc32.HashToUInt32(span) != crc) return null;
            return buffer;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string DocDir(string docId) => Path.Combine(_docsDir, docId);
    private string BasePath(string docId, int gen) => Path.Combine(DocDir(docId), "base." + gen.ToString(CultureInfo.InvariantCulture) + ".bin");
    private string LogPath(string docId, int gen) => Path.Combine(DocDir(docId), "log." + gen.ToString(CultureInfo.InvariantCulture) + ".bin");

    private void DeleteStaleTemporaryFiles()
    {
        try
        {
            foreach (string f in System.IO.Directory.EnumerateFiles(Directory, "*.tmp")) TryDelete(f);
        }
        catch (IOException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
