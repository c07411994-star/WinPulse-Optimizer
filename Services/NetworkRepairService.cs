using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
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

    private static readonly Regex PercentRegex = new(
        @"(\d{1,3}(?:\.\d+)?)\s*%",
        RegexOptions.Compiled);

    private static readonly Regex GuidRegex = new(
        @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
        RegexOptions.Compiled);

    private static readonly Regex UltimatePlanLineRegex = new(
        @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\([^\)]*(?:終極效能|Ultimate Performance)[^\)]*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, (string PrimaryV6, string SecondaryV6)> KnownIpv6Presets =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["1.1.1.1"] = ("2606:4700:4700::1111", "2606:4700:4700::1001"),         // Cloudflare
            ["8.8.8.8"] = ("2001:4860:4860::8888", "2001:4860:4860::8844"),         // Google
            ["9.9.9.9"] = ("2620:fe::fe", "2620:fe::9"),                            // Quad9
            ["94.140.14.14"] = ("2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff")           // AdGuard
        };

    private readonly DnsBackupStore _dnsBackups;

    public NetworkRepairService() : this(Path.Combine(AppPaths.DataRoot, "dns_backup.json")) { }

    internal NetworkRepairService(string dnsBackupPath) => _dnsBackups = new DnsBackupStore(dnsBackupPath);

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
            var v4List = ipProps.DnsAddresses
                .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                .Select(ip => ip.ToString())
                .ToList();

            // Include configured global/ULA IPv6 DNS while filtering Windows' unconfigured fec0:0:0:ffff::* site-local defaults
            var v6List = ipProps.DnsAddresses
                .Where(ip => ip.AddressFamily == AddressFamily.InterNetworkV6)
                .Select(ip => ip.ToString())
                .Where(s => !s.StartsWith("fec0:", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var combinedDns = v4List.Concat(v6List.Take(2)).ToList();

            results.Add(new NetworkAdapterItem
            {
                Id = nic.Id,
                Name = nic.Name,
                Description = nic.Description,
                Status = "已連線",
                CurrentDns = combinedDns.Count > 0 ? string.Join(", ", combinedDns) : "自動 (DHCP)"
            });
        }
        return results;
    }

    public async Task<bool> SetDnsPresetAsync(
        NetworkAdapterItem adapter,
        string presetName,
        string? primary,
        string? secondary,
        bool dryRun,
        Action<string>? log = null,
        string? primaryV6 = null,
        string? secondaryV6 = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke("[略過] 變更網路介面卡 DNS 需要系統管理員權限。");
            return false;
        }

        var adapterName = adapter.Name;

        // Auto-resolve matching IPv6 DNS for built-in presets when caller only supplies IPv4
        if (string.IsNullOrWhiteSpace(primaryV6) &&
            !string.IsNullOrWhiteSpace(primary) &&
            KnownIpv6Presets.TryGetValue(primary.Trim(), out var v6Pair))
        {
            primaryV6 = v6Pair.PrimaryV6;
            secondaryV6 = v6Pair.SecondaryV6;
        }

        if (dryRun)
        {
            var v6Note = string.IsNullOrWhiteSpace(primaryV6) ? "" : $" + IPv6 ({primaryV6} / {secondaryV6})";
            log?.Invoke($"[模擬預覽] 將對介面卡「{adapterName}」套用 DNS：{presetName}{v6Note}");
            return true;
        }

        // 先備份再變更；無法備份就不變更，確保一定能還原
        var before = DnsConfiguration.ReadStatic(adapter.Id);
        var targetV4 = DnsConfiguration.ParseServers($"{primary},{secondary}");
        // 指定 IPv4 卻沒有對應的 IPv6 位址時，保留原本的 IPv6 設定
        var targetV6 = targetV4.Count > 0 && string.IsNullOrWhiteSpace(primaryV6)
            ? before.V6
            : DnsConfiguration.ParseServers($"{primaryV6},{secondaryV6}");
        var target = new DnsConfiguration(targetV4, targetV6);

        try
        {
            _dnsBackups.RecordBeforeChange(adapter.Id, adapterName, before, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"[略過] 無法備份「{adapterName}」目前的 DNS 設定，為確保可還原已取消變更：{ex.Message}");
            return false;
        }

        var (actual, error) = await ApplyDnsAsync(adapter, before, target);
        try
        {
            _dnsBackups.UpdateLastApplied(adapter.Id, actual);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"[警告] 無法更新 DNS 備份紀錄：{ex.Message}");
        }

        if (!actual.V4.SequenceEqual(target.V4))
        {
            log?.Invoke($"[失敗] 「{adapterName}」的 DNS 未變更為 {presetName}，目前為 {actual.Describe()}。{error}".Trim());
            return false;
        }

        log?.Invoke($"[完成] 「{adapterName}」已套用 {presetName}，並確認已生效（{actual.Describe()}）。");
        if (!actual.V6.SequenceEqual(target.V6))
            log?.Invoke($"[提示] IPv6 DNS 未變更，可能是此介面卡未啟用 IPv6。{error}".Trim());
        return true;
    }

    public DnsBackupEntry? GetDnsBackup(NetworkAdapterItem adapter) => _dnsBackups.Find(adapter.Id);

    /// <summary>還原為 WinPulse 變更之前的 DNS 設定。</summary>
    public async Task<bool> RestoreOriginalDnsAsync(NetworkAdapterItem adapter, bool dryRun, Action<string>? log = null)
    {
        if (_dnsBackups.Find(adapter.Id) is not { } backup)
        {
            log?.Invoke($"[提示] 「{adapter.Name}」沒有可還原的 DNS 備份。");
            return false;
        }

        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將把「{adapter.Name}」的 DNS 還原為 {backup.Original.Describe()}");
            return true;
        }

        if (!ProcessRunner.IsAdministrator())
        {
            log?.Invoke("[略過] 變更網路介面卡 DNS 需要系統管理員權限。");
            return false;
        }

        var (actual, error) = await ApplyDnsAsync(adapter, DnsConfiguration.ReadStatic(adapter.Id), backup.Original);
        if (!actual.SameAs(backup.Original))
        {
            log?.Invoke($"[失敗] 「{adapter.Name}」的 DNS 未完全還原，目前為 {actual.Describe()}；備份已保留，可再試一次。{error}".Trim());
            return false;
        }

        try { _dnsBackups.Remove(adapter.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 保留備份不影響還原結果 */ }

        log?.Invoke($"[還原] 「{adapter.Name}」的 DNS 已還原，並確認已生效（{actual.Describe()}）。");
        return true;
    }

    private static async Task<(DnsConfiguration Actual, string Error)> ApplyDnsAsync(
        NetworkAdapterItem adapter, DnsConfiguration before, DnsConfiguration target)
    {
        var errors = new List<string>();
        if (!before.V4.SequenceEqual(target.V4)) await ApplyServersAsync("ipv4", target.V4);
        if (!before.V6.SequenceEqual(target.V6)) await ApplyServersAsync("ipv6", target.V6);
        await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns");
        return (DnsConfiguration.ReadStatic(adapter.Id), string.Join(" ", errors));

        async Task ApplyServersAsync(string family, IReadOnlyList<string> servers)
        {
            var name = $"name=\"{adapter.Name.Replace("\"", "")}\"";
            // validate=no：略過 netsh 的連線測試，否則還原暫時連不到的內部 DNS 時會失敗
            var commands = servers.Count == 0
                ? [$"interface {family} set dnsservers {name} source=dhcp"]
                : servers.Select((address, i) => i == 0
                    ? $"interface {family} set dnsservers {name} source=static address={address} register=primary validate=no"
                    : $"interface {family} add dnsservers {name} address={address} index={i + 1} validate=no").ToList();

            foreach (var command in commands)
            {
                var res = await ProcessRunner.RunAsync("netsh.exe", command);
                if (res.Success) continue;
                errors.Add($"{res.StdErr} {res.StdOut}".Trim());
                return;
            }
        }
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
        var winsock = await ProcessRunner.RunAsync("netsh.exe", "winsock reset");
        log?.Invoke("正在重設 TCP/IP 堆疊...");
        var tcpip = await ProcessRunner.RunAsync("netsh.exe", "int ip reset");
        await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns");

        if (!winsock.Success)
            log?.Invoke($"[警告] Winsock 重設回傳代碼 {winsock.ExitCode}：{winsock.StdErr} {winsock.StdOut}".Trim());
        if (!tcpip.Success)
            log?.Invoke($"[警告] TCP/IP 重設回傳代碼 {tcpip.ExitCode}，部分項目可能未重設：{tcpip.StdErr} {tcpip.StdOut}".Trim());
        log?.Invoke(winsock.Success && tcpip.Success
            ? "[完成] 網路堆疊已重設完成，建議重新開機以完全生效。"
            : "[結束] 網路堆疊重設未完全成功，請重新開機後再確認連線。");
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
                if (i > 0)
                    await Task.Delay(120);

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
                (_, > 0) => ("封包遺失", "#EF4444"),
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

        string shortSummary;
        if (reachable.Count == 0)
        {
            shortSummary = "測速異常：所有節點無法連線";
        }
        else if (fastestOverall.Label is not null && fastestOverall.avgMs.HasValue)
        {
            shortSummary = $"網路品質「{overallGrade}」（平均 {avgAll:0} ms，最快：{fastestOverall.Label} {fastestOverall.avgMs} ms）";
        }
        else
        {
            shortSummary = $"網路品質「{overallGrade}」（平均 {avgAll:0} ms，部分節點掉封包嚴重）";
        }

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
            // 先檢查終極效能是否已存在（同時比對原始 GUID 與中/英文名稱，避免每次重複建立副本）
            var listRes = await ProcessRunner.RunAsync("powercfg.exe", "/list");
            string? existingGuid = null;
            if (listRes.StdOut.Contains(UltimatePerfGuid, StringComparison.OrdinalIgnoreCase))
            {
                existingGuid = UltimatePerfGuid;
            }
            else
            {
                var existingMatch = UltimatePlanLineRegex.Match(listRes.StdOut);
                if (existingMatch.Success)
                    existingGuid = existingMatch.Groups[1].Value;
            }

            if (existingGuid is not null)
            {
                var setRes = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {existingGuid}");
                log?.Invoke(setRes.Success ? "[完成] 已切換至「終極效能」電源計畫。" : $"[失敗] {setRes.StdErr} {setRes.StdOut}".Trim());
                return setRes.Success;
            }

            log?.Invoke("偵測到系統尚未解鎖「終極效能」電源計畫，正在自動建立...");
            var dupRes = await ProcessRunner.RunAsync("powercfg.exe", $"/duplicatescheme {UltimatePerfGuid}");
            if (!dupRes.Success)
            {
                log?.Invoke("[提示] 無法建立終極效能（部分筆電現代待機限制），改嘗試切換至高效能。");
                var hp = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {HighPerfGuid}");
                return hp.Success;
            }

            // 直接從 duplicatescheme 輸出解析新建立的 GUID，無需依賴語言名稱
            var dupGuidMatch = GuidRegex.Match(dupRes.StdOut);
            string targetGuid;
            if (dupGuidMatch.Success)
            {
                targetGuid = dupGuidMatch.Groups[1].Value;
            }
            else
            {
                var newList = await ProcessRunner.RunAsync("powercfg.exe", "/list");
                var match = UltimatePlanLineRegex.Match(newList.StdOut);
                targetGuid = match.Success ? match.Groups[1].Value : UltimatePerfGuid;
            }

            var activateRes = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {targetGuid}");
            log?.Invoke(activateRes.Success ? "[完成] 已解鎖並啟用「終極效能」電源計畫。" : $"[失敗] {activateRes.StdErr} {activateRes.StdOut}".Trim());
            return activateRes.Success;
        }

        var guid = planKey == "high" ? HighPerfGuid : BalancedGuid;
        var res = await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {guid}");
        log?.Invoke(res.Success
            ? $"[完成] 已切換電源計畫為 {(planKey == "high" ? "高效能" : "平衡")}。"
            : $"[提示] 切換電源計畫失敗（您的裝置可能僅支援平衡/現代待機）：{res.StdErr} {res.StdOut}");
        return res.Success;
    }

    private static bool TryParsePercent(string line, out double pct)
    {
        pct = 0;
        if (string.IsNullOrWhiteSpace(line)) return false;
        var match = PercentRegex.Match(line);
        if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            pct = Math.Clamp(parsed, 0, 100);
            return true;
        }
        return false;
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
        double lastPct = 2;
        onProgress?.Invoke(lastPct, "正在啟動 Windows 資源保護掃描...");
        // sfc.exe emits UTF-16LE stdout when redirected
        var res = await ProcessRunner.RunAsync("sfc.exe", "/scannow", line =>
        {
            log?.Invoke(line);
            if (TryParsePercent(line, out var pct))
            {
                lastPct = pct;
                onProgress?.Invoke(pct, line.Trim());
            }
        }, useUnicode: true);

        if (res.Success)
            onProgress?.Invoke(100, "SFC 掃描完成");
        else
            onProgress?.Invoke(lastPct, $"未完成 (代碼 {res.ExitCode})");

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
        double lastPct = 2;
        onProgress?.Invoke(lastPct, "正在連線檢查系統映像...");
        var res = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /RestoreHealth", line =>
        {
            log?.Invoke(line);
            if (TryParsePercent(line, out var pct))
            {
                lastPct = pct;
                onProgress?.Invoke(pct, line.Trim());
            }
        });

        if (res.Success)
            onProgress?.Invoke(100, "DISM 映像修復完成");
        else
            onProgress?.Invoke(lastPct, $"未完成 (代碼 {res.ExitCode})");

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
        double lastPct = 5;
        onProgress?.Invoke(lastPct, "正在掃描 WinSxS 元件存放區...");
        var res = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /AnalyzeComponentStore", line =>
        {
            log?.Invoke(line);
            if (TryParsePercent(line, out var pct))
            {
                lastPct = pct;
                onProgress?.Invoke(pct, line.Trim());
            }
        });

        if (!res.Success)
        {
            onProgress?.Invoke(lastPct, $"分析失敗 (代碼 {res.ExitCode})");
            return $"分析失敗（回傳代碼 {res.ExitCode}），請點底部「詳細內容」檢視。";
        }

        onProgress?.Invoke(100, "分析完成");

        // 擷取關鍵資訊（同時相容半形 : 與繁體中文全形 ：）
        var summaryLines = res.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => (l.Contains(':') || l.Contains('：')) &&
                        (l.Contains("GB") || l.Contains("MB") || l.Contains("建議") || l.Contains("Recommended") ||
                         l.Contains("Reclaimable") || l.Contains("可回收") || l.Contains("元件存放區") || l.Contains("Component Store")))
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
        double lastPct = 3;
        onProgress?.Invoke(lastPct, "正在啟動 DISM 元件清理引擎...");
        var res = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", line =>
        {
            log?.Invoke(line);
            if (TryParsePercent(line, out var pct))
            {
                lastPct = pct;
                onProgress?.Invoke(pct, line.Trim());
            }
        });

        if (res.Success)
            onProgress?.Invoke(100, "WinSxS 深度清理完成");
        else
            onProgress?.Invoke(lastPct, $"未完成 (代碼 {res.ExitCode})");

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

        await Task.Delay(600); // 等待被結束的行程完全退出，避免誤判為仍在執行
        // Winlogon 通常會自動重啟殼層；若已重啟仍再執行 explorer.exe，只會多開一個檔案總管視窗
        for (int i = 0; i < 10 && !IsExplorerRunning(); i++)
            await Task.Delay(300);
        if (!IsExplorerRunning())
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
        log?.Invoke("[完成] 檔案總管已重新啟動，介面與右鍵選單設定已立即生效。");
    }

    private static bool IsExplorerRunning()
    {
        using var self = Process.GetCurrentProcess();
        bool running = false;
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p)
            {
                try { running |= p.SessionId == self.SessionId && !p.HasExited; }
                catch { /* 行程剛好結束 */ }
            }
        }
        return running;
    }
}
