using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class DebloatService
{
    public List<BloatwareAppItem> CreateCatalog() =>
    [
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.BingNews",
            DisplayName = "Microsoft 新聞 (Bing News)",
            Description = "內建新聞推播應用程式。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.BingWeather",
            DisplayName = "Microsoft 天氣 (Bing Weather)",
            Description = "內建天氣預報與資訊流 App。",
            RecommendedRemove = false
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.MicrosoftSolitaireCollection",
            DisplayName = "Microsoft 接龍合輯",
            Description = "預載含廣告的紙牌遊戲合輯。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Clipchamp.Clipchamp",
            DisplayName = "Clipchamp 影片剪輯器",
            Description = "Windows 11 預載線上剪輯推廣軟體。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.MicrosoftOfficeHub",
            DisplayName = "Microsoft 365 (Office 推播中心)",
            Description = "僅為啟動與推廣訂閱用的網頁殼程式，不影響本機 Word/Excel。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.Getstarted",
            DisplayName = "Windows 入門指南 (Tips)",
            Description = "新手教學提示 App。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.WindowsFeedbackHub",
            DisplayName = "意見反應中樞 (Feedback Hub)",
            Description = "向微軟回報問題的預載工具。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.People",
            DisplayName = "連絡人 (People)",
            Description = "舊版內建連絡人整合 App。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.Todos",
            DisplayName = "Microsoft To Do",
            Description = "內建待辦事項應用程式。",
            RecommendedRemove = false
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.PowerAutomateDesktop",
            DisplayName = "Power Automate Desktop",
            Description = "微軟自動化流程工具（體積較大，未使用者可安全移除）。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.549981C3F5F10",
            DisplayName = "舊版 Cortana 語音助理",
            Description = "微軟已停止支援的舊版語音助理。",
            RecommendedRemove = true
        },
        new BloatwareAppItem
        {
            PackagePattern = "Microsoft.ZuneVideo",
            DisplayName = "電影與電視 (Movies & TV)",
            Description = "舊版內建影片商店與播放器。",
            RecommendedRemove = false
        }
    ];

    public async Task ScanInstalledAsync(List<BloatwareAppItem> items, Action<string>? log = null)
    {
        var res = await ProcessRunner.RunPowerShellAsync("Get-AppxPackage | Select-Object -ExpandProperty Name");
        var installedSet = new HashSet<string>(
            res.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()),
            StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            item.IsInstalled = installedSet.Contains(item.PackagePattern) ||
                               installedSet.Any(p => p.StartsWith(item.PackagePattern, StringComparison.OrdinalIgnoreCase));
            item.IsSelected = item.IsInstalled && item.RecommendedRemove;
        }

        var count = items.Count(i => i.IsInstalled);
        log?.Invoke($"已掃描內建 UWP 應用程式，偵測到 {count} 個可選移除項目。");
    }

    public async Task<int> RemoveSelectedAsync(IEnumerable<BloatwareAppItem> selectedItems, bool dryRun, Action<string>? log = null)
    {
        int removed = 0;
        foreach (var app in selectedItems.Where(a => a.IsSelected && a.IsInstalled))
        {
            if (dryRun)
            {
                log?.Invoke($"[模擬預覽] 將移除預載 App：{app.DisplayName} ({app.PackagePattern})");
                removed++;
                continue;
            }

            var safeName = app.PackagePattern.Replace("'", "");
            var script = $"Get-AppxPackage -Name '*{safeName}*' | Remove-AppxPackage -ErrorAction SilentlyContinue";
            log?.Invoke($"正在移除 {app.DisplayName}...");
            var res = await ProcessRunner.RunPowerShellAsync(script);
            if (res.Success)
            {
                app.IsInstalled = false;
                app.IsSelected = false;
                removed++;
                log?.Invoke($"[完成] 已移除 {app.DisplayName}（日後隨時可由 Microsoft Store 重新安裝）。");
            }
            else
            {
                log?.Invoke($"[略過] 無法移除 {app.DisplayName}：{res.StdErr}");
            }
        }
        return removed;
    }
}
