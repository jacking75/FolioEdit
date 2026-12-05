namespace FolioEdit.Core.Text;

/// <summary>An edit of the selected text: replacement plus the new selection relative to its start (UTF-16 units).</summary>
public readonly record struct SelectionEdit(string Text, int SelectStart, int SelectEnd);

/// <summary>Pure text transformations behind the Markdown formatting commands.</summary>
public static class MarkdownEdits
{
    /// <summary>Wraps the selection in <paramref name="marker"/>, or unwraps it when already wrapped.</summary>
    public static SelectionEdit ToggleWrap(string selection, string marker)
    {
        int m = marker.Length;
        if (selection.Length >= 2 * m && selection.StartsWith(marker, StringComparison.Ordinal) && selection.EndsWith(marker, StringComparison.Ordinal))
        {
            string inner = selection[m..^m];
            return new SelectionEdit(inner, 0, inner.Length);
        }
        return new SelectionEdit(marker + selection + marker, m, m + selection.Length);
    }

    /// <summary>[text](url): selects the url placeholder so it can be typed over.</summary>
    public static SelectionEdit Link(string selection)
    {
        const string url = "https://";
        bool looksLikeUrl = selection.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || selection.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (looksLikeUrl)
        {
            string t = "[링크](" + selection + ")";
            return new SelectionEdit(t, 1, 3);
        }
        string text = "[" + selection + "](" + url + ")";
        int start = selection.Length + 3;
        return new SelectionEdit(text, start, start + url.Length);
    }

    /// <summary>Inline code for single-line selections, a fenced block for multi-line ones.</summary>
    public static SelectionEdit Code(string selection, string newline)
    {
        if (selection.Contains('\n') || selection.Contains('\r'))
        {
            string body = selection.EndsWith('\n') || selection.EndsWith('\r') ? selection : selection + newline;
            string fenced = "```" + newline + body + "```" + newline;
            return new SelectionEdit(fenced, 3 + newline.Length, 3 + newline.Length + body.Length);
        }
        return ToggleWrap(selection, "`");
    }

    /// <summary>True for bullet ("- ", "* ", "+ ") and numbered ("1. ", "1) ") list items, including task items.</summary>
    public static bool IsListItem(ReadOnlySpan<char> line)
    {
        line = line.TrimStart(" \t");
        if (line.Length >= 2 && line[0] is '-' or '*' or '+' && line[1] is ' ' or '\t') return true;
        int i = 0;
        while (i < line.Length && i < 9 && char.IsAsciiDigit(line[i])) i++;
        return i > 0 && i + 1 < line.Length && line[i] is '.' or ')' && line[i + 1] is ' ' or '\t';
    }
}
