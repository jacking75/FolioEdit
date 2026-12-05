using FolioEdit.Core.Preview;

namespace FolioEdit.Core.Tests;

public class PreviewTests
{
    [Fact]
    public void Renders_tables_tasks_quotes_code_and_line_attributes()
    {
        string md = "# 제목\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n- [x] done\n- [ ] todo\n\n> quote\n\n```cs\nvar x = 1;\n```\n";
        var r = MarkdownRenderer.Render(md, null);
        Assert.Contains("<table", r.BodyHtml);
        Assert.Contains("type=\"checkbox\"", r.BodyHtml);
        Assert.Contains("<blockquote", r.BodyHtml);
        Assert.Contains("<pre", r.BodyHtml);
        Assert.Contains("data-line=\"0\"", r.BodyHtml);
        Assert.Contains("data-line=\"2\"", r.BodyHtml);
    }

    [Fact]
    public void Headings_get_ids_and_a_table_of_contents()
    {
        var r = MarkdownRenderer.Render("# One\n\n## Two\n\n### Three\n", null);
        Assert.Equal(3, r.Headings.Count);
        Assert.Equal("one", r.Headings[0].Id);
        Assert.Equal(4, r.Headings[2].Line);
        Assert.Contains("<nav class=\"toc\"", r.BodyHtml);
        Assert.Contains("href=\"#two\"", r.BodyHtml);
        Assert.DoesNotContain("<nav", MarkdownRenderer.Render("# Only\n", null).BodyHtml);
    }

    [Fact]
    public void Relative_images_map_to_the_document_host_and_missing_ones_are_named()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("here.png"), [1]);
        var r = MarkdownRenderer.Render("![a](here.png) ![b](img/gone%20x.png) [ext](https://example.com) [bad](javascript:alert(1))", dir.Path);
        Assert.Contains("src=\"https://doc.folioedit.example/here.png\"", r.BodyHtml);
        Assert.Contains("https://doc.folioedit.example/img/gone%20x.png", r.BodyHtml);
        Assert.Equal(["img/gone%20x.png"], r.MissingAssets);
        Assert.Contains("href=\"https://example.com\"", r.BodyHtml);
        Assert.DoesNotContain("javascript:", r.BodyHtml);
    }

    [Theory]
    [InlineData("#top", LinkKind.Anchor)]
    [InlineData("img/a.png", LinkKind.Relative)]
    [InlineData("./a b.md", LinkKind.Relative)]
    [InlineData("https://doc.folioedit.example/x.css", LinkKind.Relative)]
    [InlineData("https://example.com/a", LinkKind.External)]
    [InlineData("HTTP://example.com", LinkKind.External)]
    [InlineData("mailto:a@b.c", LinkKind.Mail)]
    [InlineData("javascript:alert(1)", LinkKind.Blocked)]
    [InlineData("file:///c:/x", LinkKind.Blocked)]
    [InlineData("C:\\x\\y.png", LinkKind.Blocked)]
    [InlineData("//cdn.example.com/x.js", LinkKind.Blocked)]
    [InlineData("/abs.png", LinkKind.Blocked)]
    [InlineData("", LinkKind.Empty)]
    public void Classifies_links(string url, LinkKind kind) => Assert.Equal(kind, DocumentLinks.Classify(url));

    [Fact]
    public void Resolves_only_inside_the_document_folder()
    {
        using var dir = new TempDir();
        Assert.Equal(Path.Combine(dir.Path, "a b", "c.png"), DocumentLinks.ResolveLocal(dir.Path, "a%20b/c.png?x=1#f"));
        Assert.Equal(Path.Combine(dir.Path, "c.css"), DocumentLinks.ResolveLocal(dir.Path, DocumentLinks.DocumentOrigin + "c.css"));
        Assert.Null(DocumentLinks.ResolveLocal(dir.Path, "../outside.png"));
        Assert.Null(DocumentLinks.ResolveLocal(dir.Path, "sub/../../outside.png"));
    }

    [Theory]
    [InlineData("https://doc.folioedit.example/style.css", true)]
    [InlineData("data:image/png;base64,AAAA", true)]
    [InlineData("about:blank", true)]
    [InlineData("https://example.com/tracker.gif", false)]
    [InlineData("http://doc.folioedit.example/x", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("https://doc.folioedit.example.evil.com/x", false)]
    public void Only_document_and_inline_requests_are_allowed(string uri, bool allowed)
        => Assert.Equal(allowed, DocumentLinks.IsAllowedRequest(uri));

    [Fact]
    public void Navigation_decisions()
    {
        string page = DocumentLinks.DocumentOrigin + "index.html";
        Assert.Equal(NavigationAction.Allow, DocumentLinks.Navigation(page, page));
        Assert.Equal(NavigationAction.ScrollToAnchor, DocumentLinks.Navigation(page + "#part", page));
        Assert.Equal(NavigationAction.ScrollToAnchor, DocumentLinks.Navigation("about:blank#x", null));
        Assert.Equal(NavigationAction.OpenLocal, DocumentLinks.Navigation(DocumentLinks.DocumentOrigin + "other.md", page));
        Assert.Equal(NavigationAction.External, DocumentLinks.Navigation("https://example.com/", page));
        Assert.Equal(NavigationAction.Block, DocumentLinks.Navigation("file:///c:/x", page));
        Assert.Equal("a b", DocumentLinks.AnchorOf("about:blank#a%20b"));
    }

    [Fact]
    public void Finds_missing_html_assets()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("ok.css"), "");
        string html = "<link rel=stylesheet href=\"ok.css\"><img src='pic.png'><script src=\"https://cdn.example.com/x.js\"></script><a href=\"nolink.html\">x</a><img src=pic.png>";
        Assert.Equal(["pic.png"], DocumentLinks.FindMissingAssets(html, dir.Path));
    }

    [Fact]
    public void Js_string_escapes_breakouts()
    {
        Assert.Equal("\"a\\\"b\\\\c\\n\\u003c/script>\"", DocumentLinks.JsString("a\"b\\c\n</script>"));
        Assert.StartsWith("document.body.innerHTML=\"", PreviewPage.ReplaceBodyScript("<p>x</p>"));
    }

    [Fact]
    public void Shell_blocks_scripts_and_remote_content_by_policy()
    {
        string html = PreviewPage.Shell("", 15, dark: false);
        Assert.Contains("default-src 'none'", html);
        Assert.Contains("font:15px", html);
    }

    [Fact]
    public void Render_gate_debounces_to_the_latest_version()
    {
        var g = new PreviewRenderGate { Visible = true };
        long v1 = g.Invalidate();
        Assert.True(g.TryStart(out long started));
        Assert.Equal(v1, started);
        long v2 = g.Invalidate();                 // typing continues during the render
        Assert.False(g.Complete(v1));             // stale result is dropped
        Assert.True(g.TryStart(out started));
        Assert.Equal(v2, started);
        Assert.True(g.Complete(v2));
        Assert.False(g.TryStart(out _));          // nothing new to render

        g.Invalidate();
        g.Composing = true;
        Assert.False(g.TryStart(out _));          // waits for the IME composition
        g.Composing = false;
        g.Visible = false;
        Assert.False(g.TryStart(out _));          // hidden previews do not render
        g.Visible = true;
        Assert.True(g.TryStart(out _));
    }
}
