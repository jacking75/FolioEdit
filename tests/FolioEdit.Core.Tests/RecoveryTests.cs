using System.Text;
using FolioEdit.Core.Recovery;
using FolioEdit.Core.Session;
using FolioEdit.Core.Text;

namespace FolioEdit.Core.Tests;

public class RecoveryTests
{
    private static byte[] U(string s) => Encoding.UTF8.GetBytes(s);
    private static string S(IUtf8Content c) => Encoding.UTF8.GetString(((GapBuffer)c).ToArray());

    [Fact]
    public void Gap_buffer_insert_and_delete()
    {
        var g = new GapBuffer(U("hello world"), 2);
        g.Insert(5, U(","));
        g.Insert(0, U(">> "));
        g.Delete(3, 5); // remove "hello"
        g.Insert(g.Length, U("!"));
        Assert.Equal(">> , world!", Encoding.UTF8.GetString(g.ToArray()));
        Assert.Equal(g.Length, g.GetSegment(0).Length + g.GetSegment(1).Length);
    }

    [Fact]
    public void Builder_coalesces_typing_and_backspace()
    {
        var b = new DeltaLogBuilder();
        b.AddInsert(0, U("a"));
        b.AddInsert(1, U("b"));
        b.AddInsert(2, U("c"));
        int afterTyping = b.Length;
        Assert.Equal(4 + 9 + 3, afterTyping);
        b.AddDelete(2, 1);
        b.AddDelete(1, 1);
        Assert.Equal(afterTyping + 4 + 17, b.Length);

        byte[] log = [.. DeltaLog.Header, .. b.Drain()];
        Assert.True(b.IsEmpty);
        var target = new GapBuffer(U("XYZ"));
        var r = DeltaLog.Replay(log, target);
        Assert.Equal(2, r.Records);
        Assert.True(r.ReachedEnd);
        Assert.Equal("aXYZ", Encoding.UTF8.GetString(target.ToArray()));
    }

    [Fact]
    public void Replay_stops_at_torn_or_corrupt_record()
    {
        var b = new DeltaLogBuilder();
        b.AddInsert(0, U("first "));
        byte[] r1 = b.Drain();
        b.AddInsert(6, U("second"));
        byte[] r2 = b.Drain();

        byte[] torn = [.. DeltaLog.Header, .. r1, .. r2.AsSpan(0, r2.Length - 3)];
        var t1 = new GapBuffer([]);
        var res1 = DeltaLog.Replay(torn, t1);
        Assert.Equal(1, res1.Records);
        Assert.False(res1.ReachedEnd);
        Assert.Equal(DeltaLog.HeaderLength + r1.Length, res1.ValidLength);
        Assert.Equal("first ", Encoding.UTF8.GetString(t1.ToArray()));

        byte[] corrupt = [.. DeltaLog.Header, .. r1, .. r2];
        corrupt[DeltaLog.HeaderLength + r1.Length + 15] ^= 0xFF; // flip a payload byte of record 2
        var t2 = new GapBuffer([]);
        Assert.Equal(1, DeltaLog.Replay(corrupt, t2).Records);
    }

    [Fact]
    public void Base_plus_log_round_trip_through_store()
    {
        using var dir = new TempDir();
        using var store = RecoveryStore.Open(dir.Path);
        store.WriteBase("doc1", 1, new MemoryContent(U("가나다\r\n")));
        var b = new DeltaLogBuilder();
        b.AddInsert(11, U("라마"));
        byte[] recs = b.Drain();
        store.AppendLog("doc1", 1, DeltaLog.HeaderLength, recs);
        long committed = DeltaLog.HeaderLength + recs.Length;
        b.AddDelete(0, 3);
        store.AppendLog("doc1", 1, committed, b.Drain());

        var doc = store.ReadDocument("doc1", 1, committed);
        Assert.NotNull(doc);
        Assert.False(doc.Damaged);
        Assert.Equal("나다\r\n라마", S(doc.Content));
    }

