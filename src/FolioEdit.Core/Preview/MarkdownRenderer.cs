using System.Globalization;
using System.Net;
using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FolioEdit.Core.Preview;

public sealed record MarkdownHeading(int Level, string Text, string Id, int Line);

public sealed record MarkdownRenderResult(string BodyHtml, IReadOnlyList<MarkdownHeading> Headings, IReadOnlyList<string> MissingAssets);

/// <summary>
/// Markdown → HTML body for the preview. Markdig is touched only from here, so the assembly loads
/// the first time something is rendered. The pipeline is built once and shared (thread-safe).
/// </summary>
public static class MarkdownRenderer
{
    /// <summary>Headings needed before a table of contents is shown above the text.</summary>
    public const int TocMinHeadings = 3;

    private static readonly Lazy<MarkdownPipeline> s_pipeline = new(() => new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoIdentifiers(Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub)
        .UseAutoLinks()
        .UseEmphasisExtras()
        .Build());

    /// <param name="markdown">Source text.</param>
    /// <param name="documentFolder">Folder used to check relative images (null for unsaved documents).</param>
    public static MarkdownRenderResult Render(string markdown, string? documentFolder, bool toc = true)
    {
        var pipeline = s_pipeline.Value;
        var doc = Markdown.Parse(markdown, pipeline);

        // Source line of each block for scroll sync (0-based, like the editor).
        foreach (var block in doc.Descendants<Block>())
        {
            if (block is ListBlock or ListItemBlock or LinkReferenceDefinitionGroup or LinkReferenceDefinition) continue;
            if (block.Parent is not (MarkdownDocument or ListItemBlock or QuoteBlock)) continue;
            block.GetAttributes().AddProperty("data-line", block.Line.ToString(CultureInfo.InvariantCulture));
        }

        var missing = new List<string>();
        foreach (var link in doc.Descendants<LinkInline>())
        {
            string? url = link.Url;
            switch (DocumentLinks.Classify(url))
            {
                case LinkKind.Relative:
                    if (link.IsImage && documentFolder is not null
                        && (DocumentLinks.ResolveLocal(documentFolder, url!) is not { } p || !File.Exists(p))
                        && !missing.Contains(url!))
                        missing.Add(url!);
                    link.Url = DocumentLinks.ToVirtualUrl(url!);
                    break;
                case LinkKind.Blocked:
                    link.Url = "#";
                    break;
            }
        }

        var headings = new List<MarkdownHeading>();
        foreach (var h in doc.Descendants<HeadingBlock>())
        {
            string id = h.TryGetAttributes()?.Id ?? "";
            headings.Add(new MarkdownHeading(h.Level, PlainText(h.Inline), id, h.Line));
        }

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        if (toc && headings.Count >= TocMinHeadings) WriteToc(writer, headings);
        var renderer = new HtmlRenderer(writer);
        pipeline.Setup(renderer);
        renderer.Render(doc);
        writer.Flush();
        return new MarkdownRenderResult(writer.ToString(), headings, missing);
    }

    private static void WriteToc(TextWriter w, List<MarkdownHeading> headings)
    {
        int min = headings.Min(h => h.Level);
        w.Write("<nav class=\"toc\"><details open><summary>목차</summary><ul>");
        foreach (var h in headings)
        {
            if (h.Id.Length == 0) continue;
            w.Write("<li class=\"toc-l");
            w.Write(Math.Min(6, h.Level - min + 1).ToString(CultureInfo.InvariantCulture));
            w.Write("\"><a href=\"#");
            w.Write(WebUtility.HtmlEncode(h.Id));
            w.Write("\">");
            w.Write(WebUtility.HtmlEncode(h.Text));
            w.Write("</a></li>");
        }
        w.Write("</ul></details></nav>\n");
    }

    private static string PlainText(ContainerInline? inline)
    {
        if (inline is null) return "";
        var sb = new StringBuilder();
        foreach (var node in inline.Descendants<Inline>())
        {
            if (node is LiteralInline lit) sb.Append(lit.Content.ToString());
            else if (node is CodeInline code) sb.Append(code.Content);
        }
        return sb.ToString();
    }
}

