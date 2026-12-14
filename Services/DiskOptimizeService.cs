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
    $phys = @(Get-PhysicalDisk -ErrorAction SilentlyContinue)
    foreach ($d in @(Get-Disk -ErrorAction SilentlyContinue)) {
        $match = $null
        if ($d.UniqueId) {
            $match = $phys | Where-Object { $_.UniqueId -eq $d.UniqueId } | Select-Object -First 1
        }
        if (-not $match -and $d.SerialNumber) {
            $sn = ([string]$d.SerialNumber).Trim()
            if ($sn) {
                $match = $phys | Where-Object { ([string]$_.SerialNumber).Trim() -eq $sn } | Select-Object -First 1
            }
        }
        if (-not $match) {
            $match = $phys | Where-Object { $_.DeviceId -eq [string]$d.Number } | Select-Object -First 1
        }

        $bus = if ($d.BusType) { [string]$d.BusType } else { 'Unknown' }
        $media = if ($match -and $match.MediaType) { [string]$match.MediaType } else { 'Unspecified' }
        if ($media -eq 'Unspecified' -and $bus -eq 'NVMe') {
            $media = 'SSD'
        }

        $disks[$d.Number] = @{
            MediaType = $media
            BusType = $bus
            FriendlyName = [string]$d.FriendlyName
            HealthStatus = if ($match -and $match.HealthStatus) { [string]$match.HealthStatus } else { [string]$d.HealthStatus }
        }
    }
} catch {}

$out = @()
foreach ($v in @(Get-Volume | Where-Object { $_.DriveLetter -and $_.DriveType -eq 'Fixed' } | Sort-Object DriveLetter)) {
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
ConvertTo-Json -InputObject @($out) -Compress
";

        var res = await ProcessRunner.RunPowerShellAsync(script);
        if (res.Success && !string.IsNullOrWhiteSpace(res.StdOut))
        {
            try
            {
                var rawOut = res.StdOut.Trim();
                // Strip any PowerShell warning preamble before JSON payload
                int arrayIdx = rawOut.IndexOf('[');
                int objIdx = rawOut.IndexOf('{');
                int jsonStart = (arrayIdx >= 0 && (objIdx < 0 || arrayIdx < objIdx)) ? arrayIdx : objIdx;

                if (jsonStart >= 0)
                {
                    var json = rawOut[jsonStart..];
                    List<PsVolumeDiskInfo>? parsed = json.StartsWith('[')
                        ? JsonSerializer.Deserialize<List<PsVolumeDiskInfo>>(json)
                        : [JsonSerializer.Deserialize<PsVolumeDiskInfo>(json)!];

                    if (parsed is not null)
                    {
                        foreach (var p in parsed.Where(x => !string.IsNullOrWhiteSpace(x?.DriveLetter)))
                        {
                            // Skip BitLocker-locked or RAW unformatted volumes (Size <= 0 or empty FileSystem)
                            if (p.SizeGB <= 0 || string.IsNullOrWhiteSpace(p.FileSystem))
                            {
                                log?.Invoke($"[提示] 已略過已鎖定（BitLocker）或未格式化的磁碟槽：{p.DriveLetter!.Trim()}:");
                                continue;
                            }

                            var busType = string.IsNullOrWhiteSpace(p.BusType) ? "未知" : p.BusType.Trim();
                            var mediaType = string.IsNullOrWhiteSpace(p.MediaType) ? "Unspecified" : p.MediaType.Trim();
                            if (mediaType.Equals("Unspecified", StringComparison.OrdinalIgnoreCase) &&
                                busType.Equals("NVMe", StringComparison.OrdinalIgnoreCase))
                            {
                                mediaType = "SSD";
                            }

                            int pct = p.SizeGB > 0 ? (int)Math.Round((p.SizeGB - p.FreeGB) * 100.0 / p.SizeGB) : 0;
                            results.Add(new DiskOptimizeItem
                            {
                                DriveLetter = p.DriveLetter!.Trim(),
                                VolumeLabel = p.FileSystemLabel ?? "",
                                FileSystem = p.FileSystem.Trim(),
                                MediaType = mediaType,
                                BusType = busType,
                                ModelName = p.FriendlyName ?? "",
                                HealthStatus = string.IsNullOrWhiteSpace(p.HealthStatus) ? "Unknown" : p.HealthStatus,
                                TotalGb = p.SizeGB,
                                FreeGb = p.FreeGB,
                                UsagePercent = Math.Clamp(pct, 0, 100)
                            });
                        }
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
                if (d.TotalSize <= 0 || string.IsNullOrWhiteSpace(d.DriveFormat))
                    continue;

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
                    UsagePercent = Math.Clamp(pct, 0, 100)
                });
            }
        }

        log?.Invoke($"已偵測到 {results.Count} 個本機磁碟槽（自動辨識 SSD / HDD 與健康狀態）。");
        return results;
    }

    public async Task<bool> OptimizeDriveAsync(DiskOptimizeItem disk, bool dryRun, Action<string>? log = null)
    {
        if (disk.TotalGb <= 0 || string.IsNullOrWhiteSpace(disk.FileSystem) ||
            disk.FileSystem.Equals("RAW", StringComparison.OrdinalIgnoreCase))
        {
            disk.StatusText = "已鎖定或未格式化";
            log?.Invoke($"[略過] {disk.DriveLetter}: 為已鎖定或未格式化磁碟，無法執行最佳化。");
            return false;
        }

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
                $"Optimize-Volume -DriveLetter '{disk.DriveLetter}' {modeFlag} -Verbose -ErrorAction Stop",
                log);

            // Fallback to defrag.exe /O on FAT32/exFAT/virtual disks where Optimize-Volume -ReTrim/-Defrag is unsupported
            if (!res.Success)
            {
                log?.Invoke($"[提示] Optimize-Volume 無法直接處理 {disk.DriveLetter}:（{disk.FileSystem}），改用 defrag.exe /O 嘗試智慧最佳化...");
                res = await ProcessRunner.RunAsync("defrag.exe", $"{disk.DriveLetter}: /O", log);
            }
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
        log?.Invoke($"[失敗] {disk.DriveLetter}: {actionName}未完成：{res.StdErr} {res.StdOut}".Trim());
        return false;
    }
}
