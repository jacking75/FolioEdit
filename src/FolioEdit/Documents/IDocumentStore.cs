using FolioEdit.Core.IO;
using FolioEdit.Core.Text;

namespace FolioEdit.Documents;

/// <summary>
/// Where a document's bytes live. Local files today; Google Drive plugs in here later
/// (selected by <see cref="DocumentBuffer.Storage"/>).
/// </summary>
internal interface IDocumentStore
{
    string Kind { get; }
    string DescribeLocation(DocumentBuffer doc);
    TextReadResult Load(DocumentBuffer doc, IUtf8Sink sink, TextEncodingKind? forced);
    FileStamp Save(string target, FileStamp? expected, IUtf8Content content, TextFormat format);
}

/// <summary>
/// Drive documents read their text from the local cached copy; uploads go through the Drive
/// commands (asynchronous, with conflict checks), never through this synchronous path.
/// </summary>
internal sealed class DriveCacheStore : IDocumentStore
{
    public static DriveCacheStore Instance { get; } = new();

    public string Kind => "drive";

    public string DescribeLocation(DocumentBuffer doc)
        => doc.Drive is { } d ? "Google Drive · " + (d.FolderPath ?? "폴더 미지정") : "Google Drive";

    public TextReadResult Load(DocumentBuffer doc, IUtf8Sink sink, TextEncodingKind? forced)
        => TextFileReader.Read(doc.SourcePath ?? throw new InvalidOperationException("Drive document has no cached copy."), sink, forced);

    public FileStamp Save(string target, FileStamp? expected, IUtf8Content content, TextFormat format)
        => throw new NotSupportedException("Drive documents are uploaded with the Drive commands.");
}

internal sealed class LocalDocumentStore : IDocumentStore
{
    public static LocalDocumentStore Instance { get; } = new();

    public string Kind => "local";

    public string DescribeLocation(DocumentBuffer doc)
        => doc.Path is { } p ? System.IO.Path.GetDirectoryName(p) ?? p : "저장되지 않은 새 문서";

    public TextReadResult Load(DocumentBuffer doc, IUtf8Sink sink, TextEncodingKind? forced)
        => TextFileReader.Read(doc.Path ?? throw new InvalidOperationException("Document has no path."), sink, forced);

    public FileStamp Save(string target, FileStamp? expected, IUtf8Content content, TextFormat format)
        => AtomicFileWriter.WriteDocument(target, expected, stream => TextEncoder.Write(content, format, stream));
}
