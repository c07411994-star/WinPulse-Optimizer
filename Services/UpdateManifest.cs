namespace WinPulseOptimizer.Services;

public sealed record UpdateAsset(string Name, string Url, long SizeBytes);

/// <summary>
/// 自動更新的套件挑選與雜湊清單解析（純邏輯，不含網路與 UI）。
/// </summary>
public static class UpdateManifest
{
    public const string LightAssetName = "WinPulse-Portable-Light-win-x64.zip";
    public const string StandaloneAssetName = "WinPulse-Portable-Standalone-win-x64.zip";

    /// <summary>
    /// 獨立版絕不退而選用輕量版：使用者電腦可能沒有 .NET 執行階段，更新後會無法啟動。
    /// </summary>
    public static UpdateAsset? SelectAsset(IReadOnlyCollection<UpdateAsset> assets, bool currentIsStandalone)
    {
        UpdateAsset? Find(string name) =>
            assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        return currentIsStandalone
            ? Find(StandaloneAssetName)
            : Find(LightAssetName) ?? Find(StandaloneAssetName);
    }

    public static string? ParseSha256ForAsset(string checksumsContent, string assetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsContent) || string.IsNullOrWhiteSpace(assetName))
            return null;

        foreach (var rawLine in checksumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length < 66 || line.StartsWith('#')) continue;

            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            var hash = parts[0].Trim();
            var file = parts[^1].Trim().TrimStart('*');
            if (hash.Length == 64 &&
                hash.All(Uri.IsHexDigit) &&
                file.Equals(assetName, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }
        return null;
    }
}