    [Fact]
    public void Append_truncates_torn_tail_before_writing()
    {
        using var dir = new TempDir();
        using var store = RecoveryStore.Open(dir.Path);
        store.WriteBase("d", 1, new MemoryContent(U("")));
        string log = Path.Combine(dir.Path, "docs", "d", "log.1.bin");
        File.AppendAllText(log, "garbage");
        var b = new DeltaLogBuilder();
        b.AddInsert(0, U("ok"));
        store.AppendLog("d", 1, DeltaLog.HeaderLength, b.Drain());
        Assert.Equal("ok", S(store.ReadDocument("d", 1, 0)!.Content));
    }

    [Fact]
    public void Damaged_base_falls_back_to_previous_generation()
    {
        using var dir = new TempDir();
        using var store = RecoveryStore.Open(dir.Path);
        store.WriteBase("d", 1, new MemoryContent(U("old")));
        store.WriteBase("d", 2, new MemoryContent(U("new")));
        string base2 = Path.Combine(dir.Path, "docs", "d", "base.2.bin");
        var bytes = File.ReadAllBytes(base2);
        bytes[^1] ^= 0x55;
        File.WriteAllBytes(base2, bytes);

        var doc = store.ReadDocument("d", 2, DeltaLog.HeaderLength);
        Assert.NotNull(doc);
        Assert.True(doc.Damaged);
        Assert.Equal(1, doc.Generation);
        Assert.Equal("old", S(doc.Content));
    }

    private static SessionState Session(string name, params (string Id, int Gen)[] docs)
    {
        var s = new SessionState();
        s.Workspaces.Add(new WorkspaceState { Name = name, Root = new SplitNodeState { Pane = new PaneState() } });
        foreach (var (id, gen) in docs)
            s.Documents.Add(new DocumentRecord { Id = id, Dirty = true, Recovery = new RecoveryRef { Generation = gen, LogLength = 8 } });
        return s;
    }

    [Fact]
    public void Latest_damaged_session_generation_is_skipped()
    {
        using var dir = new TempDir();
        using (var store = RecoveryStore.Open(dir.Path))
        {
            store.CommitSession(Session("one"));
            store.CommitSession(Session("two"));
            store.CommitSession(Session("three"));
        }
        var newest = Directory.GetFiles(dir.Path, "session.*.json").OrderDescending().First();
        var data = File.ReadAllBytes(newest);
        data[^2] ^= 0x20;
        File.WriteAllBytes(newest, data);

        using var reopened = RecoveryStore.Open(dir.Path);
        var result = reopened.LoadSession();
        Assert.Equal("two", result.State!.Workspaces[0].Name);
        Assert.Equal(1, result.SkippedDamaged);

        // The next commit gets a fresh generation number and becomes the latest.
        reopened.CommitSession(Session("four"));
        Assert.Equal("four", reopened.LoadSession().State!.Workspaces[0].Name);
    }

    [Fact]
    public void Truncated_session_is_skipped_and_none_valid_returns_null()
    {
        using var dir = new TempDir();
        using (var store = RecoveryStore.Open(dir.Path)) store.CommitSession(Session("only"));
        var file = Directory.GetFiles(dir.Path, "session.*.json").Single();
        var data = File.ReadAllBytes(file);
        File.WriteAllBytes(file, data[..(data.Length / 2)]);
        using var reopened = RecoveryStore.Open(dir.Path);
        var result = reopened.LoadSession();
        Assert.Null(result.State);
        Assert.Equal(1, result.SkippedDamaged);
    }

