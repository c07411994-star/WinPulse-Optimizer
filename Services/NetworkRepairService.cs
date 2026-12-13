using System.Diagnostics;
using System.Net.NetworkInformation;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed record PingNodeResult(
    string Label,
    string Host,
    string? PresetKey,
    int? AvgMs,
    int LossPercent,
    string GradeLabel,
    string GradeColor,
    bool IsFastest)
{
    public string LatencyDisplay => AvgMs.HasValue ? $"{AvgMs.Value} ms" : "逾時";
    public string DetailLine => LossPercent > 0 ? $"掉封包 {LossPercent}%" : (IsFastest ? "★ 實測最快" : Host);
    public string CardBorderColor => IsFastest ? "#0EA5E9" : "#23314A";
}

public sealed record PingDiagnosticReport(
    List<PingNodeResult> Nodes,
    string OverallGrade,
    string OverallColor,
    string DiagnosisTitle,
    string AdviceText,
    string? BestPresetKey,
    string? BestPresetLabel,
    bool SuggestResetStack,
    bool SuggestDhcp,
    string ShortSummary);

public sealed class NetworkRepairService
{
    public const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string UltimatePerfGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    public List<NetworkAdapterItem> GetActiveAdapters()
    {
        var results = new List<NetworkAdapterItem>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;

            var ipProps = nic.GetIPProperties();
            var dnsList = ipProps.DnsAddresses
                .Where(ip => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(ip => ip.ToString())
                .ToList();

            results.Add(new NetworkAdapterItem
            {
                Name = nic.Name,
                Description = nic.Description,
                Status = "已連線",
                CurrentDns = dnsList.Count > 0 ? string.Join(", ", dnsList) : "自動 (DHCP)"
            });
        }
        return results;
    }

