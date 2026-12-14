using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class CleanupService
{
    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    public List<CleanupItem> CreateDefaultItems()
    {
        var userTemp = Path.GetTempPath();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        return
        [
            new CleanupItem
            {
                Id = "user_temp",
                Title = "使用者暫存檔 (%TEMP%)",
                Description = "應用程式安裝與執行期間產生的暫存垃圾檔，正在使用中的檔案會自動略過。",
                TargetPathDisplay = userTemp,
                RequiresAdmin = false,
                IncludeInOneClick = true,
                IsSelected = true
            },
            new CleanupItem
            {
                Id = "win_temp",
                Title = "Windows 系統暫存檔",
                Description = "系統層級暫存檔與舊安裝殘留檔案。",
                TargetPathDisplay = Path.Combine(winDir, "Temp"),
                RequiresAdmin = true,
                IncludeInOneClick = true,
                IsSelected = true
            },
            new CleanupItem
            {
                Id = "win_update_cache",
                Title = "Windows Update 下載快取",
                Description = "已完成安裝的 Windows 更新下載殘留檔，清理可安全釋放數百 MB 至數 GB 空間。",
                TargetPathDisplay = Path.Combine(winDir, "SoftwareDistribution", "Download"),
                RequiresAdmin = true,
                IncludeInOneClick = true,
                IsSelected = true
            },
            new CleanupItem
            {
                Id = "thumbnail_cache",
                Title = "檔案總管縮圖快取",
                Description = "舊圖片與影片預覽縮圖資料庫，清除後系統會自動重新建立最新縮圖。",
                TargetPathDisplay = Path.Combine(localAppData, "Microsoft", "Windows", "Explorer"),
                RequiresAdmin = false,
                IncludeInOneClick = true,
                IsSelected = true
            },
            new CleanupItem
            {
                Id = "wer_dumps",
                Title = "Windows 錯誤報告與當機傾印檔",
                Description = "應用程式錯誤紀錄與診斷傾印檔，清理不會影響系統穩定度。",
                TargetPathDisplay = Path.Combine(programData, "Microsoft", "Windows", "WER"),
                RequiresAdmin = true,
                IncludeInOneClick = true,
                IsSelected = true
            },
            new CleanupItem
            {
                Id = "d3d_cache",
                Title = "DirectX 著色器快取",
                Description = "遊戲與圖形介面舊版著色器快取，有助修復部分顯示異常並釋放空間。",
                TargetPathDisplay = Path.Combine(localAppData, "D3DSCache"),
                RequiresAdmin = false,
                IncludeInOneClick = false,
                IsSelected = false
            },
            new CleanupItem
            {
                Id = "browser_cache",
                Title = "Edge / Chrome / Brave 網頁暫存快取",
                Description = "清除所有瀏覽器設定檔的 Cache_Data 與 Code Cache，絕不刪除書籤、密碼、瀏覽紀錄與登入狀態。",
                TargetPathDisplay = "Edge / Chrome / Brave（所有設定檔 Cache & Code Cache）",
                RequiresAdmin = false,
                IncludeInOneClick = true,
                IsSelected = true
            },
            new CleanupItem
            {
                Id = "recycle_bin",
                Title = "清空資源回收筒",
                Description = "永久移除所有磁碟機的資源回收筒內容（建議確認無誤後勾選）。",
                TargetPathDisplay = "Windows 資源回收筒",
                RequiresAdmin = false,
                IncludeInOneClick = false,
                IsSelected = false
            }
        ];
    }

    private static List<(string Dir, string Pattern)> EnumerateChromiumCacheDirs(string userDataRoot)
    {
        var results = new List<(string Dir, string Pattern)>();
        if (!Directory.Exists(userDataRoot))
            return results;

        try
        {
            foreach (var profileDir in Directory.EnumerateDirectories(userDataRoot))
            {
                try
                {
                    var di = new DirectoryInfo(profileDir);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if (di.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                        di.Name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                    {
                        var cacheData = Path.Combine(profileDir, "Cache", "Cache_Data");
                        if (Directory.Exists(cacheData))
                            results.Add((cacheData, "*"));

                        var codeCacheJs = Path.Combine(profileDir, "Code Cache", "js");
                        if (Directory.Exists(codeCacheJs))
                            results.Add((codeCacheJs, "*"));
                    }
                }
                catch { /* skip inaccessible profile */ }
            }
        }
        catch { /* ignore */ }

        return results;
    }

    private static List<(string Dir, string Pattern)> ResolveTargets(string id)
    {
        var userTemp = Path.GetTempPath();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        if (id == "browser_cache")
        {
            var browserTargets = new List<(string Dir, string Pattern)>();
            browserTargets.AddRange(EnumerateChromiumCacheDirs(Path.Combine(localAppData, "Microsoft", "Edge", "User Data")));
            browserTargets.AddRange(EnumerateChromiumCacheDirs(Path.Combine(localAppData, "Google", "Chrome", "User Data")));
            browserTargets.AddRange(EnumerateChromiumCacheDirs(Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data")));
            return browserTargets;
        }

        return id switch
        {
            "user_temp" => [(userTemp, "*")],
            "win_temp" => [(Path.Combine(winDir, "Temp"), "*")],
            "win_update_cache" => [(Path.Combine(winDir, "SoftwareDistribution", "Download"), "*")],
            "thumbnail_cache" => [(Path.Combine(localAppData, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db")],
            "wer_dumps" =>
            [
                (Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"), "*"),
                (Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"), "*"),
                (Path.Combine(winDir, "Minidump"), "*")
            ],
            "d3d_cache" => [(Path.Combine(localAppData, "D3DSCache"), "*")],
            _ => []
        };
    }

    private static (long SizeBytes, int ItemCount, bool QuerySucceeded) QueryRecycleBinStats()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0)
            {
                long size = Math.Max(0, info.i64Size);
                int count = (int)Math.Clamp(info.i64NumItems, 0, int.MaxValue);
                return (size, count, true);
            }
        }
        catch { /* ignore */ }
        return (0, 0, false);
    }

    private static void UpdateUiItem(CleanupItem item, long sizeBytes, int fileCount, string statusText)
    {
        void Apply()
        {
            item.SizeBytes = sizeBytes;
            item.FileCount = fileCount;
            item.StatusText = statusText;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.Invoke(Apply);
        else
            Apply();
    }

    public async Task ScanAsync(IEnumerable<CleanupItem> items, Action<string>? log = null)
    {
        // Snapshot the sequence before hopping to background thread to avoid concurrent collection modification
        var snapshot = items.ToList();

        var scanResults = await Task.Run(() =>
        {
            var computed = new List<(CleanupItem Item, long SizeBytes, int FileCount, string StatusText)>(snapshot.Count);
            foreach (var item in snapshot)
            {
                if (item.Id == "recycle_bin")
                {
                    var (rbSize, rbCount, ok) = QueryRecycleBinStats();
                    var rbStatus = !ok
                        ? "就緒（執行時清空）"
                        : (rbCount > 0 ? $"回收筒內含 {rbCount:N0} 個項目" : "資源回收筒目前為空");
                    computed.Add((item, rbSize, rbCount, rbStatus));
                    continue;
                }

                long totalSize = 0;
                int totalCount = 0;

                foreach (var (dir, pattern) in ResolveTargets(item.Id))
                {
                    if (!Directory.Exists(dir)) continue;
                    ScanDirectorySafe(dir, pattern, ref totalSize, ref totalCount);
                }

                var status = totalCount > 0 ? $"發現 {totalCount:N0} 個檔案" : "目前已很乾淨";
                computed.Add((item, totalSize, totalCount, status));
            }
            return computed;
        });

        foreach (var (item, sizeBytes, fileCount, statusText) in scanResults)
        {
            UpdateUiItem(item, sizeBytes, fileCount, statusText);
        }

        log?.Invoke("完成垃圾與暫存檔空間掃描。");
    }

    public async Task<(long FreedBytes, int DeletedFiles)> CleanAsync(
        IEnumerable<CleanupItem> selectedItems,
        bool dryRun,
        Action<string>? log = null)
    {
        var snapshot = selectedItems.ToList();
        long totalFreed = 0;
        int totalDeleted = 0;

        foreach (var item in snapshot)
        {
            if (item.RequiresAdmin && !ProcessRunner.IsAdministrator() && !dryRun)
            {
                log?.Invoke($"[略過] {item.Title} 需要系統管理員權限。");
                item.StatusText = "需管理員權限";
                continue;
            }

            if (item.Id == "recycle_bin")
            {
                if (dryRun)
                {
                    var (rbSize, rbCount, _) = QueryRecycleBinStats();
                    totalFreed += rbSize;
                    totalDeleted += rbCount;
                    log?.Invoke($"[模擬預覽] 將清空 Windows 資源回收筒（約 {CleanupItem.FormatBytes(rbSize)}，{rbCount:N0} 個項目）。");
                    item.StatusText = $"模擬可釋放 {CleanupItem.FormatBytes(rbSize)}";
                }
                else
                {
                    var (beforeSize, beforeCount, _) = QueryRecycleBinStats();
                    var hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                    var (afterSize, afterCount, _) = QueryRecycleBinStats();
                    long freedRb = Math.Max(0, beforeSize - afterSize);
                    int deletedRb = Math.Max(0, beforeCount - afterCount);
                    totalFreed += freedRb;
                    totalDeleted += deletedRb;

                    log?.Invoke(hr == 0
                        ? $"[完成] 已清空資源回收筒（釋放 {CleanupItem.FormatBytes(freedRb)}，清理 {deletedRb:N0} 個項目）。"
                        : "[提示] 資源回收筒已為空或部分項目無法清空。");
                    UpdateUiItem(item, afterSize, afterCount, afterCount == 0 ? "已清空" : $"剩餘 {afterCount:N0} 個項目");
                }
                continue;
            }

            bool stoppedWuauserv = false;
            if (item.Id == "win_update_cache" && !dryRun && ProcessRunner.IsAdministrator())
            {
                log?.Invoke("暫停 Windows Update 服務以釋放快取鎖定...");
                var stopRes = await ProcessRunner.RunAsync("net.exe", "stop wuauserv");
                stoppedWuauserv = stopRes.Success;
            }

            try
            {
                long itemFreed = 0;
                int itemDeleted = 0;

                await Task.Run(() =>
                {
                    foreach (var (dir, pattern) in ResolveTargets(item.Id))
                    {
                        if (!Directory.Exists(dir)) continue;
                        CleanDirectorySafe(dir, pattern, dryRun, ref itemFreed, ref itemDeleted);
                    }
                });

                totalFreed += itemFreed;
                totalDeleted += itemDeleted;

                if (dryRun)
                {
                    log?.Invoke($"[模擬預覽] {item.Title}：預計釋放 {CleanupItem.FormatBytes(itemFreed)}（{itemDeleted:N0} 個檔案）");
                    item.StatusText = $"模擬可釋放 {CleanupItem.FormatBytes(itemFreed)}";
                }
                else
                {
                    log?.Invoke($"[完成] {item.Title}：已釋放 {CleanupItem.FormatBytes(itemFreed)}（清理 {itemDeleted:N0} 個檔案）");
                    UpdateUiItem(
                        item,
                        Math.Max(0, item.SizeBytes - itemFreed),
                        Math.Max(0, item.FileCount - itemDeleted),
                        $"已釋放 {CleanupItem.FormatBytes(itemFreed)}");
                }
            }
            finally
            {
                if (stoppedWuauserv)
                {
                    log?.Invoke("重新啟動 Windows Update 服務...");
                    await ProcessRunner.RunAsync("net.exe", "start wuauserv");
                }
            }
        }

        return (totalFreed, totalDeleted);
    }

    private static void ScanDirectorySafe(string rootDir, string pattern, ref long size, ref int count)
    {
        try
        {
            var rootInfo = new DirectoryInfo(rootDir);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                return;

            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = pattern == "*",
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var filePath in Directory.EnumerateFiles(rootDir, pattern, opts))
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    size += fi.Length;
                    count++;
                }
                catch { /* skip locked */ }
            }
        }
        catch { /* ignore inaccessible dir */ }
    }

    private static void CleanDirectorySafe(string rootDir, string pattern, bool dryRun, ref long freedBytes, ref int deletedFiles)
    {
        try
        {
            var rootInfo = new DirectoryInfo(rootDir);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                return;

            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = pattern == "*",
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var filePath in Directory.EnumerateFiles(rootDir, pattern, opts))
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    long len = fi.Length;
                    if (!dryRun)
                    {
                        if (fi.IsReadOnly) fi.IsReadOnly = false;
                        fi.Delete();
                    }
                    freedBytes += len;
                    deletedFiles++;
                }
                catch { /* file in use -> safely skip */ }
            }

            // NEVER call Directory.Delete(subDir, true): walk bottom-up skipping ReparsePoints and remove only empty dirs
            if (!dryRun && pattern == "*")
            {
                CleanEmptySubdirectoriesBottomUp(rootDir);
            }
        }
        catch { /* ignore inaccessible dir */ }
    }

    private static void CleanEmptySubdirectoriesBottomUp(string dir)
    {
        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(dir))
            {
                try
                {
                    var di = new DirectoryInfo(subDir);
                    if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        continue;

                    CleanEmptySubdirectoriesBottomUp(subDir);

                    if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                    {
                        Directory.Delete(subDir, recursive: false);
                    }
                }
                catch { /* subdir has locked file or is protected -> skip */ }
            }
        }
        catch { /* ignore */ }
    }
}