/// <summary>The fixed page around a rendered body (styles follow the mockup's reading view).</summary>
public static class PreviewPage
{
    public static string Shell(string bodyHtml, int fontSizePx, bool dark)
    {
        var sb = new StringBuilder(bodyHtml.Length + 4096);
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\">");
        sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src ")
          .Append(DocumentLinks.DocumentOrigin).Append(" data:; media-src ").Append(DocumentLinks.DocumentOrigin)
          .Append("; style-src 'unsafe-inline'; font-src data:\">");
        sb.Append("<style>").Append(Css(fontSizePx, dark)).Append("</style></head><body>");
        sb.Append(bodyHtml);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    public static string Css(int fontSizePx, bool dark)
    {
        string paper = dark ? "#1f2a2b" : "#fffcf5", text = dark ? "#d6e2dc" : "#33443b", head = dark ? "#cde6d6" : "#1b3c30",
               h2 = dark ? "#bcd9c7" : "#284637", rule = dark ? "#3c4d4a" : "#cfd7c6", quoteBg = dark ? "#26352f" : "#eaf1e5",
               quoteText = dark ? "#b6cfbf" : "#355641", code = dark ? "#2c3a39" : "#e6ebdf", cell = dark ? "#3c4d4a" : "#d6decc",
               th = dark ? "#283736" : "#eaf0e3", link = dark ? "#7cc7ad" : "#087463", marker = dark ? "#6fbf93" : "#368361";
        return $$"""
            html{background:{{paper}}}
            body{margin:0;padding:clamp(18px,2.9vw,46px);background:{{paper}};font:{{fontSizePx}}px/1.78 "Segoe UI","Malgun Gothic",sans-serif;color:{{text}};overflow-wrap:break-word}
            h1{margin:0 0 17px;padding:0 0 17px;border-bottom:1px solid {{rule}};color:{{head}};font-size:2.1em;letter-spacing:-1px;line-height:1.3}
            h2{margin:23px 0 9px;color:{{h2}};font-size:1.2em} h3{font-size:1.1em} h4,h5,h6{font-size:1em}
            p{margin:8px 0} ul,ol{padding-left:20px;margin:7px 0} li{margin:3px 0} li::marker{color:{{marker}}}
            li.task-list-item{list-style:none;margin-left:-18px} li.task-list-item input{margin-right:6px}
            blockquote{margin:16px 0;padding:10px 14px;border-left:3px solid #69a381;background:{{quoteBg}};color:{{quoteText}}}
            code{font:.92em Consolas,"Malgun Gothic",monospace;background:{{code}};padding:1px 4px;border-radius:3px}
            pre{background:#233739;border-radius:5px;padding:11px;overflow:auto;color:#f2f7ec} pre code{background:transparent;padding:0;color:inherit}
            table{border-collapse:collapse;width:100%;font-size:.93em;margin:10px 0} td,th{padding:5px 8px;border:1px solid {{cell}};text-align:left} th{background:{{th}}}
            a{color:{{link}}} img{max-width:100%} hr{border:0;border-top:1px solid {{rule}}}
            nav.toc{margin:0 0 18px;padding:8px 12px;border:1px solid {{rule}};border-radius:5px;font-size:.92em}
            nav.toc summary{cursor:pointer;font-weight:600} nav.toc ul{list-style:none;padding-left:0;margin:6px 0 0}
            nav.toc .toc-l2{padding-left:14px} nav.toc .toc-l3{padding-left:28px} nav.toc .toc-l4,nav.toc .toc-l5,nav.toc .toc-l6{padding-left:42px}
            .folio-missing{margin:0 0 12px;padding:6px 10px;border-radius:4px;background:#f4e3d0;color:#7a4a17;font-size:.9em}
            """;
    }

    /// <summary>Script that swaps the body in place (scroll position stays) — run by the host, page scripts stay disabled.</summary>
    public static string ReplaceBodyScript(string bodyHtml) => "document.body.innerHTML=" + DocumentLinks.JsString(bodyHtml) + ";0";

    public static string ScrollToLineScript(int line) => $$"""
        (function(l){var b=null;document.querySelectorAll('[data-line]').forEach(function(e){if(+e.getAttribute('data-line')<=l)b=e;});
        if(b)b.scrollIntoView({block:'start'});else window.scrollTo(0,0);})({{line}});0
        """;

    public static string ScrollToAnchorScript(string id)
        => "(function(i){var e=document.getElementById(i)||document.getElementsByName(i)[0];if(e)e.scrollIntoView({block:'start'});})(" + DocumentLinks.JsString(id) + ");0";

    public static string MissingBanner(IReadOnlyList<string> missing)
    {
        if (missing.Count == 0) return "";
        var sb = new StringBuilder("<div class=\"folio-missing\">찾을 수 없는 파일: ");
        for (int i = 0; i < missing.Count && i < 10; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(WebUtility.HtmlEncode(missing[i]));
        }
        if (missing.Count > 10) sb.Append(" 외 ").Append(missing.Count - 10).Append("개");
        return sb.Append("</div>").ToString();
    }
}

/// <summary>
/// Render scheduling rules: debounce, latest version only, nothing while hidden or while an IME
/// composition is in progress. The host owns the timer; this class owns the decisions.
/// </summary>
public sealed class PreviewRenderGate
{
    public const int DebounceMs = 200;

    private long _requested;
    private long _rendered = -1;
    private long _inFlight = -1;

    public bool Visible { get; set; }
    public bool Composing { get; set; }
    public long RequestedVersion => _requested;

    /// <summary>Text changed: returns the version the host should schedule after <see cref="DebounceMs"/>.</summary>
    public long Invalidate() => ++_requested;

    /// <summary>Timer fired: may a render start now? (false = wait for visibility or the end of composition).</summary>
    public bool TryStart(out long version)
    {
        version = _requested;
        if (!Visible || Composing || _rendered == _requested || _inFlight == _requested) return false;
        _inFlight = version;
        return true;
    }

    /// <summary>A render finished: apply it only if it is still the latest request.</summary>
    public bool Complete(long version)
    {
        if (_inFlight == version) _inFlight = -1;
        if (version != _requested) return false;
        _rendered = version;
        return true;
    }

    /// <summary>A render could not run (text unavailable): forget it so the next request may start.</summary>
    public void Abort(long version)
    {
        if (_inFlight == version) _inFlight = -1;
    }

    /// <summary>The page was recreated (control released): everything must render again.</summary>
    public void Reset()
    {
        ++_requested;
        _rendered = -1;
        _inFlight = -1;
    }

    public bool NeedsRender => _rendered != _requested;
}
