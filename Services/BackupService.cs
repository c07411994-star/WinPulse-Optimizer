using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed class BackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string BackupDirectory { get; }

    public BackupService()
    {
        BackupDirectory = Path.Combine(AppPaths.DataRoot, "Backups");
        Directory.CreateDirectory(BackupDirectory);
    }

    public static BackupRegistryEntry CaptureRegistryEntry(RegistryHive hive, string subKeyPath, string valueName)
    {
        var entry = new BackupRegistryEntry
        {
            Hive = hive.ToString(),
            SubKeyPath = subKeyPath,
            ValueName = valueName,
            KeyExisted = false,
            Existed = false
        };

        try
        {
            using var baseKey = TweakCatalog.OpenBaseKey(hive);
            using var subKey = baseKey.OpenSubKey(subKeyPath, writable: false);
            if (subKey is null)
                return entry;

            entry.KeyExisted = true;
            var rawVal = subKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (rawVal is null)
                return entry;

            entry.Existed = true;
            var kind = subKey.GetValueKind(valueName);
            entry.ValueKind = kind.ToString();
            entry.SerializedValue = kind switch
            {
                RegistryValueKind.Binary when rawVal is byte[] bytes => Convert.ToBase64String(bytes),
                RegistryValueKind.MultiString when rawVal is string[] arr => JsonSerializer.Serialize(arr),
                _ => rawVal.ToString()
            };
        }
        catch
        {
            // Keep safe defaults
        }

        return entry;
    }

    public string SaveSnapshot(BackupSnapshot snapshot)
    {
        Directory.CreateDirectory(BackupDirectory);
        var fileName = $"snapshot_{snapshot.Id}_{Guid.NewGuid().ToString("N")[..6]}.json";
        var fullPath = Path.Combine(BackupDirectory, fileName);
        snapshot.FilePath = fullPath;
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        File.WriteAllText(fullPath, json);
        return fullPath;
    }

    public List<BackupSnapshot> LoadSnapshots()
    {
        var list = new List<BackupSnapshot>();
        if (!Directory.Exists(BackupDirectory))
            return list;

        foreach (var file in Directory.EnumerateFiles(BackupDirectory, "snapshot_*.json"))
        {
            try
            {
                var json = File.ReadAllText(file);
                var snap = JsonSerializer.Deserialize<BackupSnapshot>(json);
                if (snap is not null)
                {
                    snap.FilePath = file;
                    list.Add(snap);
                }
            }
            catch
            {
                // skip corrupted file
            }
        }

        return list.OrderByDescending(s => s.CreatedAt).ToList();
    }

    public Task<(int Restored, int Failed)> RestoreSnapshotAsync(BackupSnapshot snapshot, bool dryRun, Action<string>? log = null)
    {
        return Task.Run(() =>
        {
            int restored = 0;
            int failed = 0;

            // 倒序還原，確保同一個機碼若有多次紀錄會回到最初原始狀態
            for (int i = snapshot.RegistryEntries.Count - 1; i >= 0; i--)
            {
                var entry = snapshot.RegistryEntries[i];
                if (!Enum.TryParse<RegistryHive>(entry.Hive, out var hive))
                {
                    failed++;
                    continue;
                }

                if (hive == RegistryHive.LocalMachine && !ProcessRunner.IsAdministrator() && !dryRun)
                {
                    log?.Invoke($"[略過] 還原 HKLM\\{entry.SubKeyPath} 需要系統管理員權限。");
                    failed++;
                    continue;
                }

                if (dryRun)
                {
                    var action = entry.Existed ? $"恢復原值 ({entry.SerializedValue})" : "刪除新增機碼/數值";
                    log?.Invoke($"[模擬預覽] {entry.Hive}\\{entry.SubKeyPath}\\{entry.ValueName} -> {action}");
                    restored++;
                    continue;
                }

                try
                {
                    using var baseKey = TweakCatalog.OpenBaseKey(hive);
                    if (!entry.Existed)
                    {
                        using var subKey = baseKey.OpenSubKey(entry.SubKeyPath, writable: true);
                        if (subKey is not null)
                        {
                            if (string.IsNullOrEmpty(entry.ValueName) && !entry.KeyExisted)
                            {
                                subKey.Dispose();
                                baseKey.DeleteSubKeyTree(entry.SubKeyPath, throwOnMissingSubKey: false);
                            }
                            else
                            {
                                subKey.DeleteValue(entry.ValueName, throwOnMissingValue: false);
                            }
                        }
                        restored++;
                        continue;
                    }

                    using var targetKey = baseKey.CreateSubKey(entry.SubKeyPath, writable: true);
                    if (targetKey is null)
                    {
                        failed++;
                        continue;
                    }

                    if (!Enum.TryParse<RegistryValueKind>(entry.ValueKind, out var kind))
                        kind = RegistryValueKind.String;

                    object valueToWrite = kind switch
                    {
                        RegistryValueKind.DWord => int.TryParse(entry.SerializedValue, out var d) ? d : 0,
                        RegistryValueKind.QWord => long.TryParse(entry.SerializedValue, out var q) ? q : 0L,
                        RegistryValueKind.Binary => Convert.FromBase64String(entry.SerializedValue ?? ""),
                        RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(entry.SerializedValue ?? "[]") ?? [],
                        _ => entry.SerializedValue ?? ""
                    };

                    targetKey.SetValue(entry.ValueName, valueToWrite, kind);
                    restored++;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"[失敗] 還原 {entry.SubKeyPath}\\{entry.ValueName} 失敗：{ex.Message}");
                    failed++;
                }
            }

            if (dryRun)
                log?.Invoke($"[模擬預覽] 快照「{snapshot.Description}」共可還原 {restored} 項設定。");
            else
                log?.Invoke($"[完成] 快照「{snapshot.Description}」已還原 {restored} 項設定（略過/失敗 {failed} 項）。");

            return (restored, failed);
        });
    }

    public async Task<bool> CreateSystemRestorePointAsync(string description, bool dryRun, Action<string>? log = null)
    {
        if (!ProcessRunner.IsAdministrator() && !dryRun)
        {
            log?.Invoke("[略過] 建立 Windows 系統還原點需要系統管理員權限。");
            return false;
        }

        if (dryRun)
        {
            log?.Invoke($"[模擬預覽] 將建立 Windows 系統還原點：「{description}」。");
            return true;
        }

        log?.Invoke($"正在建立 Windows 系統還原點「{description}」...");
        var safeDesc = description.Replace("'", "");
        var script = $@"
try {{
    Enable-ComputerRestore -Drive $env:SystemDrive -ErrorAction SilentlyContinue
    Checkpoint-Computer -Description '{safeDesc}' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop
    Write-Output 'RESTORE_POINT_OK'
}} catch {{
    Write-Error $_.Exception.Message
    exit 1
}}";
        var res = await ProcessRunner.RunPowerShellAsync(script);
        if (res.Success && res.StdOut.Contains("RESTORE_POINT_OK"))
        {
            log?.Invoke("[完成] 已成功建立 Windows 系統還原點！");
            return true;
        }

        log?.Invoke($"[提示] 無法建立系統還原點（常見原因：Windows 24 小時內已建立過還原點，或系統保護已停用）。詳細訊息：{res.StdErr}");
        return false;
    }

    public void OpenBackupFolder()
    {
        Directory.CreateDirectory(BackupDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", BackupDirectory) { UseShellExecute = true });
    }

    public void OpenWindowsSystemRestore()
    {
        try
        {
            Process.Start(new ProcessStartInfo("rstrui.exe") { UseShellExecute = true });
        }
        catch
        {
            // ignore
        }
    }
}
