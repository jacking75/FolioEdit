using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FolioEdit.Core;
using FolioEdit.Core.Drive;

namespace FolioEdit.Drive;

/// <summary>Refresh tokens protected with DPAPI (current user scope), one file per account.</summary>
internal sealed partial class DpapiTokenStore(string folder) : ITokenStore
{
    private string FileFor(string account)
    {
        var sb = new StringBuilder();
        foreach (char c in account) sb.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '@' ? c : '_');
        return Path.Combine(folder, sb + ".token");
    }

    public string? LoadRefreshToken(string account)
    {
        try
        {
            string f = FileFor(account);
            if (!File.Exists(f)) return null;
            byte[] plain = Unprotect(File.ReadAllBytes(f));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public void SaveRefreshToken(string account, string? refreshToken)
    {
        string f = FileFor(account);
        if (refreshToken is null)
        {
            try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return;
        }
        Directory.CreateDirectory(folder);
        byte[] data = Protect(Encoding.UTF8.GetBytes(refreshToken));
        Core.IO.AtomicFileWriter.Write(f, s => s.Write(data));
    }

    // ------------------------------------------------------------------ DPAPI (crypt32)

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public nint Data;
    }

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(ref DataBlob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref DataBlob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint mem);

    private static byte[] Protect(byte[] plain) => Transform(plain, protect: true);
    private static byte[] Unprotect(byte[] cipher) => Transform(cipher, protect: false);

    private static unsafe byte[] Transform(byte[] input, bool protect)
    {
        fixed (byte* p = input)
        {
            var blob = new DataBlob { Size = input.Length, Data = (nint)p };
            bool ok = protect
                ? CryptProtectData(ref blob, 0, 0, 0, 0, CRYPTPROTECT_UI_FORBIDDEN, out var output)
                : CryptUnprotectData(ref blob, 0, 0, 0, 0, CRYPTPROTECT_UI_FORBIDDEN, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                LocalFree(output.Data);
            }
        }
    }
}

