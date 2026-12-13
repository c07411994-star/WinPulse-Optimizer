using Microsoft.Win32;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class StartupManagerService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public List<StartupAppItem> LoadStartupItems()
    {
        var list = new List<StartupAppItem>();
        ReadScope(RegistryHive.CurrentUser, "目前使用者 (HKCU)", list);
        ReadScope(RegistryHive.LocalMachine, "全系統 (HKLM)", list);
        return list.OrderBy(i => i.Scope).ThenBy(i => i.Name).ToList();
    }

    private static void ReadScope(RegistryHive hive, string scopeLabel, List<StartupAppItem> list)
    {
        try
        {
            using var baseKey = TweakCatalog.OpenBaseKey(hive);
            using var runKey = baseKey.OpenSubKey(RunSubKey, writable: false);
            if (runKey is null) return;

            using var approvedKey = baseKey.OpenSubKey(ApprovedSubKey, writable: false);

            foreach (var name in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = runKey.GetValue(name)?.ToString() ?? "";
                bool enabled = true;

                if (approvedKey?.GetValue(name) is byte[] bytes && bytes.Length > 0)
                {
                    // Windows StartupApproved 規格：第 0 個 byte 為 0x02 或 0x06 代表啟用，0x03 代表停用
                    enabled = (bytes[0] % 2) == 0;
                }

                list.Add(new StartupAppItem
                {
                    Name = name,
                    Command = cmd,
                    Scope = scopeLabel,
                    Hive = hive,
                    IsEnabled = enabled
                });
            }
        }
        catch
        {
            // ignore inaccessible registry
        }
    }

    public bool SetStartupEnabled(StartupAppItem item, bool enable, bool dryRun, Action<string>? log = null)
    {
        if (item.Hive == RegistryHive.LocalMachine && !ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke($"[略過] 修改全系統啟動項「{item.Name}」需要系統管理員權限。");
            return false;
        }

        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將{(enable ? "啟用" : "停用")}開機啟動項：{item.Name}");
            return true;
        }

        try
        {
            using var baseKey = TweakCatalog.OpenBaseKey(item.Hive);
            using var approvedKey = baseKey.CreateSubKey(ApprovedSubKey, writable: true);
            if (approvedKey is null) return false;

            // 寫入與 Windows 工作管理員相容的 12-byte StartupApproved 旗標（不刪除原本 Run 紀錄，100% 無損可還原）
            byte[] data = enable
                ? [0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]
                : [0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

            approvedKey.SetValue(item.Name, data, RegistryValueKind.Binary);
            item.IsEnabled = enable;
            log?.Invoke($"[完成] 已{(enable ? "啟用" : "停用")}開機啟動項：{item.Name}");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[失敗] 無法更新啟動項「{item.Name}」：{ex.Message}");
            return false;
        }
    }
}
