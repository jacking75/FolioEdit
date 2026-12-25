using FolioEdit.Core.IO;

namespace FolioEdit.Core.Tests;

public class AtomicFileWriterTests
{
    [Fact]
    public void Writes_new_and_replaces_existing_files()
    {
        using var dir = new TempDir();
        string path = dir.File("a.txt");
        var stamp1 = AtomicFileWriter.Write(path, s => s.Write("one"u8));
        Assert.Equal("one", File.ReadAllText(path));
        Assert.Equal(3, stamp1.Length);

        var stamp2 = AtomicFileWriter.Write(path, s => s.Write("second"u8));
        Assert.Equal("second", File.ReadAllText(path));
        Assert.NotEqual(stamp1.Hash, stamp2.Hash);
        Assert.Equal(SourceChange.HashFile(path), stamp2.Hash);
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void A_stale_window_cannot_silently_replace_another_windows_save()
    {
        using var dir = new TempDir();
        string path = dir.File("shared.txt");
        var initial = AtomicFileWriter.WriteDocument(path, null, s => s.Write("aaa"u8));
        var next = AtomicFileWriter.WriteDocument(path, initial, s => s.Write("bbb"u8));
        File.SetLastWriteTimeUtc(path, new DateTime(initial.LastWriteUtcTicks, DateTimeKind.Utc));
        var conflict = Assert.Throws<SaveConflictException>(() =>
            AtomicFileWriter.WriteDocument(path, initial, s => s.Write("ccc"u8)));
        Assert.Equal(next.Hash, conflict.Current.Hash);
        Assert.Equal("bbb", File.ReadAllText(path));
        Assert.Throws<SaveConflictException>(() =>
            AtomicFileWriter.WriteDocument(path, null, s => s.Write("new"u8)));

        // Another window saved again while the overwrite prompt was open.
        AtomicFileWriter.WriteDocument(path, next, s => s.Write("ddd"u8));
        var latest = Assert.Throws<SaveConflictException>(() =>
            AtomicFileWriter.WriteDocument(path, conflict.Current, s => s.Write("ccc"u8)));
        Assert.Equal("ddd", File.ReadAllText(path));
        AtomicFileWriter.WriteDocument(path, latest.Current, s => s.Write("ccc"u8));
        Assert.Equal("ccc", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task Simultaneous_saves_from_the_same_version_have_only_one_winner()
    {
        using var dir = new TempDir();
        string path = dir.File("shared.txt");
        var initial = AtomicFileWriter.WriteDocument(path, null, s => s.Write("old"u8));
        using var barrier = new Barrier(2);
        Task<bool> Save(byte value) => Task.Run(() =>
        {
            try
            {
                AtomicFileWriter.WriteDocument(path, initial, s =>
                {
                    s.WriteByte(value);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(5)));
                });
                return true;
            }
            catch (SaveConflictException) { return false; }
            catch (SaveException e) when (e.Kind == SaveErrorKind.Locked) { return false; }
        });
        var results = await Task.WhenAll(Save(1), Save(2));
        Assert.NotEqual(results[0], results[1]);
        Assert.Equal(results[0] ? 1 : 2, (int)Assert.Single(File.ReadAllBytes(path)));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void Failure_while_writing_keeps_original_and_removes_temp()
    {
        using var dir = new TempDir();
        string path = dir.File("keep.txt");
        File.WriteAllText(path, "original");
        Assert.Throws<InvalidOperationException>(() => AtomicFileWriter.Write(path, s =>
        {
            s.Write("partial"u8);
            throw new InvalidOperationException("boom");
        }));
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void Read_only_target_reports_access_denied()
    {
        using var dir = new TempDir();
        string path = dir.File("ro.txt");
        File.WriteAllText(path, "original");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        var ex = Assert.Throws<SaveException>(() => AtomicFileWriter.Write(path, s => s.Write("new"u8)));
        Assert.Equal(SaveErrorKind.AccessDenied, ex.Kind);
        File.SetAttributes(path, FileAttributes.Normal);
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void Locked_target_reports_locked()
    {
        using var dir = new TempDir();
        string path = dir.File("locked.txt");
        File.WriteAllText(path, "original");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Assert.Throws<SaveException>(() => AtomicFileWriter.Write(path, s => s.Write("new"u8)));
            Assert.Equal(SaveErrorKind.Locked, ex.Kind);
        }
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void Missing_folder_reports_not_found()
    {
        using var dir = new TempDir();
        var ex = Assert.Throws<SaveException>(() => AtomicFileWriter.Write(dir.File("nope\\x.txt"), s => s.Write("x"u8)));
        Assert.Equal(SaveErrorKind.NotFound, ex.Kind);
    }

    [Fact]
    public void Classifies_disk_full()
    {
        var ex = AtomicFileWriter.Classify(new IOException("full", unchecked((int)0x80070070)));
        Assert.Equal(SaveErrorKind.DiskFull, ex.Kind);
    }

    [Fact]
    public void Source_change_detection()
    {
        using var dir = new TempDir();
        string path = dir.File("s.txt");
        var stamp = AtomicFileWriter.Write(path, s => s.Write("abc"u8));
        Assert.Equal(SourceStatus.Unchanged, SourceChange.Check(path, stamp));

        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(SourceStatus.Unchanged, SourceChange.Check(path, stamp)); // touched, same bytes

        File.WriteAllText(path, "abd");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(10));
        Assert.Equal(SourceStatus.Changed, SourceChange.Check(path, stamp));

        File.Delete(path);
        Assert.Equal(SourceStatus.Missing, SourceChange.Check(path, stamp));
    }
}
