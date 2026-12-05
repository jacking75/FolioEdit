using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FolioEdit.Core.Drive;

public sealed class DriveApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public bool IsNotFound => Status == HttpStatusCode.NotFound;
    public bool IsForbidden => Status == HttpStatusCode.Forbidden;
}

/// <summary>
/// Drive v3 over plain HttpClient (no Google SDK). Requests carry a bearer token from
/// <see cref="TokenProvider"/>; a 401 refreshes the token once, transient failures (429/5xx) of
/// idempotent requests are retried with back-off. files.create is never retried here: the caller
/// first checks whether the lost request already created the file.
/// </summary>
public sealed class DriveClient
{
    public const string FileFields = "id,name,mimeType,parents,version,modifiedTime,trashed,size,md5Checksum,appProperties,capabilities(canEdit,canAddChildren,canDownload)";
    private const int MaxAttempts = 3;

    private readonly HttpClient _http;
    private readonly TokenProvider _tokens;

    /// <summary>Uploads at or above this size use the resumable protocol.</summary>
    public long ResumableThreshold { get; set; } = 5 * 1024 * 1024;
    /// <summary>Resumable chunk size (multiple of 256 KiB).</summary>
    public int ChunkSize { get; set; } = 4 * 1024 * 1024;
    /// <summary>Back-off between retries (replaced by tests).</summary>
    public Func<int, CancellationToken, Task> Delay { get; set; } = (attempt, ct) => Task.Delay(500 * (1 << attempt), ct);

    public DriveClient(HttpClient http, TokenProvider tokens)
    {
        _http = http;
        _tokens = tokens;
    }

    public string Account => _tokens.Account;

    // ------------------------------------------------------------------ reads

