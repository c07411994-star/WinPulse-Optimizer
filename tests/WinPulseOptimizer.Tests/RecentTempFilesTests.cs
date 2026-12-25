using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

public sealed class RecentTempFilesTests : IDisposable
{
    private readonly TempDirectory _tmp = new();
    public void Dispose() => _tmp.Dispose();

    // 建立時間無法在所有平台上任意指定，因此以實際的先後順序區分新舊
    private static DateTime CutoffBetweenWrites()
    {
        Thread.Sleep(60);
        var cutoff = DateTime.UtcNow;
        Thread.Sleep(60);
        return cutoff;
    }

    [Fact]
    public void KeepsRecentFiles_AndRemovesOlderOnes()
    {
        var old = _tmp.Write("old", "old.tmp");
        var cutoff = CutoffBetweenWrites();
        var recent = _tmp.Write("recent", "sub", "recent.tmp");

        Assert.Equal((3L, 1), SafeFileCleaner.Scan(_tmp.Root, "*", [], cutoff));
        Assert.Equal((3L, 1), SafeFileCleaner.Clean(_tmp.Root, "*", [], cutoff));

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void KeepsOldFile_ModifiedRecently()
    {
        var log = _tmp.Write("a", "app.log");
        var cutoff = CutoffBetweenWrites();
        File.AppendAllText(log, "b");

        Assert.Equal((0L, 0), SafeFileCleaner.Clean(_tmp.Root, "*", [], cutoff));
        Assert.True(File.Exists(log));
    }

    // 安裝程式解壓出的檔案常保留多年前的修改時間，但建立時間是剛才
    [WindowsFact]
    public void KeepsFreshlyExtractedFile_WithOldModifiedTime()
    {
        var dll = _tmp.Write("x", "setup", "payload.dll");
        File.SetLastWriteTimeUtc(dll, new DateTime(2015, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal((0L, 0), SafeFileCleaner.Clean(_tmp.Root, "*", [], DateTime.UtcNow.AddHours(-24)));
        Assert.True(File.Exists(dll));
    }

    [Fact]
    public void KeepsRecentEmptyDirectories()
    {
        Directory.CreateDirectory(_tmp.PathOf("setup-workdir"));

        SafeFileCleaner.Clean(_tmp.Root, "*", [], DateTime.UtcNow.AddHours(-24));

        Assert.True(Directory.Exists(_tmp.PathOf("setup-workdir")));
    }

    // .NET 在 Linux 上以修改時間代替目錄的建立時間，刪除檔案後會變成「剛建立」
    [WindowsFact]
    public void RemovesDirectories_LeftEmptyByOldFiles()
    {
        _tmp.Write("x", "old-setup", "a.tmp");

        SafeFileCleaner.Clean(_tmp.Root, "*", [], CutoffBetweenWrites());

        Assert.False(Directory.Exists(_tmp.PathOf("old-setup")));
    }
}
