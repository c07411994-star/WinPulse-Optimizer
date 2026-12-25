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
            bool installed = installedSet.Contains(item.PackagePattern) ||
                             installedSet.Any(p => p.StartsWith(item.PackagePattern, StringComparison.OrdinalIgnoreCase));
            item.IsInstalled = installed;
            item.IsSelected = installed && item.RecommendedRemove;
        }

        var count = items.Count(i => i.IsInstalled == true);
        log?.Invoke($"已掃描內建 UWP 應用程式，偵測到 {count} 個可選移除項目。");
    }

    public async Task<int> RemoveSelectedAsync(IEnumerable<BloatwareAppItem> selectedItems, bool dryRun, Action<string>? log = null)
    {
        int removed = 0;
        var targets = selectedItems.Where(a => a.IsSelected && a.IsInstalled == true).ToList();

        foreach (var app in targets)
        {
            if (dryRun)
            {
                log?.Invoke($"[模擬預覽] 將移除預載 App：{app.DisplayName} ({app.PackagePattern})");
                removed++;
                continue;
            }

            var namePattern = PowerShellScript.ToLiteral(app.PackagePattern + "*"); // 與掃描時的前綴比對一致
            var script = $@"
try {{
    $pkgs = @(Get-AppxPackage -Name {namePattern} -ErrorAction Stop)
    if ($pkgs.Count -eq 0) {{
        Write-Output 'ALREADY_ABSENT'
        exit 0
    }}
    $pkgs | Remove-AppxPackage -ErrorAction Stop
    $remaining = @(Get-AppxPackage -Name {namePattern} -ErrorAction SilentlyContinue)
    if ($remaining.Count -eq 0) {{
        Write-Output 'REMOVED_OK'
        exit 0
    }} else {{
        Write-Error {PowerShellScript.ToLiteral("套件移除後仍存在於系統中。")}
        exit 1
    }}
}} catch {{
    Write-Error $_.Exception.Message
    exit 1
}}";
            log?.Invoke($"正在移除 {app.DisplayName}...");
            var res = await ProcessRunner.RunPowerShellAsync(script);
            bool confirmedGone = res.Success &&
                (res.StdOut.Contains("REMOVED_OK", StringComparison.Ordinal) ||
                 res.StdOut.Contains("ALREADY_ABSENT", StringComparison.Ordinal));

            if (confirmedGone)
            {
                app.IsInstalled = false;
                app.IsSelected = false;
                removed++;
                log?.Invoke($"[完成] 已移除 {app.DisplayName}（日後隨時可由 Microsoft Store 重新安裝）。");
            }
            else
            {
                log?.Invoke($"[失敗] 無法移除 {app.DisplayName}：{res.StdErr} {res.StdOut}".Trim());
            }
        }
        return removed;
    }
}
