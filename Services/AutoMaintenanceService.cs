using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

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
        public bool TrimSsd { get; set; } = true;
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

        await RunMaintenanceCoreAsync(config, logPath, log: null);
    }

    private static async Task<bool> RunMaintenanceCoreAsync(
        MaintenanceConfig config,
        string logPath,
        Action<string>? log)
    {
        bool allOk = true;
        var logLock = new object();

        void WriteLog(string message)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            try
            {
                lock (logLock)
                {
                    File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
            }
            catch { /* ignore log write error */ }
            log?.Invoke(message);
        }

        WriteLog("=== WinPulse 自動維護開始 ===");

        if (config.CleanTemp)
        {
            try
            {
                var (freedBytes, deletedFiles) = await Task.Run(() =>
                {
                    long freed = 0;
                    int deleted = 0;
                    var targets = new[]
                    {
                        Path.GetTempPath(),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
                    };

                    foreach (var dir in targets)
                    {
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                            CleanTempDirectorySafe(dir, ref freed, ref deleted);
                    }
                    return (freed, deleted);
                });

                WriteLog($"[暫存清理] 已安全清理 {deletedFiles:N0} 個暫存檔，釋放約 {CleanupItem.FormatBytes(freedBytes)}（自動略過符號連結與使用中檔案）。");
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

        if (config.TrimSsd)
        {
            var sysDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');
            var defragRes = await ProcessRunner.RunAsync("defrag.exe", $"{sysDrive} /O");
            if (defragRes.Success)
            {
                WriteLog($"[磁碟最佳化] 已完成系統碟 ({sysDrive}) 智慧最佳化（依媒體類型自動執行 TRIM／重組）。");
            }
            else
            {
                allOk = false;
                WriteLog($"[磁碟最佳化未完成] {sysDrive} 回傳代碼 {defragRes.ExitCode}（可能需要管理員權限）：{defragRes.StdErr} {defragRes.StdOut}".Trim());
            }
        }

        WriteLog("=== WinPulse 自動維護結束 ===");
        return allOk;
    }

    private static void CleanTempDirectorySafe(string rootDir, ref long freedBytes, ref int deletedFiles)
    {
        try
        {
            var rootInfo = new DirectoryInfo(rootDir);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                return;

            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var filePath in Directory.EnumerateFiles(rootDir, "*", opts))
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    long len = fi.Length;
                    if (fi.IsReadOnly) fi.IsReadOnly = false;
                    fi.Delete();
                    freedBytes += len;
                    deletedFiles++;
                }
                catch { /* locked or inaccessible -> safely skip */ }
            }

            CleanEmptySubdirsBottomUp(rootDir);
        }
        catch { /* ignore */ }
    }

    private static void CleanEmptySubdirsBottomUp(string dir)
    {
        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(dir))
            {
                try
                {
                    var di = new DirectoryInfo(subDir);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    CleanEmptySubdirsBottomUp(subDir);
                    if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                        Directory.Delete(subDir, recursive: false);
                }
                catch { /* skip in-use/protected dir */ }
            }
        }
        catch { /* ignore */ }
    }

    public async Task<AutoMaintenanceStatus> GetStatusAsync()
    {
        var ps = $@"
$t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction SilentlyContinue
if (-not $t) {{ Write-Output 'NONE'; exit 0 }}
$info = Get-ScheduledTaskInfo -TaskName '{TaskName}' -ErrorAction SilentlyContinue
$next = if ($info.NextRunTime -and $info.NextRunTime.Year -gt 2000) {{ $info.NextRunTime.ToString('yyyy-MM-dd HH:mm') }} else {{ '依開機事件觸發' }}
$last = if ($info.LastRunTime -and $info.LastRunTime.Year -gt 2000) {{ $info.LastRunTime.ToString('yyyy-MM-dd HH:mm') }} else {{ '尚未執行過' }}
Write-Output ""OK|$($t.State)|$next|$last""
";
        var res = await ProcessRunner.RunPowerShellAsync(ps);
        var okLine = res.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith("OK|", StringComparison.Ordinal));

        if (okLine is null)
        {
            return new AutoMaintenanceStatus
            {
                IsEnabled = false,
                ScheduleSummary = "尚未啟用自動維護排程",
                NextRunTime = "-",
                LastRunTime = "-"
            };
        }

        var parts = okLine.Split('|');
        var state = parts.Length > 1 ? parts[1].Trim() : "";
        bool isEnabled = !state.Equals("Disabled", StringComparison.OrdinalIgnoreCase);

        return new AutoMaintenanceStatus
        {
            IsEnabled = isEnabled,
            ScheduleSummary = isEnabled
                ? $"已啟用（Windows 工作排程器：{TaskName}）"
                : $"排程已停用（Windows 工作排程器狀態：{state}）",
            NextRunTime = isEnabled && parts.Length > 2 ? parts[2] : "-",
            LastRunTime = parts.Length > 3 ? parts[3] : "-"
        };
    }

    public async Task<bool> EnableScheduleAsync(
        string frequencyKey,
        bool cleanTemp,
        bool flushDns,
        bool trimSsd,
        bool dryRun,
        Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將建立 Windows 工作排程「{TaskName}」（頻率：{frequencyKey}，清理暫存={cleanTemp}，清除DNS={flushDns}，磁碟最佳化={trimSsd}）。");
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
            FlushDns = flushDns,
            TrimSsd = trimSsd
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
            "on_logon" => "New-ScheduledTaskTrigger -AtLogOn",
            _ => "New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At '03:00'"
        };

        string runLevel = ProcessRunner.IsAdministrator() ? "Highest" : "Limited";
        string psExe = exePath.Replace("'", "''");
        string psArg = argument.Replace("'", "''");
        string psWorkDir = (Path.GetDirectoryName(exePath) ?? ScriptDirectory).Replace("'", "''");

        var ps = $@"
