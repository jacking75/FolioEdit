namespace FolioEdit.Core.Languages;

using FolioEdit.Core.Session;

/// <summary>Theme-level token classes; each language maps its lexer styles onto these.</summary>
public enum TokenKind : byte
{
    Default,
    Comment,
    Keyword,
    Type,
    String,
    Number,
    Operator,
    Preprocessor,
    Tag,
    Attribute,
    Property,
    Heading,
    Emphasis,
    Code,
    Link,
    Added,
    Deleted,
    Invalid,
}

public sealed class Language
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    /// <summary>Lexilla lexer name passed to CreateLexer.</summary>
    public required string Lexer { get; init; }
    public required string[] Extensions { get; init; }
    /// <summary>Pairs of (lexer style number, token kind).</summary>
    public required (int Style, TokenKind Kind)[] Styles { get; init; }
    /// <summary>Keyword lists by SCI_SETKEYWORDS index.</summary>
    public string[] Keywords { get; init; } = [];
    public (string Key, string Value)[] Properties { get; init; } = [];
}

/// <summary>A compact extension → lexer table. Only the lexer name is needed at startup; nothing loads until used.</summary>
public static class LanguageCatalog
{
    /// <summary>Per-document override meaning "no highlighting".</summary>
    public const string PlainText = "text";

    private const string CsKeywords = "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while var async await record init required get set value when where yield global nameof not and or with dynamic file scoped";
    private const string CppKeywords = "alignas alignof auto bool break case catch char char8_t char16_t char32_t class concept const consteval constexpr constinit const_cast continue co_await co_return co_yield decltype default delete do double dynamic_cast else enum explicit export extern false float for friend goto if inline int long mutable namespace new noexcept nullptr operator private protected public register reinterpret_cast requires return short signed sizeof static static_assert static_cast struct switch template this thread_local throw true try typedef typeid typename union unsigned using virtual void volatile wchar_t while override final";
    private const string JsKeywords = "async await break case catch class const continue debugger default delete do else export extends false finally for from function get if import in instanceof let new null of return set static super switch this throw true try typeof undefined var void while with yield interface type enum implements namespace declare readonly private protected public abstract as any boolean number string unknown never keyof";
    private const string JavaKeywords = "abstract assert boolean break byte case catch char class const continue default do double else enum extends final finally float for goto if implements import instanceof int interface long native new null package private protected public return short static strictfp super switch synchronized this throw throws transient try void volatile while true false var record sealed permits yield";
    private const string PyKeywords = "False None True and as assert async await break class continue def del elif else except finally for from global if import in is lambda nonlocal not or pass raise return try while with yield match case";
    private const string SqlKeywords = "select from where insert into values update set delete create table alter drop index view and or not null is in like between join inner left right outer full on group by order having limit offset union all distinct as case when then else end primary key foreign references default constraint unique exists begin commit rollback transaction declare int integer varchar nvarchar char text date datetime bit decimal float";
    private const string ShKeywords = "if then else elif fi case esac for while until do done in function select time return exit break continue local export readonly declare echo cd source alias set unset shift test";
    private const string BatKeywords = "rem set if else exist errorlevel for in do goto call exit echo setlocal endlocal not defined shift pushd popd cd start pause cls copy del move mkdir rmdir";
    private const string PsKeywords = "begin break catch class continue data define do dynamicparam else elseif end enum exit filter finally for foreach from function hidden if in param process return static switch throw trap try until using var while";

    private static readonly (int, TokenKind)[] CStyles =
    [
        (1, TokenKind.Comment), (2, TokenKind.Comment), (3, TokenKind.Comment), (15, TokenKind.Comment), (17, TokenKind.Comment), (23, TokenKind.Comment), (24, TokenKind.Comment),
        (4, TokenKind.Number), (5, TokenKind.Keyword), (16, TokenKind.Type), (19, TokenKind.Type),
        (6, TokenKind.String), (7, TokenKind.String), (12, TokenKind.String), (13, TokenKind.String), (14, TokenKind.String), (20, TokenKind.String), (21, TokenKind.String), (22, TokenKind.String), (27, TokenKind.String),
        (9, TokenKind.Preprocessor), (10, TokenKind.Operator),
    ];

    private static readonly (string, string)[] CProps = [("lexer.cpp.track.preprocessor", "0"), ("lexer.cpp.escape.sequence", "1")];

    private static readonly (int, TokenKind)[] XmlStyles =
    [
        (1, TokenKind.Tag), (2, TokenKind.Tag), (11, TokenKind.Tag), (12, TokenKind.Preprocessor), (13, TokenKind.Preprocessor),
        (3, TokenKind.Attribute), (4, TokenKind.Attribute), (5, TokenKind.Number), (6, TokenKind.String), (7, TokenKind.String), (19, TokenKind.String),
        (9, TokenKind.Comment), (20, TokenKind.Comment), (10, TokenKind.Keyword), (17, TokenKind.Code), (8, TokenKind.Operator),
    ];

