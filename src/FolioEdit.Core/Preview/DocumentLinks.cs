using System.Text;
using System.Text.RegularExpressions;

namespace FolioEdit.Core.Preview;

public enum LinkKind
{
    Empty,
    /// <summary>"#id" inside the same document.</summary>
    Anchor,
    /// <summary>Relative path resolved against the document folder.</summary>
    Relative,
    /// <summary>http/https URL on another host: opened in the default browser after confirmation.</summary>
    External,
    /// <summary>mailto: link (also handed to the system after confirmation).</summary>
    Mail,
    /// <summary>Anything else (javascript:, file:, data: in links, ...): never followed.</summary>
    Blocked,
}

public enum NavigationAction
{
    /// <summary>The page's own load (or same-document navigation): let it proceed.</summary>
    Allow,
    /// <summary>Jump to an anchor of the current page.</summary>
    ScrollToAnchor,
    /// <summary>A file in the document folder: open it in FolioEdit instead of navigating.</summary>
    OpenLocal,
    /// <summary>Ask, then open in the default browser.</summary>
    External,
    Block,
}

/// <summary>Link, asset and request decisions for the preview and the HTML viewer (WebView2-free, unit-tested).</summary>
public static partial class DocumentLinks
{
    /// <summary>Virtual host mapped to the document's folder (".example" names never resolve on the network).</summary>
    public const string DocumentHost = "doc.folioedit.example";
    public const string DocumentOrigin = "https://" + DocumentHost + "/";

    public static LinkKind Classify(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return LinkKind.Empty;
        url = url.Trim();
        if (url[0] == '#') return LinkKind.Anchor;
        int colon = url.IndexOf(':');
        int slash = url.IndexOfAny(['/', '\\', '?', '#']);
        bool hasScheme = colon > 0 && (slash < 0 || colon < slash);
        if (hasScheme && colon == 1) hasScheme = false; // "C:\..." is a drive path, not a scheme (blocked below as rooted)
        if (!hasScheme)
        {
            if (url.StartsWith("//", StringComparison.Ordinal) || url.StartsWith('\\') || url.StartsWith('/') || (colon == 1)) return LinkKind.Blocked;
            return LinkKind.Relative;
        }
        string scheme = url[..colon].ToLowerInvariant();
        return scheme switch
        {
            "http" or "https" => IsDocumentUrl(url) ? LinkKind.Relative : LinkKind.External,
            "mailto" => LinkKind.Mail,
            _ => LinkKind.Blocked,
        };
    }

    private static bool IsDocumentUrl(string url)
        => url.StartsWith(DocumentOrigin, StringComparison.OrdinalIgnoreCase);

    /// <summary>Turns a relative link into an absolute URL on the document host, keeping query and fragment.</summary>
    public static string ToVirtualUrl(string relative)
    {
        if (IsDocumentUrl(relative)) return relative;
        string path = relative.Replace('\\', '/');
        string tail = "";
        int cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) { tail = path[cut..]; path = path[..cut]; }
        var sb = new StringBuilder(DocumentOrigin);
        bool first = true;
        foreach (string seg in path.Split('/'))
        {
            if (seg is "" or ".") continue;
            if (!first) sb.Append('/');
            first = false;
            sb.Append(Uri.EscapeDataString(Uri.UnescapeDataString(seg)));
        }
        return sb.Append(tail).ToString();
    }

    /// <summary>
    /// Local file for a relative link or a document-host URL; null when it points outside the
    /// document folder (the virtual host only serves that folder).
    /// </summary>
    public static string? ResolveLocal(string folder, string url)
    {
        string path = IsDocumentUrl(url) ? url[DocumentOrigin.Length..] : url;
        int cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) path = path[..cut];
        if (path.Length == 0) return null;
        path = Uri.UnescapeDataString(path).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(path)) return null;
        string root = Path.GetFullPath(folder);
        string full = Path.GetFullPath(Path.Combine(root, path));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>
    /// Network policy: only the document host and inline data may load. Everything else
    /// (remote servers, file:, other hosts) is refused by the WebResourceRequested filter.
    /// </summary>
    public static bool IsAllowedRequest(string uri)
    {
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return true;
        if (uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return true;
        return IsDocumentUrl(uri);
    }

    /// <summary>Decides what a navigation started by the page should do.</summary>
    /// <param name="uri">Target of the navigation.</param>
    /// <param name="pageUrl">URL of the page being shown (null for string-loaded preview pages).</param>
    public static NavigationAction Navigation(string uri, string? pageUrl)
    {
        int hash = uri.IndexOf('#');
        if (hash >= 0)
        {
            string target = uri[..hash];
            if (target.Length == 0 || target.Equals("about:blank", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || (pageUrl is not null && string.Equals(StripFragment(pageUrl), target, StringComparison.OrdinalIgnoreCase)))
                return NavigationAction.ScrollToAnchor;
        }
        if (pageUrl is not null && string.Equals(StripFragment(pageUrl), uri, StringComparison.OrdinalIgnoreCase)) return NavigationAction.Allow;
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            return NavigationAction.Allow;
        return Classify(uri) switch
        {
            LinkKind.Relative => NavigationAction.OpenLocal,
            LinkKind.External or LinkKind.Mail => NavigationAction.External,
            _ => NavigationAction.Block,
        };
    }

    public static string? AnchorOf(string uri)
    {
        int hash = uri.IndexOf('#');
        return hash < 0 || hash == uri.Length - 1 ? null : Uri.UnescapeDataString(uri[(hash + 1)..]);
    }

    private static string StripFragment(string url)
    {
        int hash = url.IndexOf('#');
        return hash < 0 ? url : url[..hash];
    }

    [GeneratedRegex("""<(?:img|script|link|source|video|audio|iframe|embed|track)\b[^>]*?\s(?:src|href)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""", RegexOptions.IgnoreCase)]
    private static partial Regex AssetRef();

    /// <summary>Relative assets (images, styles, scripts, media) referenced by an HTML page that do not exist.</summary>
    public static IReadOnlyList<string> FindMissingAssets(string html, string folder)
    {
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AssetRef().Matches(html))
        {
            string url = System.Net.WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
            if (Classify(url) != LinkKind.Relative || !seen.Add(url)) continue;
            if (ResolveLocal(folder, url) is not { } path || !File.Exists(path)) missing.Add(url);
        }
        return missing;
    }

    /// <summary>JavaScript string literal (for host-injected scripts).</summary>
    public static string JsString(string s)
    {
        var sb = new StringBuilder(s.Length + 16).Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '<': sb.Append("\\u003c"); break;
                case '\u2028': sb.Append("\\u2028"); break;
                case '\u2029': sb.Append("\\u2029"); break;
                default:
                    if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
