using System.Diagnostics;
using System.IO;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class LargeFileScannerService
{
    private static readonly HashSet<string> ExcludedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "WinSxS", "WindowsApps", "Recovery", "Config.Msi"
    };

    public Task<List<LargeFileItem>> ScanLargeFilesAsync(
        string scopeKey,
        long minBytes,
        int maxResults = 25,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var roots = ResolveRoots(scopeKey);
            var candidates = new List<LargeFileItem>();
            var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                ScanDirectoryRecursive(root, minBytes, candidates, visitedPaths, ct);
            }

            ct.ThrowIfCancellationRequested();

            var top = candidates
                .OrderByDescending(f => f.SizeBytes)
                .Take(maxResults)
                .ToList();

            log?.Invoke($"大檔案分析完成（門檻 {CleanupItem.FormatBytes(minBytes)}）：找到 {candidates.Count:N0} 個符合檔案，顯示前 {top.Count} 大檔案。");
            return top;
        });
    }

    private static List<string> ResolveRoots(string scopeKey)
    {
        if (scopeKey == "user_folders")
        {
            return DuplicateAndEmptyCleanerService.NormalizeAndPruneRoots(
            [
                DuplicateAndEmptyCleanerService.GetDownloadsFolderPath(),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            ]);
        }

        return DuplicateAndEmptyCleanerService.NormalizeAndPruneRoots([scopeKey]);
    }

    private static void ScanDirectoryRecursive(
        string dir,
        long minBytes,
        List<LargeFileItem> results,
        HashSet<string> visitedPaths,
        CancellationToken ct)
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
                    // Skip OneDrive / cloud placeholders and reparse points so 0-byte cloud files aren't misreported as huge local files
                    if ((fi.Attributes & DuplicateAndEmptyCleanerService.CloudPlaceholderMask) != 0)
                        continue;

                    if (fi.Length >= minBytes)
                    {
                        var canonical = Path.GetFullPath(fi.FullName);
                        if (!visitedPaths.Add(canonical))
                            continue;

                        results.Add(new LargeFileItem
                        {
                            FileName = fi.Name,
                            FullPath = canonical,
                            DirectoryPath = fi.DirectoryName ?? "",
                            SizeBytes = fi.Length,
                            LastModified = fi.LastWriteTime
                        });
                    }
                }
                catch { /* skip inaccessible */ }
            }

            foreach (var subDir in Directory.EnumerateDirectories(dir))
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    var di = new DirectoryInfo(subDir);
                    if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) continue;
                    if (ExcludedDirNames.Contains(di.Name)) continue;
                    ScanDirectoryRecursive(subDir, minBytes, results, visitedPaths, ct);
                }
                catch { /* skip */ }
            }
        }
        catch { /* ignore inaccessible dir */ }
    }

    public static void RevealInExplorer(string fullPath)
    {
        if (!File.Exists(fullPath)) return;
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
    }
}
