using System.Runtime.InteropServices;

namespace WinPulseOptimizer.Services;

public sealed record LiveTelemetrySnapshot(
    int CpuUsagePercent,
    int RamUsagePercent,
    double RamUsedGb,
    double RamTotalGb,
    double RamAvailGb);

public sealed class PerformanceMonitorService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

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

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevCpu;

    public LiveTelemetrySnapshot Sample()
    {
        int cpuPct = SampleCpuPercent();

        const double gb = 1024d * 1024d * 1024d;
        double total = 0, used = 0, avail = 0;
        int ramPct = 0;

        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            total = Math.Round(mem.ullTotalPhys / gb, 1);
            avail = Math.Round(mem.ullAvailPhys / gb, 1);
            used = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / gb, 1);
            ramPct = (int)mem.dwMemoryLoad;
        }

        return new LiveTelemetrySnapshot(cpuPct, ramPct, used, total, avail);
    }

    private int SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return 0;

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasPrevCpu)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasPrevCpu = true;
            return 0;
        }

        ulong idleDiff = idle >= _prevIdle ? idle - _prevIdle : 0;
        ulong kernelDiff = kernel >= _prevKernel ? kernel - _prevKernel : 0;
        ulong userDiff = user >= _prevUser ? user - _prevUser : 0;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        // GetSystemTimes 中 kernelTime 已包含 idleTime
        ulong total = kernelDiff + userDiff;
        if (total == 0 || idleDiff >= total) return 0;

        double usage = (total - idleDiff) * 100.0 / total;
        return (int)Math.Clamp(Math.Round(usage), 0, 100);
    }
}
