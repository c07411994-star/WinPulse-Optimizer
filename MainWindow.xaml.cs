using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinPulseOptimizer.Models;
using WinPulseOptimizer.Services;

namespace WinPulseOptimizer;

public partial class MainWindow : Window
{
    private readonly CleanupService _cleanupService = new();
    private readonly TweakCatalog _tweakCatalog = new();
    private readonly DebloatService _debloatService = new();
    private readonly StartupManagerService _startupService = new();
    private readonly NetworkRepairService _networkService = new();
    private readonly BackupService _backupService = new();
    private readonly DiskOptimizeService _diskService = new();
    private readonly MemoryOptimizeService _memoryService = new();
    private readonly LargeFileScannerService _largeFileService = new();
    private readonly WingetUpdateService _wingetService = new();
    private readonly PerformanceMonitorService _monitorService = new();
    private readonly DuplicateAndEmptyCleanerService _dupEmptyService = new();
    private readonly AutoMaintenanceService _autoMaintService = new();
    private readonly SoftwareUninstallerService _uninstallerService = new();
    private readonly DispatcherTimer _liveMonitorTimer = new();
    private MiniMonitorWindow? _miniMonitor;
    private TrayIconService? _trayService;
    private CancellationTokenSource? _wingetCts;
    private AppSettings _settings = new();
    private bool _isInitializingSettings = true;
    private bool _isCoreInitialized;
    private bool _isExplicitExit;
    private bool _hasShownTrayBalloon;
    private bool _installedAppsLoaded;
    private bool _uninstallSortDescending;
    private string? _latestReleaseUrl;
    private List<InstalledSoftwareItem> _allInstalledSoftware = [];
    private readonly ObservableCollection<InstalledSoftwareItem> _filteredInstalledSoftware = [];
    private DateTime _lastAutoRamRelease = DateTime.MinValue;
    private int _smartRamThreshold = 80;
    private bool _autoRamRunning;
    private int _lastDriveUsagePct;
    private int _lastRamUsagePct;
    private string _dupScanScope = "user_folders";

    private readonly ObservableCollection<DuplicateFileItem> _duplicateFiles = [];
    private readonly ObservableCollection<EmptyFolderItem> _emptyFolders = [];

    private readonly ObservableCollection<CleanupItem> _cleanupItems = [];
    private readonly ObservableCollection<SystemTweak> _privacyTweaks = [];
    private readonly ObservableCollection<SystemTweak> _performanceTweaks = [];
    private readonly ObservableCollection<BloatwareAppItem> _bloatApps = [];
    private readonly ObservableCollection<StartupAppItem> _startupApps = [];
    private readonly ObservableCollection<BackupSnapshot> _snapshots = [];
    private readonly ObservableCollection<DiskOptimizeItem> _diskItems = [];
    private readonly ObservableCollection<LargeFileItem> _largeFiles = [];
    private readonly ObservableCollection<WingetAppItem> _wingetApps = [];

    private bool _isBusy;
    private int _logLineCount;
    private bool _isDetailsExpanded;
    private string _activePowerPlan = "偵測中...";
    private string? _recommendedDnsPresetKey;

    public MainWindow(bool startMinimized = false)
    {
        InitializeComponent();
        WindowChromeHelper.EnableDarkTitleBar(this);
        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            _liveMonitorTimer.Stop();
            _miniMonitor?.Close();
            _trayService?.Dispose();
        };

