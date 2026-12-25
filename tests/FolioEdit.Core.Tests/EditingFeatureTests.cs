using System.Text;
using FolioEdit.Core.IO;
using FolioEdit.Core.Languages;
using FolioEdit.Core.Session;
using FolioEdit.Core.Text;

namespace FolioEdit.Core.Tests;

public class SearchTests
{
    [Fact]
    public void Flags_follow_options()
    {
        Assert.Equal(0, new SearchQuery("a").ScintillaFlags);
        Assert.Equal(SearchQuery.FlagMatchCase | SearchQuery.FlagWholeWord, new SearchQuery("a", MatchCase: true, WholeWord: true).ScintillaFlags);
        // Whole word is meaningless for regular expressions; the C++11 engine is always used.
        Assert.Equal(SearchQuery.FlagRegExp | SearchQuery.FlagCxx11Regex, new SearchQuery("a+", WholeWord: true, Regex: true).ScintillaFlags);
    }

    [Theory]
    [InlineData("x$1y", true, "x\\1y")]
    [InlineData("$0-$$", true, "\\0-$")]
    [InlineData("$1", false, "$1")]
    [InlineData("cost $", true, "cost $")]
    public void Replacement_tags_are_converted_only_for_regex(string input, bool regex, string expected)
        => Assert.Equal(expected, SearchQuery.ToScintillaReplacement(input, regex));

    [Theory]
    [InlineData("12", true, 11, 0)]
    [InlineData(" 3:7 ", true, 2, 6)]
    [InlineData("5,2", true, 4, 1)]
    [InlineData("5:", true, 4, 0)]
    [InlineData("0", false, 0, 0)]
    [InlineData("abc", false, 0, 0)]
    [InlineData("4:x", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    public void Go_to_line_parsing(string input, bool ok, long line, long column)
    {
        Assert.Equal(ok, GoToLine.TryParse(input, out long l, out long c));
        if (ok)
        {
            Assert.Equal(line, l);
            Assert.Equal(column, c);
        }
    }
}

public class LanguageTests
{
    [Theory]
    [InlineData(null, "notes.mdown", TabMode.Preview)]
    [InlineData(null, "notes.MKD", TabMode.Preview)]
    [InlineData(null, "page.HTM", TabMode.Html)]
    [InlineData("markdown", null, TabMode.Preview)]
    [InlineData("html", "notes.md", TabMode.Html)]
    [InlineData(LanguageCatalog.PlainText, "page.html", null)]
    [InlineData(null, "notes.txt", null)]
    public void Preview_follows_effective_language(string? language, string? path, TabMode? expected)
        => Assert.Equal(expected, LanguageCatalog.PreviewMode(language, path));

    [Theory]
    [InlineData(@"C:\a\b.JSON", "json")]
    [InlineData(@"C:\a\Program.cs", "csharp")]
    [InlineData(@"C:\a\app.csproj", "xml")]
    [InlineData(@"C:\a\readme.md", "markdown")]
    [InlineData(@"C:\a\x.yml", "yaml")]
    [InlineData(@"C:\a\.editorconfig", "ini")]
    [InlineData(@"C:\a\main.py", "python")]
    [InlineData(@"C:\a\style.css", "css")]
    [InlineData(@"C:\a\a.tsx", "javascript")]
    [InlineData(@"C:\a\page.html", "html")]
    [InlineData("index.HTM", "html")]
    public void Extension_maps_to_language(string path, string id) => Assert.Equal(id, LanguageCatalog.ForPath(path)?.Id);

    [Theory]
    [InlineData(@"C:\a\notes.txt")]
    [InlineData(@"C:\a\Makefile")]
    [InlineData(null)]
    public void Unknown_types_have_no_lexer(string? path) => Assert.Null(LanguageCatalog.ForPath(path));

    [Fact]
    public void Override_wins_and_plain_text_disables()
    {
        Assert.Equal("python", LanguageCatalog.Resolve("python", @"C:\a.txt")?.Id);
        Assert.Null(LanguageCatalog.Resolve(LanguageCatalog.PlainText, @"C:\a.json"));
        Assert.Equal("json", LanguageCatalog.Resolve(null, @"C:\a.json")?.Id);
        Assert.Equal("json", LanguageCatalog.Resolve("no-such-language", @"C:\a.json")?.Id);
    }

    [Fact]
    public void Table_is_consistent()
    {
        var ids = new HashSet<string>();
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in LanguageCatalog.All)
        {
            Assert.True(ids.Add(l.Id), "duplicate id " + l.Id);
            Assert.NotEqual(LanguageCatalog.PlainText, l.Id);
            foreach (var e in l.Extensions)
            {
                Assert.StartsWith(".", e);
                Assert.True(exts.Add(e), "duplicate extension " + e);
            }
            var styles = new HashSet<int>();
            foreach (var (style, _) in l.Styles)
            {
                Assert.InRange(style, 1, 63);
                Assert.True(styles.Add(style), $"{l.Id}: duplicate style {style}");
            }
        }
    }
}

public class LargeFileAndChangeTests
{
    [Fact]
    public void Profiles()
    {
        Assert.Equal(LoadProfile.Normal, LargeFilePolicy.BeforeLoad(1024));
        Assert.Equal(LoadProfile.Large, LargeFilePolicy.BeforeLoad(LargeFilePolicy.LargeFileBytes));
        Assert.Equal(LoadProfile.Normal, LargeFilePolicy.AfterLoad(LoadProfile.Normal, 1000, 200));
        Assert.Equal(LoadProfile.Reduced, LargeFilePolicy.AfterLoad(LoadProfile.Normal, 200_000, LargeFilePolicy.LongLineBytes));
        // A small CP949 file can grow past the threshold once transcoded.
        Assert.Equal(LoadProfile.Large, LargeFilePolicy.AfterLoad(LoadProfile.Normal, LargeFilePolicy.LargeFileBytes, 10));
        Assert.Equal(LoadProfile.Large, LargeFilePolicy.AfterLoad(LoadProfile.Large, 10, 10));
    }

