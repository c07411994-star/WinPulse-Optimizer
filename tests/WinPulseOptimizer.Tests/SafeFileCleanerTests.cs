using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

public sealed class SafeFileCleanerTests : IDisposable
{
    private readonly TempDirectory _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Clean_RemovesFilesAndEmptyDirectories_ButKeepsRoot()
    {
        _tmp.Write("12345", "a.tmp");
        _tmp.Write("123", "sub", "deep", "b.tmp");

        Assert.Equal((8L, 2), SafeFileCleaner.Clean(_tmp.Root, "*", []));

        Assert.True(Directory.Exists(_tmp.Root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tmp.Root));
    }

    [Fact]
    public void Clean_NeverTouchesProtectedDirectories()
    {
        var native = _tmp.Write("dll", ".net", "WinPulseOptimizer", "native.dll");
        var snapshot = _tmp.Write("{}", "WinPulseOptimizer", "Backups", "s.json");
        Directory.CreateDirectory(_tmp.PathOf(".net", "empty"));
        var sibling = _tmp.Write("x", ".network", "junk.tmp");

        // 尾端分隔符號不應影響比對（AppContext.BaseDirectory 一律帶有分隔符號）
        string[] protectedDirs = [_tmp.PathOf(".net") + Path.DirectorySeparatorChar, _tmp.PathOf("WinPulseOptimizer")];

        Assert.Equal((1L, 1), SafeFileCleaner.Scan(_tmp.Root, "*", protectedDirs));
        Assert.Equal((1L, 1), SafeFileCleaner.Clean(_tmp.Root, "*", protectedDirs));

        Assert.True(File.Exists(native));
        Assert.True(File.Exists(snapshot));
        Assert.True(Directory.Exists(_tmp.PathOf(".net", "empty")));
        Assert.False(File.Exists(sibling));
    }

    [Fact]
    public void Clean_StillWorks_WhenProtectedDirectoryContainsRoot()
    {
        _tmp.Write("x", "cache", "a.tmp");
        Assert.Equal((1L, 1), SafeFileCleaner.Clean(_tmp.PathOf("cache"), "*", [_tmp.Root]));
    }

    [Fact]
    public void Clean_WithPattern_OnlyMatchesTopLevelFiles()
    {
        _tmp.Write("x", "thumbcache_32.db");
        var other = _tmp.Write("x", "keep.txt");
        var nested = _tmp.Write("x", "sub", "thumbcache_64.db");

        Assert.Equal((1L, 1), SafeFileCleaner.Clean(_tmp.Root, "thumbcache_*.db", []));

        Assert.True(File.Exists(other));
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Clean_RemovesReadOnlyFiles()
    {
        File.SetAttributes(_tmp.Write("x", "ro.tmp"), FileAttributes.ReadOnly);
        Assert.Equal((1L, 1), SafeFileCleaner.Clean(_tmp.Root, "*", []));
    }

    [Fact]
    public void Clean_DoesNotFollowLinks()
    {
        using var outside = new TempDirectory();
        var precious = outside.Write("x", "precious.txt");
        try
        {
            Directory.CreateSymbolicLink(_tmp.PathOf("link"), outside.Root);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            return; // 未啟用開發人員模式的 Windows 無法建立符號連結
        }

        SafeFileCleaner.Clean(_tmp.Root, "*", []);
        SafeFileCleaner.Clean(_tmp.PathOf("link"), "*", []);

        Assert.True(File.Exists(precious));
    }

    [Theory]
    [InlineData("")]
    [InlineData("does-not-exist")]
    public void MissingDirectory_IsIgnored(string dir) =>
        Assert.Equal((0L, 0), SafeFileCleaner.Clean(dir.Length == 0 ? "" : _tmp.PathOf(dir), "*", []));
}
