namespace FolioEdit.Core.Text;

public enum SearchScope
{
    CurrentDocument,
    OpenDocuments,
}

public sealed record SearchQuery(string Text, bool MatchCase = false, bool WholeWord = false, bool Regex = false)
{
    // Scintilla SCFIND_* values.
    public const int FlagWholeWord = 0x2;
    public const int FlagMatchCase = 0x4;
    public const int FlagRegExp = 0x00200000;
    public const int FlagCxx11Regex = 0x00800000;

    public bool IsEmpty => Text.Length == 0;

    /// <summary>Search flags for SCI_SETSEARCHFLAGS. Regular expressions use the C++11 (ECMAScript) engine.</summary>
    public int ScintillaFlags =>
        (MatchCase ? FlagMatchCase : 0)
        | (WholeWord && !Regex ? FlagWholeWord : 0)
        | (Regex ? FlagRegExp | FlagCxx11Regex : 0);

    /// <summary>
    /// Replacement text as Scintilla expects it. With regular expressions "$1".."$9" and "$0" become
    /// the \1..\9 / \0 tag references of SCI_REPLACETARGETRE; plain replacements are used verbatim.
    /// </summary>
    public static string ToScintillaReplacement(string replacement, bool regex)
    {
        if (!regex || replacement.IndexOf('$') < 0) return replacement;
        var sb = new System.Text.StringBuilder(replacement.Length);
        for (int i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c == '$' && i + 1 < replacement.Length)
            {
                char n = replacement[i + 1];
                if (n is >= '0' and <= '9') { sb.Append('\\').Append(n); i++; continue; }
                if (n == '$') { sb.Append('$'); i++; continue; }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }
}

public static class GoToLine
{
    /// <summary>Parses "line" or "line:column" / "line,column" (1-based). Returns 0-based values.</summary>
    public static bool TryParse(string? input, out long line, out long column)
    {
        line = column = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.AsSpan().Trim();
        int sep = s.IndexOfAny(':', ',');
        var lineText = sep < 0 ? s : s[..sep].Trim();
        if (!long.TryParse(lineText, out long l) || l < 1) return false;
        line = l - 1;
        if (sep >= 0)
        {
            var colText = s[(sep + 1)..].Trim();
            if (colText.Length > 0)
            {
                if (!long.TryParse(colText, out long c) || c < 1) return false;
                column = c - 1;
            }
        }
        return true;
    }
}
