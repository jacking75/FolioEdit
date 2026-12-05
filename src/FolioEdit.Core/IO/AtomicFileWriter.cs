using System.IO.Hashing;
using FolioEdit.Core.Text;

namespace FolioEdit.Core.IO;

public enum SaveErrorKind
{
    Other,
    DiskFull,
    AccessDenied,
    Locked,
    NotFound,
}

public sealed class SaveException(SaveErrorKind kind, string message, Exception? inner) : IOException(message, inner)
{
    public SaveErrorKind Kind { get; } = kind;
}

/// <summary>
/// Writes a file by creating a temporary file in the same folder, flushing it to disk and then
/// swapping it into place. If anything fails, the original file is left untouched.
/// </summary>
public static class AtomicFileWriter
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorHandleDiskFull = 39;
    private const int ErrorDiskFull = 112;
    private const int ErrorUnableToRemoveReplaced = 1175;
    private const int ErrorUnableToMoveReplacement = 1176;
    private const int ErrorUserMappedFile = 1224;

    public static FileStamp Write(string path, Action<Stream> writeContent)
    {
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full) ?? throw new SaveException(SaveErrorKind.NotFound, "Invalid path.", null);
        string temp = Path.Combine(dir, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        ulong hash;
        long length;
        try
        {
            using (var fs = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 64 * 1024,
            }))
            {
                var hashing = new HashingWriteStream(fs);
                writeContent(hashing);
                fs.Flush(flushToDisk: true);
                hash = hashing.Hash.GetCurrentHashAsUInt64();
                length = hashing.Length;
            }

            if (File.Exists(full))
            {
                try
                {
                    File.Replace(temp, full, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (IOException ex) when (Win32Code(ex) is ErrorUnableToRemoveReplaced or ErrorUnableToMoveReplacement)
                {
                    // ReplaceFile can fail on some file systems; a plain overwrite move is still atomic per file.
                    File.Move(temp, full, overwrite: true);
                }
            }
            else
            {
                File.Move(temp, full);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            if (ex is SaveException) throw;
            throw Classify(ex);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        return new FileStamp(length, File.GetLastWriteTimeUtc(full).Ticks, hash);
    }

    public static SaveException Classify(Exception ex)
    {
        var kind = ex switch
        {
            UnauthorizedAccessException => SaveErrorKind.AccessDenied,
            DirectoryNotFoundException or FileNotFoundException => SaveErrorKind.NotFound,
            IOException io => Win32Code(io) switch
            {
                ErrorDiskFull or ErrorHandleDiskFull => SaveErrorKind.DiskFull,
                ErrorSharingViolation or ErrorLockViolation or ErrorUnableToRemoveReplaced
                    or ErrorUnableToMoveReplacement or ErrorUserMappedFile => SaveErrorKind.Locked,
                ErrorAccessDenied => SaveErrorKind.AccessDenied,
                ErrorFileNotFound or ErrorPathNotFound => SaveErrorKind.NotFound,
                _ => SaveErrorKind.Other,
            },
            _ => SaveErrorKind.Other,
        };
        return new SaveException(kind, ex.Message, ex);
    }

    private static int Win32Code(Exception ex) => ex.HResult & 0xFFFF;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private sealed class HashingWriteStream(Stream inner) : Stream
    {
        public XxHash3 Hash { get; } = new();
        private long _length;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Hash.Append(buffer);
            inner.Write(buffer);
            _length += buffer.Length;
        }
    }
}
