using FolioEdit.Core.Settings;

namespace FolioEdit.UI;

internal sealed class EditorColors
{
    public Color Back, Fore, GutterBack, GutterFore, Caret, Selection, InactiveSelection, CaretLine;
    /// <summary>Token colors indexed by <see cref="Core.Languages.TokenKind"/>.</summary>
    public int[] Tokens = [];

    public Color Token(Core.Languages.TokenKind kind)
    {
        int i = (int)kind;
        if (i <= 0 || i >= Tokens.Length) return Fore;
        int rgb = Tokens[i];
        return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }
}

/// <summary>Chrome and editor colors. Values follow the mockup palette.</summary>
internal sealed class Palette
{
    public Color ToolbarBack, ToolbarBorder, Text, TextMuted, Hover, Pressed, Accent, Disabled;
    public Color SideBack, SideBorder, SideSection, SideActiveBack, SideActiveText, SideFootText;
    public Color WorkBack, WorkBorder, WorkTabBorder, WorkTabText, WorkTabChosenBack, WorkTabChosenText, WorkTabBar;
    public Color TagBack, TagBorder, TagText;
    public Color Divider, DividerHover;
    public Color PaneHeadBack, PaneHeadBorder, PaneTabBorder, PaneTabText, PaneTabSelText, PaneTabSelBack, PaneTabUnderline, PaneTabUnderlineFocused, Dirty;
    public Color SubBack, SubBorder, SubText, SubRawBack, SubRawBorder, SubRawText;
    public Color StatusBack, StatusBorder, StatusText, StatusLamp, StatusWarn;
    public Color Paper, PaperText;
    public Color KindMdBack, KindMdText, KindHtmlBack, KindHtmlText, KindTxtBack, KindTxtText;
    public EditorColors Editor = new();

    private static Color C(int rgb) => Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    private static readonly EditorColors DarkEditor = new()
    {
        Back = C(0x1d3035), Fore = C(0xdcebe5), GutterBack = C(0x1b2d32), GutterFore = C(0x77918f),
        Caret = C(0xaadba7), Selection = C(0x3d6658), InactiveSelection = C(0x2f4a47), CaretLine = C(0x22383d),
        // Default, Comment, Keyword, Type, String, Number, Operator, Preprocessor, Tag, Attribute, Property,
        // Heading, Emphasis, Code, Link, Added, Deleted, Invalid
        Tokens = [0xdcebe5, 0x7f9c95, 0x6db4f2, 0xe6c47f, 0xb7dc9b, 0xeaa87e, 0xa9c4bd, 0xd2a6e0, 0x86c3e6, 0xe6c47f, 0x9fd8cb,
            0xf0d58c, 0xe3b8d6, 0xb7dc9b, 0x7fc4f0, 0x9fd99c, 0xef8f8f, 0xff7a7a],
    };

    private static readonly EditorColors LightEditor = new()
    {
        Back = C(0xfffcf5), Fore = C(0x263f31), GutterBack = C(0xf3f1e8), GutterFore = C(0x8a9a90),
        Caret = C(0x087463), Selection = C(0xc5e2d3), InactiveSelection = C(0xdde9e1), CaretLine = C(0xf5f0e2),
        Tokens = [0x263f31, 0x76877d, 0x1d5fa6, 0x8a5a00, 0x2f7a32, 0xb35c1e, 0x4f6158, 0x8a3fa0, 0x1d5fa6, 0x8a5a00, 0x0b6b5e,
            0x6b4a00, 0x8a3f6e, 0x2f7a32, 0x1a64b8, 0x2f7a32, 0xb33a3a, 0xc62828],
    };

    public static Palette Light(EditorColors editor) => new()
    {
        ToolbarBack = C(0xf8faf6), ToolbarBorder = C(0xd5ddd7), Text = C(0x172e30), TextMuted = C(0x5e706d),
        Hover = C(0xe6efe9), Pressed = C(0xd6e6dc), Accent = C(0x087463), Disabled = C(0xa9b5b1),
        SideBack = C(0xf2f5ef), SideBorder = C(0xcdd6cf), SideSection = C(0x596e65), SideActiveBack = C(0xdeebe0), SideActiveText = C(0x155744), SideFootText = C(0x53675e),
        WorkBack = C(0xe6ebe4), WorkBorder = C(0xbecbc2), WorkTabBorder = C(0xcdd5cd), WorkTabText = C(0x60716a), WorkTabChosenBack = C(0xfafbf7), WorkTabChosenText = C(0x1d4f40), WorkTabBar = C(0x147e63),
        TagBack = C(0xe4ebe1), TagBorder = C(0xcdd7cb), TagText = C(0x506b5e),
        Divider = C(0xabbab2), DividerHover = C(0x17846c),
        PaneHeadBack = C(0xf1f5ee), PaneHeadBorder = C(0xcdd6cc), PaneTabBorder = C(0xdce2d9), PaneTabText = C(0x69796f), PaneTabSelText = C(0x163d30), PaneTabSelBack = C(0xfffdf7),
        PaneTabUnderline = C(0x789983), PaneTabUnderlineFocused = C(0x087463), Dirty = C(0xaf6820),
        SubBack = C(0xfffcf5), SubBorder = C(0xe0e5da), SubText = C(0x5d7065), SubRawBack = C(0x26393d), SubRawBorder = C(0x34494c), SubRawText = C(0xc4d6d0),
        StatusBack = C(0xedf3eb), StatusBorder = C(0xbdcbc1), StatusText = C(0x486055), StatusLamp = C(0x087463), StatusWarn = C(0xaf6820),
        Paper = C(0xfffcf5), PaperText = C(0x33443b),
        KindMdBack = C(0xdcecd9), KindMdText = C(0x377247), KindHtmlBack = C(0xf4e3d0), KindHtmlText = C(0x905922), KindTxtBack = C(0xe5e7ed), KindTxtText = C(0x68728a),
        Editor = editor,
    };

