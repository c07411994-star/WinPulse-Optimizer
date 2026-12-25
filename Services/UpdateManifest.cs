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

public enum AutoUpdateAction
{
    /// <summary>沒有新版，或這次無法連線。</summary>
    None,
    /// <summary>已公開但附件尚未上傳完成，稍後再查。</summary>
    WaitForAssets,
    /// <summary>可在背景下載並驗證。</summary>
    DownloadSilently,
    /// <summary>這個版本沒有可驗證的附件，只能請使用者手動下載。</summary>
    ShowManualDownload
}

/// <summary>背景自動更新的時機判斷（純邏輯，不含網路與 UI）。</summary>
public static class AutoUpdatePolicy
{
    // 新版公開後約需 1～2 分鐘才會附上下載檔，期間不可誤判為只能手動下載
    public const int MaxAssetChecks = 15;

    public static (AutoUpdateAction Action, TimeSpan NextCheck) Decide(
        bool success, bool hasUpdate, bool canSelfUpdate, int assetChecks)
    {
        if (!success) return (AutoUpdateAction.None, TimeSpan.FromMinutes(15));

        var regular = TimeSpan.FromHours(6);
        if (!hasUpdate) return (AutoUpdateAction.None, regular);
        if (canSelfUpdate) return (AutoUpdateAction.DownloadSilently, regular);
        return assetChecks < MaxAssetChecks
            ? (AutoUpdateAction.WaitForAssets, TimeSpan.FromMinutes(1))
            : (AutoUpdateAction.ShowManualDownload, regular);
    }

    /// <summary>避免附件版本有誤時反覆下載、重啟。</summary>
    public static bool IsNewer(string? candidate, string current)
    {
        // FileVersion 為四段、目前版本為三段，直接比較會把 2.11.0.0 視為比 2.11.0 新
        return Version.TryParse(candidate, out var c)
            && Version.TryParse(current, out var v)
            && new Version(c.Major, c.Minor, Math.Max(c.Build, 0)) > new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }
}
