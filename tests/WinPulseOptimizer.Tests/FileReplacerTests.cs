using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

public sealed class FileReplacerTests : IDisposable
{
    private readonly TempDirectory _tmp = new();
    private string Staged => _tmp.PathOf("staging", "app.exe");
    private string Target => _tmp.PathOf("app.exe");
    private string Backup => Target + ".old";

    public FileReplacerTests()
    {
        _tmp.Write("new", "staging", "app.exe");
        _tmp.Write("old", "app.exe");
    }

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Replace_SwapsFileAndKeepsBackup()
    {
        _tmp.Write("ancient", "app.exe.old");

        FileReplacer.Replace(Staged, Target, Backup);

        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Equal("old", File.ReadAllText(Backup));
        Assert.False(File.Exists(Target + ".new"));
    }

    [Fact]
    public void Replace_LeavesOriginalUntouched_WhenCopyFails()
    {
        File.Delete(Staged);

        Assert.ThrowsAny<IOException>(() => FileReplacer.Replace(Staged, Target, Backup));

        Assert.Equal("old", File.ReadAllText(Target));
    }

    [Fact]
    public void Replace_RollsBack_WhenFinalRenameFails_AndRetrySucceeds()
    {
        void FailFinalMove(string from, string to)
        {
            if (to == Target) throw new IOException("locked");
            File.Move(from, to);
        }

        for (int i = 0; i < 3; i++)
        {
            Assert.Throws<IOException>(() => FileReplacer.Replace(Staged, Target, Backup, FailFinalMove));
            Assert.Equal("old", File.ReadAllText(Target));
            Assert.False(File.Exists(Target + ".new"));
        }

        FileReplacer.Replace(Staged, Target, Backup);
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Equal("old", File.ReadAllText(Backup));
    }

    [Fact]
    public void Replace_KeepsOnlyGoodBackup_WhenResumingAfterCrashBetweenRenames()
    {
        File.Move(Target, Backup);

        FileReplacer.Replace(Staged, Target, Backup);

        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Equal("old", File.ReadAllText(Backup));
    }
}
