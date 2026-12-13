using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class DuplicateAndEmptyCleanerService
{
    private static readonly HashSet<string> ProtectedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData",
        "$Recycle.Bin", "System Volume Information", "Recovery", "WinSxS", "WindowsApps",
        ".git", ".svn", ".hg", "node_modules", ".venv", "venv", "__pycache__", ".vs", "bin", "obj"
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    public static bool MoveToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI)
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    private static List<string> ResolveRoots(string scopePath)
    {
        if (scopePath == "user_folders")
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return
            [
                Path.Combine(profile, "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            ];
        }
        return [scopePath];
    }

    public Task<List<DuplicateFileItem>> ScanDuplicatesAsync(
        string scopePath,
        long minBytes,
        Action<string>? log = null,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var roots = ResolveRoots(scopePath);
            var bySize = new Dictionary<long, List<FileInfo>>();

            onProgress?.Invoke(10, "階段 1/3：依檔案大小快速分組...");
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                CollectFilesBySize(root, minBytes, bySize, ct);
            }

            var sizeGroups = bySize.Values.Where(g => g.Count >= 2).ToList();
            onProgress?.Invoke(40, $"階段 2/3：比對 {sizeGroups.Count} 組同大小檔案前導雜湊...");

            var preHashGroups = new Dictionary<string, List<FileInfo>>();
            foreach (var group in sizeGroups)
            {
                if (ct.IsCancellationRequested) break;
                foreach (var fi in group)
                {
                    var pre = ComputeQuickHash(fi.FullName);
                    if (pre is null) continue;
                    var key = $"{fi.Length}:{pre}";
                    if (!preHashGroups.TryGetValue(key, out var list))
                    {
                        list = [];
                        preHashGroups[key] = list;
                    }
                    list.Add(fi);
                }
            }

            var candidateGroups = preHashGroups.Values.Where(g => g.Count >= 2).ToList();
            var fullHashGroups = new Dictionary<string, List<FileInfo>>();
            int processed = 0;

            foreach (var group in candidateGroups)
            {
                if (ct.IsCancellationRequested) break;
                processed++;
                double pct = 50 + (candidateGroups.Count > 0 ? processed * 45.0 / candidateGroups.Count : 45);
                onProgress?.Invoke(pct, $"階段 3/3：SHA-256 精準驗證 ({processed}/{candidateGroups.Count})...");

                foreach (var fi in group)
                {
                    var sha = ComputeFullSha256(fi.FullName);
                    if (sha is null) continue;
                    if (!fullHashGroups.TryGetValue(sha, out var list))
                    {
                        list = [];
                        fullHashGroups[sha] = list;
                    }
                    list.Add(fi);
                }
            }

            var results = new List<DuplicateFileItem>();
            foreach (var (hash, files) in fullHashGroups.Where(kv => kv.Value.Count >= 2))
            {
                // 保留最舊（或路徑最短）的原檔，其餘列為可移除副本
                var ordered = files
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ThenBy(f => f.FullName.Length)
                    .ToList();

                var original = ordered[0];
                for (int i = 1; i < ordered.Count; i++)
                {
                    var dup = ordered[i];
                    results.Add(new DuplicateFileItem
                    {
                        FileName = dup.Name,
                        DuplicatePath = dup.FullName,
                        OriginalPath = original.FullName,
                        HashShort = hash[..12],
                        SizeBytes = dup.Length,
                        IsSelected = true
                    });
                }
            }

            results = results.OrderByDescending(r => r.SizeBytes).ToList();
            onProgress?.Invoke(100, "重複大檔案掃描完成");
            var totalBytes = results.Sum(r => r.SizeBytes);
            log?.Invoke($"重複大檔案掃描完成：發現 {results.Count} 個重複副本，可安全釋放約 {CleanupItem.FormatBytes(totalBytes)}。");
            return results;
        }, ct);
    }

    public Task<List<EmptyFolderItem>> ScanEmptyFoldersAsync(
        string scopePath,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var roots = ResolveRoots(scopePath);
            var empties = new List<EmptyFolderItem>();

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(root))
                    {
                        if (ct.IsCancellationRequested) break;
                        CheckSubtreeEmpty(sub, empties, ct);
                    }
                }
                catch { /* ignore */ }
            }

            var sorted = empties.OrderBy(e => e.FullPath).ToList();
            log?.Invoke($"空資料夾掃描完成：發現 {sorted.Count} 個可安全清理的空資料夾。");
            return sorted;
        }, ct);
    }

    private static bool CheckSubtreeEmpty(string dirPath, List<EmptyFolderItem> empties, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        try
        {
            var di = new DirectoryInfo(dirPath);
            if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0)
                return false;
            if (ProtectedDirNames.Contains(di.Name) || di.Name.StartsWith('.'))
                return false;

            if (Directory.EnumerateFiles(dirPath).Any())
                return false;

            bool allSubsEmpty = true;
            var subDirs = Directory.EnumerateDirectories(dirPath).ToList();
            foreach (var sub in subDirs)
            {
                if (!CheckSubtreeEmpty(sub, empties, ct))
                    allSubsEmpty = false;
            }

            if (allSubsEmpty)
            {
                // 如果整棵子樹皆空，將最上層空目錄加入清單（避免重複列出巢狀內層）
                empties.RemoveAll(e => e.FullPath.StartsWith(dirPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                empties.Add(new EmptyFolderItem
                {
                    FolderName = di.Name,
                    FullPath = di.FullName,
                    LastModified = di.LastWriteTime,
                    IsSelected = true
                });
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public Task<(int Removed, long FreedBytes)> CleanDuplicatesAsync(
        IEnumerable<DuplicateFileItem> selected,
        bool dryRun,
        Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            int removed = 0;
            long freed = 0;
            foreach (var item in selected)
            {
                if (!File.Exists(item.DuplicatePath)) continue;
                if (dryRun)
                {
                    log?.Invoke($"[模擬預覽] 將移至資源回收筒：{item.DuplicatePath}（{item.SizeFormatted}）");
                    removed++;
                    freed += item.SizeBytes;
                    continue;
                }

                if (MoveToRecycleBin(item.DuplicatePath))
                {
                    removed++;
                    freed += item.SizeBytes;
                    log?.Invoke($"[已移至回收筒] {item.DuplicatePath}（{item.SizeFormatted}）");
                }
                else
                {
                    log?.Invoke($"[略過] 無法移除：{item.DuplicatePath}");
                }
            }
            return (removed, freed);
        });
    }

    public Task<int> CleanEmptyFoldersAsync(
        IEnumerable<EmptyFolderItem> selected,
        bool dryRun,
        Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            int removed = 0;
            foreach (var item in selected)
            {
                if (!Directory.Exists(item.FullPath)) continue;
                if (dryRun)
                {
                    log?.Invoke($"[模擬預覽] 將移除空資料夾至回收筒：{item.FullPath}");
                    removed++;
                    continue;
                }

                if (MoveToRecycleBin(item.FullPath))
                {
                    removed++;
                    log?.Invoke($"[已移除空資料夾] {item.FullPath}");
                }
                else
                {
                    log?.Invoke($"[略過] 無法移除資料夾：{item.FullPath}");
                }
            }
            return removed;
        });
    }

    private static void CollectFilesBySize(string dir, long minBytes, Dictionary<long, List<FileInfo>> bySize, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length < minBytes) continue;
                    if ((fi.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;

                    if (!bySize.TryGetValue(fi.Length, out var list))
                    {
                        list = [];
                        bySize[fi.Length] = list;
                    }
                    list.Add(fi);
                }
                catch { /* skip */ }
            }

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    var di = new DirectoryInfo(sub);
                    if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    if (ProtectedDirNames.Contains(di.Name)) continue;
                    CollectFilesBySize(sub, minBytes, bySize, ct);
                }
                catch { /* skip */ }
            }
        }
        catch { /* ignore */ }
    }

    private static string? ComputeQuickHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[Math.Min(65536, fs.Length)];
            int read = fs.Read(buf, 0, buf.Length);
            return Convert.ToHexString(SHA256.HashData(buf.AsSpan(0, read)));
        }
        catch { return null; }
    }

    private static string? ComputeFullSha256(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(fs));
        }
        catch { return null; }
    }

    public static void RevealPath(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }
}