try {{
    $action = New-ScheduledTaskAction -Execute '{psExe}' -Argument '{psArg}' -WorkingDirectory '{psWorkDir}'
    $trigger = {triggerExpr}
    $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel {runLevel}
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 1)
    Register-ScheduledTask -TaskName '{TaskName}' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force -ErrorAction Stop | Out-Null
    Write-Output 'REGISTER_OK'
}} catch {{
    Write-Error $_.Exception.Message
    exit 1
}}";

        var res = await ProcessRunner.RunPowerShellAsync(ps, log);
        if (res.Success && res.StdOut.Contains("REGISTER_OK", StringComparison.Ordinal))
        {
            log?.Invoke($"[完成] 已於 Windows 工作排程器註冊「{TaskName}」自動維護任務（執行層級：{runLevel}）。");
            return true;
        }

        log?.Invoke($"[失敗] 無法註冊自動維護排程：{res.StdErr} {res.StdOut}".Trim());
        return false;
    }

    public async Task<bool> DisableScheduleAsync(bool dryRun, Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將從 Windows 工作排程器移除「{TaskName}」。");
            return true;
        }

        var res = await ProcessRunner.RunAsync("schtasks.exe", $"/Delete /F /TN \"{TaskName}\"", log);
        if (res.Success)
        {
            log?.Invoke("[完成] 已停用並移除 WinPulse 定期自動維護排程。");
            return true;
        }

        log?.Invoke($"[失敗] 無法移除排程「{TaskName}」（若原排程以管理員權限建立，請先切換為系統管理員模式再停用）：{res.StdErr} {res.StdOut}".Trim());
        return false;
    }

    /// <summary>
    /// 攜帶版落地安裝至本機後，若系統已註冊 WinPulse 自動維護排程，同步更新其執行檔路徑並移除 --portable 參數。
    /// </summary>
    public static async Task<bool> UpdateTaskTargetExeAsync(string newExePath, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(newExePath) || !File.Exists(newExePath))
            return false;

        string psExe = newExePath.Replace("'", "''");
        string psWorkDir = (Path.GetDirectoryName(newExePath) ?? "").Replace("'", "''");

        var ps = $@"
try {{
    $t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop
    $action = New-ScheduledTaskAction -Execute '{psExe}' -Argument '--run-maintenance' -WorkingDirectory '{psWorkDir}'
    Set-ScheduledTask -TaskName '{TaskName}' -Action $action -ErrorAction Stop | Out-Null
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
            log?.Invoke($"[模擬預覽] 將立即執行自動維護（清理暫存={config.CleanTemp}，清除DNS={config.FlushDns}，磁碟最佳化={config.TrimSsd}）。");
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