    [Theory]
    [InlineData(SourceStatus.Unchanged, false, ExternalAction.None)]
    [InlineData(SourceStatus.Unchanged, true, ExternalAction.None)]
    [InlineData(SourceStatus.Changed, false, ExternalAction.Reload)]
    [InlineData(SourceStatus.Changed, true, ExternalAction.Ask)]
    [InlineData(SourceStatus.Missing, false, ExternalAction.KeepAsUnsaved)]
    [InlineData(SourceStatus.Missing, true, ExternalAction.KeepAsUnsaved)]
    public void External_change_decisions(SourceStatus status, bool dirty, ExternalAction expected)
        => Assert.Equal(expected, ExternalChangePolicy.Decide(status, dirty));

    [Fact]
    public void Own_save_is_not_an_external_change()
    {
        using var dir = new TempDir();
        string path = dir.File("a.txt");
        var stamp = AtomicFileWriter.Write(path, s => s.Write("hello"u8));
        Assert.Equal(ExternalAction.None, ExternalChangePolicy.Decide(SourceChange.Check(path, stamp), dirty: true));
        File.WriteAllText(path, "changed by someone else");
        Assert.Equal(ExternalAction.Ask, ExternalChangePolicy.Decide(SourceChange.Check(path, stamp), dirty: true));
        File.Delete(path);
        Assert.Equal(ExternalAction.KeepAsUnsaved, ExternalChangePolicy.Decide(SourceChange.Check(path, stamp), dirty: false));
    }

