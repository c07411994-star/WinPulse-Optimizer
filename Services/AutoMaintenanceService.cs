using System.Diagnostics;
using System.IO;
using System.Text;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class AutoMaintenanceService
{
    public const string TaskName = "WinPulse_AutoMaintenance";
    public string ScriptDirectory { get; }
    public string ScriptPath => Path.Combine(ScriptDirectory, "AutoMaintenance.cmd");
    public string LogPath => Path.Combine(ScriptDirectory, "maintenance.log");

    public AutoMaintenanceService()
    {
        ScriptDirectory = AppPaths.DataRoot;
        Directory.CreateDirectory(ScriptDirectory);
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
        var line = res.StdOut.Trim();
        if (!line.StartsWith("OK|"))
        {
            return new AutoMaintenanceStatus
            {
                IsEnabled = false,
                ScheduleSummary = "尚未啟用自動維護排程",
                NextRunTime = "-",
                LastRunTime = "-"
            };
        }

        var parts = line.Split('|');
        return new AutoMaintenanceStatus
        {
            IsEnabled = true,
            ScheduleSummary = $"已啟用（Windows 工作排程器：{TaskName}）",
            NextRunTime = parts.Length > 2 ? parts[2] : "-",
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
            log?.Invoke($"[模擬預覽] 將建立 Windows 工作排程「{TaskName}」（頻率：{frequencyKey}，清理暫存={cleanTemp}，清除DNS={flushDns}，SSD TRIM={trimSsd}）。");
            return true;
        }

        Directory.CreateDirectory(ScriptDirectory);
        // 改用透明純文字標準批次檔 (.cmd) 與 schtasks.exe，避免隱藏 PowerShell 觸發防毒軟體啟發式誤報
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine($"set \"LOGFILE={LogPath}\"");
        sb.AppendLine("echo [%date% %time%] === WinPulse 自動維護開始 === >> \"%LOGFILE%\"");

        if (cleanTemp)
        {
            sb.AppendLine("del /f /s /q \"%TEMP%\\*\" >nul 2>&1");
            sb.AppendLine("del /f /s /q \"%WINDIR%\\Temp\\*\" >nul 2>&1");
            sb.AppendLine("echo [%date% %time%] 已完成暫存檔清理 >> \"%LOGFILE%\"");
        }

        if (flushDns)
        {
            sb.AppendLine("ipconfig /flushdns >nul 2>&1");
            sb.AppendLine("echo [%date% %time%] 已清除 DNS 解析快取 >> \"%LOGFILE%\"");
        }

        if (trimSsd)
        {
            sb.AppendLine("defrag.exe C: /L >nul 2>&1");
            sb.AppendLine("echo [%date% %time%] 已完成 C 槽 SSD TRIM 最佳化 >> \"%LOGFILE%\"");
        }

        sb.AppendLine("echo [%date% %time%] === WinPulse 自動維護結束 === >> \"%LOGFILE%\"");
        File.WriteAllText(ScriptPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        string scheduleArgs = frequencyKey switch
        {
            "weekly_sun" => "/SC WEEKLY /D SUN /ST 03:00",
            "weekly_mon" => "/SC WEEKLY /D MON /ST 12:00",
            "every_3days" => "/SC DAILY /MO 3 /ST 03:00",
            "on_logon" => "/SC ONLOGON",
            _ => "/SC WEEKLY /D SUN /ST 03:00"
        };

        string rlArg = ProcessRunner.IsAdministrator() ? "/RL HIGHEST" : "";
        string schArgs = $"/Create /F /TN \"{TaskName}\" {scheduleArgs} /TR \"\\\"{ScriptPath}\\\"\" {rlArg}".Trim();

        var res = await ProcessRunner.RunAsync("schtasks.exe", schArgs, log);
        if (res.Success)
        {
            log?.Invoke($"[完成] 已於 Windows 工作排程器註冊「{TaskName}」自動維護任務。");
            return true;
        }

        log?.Invoke($"[失敗] 無法註冊自動維護排程：{res.StdErr} {res.StdOut}");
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
        log?.Invoke("[完成] 已停用並移除 WinPulse 定期自動維護排程。");
        return res.Success;
    }

    public async Task<bool> RunNowAsync(bool dryRun, Action<string>? log = null)
    {
        if (!File.Exists(ScriptPath))
        {
            log?.Invoke("[提示] 尚未建立自動維護腳本，請先點擊「啟用 / 更新排程」。");
            return false;
        }
        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將立即執行自動維護腳本：{ScriptPath}");
            return true;
        }

        log?.Invoke("正在立即測試執行自動維護腳本...");
        var res = await ProcessRunner.RunAsync("cmd.exe", $"/c \"\"{ScriptPath}\"\"", log);
        log?.Invoke(res.Success ? "[完成] 自動維護腳本已執行完畢（紀錄已寫入 maintenance.log）。" : $"[結束] 執行回傳代碼 {res.ExitCode}。");
        return res.Success;
    }

    public void OpenMaintenanceLog()
    {
        if (File.Exists(LogPath))
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{LogPath}\"") { UseShellExecute = true });
        else
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ScriptDirectory}\"") { UseShellExecute = true });
    }
}
