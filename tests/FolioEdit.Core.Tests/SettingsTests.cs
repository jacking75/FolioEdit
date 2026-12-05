using FolioEdit.Core.Settings;

namespace FolioEdit.Core.Tests;

public class SettingsTests
{
    [Fact]
    public void Round_trips_and_normalizes()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        var s = new AppSettings { FontName = "Cascadia Mono", FontSize = 13.5, WordWrap = false, Theme = EditorTheme.Dark, TabWidth = 8 };
        s.AddRecent(@"C:\a.txt");
        s.AddRecent(@"C:\b.txt");
        s.AddRecent(@"c:\A.TXT");
        SettingsStore.Save(path, s);

        var r = SettingsStore.Load(path);
        Assert.Equal("Cascadia Mono", r.FontName);
        Assert.Equal(13.5, r.FontSize);
        Assert.False(r.WordWrap);
        Assert.Equal(EditorTheme.Dark, r.Theme);
        Assert.Equal([@"c:\A.TXT", @"C:\b.txt"], r.RecentFiles);
    }

    [Fact]
    public void Missing_or_corrupt_file_gives_defaults()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        Assert.Equal("Consolas", SettingsStore.Load(path).FontName);
        File.WriteAllText(path, "{ not json");
        Assert.True(SettingsStore.Load(path).WordWrap);
        File.WriteAllText(path, """{"FontSize":500,"TabWidth":0}""");
        var s = SettingsStore.Load(path);
        Assert.Equal(72, s.FontSize);
        Assert.Equal(1, s.TabWidth);
    }

    [Fact]
    public void Recent_list_is_capped()
    {
        var s = new AppSettings();
        for (int i = 0; i < 30; i++) s.AddRecent($@"C:\f{i}.txt");
        Assert.Equal(AppSettings.MaxRecentFiles, s.RecentFiles.Count);
        Assert.Equal(@"C:\f29.txt", s.RecentFiles[0]);
    }
}
