using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

public class UpdateManifestTests
{
    private static readonly UpdateAsset Light = new(UpdateManifest.LightAssetName, "https://example.com/l", 1);
    private static readonly UpdateAsset Standalone = new(UpdateManifest.StandaloneAssetName, "https://example.com/s", 2);
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('B', 64);

    [Fact]
    public void SelectAsset_PrefersMatchingEdition()
    {
        Assert.Same(Light, UpdateManifest.SelectAsset([Standalone, Light], currentIsStandalone: false));
        Assert.Same(Standalone, UpdateManifest.SelectAsset([Light, Standalone], currentIsStandalone: true));
    }

    [Fact]
    public void SelectAsset_FallsBackOnlyTowardsStandalone()
    {
        Assert.Same(Standalone, UpdateManifest.SelectAsset([Standalone], currentIsStandalone: false));
        Assert.Null(UpdateManifest.SelectAsset([Light], currentIsStandalone: true));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ParseSha256_FindsRequestedAsset(string newline)
    {
        var sums = string.Join(newline, $"{HashA}  {Light.Name}", $"{HashB} *{Standalone.Name}", "");
        Assert.Equal(HashA, UpdateManifest.ParseSha256ForAsset(sums, Light.Name));
        Assert.Equal(HashB.ToLowerInvariant(), UpdateManifest.ParseSha256ForAsset(sums, Standalone.Name));
    }

    [Fact]
    public void ParseSha256_RejectsMissingOrMalformedEntries()
    {
        Assert.Null(UpdateManifest.ParseSha256ForAsset("", Light.Name));
        Assert.Null(UpdateManifest.ParseSha256ForAsset($"{HashA}  other.zip", Light.Name));
        Assert.Null(UpdateManifest.ParseSha256ForAsset($"{new string('z', 64)}  {Light.Name}", Light.Name));
        Assert.Null(UpdateManifest.ParseSha256ForAsset($"{HashA[..40]}  {Light.Name}", Light.Name));
    }
}
