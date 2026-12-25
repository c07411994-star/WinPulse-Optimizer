using System.IO;
using System.IO.Enumeration;

namespace WinPulseOptimizer.Services;

/// <summary>
/// 暫存清理共用核心：不跟隨符號連結／接合點、略過使用中檔案，且絕不進入受保護目錄。
/// </summary>
public static class SafeFileCleaner
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly record struct Entry(string FullPath, long Length, FileAttributes Attributes);

    public static (long Bytes, int Files) Scan(string rootDir, string pattern, IReadOnlyList<string> protectedDirs)
    {
        long bytes = 0;
        int files = 0;
        try
        {
            if (!TryNormalizeRoot(rootDir, out var root)) return (0, 0);
            foreach (var entry in Enumerate(root, pattern, EffectiveProtectedDirs(root, protectedDirs)))
            {
                bytes += entry.Length;
                files++;
            }
        }
        catch { /* 目錄於掃描途中消失或無法存取 */ }
        return (bytes, files);
    }

    public static (long Bytes, int Files) Clean(string rootDir, string pattern, IReadOnlyList<string> protectedDirs)
    {
        long bytes = 0;
        int files = 0;
        try
        {
            if (!TryNormalizeRoot(rootDir, out var root)) return (0, 0);
            var skip = EffectiveProtectedDirs(root, protectedDirs);

            foreach (var entry in Enumerate(root, pattern, skip))
            {
                try
                {
                    if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(entry.FullPath, entry.Attributes & ~FileAttributes.ReadOnly);
                    File.Delete(entry.FullPath);
                    bytes += entry.Length;
                    files++;
                }
                catch { /* 使用中或無權限 -> 安全略過 */ }
            }

            // 絕不使用遞迴刪除：由下往上僅移除真正的空目錄
            if (pattern == "*")
                RemoveEmptySubdirectories(root, skip);
        }
        catch { /* 目錄於清理途中消失或無法存取 */ }
        return (bytes, files);
    }

    private static bool TryNormalizeRoot(string rootDir, out string root)
    {
        root = "";
        if (string.IsNullOrWhiteSpace(rootDir)) return false;
        root = Normalize(rootDir);
        var info = new DirectoryInfo(root);
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // 受保護目錄若等於或包含清理根目錄則不適用，否則整個根目錄都會被略過
    private static List<string> EffectiveProtectedDirs(string root, IReadOnlyList<string> protectedDirs) =>
        protectedDirs
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Normalize)
            .Where(p => p.StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
            .ToList();

    private static bool IsProtected(string fullPath, List<string> protectedDirs)
    {
        foreach (var p in protectedDirs)
        {
            if (string.Equals(p, fullPath, PathComparison)) return true;
        }
        return false;
    }

    private static FileSystemEnumerable<Entry> Enumerate(string root, string pattern, List<string> protectedDirs)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = pattern == "*",
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        // 直接取用目錄列舉已回傳的大小與屬性，免去逐檔再查詢一次檔案系統
        return new FileSystemEnumerable<Entry>(
            root,
            static (ref FileSystemEntry e) => new Entry(e.ToFullPath(), e.Length, e.Attributes),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
                !e.IsDirectory && FileSystemName.MatchesSimpleExpression(pattern, e.FileName),
            ShouldRecursePredicate = (ref FileSystemEntry e) =>
                protectedDirs.Count == 0 || !IsProtected(e.ToFullPath(), protectedDirs)
        };
    }

    private static void RemoveEmptySubdirectories(string dir, List<string> protectedDirs)
    {
        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(dir))
            {
                try
                {
                    if (IsProtected(subDir, protectedDirs)) continue;
                    if ((File.GetAttributes(subDir) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        continue;

                    RemoveEmptySubdirectories(subDir, protectedDirs);
                    if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                        Directory.Delete(subDir, recursive: false);
                }
                catch { /* 使用中或受保護 -> 略過 */ }
            }
        }
        catch { /* 無法存取 -> 略過 */ }
    }
}
