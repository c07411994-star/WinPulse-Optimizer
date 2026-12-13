using System.IO;
using System.Runtime.InteropServices;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class CleanupService
{
    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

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
                Title = "Edge / Chrome 網頁暫存快取",
                Description = "僅清除網頁暫存檔（Cache_Data），絕不刪除書籤、密碼、瀏覽紀錄與登入狀態。",
                TargetPathDisplay = "Edge & Chrome Default\\Cache\\Cache_Data",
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

    private static List<(string Dir, string Pattern)> ResolveTargets(string id)
    {
        var userTemp = Path.GetTempPath();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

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
            "browser_cache" =>
            [
                (Path.Combine(localAppData, "Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data"), "*"),
                (Path.Combine(localAppData, "Google", "Chrome", "User Data", "Default", "Cache", "Cache_Data"), "*")
            ],
            _ => []
        };
    }

    public Task ScanAsync(IEnumerable<CleanupItem> items, Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            foreach (var item in items)
            {
                if (item.Id == "recycle_bin")
                {
                    item.SizeBytes = 0;
                    item.FileCount = 0;
                    item.StatusText = "就緒（執行時清空）";
                    continue;
                }

                long totalSize = 0;
                int totalCount = 0;

                foreach (var (dir, pattern) in ResolveTargets(item.Id))
                {
                    if (!Directory.Exists(dir)) continue;
                    ScanDirectorySafe(dir, pattern, ref totalSize, ref totalCount);
                }

                item.SizeBytes = totalSize;
                item.FileCount = totalCount;
                item.StatusText = totalCount > 0 ? $"發現 {totalCount:N0} 個檔案" : "目前已很乾淨";
            }
            log?.Invoke("完成垃圾與暫存檔空間掃描。");
        });
    }

    public async Task<(long FreedBytes, int DeletedFiles)> CleanAsync(
        IEnumerable<CleanupItem> selectedItems,
        bool dryRun,
        Action<string>? log = null)
    {
        long totalFreed = 0;
        int totalDeleted = 0;

        foreach (var item in selectedItems)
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
                    log?.Invoke("[模擬預覽] 將清空 Windows 資源回收筒。");
                    item.StatusText = "模擬預覽完成";
                }
                else
                {
                    var hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                    log?.Invoke(hr == 0 ? "[完成] 已清空資源回收筒。" : "[提示] 資源回收筒已為空或部分項目無法清空。");
                    item.StatusText = "已清空";
                }
                continue;
            }

            bool stoppedWuauserv = false;
            if (item.Id == "win_update_cache" && !dryRun && ProcessRunner.IsAdministrator())
            {
                log?.Invoke("暫停 Windows Update 服務以釋放快取鎖定...");
                await ProcessRunner.RunAsync("net.exe", "stop wuauserv");
                stoppedWuauserv = true;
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
                    item.SizeBytes = Math.Max(0, item.SizeBytes - itemFreed);
                    item.FileCount = Math.Max(0, item.FileCount - itemDeleted);
                    item.StatusText = $"已釋放 {CleanupItem.FormatBytes(itemFreed)}";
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

            if (!dryRun && pattern == "*")
            {
                foreach (var subDir in Directory.EnumerateDirectories(rootDir))
                {
                    try
                    {
                        Directory.Delete(subDir, true);
                    }
                    catch { /* subdir has locked file -> skip */ }
                }
            }
        }
        catch { /* ignore inaccessible dir */ }
    }
}
