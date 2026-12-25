using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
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

    // OneDrive / Cloud Files placeholder flags: skip so scanning/hashing never triggers mass downloads
    internal const FileAttributes CloudPlaceholderMask =
        FileAttributes.ReparsePoint |
        FileAttributes.Offline |
        (FileAttributes)0x00400000 | // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
        (FileAttributes)0x00040000;  // FILE_ATTRIBUTE_RECALL_ON_OPEN

    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly Guid ClsidFileOperation = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    private static readonly Guid IidIShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    private const uint FOF_SILENT = 0x00000004;
    private const uint FOF_NOCONFIRMATION = 0x00000010;
    private const uint FOF_ALLOWUNDO = 0x00000040;
    private const uint FOF_NOERRORUI = 0x00000400;
    private const uint FOF_WANTNUKEWARNING = 0x00004000;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;
    private const uint FOFX_EARLYFAILURE = 0x00100000;

    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
    }

    [ComImport]
    [Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IntPtr pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        [PreserveSig] int SetProgressDialog(IntPtr popd);
        [PreserveSig] int SetProperties(IntPtr pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
        [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        [PreserveSig] int RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IntPtr pfopsItem);
        [PreserveSig] int MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IntPtr pfopsItem);
        [PreserveSig] int CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
        [PreserveSig] int DeleteItems(IntPtr punkItems);
        [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IntPtr pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        in Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out BY_HANDLE_FILE_INFORMATION lpFileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint,
        [Out] StringBuilder lpszVolumeName,
        uint cchBufferLength);

    internal static string? TryGetKnownFolderPath(Guid folderId)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(folderId, 0, IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                return Marshal.PtrToStringUni(ptr);
        }
        catch { /* ignore */ }
        finally
        {
            if (ptr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(ptr);
        }
        return null;
    }

    internal static string GetDownloadsFolderPath()
    {
        var known = TryGetKnownFolderPath(FolderIdDownloads);
        if (!string.IsNullOrWhiteSpace(known))
            return known;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    internal static List<string> NormalizeAndPruneRoots(IEnumerable<string> rawRoots)
    {
        var canonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawRoots)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                var full = Path.GetFullPath(raw);
                var root = Path.GetPathRoot(full);
                var normalized = (root is not null && full.Equals(root, StringComparison.OrdinalIgnoreCase))
                    ? full
                    : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (Directory.Exists(normalized))
                    canonical.Add(normalized);
            }
            catch { /* ignore invalid path */ }
        }

        // Sort shortest first so ancestor roots always precede nested child roots (e.g. OneDrive Desktop inside Documents)
        var ordered = canonical.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var pruned = new List<string>();
        foreach (var candidate in ordered)
        {
            bool isNested = false;
            foreach (var accepted in pruned)
            {
                var prefix = accepted.EndsWith(Path.DirectorySeparatorChar)
                    ? accepted
                    : accepted + Path.DirectorySeparatorChar;
                if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    isNested = true;
                    break;
                }
            }
            if (!isNested)
                pruned.Add(candidate);
        }

        return pruned;
    }

    private static bool TryGetFileIdentity(string path, out (uint VolumeSerial, uint FileIndexHigh, uint FileIndexLow) identity)
    {
        identity = default;
        try
        {
            using var handle = CreateFileW(
                path,
                0, // metadata-only access: never hydrates cloud placeholders or requires read lock
                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero);

            if (handle.IsInvalid)
                return false;

            if (!GetFileInformationByHandle(handle, out var info))
                return false;

            identity = (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool CanSafelyRecycle(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return false; // Network/UNC paths have no local Recycle Bin

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
            return false;

        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                return false;
        }
        catch
        {
            return false;
        }

        // Verify volume exposes a working Recycle Bin
        var rbInfo = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        if (SHQueryRecycleBin(root, ref rbInfo) != 0)
            return false;

        // Check BitBucket volume settings: refuse if NukeOnDelete is enabled or file exceeds MaxCapacity
        try
        {
            var volBuf = new StringBuilder(64);
            var mountRoot = root.EndsWith('\\') ? root : root + "\\";
            if (GetVolumeNameForVolumeMountPointW(mountRoot, volBuf, (uint)volBuf.Capacity))
            {
                var volName = volBuf.ToString(); // \\?\Volume{GUID}\
                int braceStart = volName.IndexOf('{');
                int braceEnd = volName.IndexOf('}');
                if (braceStart >= 0 && braceEnd > braceStart)
                {
                    var volGuid = volName[braceStart..(braceEnd + 1)];
                    using var key = Registry.CurrentUser.OpenSubKey(
                        $@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volGuid}",
                        writable: false);
                    if (key is not null)
                    {
                        if (key.GetValue("NukeOnDelete") is int nuke && nuke != 0)
                            return false;

                        if (File.Exists(fullPath) && key.GetValue("MaxCapacity") is int maxMb && maxMb > 0)
                        {
                            long fileBytes = new FileInfo(fullPath).Length;
                            long maxBytes = maxMb * 1024L * 1024L;
                            if (fileBytes >= maxBytes)
                                return false;
                        }
                    }
                }
            }
        }
        catch
        {
            // Continue to IFileOperation FOFX_RECYCLEONDELETE check
        }

        return true;
    }

    public static bool MoveToRecycleBin(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return false;
        }

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            return false;

        if (!CanSafelyRecycle(fullPath))
            return false;

        bool result = false;
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            result = RecycleViaFileOperationSta(fullPath);
        }
        else
        {
            var staThread = new Thread(() => result = RecycleViaFileOperationSta(fullPath))
            {
                IsBackground = true
            };
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            staThread.Join();
        }

        return result;
    }

    private static bool RecycleViaFileOperationSta(string fullPath)
    {
        IFileOperation? fileOp = null;
        IShellItem? shellItem = null;
        try
        {
            var opType = Type.GetTypeFromCLSID(ClsidFileOperation);
            if (opType is null)
                return false;

            fileOp = Activator.CreateInstance(opType) as IFileOperation;
            if (fileOp is null)
                return false;

            // FOFX_RECYCLEONDELETE guarantees Windows fails instead of silently permanently deleting
            uint flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE;
            if (fileOp.SetOperationFlags(flags) != 0)
                return false;

            if (SHCreateItemFromParsingName(fullPath, IntPtr.Zero, in IidIShellItem, out shellItem) != 0 || shellItem is null)
                return false;

            if (fileOp.DeleteItem(shellItem, IntPtr.Zero) != 0)
                return false;

            int hr = fileOp.PerformOperations();
            if (hr != 0)
                return false;

            if (fileOp.GetAnyOperationsAborted(out bool aborted) == 0 && aborted)
                return false;

            return !File.Exists(fullPath) && !Directory.Exists(fullPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (shellItem is not null) Marshal.ReleaseComObject(shellItem);
            if (fileOp is not null) Marshal.ReleaseComObject(fileOp);
        }
    }

    private static List<string> ResolveRoots(string scopePath)
    {
        if (scopePath == "user_folders")
        {
            return NormalizeAndPruneRoots(
            [
                GetDownloadsFolderPath(),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            ]);
        }
        return NormalizeAndPruneRoots([scopePath]);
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
            var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            onProgress?.Invoke(10, "階段 1/3：依檔案大小快速分組...");
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                CollectFilesBySize(root, minBytes, bySize, visitedPaths, ct);
            }

            ct.ThrowIfCancellationRequested();

            // Deduplicate NTFS hard links within same-size groups before hashing so hard links are never flagged as duplicates
            var sizeGroups = new List<List<FileInfo>>();
            foreach (var group in bySize.Values.Where(g => g.Count >= 2))
            {
                ct.ThrowIfCancellationRequested();
                var uniqueInodes = new HashSet<(uint VolumeSerial, uint FileIndexHigh, uint FileIndexLow)>();
                var distinctFiles = new List<FileInfo>(group.Count);
                foreach (var fi in group)
                {
                    if (TryGetFileIdentity(fi.FullName, out var inode))
                    {
                        if (!uniqueInodes.Add(inode))
                            continue; // Same NTFS file (hard link) -> never treat as removable duplicate
                    }
                    distinctFiles.Add(fi);
                }

                if (distinctFiles.Count >= 2)
                    sizeGroups.Add(distinctFiles);
            }

            onProgress?.Invoke(40, $"階段 2/3：比對 {sizeGroups.Count} 組同大小檔案前導雜湊...");

            var preHashGroups = new Dictionary<string, List<FileInfo>>();
            foreach (var group in sizeGroups)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var fi in group)
                {
                    ct.ThrowIfCancellationRequested();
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
                ct.ThrowIfCancellationRequested();
                processed++;
                double pct = 50 + (candidateGroups.Count > 0 ? processed * 45.0 / candidateGroups.Count : 45);
                onProgress?.Invoke(pct, $"階段 3/3：SHA-256 精準驗證 ({processed}/{candidateGroups.Count})...");

                foreach (var fi in group)
                {
                    var sha = ComputeFullSha256(fi.FullName, ct);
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
                    if (string.Equals(dup.FullName, original.FullName, StringComparison.OrdinalIgnoreCase))
                        continue;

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
        });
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

            ct.ThrowIfCancellationRequested();

            var sorted = empties.OrderBy(e => e.FullPath).ToList();
            log?.Invoke($"空資料夾掃描完成：發現 {sorted.Count} 個可安全清理的空資料夾。");
            return sorted;
        });
    }

    private static bool CheckSubtreeEmpty(string dirPath, List<EmptyFolderItem> empties, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        try
        {
            var di = new DirectoryInfo(dirPath);
            if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline)) != 0)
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

    private static bool IsDirectoryRecursivelyEmptySafe(string dirPath)
    {
        try
        {
            var di = new DirectoryInfo(dirPath);
            if (!di.Exists)
                return false;
            if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline)) != 0)
                return false;
            if (ProtectedDirNames.Contains(di.Name) || di.Name.StartsWith('.'))
                return false;

            if (Directory.EnumerateFiles(dirPath).Any())
                return false;

            foreach (var sub in Directory.EnumerateDirectories(dirPath))
            {
                if (!IsDirectoryRecursivelyEmptySafe(sub))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<(int Removed, long FreedBytes)> CleanDuplicatesAsync(
        IEnumerable<DuplicateFileItem> selected,
        bool dryRun,
        Action<string>? log = null)
    {
        var result = await CleanDuplicatesWithResultsAsync(selected, dryRun, log);
        return (result.Removed, result.FreedBytes);
    }

    public Task<(int Removed, long FreedBytes, List<DuplicateFileItem> RemovedItems)> CleanDuplicatesWithResultsAsync(
        IEnumerable<DuplicateFileItem> selected,
        bool dryRun,
        Action<string>? log = null)
    {
        var items = selected.ToList();
        return Task.Run(() =>
        {
            int removed = 0;
            long freed = 0;
            var removedItems = new List<DuplicateFileItem>();

            foreach (var item in items)
            {
                if (!File.Exists(item.DuplicatePath)) continue;
                if (dryRun)
                {
                    log?.Invoke($"[模擬預覽] 將移至資源回收筒：{item.DuplicatePath}（{item.SizeFormatted}）");
                    removed++;
                    freed += item.SizeBytes;
                    continue;
                }

                // Safety check: ensure original copy still exists before removing duplicate
                if (!File.Exists(item.OriginalPath))
                {
                    log?.Invoke($"[安全略過] 保留原檔已不存在，為防止誤刪唯一副本已略過：{item.DuplicatePath}");
                    continue;
                }

                // 掃描後任一檔案被改寫過，就不再是重複檔
                if (new FileInfo(item.OriginalPath).Length != item.SizeBytes ||
                    new FileInfo(item.DuplicatePath).Length != item.SizeBytes)
                {
                    log?.Invoke($"[安全略過] 檔案在掃描後已變更，請重新掃描：{item.DuplicatePath}");
                    continue;
                }

                if (MoveToRecycleBin(item.DuplicatePath))
                {
                    removed++;
                    freed += item.SizeBytes;
                    removedItems.Add(item);
                    log?.Invoke($"[已移至回收筒] {item.DuplicatePath}（{item.SizeFormatted}）");
                }
                else
                {
                    log?.Invoke($"[略過] 無法安全移至資源回收筒（可能超出回收筒配額、位於外接/網路磁碟或檔案被鎖定）：{item.DuplicatePath}");
                }
            }

            return (removed, freed, removedItems);
        });
    }

    public async Task<int> CleanEmptyFoldersAsync(
        IEnumerable<EmptyFolderItem> selected,
        bool dryRun,
        Action<string>? log = null)
    {
        var result = await CleanEmptyFoldersWithResultsAsync(selected, dryRun, log);
        return result.Removed;
    }

    public Task<(int Removed, List<EmptyFolderItem> RemovedItems)> CleanEmptyFoldersWithResultsAsync(
        IEnumerable<EmptyFolderItem> selected,
        bool dryRun,
        Action<string>? log = null)
    {
        var items = selected.ToList();
        return Task.Run(() =>
        {
            int removed = 0;
            var removedItems = new List<EmptyFolderItem>();

            foreach (var item in items)
            {
                if (!Directory.Exists(item.FullPath)) continue;

                // Re-verify emptiness immediately before deletion to prevent TOCTOU data loss
                if (!IsDirectoryRecursivelyEmptySafe(item.FullPath))
                {
                    log?.Invoke($"[安全略過] 資料夾已非空或包含受保護/隱藏項目，已略過：{item.FullPath}");
                    continue;
                }

                if (dryRun)
                {
                    log?.Invoke($"[模擬預覽] 將移除空資料夾至回收筒：{item.FullPath}");
                    removed++;
                    continue;
                }

                if (MoveToRecycleBin(item.FullPath))
                {
                    removed++;
                    removedItems.Add(item);
                    log?.Invoke($"[已移除空資料夾] {item.FullPath}");
                }
                else
                {
                    log?.Invoke($"[略過] 無法安全移至資源回收筒：{item.FullPath}");
                }
            }

            return (removed, removedItems);
        });
    }

    private static void CollectFilesBySize(
        string dir,
        long minBytes,
        Dictionary<long, List<FileInfo>> bySize,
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
                    if (fi.Length < minBytes) continue;
                    if ((fi.Attributes & (FileAttributes.System | CloudPlaceholderMask)) != 0) continue;

                    var canonical = Path.GetFullPath(fi.FullName);
                    if (!visitedPaths.Add(canonical)) continue;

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
                    if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline)) != 0) continue;
                    if (ProtectedDirNames.Contains(di.Name)) continue;
                    CollectFilesBySize(sub, minBytes, bySize, visitedPaths, ct);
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
            int targetLen = (int)Math.Min(65536L, fs.Length);
            var buf = new byte[targetLen];
            int totalRead = 0;
            while (totalRead < targetLen)
            {
                int r = fs.Read(buf, totalRead, targetLen - totalRead);
                if (r == 0) break;
                totalRead += r;
            }
            return Convert.ToHexString(SHA256.HashData(buf.AsSpan(0, totalRead)));
        }
        catch { return null; }
    }

    internal static string? ComputeFullSha256(string path, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1024 * 1024];
            int read;
            do
            {
                ct.ThrowIfCancellationRequested();
                read = fs.Read(buf, 0, buf.Length);
                sha.AppendData(buf, 0, read);
            } while (read > 0);
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    public static void RevealPath(string path)
    {
        if (File.Exists(path))
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        else if (Directory.Exists(path))
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }
}
