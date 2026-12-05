using System.Text;
using FolioEdit.Core.Text;
using static FolioEdit.Editor.Sci;

namespace FolioEdit.Editor;

/// <summary>A compiled query: UTF-8 pattern and replacement bytes plus Scintilla flags.</summary>
internal sealed class CompiledSearch(SearchQuery query, string replacement)
{
    public SearchQuery Query { get; } = query;
    public byte[] Pattern { get; } = Encoding.UTF8.GetBytes(query.Text);
    public byte[] Replacement { get; } = Encoding.UTF8.GetBytes(SearchQuery.ToScintillaReplacement(replacement, query.Regex));
    public int Flags { get; } = query.ScintillaFlags;
}

internal readonly record struct Match(long Start, long End);

/// <summary>
/// Search and replace inside the native buffer with SCI_SEARCHINTARGET; the document is never
/// copied into managed memory.
/// </summary>
internal static unsafe class TextSearch
{
    /// <summary>Returned by Scintilla for an invalid regular expression.</summary>
    public const long InvalidPattern = -2;

    private static long Search(ScintillaView v, CompiledSearch s, long start, long end)
    {
        v.Call(SCI_SETSEARCHFLAGS, s.Flags);
        v.Call(SCI_SETTARGETRANGE, (nint)start, (nint)end);
        fixed (byte* p = s.Pattern) return v.Call(SCI_SEARCHINTARGET, s.Pattern.Length, (nint)p);
    }

    private static Match Target(ScintillaView v) => new(v.Call(SCI_GETTARGETSTART), v.Call(SCI_GETTARGETEND));

    /// <summary>Finds the next (or previous) match from <paramref name="from"/>, wrapping once.</summary>
    /// <exception cref="ArgumentException">The regular expression is invalid.</exception>
    public static Match? Find(ScintillaView v, CompiledSearch s, long from, bool forward, bool wrap, out bool wrapped)
    {
        wrapped = false;
        long len = v.Call(SCI_GETLENGTH);
        from = Math.Clamp(from, 0, len);
        var m = FindRange(v, s, from, forward ? len : 0);
        if (m is null && wrap)
        {
            m = FindRange(v, s, forward ? 0 : len, from);
            wrapped = m is not null;
        }
        return m;
    }

    /// <summary>Searches [start, end) (backwards when start &gt; end).</summary>
    public static Match? FindRange(ScintillaView v, CompiledSearch s, long start, long end)
    {
        long r = Search(v, s, start, end);
        if (r == InvalidPattern) throw new ArgumentException("정규식이 올바르지 않습니다.");
        return r < 0 ? null : Target(v);
    }

    public static void Select(ScintillaView v, Match m)
    {
        long line = v.Call(SCI_LINEFROMPOSITION, (nint)m.Start);
        v.Call(SCI_ENSUREVISIBLEENFORCEPOLICY, (nint)line);
        v.Call(SCI_SETSEL, (nint)m.Start, (nint)m.End);
        v.Call(SCI_SCROLLRANGE, (nint)m.End, (nint)m.Start);
    }

    /// <summary>Replaces the current selection if it is exactly a match. Returns the end of the replacement, or -1.</summary>
    public static long ReplaceSelection(ScintillaView v, CompiledSearch s)
    {
        long a = v.Call(SCI_GETSELECTIONSTART), b = v.Call(SCI_GETSELECTIONEND);
        if (FindRange(v, s, a, b) is not { } m || m.Start != a || m.End != b) return -1;
        long n = ReplaceTarget(v, s);
        return a + n;
    }

    private static long ReplaceTarget(ScintillaView v, CompiledSearch s)
    {
        fixed (byte* p = s.Replacement)
            return v.Call(s.Query.Regex ? SCI_REPLACETARGETRE : SCI_REPLACETARGET, s.Replacement.Length, (nint)p);
    }

    /// <summary>Replaces every match as a single undo step. Returns the number of replacements.</summary>
    public static int ReplaceAll(ScintillaView v, CompiledSearch s)
    {
        int count = 0;
        long pos = 0;
        bool began = false;
        try
        {
            while (true)
            {
                long len = v.Call(SCI_GETLENGTH);
                if (pos > len) break;
                if (FindRange(v, s, pos, len) is not { } m) break;
                if (!began)
                {
                    v.Call(SCI_BEGINUNDOACTION);
                    began = true;
                }
                long n = ReplaceTarget(v, s);
                count++;
                pos = m.Start + n;
                if (m.End == m.Start)
                {
                    // Empty match (e.g. "^"): step over one character to make progress.
                    if (pos >= v.Call(SCI_GETLENGTH)) break;
                    pos = v.Call(SCI_POSITIONAFTER, (nint)pos);
                }
            }
        }
        finally
        {
            if (began) v.Call(SCI_ENDUNDOACTION);
        }
        return count;
    }
}
