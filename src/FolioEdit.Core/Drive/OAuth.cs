using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FolioEdit.Core.Drive;

public static class GoogleEndpoints
{
    public const string Authorize = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string Token = "https://oauth2.googleapis.com/token";
    public const string Revoke = "https://oauth2.googleapis.com/revoke";
    public const string Api = "https://www.googleapis.com/drive/v3/";
    public const string Upload = "https://www.googleapis.com/upload/drive/v3/";
    /// <summary>Only files the user opened or created with this app.</summary>
    public const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";
}

/// <summary>PKCE (RFC 7636, S256).</summary>
public sealed record Pkce(string Verifier, string Challenge)
{
    public static Pkce Create()
    {
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return new Pkce(verifier, ChallengeOf(verifier));
    }

    public static string ChallengeOf(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Base64Url(ReadOnlySpan<byte> data)
        => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NewState() => Base64Url(RandomNumberGenerator.GetBytes(16));
}

public static class OAuthRequests
{
    public static string AuthorizationUrl(string clientId, string redirectUri, Pkce pkce, string state, string? loginHint = null)
    {
        var sb = new StringBuilder(GoogleEndpoints.Authorize);
        sb.Append("?response_type=code");
        sb.Append("&client_id=").Append(Uri.EscapeDataString(clientId));
        sb.Append("&redirect_uri=").Append(Uri.EscapeDataString(redirectUri));
        sb.Append("&scope=").Append(Uri.EscapeDataString("openid email " + GoogleEndpoints.DriveFileScope));
        sb.Append("&code_challenge=").Append(pkce.Challenge);
        sb.Append("&code_challenge_method=S256");
        sb.Append("&state=").Append(Uri.EscapeDataString(state));
        sb.Append("&access_type=offline&prompt=consent");
        if (!string.IsNullOrEmpty(loginHint)) sb.Append("&login_hint=").Append(Uri.EscapeDataString(loginHint));
        return sb.ToString();
    }

    public static HttpRequestMessage CodeExchange(DriveClientConfig config, string code, string verifier, string redirectUri)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("code", code),
            new("code_verifier", verifier),
            new("redirect_uri", redirectUri),
            new("client_id", config.ClientId),
        };
        if (!string.IsNullOrEmpty(config.ClientSecret)) form.Add(new("client_secret", config.ClientSecret));
        return new HttpRequestMessage(HttpMethod.Post, GoogleEndpoints.Token) { Content = new FormUrlEncodedContent(form) };
    }

    public static HttpRequestMessage Refresh(DriveClientConfig config, string refreshToken)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "refresh_token"),
            new("refresh_token", refreshToken),
            new("client_id", config.ClientId),
        };
        if (!string.IsNullOrEmpty(config.ClientSecret)) form.Add(new("client_secret", config.ClientSecret));
        return new HttpRequestMessage(HttpMethod.Post, GoogleEndpoints.Token) { Content = new FormUrlEncodedContent(form) };
    }
}

public sealed record AuthorizationResponse(string? Code, string? State, string? Error);

/// <summary>
/// Loopback redirect receiver (RFC 8252): a raw TCP listener on 127.0.0.1 with a port from the
/// development range; no http.sys URL reservation is needed.
/// </summary>
public sealed class LoopbackRedirectListener : IDisposable
{
    public const int FirstPort = 25001;
    public const int LastPort = 25199;

    private readonly TcpListener _listener;

    public int Port { get; }
    public string RedirectUri => $"http://127.0.0.1:{Port}/";

    private LoopbackRedirectListener(TcpListener listener, int port)
    {
        _listener = listener;
        Port = port;
    }

    /// <summary>Binds the first free port in the range (random start to avoid collisions between instances).</summary>
    public static LoopbackRedirectListener Start(int first = FirstPort, int last = LastPort)
    {
        int count = last - first + 1;
        int offset = Random.Shared.Next(count);
        for (int i = 0; i < count; i++)
        {
            int port = first + (offset + i) % count;
            var l = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try
            {
                l.Start(1);
                return new LoopbackRedirectListener(l, port);
            }
            catch (SocketException)
            {
                l.Dispose();
            }
        }
        throw new IOException($"No free TCP port in {first}-{last} for the sign-in redirect.");
    }

