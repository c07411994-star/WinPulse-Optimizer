using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinPulseOptimizer.Services;

public sealed record KeyValueDetail(string Label, string Value);

public sealed record ProcessMemoryInfo(int Pid, string BaseName, string Name, double MemoryMb, string MemoryFormatted, bool CanKill);

public sealed record RamDetailReport(
    double TotalPhysGb,
    double UsedPhysGb,
    double AvailPhysGb,
    int UsagePercent,
    double TotalCommitGb,
    double UsedCommitGb,
    List<ProcessMemoryInfo> TopProcesses);

public sealed record DriveDetailInfo(
    string Name,
    string VolumeLabel,
    string Format,
    string DriveTypeLabel,
    double TotalGb,
    double UsedGb,
    double FreeGb,
    int UsagePercent,
    string BarColor)
{
    public string HeaderTitle => string.IsNullOrWhiteSpace(VolumeLabel) ? $"本機磁碟 ({Name.TrimEnd('\\')})" : $"{VolumeLabel} ({Name.TrimEnd('\\')})";
    public string SpaceSummary => $"已使用 {UsedGb:0.0} GB / 總容量 {TotalGb:0.0} GB（可用 {FreeGb:0.0} GB・{UsagePercent}%）";
    public string MetaLine => $"{DriveTypeLabel}・檔案系統：{Format}";
}

public static class SystemDetailService
{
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

    public static List<KeyValueDetail> GetOsAndHardwareDetails(string activePowerPlan)
    {
        var items = new List<KeyValueDetail>();
        try
        {
            using var cvKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var productName = cvKey?.GetValue("ProductName")?.ToString() ?? "Windows";
            var buildStr = cvKey?.GetValue("CurrentBuildNumber")?.ToString() ?? Environment.OSVersion.Version.Build.ToString();
            var displayVersion = cvKey?.GetValue("DisplayVersion")?.ToString() ?? "-";
            var ubr = cvKey?.GetValue("UBR")?.ToString() ?? "";
            var edition = cvKey?.GetValue("EditionID")?.ToString() ?? "-";

            if (int.TryParse(buildStr, out var buildNum) && buildNum >= 22000 && productName.Contains("Windows 10"))
                productName = productName.Replace("Windows 10", "Windows 11");

            var installDateStr = "-";
            if (cvKey?.GetValue("InstallDate") is int unixSec && unixSec > 0)
            {
                installDateStr = DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }

            items.Add(new("作業系統", productName));
            items.Add(new("功能版本 / 版本代號", $"{displayVersion} ({edition})"));
            items.Add(new("OS 組建編號", string.IsNullOrWhiteSpace(ubr) ? buildStr : $"{buildStr}.{ubr}"));
            items.Add(new("系統架構", $"{RuntimeInformation.OSArchitecture}（{(Environment.Is64BitOperatingSystem ? "64 位元" : "32 位元")}）"));
            items.Add(new("系統安裝日期", installDateStr));
        }
        catch { /* ignore */ }

        try
        {
            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var cpuName = cpuKey?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "未知處理器";
            items.Add(new("處理器 (CPU)", cpuName));
            items.Add(new("邏輯處理器數", $"{Environment.ProcessorCount} 執行緒"));
        }
        catch { /* ignore */ }

        try
        {
            using var biosKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var vendor = biosKey?.GetValue("BaseBoardManufacturer")?.ToString()?.Trim();
            var board = biosKey?.GetValue("BaseBoardProduct")?.ToString()?.Trim();
            var biosVer = biosKey?.GetValue("BIOSVersion")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(vendor) || !string.IsNullOrWhiteSpace(board))
                items.Add(new("主機板", $"{vendor} {board}".Trim()));
            if (!string.IsNullOrWhiteSpace(biosVer))
                items.Add(new("BIOS 版本", biosVer));
        }
        catch { /* ignore */ }

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var uptimeStr = uptime.Days > 0
            ? $"{uptime.Days} 天 {uptime.Hours} 小時 {uptime.Minutes} 分鐘"
            : $"{uptime.Hours} 小時 {uptime.Minutes} 分鐘";

