using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Win32;

namespace WinPulseOptimizer.Models;

public enum TweakCategory
{
    Privacy,
    Performance
}

public enum RiskLevel
{
    Safe,        // 安全：無副作用，一鍵安全優化預設包含
    Recommended, // 建議：實用微調，依個人偏好勾選
    Advanced     // 進階：需了解影響或需重開機
}

public sealed class RegistryOperation
{
    public required RegistryHive Hive { get; init; }
    public required string SubKeyPath { get; init; }
    public required string ValueName { get; init; }
    public required RegistryValueKind ValueKind { get; init; }
    public required object AppliedValue { get; init; }
    public object? DefaultValue { get; init; }
    public bool DeleteOnRevert { get; init; }
    public bool CreateEmptyKeyOnly { get; init; }
}

public sealed class SystemTweak : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isCurrentlyApplied;

    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string DetailNote { get; init; }
    public required TweakCategory Category { get; init; }
    public required RiskLevel Risk { get; init; }
    public bool IncludeInOneClick { get; init; }
    public bool RequiresAdmin { get; init; }
    public bool RequiresRestart { get; init; }
    public bool RequiresExplorerRestart { get; init; }
    public List<RegistryOperation> Operations { get; init; } = [];
    public string? CustomActionId { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsCurrentlyApplied
    {
        get => _isCurrentlyApplied;
        set
        {
            if (_isCurrentlyApplied != value)
            {
                _isCurrentlyApplied = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(StatusColor));
            }
        }
    }

    public string RiskLabel => Risk switch
    {
        RiskLevel.Safe => "安全",
        RiskLevel.Recommended => "建議",
        RiskLevel.Advanced => "進階",
        _ => "一般"
    };

    public string RiskColor => Risk switch
    {
        RiskLevel.Safe => "#10B981",
        RiskLevel.Recommended => "#38BDF8",
        RiskLevel.Advanced => "#F59E0B",
        _ => "#94A3B8"
    };

    public string StatusLabel => IsCurrentlyApplied ? "已優化" : "系統預設";
    public string StatusColor => IsCurrentlyApplied ? "#10B981" : "#64748B";
    public string AdminTag => RequiresAdmin ? "需管理員" : "一般權限";
    public string FullTooltip => string.IsNullOrWhiteSpace(DetailNote) ? Description : $"{Description}\n\n技術細節：{DetailNote}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class CleanupItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private long _sizeBytes;
    private int _fileCount;
    private string _statusText = "尚未掃描";

    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string TargetPathDisplay { get; init; }
    public bool RequiresAdmin { get; init; }
    public bool IncludeInOneClick { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (_sizeBytes != value)
            {
                _sizeBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SizeFormatted));
            }
        }
    }

    public int FileCount
    {
        get => _fileCount;
        set { if (_fileCount != value) { _fileCount = value; OnPropertyChanged(); } }
    }

    public string StatusText
    {
        get => _statusText;
        set { if (_statusText != value) { _statusText = value; OnPropertyChanged(); } }
    }

    public string SizeFormatted => FormatBytes(SizeBytes);
    public string FullTooltip => $"{Description}\n\n清理目標：{TargetPathDisplay}";

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 MB";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class BloatwareAppItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool? _isInstalled;

    public required string PackagePattern { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }
    public bool RecommendedRemove { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool? IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (_isInstalled != value)
            {
                _isInstalled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(InstalledLabel));
                OnPropertyChanged(nameof(InstalledColor));
                OnPropertyChanged(nameof(CanSelect));
            }
        }
    }

    public bool CanSelect => IsInstalled == true;
    public string InstalledLabel => IsInstalled switch
    {
        true => "已安裝",
        false => "未安裝 / 已移除",
        null => "尚未掃描"
    };
    public string InstalledColor => IsInstalled switch
    {
        true => "#F59E0B",
        false => "#10B981",
        null => "#94A3B8"
    };
    public string FullTooltip => $"{Description}\n\n套件名稱：{PackagePattern}\n（移除後隨時可至 Microsoft Store 免費重新安裝）";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class StartupAppItem : INotifyPropertyChanged
{
    private bool _isEnabled;

    public required string Name { get; init; }
    public required string Command { get; init; }
    public required string Scope { get; init; } // HKCU / HKLM
    public required RegistryHive Hive { get; init; }
    public RegistryView View { get; init; } = RegistryView.Registry64;
    public bool IsRun32 { get; init; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(StatusColor));
            }
        }
    }

    public string StatusLabel => IsEnabled ? "開機啟用" : "已停用";
    public string StatusColor => IsEnabled ? "#38BDF8" : "#64748B";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class NetworkAdapterItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string CurrentDns { get; init; }
    public required string Status { get; init; }
    public string DisplayLabel => $"{Name} ({Status}) — 目前 DNS: {CurrentDns}";
}

