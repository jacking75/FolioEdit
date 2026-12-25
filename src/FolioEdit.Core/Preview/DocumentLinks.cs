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
    /// <summary>HTTP(S) URL on another host.</summary>
    External,
    /// <summary>mailto: link (also handed to the system after confirmation).</summary>
    Mail,
    /// <summary>Anything else (javascript:, file:, data: in links, ...): never followed.</summary>
    Blocked,
}

public enum ExternalLinkAction { Block, Confirm, Open }

public enum NavigationAction
{
    /// <summary>The page's own load (or same-document navigation): let it proceed.</summary>
    Allow,
    /// <summary>Jump to an anchor of the current page.</summary>
    ScrollToAnchor,
    /// <summary>A file in the document folder: open it in FolioEdit instead of navigating.</summary>
    OpenLocal,
    /// <summary>A user-initiated link to hand to the system.</summary>
    External,
    Block,
}

/// <summary>Link, asset and request decisions for the preview and the HTML viewer (WebView2-free, unit-tested).</summary>
public static partial class DocumentLinks
{
    /// <summary>Virtual host mapped to the document's folder (".example" names never resolve on the network).</summary>
    public const string DocumentHost = "doc.folioedit.example";
    public const string DocumentOrigin = "https://" + DocumentHost + "/";
    private const string PreviewHost = "preview.folioedit.example";
    public const string PreviewOrigin = "https://" + PreviewHost + "/";

    // Insert the base after the doctype and opening tags so standards mode is preserved.
    [GeneratedRegex("""\A\s*(?:(?:<!--.*?-->|<!doctype\s[^>]*>|<(?:html|head)\b(?:[^"'<>]|"[^"]*"|'[^']*')*>)\s*)*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex HtmlStart();

    public static string HtmlWithBase(string html, string name)
        => html.Insert(HtmlStart().Match(html).Length, $"<base href=\"{DocumentOrigin}{Uri.EscapeDataString(name)}\">");

    [GeneratedRegex("""(?<![\w@/])(?:https?://|www\.)[^\s<>"'«»“”‘’\x60\\]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebLink();

    /// <summary>Scintilla positions are byte offsets, including on lines containing multibyte characters.</summary>
    public static string? WebLinkAt(ReadOnlySpan<byte> line, int byteOffset, bool clippedLeft = false, bool clippedRight = false)
    {
        if ((uint)byteOffset >= (uint)line.Length) return null;
        int index = Encoding.UTF8.GetCharCount(line[..byteOffset]);
        string text = Encoding.UTF8.GetString(line);
        foreach (var match in WebLink().EnumerateMatches(text))
        {
            if (match.Index > index) break;
            int end = match.Index + match.Length;
            if (end <= index || (clippedLeft && match.Index == 0) || (clippedRight && end == text.Length)) continue;
            var link = text.AsSpan(match.Index, match.Length);
            int parens = link.Count(')') - link.Count('(');
            int brackets = link.Count(']') - link.Count('[');
            while (!link.IsEmpty && (".,;:!?}。！？、，".Contains(link[^1])
                || (link[^1] == ')' && parens-- > 0) || (link[^1] == ']' && brackets-- > 0)))
                link = link[..^1];
            if (index >= match.Index + link.Length) return null;
            string url = link.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? string.Concat("https://", link) : link.ToString();
            return IsWebUrl(url) ? url : null;
        }
        return null;
    }

    private static bool IsWebUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && uri.Scheme is "https" or "http" && uri.Host.Length > 0 && uri.UserInfo.Length == 0
           && !uri.Host.Equals(DocumentHost, StringComparison.OrdinalIgnoreCase)
           && !uri.Host.Equals(PreviewHost, StringComparison.OrdinalIgnoreCase);

    public static ExternalLinkAction ExternalAction(string url, bool markdownPreview)
    {
        if (IsWebUrl(url)) return markdownPreview ? ExternalLinkAction.Open : ExternalLinkAction.Confirm;
        return Classify(url) == LinkKind.Mail ? ExternalLinkAction.Confirm : ExternalLinkAction.Block;
    }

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
        if (Path.IsPathRooted(path) || path.Contains(':')) return null;
        try
        {
            string root = Path.GetFullPath(folder);
            string full = Path.GetFullPath(Path.Combine(root, path));
            string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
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
            // Fragment links in HTML resolve against its local asset base.
            if (pageUrl?.StartsWith(PreviewOrigin, StringComparison.OrdinalIgnoreCase) == true && IsDocumentUrl(uri))
                pageUrl = DocumentOrigin + pageUrl[PreviewOrigin.Length..];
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
