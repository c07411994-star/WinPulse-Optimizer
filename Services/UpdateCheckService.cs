using System.Net.Http;
using System.Text.Json;

namespace WinPulseOptimizer.Services;

public sealed record UpdateCheckResult(
    bool Success,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message);

public static class UpdateCheckService
{
    public const string CurrentVersionText = "2.7.0";
    private const string LatestReleaseApi = "https://api.github.com/repos/c07411994-star/WinPulse-Optimizer/releases/latest";
    private const string FallbackReleasesPage = "https://github.com/c07411994-star/WinPulse-Optimizer/releases";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WinPulseOptimizer/{CurrentVersionText}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken ct = default)
    {
        try
        {
            var json = await SharedHttpClient.GetStringAsync(LatestReleaseApi, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "") : "";
            var rawUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
            var url = !string.IsNullOrWhiteSpace(rawUrl) &&
                      rawUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                ? rawUrl
                : FallbackReleasesPage;

            var latestClean = tag.TrimStart('v', 'V').Trim();
            bool hasUpdate = false;
            if (Version.TryParse(CurrentVersionText, out var curV) && Version.TryParse(latestClean, out var latV))
            {
                hasUpdate = latV > curV;
            }

            var msg = hasUpdate
                ? $"發現新版本 v{latestClean}（目前為 v{CurrentVersionText}），是否開啟 GitHub 下載頁面？"
                : $"目前使用的 v{CurrentVersionText} 已是最新版本！";

            return new UpdateCheckResult(true, hasUpdate, CurrentVersionText, latestClean, url, msg);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                false,
                false,
                CurrentVersionText,
                CurrentVersionText,
                FallbackReleasesPage,
                $"無法連線至 GitHub 檢查更新（{ex.Message}）。");
        }
    }
}
