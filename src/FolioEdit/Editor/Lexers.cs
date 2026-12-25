using System.Runtime.InteropServices;
using FolioEdit.Core.Languages;
using FolioEdit.UI;
using static FolioEdit.Editor.Sci;

namespace FolioEdit.Editor;

/// <summary>Lexilla is loaded on first use only; documents without highlighting never touch it.</summary>
internal static unsafe class Lexers
{
    private static delegate* unmanaged<byte*, nint> s_create;

    public static nint Create(string name)
    {
        if (s_create == null)
        {
            nint module = NativeLibrary.Load("Lexilla.dll", typeof(Lexers).Assembly, DllImportSearchPath.AssemblyDirectory);
            s_create = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(module, "CreateLexer");
        }
        Span<byte> buffer = stackalloc byte[64];
        int n = System.Text.Encoding.ASCII.GetBytes(name, buffer);
        buffer[n] = 0;
        fixed (byte* p = buffer) return s_create(p);
    }

    /// <summary>Sets (or clears) the lexer of the document shown in <paramref name="view"/>. Lexers live in the document.</summary>
    public static void Apply(ScintillaView view, Language? language)
    {
        if (language is null)
        {
            view.Call(SCI_SETILEXER, 0, 0);
            view.Call(SCI_CLEARDOCUMENTSTYLE);
            return;
        }
        nint lexer = Create(language.Lexer);
        view.Call(SCI_SETILEXER, 0, lexer);
        if (lexer == 0) return;
        foreach (var (key, value) in language.Properties) SetProperty(view, key, value);
        for (int i = 0; i < language.Keywords.Length; i++) view.CallString(SCI_SETKEYWORDS, i, language.Keywords[i]);
    }

    private static void SetProperty(ScintillaView view, string key, string value)
    {
        Span<byte> k = stackalloc byte[128];
        Span<byte> v = stackalloc byte[64];
        int kn = System.Text.Encoding.ASCII.GetBytes(key, k);
        int vn = System.Text.Encoding.ASCII.GetBytes(value, v);
        k[kn] = 0;
        v[vn] = 0;
        fixed (byte* pk = k)
        fixed (byte* pv = v)
            view.Call(SCI_SETPROPERTY, (nint)pk, (nint)pv);
    }

    /// <summary>Per-view style colors for the language (after the base editor style).</summary>
    public static void ApplyStyles(ScintillaView view, Language? language, EditorColors colors)
    {
        view.Call(SCI_STYLECLEARALL);
        view.Call(SCI_STYLESETFORE, STYLE_LINENUMBER, Rgb(colors.GutterFore));
        view.Call(SCI_STYLESETBACK, STYLE_LINENUMBER, Rgb(colors.GutterBack));
        if (language is null) return;
        foreach (var (style, kind) in language.Styles)
        {
            view.Call(SCI_STYLESETFORE, style, Rgb(colors.Token(kind)));
            switch (kind)
            {
                case TokenKind.Heading: view.Call(SCI_STYLESETBOLD, style, 1); break;
                case TokenKind.Emphasis:
                case TokenKind.Comment: view.Call(SCI_STYLESETITALIC, style, 1); break;
                case TokenKind.Link: view.Call(SCI_STYLESETUNDERLINE, style, 1); break;
            }
        }
    }
}
