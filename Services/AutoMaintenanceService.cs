using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

/// <summary>
/// 定期自動維護。排程一律以一般權限執行：排程會自動啟動位於使用者可寫入目錄的執行檔，
/// 若以最高權限執行，任何以該使用者身分執行的程式都能藉由替換檔案或環境變數取得系統管理員權限。
/// </summary>
public sealed class AutoMaintenanceService
{
    public const string TaskName = "WinPulse_AutoMaintenance";
    private const string ConfigFileName = "maintenance_config.json";
    private const string LogFileName = "maintenance.log";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private sealed class MaintenanceConfig
    {
        public string FrequencyKey { get; set; } = "weekly_sun";
        public bool CleanTemp { get; set; } = true;
        public bool FlushDns { get; set; } = true;
    }

    public string ScriptDirectory { get; }
    public string ConfigPath => Path.Combine(ScriptDirectory, ConfigFileName);
    public string LogPath => Path.Combine(ScriptDirectory, LogFileName);

    public AutoMaintenanceService()
    {
        ScriptDirectory = AppPaths.DataRoot;
        Directory.CreateDirectory(ScriptDirectory);
    }

    public static async Task RunScheduledMaintenanceHeadlessAsync()
    {
        var dataRoot = AppPaths.DataRoot;
        Directory.CreateDirectory(dataRoot);
        var configPath = Path.Combine(dataRoot, ConfigFileName);
        var logPath = Path.Combine(dataRoot, LogFileName);

        MaintenanceConfig config;
        try
        {
            if (File.Exists(configPath))
            {
                var json = await File.ReadAllTextAsync(configPath, Encoding.UTF8);
                config = JsonSerializer.Deserialize<MaintenanceConfig>(json) ?? new MaintenanceConfig();
            }
            else
            {
                config = new MaintenanceConfig();
            }
        }
        catch
        {
            config = new MaintenanceConfig();
        }

        // 舊版以最高權限建立的排程，執行到新版時自行降為一般權限
        if (ProcessRunner.IsAdministrator() && await DowngradeElevatedTaskAsync())
            AppendLogLine(logPath, "[安全性] 已將自動維護排程由最高權限改為一般權限。");

        await RunMaintenanceCoreAsync(config, logPath, log: null);
    }

    private static readonly object LogLock = new();

