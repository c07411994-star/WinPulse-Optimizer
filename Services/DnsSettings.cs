using System.IO;
using System.Net;
using System.Text.Json;
using Microsoft.Win32;

namespace WinPulseOptimizer.Services;

/// <summary>介面卡手動指定的 DNS；清單為空代表自動取得 (DHCP)。</summary>
public sealed record DnsConfiguration(IReadOnlyList<string> V4, IReadOnlyList<string> V6)
{
    public bool SameAs(DnsConfiguration? other) =>
        other is not null && V4.SequenceEqual(other.V4) && V6.SequenceEqual(other.V6);

    public string Describe()
    {
        static string Part(IReadOnlyList<string> servers) => servers.Count == 0 ? "自動取得" : string.Join(", ", servers);
        return $"IPv4：{Part(V4)}；IPv6：{Part(V6)}";
    }

    /// <summary>直接讀取登錄檔，才能區分手動指定與 DHCP 配發的 DNS。</summary>
    public static DnsConfiguration ReadStatic(string adapterId) =>
        new(ReadServers("Tcpip", adapterId), ReadServers("Tcpip6", adapterId));

    private static IReadOnlyList<string> ReadServers(string service, string adapterId)
    {
        using var key = Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Services\{service}\Parameters\Interfaces\{adapterId}", writable: false);
        var servers = ParseServers(key?.GetValue("NameServer") as string);
        // Windows 11 針對個別 Wi-Fi 設定的 DNS 會存放於 ProfileNameServer
        return servers.Count > 0 ? servers : ParseServers(key?.GetValue("ProfileNameServer") as string);
    }

    public static IReadOnlyList<string> ParseServers(string? raw) =>
        (raw ?? "")
            .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => IPAddress.TryParse(s, out var ip) ? ip.ToString() : null)
            .OfType<string>()
            .Distinct()
            .ToList();
}

public sealed class DnsBackupEntry
{
    public string AdapterId { get; set; } = "";
    public string AdapterName { get; set; } = "";
    public DateTime CapturedAt { get; set; }
    public DnsConfiguration Original { get; set; } = new([], []);
    public DnsConfiguration LastApplied { get; set; } = new([], []);
}

/// <summary>
/// 記錄每張介面卡在 WinPulse 變更之前的 DNS。連續切換多組預設時，仍保留最初的設定。
/// </summary>
public sealed class DnsBackupStore(string filePath)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public DnsBackupEntry? Find(string adapterId) =>
        Load().Find(e => e.AdapterId.Equals(adapterId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 於變更前呼叫。若目前設定正是 WinPulse 上次套用的結果，則沿用既有備份；
    /// 否則代表使用者已自行改過設定，改以目前設定作為新的還原點。
    /// </summary>
    public void RecordBeforeChange(string adapterId, string adapterName, DnsConfiguration current, DnsConfiguration intended)
    {
        var existing = Find(adapterId);
        var keepOriginal = existing is not null && current.SameAs(existing.LastApplied);
        Upsert(new DnsBackupEntry
        {
            AdapterId = adapterId,
            AdapterName = adapterName,
            CapturedAt = keepOriginal ? existing!.CapturedAt : DateTime.Now,
            Original = keepOriginal ? existing!.Original : current,
            LastApplied = intended
        });
    }

    public void UpdateLastApplied(string adapterId, DnsConfiguration actual)
    {
        if (Find(adapterId) is not { } entry) return;
        entry.LastApplied = actual;
        Upsert(entry);
    }

    public void Remove(string adapterId)
    {
        var entries = Load();
        entries.RemoveAll(e => e.AdapterId.Equals(adapterId, StringComparison.OrdinalIgnoreCase));
        Save(entries);
    }

    private void Upsert(DnsBackupEntry entry)
    {
        var entries = Load();
        entries.RemoveAll(e => e.AdapterId.Equals(entry.AdapterId, StringComparison.OrdinalIgnoreCase));
        entries.Add(entry);
        Save(entries);
    }

    private List<DnsBackupEntry> Load()
    {
        if (!File.Exists(filePath)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<DnsBackupEntry>>(File.ReadAllText(filePath)) ?? [];
        }
        catch (JsonException)
        {
            return []; // 檔案損毀，無法還原其內容
        }
    }

    private void Save(List<DnsBackupEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var tmpPath = filePath + ".tmp";
        File.WriteAllText(tmpPath, JsonSerializer.Serialize(entries, JsonOptions));
        File.Move(tmpPath, filePath, overwrite: true);
    }
}