    [Fact]
    public void One_watcher_per_directory()
    {
        var set = new DirectoryWatchSet();
        Assert.Equal(@"C:\d", set.Add(@"C:\d\a.txt"));
        Assert.Null(set.Add(@"C:\d\b.txt"));
        Assert.Null(set.Add(@"C:\D\A.TXT"));
        Assert.Equal(@"C:\e", set.Add(@"C:\e\c.txt"));
        Assert.Equal(2, set.DirectoryCount);
        Assert.Null(set.Remove(@"C:\d\a.txt"));
        Assert.Null(set.Remove(@"C:\d\a.txt"));
        Assert.Equal(@"C:\d", set.Remove(@"C:\d\b.txt"));
        Assert.Equal(1, set.DirectoryCount);
        Assert.False(set.Contains(@"C:\d\b.txt"));
        Assert.True(set.Contains(@"C:\e\c.txt"));
    }

    [Theory]
    [InlineData("abc\r\nde\r\nf", 3)]
    [InlineData("a\nlonger line here\nxy", 16)]
    [InlineData("no newline at all", 17)]
    [InlineData("x\r", 1)]
    [InlineData("", 0)]
    public void Reader_reports_longest_line(string text, long expected)
    {
        foreach (int chunk in new[] { 16, 17, 64 * 1024 })
        {
            var result = TextFileReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)), new MemoryUtf8Sink(), null, chunk);
            Assert.Equal(expected, result.MaxLineLength);
        }
    }

    [Fact]
    public void Longest_line_across_chunks_and_cr_boundaries()
    {
        string text = new string('a', 40) + "\r\n" + new string('b', 70) + "\r" + "\n" + "cc";
        foreach (int chunk in new[] { 16, 41, 42, 113 })
        {
            var result = TextFileReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)), new MemoryUtf8Sink(), null, chunk);
            Assert.Equal(70, result.MaxLineLength);
            Assert.Equal(LineEnding.CrLf, result.Format.LineEnding);
        }
    }
}

public class MarkdownEditTests
{
    [Fact]
    public void Bold_wraps_and_unwraps()
    {
        var e = MarkdownEdits.ToggleWrap("굵게", "**");
        Assert.Equal("**굵게**", e.Text);
        Assert.Equal((2, 4), (e.SelectStart, e.SelectEnd));
        var back = MarkdownEdits.ToggleWrap("**굵게**", "**");
        Assert.Equal("굵게", back.Text);
        var empty = MarkdownEdits.ToggleWrap("", "**");
        Assert.Equal("****", empty.Text);
        Assert.Equal((2, 2), (empty.SelectStart, empty.SelectEnd));
    }

    [Fact]
    public void Link_selects_url_placeholder()
    {
        var e = MarkdownEdits.Link("문서");
        Assert.Equal("[문서](https://)", e.Text);
        Assert.Equal("https://", e.Text[e.SelectStart..e.SelectEnd]);
        var u = MarkdownEdits.Link("https://example.com");
        Assert.Equal("[링크](https://example.com)", u.Text);
        Assert.Equal("링크", u.Text[u.SelectStart..u.SelectEnd]);
    }

    [Fact]
    public void Code_inline_or_fenced()
    {
        Assert.Equal("`x`", MarkdownEdits.Code("x", "\n").Text);
        var f = MarkdownEdits.Code("a\nb", "\n");
        Assert.Equal("```\na\nb\n```\n", f.Text);
        Assert.Equal("a\nb\n", f.Text[f.SelectStart..f.SelectEnd]);
    }

    [Theory]
    [InlineData("- item", true)]
    [InlineData("  * item", true)]
    [InlineData("\t+ item", true)]
    [InlineData("12. item", true)]
    [InlineData("3) item", true)]
    [InlineData("- [ ] task", true)]
    [InlineData("-item", false)]
    [InlineData("**bold**", false)]
    [InlineData("2024년", false)]
    [InlineData("", false)]
    public void List_item_detection(string line, bool expected) => Assert.Equal(expected, MarkdownEdits.IsListItem(line));
}