public sealed class BackupRegistryEntry
{
    public string Hive { get; set; } = string.Empty;
    public string SubKeyPath { get; set; } = string.Empty;
    public string ValueName { get; set; } = string.Empty;
    public bool Existed { get; set; }
    public bool KeyExisted { get; set; }
    public bool CaptureFailed { get; set; }
    public string ValueKind { get; set; } = string.Empty;
    public string? SerializedValue { get; set; }
}

public sealed class BackupSnapshot
{
    public string Id { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? PreviousPowerPlanGuid { get; set; }
    public bool? PreviousHibernateEnabled { get; set; }
    public List<BackupRegistryEntry> RegistryEntries { get; set; } = [];
    public string FilePath { get; set; } = string.Empty;

    public string CreatedAtFormatted => CreatedAt.ToString("yyyy-MM-dd HH:mm:ss");
    public string SummaryText => $"{RegistryEntries.Count} 筆登錄檔紀錄" +
        (string.IsNullOrEmpty(PreviousPowerPlanGuid) ? "" : " + 電源計畫紀錄") +
        (PreviousHibernateEnabled.HasValue ? " + 休眠設定紀錄" : "");
}

public sealed class SystemOverviewInfo
{
    public string OsName { get; set; } = "Windows";
    public string OsBuild { get; set; } = "";
    public string CpuName { get; set; } = "偵測中...";
    public double RamTotalGb { get; set; }
    public double RamUsedGb { get; set; }
    public int RamUsagePercent { get; set; }
    public double SystemDriveTotalGb { get; set; }
    public double SystemDriveFreeGb { get; set; }
    public int SystemDriveUsagePercent { get; set; }
    public string ActivePowerPlan { get; set; } = "偵測中...";
    public bool IsAdmin { get; set; }
}

public sealed class DiskOptimizeItem : INotifyPropertyChanged
{
    private string _statusText = "待命";

    public required string DriveLetter { get; init; }
    public required string VolumeLabel { get; init; }
    public required string FileSystem { get; init; }
    public required string MediaType { get; init; } // SSD / HDD / Unknown
    public required string BusType { get; init; }
    public required string ModelName { get; init; }
    public required string HealthStatus { get; init; } // Healthy / Warning / Unhealthy
    public double TotalGb { get; init; }
    public double FreeGb { get; init; }
    public int UsagePercent { get; init; }

    public string HeaderTitle => string.IsNullOrWhiteSpace(VolumeLabel)
        ? $"本機磁碟 ({DriveLetter}:)"
        : $"{VolumeLabel} ({DriveLetter}:)";

    public string MediaBadge => MediaType.Equals("SSD", StringComparison.OrdinalIgnoreCase)
        ? (BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase) ? "NVMe SSD" : "SSD 固態硬碟")
        : (MediaType.Equals("HDD", StringComparison.OrdinalIgnoreCase) ? "HDD 傳統硬碟" : "一般磁碟");

    public string MediaBadgeColor => MediaType.Equals("SSD", StringComparison.OrdinalIgnoreCase)
        ? "#0EA5E9"
        : (MediaType.Equals("HDD", StringComparison.OrdinalIgnoreCase) ? "#8B5CF6" : "#64748B");

    public string RecommendedActionLabel => MediaType.Equals("SSD", StringComparison.OrdinalIgnoreCase)
        ? "執行 SSD TRIM"
        : (MediaType.Equals("HDD", StringComparison.OrdinalIgnoreCase) ? "執行磁碟重組" : "智慧最佳化");

    public string HealthLabel => HealthStatus switch
    {
        "Healthy" => "狀態良好",
        "Warning" => "健康警告",
        "Unhealthy" => "狀態異常",
        _ => "未回報"
    };

    public string HealthColor => HealthStatus switch
    {
        "Healthy" => "#10B981",
        "Warning" => "#F59E0B",
        "Unhealthy" => "#EF4444",
        _ => "#94A3B8"
    };

    public string SpaceLine => $"可用 {FreeGb:0.0} GB / 共 {TotalGb:0.0} GB（已用 {UsagePercent}%）・{FileSystem}";
    public string HardwareLine => string.IsNullOrWhiteSpace(ModelName) ? $"介面：{BusType}" : $"{ModelName}（{BusType}）";