    private static void AppendLogLine(string logPath, string message)
    {
        try
        {
            lock (LogLock)
            {
                File.AppendAllText(
                    logPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}",
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch { /* ignore log write error */ }
    }

    private static async Task<bool> RunMaintenanceCoreAsync(
        MaintenanceConfig config,
        string logPath,
        Action<string>? log)
    {
        bool allOk = true;

        void WriteLog(string message)
        {
            AppendLogLine(logPath, message);
            log?.Invoke(message);
        }

        WriteLog("=== WinPulse 自動維護開始 ===");

        if (config.CleanTemp)
        {
            try
            {
                var (freedBytes, deletedFiles) = await Task.Run(() =>
                    SafeFileCleaner.Clean(
                        Path.GetTempPath(), "*", SafeFileCleaner.DefaultProtectedDirectories, SafeFileCleaner.RecentTempCutoffUtc));

                WriteLog($"[暫存清理] 已安全清理 {deletedFiles:N0} 個暫存檔，釋放約 {CleanupItem.FormatBytes(freedBytes)}（保留 24 小時內的檔案，並略過符號連結與使用中檔案）。");
            }
            catch (Exception ex)
            {
                allOk = false;
                WriteLog($"[暫存清理失敗] {ex.Message}");
            }
        }

        if (config.FlushDns)
        {
            var dnsRes = await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns");
            if (dnsRes.Success)
            {
                WriteLog("[DNS 快取] 已清除 DNS 解析快取。");
            }
            else
            {
                allOk = false;
                WriteLog($"[DNS 快取失敗] 回傳代碼 {dnsRes.ExitCode}：{dnsRes.StdErr} {dnsRes.StdOut}".Trim());
            }
        }

        WriteLog("=== WinPulse 自動維護結束 ===");
        return allOk;
    }

    public async Task<AutoMaintenanceStatus> GetStatusAsync()
    {
        var ps = $@"
$t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction SilentlyContinue
if (-not $t) {{ Write-Output 'NONE'; exit 0 }}
$info = Get-ScheduledTaskInfo -TaskName '{TaskName}' -ErrorAction SilentlyContinue
$next = if ($info.NextRunTime -and $info.NextRunTime.Year -gt 2000) {{ $info.NextRunTime.ToString('yyyy-MM-dd HH:mm') }} else {{ 'NONE' }}
$last = if ($info.LastRunTime -and $info.LastRunTime.Year -gt 2000) {{ $info.LastRunTime.ToString('yyyy-MM-dd HH:mm') }} else {{ 'NONE' }}
Write-Output ""OK|$($t.State)|$next|$last|$($t.Principal.RunLevel)""
";
        var res = await ProcessRunner.RunPowerShellAsync(ps);
        var lines = res.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var okLine = lines.FirstOrDefault(l => l.StartsWith("OK|", StringComparison.Ordinal));

        if (okLine is null)
        {
            bool confirmedAbsent = lines.Contains("NONE");
            return new AutoMaintenanceStatus
            {
                QuerySucceeded = confirmedAbsent,
                ScheduleSummary = confirmedAbsent ? "尚未啟用自動維護排程" : "無法讀取自動維護排程狀態"
            };
        }

        var parts = okLine.Split('|');
        var state = parts.Length > 1 ? parts[1].Trim() : "";
        bool isEnabled = !state.Equals("Disabled", StringComparison.OrdinalIgnoreCase);

        bool runsElevated = parts.Length > 4 && parts[4].Equals("Highest", StringComparison.OrdinalIgnoreCase);

        return new AutoMaintenanceStatus
        {
            QuerySucceeded = true,
            Exists = true,
            IsEnabled = isEnabled,
            RunsElevated = runsElevated,
            ScheduleSummary = runsElevated
                ? "排程仍以最高權限執行，請點左下角「提權」以改為一般權限"
                : isEnabled
                ? $"已啟用（Windows 工作排程器：{TaskName}）"
                : $"排程已停用（Windows 工作排程器狀態：{state}）",
            NextRunTime = isEnabled && parts.Length > 2 ? (parts[2] == "NONE" ? "依登入事件觸發" : parts[2]) : "-",
            LastRunTime = parts.Length > 3 ? (parts[3] == "NONE" ? "尚未執行過" : parts[3]) : "-"
        };
    }

    public async Task<bool> EnableScheduleAsync(
        string frequencyKey,
        bool cleanTemp,
        bool flushDns,
        bool dryRun,
        Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將建立 Windows 工作排程「{TaskName}」（頻率：{frequencyKey}，清理暫存={cleanTemp}，清除DNS={flushDns}）。");
            return true;
        }

        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            log?.Invoke("[失敗] 無法取得 WinPulse 執行檔路徑，無法註冊排程。");
            return false;
        }

        Directory.CreateDirectory(ScriptDirectory);
        var config = new MaintenanceConfig
        {
            FrequencyKey = frequencyKey,
            CleanTemp = cleanTemp,
            FlushDns = flushDns
        };
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        // Remove legacy .cmd file if present from older versions
        try
        {
            var legacyCmd = Path.Combine(ScriptDirectory, "AutoMaintenance.cmd");
            if (File.Exists(legacyCmd))
                File.Delete(legacyCmd);
        }
        catch { /* ignore */ }

        string argument = AppPaths.IsPortableMode ? "--run-maintenance --portable" : "--run-maintenance";
        if (Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var entryDll = Assembly.GetEntryAssembly()?.Location;
            if (!string.IsNullOrWhiteSpace(entryDll))
                argument = $"\"{entryDll}\" {argument}";
        }

        string triggerExpr = frequencyKey switch
        {
            "weekly_sun" => "New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At '03:00'",
            "weekly_mon" => "New-ScheduledTaskTrigger -Weekly -DaysOfWeek Monday -At '12:00'",
            "every_3days" => "New-ScheduledTaskTrigger -Daily -DaysInterval 3 -At '03:00'",
            "on_logon" => "New-ScheduledTaskTrigger -AtLogOn -User \"$env:USERDOMAIN\\$env:USERNAME\"",
            _ => "New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At '03:00'"
        };

        string psExe = PowerShellScript.ToLiteral(exePath);
        string psArg = PowerShellScript.ToLiteral(argument);
        string psWorkDir = PowerShellScript.ToLiteral(Path.GetDirectoryName(exePath) ?? ScriptDirectory);

        var ps = $@"
try {{
    $action = New-ScheduledTaskAction -Execute {psExe} -Argument {psArg} -WorkingDirectory {psWorkDir}
    $trigger = {triggerExpr}
    $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 1)
    Register-ScheduledTask -TaskName '{TaskName}' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force -ErrorAction Stop | Out-Null
    $t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop
    if ($t.State -eq 'Disabled' -or $t.Principal.RunLevel -ne 'Limited' -or $t.Actions[0].Execute -ne {psExe}) {{ throw 'VERIFY_FAILED' }}
    Write-Output 'REGISTER_OK'
}} catch {{
    Write-Error $_.Exception.Message
    exit 1
}}";

        var res = await ProcessRunner.RunPowerShellAsync(ps, log);
        if (res.Success && res.StdOut.Contains("REGISTER_OK", StringComparison.Ordinal))
        {
            log?.Invoke($"[完成] 已於 Windows 工作排程器註冊「{TaskName}」自動維護任務，並確認已生效（以一般權限執行）。");
            return true;
        }

