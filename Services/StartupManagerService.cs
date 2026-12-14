using Microsoft.Win32;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class StartupManagerService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";

    public List<StartupAppItem> LoadStartupItems()
    {
        var list = new List<StartupAppItem>();
        var nativeView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;

        ReadScope(RegistryHive.CurrentUser, nativeView, isRun32: false, "目前使用者 (HKCU)", list);
        ReadScope(RegistryHive.LocalMachine, nativeView, isRun32: false,
            Environment.Is64BitOperatingSystem ? "全系統 64位元 (HKLM)" : "全系統 (HKLM)", list);

        if (Environment.Is64BitOperatingSystem)
        {
            // 32-bit HKLM Run (WOW6432Node\...\Run) pairs with 64-bit StartupApproved\Run32
            ReadScope(RegistryHive.LocalMachine, RegistryView.Registry32, isRun32: true, "全系統 32位元 (HKLM32)", list);
        }

        return list.OrderBy(i => i.Scope).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void ReadScope(
        RegistryHive hive,
        RegistryView runView,
        bool isRun32,
        string scopeLabel,
        List<StartupAppItem> list)
    {
        try
        {
            using var runBaseKey = RegistryKey.OpenBaseKey(hive, runView);
            using var runKey = runBaseKey.OpenSubKey(RunSubKey, writable: false);
            if (runKey is null) return;

            // StartupApproved always resides under the native (64-bit on x64 OS) view; Run32 is for WOW6432Node\Run
            using var approvedBaseKey = TweakCatalog.OpenBaseKey(hive);
            var approvedPath = isRun32 ? ApprovedRun32SubKey : ApprovedRunSubKey;
            using var approvedKey = approvedBaseKey.OpenSubKey(approvedPath, writable: false);

            foreach (var name in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = runKey.GetValue(name)?.ToString() ?? "";
                bool enabled = true;

                if (approvedKey?.GetValue(name) is byte[] bytes && bytes.Length > 0)
                {
                    // Windows StartupApproved 規格：第 0 個 byte 為偶數（0x02 / 0x06）代表啟用，奇數（0x03）代表停用
                    enabled = (bytes[0] % 2) == 0;
                }

                list.Add(new StartupAppItem
                {
                    Name = name,
                    Command = cmd,
                    Scope = scopeLabel,
                    Hive = hive,
                    View = runView,
                    IsRun32 = isRun32,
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
            var approvedPath = item.IsRun32 ? ApprovedRun32SubKey : ApprovedRunSubKey;
            using var approvedKey = baseKey.CreateSubKey(approvedPath, writable: true);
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
