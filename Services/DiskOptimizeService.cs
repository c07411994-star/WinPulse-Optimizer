using System.IO;
using System.Text.Json;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class DiskOptimizeService
{
    private sealed record PsVolumeDiskInfo(
        string? DriveLetter,
        string? FileSystemLabel,
        string? FileSystem,
        double SizeGB,
        double FreeGB,
        string? MediaType,
        string? BusType,
        string? FriendlyName,
        string? HealthStatus);

    public async Task<List<DiskOptimizeItem>> LoadDisksAsync(Action<string>? log = null)
    {
        var results = new List<DiskOptimizeItem>();

        var script = @"
$disks = @{}
try {
    $phys = Get-PhysicalDisk -ErrorAction SilentlyContinue
    foreach ($d in Get-Disk -ErrorAction SilentlyContinue) {
        $match = $phys | Where-Object { $_.DeviceId -eq [string]$d.Number -or $_.FriendlyName -eq $d.FriendlyName } | Select-Object -First 1
        $disks[$d.Number] = @{
            MediaType = if ($match -and $match.MediaType) { [string]$match.MediaType } else { 'Unspecified' }
            BusType = if ($d.BusType) { [string]$d.BusType } else { 'Unknown' }
            FriendlyName = [string]$d.FriendlyName
            HealthStatus = if ($match -and $match.HealthStatus) { [string]$match.HealthStatus } else { [string]$d.HealthStatus }
        }
    }
} catch {}

$out = @()
foreach ($v in Get-Volume | Where-Object { $_.DriveLetter -and $_.DriveType -eq 'Fixed' } | Sort-Object DriveLetter) {
    $dl = [string]$v.DriveLetter
    $info = $null
    try {
        $part = Get-Partition -DriveLetter $dl -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($part -and $disks.ContainsKey($part.DiskNumber)) {
            $info = $disks[$part.DiskNumber]
        }
    } catch {}
    $out += [PSCustomObject]@{
        DriveLetter = $dl
        FileSystemLabel = [string]$v.FileSystemLabel
        FileSystem = [string]$v.FileSystem
        SizeGB = [Math]::Round($v.Size / 1GB, 1)
        FreeGB = [Math]::Round($v.SizeRemaining / 1GB, 1)
        MediaType = if ($info) { $info.MediaType } else { 'Unspecified' }
        BusType = if ($info) { $info.BusType } else { 'Unknown' }
        FriendlyName = if ($info) { $info.FriendlyName } else { '' }
        HealthStatus = if ($info) { $info.HealthStatus } else { 'Unknown' }
    }
}
$out | ConvertTo-Json -Compress
";

        var res = await ProcessRunner.RunPowerShellAsync(script);
        if (res.Success && !string.IsNullOrWhiteSpace(res.StdOut))
        {
            try
            {
                var json = res.StdOut.Trim();
                List<PsVolumeDiskInfo>? parsed = json.StartsWith('[')
                    ? JsonSerializer.Deserialize<List<PsVolumeDiskInfo>>(json)
                    : [JsonSerializer.Deserialize<PsVolumeDiskInfo>(json)!];

                if (parsed is not null)
                {
                    foreach (var p in parsed.Where(x => !string.IsNullOrWhiteSpace(x?.DriveLetter)))
                    {
                        int pct = p.SizeGB > 0 ? (int)Math.Round((p.SizeGB - p.FreeGB) * 100.0 / p.SizeGB) : 0;
                        results.Add(new DiskOptimizeItem
                        {
                            DriveLetter = p.DriveLetter!.Trim(),
                            VolumeLabel = p.FileSystemLabel ?? "",
                            FileSystem = string.IsNullOrWhiteSpace(p.FileSystem) ? "NTFS" : p.FileSystem,
                            MediaType = string.IsNullOrWhiteSpace(p.MediaType) ? "Unspecified" : p.MediaType,
                            BusType = string.IsNullOrWhiteSpace(p.BusType) ? "未知" : p.BusType,
                            ModelName = p.FriendlyName ?? "",
                            HealthStatus = string.IsNullOrWhiteSpace(p.HealthStatus) ? "Unknown" : p.HealthStatus,
                            TotalGb = p.SizeGB,
                            FreeGb = p.FreeGB,
                            UsagePercent = pct
                        });
                    }
                }
            }
            catch
            {
                // fallback below
            }
        }

        if (results.Count == 0)
        {
            const double gb = 1024d * 1024d * 1024d;
            foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed))
            {
                double total = Math.Round(d.TotalSize / gb, 1);
                double free = Math.Round(d.AvailableFreeSpace / gb, 1);
                int pct = d.TotalSize > 0 ? (int)Math.Round((d.TotalSize - d.AvailableFreeSpace) * 100.0 / d.TotalSize) : 0;
                results.Add(new DiskOptimizeItem
                {
                    DriveLetter = d.Name[..1],
                    VolumeLabel = d.VolumeLabel,
                    FileSystem = d.DriveFormat,
                    MediaType = "Unspecified",
                    BusType = "本機磁碟",
                    ModelName = "",
                    HealthStatus = "Unknown",
                    TotalGb = total,
                    FreeGb = free,
                    UsagePercent = pct
                });
            }
        }

        log?.Invoke($"已偵測到 {results.Count} 個本機磁碟槽（自動辨識 SSD / HDD 與健康狀態）。");
        return results;
    }

    public async Task<bool> OptimizeDriveAsync(DiskOptimizeItem disk, bool dryRun, Action<string>? log = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            disk.StatusText = "需管理員權限";
            log?.Invoke($"[略過] 最佳化 {disk.DriveLetter}: 需要系統管理員權限。");
            return false;
        }

        string modeFlag = disk.MediaType.Equals("SSD", StringComparison.OrdinalIgnoreCase)
            ? "-ReTrim"
            : (disk.MediaType.Equals("HDD", StringComparison.OrdinalIgnoreCase) ? "-Defrag" : "");

        string actionName = disk.RecommendedActionLabel;

        if (dryRun)
        {
            disk.StatusText = $"模擬：{actionName}";
            log?.Invoke($"[模擬預覽] 將對 {disk.DriveLetter}: ({disk.MediaBadge}) 執行 {actionName}。");
            return true;
        }

        disk.StatusText = $"正在{actionName}...";
        log?.Invoke($"開始對 {disk.DriveLetter}: ({disk.MediaBadge}) 執行 {actionName}...");

        CommandResult res;
        if (!string.IsNullOrEmpty(modeFlag))
        {
            res = await ProcessRunner.RunPowerShellAsync(
                $"Optimize-Volume -DriveLetter '{disk.DriveLetter}' {modeFlag} -Verbose",
                log);
        }
        else
        {
            res = await ProcessRunner.RunAsync("defrag.exe", $"{disk.DriveLetter}: /O", log);
        }

        if (res.Success)
        {
            disk.StatusText = $"✔ {actionName}完成";
            log?.Invoke($"[完成] {disk.DriveLetter}: 已完成 {actionName}。");
            return true;
        }

        disk.StatusText = "最佳化失敗";
        log?.Invoke($"[失敗] {disk.DriveLetter}: {actionName}未完成：{res.StdErr}");
        return false;
    }
}
