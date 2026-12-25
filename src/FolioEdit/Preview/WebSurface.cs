using FolioEdit.Core.Preview;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace FolioEdit.Preview;

/// <summary>Where the shared WebView2 environment keeps its profile (set at startup; no WebView2 types here).</summary>
internal static class PreviewServices
{
    public static string? UserDataFolder { get; set; }
}

/// <summary>One shared CoreWebView2Environment for every preview/HTML view (created on first use).</summary>
internal static class WebViewEnvironment
{
    private static Task<CoreWebView2Environment>? s_env;

    public static Task<CoreWebView2Environment> GetAsync()
    {
        if (s_env is { IsFaulted: false, IsCanceled: false } env) return env;
        return s_env = CoreWebView2Environment.CreateAsync(null, PreviewServices.UserDataFolder);
    }
}

/// <summary>
/// A locked-down WebView2 control: scripts off (the host still injects its own), no host objects,
/// no new windows, downloads or permissions, and only the document folder or inline data may load.
/// </summary>
internal sealed class WebSurface : IDisposable
{
    private readonly WebView2 _web = new() { DefaultBackgroundColor = Color.Transparent };
    private CoreWebView2Environment? _env;
    private string? _mappedFolder;
    private TaskCompletionSource<bool>? _navigation;
    private ulong? _navigationId;
    private byte[]? _html;
    private Task? _initialization;

    public Control Control => _web;
    public bool Ready => _web.CoreWebView2 is not null;
    /// <summary>URL of the in-memory HTML document (null for Markdown).</summary>
    public string? PageUrl { get; private set; }

    /// <summary>A navigation the policy turned away from the page: (action, uri).</summary>
    public event Action<NavigationAction, string>? NavigationRedirected;
    public event Action? ZoomChanged;

    public double Zoom
    {
        get => _web.ZoomFactor;
        set => _web.ZoomFactor = Math.Clamp(value, 0.25, 5);
    }

    public Task InitAsync() => _initialization ??= InitializeAsync();

    private async Task InitializeAsync()
    {
        if (Ready) return;
        _env = await WebViewEnvironment.GetAsync();
        await _web.EnsureCoreWebView2Async(_env);
        var core = _web.CoreWebView2!;
        var s = core.Settings;
        s.IsScriptEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsZoomControlEnabled = true;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NewWindowRequested += OnNewWindow;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId == _navigationId) _navigation?.TrySetResult(e.IsSuccess);
        };
        _web.ZoomFactorChanged += (_, _) => ZoomChanged?.Invoke();
    }

    public void MapFolder(string? folder)
    {
        var core = _web.CoreWebView2!;
        if (string.Equals(folder, _mappedFolder, StringComparison.OrdinalIgnoreCase)) return;
        if (_mappedFolder is not null) core.ClearVirtualHostNameToFolderMapping(DocumentLinks.DocumentHost);
        _mappedFolder = null;
        if (folder is null || !Directory.Exists(folder)) return;
        core.SetVirtualHostNameToFolderMapping(DocumentLinks.DocumentHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);
        _mappedFolder = folder;
    }

    public Task<bool> LoadStringAsync(string html)
    {
        PageUrl = null;
        _html = null;
        var tcs = BeginNavigation();
        _web.CoreWebView2!.NavigateToString(html);
        return tcs.Task;
    }

    // Serve the current UTF-8 buffer as the main document. Relative resources still use
    // the folder mapping, and large pages do not go through NavigateToString.
    public Task<bool> LoadHtmlAsync(string name, string html)
    {
        PageUrl = DocumentLinks.PreviewOrigin + Uri.EscapeDataString(name);
        _html = System.Text.Encoding.UTF8.GetBytes(DocumentLinks.HtmlWithBase(html, name));
        var tcs = BeginNavigation();
        _web.CoreWebView2!.Navigate(PageUrl);
        return tcs.Task;
    }

    private TaskCompletionSource<bool> BeginNavigation()
    {
        _navigation?.TrySetResult(false);
        _navigationId = null;
        return _navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public async Task<string?> RunAsync(string script)
    {
        if (!Ready) return null;
        try { return await _web.CoreWebView2!.ExecuteScriptAsync(script); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException) { return null; }
    }

    public async Task<double> GetScrollYAsync()
    {
        string? r = await RunAsync("window.scrollY");
        return double.TryParse(r, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double y) ? y : 0;
    }

    public Task SetScrollYAsync(double y)
        => RunAsync("window.scrollTo(0," + y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + ");0");

    // ------------------------------------------------------------------ find

    /// <summary>Starts or continues an in-page search. Returns the match count, or -1 when the runtime lacks the Find API.</summary>
    public async Task<int> FindAsync(string term, bool matchCase, bool wholeWord, bool forward, bool restart)
    {
        if (!Ready || _env is null) return 0;
        try
        {
            var find = _web.CoreWebView2!.Find;
            if (restart)
            {
                var o = _env.CreateFindOptions();
                o.FindTerm = term;
                o.IsCaseSensitive = matchCase;
                o.ShouldMatchWord = wholeWord;
                o.ShouldHighlightAllMatches = true;
                o.SuppressDefaultFindDialog = true;
                await find.StartAsync(o);
            }
            else if (forward) find.FindNext();
            else find.FindPrevious();
            return find.MatchCount;
        }
        catch (Exception ex) when (ex is NotImplementedException or InvalidCastException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return -1;
        }
    }

    public void StopFind()
    {
        try { _web.CoreWebView2?.Find.Stop(); }
        catch (Exception ex) when (ex is NotImplementedException or InvalidCastException or System.Runtime.InteropServices.COMException) { }
    }

    // ------------------------------------------------------------------ policy

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_html is not null && e.ResourceContext == CoreWebView2WebResourceContext.Document
            && string.Equals(e.Request.Uri, PageUrl, StringComparison.OrdinalIgnoreCase))
        {
            e.Response = _env!.CreateWebResourceResponse(new MemoryStream(_html, writable: false), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            return;
        }
        if (DocumentLinks.IsAllowedRequest(e.Request.Uri)) return;
        e.Response = _env!.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var action = DocumentLinks.Navigation(e.Uri, PageUrl);
        // The host's own load (string pages report data:/about: URIs) is the only navigation allowed through.
        if (action == NavigationAction.Allow && _navigation is { Task.IsCompleted: false }
            && (PageUrl is null || string.Equals(e.Uri, PageUrl, StringComparison.OrdinalIgnoreCase)))
        {
            _navigationId = e.NavigationId;
            return;
        }
        e.Cancel = true;
        if (!e.IsUserInitiated) return;
        NavigationRedirected?.Invoke(action, e.Uri);
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!DocumentLinks.IsAllowedRequest(e.Uri)) e.Cancel = true;
    }

    private void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!e.IsUserInitiated) return;
        var action = DocumentLinks.Navigation(e.Uri, PageUrl);
        if (action != NavigationAction.Allow) NavigationRedirected?.Invoke(action, e.Uri);
    }

    public void Dispose()
    {
        _navigation?.TrySetResult(false);
        _web.Dispose();
    }
}