/// <summary>
/// Drive entry point, created on the first Drive command only (nothing here runs at startup).
/// Holds the OAuth client settings, signed-in accounts and one <see cref="DriveDocuments"/> per account.
/// </summary>
internal sealed class DriveService : IDisposable
{
    private readonly DataPaths _paths;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(100) };
    private readonly DpapiTokenStore _tokens;
    private readonly Dictionary<string, DriveDocuments> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly DriveCache _cache;

    public DriveClientConfig Config { get; }
    public List<string> Accounts { get; }

    private DriveService(DataPaths paths, DriveClientConfig config)
    {
        _paths = paths;
        Config = config;
        _tokens = new DpapiTokenStore(Path.Combine(paths.Drive, "tokens"));
        _cache = new DriveCache(Path.Combine(paths.Drive, "cache"));
        Accounts = LoadAccounts();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("FolioEdit/1.0");
    }

    /// <summary>Manifest name of the developer's OAuth client embedded at build time (optional).</summary>
    public const string EmbeddedClientResource = "FolioEdit.drive-client.json";

    public DriveClientOrigin Origin { get; private set; }

    /// <summary>
    /// Null when no OAuth client is available. Order: data-folder override → embedded client.
    /// Called on the first Drive command only (never on the startup path).
    /// </summary>
    public static DriveService? TryCreate(DataPaths paths, out string? problem)
    {
        var r = DriveClientSource.Resolve(() => ReadFile(paths.DriveClientFile), ReadEmbedded);
        problem = r.Problem;
        return r.Config is { } c ? new DriveService(paths, c) { Origin = r.Origin } : null;
    }

    private static string? ReadFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } // present but unreadable
    }

    private static string? ReadEmbedded()
    {
        using var s = typeof(DriveService).Assembly.GetManifestResourceStream(EmbeddedClientResource);
        if (s is null) return null;
        using var reader = new StreamReader(s, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private string AccountsFile => Path.Combine(_paths.Drive, "accounts.json");

    private List<string> LoadAccounts()
    {
        try
        {
            if (!File.Exists(AccountsFile)) return [];
            var list = JsonSerializer.Deserialize(File.ReadAllText(AccountsFile), DriveJsonContext.Default.DriveAccountList)?.Accounts ?? [];
            return list.Where(a => _tokens.LoadRefreshToken(a) is not null).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void SaveAccounts()
    {
        Directory.CreateDirectory(_paths.Drive);
        var list = new DriveAccountList { Accounts = Accounts };
        Core.IO.AtomicFileWriter.Write(AccountsFile, s => JsonSerializer.Serialize(s, list, DriveJsonContext.Default.DriveAccountList));
    }

    public DriveDocuments For(string account)
    {
        if (_documents.TryGetValue(account, out var d)) return d;
        var tokens = new TokenProvider(_http, Config, _tokens, account);
        d = new DriveDocuments(new DriveClient(_http, tokens), _cache);
        _documents[account] = d;
        return d;
    }

    /// <summary>System browser + loopback redirect + PKCE. Returns the signed-in account (e-mail).</summary>
    public async Task<string> SignInAsync(string? loginHint, CancellationToken ct)
    {
        using var listener = LoopbackRedirectListener.Start();
        var pkce = Pkce.Create();
        string state = Pkce.NewState();
        string url = OAuthRequests.AuthorizationUrl(Config.ClientId, listener.RedirectUri, pkce, state, loginHint);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var response = await listener.WaitAsync(timeout.Token);
        if (response.Error is { } error) throw new DriveAuthException("로그인이 취소되었습니다 (" + error + ").");
        if (response.State != state || response.Code is null) throw new DriveAuthException("로그인 응답이 올바르지 않습니다.");

        using var req = OAuthRequests.CodeExchange(Config, response.Code, pkce.Verifier, listener.RedirectUri);
        using var resp = await _http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        var tokens = JsonSerializer.Deserialize(body, DriveJsonContext.Default.OAuthTokenResponse);
        if (!resp.IsSuccessStatusCode || tokens?.AccessToken is null)
            throw new DriveAuthException("토큰을 받지 못했습니다: " + (tokens?.ErrorDescription ?? tokens?.Error ?? resp.StatusCode.ToString()));

        // Find out who signed in with a throw-away provider, then keep the refresh token under that account.
        var temp = new TokenProvider(_http, Config, new NullTokenStore(), "__new__");
        temp.Accept(tokens);
        var about = await new DriveClient(_http, temp).GetAboutAsync(ct);
        string account = about.User?.EmailAddress ?? throw new DriveAuthException("계정 정보를 확인할 수 없습니다.");
        if (tokens.RefreshToken is null && _tokens.LoadRefreshToken(account) is null)
            throw new DriveAuthException("갱신 토큰을 받지 못했습니다. 다시 로그인하세요.");
        _documents.Remove(account);
        var provider = new TokenProvider(_http, Config, _tokens, account);
        provider.Accept(tokens);
        _documents[account] = new DriveDocuments(new DriveClient(_http, provider), _cache);
        if (!Accounts.Contains(account, StringComparer.OrdinalIgnoreCase)) Accounts.Add(account);
        SaveAccounts();
        return account;
    }

    public void SignOut(string account)
    {
        _tokens.SaveRefreshToken(account, null);
        _documents.Remove(account);
        Accounts.RemoveAll(a => string.Equals(a, account, StringComparison.OrdinalIgnoreCase));
        SaveAccounts();
    }

    /// <summary>Writes downloaded/exported text that has no cache entry (exported Google Docs copies).</summary>
    public string StoreExport(byte[] content, string name)
    {
        string dir = Path.Combine(_paths.Drive, "exports");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(name));
        Core.IO.AtomicFileWriter.Write(path, s => s.Write(content));
        return path;
    }

    public void Dispose() => _http.Dispose();

    private sealed class NullTokenStore : ITokenStore
    {
        private string? _token;
        public string? LoadRefreshToken(string account) => _token;
        public void SaveRefreshToken(string account, string? refreshToken) => _token = refreshToken;
    }
}
