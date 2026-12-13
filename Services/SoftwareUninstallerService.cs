using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class SoftwareUninstallerService
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public Task<List<InstalledSoftwareItem>> LoadInstalledProgramsAsync(Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            var list = new List<InstalledSoftwareItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ReadRegistryRoot(RegistryHive.LocalMachine, RegistryView.Registry64, "全系統 64位元", list, seen);
            ReadRegistryRoot(RegistryHive.LocalMachine, RegistryView.Registry32, "全系統 32位元", list, seen);
            ReadRegistryRoot(RegistryHive.CurrentUser, RegistryView.Registry64, "目前使用者", list, seen);

            var sorted = list.OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            log?.Invoke($"已載入 {sorted.Count} 個已安裝傳統應用程式。");
            return sorted;
        });
    }

    private static void ReadRegistryRoot(
        RegistryHive hive,
        RegistryView view,
        string scopeLabel,
        List<InstalledSoftwareItem> list,
        HashSet<string> seen)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(UninstallPath, writable: false);
            if (root is null) return;

            foreach (var subName in root.GetSubKeyNames())
            {
                try
                {
                    using var appKey = root.OpenSubKey(subName, writable: false);
                    if (appKey is null) continue;

                    var sysComp = appKey.GetValue("SystemComponent");
                    if (sysComp is int sc && sc == 1) continue;

                    if (appKey.GetValue("ParentKeyName") is not null) continue;
                    var releaseType = appKey.GetValue("ReleaseType")?.ToString();
                    if (!string.IsNullOrWhiteSpace(releaseType) &&
                        (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                         releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var displayName = appKey.GetValue("DisplayName")?.ToString()?.Trim();
                    var uninstallCmd = appKey.GetValue("UninstallString")?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(uninstallCmd))
                        continue;

                    var version = appKey.GetValue("DisplayVersion")?.ToString()?.Trim() ?? "";
                    var dedupKey = $"{displayName}|{version}";
                    if (!seen.Add(dedupKey)) continue;

                    var publisher = appKey.GetValue("Publisher")?.ToString()?.Trim() ?? "";
                    var installLocation = appKey.GetValue("InstallLocation")?.ToString()?.Trim().Trim('"') ?? "";
                    var dateRaw = appKey.GetValue("InstallDate")?.ToString()?.Trim() ?? "";
                    var dateFmt = FormatInstallDate(dateRaw);

                    long sizeKb = 0;
                    var rawSize = appKey.GetValue("EstimatedSize");
                    if (rawSize is int iSize && iSize > 0) sizeKb = iSize;
                    else if (rawSize is long lSize && lSize > 0) sizeKb = lSize;

                    list.Add(new InstalledSoftwareItem
                    {
                        DisplayName = displayName,
                        Publisher = publisher,
                        DisplayVersion = version,
                        InstallDateRaw = dateRaw,
                        InstallDateFormatted = dateFmt,
                        EstimatedSizeKb = sizeKb,
                        InstallLocation = installLocation,
                        UninstallCommand = uninstallCmd,
                        ScopeLabel = scopeLabel
                    });
                }
                catch { /* skip broken entry */ }
            }
        }
        catch { /* ignore inaccessible root */ }
    }

    private static string FormatInstallDate(string raw)
    {
        if (raw.Length == 8 &&
            int.TryParse(raw[..4], out var y) &&
            int.TryParse(raw.Substring(4, 2), out var m) &&
            int.TryParse(raw.Substring(6, 2), out var d) &&
            y is >= 1995 and <= 2100 && m is >= 1 and <= 12 && d is >= 1 and <= 31)
        {
            return $"{y:0000}-{m:00}-{d:00}";
        }
        return "未知日期";
    }

    public async Task<(bool Launched, List<string> LeftoverDirs)> UninstallAsync(
        InstalledSoftwareItem item,
        bool dryRun,
        Action<string>? log = null)
    {
        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將啟動「{item.DisplayName}」官方解除安裝程式：{item.UninstallCommand}");
            return (true, []);
        }

        try
        {
            var (fileName, arguments) = ParseCommandLine(item.UninstallCommand);
            log?.Invoke($"正在啟動「{item.DisplayName}」官方解除安裝程式...");

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                log?.Invoke($"[失敗] 無法啟動「{item.DisplayName}」解除安裝程式。");
                return (false, []);
            }

            await proc.WaitForExitAsync();
            log?.Invoke($"[完成] 「{item.DisplayName}」解除安裝程式已結束。");

            // 安全檢查可能殘留的安裝目錄（絕不自動刪除，僅列出供使用者確認）
            var leftovers = FindSafeLeftovers(item);
            if (leftovers.Count > 0)
                log?.Invoke($"[殘留檢查] 偵測到 {leftovers.Count} 個可能殘留目錄：{string.Join("；", leftovers)}");

            return (true, leftovers);
        }
        catch (Exception ex)
        {
            log?.Invoke($"[略過] 啟動解除安裝失敗或已取消：{ex.Message}");
            return (false, []);
        }
    }

    private static List<string> FindSafeLeftovers(InstalledSoftwareItem item)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(item.InstallLocation)) return results;

        try
        {
            var full = Path.GetFullPath(item.InstallLocation).TrimEnd('\\');
            // 保護系統根目錄，絕不誤報 Program Files / Windows / Users 根層
            string[] forbidden =
            [
                @"C:",
                @"C:\Program Files",
                @"C:\Program Files (x86)",
                @"C:\Windows",
                @"C:\Users",
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData).TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData).TrimEnd('\\')
            ];

            if (forbidden.Any(f => f.Equals(full, StringComparison.OrdinalIgnoreCase)))
                return results;

            if (Directory.Exists(full))
            {
                results.Add(full);
            }
        }
        catch { /* ignore */ }

        return results;
    }

    private static (string FileName, string Arguments) ParseCommandLine(string command)
    {
        command = command.Trim();

        // 若為 MsiExec 指令，直接將 /I 轉換為 /X（移除）或保留原參數
        if (command.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var idx = command.IndexOf(' ');
            if (idx > 0)
            {
                var exe = command[..idx].Trim();
                var args = command[(idx + 1)..].Trim();
                return (exe, args);
            }
            return (command, "");
        }

        if (command.StartsWith('"'))
        {
            var endQuote = command.IndexOf('"', 1);
            if (endQuote > 1)
            {
                var exe = command[1..endQuote];
                var args = command[(endQuote + 1)..].Trim();
                return (exe, args);
            }
        }

        // 處理未加引號但含空白路徑的 .exe
        var exeIdx = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            var split = exeIdx + 4;
            var exe = command[..split].Trim();
            var args = split < command.Length ? command[split..].Trim() : "";
            return (exe, args);
        }

        var firstSpace = command.IndexOf(' ');
        if (firstSpace > 0)
            return (command[..firstSpace], command[(firstSpace + 1)..].Trim());

        return (command, "");
    }

    public static void OpenInstallFolder(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }
}