    public static Palette Dark() => new()
    {
        ToolbarBack = C(0x1f2f31), ToolbarBorder = C(0x34484a), Text = C(0xdce9e4), TextMuted = C(0x9fb3ad),
        Hover = C(0x2c4043), Pressed = C(0x35504f), Accent = C(0x5cc0a6), Disabled = C(0x5d6f6c),
        SideBack = C(0x1b2a2c), SideBorder = C(0x2f4244), SideSection = C(0x8fa69e), SideActiveBack = C(0x2b4540), SideActiveText = C(0xb8e3d2), SideFootText = C(0x8fa69e),
        WorkBack = C(0x172426), WorkBorder = C(0x2f4244), WorkTabBorder = C(0x2a3b3d), WorkTabText = C(0x93a7a1), WorkTabChosenBack = C(0x223436), WorkTabChosenText = C(0xd5ece3), WorkTabBar = C(0x4fb596),
        TagBack = C(0x26393b), TagBorder = C(0x3a4f50), TagText = C(0xa9c2b8),
        Divider = C(0x31474a), DividerHover = C(0x4fb596),
        PaneHeadBack = C(0x1c2c2e), PaneHeadBorder = C(0x2f4244), PaneTabBorder = C(0x2a3b3d), PaneTabText = C(0x8ea29c), PaneTabSelText = C(0xdcefe6), PaneTabSelBack = C(0x24383b),
        PaneTabUnderline = C(0x5f8573), PaneTabUnderlineFocused = C(0x5cc0a6), Dirty = C(0xe0a060),
        SubBack = C(0x1d2d30), SubBorder = C(0x2f4244), SubText = C(0x9fb3ad), SubRawBack = C(0x26393d), SubRawBorder = C(0x34494c), SubRawText = C(0xc4d6d0),
        StatusBack = C(0x172426), StatusBorder = C(0x2f4244), StatusText = C(0x9fb3ad), StatusLamp = C(0x5cc0a6), StatusWarn = C(0xe0a060),
        Paper = C(0x1d2d30), PaperText = C(0xc9d9d3),
        KindMdBack = C(0x2b4535), KindMdText = C(0x9fd3a9), KindHtmlBack = C(0x4a3826), KindHtmlText = C(0xe8b580), KindTxtBack = C(0x343a48), KindTxtText = C(0xaab3c8),
        Editor = DarkEditor,
    };

    public static Palette For(EditorTheme theme) => theme switch
    {
        EditorTheme.Light => Light(LightEditor),
        EditorTheme.Dark => Dark(),
        _ => Light(DarkEditor),
    };
}

internal static class Theme
{
    public static Palette Current { get; set; } = Palette.For(EditorTheme.Standard);
}

/// <summary>Per-DPI UI fonts in pixel units, so GDI text is correct on every monitor.</summary>
internal sealed class UiFonts
{
    private static readonly Dictionary<int, UiFonts> s_cache = [];
    private static string? s_glyphFamily;

    public Font Regular { get; }
    public Font Small { get; }
    public Font Bold { get; }
    public Font Glyph { get; }
    public Font GlyphSmall { get; }
    public Font Mono { get; }

    private UiFonts(int dpi)
    {
        float s = dpi / 96f;
        Regular = new Font("Segoe UI", 12f * s, GraphicsUnit.Pixel);
        Small = new Font("Segoe UI", 11f * s, GraphicsUnit.Pixel);
        Bold = new Font("Segoe UI", 12f * s, FontStyle.Bold, GraphicsUnit.Pixel);
        Glyph = new Font(GlyphFamily, 15f * s, GraphicsUnit.Pixel);
        GlyphSmall = new Font(GlyphFamily, 11f * s, GraphicsUnit.Pixel);
        Mono = new Font("Consolas", 10f * s, GraphicsUnit.Pixel);
    }

    private static string GlyphFamily
    {
        get
        {
            if (s_glyphFamily is not null) return s_glyphFamily;
            using var probe = new Font("Segoe Fluent Icons", 10f);
            s_glyphFamily = probe.Name == "Segoe Fluent Icons" ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            return s_glyphFamily;
        }
    }

    public static UiFonts For(int dpi)
    {
        if (!s_cache.TryGetValue(dpi, out var f)) s_cache[dpi] = f = new UiFonts(dpi);
        return f;
    }
}

internal static class Glyphs
{
    public const string Menu = "";
    public const string NewDoc = "";
    public const string Open = "";
    public const string Save = "";
    public const string Cloud = "";
    public const string Split = "";
    public const string Preview = "";
    public const string Search = "";
    public const string Settings = "";
    public const string Add = "";
    public const string Close = "";
    public const string Grid = "";
    public const string Edit = "";
    public const string History = "";
    public const string Disk = "";
    public const string Document = "";
    public const string ChevronDown = "";
    public const string Draft = "";
}
