using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinPulseOptimizer.Services;

public sealed class MemoryOptimizeService
{
    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "services",
        "lsass", "svchost", "winlogon", "fontdrvhost", "dwm", "explorer",
        "Memory Compression", "MsMpEng", "NisSrv", "SecurityHealthService",
        "WinPulseOptimizer"
    };

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    private static ulong GetAvailableMemoryBytes()
    {
        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref mem) ? mem.ullAvailPhys : 0;
    }

    public Task<(int TrimmedCount, double FreedMb)> OptimizeMemoryAsync(bool dryRun, Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            if (dryRun)
            {
                log?.Invoke("[模擬預覽] 將對所有可存取的背景與應用程式執行工作集整理 (EmptyWorkingSet)，安全釋放閒置記憶體。");
                return (0, 0d);
            }

            ulong beforeAvail = GetAvailableMemoryBytes();
            int trimmed = 0;

            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (ProtectedProcesses.Contains(proc.ProcessName)) continue;
                    if (proc.HasExited) continue;
                    if (EmptyWorkingSet(proc.Handle))
                        trimmed++;
                }
                catch
                {
                    // skip system/protected processes safely
                }
                finally
                {
                    proc.Dispose();
                }
            }

            // 給 OS 短暫時間更新記憶體統計
            Thread.Sleep(250);
            ulong afterAvail = GetAvailableMemoryBytes();
            double freedMb = afterAvail > beforeAvail
                ? Math.Round((afterAvail - beforeAvail) / (1024d * 1024d), 1)
                : 0d;

            log?.Invoke($"[完成] 已整理 {trimmed} 個程序工作集，即時釋放約 {freedMb:0.0} MB 可用記憶體。");
            return (trimmed, freedMb);
        });
    }

    public static bool IsProtectedProcess(string baseName) => ProtectedProcesses.Contains(baseName);

    public static (bool Success, string Message) KillProcessesByBaseName(string baseName)
    {
        if (ProtectedProcesses.Contains(baseName))
            return (false, $"「{baseName}」為 Windows 核心保護程序，不可強制結束。");

        int killed = 0;
        foreach (var p in Process.GetProcessesByName(baseName))
        {
            try
            {
                p.Kill(entireProcessTree: false);
                killed++;
            }
            catch
            {
                // skip
            }
            finally
            {
                p.Dispose();
            }
        }

        return killed > 0
            ? (true, $"已結束「{baseName}」（共 {killed} 個程序）。")
            : (false, $"無法結束「{baseName}」（可能已關閉或需要更高權限）。");
    }
}