    public async Task<DriveAbout> GetAboutAsync(CancellationToken ct)
        => (await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Get, GoogleEndpoints.Api + "about?fields=user(emailAddress,displayName)"), DriveJsonContext.Default.DriveAbout, idempotent: true, ct))!;

    public async Task<DriveFile> GetFileAsync(string id, CancellationToken ct)
        => (await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{GoogleEndpoints.Api}files/{Uri.EscapeDataString(id)}?fields={Uri.EscapeDataString(FileFields)}&supportsAllDrives=true"), DriveJsonContext.Default.DriveFile, idempotent: true, ct))!;

    /// <summary>Returns null when the file does not exist (or is not visible to this app any more).</summary>
    public async Task<DriveFile?> TryGetFileAsync(string id, CancellationToken ct)
    {
        try { return await GetFileAsync(id, ct).ConfigureAwait(false); }
        catch (DriveApiException ex) when (ex.IsNotFound) { return null; }
    }

    public Task<byte[]> DownloadAsync(string id, CancellationToken ct)
        => SendBytesAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{GoogleEndpoints.Api}files/{Uri.EscapeDataString(id)}?alt=media&supportsAllDrives=true"), ct);

    public Task<byte[]> ExportAsync(string id, string mimeType, CancellationToken ct)
        => SendBytesAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{GoogleEndpoints.Api}files/{Uri.EscapeDataString(id)}/export?mimeType={Uri.EscapeDataString(mimeType)}"), ct);

    public static string Quote(string value) => "'" + value.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    /// <summary>Children of a folder visible to the app ("root" = My Drive).</summary>
    public async Task<List<DriveFile>> ListChildrenAsync(string folderId, CancellationToken ct)
    {
        var all = new List<DriveFile>();
        string? page = null;
        string q = $"{Quote(folderId)} in parents and trashed=false";
        do
        {
            string url = $"{GoogleEndpoints.Api}files?q={Uri.EscapeDataString(q)}&fields={Uri.EscapeDataString("nextPageToken,files(" + FileFields + ")")}&pageSize=200&orderBy=folder,name&spaces=drive"
                         + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            var list = await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Get, url), DriveJsonContext.Default.DriveFileList, idempotent: true, ct).ConfigureAwait(false);
            if (list is null) break;
            all.AddRange(list.Files);
            page = list.NextPageToken;
        } while (page is not null && all.Count < 5000);
        return all;
    }

    /// <summary>Non-trashed children of <paramref name="folderId"/> named exactly <paramref name="name"/>.</summary>
    public async Task<List<DriveFile>> FindByNameAsync(string folderId, string name, CancellationToken ct)
    {
        string q = $"name={Quote(name)} and {Quote(folderId)} in parents and trashed=false";
        string url = $"{GoogleEndpoints.Api}files?q={Uri.EscapeDataString(q)}&fields={Uri.EscapeDataString("files(" + FileFields + ")")}&pageSize=10&spaces=drive";
        var list = await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Get, url), DriveJsonContext.Default.DriveFileList, idempotent: true, ct).ConfigureAwait(false);
        return list?.Files ?? [];
    }

    /// <summary>The file a (possibly lost) create request with this upload id produced, if any.</summary>
    public async Task<DriveFile?> FindByUploadIdAsync(string folderId, string uploadId, CancellationToken ct)
    {
        string q = $"appProperties has {{ key='folioUploadId' and value={Quote(uploadId)} }} and {Quote(folderId)} in parents and trashed=false";
        string url = $"{GoogleEndpoints.Api}files?q={Uri.EscapeDataString(q)}&fields={Uri.EscapeDataString("files(" + FileFields + ")")}&pageSize=10&spaces=drive";
        var list = await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Get, url), DriveJsonContext.Default.DriveFileList, idempotent: true, ct).ConfigureAwait(false);
        return list?.Files.FirstOrDefault();
    }

    // ------------------------------------------------------------------ writes

    public async Task<DriveFile> CreateFolderAsync(string name, string parentId, CancellationToken ct)
    {
        var meta = new DriveCreateRequest { Name = name, MimeType = DriveMime.Folder, Parents = [parentId] };
        return (await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{GoogleEndpoints.Api}files?fields={Uri.EscapeDataString(FileFields)}")
        {
            Content = JsonContent(meta),
        }, DriveJsonContext.Default.DriveFile, idempotent: false, ct))!;
    }

    /// <summary>files.create with parents=[folderId] (multipart, or resumable for large content).</summary>
    public async Task<DriveFile> CreateFileAsync(string name, string folderId, string mimeType, ReadOnlyMemory<byte> content, string uploadId, CancellationToken ct)
    {
        var meta = new DriveCreateRequest
        {
            Name = name,
            MimeType = mimeType,
            Parents = [folderId],
            AppProperties = new() { ["folioUploadId"] = uploadId },
        };
        if (content.Length >= ResumableThreshold)
            return await ResumableAsync(HttpMethod.Post, $"{GoogleEndpoints.Upload}files?uploadType=resumable&fields={Uri.EscapeDataString(FileFields)}", meta, mimeType, content, ct).ConfigureAwait(false);
        return (await SendJsonAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{GoogleEndpoints.Upload}files?uploadType=multipart&fields={Uri.EscapeDataString(FileFields)}")
        {
            Content = Multipart(meta, mimeType, content),
        }, DriveJsonContext.Default.DriveFile, idempotent: false, ct))!;
    }

    /// <summary>Replaces the content of an existing file (same id).</summary>
    public async Task<DriveFile> UpdateContentAsync(string id, string mimeType, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        string fields = Uri.EscapeDataString(FileFields);
        if (content.Length >= ResumableThreshold)
            return await ResumableAsync(HttpMethod.Patch, $"{GoogleEndpoints.Upload}files/{Uri.EscapeDataString(id)}?uploadType=resumable&fields={fields}&supportsAllDrives=true", null, mimeType, content, ct).ConfigureAwait(false);
        return (await SendJsonAsync(() =>
        {
            var c = new ReadOnlyMemoryContent(content);
            c.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            return new HttpRequestMessage(HttpMethod.Patch, $"{GoogleEndpoints.Upload}files/{Uri.EscapeDataString(id)}?uploadType=media&fields={fields}&supportsAllDrives=true") { Content = c };
        }, DriveJsonContext.Default.DriveFile, idempotent: true, ct))!;
    }

    private async Task<DriveFile> ResumableAsync(HttpMethod method, string url, DriveCreateRequest? meta, string mimeType, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        // 1. Open a session (its URI is the resumable target; it needs no further auth refreshes in practice, but we send the token anyway).
        string session;
        using (var resp = await SendAsync(() =>
        {
            var req = new HttpRequestMessage(method, url) { Content = meta is null ? new StringContent("", Encoding.UTF8, "application/json") : JsonContent(meta) };
            req.Headers.Add("X-Upload-Content-Type", mimeType);
            req.Headers.Add("X-Upload-Content-Length", content.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return req;
        }, idempotent: meta is null, ct).ConfigureAwait(false))
        {
            await EnsureSuccess(resp, ct).ConfigureAwait(false);
            session = resp.Headers.Location?.ToString() ?? throw new DriveApiException(resp.StatusCode, "Resumable session without Location.");
        }

        // 2. Send chunks; after a failure ask the server how much it has and continue from there.
        long sent = 0;
        int failures = 0;
        while (true)
        {
            long end = Math.Min(content.Length, sent + ChunkSize);
            HttpResponseMessage resp;
            try
            {
                var chunk = new ReadOnlyMemoryContent(content[(int)sent..(int)end]);
                chunk.Headers.ContentRange = new ContentRangeHeaderValue(sent, end - 1, content.Length);
                chunk.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
                using var req = new HttpRequestMessage(HttpMethod.Put, session) { Content = chunk };
                resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (++failures < MaxAttempts)
            {
                await Delay(failures, ct).ConfigureAwait(false);
                sent = await QueryResumeOffsetAsync(session, content.Length, ct).ConfigureAwait(false);
                if (sent < 0) return (await GetCompletedAsync(session, content.Length, ct).ConfigureAwait(false))!;
                continue;
            }
            using (resp)
            {
                if ((int)resp.StatusCode == 308)
                {
                    sent = NextOffset(resp);
                    continue;
                }
                if ((int)resp.StatusCode >= 500 && ++failures < MaxAttempts)
                {
                    await Delay(failures, ct).ConfigureAwait(false);
                    sent = await QueryResumeOffsetAsync(session, content.Length, ct).ConfigureAwait(false);
                    if (sent < 0) return (await GetCompletedAsync(session, content.Length, ct).ConfigureAwait(false))!;
                    continue;
                }
                await EnsureSuccess(resp, ct).ConfigureAwait(false);
                return (await ReadJson(resp, DriveJsonContext.Default.DriveFile, ct).ConfigureAwait(false))!;
            }
        }
    }

    private static long NextOffset(HttpResponseMessage resp)
    {
        // "Range: bytes=0-1234" → next byte 1235; no Range header → nothing stored yet.
        if (resp.Headers.TryGetValues("Range", out var values))
        {
            string v = values.First();
            int dash = v.LastIndexOf('-');
            if (dash > 0 && long.TryParse(v[(dash + 1)..], out long last)) return last + 1;
        }
        return 0;
    }

    /// <summary>Bytes the session already has, or -1 when the upload is complete.</summary>
    private async Task<long> QueryResumeOffsetAsync(string session, long total, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent([]) };
        req.Content.Headers.ContentRange = ContentRangeHeaderValue.Parse($"bytes */{total}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode == 308) return NextOffset(resp);
        if (resp.IsSuccessStatusCode) return -1;
        throw await ToException(resp, ct).ConfigureAwait(false);
    }

    private async Task<DriveFile?> GetCompletedAsync(string session, long total, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent([]) };
        req.Content.Headers.ContentRange = ContentRangeHeaderValue.Parse($"bytes */{total}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccess(resp, ct).ConfigureAwait(false);
        return await ReadJson(resp, DriveJsonContext.Default.DriveFile, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ plumbing

    private static StringContent JsonContent(DriveCreateRequest meta)
        => new(JsonSerializer.Serialize(meta, DriveJsonContext.Default.DriveCreateRequest), Encoding.UTF8, "application/json");

    private static MultipartContent Multipart(DriveCreateRequest meta, string mimeType, ReadOnlyMemory<byte> content)
    {
        var multi = new MultipartContent("related", "folio_" + Guid.NewGuid().ToString("N"));
        multi.Add(JsonContent(meta));
        var media = new ReadOnlyMemoryContent(content);
        media.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
        multi.Add(media);
        return multi;
    }

    private async Task<T?> SendJsonAsync<T>(Func<HttpRequestMessage> build, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, bool idempotent, CancellationToken ct)
    {
        using var resp = await SendAsync(build, idempotent, ct).ConfigureAwait(false);
        await EnsureSuccess(resp, ct).ConfigureAwait(false);
        return await ReadJson(resp, type, ct).ConfigureAwait(false);
    }

    private async Task<byte[]> SendBytesAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        using var resp = await SendAsync(build, idempotent: true, ct).ConfigureAwait(false);
        await EnsureSuccess(resp, ct).ConfigureAwait(false);
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private static async Task<T?> ReadJson<T>(HttpResponseMessage resp, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct)
    {
        await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(s, type, ct).ConfigureAwait(false);
    }

    /// <summary>Sends with auth; refreshes the token once on 401 and retries transient failures when allowed.</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, bool idempotent, CancellationToken ct)
    {
        bool refreshed = false;
        for (int attempt = 0; ; attempt++)
        {
            string token = await _tokens.GetAccessTokenAsync(false, ct).ConfigureAwait(false);
            var req = build();
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (idempotent && attempt + 1 < MaxAttempts)
            {
                req.Dispose();
                await Delay(attempt, ct).ConfigureAwait(false);
                continue;
            }
            if (resp.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
            {
                resp.Dispose();
                req.Dispose();
                refreshed = true;
                _tokens.Invalidate();
                await _tokens.GetAccessTokenAsync(true, ct).ConfigureAwait(false);
                attempt--;
                continue;
            }
            if (idempotent && attempt + 1 < MaxAttempts && ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500))
            {
                resp.Dispose();
                req.Dispose();
                await Delay(attempt, ct).ConfigureAwait(false);
                continue;
            }
            return resp;
        }
    }

    private static async Task EnsureSuccess(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        throw await ToException(resp, ct).ConfigureAwait(false);
    }

    private static async Task<Exception> ToException(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.StatusCode == HttpStatusCode.Unauthorized) return new DriveAuthException("Google 로그인이 만료되었습니다. 다시 로그인하세요.");
        string message = resp.ReasonPhrase ?? resp.StatusCode.ToString();
        try
        {
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (body.Length > 0 && JsonSerializer.Deserialize(body, DriveJsonContext.Default.DriveErrorBody)?.Error?.Message is { } m) message = m;
        }
        catch (JsonException) { }
        return new DriveApiException(resp.StatusCode, message);
    }
}
