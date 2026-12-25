using System.Net.NetworkInformation;
using Microsoft.Win32;
using WinPulseOptimizer.Models;
using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

/// <summary>
/// 會實際變更系統（排程、登錄檔、網路介面卡），只在拋棄式的 Windows CI 環境執行。
/// </summary>
public sealed class SystemFactAttribute : FactAttribute
{
    public SystemFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("WINPULSE_SYSTEM_TESTS") != "1")
            Skip = "Set WINPULSE_SYSTEM_TESTS=1 on a disposable Windows machine";
    }
}

[CollectionDefinition("system", DisableParallelization = true)]
public class SystemCollection;

[Collection("system")]
public class SystemTests
{
    private readonly List<string> _log = [];
    private string LogText => string.Join(Environment.NewLine, _log);

    [SystemFact]
    public async Task Schedule_RegistersWithLimitedRights_AndCanBeRemoved()
    {
        var service = new AutoMaintenanceService();
        foreach (var frequency in new[] { "weekly_sun", "weekly_mon", "every_3days", "on_logon" })
        {
            Assert.True(await service.EnableScheduleAsync(frequency, true, true, false, _log.Add), LogText);
            var status = await service.GetStatusAsync();
            Assert.True(status is { Exists: true, IsEnabled: true, RunsElevated: false }, status.ScheduleSummary);
        }

        Assert.True(await service.DisableScheduleAsync(false, _log.Add), LogText);
        Assert.True(await service.GetStatusAsync() is { QuerySucceeded: true, Exists: false });
        Assert.True(await service.DisableScheduleAsync(false, _log.Add), LogText);
    }

    [SystemFact]
    public async Task Schedule_CreatedByOldVersionWithHighestRights_IsDowngraded()
    {
        var service = new AutoMaintenanceService();
        Assert.True(await service.EnableScheduleAsync("weekly_sun", true, true, false, _log.Add), LogText);
        Assert.False(await AutoMaintenanceService.DowngradeElevatedTaskAsync());

        var raise = await ProcessRunner.RunPowerShellAsync(
            $"Set-ScheduledTask -TaskName '{AutoMaintenanceService.TaskName}' -Principal (New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest) | Out-Null");
        Assert.True(raise.Success, raise.StdErr);
        Assert.True((await service.GetStatusAsync()).RunsElevated);

        Assert.True(await AutoMaintenanceService.DowngradeElevatedTaskAsync());
        Assert.True(await service.GetStatusAsync() is { IsEnabled: true, RunsElevated: false });
        await service.DisableScheduleAsync(false);
    }

    [SystemFact]
    public async Task Tweak_IsApplied_ThenRestoredFromSnapshot()
    {
        const string keyPath = @"Software\WinPulseOptimizerTests";
        Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        using (var key = Registry.CurrentUser.CreateSubKey(keyPath))
            key.SetValue("Existing", 5, RegistryValueKind.DWord);

        var catalog = new TweakCatalog();
        var backups = new BackupService();
        var tweak = new SystemTweak
        {
            Id = "test", Title = "test", Description = "", DetailNote = "",
            Category = default, Risk = default,
            Operations =
            [
                new() { Hive = RegistryHive.CurrentUser, SubKeyPath = keyPath, ValueName = "Existing", ValueKind = RegistryValueKind.DWord, AppliedValue = 0 },
                new() { Hive = RegistryHive.CurrentUser, SubKeyPath = keyPath, ValueName = "Added", ValueKind = RegistryValueKind.String, AppliedValue = "x" }
            ]
        };

        Assert.Equal((1, 0), await catalog.ApplyTweaksAsync([tweak], backups, "test", false, _log.Add));
        Assert.True(TweakCatalog.IsTweakApplied(tweak), LogText);

        var snapshot = backups.LoadSnapshots().First(s => s.Description == "test");
        Assert.Equal((2, 0), await backups.RestoreSnapshotAsync(snapshot, false, _log.Add));

        using (var key = Registry.CurrentUser.OpenSubKey(keyPath)!)
        {
            Assert.Equal(5, key.GetValue("Existing"));
            Assert.Null(key.GetValue("Added"));
        }
        Registry.CurrentUser.DeleteSubKeyTree(keyPath);
    }

    [SystemFact]
    public async Task EveryCatalogTweak_PassesVerification_AndRestoresCleanly()
    {
        var catalog = new TweakCatalog();
        var backups = new BackupService();
        var tweaks = catalog.CreateAllTweaks()
            .Where(t => t.CustomActionId is null && !TweakCatalog.IsTweakApplied(t)).ToList();
        Assert.NotEmpty(tweaks);

        var (applied, skipped) = await catalog.ApplyTweaksAsync(tweaks, backups, "all", false, _log.Add);
        Assert.True(applied == tweaks.Count && skipped == 0, LogText);

        var snapshot = backups.LoadSnapshots().First(s => s.Description == "all");
        var (_, failed) = await backups.RestoreSnapshotAsync(snapshot, false, _log.Add);
        Assert.True(failed == 0, LogText);
        Assert.All(tweaks, t => Assert.False(TweakCatalog.IsTweakApplied(t), t.Title));
    }

    [SystemFact]
    public async Task Dns_PresetsCanBeRolledBackToCustomServers()
    {
        // 只使用沒有預設閘道的虛擬介面卡，避免中斷 CI 主機的連線
        var spare = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count == 0)
            .Select(n => n.Id).ToHashSet();

        void Diag(string m) { _log.Add(m); File.AppendAllText(Path.Combine(Path.GetTempPath(), "dns-diag.log"), $"{DateTime.Now:HH:mm:ss.fff} {m}\n"); }
        using var tmp = new TempDirectory();
        var service = new NetworkRepairService(tmp.PathOf("dns_backup.json"));
        var adapter = service.GetActiveAdapters().FirstOrDefault(a => spare.Contains(a.Id));
        Assert.True(adapter is not null, "No spare network adapter available on this machine");

        Diag("adapter " + adapter.DisplayLabel + " " + adapter.Description);
        var initial = DnsConfiguration.ReadStatic(adapter.Id);
        Assert.Null(service.GetDnsBackup(adapter));

        // 從手動指定（且連不到）的 DNS 開始
        Assert.True(await service.SetDnsPresetAsync(adapter, "custom", "10.99.0.1", "10.99.0.2", false, Diag, "fd99::1"), LogText);
        var custom = DnsConfiguration.ReadStatic(adapter.Id);
        Assert.Equal(["10.99.0.1", "10.99.0.2"], custom.V4);
        Assert.Equal(["fd99::1"], custom.V6);

        var second = new NetworkRepairService(tmp.PathOf("second.json"));
        Assert.True(await second.SetDnsPresetAsync(adapter, "Cloudflare", "1.1.1.1", "1.0.0.1", false, Diag), LogText);
        Assert.True(await second.SetDnsPresetAsync(adapter, "DHCP", null, null, false, Diag), LogText);
        Assert.Empty(DnsConfiguration.ReadStatic(adapter.Id).V4);

        Assert.True(await second.RestoreOriginalDnsAsync(adapter, false, Diag), LogText);
        Assert.True(custom.SameAs(DnsConfiguration.ReadStatic(adapter.Id)), LogText);
        Assert.Null(second.GetDnsBackup(adapter));

        Assert.True(await service.RestoreOriginalDnsAsync(adapter, false, Diag), LogText);
        Assert.True(initial.SameAs(DnsConfiguration.ReadStatic(adapter.Id)), LogText);
    }
}