        InitializeCoreOnStartup(startMinimized);
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isExplicitExit && ChkMinimizeToTray.IsChecked == true)
        {
            e.Cancel = true;
            Hide();
            if (!_hasShownTrayBalloon)
            {
                _hasShownTrayBalloon = true;
                _trayService?.ShowBalloon(
                    "WinPulse 已常駐右下角工具列",
                    "點擊系統匣圖示可重新開啟主視窗；按右鍵可快速釋放記憶體或完全結束。");
            }
            return;
        }

        if (!_isExplicitExit)
        {
            _isExplicitExit = true;
            _liveMonitorTimer.Stop();
            _miniMonitor?.Close();
            _trayService?.Dispose();
            Application.Current.Shutdown();
        }
    }

    public void RestoreFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        });
    }

    private void ExitApplicationCompletely()
    {
        Dispatcher.Invoke(() =>
        {
            _isExplicitExit = true;
            _liveMonitorTimer.Stop();
            _miniMonitor?.Close();
            _trayService?.Dispose();
            Application.Current.Shutdown();
        });
    }

    private bool IsDryRun => ChkDryRun.IsChecked == true;

    private async void InitializeCoreOnStartup(bool startMinimized)
    {
        if (_isCoreInitialized) return;
        _isCoreInitialized = true;

        UpdateAdminBadge();
        PortableBadge.Visibility = AppPaths.IsPortableMode ? Visibility.Visible : Visibility.Collapsed;
        InitDataCollections();
        PopulateLargeFileDriveScopes();
        ApplySavedSettingsToUi();
        InitTrayIcon();

        AppendLog(AppPaths.IsPortableMode
            ? $"WinPulse v{UpdateCheckService.CurrentVersionText}（攜帶版）已啟動，資料目錄：{AppPaths.DataRoot}"
            : $"WinPulse v{UpdateCheckService.CurrentVersionText} 已啟動。");
        if (startMinimized)
            AppendLog("[靜默啟動] 已依開機設定直接常駐於右下角系統匣。");
        if (!ProcessRunner.IsAdministrator())
            AppendLog("[提示] 目前以一般權限執行：瀏覽與掃描不受影響；如需執行全系統優化、WinSxS 清理、磁碟最佳化或 DNS 切換，請點左下角「提權」。");

        await RefreshEverythingAsync();
        StartLiveMonitorLoop();

        if (_settings.ShowMiniMonitor)
            ShowOrCreateMiniMonitor();

        if (_settings.AutoCheckUpdates)
            _ = RunSilentStartupUpdateCheckAsync();
    }

    private async Task RunSilentStartupUpdateCheckAsync()
    {
        await Task.Delay(3500);
        var result = await UpdateCheckService.CheckLatestAsync();
        if (result.Success && result.HasUpdate)
        {
            Dispatcher.Invoke(() =>
            {
                _latestReleaseUrl = result.ReleaseUrl;
                TxtUpdateBannerMsg.Text = $"發現 WinPulse 新版本 v{result.LatestVersion}（目前 v{result.CurrentVersion}），建議下載新版攜帶包。";
                UpdateBanner.Visibility = Visibility.Visible;
                AppendLog($"[自動檢查更新] 發現新版本 v{result.LatestVersion}：{result.ReleaseUrl}");
            });
        }
    }

    private void BtnOpenReleasePage_Click(object sender, RoutedEventArgs e)
    {
        var url = string.IsNullOrWhiteSpace(_latestReleaseUrl)
            ? "https://github.com/c07411994-star/WinPulse-Optimizer/releases"
            : _latestReleaseUrl;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* ignore */ }
    }

    private void BtnDismissUpdateBanner_Click(object sender, RoutedEventArgs e) =>
        UpdateBanner.Visibility = Visibility.Collapsed;

    private void ApplySavedSettingsToUi()
    {
        _isInitializingSettings = true;
        try
        {
            _settings = SettingsService.Load();
            ChkMinimizeToTray.IsChecked = _settings.MinimizeToTrayOnClose;
            ChkStartWithWindows.IsChecked = SettingsService.IsStartWithWindowsEnabled();
            ChkAutoCheckUpdates.IsChecked = _settings.AutoCheckUpdates;

            _smartRamThreshold = _settings.SmartRamThreshold;
            foreach (ComboBoxItem item in CmbSmartRamThreshold.Items)
            {
                if (item.Tag?.ToString() == _smartRamThreshold.ToString())
                {
                    CmbSmartRamThreshold.SelectedItem = item;
                    break;
                }
            }

            ChkSmartRamAuto.IsChecked = _settings.SmartRamAutoEnabled;
            TxtAutoRamStatus.Text = _settings.SmartRamAutoEnabled
                ? $"監控中（超過 {_smartRamThreshold}% 自動釋放）"
                : "已關閉";
        }
        finally
        {
            _isInitializingSettings = false;
        }
    }

    private void SaveCurrentSettings()
    {
        if (_isInitializingSettings) return;
        _settings.MinimizeToTrayOnClose = ChkMinimizeToTray.IsChecked == true;
        _settings.SmartRamAutoEnabled = ChkSmartRamAuto.IsChecked == true;
        _settings.SmartRamThreshold = _smartRamThreshold;
        _settings.AutoCheckUpdates = ChkAutoCheckUpdates.IsChecked == true;
        SettingsService.Save(_settings);
    }

    private void ChkAutoCheckUpdates_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        SaveCurrentSettings();
    }

    private void ChkMinimizeToTray_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        SaveCurrentSettings();
    }

    private void ChkStartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        bool enable = ChkStartWithWindows.IsChecked == true;
        if (SettingsService.SetStartWithWindows(enable, out var msg))
        {
            AppendLog($"[開機啟動] {msg}");
            SetBusy(false, msg, isFinished: false);
        }
        else
        {
            AppendLog($"[開機啟動] {msg}");
            _isInitializingSettings = true;
            ChkStartWithWindows.IsChecked = !enable;
            _isInitializingSettings = false;
        }
    }

    private async void BtnCheckAppUpdate_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在連線 GitHub 檢查 WinPulse 最新版本...");
        var result = await UpdateCheckService.CheckLatestAsync();
        AppendLog($"[版本檢查] {result.Message}");
        SetBusy(false, result.Success
            ? (result.HasUpdate ? $"發現新版本 v{result.LatestVersion}！" : $"目前 v{result.CurrentVersion} 已是最新版本")
            : "無法連線檢查更新");

        if (result.Success && result.HasUpdate)
        {
            var go = MessageBox.Show(result.Message, "發現新版本", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (go == MessageBoxResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo(result.ReleaseUrl) { UseShellExecute = true }); }
                catch { /* ignore */ }
            }
        }
        else
        {
            MessageBox.Show(result.Message, "版本檢查", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    private void InitTrayIcon()
    {
        _trayService = new TrayIconService(
            onRestoreMain: RestoreFromTray,
            onToggleMiniMonitor: () => Dispatcher.Invoke(() => BtnToggleMiniMonitor_Click(this, new RoutedEventArgs())),
            onQuickTrimMemory: async () =>
            {
                var (_, freedMb) = await _memoryService.OptimizeMemoryAsync(IsDryRun, AppendLog);
                await Dispatcher.InvokeAsync(async () => await RefreshRamCardOnlyAsync());
                return freedMb;
            },
            onExitApp: ExitApplicationCompletely);
    }

    private void StartLiveMonitorLoop()
    {
        _monitorService.Sample(); // 初始化基準
        _liveMonitorTimer.Interval = TimeSpan.FromSeconds(2);
        _liveMonitorTimer.Tick += LiveMonitorTimer_Tick;
        _liveMonitorTimer.Start();
    }

    private async void LiveMonitorTimer_Tick(object? sender, EventArgs e)
    {
        var snap = _monitorService.Sample();
        _lastRamUsagePct = snap.RamUsagePercent;

        TxtLiveCpuPct.Text = $"CPU {snap.CpuUsagePercent}%";
        TxtRamSummary.Text = $"{snap.RamUsedGb:0.0} / {snap.RamTotalGb:0.0} GB ({snap.RamUsagePercent}%)";
        BarRam.Value = snap.RamUsagePercent;
        TxtPerfRamLive.Text = $"RAM {snap.RamUsagePercent}%（可用 {snap.RamAvailGb:0.0} GB）";

        _miniMonitor?.UpdateTelemetry(snap);
        _trayService?.UpdateHoverText(snap.CpuUsagePercent, snap.RamUsagePercent);

        // 智慧自動釋放記憶體（附 5 分鐘冷卻防卡頓）
        if (ChkSmartRamAuto.IsChecked == true && !_autoRamRunning && !_isBusy)
        {
            var cooldownPassed = (DateTime.Now - _lastAutoRamRelease) >= TimeSpan.FromMinutes(5);
            if (snap.RamUsagePercent >= _smartRamThreshold && cooldownPassed)
            {
                _autoRamRunning = true;
                _lastAutoRamRelease = DateTime.Now;
                try
                {
                    var (_, freedMb) = await _memoryService.OptimizeMemoryAsync(IsDryRun, AppendLog);
                    TxtAutoRamStatus.Text = $"已自動釋放 +{freedMb:0} MB ({DateTime.Now:HH:mm})";
                    AppendLog($"[智慧監控] 記憶體達 {snap.RamUsagePercent}%（門檻 {_smartRamThreshold}%），已自動釋放約 {freedMb:0.0} MB。");
                }
                finally
                {
                    _autoRamRunning = false;
                }
            }
        }
    }

    private void UpdateHealthScore()
    {
        // 1. 安全優化完成度 (40分)
        var safeItems = _privacyTweaks.Concat(_performanceTweaks).Where(t => t.IncludeInOneClick).ToList();
        int safeApplied = safeItems.Count(t => t.IsCurrentlyApplied);
        int optScore = safeItems.Count > 0 ? (int)Math.Round(safeApplied * 40.0 / safeItems.Count) : 40;

        // 2. 系統碟空間與硬碟健康 (25分)
        int diskScore = 25;
        if (_lastDriveUsagePct >= 90) diskScore -= 12;
        else if (_lastDriveUsagePct >= 80) diskScore -= 6;
        bool hasDiskAlert = _diskItems.Any(d =>
            d.HealthStatus.Equals("Warning", StringComparison.OrdinalIgnoreCase) ||
            d.HealthStatus.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase));
        if (hasDiskAlert) diskScore -= 10;
        diskScore = Math.Max(0, diskScore);

        // 3. 暫存檔清理狀態 (20分)
        long cleanBytes = _cleanupItems.Sum(i => i.SizeBytes);
        double cleanMb = cleanBytes / (1024d * 1024d);
        int cleanScore = cleanMb switch
        {
            <= 150 => 20,
            <= 600 => 15,
            <= 1500 => 10,
            _ => 5
        };

        // 4. 記憶體負載 (15分)
        int ramScore = _lastRamUsagePct switch
        {
            <= 65 => 15,
            <= 80 => 11,
            <= 90 => 6,
            _ => 2
        };

        int total = Math.Clamp(optScore + diskScore + cleanScore + ramScore, 0, 100);
        TxtHealthScore.Text = total.ToString();

        (string grade, string fgHex, string bgHex, string bdHex) = total switch
        {
            >= 85 => ("極佳", "#34D399", "#132A24", "#10B981"),
            >= 70 => ("良好", "#38BDF8", "#13283D", "#0EA5E9"),
            >= 55 => ("普通", "#FBBF24", "#271F12", "#F59E0B"),
            _ => ("建議優化", "#FCA5A5", "#2A1419", "#EF4444")
        };

        TxtHealthGrade.Text = grade;
        TxtHealthGrade.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex));
        HealthGradePill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
        HealthGradePill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bdHex));
        HealthScoreRing.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bdHex));

        var scoreTooltip =
            $"系統健康評分明細（總分 {total} / 100）：\n" +
            $"• 安全優化完成度：{optScore} / 40（已套用 {safeApplied}/{safeItems.Count} 項）\n" +
            $"• 磁碟空間與硬碟健康：{diskScore} / 25{(hasDiskAlert ? "（偵測到硬碟健康警告）" : "")}\n" +
            $"• 暫存檔清潔度：{cleanScore} / 20（可清理 {CleanupItem.FormatBytes(cleanBytes)}）\n" +
            $"• 即時記憶體餘裕：{ramScore} / 15（目前 {_lastRamUsagePct}%）";
        HealthScoreRing.ToolTip = scoreTooltip;
    }

    private void ShowOrCreateMiniMonitor()
    {
        if (_miniMonitor is null)
        {
            _miniMonitor = new MiniMonitorWindow(
                onQuickBoost: async () =>
                {
                    var (_, freedMb) = await _memoryService.OptimizeMemoryAsync(IsDryRun, AppendLog);
                    await RefreshRamCardOnlyAsync();
                    return freedMb;
                },
                onRestoreMain: RestoreFromTray,
                onHidden: () =>
                {
                    BtnToggleMiniMonitor.Content = "懸浮監控";
                    _settings.ShowMiniMonitor = false;
                    SettingsService.Save(_settings);
                },
                savedLeft: _settings.MiniMonitorLeft,
                savedTop: _settings.MiniMonitorTop,
                onPositionSaved: (left, top) =>
                {
                    _settings.MiniMonitorLeft = left;
                    _settings.MiniMonitorTop = top;
                    SettingsService.Save(_settings);
                });
        }

        _miniMonitor.UpdateTelemetry(_monitorService.Sample());
        _miniMonitor.Show();
        BtnToggleMiniMonitor.Content = "隱藏懸浮";
        _settings.ShowMiniMonitor = true;
        SettingsService.Save(_settings);
    }

    private void BtnToggleMiniMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (_miniMonitor is not null && _miniMonitor.IsVisible)
        {
            _miniMonitor.Hide();
            BtnToggleMiniMonitor.Content = "懸浮監控";
            _settings.ShowMiniMonitor = false;
            SettingsService.Save(_settings);
        }
        else
        {
            ShowOrCreateMiniMonitor();
        }
    }

    private void ChkSmartRamAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        bool on = ChkSmartRamAuto.IsChecked == true;
        TxtAutoRamStatus.Text = on ? $"監控中（超過 {_smartRamThreshold}% 自動釋放）" : "已關閉";
        SaveCurrentSettings();
        AppendLog(on
            ? $"[智慧記憶體] 已開啟自動釋放（門檻 {_smartRamThreshold}%，冷卻 5 分鐘，已自動記憶設定）。"
            : "[智慧記憶體] 已關閉自動釋放（已自動記憶設定）。");
    }

    private void CmbSmartRamThreshold_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings) return;
        var tag = (CmbSmartRamThreshold.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (int.TryParse(tag, out var pct))
        {
            _smartRamThreshold = pct;
            SaveCurrentSettings();
            if (ChkSmartRamAuto.IsChecked == true)
                TxtAutoRamStatus.Text = $"監控中（超過 {_smartRamThreshold}% 自動釋放）";
        }
    }

    private void InitDataCollections()
    {
        foreach (var item in _cleanupService.CreateDefaultItems())
            _cleanupItems.Add(item);
        ListCleanup.ItemsSource = _cleanupItems;

        var allTweaks = _tweakCatalog.CreateAllTweaks();
        foreach (var t in allTweaks.Where(t => t.Category == TweakCategory.Privacy))
            _privacyTweaks.Add(t);
        foreach (var t in allTweaks.Where(t => t.Category == TweakCategory.Performance))
            _performanceTweaks.Add(t);

        ListPrivacyTweaks.ItemsSource = _privacyTweaks;
        ListPerformanceTweaks.ItemsSource = _performanceTweaks;

        foreach (var app in _debloatService.CreateCatalog())
            _bloatApps.Add(app);
        ListBloatware.ItemsSource = _bloatApps;

        ListStartupApps.ItemsSource = _startupApps;
        ListSnapshots.ItemsSource = _snapshots;
        ListDiskOptimize.ItemsSource = _diskItems;
        ListLargeFiles.ItemsSource = _largeFiles;
        ListWingetApps.ItemsSource = _wingetApps;
        ListDuplicateFiles.ItemsSource = _duplicateFiles;
        ListEmptyFolders.ItemsSource = _emptyFolders;
        ListInstalledSoftware.ItemsSource = _filteredInstalledSoftware;
    }

    private void PopulateLargeFileDriveScopes()
    {
        foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && !x.Name.Equals(@"C:\", StringComparison.OrdinalIgnoreCase)))
        {
            var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? $"磁碟 ({d.Name})" : $"{d.VolumeLabel} ({d.Name})";
            CmbLargeScope.Items.Add(new ComboBoxItem { Content = label, Tag = d.Name });
        }
    }

    private void UpdateAdminBadge()
    {
        bool isAdmin = ProcessRunner.IsAdministrator();
        if (isAdmin)
        {
            TxtAdminStatus.Text = "● 系統管理員模式";
            TxtAdminStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
            AdminBadgeBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#122721"));
            AdminBadgeBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981"));
            BtnElevate.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtAdminStatus.Text = "● 一般權限";
            TxtAdminStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FBBF24"));
            AdminBadgeBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#271F12"));
            AdminBadgeBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
            BtnElevate.Visibility = Visibility.Visible;
        }
    }

    private async Task RefreshEverythingAsync()
    {
        if (_isBusy) return;
        SetBusy(true, "正在偵測系統狀態與掃描可清理空間...");
        try
        {
            var overview = await ProcessRunner.GetSystemOverviewAsync();
            TxtOsName.Text = overview.OsName;
            TxtOsBuild.Text = overview.OsBuild;
            TxtCpuName.Text = overview.CpuName;
            TxtRamSummary.Text = $"{overview.RamUsedGb:0.0} / {overview.RamTotalGb:0.0} GB ({overview.RamUsagePercent}%)";
            BarRam.Value = overview.RamUsagePercent;
            _lastRamUsagePct = overview.RamUsagePercent;
            TxtDiskSummary.Text = $"可用 {overview.SystemDriveFreeGb:0.0} / {overview.SystemDriveTotalGb:0.0} GB";
            BarDisk.Value = overview.SystemDriveUsagePercent;
            _lastDriveUsagePct = overview.SystemDriveUsagePercent;
            _activePowerPlan = overview.ActivePowerPlan;
            TxtActivePowerPlan.Text = $"目前使用中：{overview.ActivePowerPlan}";
            TxtPowerPlanBrief.Text = $"電源計畫：{overview.ActivePowerPlan}";

            _tweakCatalog.RefreshStatus(_privacyTweaks);
            _tweakCatalog.RefreshStatus(_performanceTweaks);
            UpdateOptimizationSummary();

            ReloadStartupItems();
            ReloadAdapters();
            ReloadSnapshots();

            await ReloadDisksInternalAsync();
            await RefreshAutoMaintStatusAsync();
            await _cleanupService.ScanAsync(_cleanupItems, AppendLog);
            UpdateCleanupTotalHeader();
            UpdateHealthScore();

            var totalClean = CleanupItem.FormatBytes(_cleanupItems.Sum(i => i.SizeBytes));
            var warningDisk = _diskItems.FirstOrDefault(d => d.HealthStatus.Equals("Warning", StringComparison.OrdinalIgnoreCase) || d.HealthStatus.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase));
            var extra = warningDisk is not null ? $"｜注意：{warningDisk.HeaderTitle} 回報健康警告" : "";
            SetBusy(false, $"系統偵測完成｜可安全清理約 {totalClean}{extra}", isFinished: false);
        }
        catch
        {
            SetBusy(false, "系統偵測完成", isFinished: false);
        }
    }

    private async Task ReloadDisksInternalAsync()
    {
        var disks = await _diskService.LoadDisksAsync(AppendLog);
        _diskItems.Clear();
        foreach (var d in disks)
            _diskItems.Add(d);
    }

    private void UpdateOptimizationSummary()
    {
        var all = _privacyTweaks.Concat(_performanceTweaks).ToList();
        var safeItems = all.Where(t => t.IncludeInOneClick).ToList();
        var safeApplied = safeItems.Count(t => t.IsCurrentlyApplied);
        TxtOptSummary.Text = $"{safeApplied} / {safeItems.Count} 項安全優化";
        UpdateHealthScore();
    }

    private void UpdateCleanupTotalHeader()
    {
        var total = _cleanupItems.Sum(i => i.SizeBytes);
        var formatted = CleanupItem.FormatBytes(total);
        TxtCleanupHeaderTotal.Text = $"可安全清理：約 {formatted}";
        TxtCleanableSummary.Text = $"可清理暫存：約 {formatted}";
    }

    private void ReloadStartupItems()
    {
        _startupApps.Clear();
        foreach (var item in _startupService.LoadStartupItems())
            _startupApps.Add(item);
    }

    private void ReloadAdapters()
    {
        var adapters = _networkService.GetActiveAdapters();
        CmbAdapters.ItemsSource = adapters;
        if (adapters.Count > 0)
            CmbAdapters.SelectedIndex = 0;
    }

    private void ReloadSnapshots()
    {
        _snapshots.Clear();
        foreach (var snap in _backupService.LoadSnapshots())
            _snapshots.Add(snap);

        EmptyBackupCard.Visibility = _snapshots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetBusy(bool busy, string status, bool isFinished = true)
    {
        _isBusy = busy;
        Dispatcher.Invoke(() =>
        {
            TxtStatusMessage.Text = status;
            MainProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            MainProgressBar.IsIndeterminate = busy;
            if (!busy) MainProgressBar.Value = 0;
            BtnOneClickOptimize.IsEnabled = !busy;
            BtnRestoreLatest.IsEnabled = !busy;

            if (busy)
            {
                TxtStatusBadge.Text = "⏳ 執行中";
                TxtStatusBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
                StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#13283D"));
                StatusPillBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0EA5E9"));
            }
            else if (isFinished)
            {
                TxtStatusBadge.Text = "✔ 已完成";
                TxtStatusBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
                StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#132A24"));
                StatusPillBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981"));
            }
            else
            {
                TxtStatusBadge.Text = "● 就緒";
                TxtStatusBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
                StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#182234"));
                StatusPillBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));
            }
        });
    }

    private void ReportProgress(double percent, string status)
    {
        Dispatcher.Invoke(() =>
        {
            MainProgressBar.Visibility = Visibility.Visible;
            MainProgressBar.IsIndeterminate = false;
            MainProgressBar.Value = Math.Clamp(percent, 0, 100);
            TxtStatusMessage.Text = $"{status}（{percent:0.0}%）";
        });
    }

    private void UpdateDetailsButtonText()
    {
        BtnToggleDetails.Content = _isDetailsExpanded
            ? $"收合詳細內容 ({_logLineCount}) ▾"
            : (_logLineCount > 0 ? $"詳細內容 ({_logLineCount}) ▴" : "詳細內容 ▴");
    }

    private void AppendLog(string message)
    {
        Dispatcher.Invoke(() =>
        {
            _logLineCount++;
            var line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
            TxtLogOutput.AppendText(line);
            TxtLogOutput.ScrollToEnd();
            UpdateDetailsButtonText();
        });
    }

    private void BtnToggleDetails_Click(object sender, RoutedEventArgs e)
    {
        _isDetailsExpanded = !_isDetailsExpanded;
        DetailsLogPanel.Visibility = _isDetailsExpanded ? Visibility.Visible : Visibility.Collapsed;
        UpdateDetailsButtonText();
    }

    // ==================== 主導覽與頁內子分頁切換 ====================
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageDashboard is null) return;
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;

        PageDashboard.Visibility = tag == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        PageCleanup.Visibility = tag == "Cleanup" ? Visibility.Visible : Visibility.Collapsed;
        PagePerformance.Visibility = tag == "Performance" ? Visibility.Visible : Visibility.Collapsed;
        PagePrivacy.Visibility = tag == "Privacy" ? Visibility.Visible : Visibility.Collapsed;
        PageUpdates.Visibility = tag == "Updates" ? Visibility.Visible : Visibility.Collapsed;
        PageNetwork.Visibility = tag == "Network" ? Visibility.Visible : Visibility.Collapsed;
        PageBackup.Visibility = tag == "Backup" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CleanSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelCleanTemp is null) return;
        bool isTemp = SubCleanTemp.IsChecked == true;
        PanelCleanTemp.Visibility = isTemp ? Visibility.Visible : Visibility.Collapsed;
        ActionsCleanTemp.Visibility = isTemp ? Visibility.Visible : Visibility.Collapsed;
        PanelCleanWinSxS.Visibility = SubCleanWinSxS.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCleanLarge.Visibility = SubCleanLarge.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCleanDupEmpty.Visibility = SubCleanDupEmpty.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackupSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelBackupSnapshots is null) return;
        bool isSnap = SubBackupSnapshots.IsChecked == true;
        PanelBackupSnapshots.Visibility = isSnap ? Visibility.Visible : Visibility.Collapsed;
        ActionsBackupSnapshots.Visibility = isSnap ? Visibility.Visible : Visibility.Collapsed;
        PanelBackupAuto.Visibility = SubBackupAuto.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PerfSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelPerfTweaks is null) return;
        bool isDisk = SubPerfDisk.IsChecked == true;
        bool isStartup = SubPerfStartup.IsChecked == true;
        PanelPerfTweaks.Visibility = SubPerfTweaks.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelPerfDisk.Visibility = isDisk ? Visibility.Visible : Visibility.Collapsed;
        PanelPerfStartup.Visibility = isStartup ? Visibility.Visible : Visibility.Collapsed;
        ActionsPerfDisk.Visibility = isDisk ? Visibility.Visible : Visibility.Collapsed;
        ActionsPerfStartup.Visibility = isStartup ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PrivSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelPrivTweaks is null) return;
        bool isTweaks = SubPrivTweaks.IsChecked == true;
        bool isBloat = SubPrivBloat.IsChecked == true;
        PanelPrivTweaks.Visibility = isTweaks ? Visibility.Visible : Visibility.Collapsed;
        PanelPrivBloat.Visibility = isBloat ? Visibility.Visible : Visibility.Collapsed;
        ActionsPrivTweaks.Visibility = isTweaks ? Visibility.Visible : Visibility.Collapsed;
        ActionsPrivBloat.Visibility = isBloat ? Visibility.Visible : Visibility.Collapsed;
    }

    private void QuickLargeFilesBtn_Click(object sender, RoutedEventArgs e)
    {
        NavCleanup.IsChecked = true;
        SubCleanLarge.IsChecked = true;
    }

    private void QuickDiskOptBtn_Click(object sender, RoutedEventArgs e)
    {
        NavPerformance.IsChecked = true;
        SubPerfDisk.IsChecked = true;
    }

    private void QuickUpdatesBtn_Click(object sender, RoutedEventArgs e) => NavUpdates.IsChecked = true;

    private async void SoftSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelSoftUpdates is null) return;
        bool isUpd = SubSoftUpdates.IsChecked == true;
        PanelSoftUpdates.Visibility = isUpd ? Visibility.Visible : Visibility.Collapsed;
        ActionsSoftUpdates.Visibility = isUpd ? Visibility.Visible : Visibility.Collapsed;
        PanelSoftUninstall.Visibility = !isUpd ? Visibility.Visible : Visibility.Collapsed;
        ActionsSoftUninstall.Visibility = !isUpd ? Visibility.Visible : Visibility.Collapsed;

        if (!isUpd && !_installedAppsLoaded)
            await ReloadInstalledSoftwareAsync();
    }

    private async Task ReloadInstalledSoftwareAsync()
    {
        if (_isBusy) return;
        SetBusy(true, "正在載入本機已安裝傳統應用程式清單...");
        try
        {
            _allInstalledSoftware = await _uninstallerService.LoadInstalledProgramsAsync(AppendLog);
            _installedAppsLoaded = true;
            ApplyInstalledSoftwareFilterAndSort();
        }
        finally
        {
            SetBusy(false, $"已載入 {_allInstalledSoftware.Count} 款已安裝程式", isFinished: false);
        }
    }

    private void UpdateUninstallSortDirButton()
    {
        if (BtnUninstallSortDir is null) return;
        var tag = (CmbUninstallSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "name";
        BtnUninstallSortDir.Content = (tag, _uninstallSortDescending) switch
        {
            ("name", false) => "A → Z ▴",
            ("name", true) => "Z → A ▾",
            ("size", true) => "大 → 小 ▾",
            ("size", false) => "小 → 大 ▴",
            ("date", true) => "新 → 舊 ▾",
            ("date", false) => "舊 → 新 ▴",
            ("lastused", true) => "最近 → 最久 ▾",
            ("lastused", false) => "最久 → 最近 ▴",
            ("advice", true) => "建議移除優先 ▾",
            ("advice", false) => "核心保留優先 ▴",
            _ => _uninstallSortDescending ? "降冪 ▾" : "升冪 ▴"
        };
    }

    private void ApplyInstalledSoftwareFilterAndSort()
    {
        if (TxtUninstallSearch is null) return;
        var keyword = TxtUninstallSearch.Text?.Trim() ?? "";
        TxtUninstallPlaceholder.Visibility = string.IsNullOrEmpty(keyword) ? Visibility.Visible : Visibility.Collapsed;

        IEnumerable<InstalledSoftwareItem> query = _allInstalledSoftware;
        if (ChkOnlySuggestedRemove.IsChecked == true)
            query = query.Where(i => i.IsSuggestedToReview);

        if (!string.IsNullOrEmpty(keyword))
        {
            query = query.Where(i =>
                i.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                i.Publisher.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                i.AdviceBadgeLabel.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        var sortTag = (CmbUninstallSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "name";
        UpdateUninstallSortDirButton();

        query = (sortTag, _uninstallSortDescending) switch
        {
            ("name", false) => query.OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            ("name", true) => query.OrderByDescending(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            ("size", true) => query.OrderByDescending(i => i.EstimatedSizeKb).ThenBy(i => i.DisplayName),
            ("size", false) => query.OrderBy(i => i.EstimatedSizeKb <= 0 ? long.MaxValue : i.EstimatedSizeKb).ThenBy(i => i.DisplayName),
            ("date", true) => query.OrderByDescending(i => i.InstallDateRaw).ThenBy(i => i.DisplayName),
            ("date", false) => query.OrderBy(i => string.IsNullOrEmpty(i.InstallDateRaw) ? "99999999" : i.InstallDateRaw).ThenBy(i => i.DisplayName),
            ("lastused", true) => query.OrderByDescending(i => i.LastUsedTime ?? DateTime.MinValue).ThenBy(i => i.DisplayName),
            ("lastused", false) => query.OrderBy(i => i.LastUsedTime.HasValue ? 0 : 1).ThenBy(i => i.LastUsedTime ?? DateTime.MaxValue).ThenBy(i => i.DisplayName),
            ("advice", true) => query.OrderByDescending(i => i.RemovalPriority).ThenByDescending(i => i.EstimatedSizeKb).ThenBy(i => i.DisplayName),
            ("advice", false) => query.OrderBy(i => i.RemovalPriority).ThenBy(i => i.DisplayName),
            _ => query.OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
        };

        var result = query.ToList();
        _filteredInstalledSoftware.Clear();
        foreach (var item in result)
            _filteredInstalledSoftware.Add(item);

        int suggestedTotal = _allInstalledSoftware.Count(i => i.IsSuggestedToReview);
        TxtUninstallCount.Text = (string.IsNullOrEmpty(keyword) && ChkOnlySuggestedRemove.IsChecked != true)
            ? $"共 {result.Count} 款軟體（其中 {suggestedTotal} 款標記為建議檢視／移除）"
            : $"顯示 {result.Count} / {_allInstalledSoftware.Count} 款軟體";
    }

    private async void BtnReloadInstalledApps_Click(object sender, RoutedEventArgs e) =>
        await ReloadInstalledSoftwareAsync();

    private void TxtUninstallSearch_TextChanged(object sender, TextChangedEventArgs e) =>
        ApplyInstalledSoftwareFilterAndSort();

    private void CmbUninstallSort_Changed(object sender, SelectionChangedEventArgs e)
    {
        var tag = (CmbUninstallSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "name";
        // 切換類別時套用最直覺的預設方向（名稱預設 A→Z，其餘預設降冪）
        _uninstallSortDescending = tag != "name";
        UpdateUninstallSortDirButton();
        if (_installedAppsLoaded)
            ApplyInstalledSoftwareFilterAndSort();
    }

    private void BtnUninstallSortDir_Click(object sender, RoutedEventArgs e)
    {
        _uninstallSortDescending = !_uninstallSortDescending;
        UpdateUninstallSortDirButton();
        if (_installedAppsLoaded)
            ApplyInstalledSoftwareFilterAndSort();
    }

    private void ChkOnlySuggestedRemove_Changed(object sender, RoutedEventArgs e)
    {
        if (_installedAppsLoaded)
            ApplyInstalledSoftwareFilterAndSort();
    }

    private void BtnOpenSoftwareFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is InstalledSoftwareItem item)
            SoftwareUninstallerService.OpenInstallFolder(item.InstallLocation);
    }

    private async void BtnUninstallSoftware_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.DataContext is not InstalledSoftwareItem item) return;

        var confirm = MessageBox.Show(
            $"確定要{(IsDryRun ? "模擬" : "")}解除安裝「{item.DisplayName}」嗎？\n\n將啟動該軟體官方解除安裝程式。",
            "確認解除安裝",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, $"正在解除安裝「{item.DisplayName}」...");
        string summary = $"「{item.DisplayName}」解除安裝作業結束";
        List<string> leftovers = [];
        try
        {
            var (launched, foundLeftovers) = await _uninstallerService.UninstallAsync(item, IsDryRun, AppendLog);
            leftovers = foundLeftovers;
            summary = launched
                ? (IsDryRun ? $"模擬預覽：將啟動「{item.DisplayName}」解除安裝程式" : $"「{item.DisplayName}」解除安裝程式已結束")
                : $"無法啟動「{item.DisplayName}」解除安裝程式";
        }
        finally
        {
            SetBusy(false, summary);
        }

        if (!IsDryRun)
        {
            await ReloadInstalledSoftwareAsync();

            if (leftovers.Count > 0)
            {
                var choice = MessageBox.Show(
                    $"偵測到「{item.DisplayName}」的原始安裝資料夾仍有殘留檔案：\n\n{string.Join("\n", leftovers)}\n\n是否要將該殘留資料夾安全移至 Windows 資源回收筒？\n（選「否」則不更動，您可自行檢視）",
                    "偵測到解除安裝殘留目錄",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (choice == MessageBoxResult.Yes)
                {
                    int moved = 0;
                    foreach (var dir in leftovers)
                    {
                        if (DuplicateAndEmptyCleanerService.MoveToRecycleBin(dir))
                        {
                            moved++;
                            AppendLog($"[殘留清理] 已將殘留目錄移至資源回收筒：{dir}");
                        }
                    }
                    SetBusy(false, $"已將 {moved} 個殘留資料夾移至資源回收筒");
                }
            }
        }
    }

    // ==================== 頂部四張 KPI 卡片點擊詳情 ====================
    private void CardOs_Click(object sender, MouseButtonEventArgs e)
    {
        _activePowerPlan = ProcessRunner.GetActivePowerPlanName();
        TxtActivePowerPlan.Text = $"目前使用中：{_activePowerPlan}";
        TxtPowerPlanBrief.Text = $"電源計畫：{_activePowerPlan}";
        DetailWindow.ShowOsDetail(this, _activePowerPlan);
    }

    private void CardRam_Click(object sender, MouseButtonEventArgs e)
    {
        DetailWindow.ShowRamDetail(this, IsDryRun, AppendLog);
        _ = RefreshRamCardOnlyAsync();
    }

    private void CardDisk_Click(object sender, MouseButtonEventArgs e)
    {
        DetailWindow.ShowDiskDetail(
            this,
            IsDryRun,
            AppendLog,
            jumpToCleanup: () => { NavCleanup.IsChecked = true; SubCleanTemp.IsChecked = true; },
            jumpToLargeFiles: () => { NavCleanup.IsChecked = true; SubCleanLarge.IsChecked = true; });
    }

    private void CardOpt_Click(object sender, MouseButtonEventArgs e)
    {
        var safeTweaks = _privacyTweaks.Concat(_performanceTweaks).Where(t => t.IncludeInOneClick);
        DetailWindow.ShowOptimizationDetail(
            this,
            safeTweaks,
            _cleanupItems,
            () => NavPrivacy.IsChecked = true,
            () => NavPerformance.IsChecked = true,
            () => NavCleanup.IsChecked = true);
    }

    private async Task RefreshRamCardOnlyAsync()
    {
        var overview = await ProcessRunner.GetSystemOverviewAsync();
        TxtRamSummary.Text = $"{overview.RamUsedGb:0.0} / {overview.RamTotalGb:0.0} GB ({overview.RamUsagePercent}%)";
        BarRam.Value = overview.RamUsagePercent;
    }

    private void ChkDryRun_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        AppendLog(IsDryRun
            ? "[模式切換] 已開啟「模擬預覽」，所有操作僅列出步驟，不寫入系統。"
            : "[模式切換] 已關閉模擬預覽，接下來的操作將實際套用至系統（並自動備份）。");
    }

    private void BtnElevate_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessRunner.RestartAsAdministrator())
        {
            if (Application.Current is App app)
                app.ReleaseSingleInstanceForRelaunch();
            ExitApplicationCompletely();
        }
        else
        {
            AppendLog("[提示] 您取消了系統管理員權限授權。");
        }
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        TxtLogOutput.Clear();
        _logLineCount = 0;
        UpdateDetailsButtonText();
    }

    private async void BtnRefreshAll_Click(object sender, RoutedEventArgs e) => await RefreshEverythingAsync();

    // ==================== 一鍵安全優化 ====================
    private async void BtnOneClickOptimize_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        var modeText = IsDryRun ? "【模擬預覽】" : "";
        var confirm = MessageBox.Show(
            $"{modeText}即將執行「一鍵安全優化」：\n\n" +
            "1. 建立 Windows 系統還原點與登錄檔備份快照\n" +
            "2. 清理系統暫存檔、更新快取、縮圖與瀏覽器快取\n" +
            "3. 套用全部「安全」等級隱私去廣告與遊戲效能微調\n" +
            "4. 安全整理閒置記憶體並清除 DNS 快取\n\n" +
            "所有登錄檔變更均可透過「還原上次變更」完全復原，是否繼續？",
            "確認執行一鍵安全優化",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, $"{modeText}正在執行一鍵安全優化...");
        string finalSummary = $"{modeText}一鍵安全優化已結束";
        try
        {
            AppendLog($"========== 開始執行{modeText}一鍵安全優化 ==========");
            ReportProgress(15, $"{modeText}步驟 1/4：建立系統還原點");
            await _backupService.CreateSystemRestorePointAsync("WinPulse 一鍵安全優化前備份", IsDryRun, AppendLog);

            ReportProgress(40, $"{modeText}步驟 2/4：清理安全暫存與快取");
            var safeCleanItems = _cleanupItems.Where(c => c.IncludeInOneClick).ToList();
            var (freedBytes, deletedFiles) = await _cleanupService.CleanAsync(safeCleanItems, IsDryRun, AppendLog);

            ReportProgress(70, $"{modeText}步驟 3/4：套用安全隱私與效能微調");
            var safeTweaks = _privacyTweaks.Concat(_performanceTweaks).Where(t => t.IncludeInOneClick).ToList();
            var (applied, skipped) = await _tweakCatalog.ApplyTweaksAsync(
                safeTweaks,
                _backupService,
                "一鍵安全優化自動快照",
                IsDryRun,
                AppendLog);

            ReportProgress(90, $"{modeText}步驟 4/4：整理閒置記憶體與清除 DNS");
            var (_, freedRamMb) = await _memoryService.OptimizeMemoryAsync(IsDryRun, AppendLog);
            await _networkService.FlushDnsAsync(IsDryRun, AppendLog);

            UpdateOptimizationSummary();
            UpdateCleanupTotalHeader();
            ReloadSnapshots();
            await RefreshRamCardOnlyAsync();
            ReportProgress(100, $"{modeText}一鍵優化完成");

            finalSummary = $"{modeText}一鍵優化完成：清理 {CleanupItem.FormatBytes(freedBytes)}、套用 {applied} 項優化、釋放 {freedRamMb:0} MB 記憶體";
            AppendLog($"========== {finalSummary} ==========");
            MessageBox.Show(
                $"{modeText}一鍵安全優化已完成！\n\n" +
                $"• 清理空間：{CleanupItem.FormatBytes(freedBytes)}（{deletedFiles:N0} 個檔案）\n" +
                $"• 套用安全優化：{applied} 項（略過 {skipped} 項）\n" +
                $"• 釋放閒置記憶體：約 {freedRamMb:0.0} MB\n" +
                $"• 備份狀態：{(IsDryRun ? "模擬模式未寫入" : "已自動建立登錄檔還原快照")}",
                "優化完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        finally
        {
            SetBusy(false, finalSummary);
        }
    }

    private async void BtnRestoreLatest_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        ReloadSnapshots();
        var latest = _snapshots.FirstOrDefault();
        if (latest is null)
        {
            MessageBox.Show("目前沒有可還原的備份快照紀錄。", "無備份快照", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await RestoreSnapshotWithConfirmAsync(latest);
    }

    // ==================== 空間清理、WinSxS 與大檔案分析 ====================
    private async void BtnScanCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在掃描磁碟暫存與快取空間...");
        string summary = "空間掃描完成";
        try
        {
            await _cleanupService.ScanAsync(_cleanupItems, AppendLog);
            UpdateCleanupTotalHeader();
            summary = $"空間掃描完成：共可安全釋放約 {CleanupItem.FormatBytes(_cleanupItems.Sum(i => i.SizeBytes))}";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnRunCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _cleanupItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("請先勾選至少一個要清理的項目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SetBusy(true, "正在清理勾選的暫存與快取檔案...");
        string summary = "清理完成";
        try
        {
            var (freed, count) = await _cleanupService.CleanAsync(selected, IsDryRun, AppendLog);
            UpdateCleanupTotalHeader();
            summary = $"清理完成：{(IsDryRun ? "模擬預計" : "已")}釋放 {CleanupItem.FormatBytes(freed)}（{count:N0} 個檔案）";
            AppendLog(summary);
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private void UpdateWinSxSProgressUi(double pct, string stage, string statusLine, bool isDone = false)
    {
        Dispatcher.Invoke(() =>
        {
            WinSxSProgressCard.Visibility = Visibility.Visible;
            TxtWinSxSStage.Text = stage;
            TxtWinSxSPercent.Text = $"{pct:0.0}%";
            BarWinSxS.Value = Math.Clamp(pct, 0, 100);
            TxtWinSxSLiveStatus.Text = statusLine;

            if (isDone)
            {
                WinSxSStagePill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#132A24"));
                WinSxSStagePill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981"));
                TxtWinSxSStage.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
                TxtWinSxSPercent.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
                BarWinSxS.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981"));
            }
            else
            {
                WinSxSStagePill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#13283D"));
                WinSxSStagePill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0EA5E9"));
                TxtWinSxSStage.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
                TxtWinSxSPercent.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
                BarWinSxS.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0EA5E9"));
            }
        });
    }

    private async void BtnAnalyzeWinSxS_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在分析 WinSxS 元件存放區...");
        BtnAnalyzeWinSxS.IsEnabled = false;
        BtnRunWinSxS.IsEnabled = false;

        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => TxtWinSxSElapsed.Text = $"已耗時 {sw.Elapsed:mm\\:ss}";
        TxtWinSxSElapsed.Text = "已耗時 00:00";
        UpdateWinSxSProgressUi(5, "分析中", "正在掃描 Windows 元件存放區，請稍候...");
        timer.Start();

        string summary = "WinSxS 分析完成";
        try
        {
            var report = await _networkService.AnalyzeWinSxSAsync(AppendLog, (pct, msg) =>
            {
                UpdateWinSxSProgressUi(pct, "分析中", msg);
                ReportProgress(pct, "WinSxS 元件空間分析中");
            });
            UpdateWinSxSProgressUi(100, "✔ 分析完成", report, isDone: true);
            summary = "WinSxS 元件存放區分析已完成";
        }
        finally
        {
            timer.Stop();
            sw.Stop();
            BtnAnalyzeWinSxS.IsEnabled = true;
            BtnRunWinSxS.IsEnabled = true;
            SetBusy(false, summary);
        }
    }

    private async void BtnRunWinSxSCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在執行 WinSxS 系統元件深度清理...");
        BtnAnalyzeWinSxS.IsEnabled = false;
        BtnRunWinSxS.IsEnabled = false;

        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => TxtWinSxSElapsed.Text = $"已耗時 {sw.Elapsed:mm\\:ss}";
        TxtWinSxSElapsed.Text = "已耗時 00:00";
        UpdateWinSxSProgressUi(3, IsDryRun ? "模擬預覽" : "深度清理中", "正在啟動 DISM 元件存放區清理作業（期間請勿關閉程式）...");
        timer.Start();

        string summary = "WinSxS 深度清理結束";
        try
        {
            var ok = await _networkService.RunWinSxSCleanupAsync(IsDryRun, AppendLog, (pct, msg) =>
            {
                UpdateWinSxSProgressUi(pct, IsDryRun ? "模擬預覽" : "深度清理中", msg);
                ReportProgress(pct, "WinSxS 深度清理進行中");
            });

            if (ok)
            {
                summary = IsDryRun
                    ? "模擬預覽完成：將執行 DISM WinSxS 舊版元件深度清理"
                    : $"WinSxS 系統元件深度清理已完成（耗時 {sw.Elapsed:mm\\:ss}）";
                UpdateWinSxSProgressUi(100, "✔ 清理完成", summary, isDone: true);
            }
            else
            {
                summary = "WinSxS 清理未完成（請確認已使用系統管理員權限）";
                UpdateWinSxSProgressUi(0, "未完成", summary, isDone: false);
            }
        }
        finally
        {
            timer.Stop();
            sw.Stop();
            BtnAnalyzeWinSxS.IsEnabled = true;
            BtnRunWinSxS.IsEnabled = true;
            SetBusy(false, summary);
        }
    }

    private async void BtnScanLargeFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var scope = (CmbLargeScope.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "user_folders";
        var minMbStr = (CmbLargeMinSize.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "100";
        long minBytes = long.TryParse(minMbStr, out var mb) ? mb * 1024L * 1024L : 100L * 1024L * 1024L;

        SetBusy(true, "正在掃描大檔案空間佔用排行...");
        string summary = "大檔案掃描完成";
        try
        {
            var files = await _largeFileService.ScanLargeFilesAsync(scope, minBytes, 25, AppendLog);
            _largeFiles.Clear();
            foreach (var f in files) _largeFiles.Add(f);
            EmptyLargeFilesCard.Visibility = _largeFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var totalTop = CleanupItem.FormatBytes(_largeFiles.Sum(f => f.SizeBytes));
            summary = _largeFiles.Count > 0
                ? $"大檔案掃描完成：列出前 {_largeFiles.Count} 大檔案（合計 {totalTop}）"
                : $"掃描完成：在此範圍未發現超過 {minMbStr} MB 的檔案";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private void BtnRevealLargeFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is LargeFileItem item)
            LargeFileScannerService.RevealInExplorer(item.FullPath);
    }

    // ==================== 重複大檔案與空資料夾清理 ====================
    private void BtnPickDupFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "選擇要掃描重複檔案或空資料夾的目錄"
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _dupScanScope = dlg.FolderName;
            TxtDupScopeDisplay.Text = dlg.FolderName;
        }
    }

    private void BtnResetDupFolder_Click(object sender, RoutedEventArgs e)
    {
        _dupScanScope = "user_folders";
        TxtDupScopeDisplay.Text = "使用者常用目錄（下載/桌面/文件/圖片/影片）";
    }

    private async void BtnScanDuplicates_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var minMbStr = (CmbDupMinSize.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "10";
        long minBytes = long.TryParse(minMbStr, out var mb) ? mb * 1024L * 1024L : 10L * 1024L * 1024L;

        SetBusy(true, "正在以 SHA-256 三階段精準掃描重複大檔案...");
        string summary = "重複檔案掃描完成";
        try
        {
            var found = await _dupEmptyService.ScanDuplicatesAsync(_dupScanScope, minBytes, AppendLog, ReportProgress);
            _duplicateFiles.Clear();
            foreach (var f in found) _duplicateFiles.Add(f);

            DupResultsSection.Visibility = _duplicateFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateDupEmptyHintVisibility();
            var totalBytes = _duplicateFiles.Sum(f => f.SizeBytes);
            TxtDupSummaryHeader.Text = $"重複大檔案：共 {_duplicateFiles.Count} 個多餘副本（可釋放 {CleanupItem.FormatBytes(totalBytes)}）";
            summary = _duplicateFiles.Count > 0
                ? $"重複檔案掃描完成：發現 {_duplicateFiles.Count} 個副本（可省 {CleanupItem.FormatBytes(totalBytes)}）"
                : $"掃描完成：未發現超過 {minMbStr} MB 的重複大檔案";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnScanEmptyFolders_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在安全掃描空資料夾...");
        string summary = "空資料夾掃描完成";
        try
        {
            var found = await _dupEmptyService.ScanEmptyFoldersAsync(_dupScanScope, AppendLog);
            _emptyFolders.Clear();
            foreach (var f in found) _emptyFolders.Add(f);

            EmptyFoldersSection.Visibility = _emptyFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateDupEmptyHintVisibility();
            TxtEmptyFolderHeader.Text = $"空資料夾：共 {_emptyFolders.Count} 個可安全移除項目";
            summary = _emptyFolders.Count > 0
                ? $"空資料夾掃描完成：找到 {_emptyFolders.Count} 個空資料夾"
                : "掃描完成：目前目錄中沒有多餘的空資料夾";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private void UpdateDupEmptyHintVisibility()
    {
        EmptyDupHintCard.Visibility = (_duplicateFiles.Count == 0 && _emptyFolders.Count == 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void BtnCleanDuplicates_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _duplicateFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("請先勾選要移除的重複副本。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"確定要將已勾選的 {selected.Count} 個重複副本（合計 {CleanupItem.FormatBytes(selected.Sum(x => x.SizeBytes))}）移至 Windows 資源回收筒嗎？\n（原始保留檔案完全不會被刪除）",
            "確認清理重複檔案",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, "正在將勾選重複副本安全移至資源回收筒...");
        string summary = "重複檔案清理完成";
        try
        {
            var (removed, freed) = await _dupEmptyService.CleanDuplicatesAsync(selected, IsDryRun, AppendLog);
            if (!IsDryRun)
            {
                foreach (var item in selected) _duplicateFiles.Remove(item);
                DupResultsSection.Visibility = _duplicateFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateDupEmptyHintVisibility();
            }
            summary = $"重複檔案清理完成：{(IsDryRun ? "模擬" : "已")}移除 {removed} 個副本，釋放 {CleanupItem.FormatBytes(freed)}（已存於資源回收筒）";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnCleanEmptyFolders_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _emptyFolders.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("請先勾選要移除的空資料夾。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SetBusy(true, "正在移除勾選的空資料夾...");
        string summary = "空資料夾清理完成";
        try
        {
            var removed = await _dupEmptyService.CleanEmptyFoldersAsync(selected, IsDryRun, AppendLog);
            if (!IsDryRun)
            {
                foreach (var item in selected) _emptyFolders.Remove(item);
                EmptyFoldersSection.Visibility = _emptyFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateDupEmptyHintVisibility();
            }
            summary = $"空資料夾清理完成：{(IsDryRun ? "模擬" : "已")}移除 {removed} 個空資料夾（已移至資源回收筒）";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private void BtnRevealDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is DuplicateFileItem item)
            DuplicateAndEmptyCleanerService.RevealPath(item.DuplicatePath);
    }

    private void BtnRevealEmptyFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is EmptyFolderItem item)
            DuplicateAndEmptyCleanerService.RevealPath(item.FullPath);
    }

    // ==================== 定期自動維護排程 ====================
    private async Task RefreshAutoMaintStatusAsync()
    {
        var st = await _autoMaintService.GetStatusAsync();
        TxtAutoMaintSummary.Text = st.ScheduleSummary;
        TxtAutoMaintNext.Text = $"下次執行：{st.NextRunTime}";
        TxtAutoMaintLast.Text = $"上次執行：{st.LastRunTime}";

        if (st.IsEnabled)
        {
            TxtAutoMaintBadge.Text = "● 已啟用";
            TxtAutoMaintBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
            AutoMaintStatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#132A24"));
            AutoMaintStatusPill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981"));
        }
        else
        {
            TxtAutoMaintBadge.Text = "● 未啟用";
            TxtAutoMaintBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
            AutoMaintStatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#182234"));
            AutoMaintStatusPill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));
        }
    }

    private async void BtnEnableAutoMaint_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var freqKey = (CmbAutoMaintFreq.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "weekly_sun";
        bool cleanTemp = ChkAutoTemp.IsChecked == true;
        bool flushDns = ChkAutoDns.IsChecked == true;
        bool trimSsd = ChkAutoTrim.IsChecked == true;

        if (!cleanTemp && !flushDns && !trimSsd)
        {
            MessageBox.Show("請至少勾選一項自動維護項目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SetBusy(true, "正在設定 Windows 工作排程器自動維護任務...");
        string summary = "自動維護排程設定完成";
        try
        {
            var ok = await _autoMaintService.EnableScheduleAsync(freqKey, cleanTemp, flushDns, trimSsd, IsDryRun, AppendLog);
            await RefreshAutoMaintStatusAsync();
            summary = ok
                ? (IsDryRun ? "模擬預覽完成：將註冊 Windows 定期自動維護排程" : "已成功啟用 Windows 定期自動維護排程")
                : "排程設定未完成（請確認系統權限或查看詳細內容）";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnDisableAutoMaint_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在停用並移除自動維護排程...");
        try
        {
            await _autoMaintService.DisableScheduleAsync(IsDryRun, AppendLog);
            await RefreshAutoMaintStatusAsync();
        }
        finally
        {
            SetBusy(false, IsDryRun ? "模擬預覽：將移除定期自動維護排程" : "已停用定期自動維護排程");
        }
    }

    private async void BtnRunAutoMaintNow_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在立即測試執行自動維護腳本...");
        bool ok = false;
        try
        {
            ok = await _autoMaintService.RunNowAsync(IsDryRun, AppendLog);
            await RefreshAutoMaintStatusAsync();
        }
        finally
        {
            SetBusy(false, ok ? "自動維護測試執行完成" : "尚未建立自動維護排程，請先點「啟用 / 更新自動維護排程」");
        }
    }

    private void BtnOpenAutoMaintLog_Click(object sender, RoutedEventArgs e) => _autoMaintService.OpenMaintenanceLog();

    // ==================== 效能、記憶體、磁碟最佳化與啟動項 ====================
    private async void BtnPowerPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not string planKey) return;
        SetBusy(true, "正在切換電源計畫...");
        string summary = "電源計畫更新完成";
        try
        {
            await _networkService.SetPowerPlanAsync(planKey, IsDryRun, AppendLog);
            _activePowerPlan = ProcessRunner.GetActivePowerPlanName();
            TxtActivePowerPlan.Text = $"目前使用中：{_activePowerPlan}";
            TxtPowerPlanBrief.Text = $"電源計畫：{_activePowerPlan}";
            summary = IsDryRun ? $"模擬預覽：切換電源計畫 ({planKey})" : $"電源計畫已切換為：{_activePowerPlan}";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnTrimMemory_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在整理背景程序工作集以釋放閒置記憶體...");
        string summary = "記憶體整理完成";
        try
        {
            var (trimmed, freedMb) = await _memoryService.OptimizeMemoryAsync(IsDryRun, AppendLog);
            await RefreshRamCardOnlyAsync();
            summary = IsDryRun
                ? "模擬預覽完成：將整理背景程序閒置工作集"
                : $"記憶體釋放完成：整理 {trimmed} 個程序，即時釋放約 {freedMb:0.0} MB";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private void BtnOpenRamModal_Click(object sender, RoutedEventArgs e)
    {
        DetailWindow.ShowRamDetail(this, IsDryRun, AppendLog);
        _ = RefreshRamCardOnlyAsync();
    }

    private async void BtnApplyPerformance_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _performanceTweaks.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("請先勾選要套用的效能優化項目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SetBusy(true, "正在套用效能與遊戲加速微調...");
        string summary = "效能優化完成";
        try
        {
            var (applied, skipped) = await _tweakCatalog.ApplyTweaksAsync(selected, _backupService, "效能與遊戲加速微調快照", IsDryRun, AppendLog);
            UpdateOptimizationSummary();
            ReloadSnapshots();
            summary = $"效能優化完成：已套用 {applied} 項" + (skipped > 0 ? $"（略過 {skipped} 項）" : "") + (IsDryRun ? "（模擬預覽）" : "，已自動備份快照");
            AppendLog(summary);
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnRevertPerformance_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _performanceTweaks.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0) return;

        SetBusy(true, "正在還原效能設定為預設值...");
        string summary = "還原完成";
        try
        {
            var count = await _tweakCatalog.RevertTweaksAsync(selected, IsDryRun, AppendLog);
            UpdateOptimizationSummary();
            summary = $"已還原 {count} 項效能設定為系統預設值";
            AppendLog(summary);
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnReloadDisks_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在偵測硬碟型號、SSD/HDD 類型與健康狀態...");
        try
        {
            await ReloadDisksInternalAsync();
        }
        finally
        {
            SetBusy(false, $"已偵測 {_diskItems.Count} 個本機磁碟槽");
        }
    }

    private async void BtnOptimizeSingleDiskMain_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.DataContext is not DiskOptimizeItem disk) return;
        SetBusy(true, $"正在對 {disk.HeaderTitle} 執行 {disk.RecommendedActionLabel}...");
        string summary = "磁碟最佳化完成";
        try
        {
            var ok = await _diskService.OptimizeDriveAsync(disk, IsDryRun, AppendLog);
            summary = ok
                ? $"{disk.HeaderTitle}（{disk.MediaBadge}）已完成 {disk.RecommendedActionLabel}"
                : $"{disk.HeaderTitle} 最佳化未完成（請確認已使用系統管理員權限）";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnOptimizeAllDisks_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _diskItems.Count == 0) return;
        SetBusy(true, "正在對所有本機磁碟執行智慧最佳化...");
        int okCount = 0;
        try
        {
            foreach (var d in _diskItems)
            {
                if (await _diskService.OptimizeDriveAsync(d, IsDryRun, AppendLog))
                    okCount++;
            }
        }
        finally
        {
            SetBusy(false, $"磁碟智慧最佳化完成：成功處理 {okCount} / {_diskItems.Count} 個磁碟槽");
        }
    }

    private void BtnReloadStartup_Click(object sender, RoutedEventArgs e)
    {
        ReloadStartupItems();
        SetBusy(false, $"已重新載入 {_startupApps.Count} 個開機啟動項目", isFinished: false);
    }

    private void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.DataContext is not StartupAppItem item) return;
        var targetState = !item.IsEnabled;
        var ok = _startupService.SetStartupEnabled(item, targetState, IsDryRun, AppendLog);
        if (!ok || IsDryRun)
            cb.IsChecked = item.IsEnabled;
    }

    // ==================== 隱私與預載 App ====================
    private void BtnSelectSafePrivacy_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _privacyTweaks)
            t.IsSelected = t.Risk == RiskLevel.Safe;
        SetBusy(false, "已切換為僅勾選「安全」等級隱私項目", isFinished: false);
    }

    private async void BtnApplyPrivacy_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _privacyTweaks.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("請先勾選要套用的隱私優化項目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SetBusy(true, "正在套用隱私與去廣告微調...");
        string summary = "隱私優化完成";
        try
        {
            var (applied, skipped) = await _tweakCatalog.ApplyTweaksAsync(selected, _backupService, "隱私與去廣告微調快照", IsDryRun, AppendLog);
            UpdateOptimizationSummary();
            ReloadSnapshots();
            summary = $"隱私優化完成：已套用 {applied} 項" + (skipped > 0 ? $"（略過 {skipped} 項）" : "") + (IsDryRun ? "（模擬預覽）" : "，已自動備份快照");
            AppendLog(summary);
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnRevertPrivacy_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _privacyTweaks.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0) return;

        SetBusy(true, "正在還原隱私設定為系統預設值...");
        string summary = "還原完成";
        try
        {
            var count = await _tweakCatalog.RevertTweaksAsync(selected, IsDryRun, AppendLog);
            UpdateOptimizationSummary();
            summary = $"已還原 {count} 項隱私設定為系統預設值";
            AppendLog(summary);
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnScanBloat_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在掃描本機已安裝的預載 UWP App...");
        try
        {
            await _debloatService.ScanInstalledAsync(_bloatApps.ToList(), AppendLog);
        }
        finally
        {
            var installed = _bloatApps.Count(a => a.IsInstalled);
            SetBusy(false, $"預載 App 掃描完成：偵測到 {installed} 個可選移除項目");
        }
    }

    private async void BtnRemoveBloat_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var targets = _bloatApps.Where(a => a.IsSelected && a.IsInstalled).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show("請先點擊「掃描已安裝 App」並勾選要移除的預載應用。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"確定要{(IsDryRun ? "模擬" : "")}移除已勾選的 {targets.Count} 個內建應用程式嗎？\n（日後隨時可於 Microsoft Store 重新安裝）",
            "確認移除預載 App",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, "正在移除勾選的預載 App...");
        int count = 0;
        try
        {
            count = await _debloatService.RemoveSelectedAsync(targets, IsDryRun, AppendLog);
        }
        finally
        {
            SetBusy(false, $"預載 App 清理完成：共處理 {count} 個項目");
        }
    }

    // ==================== 軟體一鍵更新中心 (Winget) ====================
    private void SetWingetRunningState(bool running, string cancelLabel = "取消")
    {
        BtnScanWinget.IsEnabled = !running;
        BtnToggleAllWinget.IsEnabled = !running;
        BtnUpgradeWinget.IsEnabled = !running;
        BtnCancelWinget.Content = cancelLabel;
        BtnCancelWinget.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        BtnCancelWinget.IsEnabled = running;
    }

    private void BtnCancelWinget_Click(object sender, RoutedEventArgs e)
    {
        if (_wingetCts is not null && !_wingetCts.IsCancellationRequested)
        {
            BtnCancelWinget.IsEnabled = false;
            BtnCancelWinget.Content = "取消中...";
            _wingetCts.Cancel();
            AppendLog("[使用者操作] 已送出取消指令，正在中止目前 winget 任務...");
        }
    }

    private async void BtnScanWinget_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _wingetCts?.Dispose();
        _wingetCts = new CancellationTokenSource();
        SetWingetRunningState(true, "取消掃描");
        SetBusy(true, "正在透過 winget 掃描過期軟體版本...");
        string summary = "軟體掃描完成";
        try
        {
            var (available, apps) = await _wingetService.ScanUpgradesAsync(AppendLog, _wingetCts.Token);
            _wingetApps.Clear();
            foreach (var app in apps) _wingetApps.Add(app);

            EmptyUpdatesCard.Visibility = _wingetApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!available)
            {
                summary = "本機尚未安裝 winget（應用程式安裝程式）";
            }
            else
            {
                TxtUpdatesSubtitle.Text = $"偵測到 {_wingetApps.Count} 款軟體有可用更新";
                summary = $"軟體版本掃描完成：發現 {_wingetApps.Count} 款可更新應用程式";
            }
        }
        catch (OperationCanceledException)
        {
            summary = "已取消軟體版本掃描";
            AppendLog("[已取消] 使用者中止了 winget 掃描。");
        }
        finally
        {
            SetWingetRunningState(false);
            _wingetCts?.Dispose();
            _wingetCts = null;
            SetBusy(false, summary);
        }
    }

    private void BtnToggleAllWinget_Click(object sender, RoutedEventArgs e)
    {
        if (_wingetApps.Count == 0) return;
        bool target = _wingetApps.Any(a => !a.IsSelected);
        foreach (var app in _wingetApps) app.IsSelected = target;
    }

    private async void BtnUpgradeWinget_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _wingetApps.Where(a => a.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("請先掃描並勾選要更新的軟體。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _wingetCts?.Dispose();
        _wingetCts = new CancellationTokenSource();
        SetWingetRunningState(true, "取消更新");
        SetBusy(true, $"正在更新已勾選的 {selected.Count} 款軟體...");
        string summary = "軟體更新完成";
        try
        {
            var (updated, failed, cancelled) = await _wingetService.UpgradeSelectedAsync(
                selected, IsDryRun, AppendLog, ReportProgress, _wingetCts.Token);

            summary = cancelled
                ? $"已取消軟體更新（取消前已完成 {updated} 款）"
                : $"軟體更新完成：成功 {updated} 款" + (failed > 0 ? $"（略過/失敗 {failed} 款）" : "");
        }
        catch (OperationCanceledException)
        {
            summary = "已手動取消軟體更新";
        }
        finally
        {
            SetWingetRunningState(false);
            _wingetCts?.Dispose();
            _wingetCts = null;
            SetBusy(false, summary);
        }
    }

    // ==================== 網路與系統修復 ====================
    private void BtnRefreshAdapters_Click(object sender, RoutedEventArgs e)
    {
        ReloadAdapters();
        SetBusy(false, "已重新偵測作用中網路介面卡", isFinished: false);
    }

    private async void BtnDnsPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not string preset) return;
        await ApplyDnsPresetByKeyAsync(preset);
    }

    private async Task ApplyDnsPresetByKeyAsync(string preset)
    {
        if (CmbAdapters.SelectedItem is not NetworkAdapterItem adapter)
        {
            MessageBox.Show("請先選擇一張已連線的網路介面卡。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        (string Name, string? Primary, string? Secondary) config = preset switch
        {
            "cloudflare" => ("Cloudflare DNS", "1.1.1.1", "1.0.0.1"),
            "google" => ("Google Public DNS", "8.8.8.8", "8.8.4.4"),
            "quad9" => ("Quad9 安全 DNS", "9.9.9.9", "149.112.112.112"),
            "adguard" => ("AdGuard 去廣告 DNS", "94.140.14.14", "94.140.15.15"),
            _ => ("自動取得 (DHCP)", null, null)
        };

        SetBusy(true, $"正在套用 {config.Name}...");
        string summary = "DNS 設定完成";
        try
        {
            var ok = await _networkService.SetDnsPresetAsync(adapter.Name, config.Name, config.Primary, config.Secondary, IsDryRun, AppendLog);
            ReloadAdapters();
            summary = ok
                ? $"DNS 已更新：{adapter.Name} → {config.Name}" + (IsDryRun ? "（模擬預覽）" : "")
                : "DNS 變更未完成（請確認已使用系統管理員權限）";
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnPingTest_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在對 4 個節點進行延遲與掉封包診斷（約 2 秒）...");
        string summary = "延遲診斷完成";
        try
        {
            var report = await _networkService.RunLatencyDiagnosticAsync(AppendLog);
            ListPingNodes.ItemsSource = report.Nodes;

            TxtPingOverallGrade.Text = report.OverallGrade;
            PingOverallPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(report.OverallColor));
            PingOverallPill.Visibility = Visibility.Visible;

            TxtPingDiagnosisTitle.Text = report.DiagnosisTitle;
            TxtPingDiagnosisAdvice.Text = report.AdviceText;

            _recommendedDnsPresetKey = report.BestPresetKey;
            if (!string.IsNullOrWhiteSpace(report.BestPresetKey) && !string.IsNullOrWhiteSpace(report.BestPresetLabel))
            {
                BtnPingApplyBestDns.Content = report.BestPresetLabel;
                BtnPingApplyBestDns.Visibility = Visibility.Visible;
            }
            else
            {
                BtnPingApplyBestDns.Visibility = Visibility.Collapsed;
            }

            BtnPingResetStack.Visibility = report.SuggestResetStack ? Visibility.Visible : Visibility.Collapsed;
            BtnPingRestoreDhcp.Visibility = report.SuggestDhcp ? Visibility.Visible : Visibility.Collapsed;

            TxtPingPlaceholder.Visibility = Visibility.Collapsed;
            PingResultPanel.Visibility = Visibility.Visible;
            summary = report.ShortSummary;
        }
        finally
        {
            SetBusy(false, summary);
        }
    }

    private async void BtnPingApplyBestDns_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || string.IsNullOrWhiteSpace(_recommendedDnsPresetKey)) return;
        await ApplyDnsPresetByKeyAsync(_recommendedDnsPresetKey);
    }

    private async void BtnPingRestoreDhcp_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        await ApplyDnsPresetByKeyAsync("dhcp");
    }

    private async void BtnFlushDns_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在清除 DNS 快取...");
        try { await _networkService.FlushDnsAsync(IsDryRun, AppendLog); }
        finally { SetBusy(false, "DNS 解析快取已清除"); }
    }

    private async void BtnResetNetwork_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在重設網路堆疊...");
        try { await _networkService.ResetNetworkStackAsync(IsDryRun, AppendLog); }
        finally { SetBusy(false, "Winsock / TCP-IP 重設作業結束"); }
    }

    private async void BtnRunSfc_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在執行 SFC 系統檔案修復...");
        try
        {
            await _networkService.RunSfcScanAsync(IsDryRun, AppendLog, (pct, _) =>
                ReportProgress(pct, "SFC 系統檔案掃描進行中"));
        }
        finally { SetBusy(false, "SFC 系統檔案掃描結束"); }
    }

    private async void BtnRunDism_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在執行 DISM 系統映像修復...");
        try
        {
            await _networkService.RunDismRepairAsync(IsDryRun, AppendLog, (pct, _) =>
                ReportProgress(pct, "DISM 系統映像修復進行中"));
        }
        finally { SetBusy(false, "DISM 系統映像修復結束"); }
    }

    private async void BtnRestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在重新啟動檔案總管...");
        try { await _networkService.RestartExplorerAsync(IsDryRun, AppendLog); }
        finally { SetBusy(false, "檔案總管已重新啟動"); }
    }

    // ==================== 備份與還原中心 ====================
    private async void BtnCreateRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在建立 Windows 系統還原點...");
        bool ok = false;
        try
        {
            ok = await _backupService.CreateSystemRestorePointAsync("WinPulse 手動系統還原點", IsDryRun, AppendLog);
        }
        finally
        {
            SetBusy(false, ok ? "Windows 系統還原點已建立" : "系統還原點未建立（請點右側「詳細內容」檢視原因）");
        }
    }

    private void BtnOpenWinRestore_Click(object sender, RoutedEventArgs e) => _backupService.OpenWindowsSystemRestore();

    private void BtnOpenBackupFolder_Click(object sender, RoutedEventArgs e) => _backupService.OpenBackupFolder();

    private async void BtnRestoreSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.DataContext is not BackupSnapshot snap) return;
        await RestoreSnapshotWithConfirmAsync(snap);
    }

    private async Task RestoreSnapshotWithConfirmAsync(BackupSnapshot snap)
    {
        var confirm = MessageBox.Show(
            $"確定要{(IsDryRun ? "模擬" : "")}還原快照「{snap.Description}」嗎？\n\n建立時間：{snap.CreatedAtFormatted}\n包含紀錄：{snap.SummaryText}",
            "確認還原快照",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, "正在還原登錄檔備份快照...");
        string summary = "快照還原完成";
        try
        {
            var (restored, failed) = await _backupService.RestoreSnapshotAsync(snap, IsDryRun, AppendLog);
            _tweakCatalog.RefreshStatus(_privacyTweaks);
            _tweakCatalog.RefreshStatus(_performanceTweaks);
            UpdateOptimizationSummary();
            summary = $"快照「{snap.Description}」還原完成：已恢復 {restored} 項設定" + (failed > 0 ? $"（略過 {failed} 項）" : "");
        }
        finally
        {
            SetBusy(false, summary);
        }
    }
}
