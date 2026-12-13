using System.Text.RegularExpressions;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class WingetUpdateService
{
    private static readonly Regex WingetRowRegex = new(
        @"^(?<name>.+?)\s{2,}(?<id>[A-Za-z0-9][A-Za-z0-9\.\-\+_]+)\s+(?<ver>(?:<\s*)?[^\s]+)\s+(?<avail>[^\s]+)\s+(?<src>winget|msstore)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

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
            if (line.StartsWith("---"))
            {
                afterSeparator = true;
                continue;
            }
            if (!afterSeparator) continue;

            var match = WingetRowRegex.Match(line);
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

            if (dryRun)
            {
                app.StatusText = "模擬更新完成";
                log?.Invoke($"[模擬預覽] 將執行 winget upgrade --id {app.PackageId}（{app.CurrentVersion} → {app.AvailableVersion}）");
                updated++;
                continue;
            }

            app.StatusText = "正在下載更新...";
            log?.Invoke($"正在更新 {app.Name} ({app.PackageId})...");
            try
            {
                var res = await ProcessRunner.RunAsync(
                    "winget.exe",
                    $"upgrade --id \"{app.PackageId}\" --exact --silent --accept-package-agreements --accept-source-agreements",
                    log,
                    cancellationToken: ct,
                    useUtf8: true);

                if (res.Success)
                {
                    app.StatusText = "✔ 已更新";
                    app.IsSelected = false;
                    updated++;
                    log?.Invoke($"[完成] {app.Name} 已更新至 {app.AvailableVersion}。");
                }
                else
                {
                    app.StatusText = "更新略過/失敗";
                    failed++;
                    log?.Invoke($"[略過] {app.Name} 靜默更新未完成（可能程式開啟中或需手動安裝）。");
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
