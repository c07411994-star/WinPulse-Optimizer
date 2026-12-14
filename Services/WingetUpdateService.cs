using System.Text.RegularExpressions;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class WingetUpdateService
{
    private const int ExitCodeRebootRequired = 3010;

    // Primary matcher: standard multi-space column separation
    private static readonly Regex WingetRowStrictRegex = new(
        @"^(?<name>.+?)\s{2,}(?<id>[A-Za-z0-9][A-Za-z0-9\.\-\+_]+)\s+(?<ver>(?:<\s*)?[^\s]+)\s+(?<avail>[^\s]+)\s+(?<src>winget|msstore)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Fallback matcher: handles long/CJK names truncated with '…' or CJK column misalignment leaving a single space before Id
    private static readonly Regex WingetRowFallbackRegex = new(
        @"^(?<name>.+?)(?:(?<=…)\s+(?<id>[A-Za-z0-9][A-Za-z0-9\.\-\+_]+)|\s+(?<id>[A-Za-z0-9][A-Za-z0-9\.\-\+_]*\.[A-Za-z0-9\.\-\+_]+|[A-Z0-9]{10,14}))\s+(?<ver>(?:<\s*)?[^\s]+)\s+(?<avail>[^\s]+)\s+(?<src>winget|msstore)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] FooterStopMarkers =
    [
        "upgrades available",
        "upgrade available",
        "explicit targeting",
        "cannot be determined",
        "have pins",
        "可用的升級",
        "需要明確",
        "明確鎖定",
        "明確指定",
        "無法判斷",
        "已釘選"
    ];

    private static bool IsFooterOrSecondarySectionLine(string line)
    {
        foreach (var marker in FooterStopMarkers)
        {
            if (line.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public async Task<(bool Available, List<WingetAppItem> Apps)> ScanUpgradesAsync(
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var check = await ProcessRunner.RunAsync("where.exe", "winget.exe", cancellationToken: ct);
        if (!check.Success)
        {
            log?.Invoke("[提示] 系統尚未安裝 winget（應用程式安裝程式），可至 Microsoft Store 免費安裝。");
            return (false, []);
        }

        log?.Invoke("正在透過 winget 掃描本機已安裝軟體的新版本（約需 5～15 秒）...");
        var res = await ProcessRunner.RunAsync(
            "winget.exe",
            "upgrade --accept-source-agreements",
            cancellationToken: ct,
            useUtf8: true);

        var items = new List<WingetAppItem>();
        var lines = res.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        bool afterSeparator = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("---", StringComparison.Ordinal))
            {
                // A second separator indicates a secondary table (e.g., explicit-targeting/pinned packages) -> stop
                if (afterSeparator)
                    break;
                afterSeparator = true;
                continue;
            }
            if (!afterSeparator) continue;

            if (IsFooterOrSecondarySectionLine(line))
                break;

            var match = WingetRowStrictRegex.Match(line);
            if (!match.Success)
                match = WingetRowFallbackRegex.Match(line);
            if (!match.Success) continue;

            var name = match.Groups["name"].Value.Trim();
            var id = match.Groups["id"].Value.Trim();
            var ver = match.Groups["ver"].Value.Trim();
            var avail = match.Groups["avail"].Value.Trim();
            var src = match.Groups["src"].Value.Trim();

            if (string.IsNullOrWhiteSpace(id) || items.Any(x => x.PackageId.Equals(id, StringComparison.OrdinalIgnoreCase)))
                continue;

            items.Add(new WingetAppItem
            {
                Name = name,
                PackageId = id,
                CurrentVersion = ver,
                AvailableVersion = avail,
                Source = src,
                IsSelected = true
            });
        }

        log?.Invoke($"軟體版本掃描完成：發現 {items.Count} 款可更新的應用程式。");
        return (true, items);
    }

    public async Task<(int Updated, int Failed, bool Cancelled)> UpgradeSelectedAsync(
        IEnumerable<WingetAppItem> selectedApps,
        bool dryRun,
        Action<string>? log = null,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        var list = selectedApps.ToList();
        int updated = 0;
        int failed = 0;
        int index = 0;

        foreach (var app in list)
        {
            if (ct.IsCancellationRequested)
            {
                app.StatusText = "已取消";
                continue;
            }

            index++;
            double pct = list.Count > 0 ? (index - 1) * 100.0 / list.Count : 0;
            onProgress?.Invoke(pct, $"正在更新 ({index}/{list.Count})：{app.Name}");

            var sourceArg = string.IsNullOrWhiteSpace(app.Source) ? "" : $" --source \"{app.Source}\"";

            if (dryRun)
            {
                app.StatusText = "模擬更新完成";
                log?.Invoke($"[模擬預覽] 將執行 winget upgrade --id \"{app.PackageId}\" --exact{sourceArg}（{app.CurrentVersion} → {app.AvailableVersion}）");
                updated++;
                continue;
            }

            app.StatusText = "正在下載更新...";
            log?.Invoke($"正在更新 {app.Name} ({app.PackageId})...");
            try
            {
                var res = await ProcessRunner.RunAsync(
                    "winget.exe",
                    $"upgrade --id \"{app.PackageId}\" --exact{sourceArg} --silent --accept-package-agreements --accept-source-agreements",
                    log,
                    cancellationToken: ct,
                    useUtf8: true);

                bool rebootRequired = res.ExitCode == ExitCodeRebootRequired;
                if (res.Success || rebootRequired)
                {
                    app.StatusText = rebootRequired ? "✔ 已更新（需重開機）" : "✔ 已更新";
                    app.IsSelected = false;
                    updated++;
                    log?.Invoke(rebootRequired
                        ? $"[完成] {app.Name} 已更新至 {app.AvailableVersion}（系統回報 3010，重新開機後生效）。"
                        : $"[完成] {app.Name} 已更新至 {app.AvailableVersion}。");
                }
                else
                {
                    app.StatusText = "更新略過/失敗";
                    failed++;
                    log?.Invoke($"[略過] {app.Name} 靜默更新未完成（代碼 {res.ExitCode}，可能程式開啟中或需手動安裝）。");
                }
            }
            catch (OperationCanceledException)
            {
                app.StatusText = "已取消";
                log?.Invoke($"[已取消] 使用者中止了 {app.Name} 與後續軟體的更新。");
                foreach (var remaining in list.Skip(index))
                    remaining.StatusText = "已取消";
                return (updated, failed, true);
            }
        }

        onProgress?.Invoke(100, "批次軟體更新結束");
        return (updated, failed, ct.IsCancellationRequested);
    }
}
