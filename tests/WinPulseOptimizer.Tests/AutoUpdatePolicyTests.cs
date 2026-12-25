using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

public sealed class AutoUpdatePolicyTests
{
    [Fact]
    public void DownloadsSilently_WhenVerifiedAssetIsReady() =>
        Assert.Equal(AutoUpdateAction.DownloadSilently, AutoUpdatePolicy.Decide(true, true, true, 0).Action);

    // 發佈後附件約 1.5 分鐘才上傳完成；修正前會在這段時間直接改成手動下載
    [Fact]
    public void WaitsForAssets_WhenReleaseWasJustPublished()
    {
        var (action, next) = AutoUpdatePolicy.Decide(true, true, false, 0);
        Assert.Equal(AutoUpdateAction.WaitForAssets, action);
        Assert.InRange(next, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2));
    }

    [Fact]
    public void FallsBackToManualDownload_WhenAssetsNeverAppear() =>
        Assert.Equal(AutoUpdateAction.ShowManualDownload,
            AutoUpdatePolicy.Decide(true, true, false, AutoUpdatePolicy.MaxAssetChecks).Action);

    // 未登入的 GitHub API 每小時限 60 次
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChecksAgainLater_WithoutHammeringGitHub(bool success)
    {
        var (action, next) = AutoUpdatePolicy.Decide(success, false, false, 0);
        Assert.Equal(AutoUpdateAction.None, action);
        Assert.True(next >= TimeSpan.FromMinutes(10));
    }

    [Theory]
    [InlineData("2.12.0.0", "2.11.0", true)]
    [InlineData("2.11.0.0", "2.11.0", false)]
    [InlineData("2.10.0.0", "2.11.0", false)]
    [InlineData("", "2.11.0", false)]
    [InlineData(null, "2.11.0", false)]
    public void IsNewer_ComparesFileVersionWithCurrent(string? candidate, string current, bool expected) =>
        Assert.Equal(expected, AutoUpdatePolicy.IsNewer(candidate, current));
}