    public async Task<bool> SetDnsPresetAsync(string adapterName, string presetName, string? primary, string? secondary, bool dryRun, Action<string>? log = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke("[略過] 變更網路介面卡 DNS 需要系統管理員權限。");
            return false;
        }

        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將對介面卡「{adapterName}」套用 DNS：{presetName}");
            return true;
        }

        var safeAdapter = adapterName.Replace("\"", "");
        if (string.IsNullOrWhiteSpace(primary))
        {
            var res = await ProcessRunner.RunAsync("netsh.exe", $"interface ipv4 set dns name=\"{safeAdapter}\" source=dhcp");
            log?.Invoke(res.Success
                ? $"[完成] 已將「{adapterName}」DNS 恢復為自動取得 (DHCP)。"
                : $"[失敗] 恢復 DHCP DNS 失敗：{res.StdErr} {res.StdOut}");
            return res.Success;
        }

        var r1 = await ProcessRunner.RunAsync("netsh.exe", $"interface ipv4 set dns name=\"{safeAdapter}\" static {primary} primary");
        if (!r1.Success)
        {
            log?.Invoke($"[失敗] 設定主要 DNS ({primary}) 失敗：{r1.StdErr} {r1.StdOut}");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(secondary))
        {
            await ProcessRunner.RunAsync("netsh.exe", $"interface ipv4 add dns name=\"{safeAdapter}\" {secondary} index=2");
        }

        await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns");
        log?.Invoke($"[完成] 已為「{adapterName}」套用 {presetName} ({primary} / {secondary}) 並清除 DNS 快取。");
        return true;
    }

    public async Task FlushDnsAsync(bool dryRun, Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke("[模擬預覽] 將執行 ipconfig /flushdns 清除 DNS 快取。");
            return;
        }
        var res = await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns");
        log?.Invoke(res.Success ? "[完成] 已成功清除 DNS 解析快取。" : $"[失敗] {res.StdErr}");
    }

    public async Task ResetNetworkStackAsync(bool dryRun, Action<string>? log = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke("[略過] 重設 Winsock / TCP-IP 需要系統管理員權限。");
            return;
        }
        if (dryRun)
        {
            log?.Invoke("[模擬預覽] 將執行 netsh winsock reset 與 netsh int ip reset。");
            return;
        }

        log?.Invoke("正在重設 Winsock 目錄...");
        await ProcessRunner.RunAsync("netsh.exe", "winsock reset");
        log?.Invoke("正在重設 TCP/IP 堆疊...");
        await ProcessRunner.RunAsync("netsh.exe", "int ip reset");
        await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns");
        log?.Invoke("[完成] 網路堆疊已重設完成，建議重新開機以完全生效。");
    }

    public async Task<PingDiagnosticReport> RunLatencyDiagnosticAsync(Action<string>? log = null)
    {
        var targets = new (string Label, string Host, string? PresetKey)[]
        {
            ("Cloudflare", "1.1.1.1", "cloudflare"),
            ("Google DNS", "8.8.8.8", "google"),
            ("Quad9", "9.9.9.9", "quad9"),
            ("中華電信 HiNet", "168.95.1.1", null)
        };

        var tasks = targets.Select(async t =>
        {
            const int attempts = 3;
            var rtts = new List<long>();
            using var ping = new Ping();

            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    var reply = await ping.SendPingAsync(t.Host, 1500);
                    if (reply.Status == IPStatus.Success)
                        rtts.Add(reply.RoundtripTime);
                }
                catch
                {
                    // timeout / unreachable
                }
            }

            int lossPct = (int)Math.Round((attempts - rtts.Count) * 100.0 / attempts);
            int? avgMs = rtts.Count > 0 ? (int)Math.Round(rtts.Average()) : null;

            (string grade, string color) = (avgMs, lossPct) switch
            {
                (null, _) => ("無法連線", "#EF4444"),
                (_, >= 34) => ("封包遺失", "#EF4444"),
                ( <= 20, _) => ("極佳", "#10B981"),
                ( <= 50, _) => ("良好", "#34D399"),
                ( <= 100, _) => ("普通", "#F59E0B"),
                _ => ("偏高", "#EF4444")
            };

            var msg = avgMs.HasValue
                ? $"{t.Label} ({t.Host}): 平均 {avgMs.Value} ms（{grade}{(lossPct > 0 ? $"，掉封包 {lossPct}%" : "")}）"
                : $"{t.Label} ({t.Host}): 連線逾時（掉封包 100%）";
            log?.Invoke($"[延遲診斷] {msg}");

            return (t.Label, t.Host, t.PresetKey, avgMs, lossPct, grade, color);
        });

        var rawResults = (await Task.WhenAll(tasks)).ToList();

        // 找出整體最快節點 & 可一鍵切換的最佳公共 DNS
        var fastestOverall = rawResults.Where(r => r.avgMs.HasValue && r.lossPct < 50).OrderBy(r => r.avgMs!.Value).FirstOrDefault();
        var bestSwitchable = rawResults.Where(r => r.PresetKey is not null && r.avgMs.HasValue && r.lossPct < 50).OrderBy(r => r.avgMs!.Value).FirstOrDefault();

        var nodes = rawResults.Select(r => new PingNodeResult(
            r.Label,
            r.Host,
            r.PresetKey,
            r.avgMs,
            r.lossPct,
            r.grade,
            r.color,
            fastestOverall.Host is not null && r.Host == fastestOverall.Host)).ToList();

        var reachable = rawResults.Where(r => r.avgMs.HasValue).ToList();
        bool anyLoss = rawResults.Any(r => r.lossPct > 0);
        double avgAll = reachable.Count > 0 ? reachable.Average(r => r.avgMs!.Value) : -1;

        string overallGrade, overallColor, title, advice;
        bool suggestReset = false, suggestDhcp = false;

        if (reachable.Count == 0)
        {
            overallGrade = "連線異常";
            overallColor = "#EF4444";
            title = "所有測試節點皆逾時，目前無法對外連線";
            advice = "建議先確認 Wi-Fi／網路線是否正常連接，接著嘗試點擊下方「恢復自動 DHCP」或「重設 Winsock / TCP-IP」排除設定異常。";
            suggestReset = true;
            suggestDhcp = true;
        }
        else if (anyLoss || reachable.Count < rawResults.Count)
        {
            overallGrade = "連線不穩";
            overallColor = "#F59E0B";
            title = "偵測到部分封包遺失或節點逾時";
            advice = "可能原因包含 Wi-Fi 訊號干擾、VPN 殘留設定或網路堆疊異常。建議優先執行「清除 DNS 快取」與「重設 Winsock / TCP-IP」，或改接有線網路測試。";
            suggestReset = true;
        }
        else if (avgAll <= 25)
        {
            overallGrade = "極佳";
            overallColor = "#10B981";
            title = $"網路品質極佳（平均 {avgAll:0} ms，零掉封包）";
            advice = bestSwitchable.PresetKey is not null
                ? $"目前連線非常流暢，適合即時對戰與影音串流。公共 DNS 中以「{bestSwitchable.Label} ({bestSwitchable.avgMs} ms)」表現最快，可直接點下方一鍵套用。"
                : "目前連線非常流暢，無需特別修改網路設定。";
        }
        else if (avgAll <= 55)
        {
            overallGrade = "良好";
            overallColor = "#34D399";
            title = $"網路品質良好（平均 {avgAll:0} ms，零掉封包）";
            advice = bestSwitchable.PresetKey is not null
                ? $"日常上網與多數遊戲都順暢。若想縮短網頁開啟解析時間，建議一鍵切換至實測最快的「{bestSwitchable.Label} ({bestSwitchable.avgMs} ms)」。"
                : "日常使用順暢，若覺得網頁解析稍慢可清除 DNS 快取。";
        }
        else
        {
            overallGrade = "延遲偏高";
            overallColor = "#F59E0B";
            title = $"延遲偏高（平均 {avgAll:0} ms），遊玩線上遊戲可能略感延遲";
            advice = "建議：① 一鍵切換至實測最快的公共 DNS 並清除 DNS 快取；② 檢查背景是否有下載／Windows Update 佔頻寬；③ 若仍偏高可重設網路堆疊並重啟路由器。";
            suggestReset = true;
        }

        string? bestPresetLabel = bestSwitchable.PresetKey is not null
            ? $"切換至最快的 {bestSwitchable.Label} ({bestSwitchable.avgMs} ms)"
            : null;

        string shortSummary = reachable.Count == 0
            ? "測速異常：所有節點無法連線"
            : $"網路品質「{overallGrade}」（平均 {avgAll:0} ms，最快：{fastestOverall.Label} {fastestOverall.avgMs} ms）";

        return new PingDiagnosticReport(
            nodes,
            overallGrade,
            overallColor,
            title,
            advice,
            bestSwitchable.PresetKey,
            bestPresetLabel,
            suggestReset,
            suggestDhcp,
            shortSummary);
    }

    public async Task<bool> SetPowerPlanAsync(string planKey, bool dryRun, Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將切換電源計畫為：{planKey}");
            return true;
        }

        if (planKey == "ultimate")
        {
            // 先檢查終極效能是否已存在，若無則透過內建 GUID 解鎖
            var listRes = await ProcessRunner.RunAsync("powercfg.exe", "/list");
            if (!listRes.StdOut.Contains(UltimatePerfGuid, StringComparison.OrdinalIgnoreCase))
            {
                log?.Invoke("偵測到系統尚未解鎖「終極效能」電源計畫，正在自動建立...");
                var dupRes = await ProcessRunner.RunAsync("powercfg.exe", $"/duplicatescheme {UltimatePerfGuid}");
                if (!dupRes.Success)
                {
                    log?.Invoke($"[提示] 無法建立終極效能（部分筆電現代待機限制），改嘗試切換至高效能。");
                    var hp = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {HighPerfGuid}");
                    return hp.Success;
                }
                // 取得新建立的 GUID
                var newList = await ProcessRunner.RunAsync("powercfg.exe", "/list");
                var match = System.Text.RegularExpressions.Regex.Match(
                    newList.StdOut,
                    @"([0-9a-fA-F-]{36})\s*\([^\)]*(終極效能|Ultimate Performance)[^\)]*\)");
                var targetGuid = match.Success ? match.Groups[1].Value : UltimatePerfGuid;
                var setRes = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {targetGuid}");
                log?.Invoke(setRes.Success ? "[完成] 已解鎖並啟用「終極效能」電源計畫。" : $"[失敗] {setRes.StdErr}");
                return setRes.Success;
            }
            else
            {
                var setRes = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {UltimatePerfGuid}");
                log?.Invoke(setRes.Success ? "[完成] 已切換至「終極效能」電源計畫。" : $"[失敗] {setRes.StdErr}");
                return setRes.Success;
            }
        }

        var guid = planKey == "high" ? HighPerfGuid : BalancedGuid;
        var res = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {guid}");
        log?.Invoke(res.Success
            ? $"[完成] 已切換電源計畫為 {(planKey == "high" ? "高效能" : "平衡")}。"
            : $"[提示] 切換電源計畫失敗（您的裝置可能僅支援平衡/現代待機）：{res.StdErr} {res.StdOut}");
        return res.Success;
    }

    private static readonly System.Text.RegularExpressions.Regex PercentRegex =
        new(@"(\d{1,3}(?:\.\d+)?)\s*%", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static void ParseAndReportPercent(string line, Action<double, string>? onProgress)
    {
        if (onProgress is null || string.IsNullOrWhiteSpace(line)) return;
        var match = PercentRegex.Match(line);
        if (match.Success && double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pct))
        {
            pct = Math.Clamp(pct, 0, 100);
            onProgress(pct, line.Trim());
        }
    }

    public async Task RunSfcScanAsync(bool dryRun, Action<string>? log = null, Action<double, string>? onProgress = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke("[略過] 執行 SFC 系統檔案檢查需要系統管理員權限。");
            return;
        }
        if (dryRun)
        {
            log?.Invoke("[模擬預覽] 將執行 sfc /scannow 掃描與修復受損系統檔。");
            onProgress?.Invoke(100, "模擬預覽完成");
            return;
        }
        log?.Invoke("正在執行 sfc /scannow（此作業可能需要數分鐘，請耐心等候）...");
        onProgress?.Invoke(2, "正在啟動 Windows 資源保護掃描...");
        var res = await ProcessRunner.RunAsync("sfc.exe", "/scannow", line =>
        {
            log?.Invoke(line);
            ParseAndReportPercent(line, onProgress);
        });
        onProgress?.Invoke(100, res.Success ? "SFC 掃描完成" : $"結束 (代碼 {res.ExitCode})");
        log?.Invoke(res.Success ? "[完成] SFC 系統檔案掃描結束。" : $"[結束] SFC 回傳代碼 {res.ExitCode}。");
    }

    public async Task RunDismRepairAsync(bool dryRun, Action<string>? log = null, Action<double, string>? onProgress = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke("[略過] 執行 DISM 映像修復需要系統管理員權限。");
            return;
        }
        if (dryRun)
        {
            log?.Invoke("[模擬預覽] 將執行 DISM /Online /Cleanup-Image /RestoreHealth。");
            onProgress?.Invoke(100, "模擬預覽完成");
            return;
        }
        log?.Invoke("正在執行 DISM /Online /Cleanup-Image /RestoreHealth（可能需要數分鐘）...");
        onProgress?.Invoke(2, "正在連線檢查系統映像...");
        var res = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /RestoreHealth", line =>
        {
            log?.Invoke(line);
            ParseAndReportPercent(line, onProgress);
        });
        onProgress?.Invoke(100, res.Success ? "DISM 映像修復完成" : $"結束 (代碼 {res.ExitCode})");
        log?.Invoke(res.Success ? "[完成] DISM 系統映像修復結束。" : $"[結束] DISM 回傳代碼 {res.ExitCode}。");
    }

    public async Task<string> AnalyzeWinSxSAsync(Action<string>? log = null, Action<double, string>? onProgress = null)
    {
        if (!ProcessRunner.IsAdministrator())
        {
            log?.Invoke("[略過] 分析 WinSxS 元件存放區需要系統管理員權限。");
            return "需要系統管理員權限才能分析 WinSxS 元件存放區。";
        }
        log?.Invoke("正在分析 WinSxS 元件存放區大小與可回收空間...");
        onProgress?.Invoke(5, "正在掃描 WinSxS 元件存放區...");
        var res = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /AnalyzeComponentStore", line =>
        {
            log?.Invoke(line);
            ParseAndReportPercent(line, onProgress);
        });
        onProgress?.Invoke(100, "分析完成");

        if (!res.Success)
            return $"分析失敗（回傳代碼 {res.ExitCode}），請點底部「詳細內容」檢視。";

        // 擷取關鍵資訊（實際大小、可回收封裝數、是否建議清理）
        var summaryLines = res.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Contains(':') && (l.Contains("GB") || l.Contains("MB") || l.Contains("建議") || l.Contains("Recommended") || l.Contains("Reclaimable") || l.Contains("可回收") || l.Contains("元件存放區") || l.Contains("Component Store")))
            .Take(5)
            .ToList();

        return summaryLines.Count > 0 ? string.Join("\n", summaryLines) : "WinSxS 元件存放區分析已完成，請點擊底部「詳細內容」查看完整報表。";
    }

    public async Task<bool> RunWinSxSCleanupAsync(bool dryRun, Action<string>? log = null, Action<double, string>? onProgress = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke("[略過] 執行 WinSxS 系統元件深度清理需要系統管理員權限。");
            return false;
        }
        if (dryRun)
        {
            log?.Invoke("[模擬預覽] 將執行 DISM /Online /Cleanup-Image /StartComponentCleanup（安全清理已取代的舊版 Windows Update 元件）。");
            onProgress?.Invoke(100, "模擬預覽完成（未實際修改系統）");
            return true;
        }
        log?.Invoke("正在執行 WinSxS 系統元件深度清理（約需 2～5 分鐘，請勿關閉視窗）...");
        onProgress?.Invoke(3, "正在啟動 DISM 元件清理引擎...");
        var res = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", line =>
        {
            log?.Invoke(line);
            ParseAndReportPercent(line, onProgress);
        });
        onProgress?.Invoke(100, res.Success ? "WinSxS 深度清理完成" : $"結束 (代碼 {res.ExitCode})");
        log?.Invoke(res.Success ? "[完成] WinSxS 系統元件深度清理完成！" : $"[結束] DISM 元件清理回傳代碼 {res.ExitCode}。");
        return res.Success;
    }

    public async Task RestartExplorerAsync(bool dryRun, Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke("[模擬預覽] 將重新啟動 Windows 檔案總管 (explorer.exe)。");
            return;
        }
        log?.Invoke("正在重新啟動檔案總管 (explorer.exe)...");
        await ProcessRunner.RunAsync("taskkill.exe", "/f /im explorer.exe");
        await Task.Delay(600);
        Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        log?.Invoke("[完成] 檔案總管已重新啟動，介面與右鍵選單設定已立即生效。");
    }
}