    [Fact]
    public void Keeps_only_recent_generations_and_collects_unreferenced_documents()
    {
        using var dir = new TempDir();
        using var store = RecoveryStore.Open(dir.Path);
        store.WriteBase("a", 1, new MemoryContent(U("a1")));
        store.WriteBase("b", 1, new MemoryContent(U("b1")));
        store.CommitSession(Session("s1", ("a", 1), ("b", 1)));
        store.WriteBase("a", 2, new MemoryContent(U("a2")));
        store.CommitSession(Session("s2", ("a", 2)));
        store.CommitSession(Session("s3", ("a", 2)));
        // s1 is still within the kept window: a/1 and b/1 must survive.
        Assert.True(File.Exists(Path.Combine(dir.Path, "docs", "b", "base.1.bin")));
        store.CommitSession(Session("s4", ("a", 2)));
        Assert.Equal(3, Directory.GetFiles(dir.Path, "session.*.json").Length);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "docs", "b")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "docs", "a", "base.1.bin")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "docs", "a", "base.2.bin")));
    }

    [Fact]
    public void Only_one_writer_may_open_the_store()
    {
        using var dir = new TempDir();
        using var first = RecoveryStore.Open(dir.Path);
        Assert.Throws<RecoveryLockedException>(() => RecoveryStore.Open(dir.Path));
    }

    [Fact]
    public void Concurrent_windows_reserve_distinct_profiles_and_reopen_their_own_sessions()
    {
        using var dir = new TempDir();
        var home = new DataPaths(dir.Path);
        using var first = RecoveryStore.OpenAvailable(home, out var primary);
        Assert.Same(home, primary);
        first.CommitSession(Session("first"));
        using var second = RecoveryStore.OpenAvailable(home, out var other);
        Assert.Equal(2, other.InstanceNumber);
        Assert.NotEqual(primary.SettingsFile, other.SettingsFile);
        Assert.NotEqual(primary.Drive, other.Drive);
        Assert.NotEqual(primary.WebView2, other.WebView2);
        Assert.Equal(primary.DriveClientFile, other.DriveClientFile);
        Assert.Null(second.LoadSession().State);
        second.CommitSession(Session("second"));
        using var third = RecoveryStore.OpenAvailable(home, out var last);
        Assert.Equal(3, last.InstanceNumber);

        second.Dispose();
        using var reopened = RecoveryStore.OpenAvailable(home, out var reused);
        Assert.Equal(other.Root, reused.Root);
        Assert.Equal("second", reopened.LoadSession().State!.Workspaces[0].Name);
        Assert.Equal("first", first.LoadSession().State!.Workspaces[0].Name);
        Assert.Null(third.LoadSession().State);
    }

    [Fact]
    public void Session_round_trips_layout_documents_and_views()
    {
        using var dir = new TempDir();
        var s = new SessionState
        {
            Window = new WindowPlacement { X = 10, Y = 20, Width = 800, Height = 600, Maximized = true },
            ActiveWorkspace = 1,
            UntitledCounter = 3,
        };
        s.Workspaces.Add(new WorkspaceState { Name = "리뷰 메모", Root = new SplitNodeState { Pane = new PaneState() } });
        s.Workspaces.Add(new WorkspaceState
        {
            Name = "문서 작업실",
            FocusedPane = 1,
            Root = new SplitNodeState
            {
                Orientation = SplitOrientation.Horizontal,
                Ratio = 0.4,
                First = new SplitNodeState { Pane = new PaneState { Tabs = [new TabState { DocumentId = "x", View = new ViewState { Caret = 5, Anchor = 2, FirstLine = 7, Zoom = -1 } }] } },
                Second = new SplitNodeState { Pane = new PaneState { ActiveTab = 0, Tabs = [new TabState { DocumentId = "x", Mode = TabMode.Preview }] } },
            },
        });
        s.Documents.Add(new DocumentRecord
        {
            Id = "x", Path = @"C:\a\설계노트.md", Encoding = TextEncodingKind.Cp949, LineEnding = LineEnding.Lf, Dirty = true,
            Saved = new FileStampRecord { Length = 3, LastWriteUtcTicks = 99, Hash = ulong.MaxValue },
            Recovery = new RecoveryRef { Generation = 2, LogLength = 100 },
        });
        using (var store = RecoveryStore.Open(dir.Path)) store.CommitSession(s);
        using var reopened = RecoveryStore.Open(dir.Path);
        var r = reopened.LoadSession().State!;
        Assert.Equal(1, r.ActiveWorkspace);
        Assert.Equal(3, r.UntitledCounter);
        Assert.True(r.Window!.Maximized);
        var root = r.Workspaces[1].Root;
        Assert.Equal(SplitOrientation.Horizontal, root.Orientation);
        Assert.Equal(0.4, root.Ratio);
        Assert.Equal(7, root.First!.Pane!.Tabs[0].View.FirstLine);
        Assert.Equal(TabMode.Preview, root.Second!.Pane!.Tabs[0].Mode);
        var d = r.Documents[0];
        Assert.Equal(@"C:\a\설계노트.md", d.Path);
        Assert.Equal(TextEncodingKind.Cp949, d.Encoding);
        Assert.Equal(ulong.MaxValue, d.Saved!.Hash);
        Assert.Equal(100, d.Recovery!.LogLength);
    }
}
