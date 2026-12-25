using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

/// <summary>僅在找得到 powershell.exe 時執行（Windows CI 一律具備）。</summary>
public sealed class PowerShellFactAttribute : FactAttribute
{
    public PowerShellFactAttribute()
    {
        var found = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, "powershell.exe")));
        if (!found) Skip = "powershell.exe not found on PATH";
    }
}

public class PowerShellTests
{
    private const string Tricky = "C:\\使用者\\王小明's ‘工具’\\new\\u0041 $env:PATH.exe";

    [Fact]
    public void ToLiteral_IsAsciiOnly_AndQuotesPlainText()
    {
        Assert.Equal("'it''s C:\\new'", PowerShellScript.ToLiteral("it's C:\\new"));
        Assert.All(PowerShellScript.ToLiteral(Tricky), c => Assert.InRange(c, ' ', '~'));
    }

    [PowerShellFact]
    public async Task Runner_ExecutesMultiLineBlocks()
    {
        // 與還原點／排程／移除 UWP 相同的腳本型態：修正前會被靜默丟棄並回傳 0
        var res = await ProcessRunner.RunPowerShellAsync("""
            try {
                Write-Output 'BLOCK_OK'
            } catch {
                exit 1
            }
            """);

        Assert.Equal("BLOCK_OK", res.StdOut);
        Assert.Equal("", res.StdErr);
    }

    [PowerShellFact]
    public async Task Runner_PropagatesExitCodeFromBlock()
    {
        var res = await ProcessRunner.RunPowerShellAsync("""
            try {
                throw 'boom'
            } catch {
                exit 7
            }
            """);

        Assert.Equal(7, res.ExitCode);
    }

    [PowerShellFact]
    public async Task Runner_RoundTripsNonAsciiLiterals()
    {
        var res = await ProcessRunner.RunPowerShellAsync($"Write-Output {PowerShellScript.ToLiteral(Tricky)}");
        Assert.Equal(Tricky, res.StdOut);
    }
}