        log?.Invoke(res.StdErr.Contains("VERIFY_FAILED", StringComparison.Ordinal)
            ? "[失敗] 已送出排程設定，但重新讀取後內容不符，排程可能未生效。"
            : $"[失敗] 無法註冊自動維護排程（若原排程以管理員權限建立，請先切換為系統管理員模式再更新）：{res.StdErr} {res.StdOut}".Trim());
        return false;
    }

    public async Task<bool> DisableScheduleAsync(bool dryRun, Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將從 Windows 工作排程器移除「{TaskName}」。");
            return true;
        }

        if (await GetStatusAsync() is { QuerySucceeded: true, Exists: false })
        {
            log?.Invoke("[提示] 目前沒有自動維護排程，不需停用。");
            return true;
        }

        var res = await ProcessRunner.RunAsync("schtasks.exe", $"/Delete /F /TN \"{TaskName}\"", log);
        if (res.Success && await GetStatusAsync() is { QuerySucceeded: true, Exists: false })
        {
            log?.Invoke("[完成] 已停用並移除 WinPulse 定期自動維護排程。");
            return true;
        }

        log?.Invoke($"[失敗] 無法移除排程「{TaskName}」（若原排程以管理員權限建立，請先切換為系統管理員模式再停用）：{res.StdErr} {res.StdOut}".Trim());
        return false;
    }

    /// <summary>
    /// 將舊版以最高權限建立的排程改為一般權限（需系統管理員權限）。僅在確實變更並驗證後回傳 true。
    /// </summary>
    public static async Task<bool> DowngradeElevatedTaskAsync()
    {
        var ps = $@"
try {{
    $t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop
    if ($t.Principal.RunLevel -ne 'Highest') {{ Write-Output 'NOT_NEEDED'; exit 0 }}
    $principal = New-ScheduledTaskPrincipal -UserId $t.Principal.UserId -LogonType Interactive -RunLevel Limited
    Set-ScheduledTask -TaskName '{TaskName}' -Principal $principal -ErrorAction Stop | Out-Null
    if ((Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop).Principal.RunLevel -eq 'Limited') {{ Write-Output 'DOWNGRADED_OK' }}
}} catch {{
    exit 1
}}";
        var res = await ProcessRunner.RunPowerShellAsync(ps).ConfigureAwait(false);
        return res.Success && res.StdOut.Contains("DOWNGRADED_OK", StringComparison.Ordinal);
    }

    /// <summary>
    /// 攜帶版落地安裝至本機後，若系統已註冊 WinPulse 自動維護排程，同步更新其執行檔路徑並移除 --portable 參數。
    /// </summary>
    public static async Task<bool> UpdateTaskTargetExeAsync(string newExePath, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(newExePath) || !File.Exists(newExePath))
            return false;

        string psExe = PowerShellScript.ToLiteral(newExePath);
        string psWorkDir = PowerShellScript.ToLiteral(Path.GetDirectoryName(newExePath) ?? "");

        var ps = $@"
try {{
    $t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop
    $action = New-ScheduledTaskAction -Execute {psExe} -Argument '--run-maintenance' -WorkingDirectory {psWorkDir}
    Set-ScheduledTask -TaskName '{TaskName}' -Action $action -ErrorAction Stop | Out-Null
    if ((Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop).Actions[0].Execute -ne {psExe}) {{ throw 'VERIFY_FAILED' }}
    Write-Output 'UPDATED_OK'
}} catch {{
    Write-Output 'NOT_UPDATED'
}}";

        var res = await ProcessRunner.RunPowerShellAsync(ps, log).ConfigureAwait(false);
        return res.Success && res.StdOut.Contains("UPDATED_OK", StringComparison.Ordinal);
    }

    public async Task<bool> RunNowAsync(bool dryRun, Action<string>? log = null)
    {
        if (!File.Exists(ConfigPath))
        {
            log?.Invoke("[提示] 尚未建立自動維護排程設定，請先點擊「啟用 / 更新排程」。");
            return false;
        }

        MaintenanceConfig config;
        try
        {
            var json = await File.ReadAllTextAsync(ConfigPath, Encoding.UTF8);
            config = JsonSerializer.Deserialize<MaintenanceConfig>(json) ?? new MaintenanceConfig();
        }
        catch (Exception ex)
        {
            log?.Invoke($"[失敗] 無法讀取自動維護設定檔：{ex.Message}");
            return false;
        }

        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將立即執行自動維護（清理暫存={config.CleanTemp}，清除DNS={config.FlushDns}）。");
            return true;
        }

        log?.Invoke("正在立即執行安全自動維護作業...");
        var ok = await RunMaintenanceCoreAsync(config, LogPath, log);
        log?.Invoke(ok
            ? "[完成] 自動維護已執行完畢（紀錄已寫入 maintenance.log）。"
            : "[結束] 自動維護已執行完畢，但部分項目未完成（詳見 maintenance.log）。");
        return ok;
    }

    public void OpenMaintenanceLog()
    {
        if (File.Exists(LogPath))
        {
            using var _ = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{LogPath}\"") { UseShellExecute = true });
        }
        else
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ScriptDirectory}\"") { UseShellExecute = true });
        }
    }
}
