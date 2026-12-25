using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FolioEdit.Core.Drive;
using FolioEdit.Core.Session;

namespace FolioEdit.Core.Tests;

/// <summary>In-memory Drive v3 + token endpoint (only what the client uses).</summary>
internal sealed partial class FakeDrive : HttpMessageHandler
{
    public sealed class Item
    {
        public DriveFile Meta = new();
        public byte[] Content = [];
    }

    public readonly Dictionary<string, Item> Files = [];
    private readonly Dictionary<string, (DriveCreateRequest? Meta, string? FileId, string Mime, MemoryStream Data, long Total)> _sessions = [];
    private int _nextId;
    private int _tokenSerial;
    public string ValidToken = "tok-0";
    public bool Offline;
    public bool GrantRevoked;
    public bool DropNextCreateResponse;
    public bool FailNextChunk;
    public int CreateCalls;
    public int TokenRefreshes;

    public FakeDrive() => AddFolder("root", "내 드라이브", null);

    public Item AddFolder(string id, string name, string? parent, bool writable = true)
        => Add(new DriveFile { Id = id, Name = name, MimeType = DriveMime.Folder, Parents = parent is null ? null : [parent], Version = 1, Capabilities = new DriveCapabilities { CanEdit = writable, CanAddChildren = writable } }, []);

    public Item AddFile(string id, string name, string parent, string content, string mime = DriveMime.PlainText)
        => Add(new DriveFile { Id = id, Name = name, MimeType = mime, Parents = [parent], Version = 1, Capabilities = new DriveCapabilities { CanEdit = true } }, Encoding.UTF8.GetBytes(content));

    private Item Add(DriveFile meta, byte[] content)
    {
        var item = new Item { Meta = meta, Content = content };
        Files[meta.Id] = item;
        return item;
    }

    public void ExpireAccessToken() => ValidToken = "tok-expired-" + Guid.NewGuid().ToString("N");

    public string Text(string id) => Encoding.UTF8.GetString(Files[id].Content);

    public IEnumerable<Item> Children(string parent) => Files.Values.Where(f => f.Meta.Parents?.Contains(parent) == true && !f.Meta.Trashed);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (Offline) throw new HttpRequestException("offline (fake)");
        var uri = req.RequestUri!;
        string url = uri.ToString();
        if (url.StartsWith(GoogleEndpoints.Token, StringComparison.Ordinal)) return await Token(req);
        if (uri.AbsolutePath.StartsWith("/upload/session/", StringComparison.Ordinal)) return await Chunk(req, uri.AbsolutePath["/upload/session/".Length..]);
        if (req.Headers.Authorization?.Parameter != ValidToken) return Json(HttpStatusCode.Unauthorized, """{"error":{"code":401,"message":"Invalid Credentials"}}""");