        items.Add(new("電腦名稱 / 使用者", $"{Environment.MachineName} / {Environment.UserName}"));
        items.Add(new("本次開機運作時間", uptimeStr));
        items.Add(new("目前電源計畫", activePowerPlan));
        items.Add(new(".NET 執行階段", RuntimeInformation.FrameworkDescription));

        return items;
    }

    public static RamDetailReport GetRamDetailReport()
    {
        const double gb = 1024d * 1024d * 1024d;
        const double mb = 1024d * 1024d;

        double totalPhys = 0, usedPhys = 0, availPhys = 0, totalCommit = 0, usedCommit = 0;
        int usagePct = 0;

        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            totalPhys = Math.Round(mem.ullTotalPhys / gb, 2);
            availPhys = Math.Round(mem.ullAvailPhys / gb, 2);
            usedPhys = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / gb, 2);
            usagePct = (int)mem.dwMemoryLoad;
            totalCommit = Math.Round(mem.ullTotalPageFile / gb, 2);
            usedCommit = Math.Round((mem.ullTotalPageFile - mem.ullAvailPageFile) / gb, 2);
        }

        // 依程序名稱加總（像 Chrome / Edge 多分頁合併顯示更直覺，同時保留最大 PID）
        var grouped = new Dictionary<string, (int Pid, long Bytes, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                long ws = proc.WorkingSet64;
                if (ws <= 0) continue;
                var name = proc.ProcessName;
                if (grouped.TryGetValue(name, out var existing))
                {
                    grouped[name] = (existing.Pid, existing.Bytes + ws, existing.Count + 1);
                }
                else
                {
                    grouped[name] = (proc.Id, ws, 1);
                }
            }
            catch
            {
                // skip protected process
            }
            finally
            {
                proc.Dispose();
            }
        }

        var top = grouped
            .OrderByDescending(kv => kv.Value.Bytes)
            .Take(15)
            .Select(kv =>
            {
                double memMb = Math.Round(kv.Value.Bytes / mb, 1);
                string displayName = kv.Value.Count > 1 ? $"{kv.Key} ({kv.Value.Count} 個程序)" : kv.Key;
                string memText = memMb >= 1024 ? $"{memMb / 1024.0:0.00} GB" : $"{memMb:0.0} MB";
                return new ProcessMemoryInfo(
                    kv.Value.Pid,
                    kv.Key,
                    displayName,
                    memMb,
                    memText,
                    !MemoryOptimizeService.IsProtectedProcess(kv.Key));
            })
            .ToList();

        return new RamDetailReport(totalPhys, usedPhys, availPhys, usagePct, totalCommit, usedCommit, top);
    }

    public static List<DriveDetailInfo> GetAllDrivesDetail()
    {
        const double gb = 1024d * 1024d * 1024d;
        var list = new List<DriveDetailInfo>();

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                double total = Math.Round(drive.TotalSize / gb, 1);
                double free = Math.Round(drive.AvailableFreeSpace / gb, 1);
                double used = Math.Round((drive.TotalSize - drive.AvailableFreeSpace) / gb, 1);
                int pct = drive.TotalSize > 0 ? (int)Math.Round((drive.TotalSize - drive.AvailableFreeSpace) * 100.0 / drive.TotalSize) : 0;

                string barColor = pct >= 90 ? "#EF4444" : (pct >= 75 ? "#F59E0B" : "#10B981");
                string typeLabel = drive.DriveType switch
                {
                    DriveType.Fixed => "本機硬碟 / SSD",
                    DriveType.Removable => "外接隨身碟",
                    DriveType.Network => "網路磁碟機",
                    DriveType.CDRom => "光碟機",
                    _ => drive.DriveType.ToString()
                };

                list.Add(new DriveDetailInfo(
                    drive.Name,
                    drive.VolumeLabel,
                    drive.DriveFormat,
                    typeLabel,
                    total,
                    used,
                    free,
                    pct,
                    barColor));
            }
            catch
            {
                // skip inaccessible drive
            }
        }

        return list;
    }
}
