using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class SoftwareUninstallerService
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly string[] UserAssistGuids =
    [
        "{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}", // Executable runs
        "{F4E57C4B-2036-45F0-A9AB-443BCFE33D9F}"  // Shortcut (.lnk) launches
    ];

    private static readonly HashSet<string> GenericExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup.exe", "update.exe", "updater.exe", "launcher.exe", "unins000.exe",
        "uninstall.exe", "msiexec.exe", "install.exe", "installer.exe", "bootstrapper.exe",
        "helper.exe", "crashhandler.exe", "crashpad_handler.exe", "cmd.exe", "powershell.exe",
        "rundll32.exe", "regsvr32.exe", "java.exe", "javaw.exe", "python.exe", "node.exe", "dotnet.exe"
    };

    private static readonly Regex KnownFolderPrefixRegex = new(
        @"^(\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\})\\",
        RegexOptions.Compiled);

    private static readonly Regex MsiExecInstallSwitchRegex = new(
        @"(?i)(^|\s)[/-]i(?=\s|\{|""|$)",
        RegexOptions.Compiled);

    private static readonly Regex CommandExecutableExtRegex = new(
        @"(?i)\.(?:exe|msi|bat|cmd)(?=\s|$)",
        RegexOptions.Compiled);

    private static readonly string[] CoreRuntimeKeywords =
    [
        "Visual C++", "Redistributable", ".NET Runtime", ".NET Desktop Runtime", ".NET SDK",
        "ASP.NET Core", "Windows Desktop Runtime", "Windows App Runtime", "WebView2 Runtime",
        "DirectX", "Vulkan Run Time", "OpenAL", "PhysX", "CUDA",
        "Graphics Driver", "Display Driver", "Chipset", "Audio Driver", "Ethernet", "Wi-Fi Driver",
        "Realtek", "Intel(R) Management", "AMD Software", "NVIDIA Graphics", "Microsoft Edge WebView2"
    ];

    private static readonly string[] BloatOrTrialKeywords =
    [
        "McAfee", "WebAdvisor", "WildTangent", "Bonjour", "Bing Bar", "Ask Toolbar",
        "Yahoo Toolbar", "Segurazo", "ByteFence", "Driver Booster", "Driver Easy",
        "PC App Store", "Opera GX", "CCleaner Browser", "Norton Security Scan",
        "Avast Secure Browser", "AVG Secure Browser"
    ];

    private sealed class UsageIndex
    {
        public Dictionary<string, DateTime> ByExeName { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DateTime> ByTruncatedExePrefix { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string FullPath, DateTime LastRun)> ByFullPath { get; } = [];
        public List<(string ShortcutName, DateTime LastRun)> ByShortcutName { get; } = [];
    }

    public Task<List<InstalledSoftwareItem>> LoadInstalledProgramsAsync(Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            var usage = BuildUsageIndex();
            var list = new List<InstalledSoftwareItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ReadRegistryRoot(RegistryHive.LocalMachine, RegistryView.Registry64, "全系統 64位元", usage, list, seen);
            ReadRegistryRoot(RegistryHive.LocalMachine, RegistryView.Registry32, "全系統 32位元", usage, list, seen);
            ReadRegistryRoot(RegistryHive.CurrentUser, RegistryView.Registry64, "目前使用者", usage, list, seen);

            var sorted = list.OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            int suggested = sorted.Count(i => i.IsSuggestedToReview);
            int matchedUsage = sorted.Count(i => i.LastUsedTime.HasValue);
            log?.Invoke($"已載入 {sorted.Count} 款已安裝程式（對應到 {matchedUsage} 款開啟時間紀錄，標出 {suggested} 款建議檢視項目）。");
            return sorted;
        });
    }

    private static bool IsGenericOrUninstallerExe(string exeName) =>
        string.IsNullOrWhiteSpace(exeName) ||
        exeName.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
        GenericExeNames.Contains(exeName);

    private static string ExpandKnownFolderPrefix(string decodedPath, Dictionary<Guid, string?> guidCache)
    {
        var match = KnownFolderPrefixRegex.Match(decodedPath);
        if (!match.Success)
            return decodedPath;

        if (!Guid.TryParse(match.Groups[1].Value, out var folderGuid))
            return decodedPath;

        if (!guidCache.TryGetValue(folderGuid, out var resolved))
        {
            resolved = DuplicateAndEmptyCleanerService.TryGetKnownFolderPath(folderGuid);
            guidCache[folderGuid] = resolved;
        }

        if (string.IsNullOrWhiteSpace(resolved))
            return decodedPath;

        return resolved.TrimEnd('\\') + "\\" + decodedPath[match.Length..];
    }

    private static UsageIndex BuildUsageIndex()
    {
        var idx = new UsageIndex();
        var guidCache = new Dictionary<Guid, string?>();

        // 1. 讀取 Windows Explorer UserAssist（ROT13 編碼 + Offset 60 FILETIME，免管理員權限）
        foreach (var guid in UserAssistGuids)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{guid}\Count", writable: false);
                if (key is null) continue;

                foreach (var encodedName in key.GetValueNames())
                {
                    if (key.GetValue(encodedName) is not byte[] bytes || bytes.Length < 68)
                        continue;

                    long ft = BitConverter.ToInt64(bytes, 60);
                    if (ft <= 0) continue;

                    DateTime dt;
                    try { dt = DateTime.FromFileTime(ft); }
                    catch { continue; }
                    if (dt.Year < 2005 || dt > DateTime.Now.AddDays(2)) continue;

                    string decoded = ExpandKnownFolderPrefix(DecodeRot13(encodedName), guidCache);
                    if (decoded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        var fileName = Path.GetFileName(decoded);
                        if (!IsGenericOrUninstallerExe(fileName))
                            UpdateLatest(idx.ByExeName, fileName, dt);
                        idx.ByFullPath.Add((decoded, dt));
                    }
                    else if (decoded.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        var lnkName = Path.GetFileNameWithoutExtension(decoded);
                        if (!string.IsNullOrWhiteSpace(lnkName))
                            idx.ByShortcutName.Add((lnkName, dt));
                    }
                }
            }
            catch { /* ignore */ }
        }

        // 2. 補充讀取 Windows Prefetch（管理員模式下可用，精準捕捉 CLI/背景與各類執行檔，含 29 字元截斷處理）
        try
        {
            var prefetchDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
            if (Directory.Exists(prefetchDir))
            {
                foreach (var pf in Directory.EnumerateFiles(prefetchDir, "*.pf"))
                {
                    try
                    {
                        var fi = new FileInfo(pf);
                        var nameNoExt = Path.GetFileNameWithoutExtension(fi.Name);
                        var dashIdx = nameNoExt.LastIndexOf('-');
                        if (dashIdx <= 0) continue;
                        var exePart = nameNoExt[..dashIdx];
                        if (exePart.EndsWith(".EXE", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!IsGenericOrUninstallerExe(exePart))
                                UpdateLatest(idx.ByExeName, exePart, fi.LastWriteTime);
                        }
                        else if (exePart.Length == 29)
                        {
                            // Prefetch truncates executable names exceeding 29 characters (dropping .EXE)
                            UpdateLatest(idx.ByTruncatedExePrefix, exePart, fi.LastWriteTime);
                        }
                    }
                    catch { /* skip */ }
                }
            }
        }
        catch { /* non-admin safely skips Prefetch */ }

        return idx;
    }

    private static void UpdateLatest(Dictionary<string, DateTime> dict, string key, DateTime dt)
    {
        if (!dict.TryGetValue(key, out var existing) || dt > existing)
            dict[key] = dt;
    }

    private static bool TryLookupExeUsage(UsageIndex usage, string exeName, out DateTime dt)
    {
        if (IsGenericOrUninstallerExe(exeName))
        {
            dt = default;
            return false;
        }

        if (usage.ByExeName.TryGetValue(exeName, out dt))
            return true;

        if (exeName.Length > 29 && usage.ByTruncatedExePrefix.TryGetValue(exeName[..29], out dt))
            return true;

        dt = default;
        return false;
    }

    private static string ExtractIconFilePath(string displayIcon)
    {
        var trimmed = displayIcon.Trim();
        int lastComma = trimmed.LastIndexOf(',');
        if (lastComma > 0)
        {
            var suffix = trimmed[(lastComma + 1)..].Trim().Trim('"');
            if (int.TryParse(suffix, out _))
                trimmed = trimmed[..lastComma];
        }
        return Environment.ExpandEnvironmentVariables(trimmed.Trim().Trim('"'));
    }

    private static string DecodeRot13(string input)
    {
        var chars = input.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c is >= 'A' and <= 'Z') chars[i] = (char)(((c - 'A' + 13) % 26) + 'A');
            else if (c is >= 'a' and <= 'z') chars[i] = (char)(((c - 'a' + 13) % 26) + 'a');
        }
        return new string(chars);
    }

    private static DateTime? ResolveLastUsedTime(
        string displayName,
        string installLocation,
        string displayIcon,
        UsageIndex usage)
    {
        DateTime? best = null;
        void Consider(DateTime dt)
        {
            if (!best.HasValue || dt > best.Value) best = dt;
        }

        // A. 從 DisplayIcon 抓主程式 exe 名稱（命中率極高）
        if (!string.IsNullOrWhiteSpace(displayIcon))
        {
            var iconPath = ExtractIconFilePath(displayIcon);
            if (iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var exeName = Path.GetFileName(iconPath);
                if (TryLookupExeUsage(usage, exeName, out var dt))
                    Consider(dt);
            }
        }

        // B. 比對安裝目錄路徑下的執行紀錄
        if (!string.IsNullOrWhiteSpace(installLocation) && installLocation.Length >= 6)
        {
            var normDir = installLocation.TrimEnd('\\') + "\\";
            foreach (var (fullPath, dt) in usage.ByFullPath)
            {
                if (fullPath.StartsWith(normDir, StringComparison.OrdinalIgnoreCase))
                {
                    var fn = Path.GetFileName(fullPath);
                    if (!fn.StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
                        !fn.Equals("uninstall.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        Consider(dt);
                    }
                }
            }

            // 檢查安裝目錄頂層的 exe 檔名是否在 Prefetch / UserAssist 中
            if (!best.HasValue && Directory.Exists(installLocation))
            {
                try
                {
                    foreach (var exeFile in Directory.EnumerateFiles(installLocation, "*.exe", SearchOption.TopDirectoryOnly).Take(10))
                    {
                        var fn = Path.GetFileName(exeFile);
                        if (TryLookupExeUsage(usage, fn, out var dt))
                            Consider(dt);
                    }
                }
                catch { /* ignore */ }
            }
        }

        // C. 比對捷徑名稱（.lnk，避免 3 字元前綴誤配）
        if (!best.HasValue && displayName.Length >= 4)
        {
            var cleanDisplay = displayName.Split('(')[0].Trim();
            if (cleanDisplay.Length >= 4)
            {
                foreach (var (lnkName, dt) in usage.ByShortcutName)
                {
                    if (lnkName.Length < 4) continue;
                    if (lnkName.Equals(cleanDisplay, StringComparison.OrdinalIgnoreCase) ||
                        cleanDisplay.StartsWith(lnkName + " ", StringComparison.OrdinalIgnoreCase) ||
                        lnkName.StartsWith(cleanDisplay + " ", StringComparison.OrdinalIgnoreCase))
                    {
                        Consider(dt);
                    }
                }
            }
        }

        return best;
    }

    private static (int Priority, string Label, string Color, string Reason) EvaluateRemovalAdvice(
        string displayName,
        string publisher,
        long sizeKb,
        DateTime? installDate,
        DateTime? lastUsed)
    {
        // 1. 優先保護核心執行期與驅動程式
        if (CoreRuntimeKeywords.Any(k => displayName.Contains(k, StringComparison.OrdinalIgnoreCase)))
        {
            return (-1, "核心保留", "#10B981",
                "屬於系統、遊戲或開發工具相依的核心執行期／驅動元件，建議保留以免其他軟體無法正常啟動。");
        }

        // 2. 常見推廣／試用／冗餘輔助軟體
        if (BloatOrTrialKeywords.Any(k =>
            displayName.Contains(k, StringComparison.OrdinalIgnoreCase) ||
            publisher.Contains(k, StringComparison.OrdinalIgnoreCase)))
        {
            return (2, "建議移除", "#EF4444",
                "屬於常見預載推廣、工具列或重複性輔助軟體；若非您主動安裝使用，建議移除以減少背景佔用與彈窗干擾。");
        }

        // 3. 超過 90 天未開啟
        if (lastUsed.HasValue)
        {
            var unusedDays = (int)(DateTime.Now - lastUsed.Value).TotalDays;
            if (unusedDays >= 90)
            {
                var sizeHint = sizeKb > 0 ? $"，目前佔用 {CleanupItem.FormatBytes(sizeKb * 1024L)}" : "";
                return (1, "可考慮移除", "#F59E0B",
                    $"距上次開啟已超過 {unusedDays} 天{sizeHint}。若近期已不再使用，可安全移除以釋放磁碟空間。");
            }
        }

        // 4. 超過 1 GB 的大型軟體且近 30 天無開啟紀錄
        if (sizeKb >= 1024L * 1024L && (!lastUsed.HasValue || (DateTime.Now - lastUsed.Value).TotalDays >= 30))
        {
            return (1, "體積龐大", "#F59E0B",
                $"佔用空間達 {CleanupItem.FormatBytes(sizeKb * 1024L)} 且近期未見開啟紀錄。若為已破關遊戲或舊大型軟體，可檢視移除釋放空間。");
        }

        // 5. 安裝超過 180 天、佔用超過 100 MB 且完全無近期啟動紀錄
        if (!lastUsed.HasValue && installDate.HasValue && (DateTime.Now - installDate.Value).TotalDays >= 180 && sizeKb >= 100L * 1024L)
        {
            return (1, "長期未用", "#F59E0B",
                $"安裝已超過半年（{installDate.Value:yyyy-MM-dd}）、佔用 {CleanupItem.FormatBytes(sizeKb * 1024L)} 且系統無近期開啟紀錄，建議確認是否仍需保留。");
        }

        return (0, "", "Transparent", "一般正常應用程式，目前無特殊移除建議。");
    }

    private static void ReadRegistryRoot(
        RegistryHive hive,
        RegistryView view,
        string scopeLabel,
        UsageIndex usage,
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

                    var noRemove = appKey.GetValue("NoRemove");
                    if (noRemove is int nr && nr == 1) continue;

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
                    var dedupKey = $"{displayName}|{version}|{scopeLabel}";
                    if (!seen.Add(dedupKey)) continue;

                    var publisher = appKey.GetValue("Publisher")?.ToString()?.Trim() ?? "";
                    var rawInstallLoc = appKey.GetValue("InstallLocation")?.ToString()?.Trim().Trim('"') ?? "";
                    var installLocation = string.IsNullOrWhiteSpace(rawInstallLoc)
                        ? ""
                        : Environment.ExpandEnvironmentVariables(rawInstallLoc);
                    bool hasInstallLocation = !string.IsNullOrWhiteSpace(installLocation) && Directory.Exists(installLocation);
                    var displayIcon = appKey.GetValue("DisplayIcon")?.ToString()?.Trim() ?? "";
                    var dateRaw = appKey.GetValue("InstallDate")?.ToString()?.Trim() ?? "";
                    var (dateParsed, dateFmt) = ParseInstallDate(dateRaw);

                    long sizeKb = 0;
                    var rawSize = appKey.GetValue("EstimatedSize");
                    if (rawSize is int iSize && iSize > 0) sizeKb = iSize;
                    else if (rawSize is long lSize && lSize > 0) sizeKb = lSize;

                    var lastUsed = ResolveLastUsedTime(displayName, installLocation, displayIcon, usage);
                    var (priority, badgeLabel, badgeColor, reason) =
                        EvaluateRemovalAdvice(displayName, publisher, sizeKb, dateParsed, lastUsed);

                    list.Add(new InstalledSoftwareItem
                    {
                        DisplayName = displayName,
                        Publisher = publisher,
                        DisplayVersion = version,
                        InstallDateRaw = dateRaw,
                        InstallDateFormatted = dateFmt,
                        LastUsedTime = lastUsed,
                        EstimatedSizeKb = sizeKb,
                        InstallLocation = installLocation,
                        HasInstallLocation = hasInstallLocation,
                        UninstallCommand = uninstallCmd,
                        ScopeLabel = scopeLabel,
                        RegistryHive = hive,
                        RegistryView = view,
                        RegistrySubKeyName = subName,
                        RemovalPriority = priority,
                        AdviceBadgeLabel = badgeLabel,
                        AdviceBadgeColor = badgeColor,
                        AdviceReason = reason
                    });
                }
                catch { /* skip broken entry */ }
            }
        }
        catch { /* ignore inaccessible root */ }
    }

    private static (DateTime? Parsed, string Formatted) ParseInstallDate(string raw)
    {
        if (raw.Length == 8 &&
            int.TryParse(raw[..4], out var y) &&
            int.TryParse(raw.Substring(4, 2), out var m) &&
            int.TryParse(raw.Substring(6, 2), out var d) &&
            y is >= 1995 and <= 2100 && m is >= 1 and <= 12 && d is >= 1 and <= 31)
        {
            try
            {
                var dt = new DateTime(y, m, d);
                return (dt, $"{y:0000}-{m:00}-{d:00}");
            }
            catch { }
        }
        return (null, "未知日期");
    }

    public async Task<(bool Launched, List<string> LeftoverDirs)> UninstallAsync(
        InstalledSoftwareItem item,
        bool dryRun,
        Action<string>? log = null)
    {
        if (dryRun)
        {
            var (previewFile, previewArgs) = ParseCommandLine(item.UninstallCommand);
            log?.Invoke($"[模擬預覽] 將啟動「{item.DisplayName}」官方解除安裝程式：{previewFile} {previewArgs}".Trim());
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

            // Wait briefly for child uninstaller / registry flush, then verify the uninstall key is actually gone
            await Task.Delay(400);
            if (IsUninstallKeyStillPresent(item))
            {
                log?.Invoke($"[殘留檢查] 「{item.DisplayName}」的系統安裝登錄項仍存在（可能已取消解除安裝或子程序仍在執行），安全略過殘留目錄清理。");
                return (true, []);
            }

            var leftovers = await Task.Run(() => FindSafeLeftovers(item));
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

    private static bool IsUninstallKeyStillPresent(InstalledSoftwareItem item)
    {
        if (string.IsNullOrWhiteSpace(item.RegistrySubKeyName))
            return true;

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(item.RegistryHive, item.RegistryView);
            using var key = baseKey.OpenSubKey($@"{UninstallPath}\{item.RegistrySubKeyName}", writable: false);
            return key is not null;
        }
        catch
        {
            return true; // Conservative on access error
        }
    }

    private static List<string> FindSafeLeftovers(InstalledSoftwareItem item)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(item.InstallLocation)) return results;

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(item.InstallLocation).Trim().Trim('"');
            var full = Path.GetFullPath(expanded).TrimEnd('\\');

            // 1. Block ALL drive roots (C:, D:, E:, etc.) and UNC paths
            if (full.StartsWith(@"\\", StringComparison.Ordinal))
                return results;

            var driveRoot = Path.GetPathRoot(full)?.TrimEnd('\\');
            if (string.IsNullOrEmpty(driveRoot) || full.Equals(driveRoot, StringComparison.OrdinalIgnoreCase))
                return results;

            // 2. Require directory depth >= 3 (e.g. C:\Program Files\MyApp -> ["C:", "Program Files", "MyApp"])
            // Blocks shallow shared roots like D:\Games, C:\Users, C:\ProgramData, C:\Program Files
            var segments = full.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 3)
                return results;

            // 3. Block ALL Environment.SpecialFolder paths (and any path that is an ancestor of a SpecialFolder)
            var forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sf in Enum.GetValues<Environment.SpecialFolder>())
            {
                try
                {
                    var p = Environment.GetFolderPath(sf);
                    if (!string.IsNullOrWhiteSpace(p))
                        forbidden.Add(Path.GetFullPath(p).TrimEnd('\\'));
                }
                catch { /* ignore unsupported special folder */ }
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
                forbidden.Add(Path.GetFullPath(Path.Combine(localAppData, "Programs")).TrimEnd('\\'));

            var fullWithSep = full + "\\";
            foreach (var f in forbidden)
            {
                if (full.Equals(f, StringComparison.OrdinalIgnoreCase) ||
                    f.StartsWith(fullWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    return results;
                }
            }

            // 4. Do not touch reparse points / junctions
            if (!Directory.Exists(full))
                return results;
            var di = new DirectoryInfo(full);
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                return results;

            // 5. Block any folder still referenced by another installed program (exact match or shared parent directory)
            if (IsReferencedByOtherInstalledApp(full))
                return results;

            results.Add(full);
        }
        catch { /* ignore */ }

        return results;
    }

    private static bool IsReferencedByOtherInstalledApp(string candidateNormalizedNoSlash)
    {
        var candidatePrefix = candidateNormalizedNoSlash + "\\";
        (RegistryHive Hive, RegistryView View)[] roots =
        [
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64)
        ];

        foreach (var (hive, view) in roots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(UninstallPath, writable: false);
                if (root is null) continue;

                foreach (var subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = root.OpenSubKey(subName, writable: false);
                        var rawLoc = appKey?.GetValue("InstallLocation")?.ToString()?.Trim().Trim('"');
                        if (string.IsNullOrWhiteSpace(rawLoc)) continue;

                        var otherFull = Path.GetFullPath(Environment.ExpandEnvironmentVariables(rawLoc)).TrimEnd('\\');
                        if (otherFull.Equals(candidateNormalizedNoSlash, StringComparison.OrdinalIgnoreCase) ||
                            otherFull.StartsWith(candidatePrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    catch { /* skip broken entry */ }
                }
            }
            catch { /* ignore */ }
        }

        return false;
    }

    private static (string FileName, string Arguments) ParseCommandLine(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());

        string fileName;
        string arguments;

        if (command.StartsWith('"'))
        {
            var endQuote = command.IndexOf('"', 1);
            if (endQuote > 1)
            {
                fileName = command[1..endQuote].Trim();
                arguments = command[(endQuote + 1)..].Trim();
            }
            else
            {
                fileName = command.Trim('"');
                arguments = "";
            }
        }
        else
        {
            var extMatch = CommandExecutableExtRegex.Match(command);
            if (extMatch.Success)
            {
                int split = extMatch.Index + extMatch.Length;
                fileName = command[..split].Trim();
                arguments = split < command.Length ? command[split..].Trim() : "";
            }
            else
            {
                var firstSpace = command.IndexOf(' ');
                if (firstSpace > 0)
                {
                    fileName = command[..firstSpace].Trim();
                    arguments = command[(firstSpace + 1)..].Trim();
                }
                else
                {
                    fileName = command;
                    arguments = "";
                }
            }
        }

        // Handle bare .msi path by launching msiexec /x
        if (fileName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            var extra = string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments;
            return ("msiexec.exe", $"/X \"{fileName}\"{extra}");
        }

        // Fix MsiExec /I or -I -> /X (for both bare msiexec and full path C:\Windows\System32\msiexec.exe)
        var exeBaseName = Path.GetFileName(fileName.Trim('"'));
        if (exeBaseName.Equals("msiexec", StringComparison.OrdinalIgnoreCase) ||
            exeBaseName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
        {
            arguments = MsiExecInstallSwitchRegex.Replace(arguments, "$1/X");
        }

        return (fileName, arguments);
    }

    public static void OpenInstallFolder(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }
}