    /// <summary>Waits for the browser's redirect and answers it with a short page.</summary>
    public async Task<AuthorizationResponse> WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            using var stream = client.GetStream();
            string? target = await ReadRequestTargetAsync(stream, ct).ConfigureAwait(false);
            if (target is null || target.StartsWith("/favicon", StringComparison.Ordinal))
            {
                await WriteAsync(stream, 404, "", ct).ConfigureAwait(false);
                continue;
            }
            var query = ParseQuery(target);
            query.TryGetValue("code", out string? code);
            query.TryGetValue("state", out string? state);
            query.TryGetValue("error", out string? error);
            if (code is null && error is null)
            {
                await WriteAsync(stream, 404, "", ct).ConfigureAwait(false);
                continue;
            }
            string page = error is null
                ? "<p>FolioEdit 로그인이 끝났습니다. 이 창을 닫고 앱으로 돌아가세요.</p>"
                : "<p>FolioEdit 로그인이 취소되었거나 실패했습니다. 이 창을 닫으세요.</p>";
            await WriteAsync(stream, 200, "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>FolioEdit</title></head><body style=\"font:15px 'Segoe UI','Malgun Gothic',sans-serif;padding:40px\">" + page + "</body></html>", ct).ConfigureAwait(false);
            return new AuthorizationResponse(code, state, error);
        }
    }

    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
            if (buffer.AsSpan(0, total).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        string head = Encoding.ASCII.GetString(buffer, 0, total);
        int eol = head.IndexOf("\r\n", StringComparison.Ordinal);
        string line = eol < 0 ? head : head[..eol];
        var parts = line.Split(' ');
        return parts.Length >= 2 && parts[0] == "GET" ? parts[1] : null;
    }

    public static Dictionary<string, string> ParseQuery(string target)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        int q = target.IndexOf('?');
        if (q < 0) return result;
        foreach (string pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            string value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result[key] = value;
        }
        return result;
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string body, CancellationToken ct)
    {
        byte[] content = Encoding.UTF8.GetBytes(body);
        string reason = status == 200 ? "OK" : "Not Found";
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {content.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        await stream.WriteAsync(content, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _listener.Dispose();
}

/// <summary>Persists refresh tokens (the app protects them with DPAPI, tests keep them in memory).</summary>
public interface ITokenStore
{
    string? LoadRefreshToken(string account);
    void SaveRefreshToken(string account, string? refreshToken);
}

public sealed class DriveAuthException(string message, bool needsSignIn = true) : Exception(message)
{
    /// <summary>The stored grant is gone (revoked/expired): the user must sign in again.</summary>
    public bool NeedsSignIn { get; } = needsSignIn;
}

/// <summary>Access token cache with refresh (thread-safe; one refresh at a time).</summary>
public sealed class TokenProvider
{
    private readonly HttpClient _http;
    private readonly DriveClientConfig _config;
    private readonly ITokenStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _access;
    private DateTimeOffset _expires;

    public string Account { get; }

    public TokenProvider(HttpClient http, DriveClientConfig config, ITokenStore store, string account, Func<DateTimeOffset>? clock = null)
    {
        _http = http;
        _config = config;
        _store = store;
        Account = account;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool HasGrant => _store.LoadRefreshToken(Account) is not null;

    /// <summary>Stores tokens from a code exchange.</summary>
    public void Accept(OAuthTokenResponse tokens)
    {
        if (tokens.RefreshToken is { } r) _store.SaveRefreshToken(Account, r);
        _access = tokens.AccessToken;
        _expires = _clock().AddSeconds(Math.Max(0, tokens.ExpiresIn - 60));
    }

    public async Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _access is not null && _clock() < _expires) return _access;
            string refresh = _store.LoadRefreshToken(Account) ?? throw new DriveAuthException("Google 계정에 로그인해야 합니다.");
            using var req = OAuthRequests.Refresh(_config, refresh);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            OAuthTokenResponse? tokens = null;
            try { tokens = JsonSerializer.Deserialize(body, DriveJsonContext.Default.OAuthTokenResponse); }
            catch (JsonException) { }
            if (!resp.IsSuccessStatusCode || tokens?.AccessToken is null)
            {
                if (tokens?.Error is "invalid_grant" or "unauthorized_client" || resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                {
                    _store.SaveRefreshToken(Account, null);
                    _access = null;
                    throw new DriveAuthException("Google 로그인이 만료되었습니다. 다시 로그인하세요.");
                }
                throw new HttpRequestException($"Token refresh failed ({(int)resp.StatusCode}).", null, resp.StatusCode);
            }
            Accept(tokens);
            return _access!;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate() => _access = null;
}
