using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace WinPulseOptimizer.Services;

public sealed record LocalInstallOptions(
    string TargetDirectory,
    bool MigratePortableData,
    bool CreateStartMenuShortcut,
    bool CreateDesktopShortcut,
    bool RegisterWindowsUninstaller);

public sealed record LocalInstallResult(
    bool Success,
    string InstalledExePath,
    string Message,
    bool RequiresRelaunch);

public sealed record LocalInstallStatus(
    bool IsInstalledEntryPresent,
    bool IsRunningFromInstalledLocation,
    string? InstalledDirectory,
    string? InstalledExePath,
    string? InstalledVersion);

public static class LocalInstallService
{
    public const string UninstallArg = "--uninstall";
    public const string QuietArg = "--quiet";
    public const string InstalledLocalArg = "--installed-local";
    public const string ExeFileName = "WinPulseOptimizer.exe";
    public const string ShortcutFileName = "WinPulse 系統優化工具.lnk";

    private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinPulseOptimizer";
    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "WinPulseOptimizer";

    public static string DefaultInstallDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "WinPulse");

    public static string LocalAppDataRoot =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinPulseOptimizer");

    public static string StartMenuShortcutPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            ShortcutFileName);

    public static string DesktopShortcutPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            ShortcutFileName);

    public static LocalInstallStatus GetStatus()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegPath, writable: false);
            if (key is null)
                return new LocalInstallStatus(false, false, null, null, null);

            var dir = key.GetValue("InstallLocation")?.ToString()?.Trim();
            var ver = key.GetValue("DisplayVersion")?.ToString()?.Trim();
            var exe = !string.IsNullOrWhiteSpace(dir) ? Path.Combine(dir, ExeFileName) : null;
            bool exists = !string.IsNullOrWhiteSpace(exe) && File.Exists(exe);

            var currentExe = Environment.ProcessPath;
            bool runningHere = exists &&
                               !string.IsNullOrWhiteSpace(currentExe) &&
                               string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(exe!), StringComparison.OrdinalIgnoreCase);

            return new LocalInstallStatus(exists, runningHere, exists ? dir : null, exists ? exe : null, ver);
        }
        catch
        {
            return new LocalInstallStatus(false, false, null, null, null);
        }
    }

    public static bool HasPortableDataToMigrate()
    {
        try
        {
            var localData = Path.Combine(AppContext.BaseDirectory, "Data");
            if (!Directory.Exists(localData)) return false;
            return Directory.EnumerateFileSystemEntries(localData).Any();
        }
        catch
        {
            return false;
        }
    }

    public static (bool IsValid, string Error) ValidateTargetDirectory(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return (false, "請選擇有效的本機安裝目錄。");

        string full;
        try
        {
            full = Path.GetFullPath(rawPath.Trim()).TrimEnd('\\');
        }
        catch (Exception ex)
        {
            return (false, $"路徑格式無效：{ex.Message}");
        }

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            return (false, "不支援安裝到網路共用資料夾（UNC 路徑），請選擇本機磁碟。");

        var root = (Path.GetPathRoot(full) ?? "").TrimEnd('\\');
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return (false, "不可直接安裝於磁碟根目錄（例如 C:\\），請指定子資料夾（如 C:\\Users\\...\\WinPulse）。");

        var forbiddenExact = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };

        foreach (var bad in forbiddenExact)
        {
            if (string.IsNullOrWhiteSpace(bad)) continue;
            var badNorm = Path.GetFullPath(bad).TrimEnd('\\');
            if (string.Equals(full, badNorm, StringComparison.OrdinalIgnoreCase))
                return (false, "請指定專屬子資料夾（例如 …\\WinPulse），避免直接混放於系統目錄。");
        }

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir))
        {
            var winNorm = Path.GetFullPath(winDir).TrimEnd('\\') + "\\";
            if (full.StartsWith(winNorm, StringComparison.OrdinalIgnoreCase))
                return (false, "不可安裝於 Windows 系統目錄底下。");
        }

        var localDataRoot = Path.GetFullPath(LocalAppDataRoot).TrimEnd('\\');
        if (string.Equals(full, localDataRoot, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(localDataRoot + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "請勿將執行檔安裝於資料目錄（%LocalAppData%\\WinPulseOptimizer）內，請改用預設安裝目錄。");
        }

        return (true, "");
    }

    public static async Task<LocalInstallResult> InstallToLocalAsync(
        LocalInstallOptions options,
        Action<string>? log = null)
    {
        var (valid, err) = ValidateTargetDirectory(options.TargetDirectory);
        if (!valid)
            return new LocalInstallResult(false, "", err, false);

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return new LocalInstallResult(false, "", "無法取得目前執行檔路徑，請從已編譯的 WinPulseOptimizer.exe 執行。", false);

        var targetDir = Path.GetFullPath(options.TargetDirectory.Trim()).TrimEnd('\\');
        var targetExe = Path.Combine(targetDir, ExeFileName);
        var currentDir = Path.GetFullPath(Path.GetDirectoryName(currentExe) ?? AppContext.BaseDirectory).TrimEnd('\\');
        bool isSameDir = string.Equals(currentDir, targetDir, StringComparison.OrdinalIgnoreCase);

        try
        {
            // 1. 檢查目標目錄寫入權限
            Directory.CreateDirectory(targetDir);
            if (!TryWriteProbe(targetDir))
            {
                return new LocalInstallResult(
                    false,
                    "",
                    $"無法寫入目標目錄：{targetDir}\n請改選使用者目錄（如預設位置）或點左下角「提權」後重試。",
                    false);
            }

            // 2. 遷移攜帶版 Data\ -> %LocalAppData%\WinPulseOptimizer\
            var portableDataDir = Path.Combine(currentDir, "Data");
            if (options.MigratePortableData && Directory.Exists(portableDataDir))
            {
                Directory.CreateDirectory(LocalAppDataRoot);
                int copied = CopyDirectoryMerge(portableDataDir, LocalAppDataRoot);
                log?.Invoke($"[落地安裝] 已遷移 {copied} 個攜帶版資料檔至 {LocalAppDataRoot}");
            }

            // 3. 複製或就地轉換執行檔（確保目標目錄不含 portable.mode 與 Data\，使其以本機模式運行）
            if (!isSameDir)
            {
                // 若目標有舊版正在使用會丟出 IOException，先做檢查
                File.Copy(currentExe, targetExe, overwrite: true);
                log?.Invoke($"[落地安裝] 已複製主程式至 {targetExe}");

                var targetPortableMarker = Path.Combine(targetDir, "portable.mode");
                if (File.Exists(targetPortableMarker))
                {
                    try { File.Delete(targetPortableMarker); } catch { /* ignore */ }
                }
            }
            else
            {
                // 同目錄原地轉本機版：移除 portable.mode 與舊 Data\（已先遷移至 LocalAppData）
                var marker = Path.Combine(targetDir, "portable.mode");
                if (File.Exists(marker))
                    File.Delete(marker);

                if (options.MigratePortableData && Directory.Exists(portableDataDir))
                {
                    try { Directory.Delete(portableDataDir, recursive: true); }
                    catch
                    {
                        // 若某檔案被鎖定，改名為 Data.migrated.bak 避免再次觸發攜帶版偵測
                        try { Directory.Move(portableDataDir, portableDataDir + ".migrated"); } catch { /* ignore */ }
                    }
                }

                if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase))
                    File.Copy(currentExe, targetExe, overwrite: true);

                log?.Invoke($"[落地安裝] 已將 {targetDir} 就地轉換為本機模式。");
            }

            // 4. 建立捷徑（原生 IShellLinkW，零外部腳本）
            if (options.CreateStartMenuShortcut)
            {
                CreateShortcut(StartMenuShortcutPath, targetExe, targetDir, "WinPulse — Windows 一鍵系統優化工具");
                log?.Invoke($"[落地安裝] 已建立開始功能表捷徑：{StartMenuShortcutPath}");
            }

            if (options.CreateDesktopShortcut)
            {
                CreateShortcut(DesktopShortcutPath, targetExe, targetDir, "WinPulse — Windows 一鍵系統優化工具");
                log?.Invoke($"[落地安裝] 已建立桌面捷徑：{DesktopShortcutPath}");
            }

            // 5. 註冊 Windows「已安裝的應用程式 / 新增移除程式」
            if (options.RegisterWindowsUninstaller)
            {
                WriteUninstallRegistryEntry(targetDir, targetExe);
                log?.Invoke("[落地安裝] 已註冊至 Windows「已安裝的應用程式」（支援一鍵完整解除安裝）。");
            }

            // 6. 同步既有「開機自動啟動」與「自動維護排程」路徑，移除 --portable 旗標
            if (SettingsService.IsStartWithWindowsEnabled())
            {
                UpdateStartupRegistryTarget(targetExe);
                log?.Invoke("[落地安裝] 已同步更新開機自動啟動指向本機版執行檔。");
            }

            try
            {
                var updatedTask = await AutoMaintenanceService.UpdateTaskTargetExeAsync(targetExe, log).ConfigureAwait(false);
                if (updatedTask)
                    log?.Invoke("[落地安裝] 已同步更新定期自動維護排程指向本機版執行檔。");
            }
            catch
            {
                // 排程更新為 best-effort（無排程或需管理員時略過不中斷安裝）
            }

            return new LocalInstallResult(
                Success: true,
                InstalledExePath: targetExe,
                Message: $"WinPulse 已成功落地安裝至：\n{targetDir}",
                RequiresRelaunch: true);
        }
        catch (Exception ex)
        {
            log?.Invoke($"[落地安裝失敗] {ex.Message}");
            return new LocalInstallResult(false, "", $"安裝過程發生錯誤：{ex.Message}", false);
        }
    }

    public static bool LaunchInstalledLocal(string installedExePath, Action<string>? log = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = installedExePath,
                WorkingDirectory = Path.GetDirectoryName(installedExePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(InstalledLocalArg);
            using var proc = Process.Start(psi);
            return proc is not null;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[落地安裝] 無法自動啟動本機版：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 自動更新完成重啟後，若目前處於本機安裝路徑且有註冊 Uninstall 項目，自動同步 DisplayVersion 與 EstimatedSize。
    /// </summary>
    public static void SyncInstalledMetadataIfPresent()
    {
        try
        {
            var status = GetStatus();
            if (status.IsRunningFromInstalledLocation &&
                !string.IsNullOrWhiteSpace(status.InstalledDirectory) &&
                !string.IsNullOrWhiteSpace(status.InstalledExePath))
            {
                WriteUninstallRegistryEntry(status.InstalledDirectory, status.InstalledExePath);
            }
        }
        catch
        {
            // ignore non-critical sync errors
        }
    }

    /// <summary>
    /// 由 Windows 設定「解除安裝」或軟體內「解除安裝」按鈕以 `--uninstall`（或 `--uninstall --quiet`）觸發。
    /// </summary>
    public static int RunUninstaller(string[] args)
    {
        bool quiet = args.Any(a => a.Equals(QuietArg, StringComparison.OrdinalIgnoreCase));
        bool removeUserData = false;

        if (!quiet)
        {
            var confirm = MessageBox.Show(
                "確定要從這台電腦解除安裝「WinPulse 系統優化工具」嗎？\n\n" +
                "將會移除：\n" +
                "• 本機主程式與開始功能表／桌面捷徑\n" +
                "• Windows「已安裝的應用程式」登錄項目\n" +
                "• 開機自動啟動項目與自動維護排程",
                "解除安裝 WinPulse",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return 0;

            if (Directory.Exists(LocalAppDataRoot))
            {
                var dataPrompt = MessageBox.Show(
                    $"是否一併刪除個人設定與登錄檔備份快照？\n（位置：{LocalAppDataRoot}）\n\n" +
                    "• 按「否」（建議）：保留所有系統修改前的還原快照，日後重裝仍可還原。\n" +
                    "• 按「是」：連同設定檔與備份快照徹底清空。",
                    "是否保留備份快照？",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);

                removeUserData = (dataPrompt == MessageBoxResult.Yes);
            }
        }

        // 1. 取得要移除的安裝目錄（以登錄值優先，否則用目前執行檔目錄）
        var currentExe = Environment.ProcessPath;
        var status = GetStatus();
        var installedExe = !string.IsNullOrWhiteSpace(status.InstalledExePath)
            ? Path.GetFullPath(status.InstalledExePath)
            : (!string.IsNullOrWhiteSpace(currentExe) ? Path.GetFullPath(currentExe) : null);
        var installedDir = !string.IsNullOrWhiteSpace(installedExe) ? Path.GetDirectoryName(installedExe) : null;

        // 2. 關閉其他正在執行的同路徑 WinPulse 實例
        StopOtherRunningInstances(installedExe);

        // 3. 清除捷徑
        DeleteFileSafe(StartMenuShortcutPath);
        DeleteFileSafe(DesktopShortcutPath);

        // 4. 清除開機啟動與自動維護排程
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true);
            runKey?.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch { /* ignore */ }

        try
        {
            var maint = new AutoMaintenanceService();
            Task.Run(() => maint.DisableScheduleAsync(dryRun: false)).GetAwaiter().GetResult();
        }
        catch { /* ignore */ }

        // 5. 移除 Windows Uninstall 登錄項
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);
        }
        catch { /* ignore */ }

        // 6. 選擇性移除使用者資料與備份
        if (removeUserData && Directory.Exists(LocalAppDataRoot))
        {
            try { Directory.Delete(LocalAppDataRoot, recursive: true); } catch { /* ignore */ }
        }

        // 7. 清理安裝目錄殘留與排程刪除主程式本身（rmdir 不帶 /s，僅於資料夾完全空時移除，絕不誤刪其他檔案）
        if (!string.IsNullOrWhiteSpace(installedExe) && !string.IsNullOrWhiteSpace(installedDir))
        {
            DeleteFileSafe(installedExe + ".old");
            var stagingDir = Path.Combine(installedDir, UpdateCheckService.StagingFolderName);
            try
            {
                if (Directory.Exists(stagingDir))
                    Directory.Delete(stagingDir, recursive: true);
            }
            catch { /* ignore */ }

            bool isSelfExe = !string.IsNullOrWhiteSpace(currentExe) &&
                             string.Equals(Path.GetFullPath(currentExe), installedExe, StringComparison.OrdinalIgnoreCase);

            if (isSelfExe)
            {
                ScheduleSelfBinaryCleanup(installedExe, installedDir);
            }
            else
            {
                DeleteFileSafe(installedExe);
                TryRemoveEmptyDirectory(installedDir);
            }
        }

        if (!quiet)
        {
            MessageBox.Show(
                removeUserData
                    ? "WinPulse 系統優化工具已完整解除安裝，並已清空設定與備份資料。"
                    : $"WinPulse 系統優化工具已解除安裝完成。\n（您的登錄檔還原快照已保留於 {LocalAppDataRoot}）",
                "解除安裝完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        return 0;
    }

    private static void WriteUninstallRegistryEntry(string installDir, string exePath)
    {
        long sizeKb = 1024;
        try
        {
            if (File.Exists(exePath))
                sizeKb = Math.Max(1, new FileInfo(exePath).Length / 1024);
        }
        catch { /* ignore */ }

        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath, writable: true);
        if (key is null) return;

        key.SetValue("DisplayName", "WinPulse 系統優化工具", RegistryValueKind.String);
        key.SetValue("DisplayVersion", UpdateCheckService.CurrentVersionText, RegistryValueKind.String);
        key.SetValue("Publisher", "WinPulse (Open Source)", RegistryValueKind.String);
        key.SetValue("DisplayIcon", $"\"{exePath}\",0", RegistryValueKind.String);
        key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeKb), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("URLInfoAbout", "https://github.com/c07411994-star/WinPulse-Optimizer", RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{exePath}\" {UninstallArg}", RegistryValueKind.String);
        key.SetValue("QuietUninstallString", $"\"{exePath}\" {UninstallArg} {QuietArg}", RegistryValueKind.String);
    }

    private static void UpdateStartupRegistryTarget(string newExePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunRegPath, writable: true);
            key?.SetValue(RunValueName, $"\"{newExePath}\" --minimized", RegistryValueKind.String);
        }
        catch { /* ignore */ }
    }

    private static void StopOtherRunningInstances(string? installedExePath)
    {
        int myPid = Environment.ProcessId;
        try
        {
            foreach (var proc in Process.GetProcessesByName("WinPulseOptimizer"))
            {
                using (proc)
                {
                    if (proc.Id == myPid) continue;
                    try
                    {
                        var path = proc.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(installedExePath) ||
                            string.Equals(Path.GetFullPath(path ?? ""), installedExePath, StringComparison.OrdinalIgnoreCase))
                        {
                            proc.Kill(entireProcessTree: false);
                            proc.WaitForExit(3000);
                        }
                    }
                    catch { /* ignore access denied */ }
                }
            }
        }
        catch { /* ignore */ }
    }

    private static void ScheduleSelfBinaryCleanup(string exePath, string installDir)
    {
        try
        {
            // 僅刪除明確的 WinPulseOptimizer.exe 並嘗試移除空目錄（rmdir 不帶 /s，若目錄仍有其他檔案會安全保留）
            string safeExe = exePath.Replace("\"", "");
            string safeDir = installDir.Replace("\"", "");
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c ping 127.0.0.1 -n 2 >nul & del /f /q \"{safeExe}\" >nul 2>&1 & rmdir \"{safeDir}\" >nul 2>&1",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var _ = Process.Start(psi);
        }
        catch { /* ignore */ }
    }

    private static int CopyDirectoryMerge(string sourceDir, string destDir)
    {
        int count = 0;
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith(".write_probe_", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;

            var destFile = Path.Combine(destDir, name);
            File.Copy(file, destFile, overwrite: true);
            count++;
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var dirInfo = new DirectoryInfo(subDir);
            if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;

            var name = dirInfo.Name;
            count += CopyDirectoryMerge(subDir, Path.Combine(destDir, name));
        }

        return count;
    }

    private static bool TryWriteProbe(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".winpulse_install_probe_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void DeleteFileSafe(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { /* ignore */ }
    }

    private static void TryRemoveEmptyDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir, recursive: false);
        }
        catch { /* ignore */ }
    }

    // ==================== 原生 Windows Shell COM 捷徑建立（零外部腳本） ====================
    public static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory, string description)
    {
        var dir = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(targetPath);
            link.SetWorkingDirectory(workingDirectory);
            link.SetDescription(description);
            link.SetIconLocation(targetPath, 0);

            var persist = (IPersistFile)link;
            persist.Save(shortcutPath, false);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
