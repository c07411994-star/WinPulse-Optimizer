using System.IO;

namespace WinPulseOptimizer.Services;

public static class AppPaths
{
    public static bool IsPortableMode { get; }
    public static string DataRoot { get; }

    static AppPaths()
    {
        var exeDir = AppContext.BaseDirectory;
        var portableMarker = Path.Combine(exeDir, "portable.mode");
        var localDataDir = Path.Combine(exeDir, "Data");
        var hasArg = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--portable", StringComparison.OrdinalIgnoreCase));

        IsPortableMode = hasArg || File.Exists(portableMarker) || Directory.Exists(localDataDir);

        if (IsPortableMode)
        {
            DataRoot = localDataDir;
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            DataRoot = Path.Combine(localAppData, "WinPulseOptimizer");
        }

        try
        {
            Directory.CreateDirectory(DataRoot);
        }
        catch
        {
            // 若放在唯讀磁碟則自動退回 LocalAppData 避免當機
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinPulseOptimizer");
            DataRoot = fallback;
            Directory.CreateDirectory(DataRoot);
        }
    }
}