        string path = uri.AbsolutePath;
        var query = ParseQuery(uri.Query);
        if (path == "/drive/v3/files" && req.Method == HttpMethod.Get) return List(query["q"]);
        if (path == "/drive/v3/files" && req.Method == HttpMethod.Post)
        {
            var meta = JsonSerializer.Deserialize(await req.Content!.ReadAsStringAsync(ct), DriveJsonContext.Default.DriveCreateRequest)!;
            return Ok(Create(meta, [], meta.MimeType ?? DriveMime.PlainText));
        }
        if (path == "/upload/drive/v3/files" && query["uploadType"] == "multipart")
        {
            CreateCalls++;
            var parts = ((MultipartContent)req.Content!).ToArray();
            var meta = JsonSerializer.Deserialize(await parts[0].ReadAsStringAsync(ct), DriveJsonContext.Default.DriveCreateRequest)!;
            var item = Create(meta, await parts[1].ReadAsByteArrayAsync(ct), meta.MimeType!);
            if (DropNextCreateResponse)
            {
                DropNextCreateResponse = false;
                throw new HttpRequestException("connection reset after the request was processed (fake)");
            }
            return Ok(item);
        }
        if (path == "/upload/drive/v3/files" && query["uploadType"] == "resumable")
        {
            CreateCalls++;
            var meta = JsonSerializer.Deserialize(await req.Content!.ReadAsStringAsync(ct), DriveJsonContext.Default.DriveCreateRequest)!;
            return Session(meta, null, req);
        }
        var m = FileRoute().Match(path);
        if (!m.Success) return Json(HttpStatusCode.NotFound, "{}");
        string id = m.Groups[2].Value;
        bool upload = m.Groups[1].Value == "upload/";
        if (!Files.TryGetValue(id, out var file) || file.Meta.Trashed && !upload)
            return Json(HttpStatusCode.NotFound, """{"error":{"code":404,"message":"File not found"}}""");
        if (upload && req.Method == HttpMethod.Patch)
        {
            if (file.Meta.Capabilities is { CanEdit: false }) return Json(HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"forbidden"}}""");
            if (query["uploadType"] == "resumable") return Session(null, id, req);
            file.Content = await req.Content!.ReadAsByteArrayAsync(ct);
            file.Meta.Version++;
            return Ok(file);
        }
        if (m.Groups[3].Value == "/export")
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("# exported\n\n" + Text(id))) };
        if (query.TryGetValue("alt", out string? alt) && alt == "media")
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file.Content) };
        return Ok(file);
    }

    [GeneratedRegex("^/(upload/)?drive/v3/files/([^/]+)(/export)?$")]
    private static partial Regex FileRoute();

    private Item Create(DriveCreateRequest meta, byte[] content, string mime)
    {
        string id = "f" + Interlocked.Increment(ref _nextId);
        return Add(new DriveFile
        {
            Id = id, Name = meta.Name, MimeType = mime, Parents = meta.Parents, Version = 1, AppProperties = meta.AppProperties,
            Capabilities = new DriveCapabilities { CanEdit = true, CanAddChildren = mime == DriveMime.Folder },
        }, content);
    }

    private HttpResponseMessage Session(DriveCreateRequest? meta, string? fileId, HttpRequestMessage req)
    {
        string sid = Guid.NewGuid().ToString("N");
        long total = long.Parse(req.Headers.GetValues("X-Upload-Content-Length").First());
        _sessions[sid] = (meta, fileId, req.Headers.GetValues("X-Upload-Content-Type").First(), new MemoryStream(), total);
        var resp = new HttpResponseMessage(HttpStatusCode.OK);
        resp.Headers.Location = new Uri("https://www.googleapis.com/upload/session/" + sid);
        return resp;
    }

    private async Task<HttpResponseMessage> Chunk(HttpRequestMessage req, string sid)
    {
        var s = _sessions[sid];
        var range = req.Content!.Headers.ContentRange!;
        if (range.From is null)
        {
            // Status query.
            if (s.Data.Length >= s.Total) return Ok(Files.Values.First(f => f.Meta.Id == (s.FileId ?? "")));
            return Incomplete(s.Data.Length);
        }
        if (FailNextChunk && range.From > 0)
        {
            FailNextChunk = false;
            throw new HttpRequestException("chunk lost (fake)");
        }
        byte[] data = await req.Content.ReadAsByteArrayAsync();
        s.Data.Position = range.From.Value;
        s.Data.Write(data);
        if (s.Data.Length < s.Total) return Incomplete(s.Data.Length);
        Item item;
        if (s.FileId is { } existing)
        {
            item = Files[existing];
            item.Content = s.Data.ToArray();
            item.Meta.Version++;
        }
        else
        {
            item = Create(s.Meta!, s.Data.ToArray(), s.Mime);
            _sessions[sid] = s with { FileId = item.Meta.Id };
        }
        return Ok(item);
    }

    private static HttpResponseMessage Incomplete(long have)
    {
        var resp = new HttpResponseMessage((HttpStatusCode)308);
        if (have > 0) resp.Headers.TryAddWithoutValidation("Range", $"bytes=0-{have - 1}");
        return resp;
    }

    private async Task<HttpResponseMessage> Token(HttpRequestMessage req)
    {
        string form = await req.Content!.ReadAsStringAsync();
        if (GrantRevoked || !form.Contains("grant_type=refresh_token"))
            return Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""");
        TokenRefreshes++;
        ValidToken = "tok-" + Interlocked.Increment(ref _tokenSerial);
        return Json(HttpStatusCode.OK, $$"""{"access_token":"{{ValidToken}}","expires_in":3599,"token_type":"Bearer"}""");
    }

    private HttpResponseMessage List(string q)
    {
        IEnumerable<Item> items = Files.Values.Where(f => !f.Meta.Trashed);
        if (Regex.Match(q, @"'([^']+)' in parents") is { Success: true } p) items = items.Where(f => f.Meta.Parents?.Contains(p.Groups[1].Value) == true);
        if (Regex.Match(q, @"^name='([^']+)'") is { Success: true } n) items = items.Where(f => f.Meta.Name == n.Groups[1].Value);
        if (Regex.Match(q, @"key='folioUploadId' and value='([^']+)'") is { Success: true } u)
            items = items.Where(f => f.Meta.AppProperties?.GetValueOrDefault("folioUploadId") == u.Groups[1].Value);
        var list = new DriveFileList { Files = items.Select(i => i.Meta).ToList() };
        return Json(HttpStatusCode.OK, JsonSerializer.Serialize(list, DriveJsonContext.Default.DriveFileList));
    }

    private static Dictionary<string, string> ParseQuery(string query)
        => LoopbackRedirectListener.ParseQuery("/" + query);

    private static HttpResponseMessage Ok(Item item) => Json(HttpStatusCode.OK, JsonSerializer.Serialize(item.Meta, DriveJsonContext.Default.DriveFile));

    private static HttpResponseMessage Json(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

internal sealed class MemoryTokenStore : ITokenStore
{
    public readonly Dictionary<string, string> Tokens = [];
    public string? LoadRefreshToken(string account) => Tokens.GetValueOrDefault(account);
    public void SaveRefreshToken(string account, string? refreshToken)
    {
        if (refreshToken is null) Tokens.Remove(account);
        else Tokens[account] = refreshToken;
    }
}

public class DriveTests : IDisposable
{
    [Fact]
    public void Conflict_copy_has_its_own_identity_and_preserves_original_on_cancel()
    {
        var original = new DriveLink
        {
            Account = "test", FolderId = "folder", FolderPath = "notes", Name = "a.md",
            MimeType = DriveMime.Markdown, FileId = "remote", BaseVersion = 12,
            CachePath = "cached.md", UploadId = "previous", Conflict = true,
        };
        var copy = original.NewCopy("copy.md");
        Assert.Equal(original.Account, copy.Account);
        Assert.Equal(original.FolderId, copy.FolderId);
        Assert.Equal(DriveMime.Markdown, copy.MimeType);
        Assert.Null(copy.FileId);
        Assert.Null(copy.CachePath);
        Assert.False(copy.Conflict);
        Assert.Equal(0, copy.BaseVersion);
        Assert.NotEqual(original.UploadId, copy.UploadId);
        copy.FolderId = "other";
        Assert.Equal("folder", original.FolderId);
        Assert.Equal("a.md", original.Name);
        Assert.Equal("remote", original.FileId);
        Assert.Equal(12, original.BaseVersion);
        Assert.Equal("previous", original.UploadId);
        Assert.True(original.Conflict);
    }

    private const string Account = "user@example.com";
    private readonly TempDir _dir = new();
    private readonly FakeDrive _fake = new();
    private readonly MemoryTokenStore _store = new();
    private readonly DriveDocuments _drive;
    private readonly DriveClient _client;

    public DriveTests()
    {
        _store.SaveRefreshToken(Account, "refresh-1");
        var http = new HttpClient(_fake);
        var tokens = new TokenProvider(http, new DriveClientConfig { ClientId = "cid" }, _store, Account);
        _client = new DriveClient(http, tokens) { Delay = (_, _) => Task.CompletedTask };
        _drive = new DriveDocuments(_client, new DriveCache(_dir.File("cache")));
    }

    public void Dispose() => _dir.Dispose();

    private static ReadOnlyMemory<byte> B(string s) => Encoding.UTF8.GetBytes(s);

    private static DriveLink NewLink(string folder, string name) => new() { Account = Account, FolderId = folder, Name = name, MimeType = DriveMime.ForName(name) };

    [Fact]
    public async Task Access_token_is_refreshed_once_on_401()
    {
        _fake.AddFile("a", "a.txt", "root", "hello");
        var first = await _drive.OpenAsync("a", default);
        Assert.Equal("hello", Encoding.UTF8.GetString(first.Content));
        _fake.ExpireAccessToken();
        var again = await _drive.OpenAsync("a", default);
        Assert.Equal("hello", Encoding.UTF8.GetString(again.Content));
        Assert.Equal(2, _fake.TokenRefreshes);
    }

    [Fact]
    public async Task Revoked_grant_needs_sign_in_and_keeps_the_request()
    {
        _fake.AddFile("a", "a.txt", "root", "x");
        var open = await _drive.OpenAsync("a", default);
        _fake.ExpireAccessToken();
        _fake.GrantRevoked = true;
        var result = await _drive.SaveAsync(open.Link, B("y"), default);
        Assert.Equal(DriveSaveOutcome.AuthRequired, result.Outcome);
        Assert.Null(_store.LoadRefreshToken(Account));
        Assert.Equal("x", _fake.Text("a"));
    }

    [Fact]
    public async Task Nested_folder_copy_then_ctrl_s_updates_only_that_id()
    {
        _fake.AddFolder("p", "projects", "root");
        _fake.AddFolder("n", "nested", "p");
        _fake.AddFile("same", "note.md", "p", "parent copy");
        var link = NewLink("n", "note.md");
        var created = await _drive.SaveAsync(link, B("v1"), default);
        Assert.Equal(DriveSaveOutcome.Saved, created.Outcome);
        string id = link.FileId!;

        var reopened = await _drive.OpenAsync(id, default);
        Assert.Equal("v1", Encoding.UTF8.GetString(reopened.Content));
        var saved = await _drive.SaveAsync(reopened.Link, B("v2"), default);
        Assert.Equal(DriveSaveOutcome.Saved, saved.Outcome);
        Assert.Equal(id, reopened.Link.FileId);
        Assert.Equal("v2", _fake.Text(id));
        Assert.Equal("parent copy", _fake.Text("same"));
        Assert.Single(_fake.Children("n"));
    }

    [Fact]
    public async Task Offline_retry_after_remote_edit_keeps_both_versions()
    {
        _fake.AddFile("a", "a.txt", "root", "base");
        var open = await _drive.OpenAsync("a", default);
        var tracker = new DriveSyncTracker();
        tracker.OnEdited();

        _fake.Offline = true;
        tracker.OnUploadStarted();
        var offline = await _drive.SaveAsync(open.Link, B("mine"), default);
        Assert.Equal(DriveSaveOutcome.Offline, offline.Outcome);
        tracker.OnDeferred();
        open.Link.PendingUpload = true;
        Assert.Equal(DriveSaveStatus.Pending, tracker.Status);

        // Someone edits the file on another device; then the connection returns and the request is retried.
        _fake.Offline = false;
        _fake.Files["a"].Content = Encoding.UTF8.GetBytes("theirs");
        _fake.Files["a"].Meta.Version++;
        var retry = await _drive.SaveAsync(open.Link, B("mine"), default);
        Assert.Equal(DriveSaveOutcome.Conflict, retry.Outcome);
        tracker.OnConflict();
        Assert.NotEqual(DriveSaveStatus.Saved, tracker.Status);
        Assert.Equal("theirs", _fake.Text("a"));

        // "내 사본 저장": a new file next to it, the remote version untouched.
        var copy = NewLink("root", "a (내 사본).txt");
        var saved = await _drive.SaveAsync(copy, B("mine"), default);
        Assert.Equal(DriveSaveOutcome.Saved, saved.Outcome);
        Assert.Equal("mine", _fake.Text(copy.FileId!));
        Assert.Equal("theirs", _fake.Text("a"));
    }

    [Fact]
    public async Task Folder_without_write_permission_is_not_replaced_by_another_location()
    {
        _fake.AddFolder("ro", "shared", "root", writable: false);
        int before = _fake.Files.Count;
        var result = await _drive.SaveAsync(NewLink("ro", "x.txt"), B("x"), default);
        Assert.Equal(DriveSaveOutcome.FolderUnavailable, result.Outcome);
        Assert.Equal(before, _fake.Files.Count);
        Assert.Equal(0, _fake.CreateCalls);

        _fake.AddFolder("gone", "deleted", "root").Meta.Trashed = true;
        Assert.Equal(DriveSaveOutcome.FolderUnavailable, (await _drive.SaveAsync(NewLink("gone", "x.txt"), B("x"), default)).Outcome);
        Assert.Equal(before + 1, _fake.Files.Count);
    }

    [Fact]
    public async Task Google_docs_open_as_markdown_copy_and_the_original_is_kept()
    {
        _fake.AddFolder("p", "docs", "root");
        _fake.AddFile("gdoc", "회의록", "p", "body", DriveMime.GoogleDocument);
        var open = await _drive.OpenAsync("gdoc", default);
        Assert.True(open.IsExportCopy);
        Assert.Null(open.Link.FileId);
        Assert.Equal("회의록.md", open.Link.Name);
        Assert.Equal("gdoc", open.Link.ExportedFrom);

        var saved = await _drive.SaveAsync(open.Link, B("# edited"), default);
        Assert.Equal(DriveSaveOutcome.Saved, saved.Outcome);
        Assert.NotEqual("gdoc", open.Link.FileId);
        Assert.Equal(DriveMime.Markdown, _fake.Files[open.Link.FileId!].Meta.MimeType);
        Assert.Equal("body", _fake.Text("gdoc"));
        Assert.Equal(1, _fake.Files["gdoc"].Meta.Version);
    }

    [Fact]
    public async Task Lost_create_response_does_not_duplicate_the_file()
    {
        _fake.DropNextCreateResponse = true;
        var link = NewLink("root", "once.txt");
        var result = await _drive.SaveAsync(link, B("x"), default);
        Assert.Equal(DriveSaveOutcome.Saved, result.Outcome);
        Assert.Single(_fake.Children("root"), f => f.Meta.Name == "once.txt");
        Assert.Equal(1, _fake.CreateCalls);

        // A later retry of the same request (e.g. after a restart) finds the file instead of creating another.
        var retry = new DriveLink { Account = Account, FolderId = "root", Name = "once.txt", MimeType = DriveMime.PlainText, UploadId = link.UploadId };
        Assert.Equal(DriveSaveOutcome.Saved, (await _drive.SaveAsync(retry, B("x2"), default)).Outcome);
        Assert.Equal(link.FileId, retry.FileId);
        Assert.Single(_fake.Children("root"), f => f.Meta.Name == "once.txt");
    }

    [Fact]
    public async Task Name_conflict_asks_again()
    {
        _fake.AddFile("e", "taken.txt", "root", "x");
        Assert.Equal(DriveSaveOutcome.NameConflict, (await _drive.SaveAsync(NewLink("root", "taken.txt"), B("y"), default)).Outcome);
        Assert.Equal("x", _fake.Text("e"));
    }

    [Fact]
    public async Task Large_content_uses_resumable_upload_and_resumes_after_a_lost_chunk()
    {
        _client.ResumableThreshold = 1024;
        _client.ChunkSize = 256 * 1024;
        var big = new byte[700 * 1024];
        new Random(1).NextBytes(big);
        var link = NewLink("root", "big.txt");
        _fake.FailNextChunk = true;
        var result = await _drive.SaveAsync(link, big, default);
        Assert.Equal(DriveSaveOutcome.Saved, result.Outcome);
        Assert.Equal(big, _fake.Files[link.FileId!].Content);

        big[0] ^= 0xFF;
        Assert.Equal(DriveSaveOutcome.Saved, (await _drive.SaveAsync(link, big, default)).Outcome);
        Assert.Equal(big, _fake.Files[link.FileId!].Content);
        Assert.Equal(2, _fake.Files[link.FileId!].Meta.Version);
    }

    [Fact]
    public async Task Offline_open_uses_the_cache_and_reports_when_it_was_checked()
    {
        _fake.AddFile("a", "a.md", "root", "cached text");
        await _drive.OpenAsync("a", default);
        _fake.Offline = true;
        var open = await _drive.OpenAsync("a", default);
        Assert.True(open.FromCache);
        Assert.Equal("cached text", Encoding.UTF8.GetString(open.Content));
        Assert.NotNull(open.LastChecked);
        Assert.Contains("오프라인", open.Message);
    }

    [Fact]
    public async Task Subfolder_creation_and_listing()
    {
        var folder = await _client.CreateFolderAsync("새 폴더", "root", default);
        Assert.True(folder.IsFolder);
        var children = await _client.ListChildrenAsync("root", default);
        Assert.Contains(children, f => f.Id == folder.Id);
        Assert.Null(await _drive.CheckFolderAsync(folder.Id, default));
    }

    [Fact]
    public void Typing_during_upload_stays_unsaved()
    {
        var t = new DriveSyncTracker();
        Assert.Equal("Drive 저장 완료", t.Label());
        t.OnEdited();
        Assert.Equal(DriveSaveStatus.Unsaved, t.Status);
        t.OnUploadStarted();
        t.OnEdited();
        Assert.False(t.OnUploadSucceeded());
        Assert.Equal(DriveSaveStatus.Unsaved, t.Status);
        t.OnUploadStarted();
        Assert.True(t.OnUploadSucceeded());
        Assert.Equal(DriveSaveStatus.Saved, t.Status);

        Assert.Equal(DriveSaveStatus.Pending, DriveSyncTracker.Restore(new DriveLink { FileId = "x", PendingUpload = true }, true).Status);
        Assert.Equal(DriveSaveStatus.LocalDraft, DriveSyncTracker.Restore(new DriveLink { FileId = "x" }, true).Status);
        Assert.Equal(DriveSaveStatus.Conflict, DriveSyncTracker.Restore(new DriveLink { FileId = "x", Conflict = true }, true).Status);
        Assert.Equal(["미저장", "로컬 초안 복구 가능", "Drive 전송 대기", "업로드 중", "Drive 저장 완료", "충돌"],
            Enum.GetValues<DriveSaveStatus>().Select(DriveSyncTracker.Label).ToArray());
    }

    [Fact]
    public void Drive_binding_survives_the_session_file()
    {
        var state = new SessionState
        {
            Documents = [new DocumentRecord { Id = "d", Storage = "drive", Title = "n.md", Dirty = true, Drive = new DriveLink { Account = Account, FileId = "f1", BaseVersion = 7, PendingUpload = true, FolderPath = "내 드라이브/a" } }],
        };
        string json = JsonSerializer.Serialize(state, CoreJsonContext.Default.SessionState);
        var back = JsonSerializer.Deserialize(json, CoreJsonContext.Default.SessionState)!;
        var link = back.Documents[0].Drive!;
        Assert.Equal(("f1", 7L, true), (link.FileId, link.BaseVersion, link.PendingUpload));
    }

    [Fact]
    public void Pkce_and_authorization_url()
    {
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.ChallengeOf("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        var p = Pkce.Create();
        Assert.InRange(p.Verifier.Length, 43, 128);
        string url = OAuthRequests.AuthorizationUrl("cid", "http://127.0.0.1:25010/", p, "st");
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains(Uri.EscapeDataString(GoogleEndpoints.DriveFileScope), url);
        Assert.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A25010%2F", url);
        Assert.DoesNotContain("auth%2Fdrive%20", url); // never the full-drive scope
    }

    [Fact]
    public async Task Loopback_listener_receives_the_code_on_a_port_in_range()
    {
        using var listener = LoopbackRedirectListener.Start();
        Assert.InRange(listener.Port, 25001, 25199);
        var wait = listener.WaitAsync(new CancellationTokenSource(5000).Token);
        using var http = new HttpClient();
        string page = await http.GetStringAsync(listener.RedirectUri + "?state=s1&code=4%2Fabc");
        var r = await wait;
        Assert.Equal(("4/abc", "s1", (string?)null), (r.Code, r.State, r.Error));
        Assert.Contains("FolioEdit", page);
    }
}
