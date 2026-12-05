using FolioEdit.Core.Text;
using static FolioEdit.Editor.Sci;

namespace FolioEdit.Editor;

/// <summary>
/// Feeds decoded UTF-8 chunks straight into a new Scintilla document through ILoader, without
/// attaching it to a view and without undo history.
/// </summary>
internal sealed unsafe class SciLoaderSink : IUtf8Sink, IDisposable
{
    private readonly ScintillaView _factory;
    private readonly nint _sizeHint;
    private readonly bool _noStyles;
    private nint _loader;
    private long _appended, _reported;

    /// <summary>Checked on every chunk; loading on a worker thread is cancelled by throwing.</summary>
    public CancellationToken Cancellation { get; init; }
    /// <summary>Receives the number of UTF-8 bytes added so far (about every 4 MiB).</summary>
    public IProgress<long>? Progress { get; init; }

    /// <param name="noStyles">Allocate no style bytes (documents that will never be highlighted).</param>
    public SciLoaderSink(ScintillaView factory, long sizeHint, bool noStyles = false)
    {
        _factory = factory;
        _sizeHint = (nint)Math.Clamp(sizeHint, 0, int.MaxValue);
        _noStyles = noStyles;
        Create();
    }

    private void Create()
    {
        int options = _sizeHint > int.MaxValue / 2 ? SC_DOCUMENTOPTION_TEXT_LARGE : SC_DOCUMENTOPTION_DEFAULT;
        if (_noStyles) options |= SC_DOCUMENTOPTION_STYLES_NONE;
        // The loader belongs to no window, but creating it must happen on the UI thread.
        _loader = _factory.InvokeRequired
            ? (nint)_factory.Invoke(() => _factory.Call(SCI_CREATELOADER, _sizeHint, options))
            : _factory.Call(SCI_CREATELOADER, _sizeHint, options);
        if (_loader == 0) throw new OutOfMemoryException("Scintilla could not allocate the document.");
    }

    private void** VTable => *(void***)_loader;

    public void Append(ReadOnlySpan<byte> utf8)
    {
        Cancellation.ThrowIfCancellationRequested();
        _appended += utf8.Length;
        if (Progress is not null && _appended - _reported >= 4 * 1024 * 1024)
        {
            _reported = _appended;
            Progress.Report(_appended);
        }
        var addData = (delegate* unmanaged<nint, byte*, nint, int>)VTable[1];
        fixed (byte* p = utf8)
        {
            if (addData(_loader, p, utf8.Length) != SC_STATUS_OK)
                throw new OutOfMemoryException("Scintilla could not grow the document.");
        }
    }

    public void Reset()
    {
        _appended = _reported = 0;
        Release();
        Create();
    }

    /// <summary>Finishes loading. The caller owns one reference to the returned document.</summary>
    public nint Complete()
    {
        var convert = (delegate* unmanaged<nint, nint>)VTable[2];
        nint doc = convert(_loader);
        _loader = 0;
        return doc;
    }

    private void Release()
    {
        if (_loader == 0) return;
        var release = (delegate* unmanaged<nint, int>)VTable[0];
        release(_loader);
        _loader = 0;
    }

    public void Dispose() => Release();
}

/// <summary>
/// Exposes a Scintilla document as two spans around the gap, read directly from native memory.
/// Valid only while the document is attached to <paramref name="view"/> and unmodified.
/// </summary>
internal sealed class SciContent(ScintillaView view) : IUtf8Content
{
    private readonly long _length = view.Call(SCI_GETLENGTH);
    private readonly long _gap = view.Call(SCI_GETGAPPOSITION);

    public long Length => _length;
    public int SegmentCount => 2;

    public ReadOnlySpan<byte> GetSegment(int index)
    {
        long gap = Math.Min(_gap, _length);
        return index == 0 ? view.RangePointer(0, gap) : view.RangePointer(gap, _length - gap);
    }
}