    public static IReadOnlyList<Language> All { get; } =
    [
        new() { Id = "json", DisplayName = "JSON", Lexer = "json", Extensions = [".json", ".jsonc", ".json5", ".geojson", ".webmanifest"],
            Styles = [(1, TokenKind.Number), (2, TokenKind.String), (3, TokenKind.Invalid), (4, TokenKind.Property), (5, TokenKind.String), (6, TokenKind.Comment), (7, TokenKind.Comment), (8, TokenKind.Operator), (9, TokenKind.Link), (10, TokenKind.Link), (11, TokenKind.Keyword), (12, TokenKind.Keyword), (13, TokenKind.Invalid)],
            Keywords = ["true false null"], Properties = [("lexer.json.allow.comments", "1"), ("lexer.json.escape.sequence", "1")] },
        new() { Id = "xml", DisplayName = "XML", Lexer = "xml", Extensions = [".xml", ".xsd", ".xsl", ".xslt", ".svg", ".xaml", ".csproj", ".vbproj", ".props", ".targets", ".config", ".resx", ".nuspec", ".plist", ".slnx"],
            Styles = XmlStyles },
        new() { Id = "html", DisplayName = "HTML", Lexer = "hypertext", Extensions = [".html", ".htm"],
            Styles = XmlStyles },
        new() { Id = "yaml", DisplayName = "YAML", Lexer = "yaml", Extensions = [".yaml", ".yml"],
            Styles = [(1, TokenKind.Comment), (2, TokenKind.Property), (3, TokenKind.Keyword), (4, TokenKind.Number), (5, TokenKind.Type), (6, TokenKind.Preprocessor), (7, TokenKind.String), (8, TokenKind.Invalid), (9, TokenKind.Operator)],
            Keywords = ["true false yes no null on off"] },
        new() { Id = "ini", DisplayName = "INI / 속성", Lexer = "props", Extensions = [".ini", ".cfg", ".conf", ".properties", ".editorconfig", ".gitconfig", ".toml", ".env"],
            Styles = [(1, TokenKind.Comment), (2, TokenKind.Heading), (3, TokenKind.Operator), (4, TokenKind.Keyword), (5, TokenKind.Property)] },
        new() { Id = "markdown", DisplayName = "Markdown", Lexer = "markdown", Extensions = [".md", ".markdown", ".mdown", ".mkd"],
            Styles = [(2, TokenKind.Emphasis), (3, TokenKind.Emphasis), (4, TokenKind.Emphasis), (5, TokenKind.Emphasis), (6, TokenKind.Heading), (7, TokenKind.Heading), (8, TokenKind.Heading), (9, TokenKind.Heading), (10, TokenKind.Heading), (11, TokenKind.Heading),
                (12, TokenKind.Operator), (13, TokenKind.Keyword), (14, TokenKind.Keyword), (15, TokenKind.Comment), (16, TokenKind.Deleted), (17, TokenKind.Operator), (18, TokenKind.Link), (19, TokenKind.Code), (20, TokenKind.Code), (21, TokenKind.Code)] },
        new() { Id = "css", DisplayName = "CSS", Lexer = "css", Extensions = [".css", ".scss", ".less"],
            Styles = [(1, TokenKind.Tag), (2, TokenKind.Type), (3, TokenKind.Keyword), (4, TokenKind.Keyword), (5, TokenKind.Operator), (6, TokenKind.Property), (7, TokenKind.Property), (8, TokenKind.String), (9, TokenKind.Comment), (10, TokenKind.Type),
                (11, TokenKind.Keyword), (12, TokenKind.Preprocessor), (13, TokenKind.String), (14, TokenKind.String), (15, TokenKind.Property), (16, TokenKind.Attribute), (17, TokenKind.Property), (18, TokenKind.Keyword), (22, TokenKind.Preprocessor), (23, TokenKind.Attribute)],
            Keywords = ["color background background-color border margin padding width height display position top left right bottom font font-size font-family font-weight line-height text-align flex grid gap overflow opacity z-index transition transform content cursor box-shadow border-radius align-items justify-content max-width min-width max-height min-height white-space visibility outline"] },
        new() { Id = "javascript", DisplayName = "JavaScript / TypeScript", Lexer = "cpp", Extensions = [".js", ".mjs", ".cjs", ".jsx", ".ts", ".mts", ".cts", ".tsx"],
            Styles = CStyles, Keywords = [JsKeywords], Properties = CProps },
        new() { Id = "csharp", DisplayName = "C#", Lexer = "cpp", Extensions = [".cs", ".csx"],
            Styles = CStyles, Keywords = [CsKeywords], Properties = [.. CProps, ("lexer.cpp.verbatim.strings.allow.escapes", "0")] },
        new() { Id = "cpp", DisplayName = "C / C++", Lexer = "cpp", Extensions = [".c", ".h", ".cpp", ".cc", ".cxx", ".hpp", ".hh", ".hxx", ".inl", ".ixx"],
            Styles = CStyles, Keywords = [CppKeywords], Properties = CProps },
        new() { Id = "java", DisplayName = "Java / Kotlin", Lexer = "cpp", Extensions = [".java", ".kt", ".kts", ".gradle"],
            Styles = CStyles, Keywords = [JavaKeywords], Properties = CProps },
        new() { Id = "python", DisplayName = "Python", Lexer = "python", Extensions = [".py", ".pyw", ".pyi"],
            Styles = [(1, TokenKind.Comment), (12, TokenKind.Comment), (2, TokenKind.Number), (3, TokenKind.String), (4, TokenKind.String), (6, TokenKind.String), (7, TokenKind.String), (13, TokenKind.String),
                (16, TokenKind.String), (17, TokenKind.String), (18, TokenKind.String), (19, TokenKind.String), (5, TokenKind.Keyword), (14, TokenKind.Type), (8, TokenKind.Type), (9, TokenKind.Type), (10, TokenKind.Operator), (15, TokenKind.Preprocessor)],
            Keywords = [PyKeywords] },
        new() { Id = "sql", DisplayName = "SQL", Lexer = "sql", Extensions = [".sql"],
            Styles = [(1, TokenKind.Comment), (2, TokenKind.Comment), (3, TokenKind.Comment), (15, TokenKind.Comment), (4, TokenKind.Number), (5, TokenKind.Keyword), (16, TokenKind.Type), (6, TokenKind.String), (7, TokenKind.String), (23, TokenKind.Property), (10, TokenKind.Operator)],
            Keywords = [SqlKeywords] },
        new() { Id = "shell", DisplayName = "Shell", Lexer = "bash", Extensions = [".sh", ".bash", ".zsh"],
            Styles = [(1, TokenKind.Invalid), (2, TokenKind.Comment), (3, TokenKind.Number), (4, TokenKind.Keyword), (5, TokenKind.String), (6, TokenKind.String), (7, TokenKind.Operator), (9, TokenKind.Property), (10, TokenKind.Property), (11, TokenKind.String), (12, TokenKind.String), (13, TokenKind.String)],
            Keywords = [ShKeywords] },
        new() { Id = "powershell", DisplayName = "PowerShell", Lexer = "powershell", Extensions = [".ps1", ".psm1", ".psd1"],
            Styles = [(1, TokenKind.Comment), (13, TokenKind.Comment), (16, TokenKind.Comment), (2, TokenKind.String), (3, TokenKind.String), (14, TokenKind.String), (15, TokenKind.String), (4, TokenKind.Number), (5, TokenKind.Property), (6, TokenKind.Operator), (8, TokenKind.Keyword), (9, TokenKind.Type), (10, TokenKind.Type), (11, TokenKind.Type)],
            Keywords = [PsKeywords] },
        new() { Id = "batch", DisplayName = "배치 파일", Lexer = "batch", Extensions = [".bat", ".cmd"],
            Styles = [(1, TokenKind.Comment), (2, TokenKind.Keyword), (3, TokenKind.Heading), (4, TokenKind.Operator), (5, TokenKind.Type), (6, TokenKind.Property), (7, TokenKind.Operator)],
            Keywords = [BatKeywords] },
        new() { Id = "diff", DisplayName = "Diff / Patch", Lexer = "diff", Extensions = [".diff", ".patch"],
            Styles = [(1, TokenKind.Comment), (2, TokenKind.Keyword), (3, TokenKind.Heading), (4, TokenKind.Preprocessor), (5, TokenKind.Deleted), (6, TokenKind.Added), (7, TokenKind.Type)] },
    ];

    public static Language? ById(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var l in All) if (l.Id == id) return l;
        return null;
    }

    public static Language? ForPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string ext = Path.GetExtension(path);
        if (ext.Length == 0)
        {
            // Dot-files such as ".editorconfig" have the whole name as extension.
            string name = Path.GetFileName(path);
            if (name.StartsWith('.')) ext = name;
            else return null;
        }
        foreach (var l in All)
            foreach (var e in l.Extensions)
                if (string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)) return l;
        return null;
    }

    /// <summary>
    /// Resolves the effective language: an explicit per-document choice wins (<see cref="PlainText"/> turns
    /// highlighting off), otherwise the extension decides.
    /// </summary>
    public static Language? Resolve(string? overrideId, string? path)
    {
        if (overrideId == PlainText) return null;
        return ById(overrideId) ?? ForPath(path);
    }

    public static TabMode? PreviewMode(string? overrideId, string? path) => Resolve(overrideId, path)?.Id switch
    {
        "markdown" => TabMode.Preview,
        "html" => TabMode.Html,
        _ => null,
    };
}
