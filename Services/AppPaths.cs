using System.IO;

namespace WinPulseOptimizer.Services;

public static class AppPaths
{
    public static bool IsPortableMode { get; }
    public static string DataRoot { get; }

    static AppPaths()
    {
        bool isPortable = false;
        string? resolvedRoot = null;

        try
        {
            var exeDir = AppContext.BaseDirectory;
            var portableMarker = Path.Combine(exeDir, "portable.mode");
            var localDataDir = Path.Combine(exeDir, "Data");
            var hasArg = Environment.GetCommandLineArgs()
                .Any(a => a.Equals("--portable", StringComparison.OrdinalIgnoreCase));

            bool wantPortable = hasArg || File.Exists(portableMarker) || Directory.Exists(localDataDir);
            if (wantPortable && TryEnsureWritableDirectory(localDataDir))
            {
                isPortable = true;
                resolvedRoot = localDataDir;
            }
        }
        catch
        {
            // 若攜帶目錄不可寫則自動退回 LocalAppData
        }

        if (resolvedRoot is null)
        {
            try
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localAppData))
                {
                    var appDataDir = Path.Combine(localAppData, "WinPulseOptimizer");
                    if (TryEnsureWritableDirectory(appDataDir))
                    {
                        resolvedRoot = appDataDir;
                    }
                }
            }
            catch
            {
                // fallback to temp
            }
        }

        if (resolvedRoot is null)
        {
            try
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "WinPulseOptimizer");
                TryEnsureWritableDirectory(tempDir);
                resolvedRoot = tempDir;
            }
            catch
            {
                resolvedRoot = AppContext.BaseDirectory;
            }
        }

        IsPortableMode = isPortable;
        DataRoot = resolvedRoot;
    }

    private static bool TryEnsureWritableDirectory(string dirPath)
    {
        try
        {
            Directory.CreateDirectory(dirPath);
            var probePath = Path.Combine(dirPath, $".write_probe_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probePath, string.Empty);
            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