    public string StatusText
    {
        get => _statusText;
        set { if (_statusText != value) { _statusText = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class LargeFileItem
{
    public required string FileName { get; init; }
    public required string FullPath { get; init; }
    public required string DirectoryPath { get; init; }
    public long SizeBytes { get; init; }
    public DateTime LastModified { get; init; }
    public string SizeFormatted => CleanupItem.FormatBytes(SizeBytes);
    public string LastModifiedFormatted => LastModified.ToString("yyyy-MM-dd");
}

public sealed class WingetAppItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _statusText = "可更新";

    public required string Name { get; init; }
    public required string PackageId { get; init; }
    public required string CurrentVersion { get; init; }
    public required string AvailableVersion { get; init; }
    public required string Source { get; init; }

    public string VersionArrow => $"{CurrentVersion}  →  {AvailableVersion}";

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public string StatusText
    {
        get => _statusText;
        set { if (_statusText != value) { _statusText = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class DuplicateFileItem : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public required string FileName { get; init; }
    public required string DuplicatePath { get; init; }
    public required string OriginalPath { get; init; }
    public required string HashShort { get; init; }
    public long SizeBytes { get; init; }

    public string SizeFormatted => CleanupItem.FormatBytes(SizeBytes);
    public string FullTooltip => $"重複副本：{DuplicatePath}\n保留原檔：{OriginalPath}\nSHA-256：{HashShort}...\n（清理將安全移至資源回收筒，不會刪除原檔）";

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class EmptyFolderItem : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public required string FolderName { get; init; }
    public required string FullPath { get; init; }
    public DateTime LastModified { get; init; }
    public string FullTooltip => $"路徑：{FullPath}\n最後修改：{LastModified:yyyy-MM-dd HH:mm}\n（僅移除完全無檔案的空資料夾，並移至資源回收筒）";

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class AutoMaintenanceStatus
{
    /// <summary>是否成功查詢到排程狀態；為 false 時不可據此判斷排程不存在。</summary>
    public bool QuerySucceeded { get; init; }
    public bool Exists { get; init; }
    public bool RunsElevated { get; init; }
    public bool IsEnabled { get; init; }
    public string ScheduleSummary { get; init; } = "尚未啟用";
    public string NextRunTime { get; init; } = "-";
    public string LastRunTime { get; init; } = "-";
}

public sealed class InstalledSoftwareItem
{
    public required string DisplayName { get; init; }
    public required string Publisher { get; init; }
    public required string DisplayVersion { get; init; }
    public required string InstallDateRaw { get; init; }
    public required string InstallDateFormatted { get; init; }
    public DateTime? LastUsedTime { get; init; }
    public long EstimatedSizeKb { get; init; }
    public required string InstallLocation { get; init; }
    public required string UninstallCommand { get; init; }
    public required string ScopeLabel { get; init; }
    public RegistryHive RegistryHive { get; init; }
    public RegistryView RegistryView { get; init; }
    public string RegistrySubKeyName { get; init; } = "";

    // 智慧移除建議（2=建議移除, 1=可考慮移除, 0=一般, -1=核心保留）
    public int RemovalPriority { get; init; }
    public required string AdviceBadgeLabel { get; init; }
    public required string AdviceBadgeColor { get; init; }
    public required string AdviceReason { get; init; }

    public bool HasAdviceBadge => !string.IsNullOrWhiteSpace(AdviceBadgeLabel);
    public bool IsSuggestedToReview => RemovalPriority >= 1;
    public bool HasInstallLocation { get; init; }
    public string SizeFormatted => EstimatedSizeKb > 0 ? CleanupItem.FormatBytes(EstimatedSizeKb * 1024L) : "-";
    public string LastUsedFormatted => LastUsedTime.HasValue ? LastUsedTime.Value.ToString("yyyy-MM-dd HH:mm") : "尚無開啟紀錄";
    public string LastUsedShort => LastUsedTime.HasValue ? $"開啟 {LastUsedTime.Value:yyyy-MM-dd}" : "尚無紀錄";
    public string MetaLine => $"{(string.IsNullOrWhiteSpace(Publisher) ? "未知發行商" : Publisher)}・v{(string.IsNullOrWhiteSpace(DisplayVersion) ? "-" : DisplayVersion)}・{InstallDateFormatted}";
    public string FullTooltip =>
        $"【評估建議】{(HasAdviceBadge ? AdviceBadgeLabel : "一般軟體")}：{AdviceReason}\n\n" +
        $"上次開啟：{LastUsedFormatted}\n" +
        $"發行商：{(string.IsNullOrWhiteSpace(Publisher) ? "未標示" : Publisher)}\n" +
        $"版本：{(string.IsNullOrWhiteSpace(DisplayVersion) ? "未標示" : DisplayVersion)}\n" +
        $"安裝日期：{InstallDateFormatted}\n" +
        $"估計大小：{SizeFormatted}（{ScopeLabel}）\n" +
        $"安裝目錄：{(string.IsNullOrWhiteSpace(InstallLocation) ? "未登錄" : InstallLocation)}";
}
