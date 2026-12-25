using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

public sealed class DnsBackupStoreTests : IDisposable
{
    private const string Id = "{ABC}";
    private static readonly DnsConfiguration Custom = new(["192.168.1.53", "10.0.0.53"], ["fd00::53"]);
    private static readonly DnsConfiguration Cloudflare = new(["1.1.1.1", "1.0.0.1"], ["2606:4700:4700::1111"]);
    private static readonly DnsConfiguration Google = new(["8.8.8.8"], []);

    private readonly TempDirectory _tmp = new();
    private DnsBackupStore Store => new(_tmp.PathOf("data", "dns_backup.json")); // 每次重建，確認內容確實存檔
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void KeepsFirstOriginal_AcrossConsecutivePresets()
    {
        Store.RecordBeforeChange(Id, "Wi-Fi", Custom, Cloudflare);
        Store.UpdateLastApplied(Id, Cloudflare);
        Store.RecordBeforeChange(Id, "Wi-Fi", Cloudflare, Google);

        var entry = Store.Find(Id.ToLowerInvariant())!;
        Assert.Equal(Custom.V4, entry.Original.V4);
        Assert.Equal(Custom.V6, entry.Original.V6);
        Assert.True(Google.SameAs(entry.LastApplied));
    }

    [Fact]
    public void KeepsOriginal_WhenAppStoppedBeforeRecordingResult()
    {
        Store.RecordBeforeChange(Id, "Wi-Fi", Custom, Cloudflare);
        Store.RecordBeforeChange(Id, "Wi-Fi", Cloudflare, Google);
        Assert.True(Custom.SameAs(Store.Find(Id)!.Original));
    }

    [Fact]
    public void ReplacesOriginal_WhenUserChangedDnsThemselves()
    {
        Store.RecordBeforeChange(Id, "Wi-Fi", Google, Cloudflare);
        Store.RecordBeforeChange(Id, "Wi-Fi", Custom, Cloudflare);
        Assert.True(Custom.SameAs(Store.Find(Id)!.Original));
    }

    [Fact]
    public void AdaptersAreIndependent()
    {
        Store.RecordBeforeChange(Id, "Wi-Fi", Custom, Cloudflare);
        Store.RecordBeforeChange("{DEF}", "Ethernet", Google, Cloudflare);
        Store.Remove(Id);

        Assert.Null(Store.Find(Id));
        Assert.True(Google.SameAs(Store.Find("{DEF}")!.Original));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("1.1.1.1,1.0.0.1", "1.1.1.1|1.0.0.1")]
    [InlineData("1.1.1.1 1.0.0.1", "1.1.1.1|1.0.0.1")]
    [InlineData("2606:4700:4700:0:0:0:0:1111,junk", "2606:4700:4700::1111")]
    public void ParsesRegistryFormats(string? raw, string expected) =>
        Assert.Equal(expected, string.Join("|", DnsConfiguration.ParseServers(raw)));
}
