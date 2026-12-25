using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinPulseOptimizer.Models;
using WinPulseOptimizer.Services;

namespace WinPulseOptimizer;

public partial class MainWindow : Window
{
    private const int MaxLogLines = 900;
    private const int LogTrimThreshold = 1000;
    private const string FallbackReleasesUrl = "https://github.com/c07411994-star/WinPulse-Optimizer/releases";

    // Pre-allocated frozen brushes (zero runtime Freezable allocation churn)
    private static readonly SolidColorBrush BrushEmeraldFg = FreezeBrush("#34D399");
    private static readonly SolidColorBrush BrushEmeraldBg = FreezeBrush("#132A24");
    private static readonly SolidColorBrush BrushEmeraldBorder = FreezeBrush("#10B981");
    private static readonly SolidColorBrush BrushAdminEmeraldBg = FreezeBrush("#122721");

    private static readonly SolidColorBrush BrushSkyFg = FreezeBrush("#38BDF8");
    private static readonly SolidColorBrush BrushSkyBg = FreezeBrush("#13283D");
    private static readonly SolidColorBrush BrushSkyBorder = FreezeBrush("#0EA5E9");

    private static readonly SolidColorBrush BrushAmberFg = FreezeBrush("#FBBF24");
    private static readonly SolidColorBrush BrushAmberBg = FreezeBrush("#271F12");
    private static readonly SolidColorBrush BrushAmberBorder = FreezeBrush("#F59E0B");

    private static readonly SolidColorBrush BrushDangerFg = FreezeBrush("#FCA5A5");
    private static readonly SolidColorBrush BrushDangerBg = FreezeBrush("#2A1419");
    private static readonly SolidColorBrush BrushDangerBorder = FreezeBrush("#EF4444");

    private static readonly SolidColorBrush BrushMutedFg = FreezeBrush("#94A3B8");
    private static readonly SolidColorBrush BrushMutedBg = FreezeBrush("#182234");
    private static readonly SolidColorBrush BrushMutedBorder = FreezeBrush("#475569");

    private static readonly ConcurrentDictionary<string, SolidColorBrush> DynamicFrozenBrushes =
        new(StringComparer.OrdinalIgnoreCase);

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush GetFrozenBrush(string hex, SolidColorBrush fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        return DynamicFrozenBrushes.GetOrAdd(hex.Trim(), key =>
        {
            try { return FreezeBrush(key); }
            catch { return fallback; }
        });
    }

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
    private readonly DispatcherTimer _searchDebounceTimer = new();
    private readonly CancellationTokenSource _appCts = new();
    private readonly Queue<string> _logBuffer = new();

    private MiniMonitorWindow? _miniMonitor;
    private TrayIconService? _trayService;
    private CancellationTokenSource? _wingetCts;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _updateCts;
    private AppSettings _settings = new();
    private bool _isInitializingSettings = true;
    private bool _isCoreInitialized;
    private bool _isExplicitExit;
    private bool _isCleanedUp;
    private bool _hasShownTrayBalloon;
    private bool _installedAppsLoaded;
    private bool _uninstallSortDescending;
    private bool _trayTrimRunning;
    private string? _latestReleaseUrl;
    private UpdateCheckResult? _latestUpdateResult;
    private bool _justUpdated;
    private bool _silentUpdateFailed;
    private bool _isStagingUpdate;
    private StagedUpdateResult? _stagedUpdate;
    private DateTime? _hiddenSinceUtc;
    private bool _justInstalledLocal;
    private List<InstalledSoftwareItem> _allInstalledSoftware = [];
    private readonly ObservableCollection<InstalledSoftwareItem> _filteredInstalledSoftware = [];
    private DateTime _lastAutoRamReleaseUtc = DateTime.MinValue;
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

    public MainWindow(bool startMinimized = false, bool justUpdated = false, bool justInstalledLocal = false, bool updateFailed = false)
    {
        InitializeComponent();
        WindowChromeHelper.EnableDarkTitleBar(this);
        _justUpdated = justUpdated;
        _silentUpdateFailed = updateFailed;
        _justInstalledLocal = justInstalledLocal;

        // 動態版本標記同步
        Title = $"WinPulse v{UpdateCheckService.CurrentVersionText} — Windows 一鍵系統優化工具";
        TxtVersionBadge.Text = UpdateCheckService.CurrentVersionText;
        VersionBadge.ToolTip = $"目前版本 v{UpdateCheckService.CurrentVersionText}（點擊檢查 GitHub 最新版本）";

        var sysDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');
        TxtSystemDriveTitle.Text = $"系統碟 ({sysDrive})";

        _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            if (_installedAppsLoaded)
                ApplyInstalledSoftwareFilterAndSort();
        };

        Closing += MainWindow_Closing;
        Closed += (_, _) => CleanupOnExit();

        InitializeCoreOnStartup(startMinimized);
    }

    private void CleanupOnExit()
    {
        if (_isCleanedUp) return;
        _isCleanedUp = true;

        _liveMonitorTimer.Stop();
        _searchDebounceTimer.Stop();

        try { _appCts.Cancel(); } catch { /* ignore */ }
        try { _wingetCts?.Cancel(); } catch { /* ignore */ }
        try { _updateCts?.Cancel(); } catch { /* ignore */ }

        try { _miniMonitor?.ForceClose(); } catch { /* ignore */ }
        _miniMonitor = null;

        try { _trayService?.Dispose(); } catch { /* ignore */ }
        _trayService = null;

        try { _wingetCts?.Dispose(); } catch { /* ignore */ }
        _wingetCts = null;

        try { _updateCts?.Dispose(); } catch { /* ignore */ }
        _updateCts = null;

        try { _appCts.Dispose(); } catch { /* ignore */ }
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
            if (!ConfirmExitWhileBusy())
            {
                e.Cancel = true;
                return;
            }

            _isExplicitExit = true;
            LaunchStagedUpdate(UpdateCheckService.NoRestartArg);
            CleanupOnExit();
            Application.Current.Shutdown();
        }
    }

    public void RestoreFromTray()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isExplicitExit) return;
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
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            _isExplicitExit = true;
            CleanupOnExit();
            Application.Current.Shutdown();
        });
    }

    /// <summary>作業途中結束可能留下未完成的狀態（例如已暫停的 Windows Update 服務），先請使用者確認。</summary>
    private bool ConfirmExitWhileBusy() =>
        !_isBusy || MessageBox.Show(
            "目前仍有作業正在執行，強制結束可能使作業只完成一半。\n\n確定要結束 WinPulse 嗎？",
            "作業執行中",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool IsDryRun => ChkDryRun.IsChecked == true;

    private async void InitializeCoreOnStartup(bool startMinimized)
    {
        if (_isCoreInitialized) return;
        _isCoreInitialized = true;

        try
        {
            UpdateAdminBadge();
            PortableBadge.Visibility = AppPaths.IsPortableMode ? Visibility.Visible : Visibility.Collapsed;
            UpdateDeployModeUi();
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
            if (_justUpdated)
            {
                AppendLog($"[自動更新] 已順利更新並重啟至 WinPulse v{UpdateCheckService.CurrentVersionText}！");
                SetStatusOnly($"已成功自動更新至 WinPulse v{UpdateCheckService.CurrentVersionText}！");
            }
            else if (_justInstalledLocal)
            {
                AppendLog($"[落地安裝] WinPulse 已成功落地安裝並切換為本機版（資料目錄：{AppPaths.DataRoot}）。");
                SetStatusOnly($"已成功落地安裝為本機版！資料目錄：{AppPaths.DataRoot}");
            }
            StartLiveMonitorLoop();

            if (_settings.ShowMiniMonitor)
                ShowOrCreateMiniMonitor();

            _ = RunAutoUpdateLoopAsync(_appCts.Token);
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            AppendLog($"[啟動初始化異常] {ex.Message}");
            SetStatusOnly("啟動初始化部分失敗，請點「詳細內容」檢視紀錄");
        }
    }

    /// <summary>於背景檢查、下載並驗證新版。新版就緒後，於常駐系統匣或結束程式時套用，不打斷使用中的視窗。</summary>
    private async Task RunAutoUpdateLoopAsync(CancellationToken ct)
    {
        int assetChecks = 0;
        try
        {
            await Task.Delay(3500, ct);
            await UpdateCheckService.StartupCleanup;

            while (_stagedUpdate is null)
            {
                var next = TimeSpan.FromHours(6);
                if (_settings.AutoCheckUpdates)
                {
                    var result = await UpdateCheckService.CheckLatestAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    (var action, next) = AutoUpdatePolicy.Decide(
                        result.Success, result.HasUpdate, result.CanSelfUpdate, assetChecks);

                    if (action == AutoUpdateAction.WaitForAssets)
                    {
                        if (assetChecks++ == 0)
                            AppendLog($"[自動更新] v{result.LatestVersion} 剛發佈，下載檔尚在準備中，稍後自動重試。");
                    }
                    else
                    {
                        assetChecks = 0;
                        if (action == AutoUpdateAction.ShowManualDownload ||
                            (action == AutoUpdateAction.DownloadSilently && !await TryStageUpdateSilentlyAsync(result, ct)))
                            ShowUpdateBanner(result);
                    }
                }

                if (_stagedUpdate is null)
                    await Task.Delay(next, ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            AppendLog($"[自動更新] 略過：{ex.Message}");
        }
    }

    private async Task<bool> TryStageUpdateSilentlyAsync(UpdateCheckResult update, CancellationToken ct)
    {
        // 上次背景替換失敗時改由使用者手動觸發；手動更新進行中則不重複下載
        if (_silentUpdateFailed)
        {
            AppendLog("[自動更新] 上次背景更新未能替換程式檔，已保留原版。請改按「一鍵立即更新」。");
            return false;
        }
        if (_updateCts is not null) return true;

        _isStagingUpdate = true;
        try
        {
            var staged = await UpdateCheckService.DownloadAndStageUpdateAsync(update, log: AppendLog, ct: ct);
            if (!staged.Success) return false;

            _stagedUpdate = staged;
            ShowUpdateBanner(update);
            return true;
        }
        finally
        {
            _isStagingUpdate = false;
        }
    }

    /// <summary>主視窗收到系統匣滿 30 秒且沒有作業時，套用已就緒的新版並重啟回系統匣。</summary>
    private void ApplyStagedUpdateWhenHidden()
    {
        if (_stagedUpdate is null) return;
        if (IsVisible || _isBusy || _isExplicitExit || _trayTrimRunning || _autoRamRunning)
        {
            _hiddenSinceUtc = null;
            return;
        }

        _hiddenSinceUtc ??= DateTime.UtcNow;
        if (DateTime.UtcNow - _hiddenSinceUtc < TimeSpan.FromSeconds(30)) return;

        if (LaunchStagedUpdate(UpdateCheckService.MinimizedArg))
            ExitApplicationCompletely();
    }

    private bool LaunchStagedUpdate(string? silentOption)
    {
        if (_stagedUpdate is not { } staged) return false;
        _stagedUpdate = null;
        if (Application.Current is App app)
            app.ReleaseSingleInstanceForRelaunch();
        return UpdateCheckService.LaunchUpdateHandoff(staged, AppendLog, silentOption);
    }

    private static void OpenSafeHttpsUrl(string? url)
    {
        var target = !string.IsNullOrWhiteSpace(url) &&
                     url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : FallbackReleasesUrl;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private void ShowUpdateBanner(UpdateCheckResult result)
    {
        _latestUpdateResult = result;
        _latestReleaseUrl = result.ReleaseUrl;
        TxtUpdateBannerMsg.Text = _stagedUpdate is not null
            ? $"WinPulse v{result.LatestVersion} 已在背景下載並驗證完成，關閉視窗或結束程式後會自動套用。"
            : result.CanSelfUpdate
            ? $"發現 WinPulse 新版本 v{result.LatestVersion}（目前 v{result.CurrentVersion}，{result.EditionLabel} {result.FormattedSize}），可直接一鍵更新重啟。"
            : $"發現 WinPulse 新版本 v{result.LatestVersion}（目前 v{result.CurrentVersion}），建議前往 GitHub 下載新版攜帶包。";
        BtnSelfUpdate.Visibility = result.CanSelfUpdate ? Visibility.Visible : Visibility.Collapsed;
        BtnSelfUpdate.Content = _stagedUpdate is not null ? "立即重啟更新" : "一鍵立即更新";
        BtnSelfUpdate.IsEnabled = true;
        BtnCancelSelfUpdate.Visibility = Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
        AppendLog($"[自動檢查更新] 發現新版本 v{result.LatestVersion}：{result.ReleaseUrl}");
    }

    private async void BtnSelfUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdateResult is null || !_latestUpdateResult.CanSelfUpdate)
        {
            OpenSafeHttpsUrl(_latestReleaseUrl);
            return;
        }
        await StartSelfUpdateAsync(_latestUpdateResult);
    }

    private void BtnCancelSelfUpdate_Click(object sender, RoutedEventArgs e)
    {
        try { _updateCts?.Cancel(); } catch { /* ignore */ }
    }

    private async Task StartSelfUpdateAsync(UpdateCheckResult update)
    {
        if (_isBusy)
        {
            SetStatusOnly("目前有作業正在執行，請稍候完成後再進行更新。");
            return;
        }
        if (_isStagingUpdate)
        {
            SetStatusOnly("正在背景下載新版，完成後會自動套用。");
            return;
        }
        if (_stagedUpdate is not null)
        {
            if (LaunchStagedUpdate(silentOption: null))
                ExitApplicationCompletely();
            else
                SetStatusOnly("無法啟動新版替換程序，請改按「前往下載頁」。");
            return;
        }

        var confirm = MessageBox.Show(
            $"確定要將 WinPulse 從 v{update.CurrentVersion} 自動更新至 v{update.LatestVersion} 嗎？\n\n" +
            $"版本套件：{update.EditionLabel}（約 {update.FormattedSize}）\n" +
            $"安全校驗：下載至目前程式目錄內（含 SHA-256 數位指紋校驗）\n" +
            $"資料保留：個人設定、備份快照與攜帶版標記皆會完整保留，更新完成後將自動重啟。",
            "一鍵自動更新 WinPulse",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes || _isBusy || _isExplicitExit) return;

        _updateCts?.Dispose();
        _updateCts = CancellationTokenSource.CreateLinkedTokenSource(_appCts.Token);
        var ct = _updateCts.Token;

        SetBusy(true, $"準備下載 WinPulse v{update.LatestVersion}...", indeterminate: false);
        BtnSelfUpdate.IsEnabled = false;
        BtnCancelSelfUpdate.Visibility = Visibility.Visible;
        BtnOpenReleasePage.IsEnabled = false;
        BtnDismissUpdateBanner.IsEnabled = false;

        StagedUpdateResult? staged = null;
        string finalSummary = "更新流程已結束";
        bool handoffLaunched = false;

        try
        {
            staged = await UpdateCheckService.DownloadAndStageUpdateAsync(
                update,
                progress: (pct, status) => ReportProgress(pct, status),
                log: AppendLog,
                ct: ct);

            if (staged.Success)
            {
                finalSummary = $"v{update.LatestVersion} 驗證完成，正在套用並重啟...";
                AppendLog($"[自動更新] 準備切換至新版 v{update.LatestVersion}（SHA-256 校驗通過）...");

                if (Application.Current is App app)
                    app.ReleaseSingleInstanceForRelaunch();

                if (UpdateCheckService.LaunchUpdateHandoff(staged, AppendLog))
                {
                    handoffLaunched = true;
                    ExitApplicationCompletely();
                    return;
                }

                finalSummary = "無法啟動新版替換程序，請改用瀏覽器下載";
            }
            else
            {
                finalSummary = "自動更新未完成，請檢視詳細紀錄或改用網頁下載";
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("[自動更新] 使用者已取消下載更新。");
            finalSummary = "已取消自動更新";
        }
        catch (Exception ex)
        {
            AppendLog($"[自動更新異常] {ex.Message}");
            finalSummary = "自動更新發生異常";
        }
        finally
        {
            if (!handoffLaunched)
            {
                BtnSelfUpdate.IsEnabled = true;
                BtnCancelSelfUpdate.Visibility = Visibility.Collapsed;
                BtnOpenReleasePage.IsEnabled = true;
                BtnDismissUpdateBanner.IsEnabled = true;
                _updateCts?.Dispose();
                _updateCts = null;
                SetBusy(false, finalSummary);
            }
        }

        if (!handoffLaunched && staged is not null && !staged.Success && !_isExplicitExit)
        {
            var fallback = MessageBox.Show(
                $"自動更新失敗：\n{staged.Message}\n\n是否改為開啟 GitHub 下載頁面手動更新？",
                "自動更新未完成",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (fallback == MessageBoxResult.Yes)
                OpenSafeHttpsUrl(update.ReleaseUrl);
        }
    }

    private void BtnOpenReleasePage_Click(object sender, RoutedEventArgs e) =>
        OpenSafeHttpsUrl(_latestReleaseUrl);

    private void BtnDismissUpdateBanner_Click(object sender, RoutedEventArgs e) =>
        UpdateBanner.Visibility = Visibility.Collapsed;

    private void UpdateDeployModeUi()
    {
        var status = LocalInstallService.GetStatus();
        if (status.IsRunningFromInstalledLocation)
        {
            TxtDeployModeDesc.Text = $"目前：本機已安裝版（{status.InstalledDirectory}）";
            BtnInstallToLocal.Visibility = Visibility.Collapsed;
            BtnOpenInstallDir.Visibility = Visibility.Visible;
            BtnUninstallLocal.Visibility = Visibility.Visible;
        }
        else if (AppPaths.IsPortableMode)
        {
            TxtDeployModeDesc.Text = status.IsInstalledEntryPresent
                ? $"目前：攜帶版（本機另已安裝於 {status.InstalledDirectory}）"
                : $"目前：攜帶版模式（資料存於 {AppPaths.DataRoot}）";
            BtnInstallToLocal.Content = status.IsInstalledEntryPresent ? "更新本機安裝" : "安裝至本機";
            BtnInstallToLocal.Visibility = Visibility.Visible;
            BtnOpenInstallDir.Visibility = status.IsInstalledEntryPresent ? Visibility.Visible : Visibility.Collapsed;
            BtnUninstallLocal.Visibility = status.IsInstalledEntryPresent ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            TxtDeployModeDesc.Text = status.IsInstalledEntryPresent
                ? $"目前：本機免安裝模式（已註冊本機版於 {status.InstalledDirectory}）"
                : $"目前：本機免安裝模式（資料存於 {AppPaths.DataRoot}）";
            BtnInstallToLocal.Content = status.IsInstalledEntryPresent ? "重新安裝至本機" : "安裝至本機";
            BtnInstallToLocal.Visibility = Visibility.Visible;
            BtnOpenInstallDir.Visibility = status.IsInstalledEntryPresent ? Visibility.Visible : Visibility.Collapsed;
            BtnUninstallLocal.Visibility = status.IsInstalledEntryPresent ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void PortableBadge_Click(object sender, MouseButtonEventArgs e) =>
        await RunLocalInstallFlowAsync();

    private async void BtnInstallToLocal_Click(object sender, RoutedEventArgs e) =>
        await RunLocalInstallFlowAsync();

    private async Task RunLocalInstallFlowAsync()
    {
        if (_isBusy)
        {
            SetStatusOnly("目前有作業正在執行，請稍候完成後再進行本機安裝。");
            return;
        }

        var dialog = new InstallLocalWindow { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedOptions is null)
            return;

        if (_isBusy || _isExplicitExit) return;

        var options = dialog.SelectedOptions;
        LocalInstallResult? result = null;
        bool relaunched = false;

        SetBusy(true, "正在將 WinPulse 落地安裝至本機目錄...", indeterminate: true);
        try
        {
            result = await LocalInstallService.InstallToLocalAsync(options, AppendLog);
            if (result.Success)
            {
                UpdateDeployModeUi();
                if (result.RequiresRelaunch && !string.IsNullOrWhiteSpace(result.InstalledExePath))
                {
                    if (Application.Current is App app)
                        app.ReleaseSingleInstanceForRelaunch();

                    if (LocalInstallService.LaunchInstalledLocal(result.InstalledExePath, AppendLog))
                    {
                        relaunched = true;
                        ExitApplicationCompletely();
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[落地安裝異常] {ex.Message}");
            result = new LocalInstallResult(false, "", ex.Message, false);
        }
        finally
        {
            if (!relaunched)
            {
                SetBusy(false, result?.Success == true ? "本機落地安裝已完成" : "本機落地安裝未完成");
            }
        }

        if (!relaunched && result is not null && !_isExplicitExit)
        {
            MessageBox.Show(
                result.Message,
                result.Success ? "落地安裝完成" : "落地安裝失敗",
                MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    private void BtnOpenInstallDir_Click(object sender, RoutedEventArgs e)
    {
        var status = LocalInstallService.GetStatus();
        if (string.IsNullOrWhiteSpace(status.InstalledDirectory) || !Directory.Exists(status.InstalledDirectory))
        {
            SetStatusOnly("找不到本機安裝目錄。");
            return;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{status.InstalledDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppendLog($"[開啟安裝目錄失敗] {ex.Message}");
        }
    }

    private void BtnUninstallLocal_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            SetStatusOnly("目前有作業正在執行，請稍候完成後再執行解除安裝。");
            return;
        }

        var status = LocalInstallService.GetStatus();
        var uninstallerExe = !string.IsNullOrWhiteSpace(status.InstalledExePath) && File.Exists(status.InstalledExePath)
            ? status.InstalledExePath
            : Environment.ProcessPath;

        if (string.IsNullOrWhiteSpace(uninstallerExe) || !File.Exists(uninstallerExe))
        {
            SetStatusOnly("找不到解除安裝執行檔。");
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = uninstallerExe,
                WorkingDirectory = Path.GetDirectoryName(uninstallerExe) ?? AppContext.BaseDirectory,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(LocalInstallService.UninstallArg);
            using var _ = Process.Start(psi);

            if (status.IsRunningFromInstalledLocation)
            {
                ExitApplicationCompletely();
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[啟動解除安裝失敗] {ex.Message}");
            MessageBox.Show($"無法啟動解除安裝程序：{ex.Message}", "解除安裝失敗", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnDisableDryRun_Click(object sender, RoutedEventArgs e) =>
        ChkDryRun.IsChecked = false;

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
            SetStatusOnly(msg);
        }
        else
        {
            AppendLog($"[開機啟動] {msg}");
            SetStatusOnly(msg);
            _isInitializingSettings = true;
            ChkStartWithWindows.IsChecked = !enable;
            _isInitializingSettings = false;
        }
    }

    private async void BtnCheckAppUpdate_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "正在連線 GitHub 檢查 WinPulse 最新版本...");
        UpdateCheckResult? result = null;
        string summary = "版本檢查結束";
        try
        {
            result = await UpdateCheckService.CheckLatestAsync(_appCts.Token);
            AppendLog($"[版本檢查] {result.Message}");
            summary = result.Success
                ? (result.HasUpdate ? $"發現新版本 v{result.LatestVersion}！" : $"目前 v{result.CurrentVersion} 已是最新版本")
                : "無法連線檢查更新";
        }
        catch (OperationCanceledException)
        {
            summary = "已取消版本檢查";
        }
        catch (Exception ex)
        {
            AppendLog($"[版本檢查失敗] {ex.Message}");
            summary = "檢查版本時發生錯誤";
        }
        finally
        {
            SetBusy(false, summary);
        }

        if (result is null || _isExplicitExit) return;

        if (result.Success && result.HasUpdate)
        {
            ShowUpdateBanner(result);

            if (result.CanSelfUpdate)
            {
                var choice = MessageBox.Show(
                    $"發現新版本 v{result.LatestVersion}（目前為 v{result.CurrentVersion}）！\n\n" +
                    $"• 按「是」：直接一鍵下載（{result.EditionLabel}，約 {result.FormattedSize}）、驗證並自動更新重啟\n" +
                    $"• 按「否」：開啟 GitHub 下載頁面手動下載\n" +
                    $"• 按「取消」：稍後再說",
                    "發現新版本",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Information);

                if (choice == MessageBoxResult.Yes)
                    await StartSelfUpdateAsync(result);
                else if (choice == MessageBoxResult.No)
                    OpenSafeHttpsUrl(result.ReleaseUrl);
            }
            else
            {
                var go = MessageBox.Show(result.Message, "發現新版本", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (go == MessageBoxResult.Yes)
                    OpenSafeHttpsUrl(result.ReleaseUrl);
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
            onToggleMiniMonitor: () =>
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(() => BtnToggleMiniMonitor_Click(this, new RoutedEventArgs()));
            },
            onQuickTrimMemory: async () =>
            {
                if (_trayTrimRunning) return 0;
                _trayTrimRunning = true;
                try
                {
                    bool dryRun = await Dispatcher.InvokeAsync(() => IsDryRun);
                    var (_, freedMb) = await _memoryService.OptimizeMemoryAsync(dryRun, AppendLog);
                    if (!Dispatcher.HasShutdownStarted)
                        await Dispatcher.InvokeAsync(RefreshRamCardOnlyAsync).Task.Unwrap();
                    return freedMb;
                }
                catch (Exception ex)
                {
                    AppendLog($"[系統匣記憶體釋放失敗] {ex.Message}");
                    return 0;
                }
                finally
                {
                    _trayTrimRunning = false;
                }
            },
            onExitApp: () =>
            {
                if (!ConfirmExitWhileBusy()) return;
                LaunchStagedUpdate(UpdateCheckService.NoRestartArg);
                ExitApplicationCompletely();
            });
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
        if (_isExplicitExit) return;
        ApplyStagedUpdateWhenHidden();
        if (_isExplicitExit) return;
        try
        {
            var snap = _monitorService.Sample();
            _lastRamUsagePct = snap.RamUsagePercent;

            TxtLiveCpuPct.Text = $"CPU {snap.CpuUsagePercent}%";
            TxtRamSummary.Text = $"{snap.RamUsedGb:0.0} / {snap.RamTotalGb:0.0} GB ({snap.RamUsagePercent}%)";
            BarRam.Value = snap.RamUsagePercent;
            TxtPerfRamLive.Text = $"RAM {snap.RamUsagePercent}%（可用 {snap.RamAvailGb:0.0} GB）";

            if (_miniMonitor is { IsVisible: true })
                _miniMonitor.UpdateTelemetry(snap);
            _trayService?.UpdateHoverText(snap.CpuUsagePercent, snap.RamUsagePercent);

            // 智慧自動釋放記憶體（使用 UtcNow 避免日光節約/時區調整影響 5 分鐘冷卻）
            if (ChkSmartRamAuto.IsChecked == true && !_autoRamRunning && !_isBusy)
            {
                var nowUtc = DateTime.UtcNow;
                var cooldownPassed = (nowUtc - _lastAutoRamReleaseUtc) >= TimeSpan.FromMinutes(5);
                if (snap.RamUsagePercent >= _smartRamThreshold && cooldownPassed)
                {
                    _autoRamRunning = true;
                    _lastAutoRamReleaseUtc = nowUtc;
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
        catch (Exception ex)
        {
            AppendLog($"[即時監控異常] {ex.Message}");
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

        (string grade, SolidColorBrush fg, SolidColorBrush bg, SolidColorBrush bd) = total switch
        {
            >= 85 => ("極佳", BrushEmeraldFg, BrushEmeraldBg, BrushEmeraldBorder),
            >= 70 => ("良好", BrushSkyFg, BrushSkyBg, BrushSkyBorder),
            >= 55 => ("普通", BrushAmberFg, BrushAmberBg, BrushAmberBorder),
            _ => ("建議優化", BrushDangerFg, BrushDangerBg, BrushDangerBorder)
        };

        TxtHealthGrade.Text = grade;
        TxtHealthGrade.Foreground = fg;
        HealthGradePill.Background = bg;
        HealthGradePill.BorderBrush = bd;
        HealthScoreRing.BorderBrush = bd;

        var scoreTooltip =
            $"系統健康評分明細（總分 {total} / 100）：\n" +
            $"• 安全優化完成度：{optScore} / 40（已套用 {safeApplied}/{safeItems.Count} 項）\n" +
            $"• 磁碟空間與硬碟健康：{diskScore} / 25{(hasDiskAlert ? "（偵測到硬碟健康警告）" : "")}\n" +
            $"• 暫存檔清潔度：{cleanScore} / 20（可清理 {CleanupItem.FormatBytes(cleanBytes)}）\n" +
            $"• 即時記憶體餘裕：{ramScore} / 15（目前 {_lastRamUsagePct}%）";
        HealthScoreRing.ToolTip = scoreTooltip;
    }

    private void SetMiniMonitorButtonText(string label)
    {
        BtnToggleMiniMonitor.Content = label;
        BtnToggleMiniMonitorPerf.Content = label;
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
                    SetMiniMonitorButtonText("懸浮監控");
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
        SetMiniMonitorButtonText("隱藏懸浮");
        _settings.ShowMiniMonitor = true;
        SettingsService.Save(_settings);
    }

    private void BtnToggleMiniMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (_miniMonitor is not null && _miniMonitor.IsVisible)
        {
            _miniMonitor.Hide();
            SetMiniMonitorButtonText("懸浮監控");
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
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        // 同步第二項「整個系統碟」為實際系統碟根路徑
        if (CmbLargeScope.Items.Count >= 2 && CmbLargeScope.Items[1] is ComboBoxItem sysItem)
        {
            sysItem.Content = $"整個系統碟 ({sysRoot})";
            sysItem.Tag = sysRoot;
        }

        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception ex)
        {
            AppendLog($"[磁碟清單] 無法列舉磁碟機：{ex.Message}");
            return;
        }

        foreach (var d in drives)
        {
            try
            {
                if (!d.IsReady) continue;
                if (d.Name.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)) continue;
                string vol = "";
                try { vol = d.VolumeLabel; } catch { /* BitLocker / access denied */ }
                var label = string.IsNullOrWhiteSpace(vol) ? $"磁碟 ({d.Name})" : $"{vol} ({d.Name})";
                CmbLargeScope.Items.Add(new ComboBoxItem { Content = label, Tag = d.Name });
            }
            catch (IOException) { /* drive not ready */ }
            catch (UnauthorizedAccessException) { /* locked volume */ }
        }
    }

    private void UpdateAdminBadge()
    {
        bool isAdmin = ProcessRunner.IsAdministrator();
        if (isAdmin)
        {
            TxtAdminStatus.Text = "● 系統管理員模式";
            TxtAdminStatus.Foreground = BrushEmeraldFg;
            AdminBadgeBorder.Background = BrushAdminEmeraldBg;
            AdminBadgeBorder.BorderBrush = BrushEmeraldBorder;
            BtnElevate.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtAdminStatus.Text = "● 一般權限";
            TxtAdminStatus.Foreground = BrushAmberFg;
            AdminBadgeBorder.Background = BrushAmberBg;
            AdminBadgeBorder.BorderBrush = BrushAmberBorder;
            BtnElevate.Visibility = Visibility.Visible;
        }
    }

    private async Task RefreshEverythingAsync()
    {
        if (_isBusy) return;
        SetBusy(true, "正在偵測系統狀態與掃描可清理空間...");
        string summary = "系統偵測完成";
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
            TxtActivePowerPlan.Text = $"目前：{overview.ActivePowerPlan}";
            TxtPowerPlanBrief.Text = $"電源計畫：{overview.ActivePowerPlan}";

            _tweakCatalog.RefreshStatus(_privacyTweaks);
            _tweakCatalog.RefreshStatus(_performanceTweaks);
            UpdateOptimizationSummary();

            ReloadStartupItems();
            ReloadAdapters();
            ReloadSnapshots();

            await ReloadDisksInternalAsync();
            await RefreshAutoMaintStatusAsync();
            await _cleanupService.ScanAsync(_cleanupItems.ToList(), AppendLog);
            UpdateCleanupTotalHeader();
            UpdateHealthScore();

            var totalClean = CleanupItem.FormatBytes(_cleanupItems.Sum(i => i.SizeBytes));
            var warningDisk = _diskItems.FirstOrDefault(d =>
                d.HealthStatus.Equals("Warning", StringComparison.OrdinalIgnoreCase) ||
                d.HealthStatus.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase));
            var extra = warningDisk is not null ? $"｜注意：{warningDisk.HeaderTitle} 回報健康警告" : "";
            summary = $"系統偵測完成｜可安全清理約 {totalClean}{extra}";
        }
        catch (OperationCanceledException)
        {
            summary = "已取消系統偵測";
        }
        catch (Exception ex)
        {
            AppendLog($"[系統偵測部分失敗] {ex.Message}");
            summary = $"系統偵測部分失敗：{ex.Message}";
        }
        finally
        {
            SetBusy(false, summary, isFinished: false);
        }
    }

    private async Task ReloadDisksInternalAsync()
    {
        var disks = await _diskService.LoadDisksAsync(AppendLog);
        _diskItems.Clear();
        foreach (var d in disks)
            _diskItems.Add(d);
        EmptyDiskOptCard.Visibility = _diskItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_diskItems.Count == 0)
            TxtEmptyDiskOpt.Text = "目前未偵測到可最佳化的固定本機磁碟槽（可能受權限或磁碟狀態限制）。";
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
        EmptyStartupCard.Visibility = _startupApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReloadAdapters()
    {
        var adapters = _networkService.GetActiveAdapters();
        CmbAdapters.ItemsSource = adapters;
        if (adapters.Count > 0)
            CmbAdapters.SelectedIndex = 0;
        TxtNoAdaptersHint.Visibility = adapters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReloadSnapshots()
    {
        _snapshots.Clear();
        foreach (var snap in _backupService.LoadSnapshots())
            _snapshots.Add(snap);

        EmptyBackupCard.Visibility = _snapshots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetStatusOnly(string status)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        void Apply()
        {
            if (_isBusy) return; // 不覆蓋正在執行中的長任務狀態
            TxtStatusMessage.Text = status;
        }
        if (Dispatcher.CheckAccess()) Apply();
        else Dispatcher.BeginInvoke(Apply);
    }

    private void SetBusy(bool busy, string status, bool isFinished = true, bool indeterminate = true)
    {
        _isBusy = busy;
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        void Apply()
        {
            TxtStatusMessage.Text = status;
            // 使用 Hidden 保留 3px 進度條槽位，避免內容區上下跳動
            MainProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
            MainProgressBar.IsIndeterminate = busy && indeterminate;
            if (!busy) MainProgressBar.Value = 0;
            BtnOneClickOptimize.IsEnabled = !busy;
            BtnRestoreLatest.IsEnabled = !busy;

            if (busy)
            {
                TxtStatusBadge.Text = "⏳ 執行中";
                TxtStatusBadge.Foreground = BrushSkyFg;
                StatusPillBorder.Background = BrushSkyBg;
                StatusPillBorder.BorderBrush = BrushSkyBorder;
            }
            else if (isFinished)
            {
                TxtStatusBadge.Text = "✔ 已完成";
                TxtStatusBadge.Foreground = BrushEmeraldFg;
                StatusPillBorder.Background = BrushEmeraldBg;
                StatusPillBorder.BorderBrush = BrushEmeraldBorder;
            }
            else
            {
                TxtStatusBadge.Text = "● 就緒";
                TxtStatusBadge.Foreground = BrushMutedFg;
                StatusPillBorder.Background = BrushMutedBg;
                StatusPillBorder.BorderBrush = BrushMutedBorder;
            }
        }

        if (Dispatcher.CheckAccess()) Apply();
        else Dispatcher.BeginInvoke(Apply);
    }

    private async Task RunBusyAsync(
        string startStatus,
        Func<CancellationToken, Task<string>> work,
        bool indeterminate = true,
        bool isFinishedOnDone = true)
    {
        if (_isBusy) return;
        SetBusy(true, startStatus, isFinished: false, indeterminate: indeterminate);
        string summary = "作業完成";
        try
        {
            summary = await work(_appCts.Token);
        }
        catch (OperationCanceledException)
        {
            summary = "已取消作業";
            isFinishedOnDone = false;
        }
        catch (Exception ex)
        {
            AppendLog($"[作業錯誤] {ex.Message}");
            summary = $"作業失敗：{ex.Message}";
        }
        finally
        {
            SetBusy(false, summary, isFinished: isFinishedOnDone);
        }
    }

    /// <summary>執行唯讀掃描，期間於狀態列提供取消按鈕。取消時保留畫面上原有的結果。</summary>
    private async Task RunCancellableScanAsync(string startStatus, Func<CancellationToken, Task<string>> scan)
    {
        if (_isBusy) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_appCts.Token);
        _scanCts = cts;
        BtnCancelScan.Content = "取消掃描";
        BtnCancelScan.IsEnabled = true;
        BtnCancelScan.Visibility = Visibility.Visible;
        try
        {
            await RunBusyAsync(startStatus, async _ =>
            {
                try
                {
                    return await scan(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    AppendLog("[已取消] 使用者中止了掃描，未變更任何檔案。");
                    throw;
                }
            });
        }
        finally
        {
            _scanCts = null;
            BtnCancelScan.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnCancelScan_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is null) return;
        BtnCancelScan.IsEnabled = false;
        BtnCancelScan.Content = "取消中...";
        _scanCts.Cancel();
    }

    private void ReportProgress(double percent, string status)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isBusy) return;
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
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {message}";

        void Apply()
        {
            _logLineCount++;
            _logBuffer.Enqueue(stamped);
            if (_logBuffer.Count > LogTrimThreshold)
            {
                while (_logBuffer.Count > MaxLogLines)
                    _logBuffer.Dequeue();
                TxtLogOutput.Text = string.Join(Environment.NewLine, _logBuffer) + Environment.NewLine;
            }
            else
            {
                TxtLogOutput.AppendText(stamped + Environment.NewLine);
            }
            TxtLogOutput.ScrollToEnd();
            UpdateDetailsButtonText();
        }

        if (Dispatcher.CheckAccess()) Apply();
        else Dispatcher.BeginInvoke(Apply);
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

        MainContentScrollViewer?.ScrollToTop();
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
        MainContentScrollViewer?.ScrollToTop();
    }

    private void BackupSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelBackupSnapshots is null) return;
        bool isSnap = SubBackupSnapshots.IsChecked == true;
        PanelBackupSnapshots.Visibility = isSnap ? Visibility.Visible : Visibility.Collapsed;
        ActionsBackupSnapshots.Visibility = isSnap ? Visibility.Visible : Visibility.Collapsed;
        PanelBackupAuto.Visibility = SubBackupAuto.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        MainContentScrollViewer?.ScrollToTop();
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
        MainContentScrollViewer?.ScrollToTop();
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
        MainContentScrollViewer?.ScrollToTop();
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
        MainContentScrollViewer?.ScrollToTop();

        if (!isUpd && !_installedAppsLoaded)
        {
            try { await ReloadInstalledSoftwareAsync(); }
            catch (Exception ex) { AppendLog($"[軟體清單載入失敗] {ex.Message}"); }
        }
    }

    private async Task ReloadInstalledSoftwareAsync()
    {
        if (_isBusy) return;
        EmptyUninstallCard.Visibility = Visibility.Visible;
        TxtEmptyUninstall.Text = "正在掃描並分析本機已安裝傳統應用程式，請稍候...";

        await RunBusyAsync("正在載入本機已安裝傳統應用程式清單...", async _ =>
        {
            _allInstalledSoftware = await _uninstallerService.LoadInstalledProgramsAsync(AppendLog);
            _installedAppsLoaded = true;
            ApplyInstalledSoftwareFilterAndSort();
            return $"已載入 {_allInstalledSoftware.Count} 款已安裝程式";
        }, isFinishedOnDone: false);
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
        var rawText = TxtUninstallSearch.Text ?? "";
        var keyword = rawText.Trim();
        TxtUninstallPlaceholder.Visibility = string.IsNullOrEmpty(rawText) ? Visibility.Visible : Visibility.Collapsed;
        BtnClearUninstallSearch.Visibility = string.IsNullOrEmpty(rawText) ? Visibility.Collapsed : Visibility.Visible;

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

        if (result.Count == 0)
        {
            EmptyUninstallCard.Visibility = Visibility.Visible;
            TxtEmptyUninstall.Text = _allInstalledSoftware.Count == 0
                ? "未偵測到任何已安裝的傳統 Win32 應用程式。"
                : "找不到符合目前搜尋關鍵字或篩選條件的軟體，請嘗試清除搜尋條件。";
        }
        else
        {
            EmptyUninstallCard.Visibility = Visibility.Collapsed;
        }

        int suggestedTotal = _allInstalledSoftware.Count(i => i.IsSuggestedToReview);
        TxtUninstallCount.Text = (string.IsNullOrEmpty(keyword) && ChkOnlySuggestedRemove.IsChecked != true)
            ? $"共 {result.Count} 款軟體（其中 {suggestedTotal} 款標記為建議檢視／移除）"
            : $"顯示 {result.Count} / {_allInstalledSoftware.Count} 款軟體";
    }

    private async void BtnReloadInstalledApps_Click(object sender, RoutedEventArgs e)
    {
        try { await ReloadInstalledSoftwareAsync(); }
        catch (Exception ex) { AppendLog($"[重新載入軟體失敗] {ex.Message}"); }
    }

    private void TxtUninstallSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var rawText = TxtUninstallSearch.Text ?? "";
        TxtUninstallPlaceholder.Visibility = string.IsNullOrEmpty(rawText) ? Visibility.Visible : Visibility.Collapsed;
        BtnClearUninstallSearch.Visibility = string.IsNullOrEmpty(rawText) ? Visibility.Collapsed : Visibility.Visible;

        if (!_installedAppsLoaded) return;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void BtnClearUninstallSearch_Click(object sender, RoutedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        TxtUninstallSearch.Text = string.Empty;
        TxtUninstallSearch.Focus();
        if (_installedAppsLoaded)
            ApplyInstalledSoftwareFilterAndSort();
    }

    private void CmbUninstallSort_Changed(object sender, SelectionChangedEventArgs e)
    {
        var tag = (CmbUninstallSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "name";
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
        if (confirm != MessageBoxResult.Yes || _isBusy) return;

        List<string> leftovers = [];
        await RunBusyAsync($"正在解除安裝「{item.DisplayName}」...", async _ =>
        {
            var (launched, foundLeftovers) = await _uninstallerService.UninstallAsync(item, IsDryRun, AppendLog);
            leftovers = foundLeftovers;
            return launched
                ? (IsDryRun ? $"模擬預覽：將啟動「{item.DisplayName}」解除安裝程式" : $"「{item.DisplayName}」解除安裝程式已結束")
                : $"無法啟動「{item.DisplayName}」解除安裝程式";
        });

        if (!IsDryRun && !_isExplicitExit)
        {
            try
            {
                await ReloadInstalledSoftwareAsync();

                if (leftovers.Count > 0)
                {
                    var choice = MessageBox.Show(
                        $"偵測到「{item.DisplayName}」的原始安裝資料夾仍有殘留檔案：\n\n{string.Join("\n", leftovers)}\n\n是否要將該殘留資料夾安全移至 Windows 資源回收筒？\n（選「否」則不更動，您可自行檢視）",
                        "偵測到解除安裝殘留目錄",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);

                    if (choice == MessageBoxResult.Yes && !_isBusy)
                    {
                        await RunBusyAsync("正在將殘留目錄安全移至資源回收筒...", async _ =>
                        {
                            int moved = 0;
                            await Task.Run(() =>
                            {
                                foreach (var dir in leftovers)
                                {
                                    if (DuplicateAndEmptyCleanerService.MoveToRecycleBin(dir))
                                    {
                                        moved++;
                                        AppendLog($"[殘留清理] 已將殘留目錄移至資源回收筒：{dir}");
                                    }
                                    else
                                    {
                                        AppendLog($"[殘留清理略過] 無法安全移至資源回收筒（已保留原目錄）：{dir}");
                                    }
                                }
                            });
                            return $"已將 {moved} / {leftovers.Count} 個殘留資料夾移至資源回收筒";
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[解除安裝後續處理異常] {ex.Message}");
            }
        }
    }

    // ==================== 頂部四張 KPI 卡片點擊詳情 ====================
    private void CardOs_Click(object sender, MouseButtonEventArgs e)
    {
        _activePowerPlan = ProcessRunner.GetActivePowerPlanName();
        TxtActivePowerPlan.Text = $"目前：{_activePowerPlan}";
        TxtPowerPlanBrief.Text = $"電源計畫：{_activePowerPlan}";
        DetailWindow.ShowOsDetail(this, _activePowerPlan);
    }

    private async void CardRam_Click(object sender, MouseButtonEventArgs e)
    {
        DetailWindow.ShowRamDetail(this, IsDryRun, AppendLog);
        try { await RefreshRamCardOnlyAsync(); } catch { /* ignore */ }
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
        if (_isBusy)
        {
            AppendLog("[提示] 目前有作業正在執行，請等待完成後再切換為系統管理員模式。");
            return;
        }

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
        _logBuffer.Clear();
        TxtLogOutput.Clear();
        _logLineCount = 0;
        UpdateDetailsButtonText();
    }

    private async void BtnRefreshAll_Click(object sender, RoutedEventArgs e)
    {
        try { await RefreshEverythingAsync(); }
        catch (Exception ex) { AppendLog($"[重新整理失敗] {ex.Message}"); }
    }

    private async Task HandlePostTweakRestartNoticeAsync(bool needsRestart, bool needsExplorerRestart)
    {
        if (IsDryRun || _isExplicitExit) return;

        if (needsRestart)
        {
            AppendLog("[提醒] 部分套用／還原的進階設定需要重新開機後才會完整生效。");
        }
        else if (needsExplorerRestart)
        {
            var choice = MessageBox.Show(
                "部分外觀／右鍵選單或工作列設定需要重新啟動檔案總管（explorer.exe）才會立即生效。\n\n是否現在立即重新啟動檔案總管？",
                "建議重啟檔案總管",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (choice == MessageBoxResult.Yes && !_isBusy)
            {
                await RunBusyAsync("正在重新啟動檔案總管...", async _ =>
                {
                    await _networkService.RestartExplorerAsync(false, AppendLog);
                    return "檔案總管已重新啟動，介面設定已立即生效";
                });
            }
        }
    }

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

        if (confirm != MessageBoxResult.Yes || _isBusy) return;

        bool needsRestart = false;
        bool needsExplorer = false;

        await RunBusyAsync($"{modeText}正在執行一鍵安全優化...", async _ =>
        {
            AppendLog($"========== 開始執行{modeText}一鍵安全優化 ==========");
            ReportProgress(15, $"{modeText}步驟 1/4：建立系統還原點");
            bool restorePointOk = await _backupService.CreateSystemRestorePointAsync("WinPulse 一鍵安全優化前備份", IsDryRun, AppendLog);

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
            needsRestart = _tweakCatalog.LastApplyNeedsRestart;
            needsExplorer = _tweakCatalog.LastApplyNeedsExplorerRestart;

            ReportProgress(90, $"{modeText}步驟 4/4：整理閒置記憶體與清除 DNS");
            var (_, freedRamMb) = await _memoryService.OptimizeMemoryAsync(IsDryRun, AppendLog);
            await _networkService.FlushDnsAsync(IsDryRun, AppendLog);

            UpdateOptimizationSummary();
            UpdateCleanupTotalHeader();
            ReloadSnapshots();
            await RefreshRamCardOnlyAsync();
            ReportProgress(100, $"{modeText}一鍵優化完成");

            var restartNote = !IsDryRun && needsRestart
                ? "\n• 生效提醒：部分進階設定需重新開機後完全生效"
                : (!IsDryRun && needsExplorer ? "\n• 生效提醒：部分介面設定重啟檔案總管後即可立即生效" : "");

            var finalSummary = $"{modeText}一鍵優化完成：清理 {CleanupItem.FormatBytes(freedBytes)}、套用 {applied} 項優化、釋放 {freedRamMb:0} MB 記憶體";
            AppendLog($"========== {finalSummary} ==========");
            MessageBox.Show(
                $"{modeText}一鍵安全優化已完成！\n\n" +
                $"• 清理空間：{CleanupItem.FormatBytes(freedBytes)}（{deletedFiles:N0} 個檔案）\n" +
                $"• 套用安全優化：{applied} 項（略過 {skipped} 項）\n" +
                $"• 釋放閒置記憶體：約 {freedRamMb:0.0} MB\n" +
                $"• 備份狀態：{(IsDryRun ? "模擬模式未寫入" : $"系統還原點{(restorePointOk ? "已建立" : "未建立（原因見詳細內容）")}、登錄檔快照{(applied > 0 ? "已建立" : "無需建立")}")}{restartNote}",
                "優化完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return finalSummary;
        }, indeterminate: false);

        try { await HandlePostTweakRestartNoticeAsync(needsRestart, needsExplorer); }
        catch (Exception ex) { AppendLog($"[後續提醒異常] {ex.Message}"); }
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
        try { await RestoreSnapshotWithConfirmAsync(latest); }
        catch (Exception ex) { AppendLog($"[還原快照失敗] {ex.Message}"); }
    }

    // ==================== 空間清理、WinSxS 與大檔案分析 ====================
    private async void BtnScanCleanup_Click(object sender, RoutedEventArgs e)
    {
        await RunCancellableScanAsync("正在掃描磁碟暫存與快取空間...", async ct =>
        {
            await _cleanupService.ScanAsync(_cleanupItems.ToList(), AppendLog, ct);
            UpdateCleanupTotalHeader();
            return $"空間掃描完成：共可安全釋放約 {CleanupItem.FormatBytes(_cleanupItems.Sum(i => i.SizeBytes))}";
        });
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

        await RunBusyAsync("正在清理勾選的暫存與快取檔案...", async _ =>
        {
            var (freed, count) = await _cleanupService.CleanAsync(selected, IsDryRun, AppendLog);
            UpdateCleanupTotalHeader();
            var summary = $"清理完成：{(IsDryRun ? "模擬預計" : "已")}釋放 {CleanupItem.FormatBytes(freed)}（{count:N0} 個檔案）";
            AppendLog(summary);
            return summary;
        });
    }

    private void UpdateWinSxSProgressUi(double pct, string stage, string statusLine, bool isDone = false)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            WinSxSProgressCard.Visibility = Visibility.Visible;
            TxtWinSxSStage.Text = stage;
            TxtWinSxSPercent.Text = $"{pct:0.0}%";
            BarWinSxS.Value = Math.Clamp(pct, 0, 100);
            TxtWinSxSLiveStatus.Text = statusLine;

            if (isDone)
            {
                WinSxSStagePill.Background = BrushEmeraldBg;
                WinSxSStagePill.BorderBrush = BrushEmeraldBorder;
                TxtWinSxSStage.Foreground = BrushEmeraldFg;
                TxtWinSxSPercent.Foreground = BrushEmeraldFg;
                BarWinSxS.Foreground = BrushEmeraldBorder;
            }
            else
            {
                WinSxSStagePill.Background = BrushSkyBg;
                WinSxSStagePill.BorderBrush = BrushSkyBorder;
                TxtWinSxSStage.Foreground = BrushSkyFg;
                TxtWinSxSPercent.Foreground = BrushSkyFg;
                BarWinSxS.Foreground = BrushSkyBorder;
            }
        });
    }

    private async void BtnAnalyzeWinSxS_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        BtnAnalyzeWinSxS.IsEnabled = false;
        BtnRunWinSxS.IsEnabled = false;

        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => TxtWinSxSElapsed.Text = $"已耗時 {sw.Elapsed:mm\\:ss}";
        TxtWinSxSElapsed.Text = "已耗時 00:00";
        UpdateWinSxSProgressUi(5, "分析中", "正在掃描 Windows 元件存放區，請稍候...");
        timer.Start();

        try
        {
            await RunBusyAsync("正在分析 WinSxS 元件存放區...", async _ =>
            {
                var report = await _networkService.AnalyzeWinSxSAsync(AppendLog, (pct, msg) =>
                {
                    UpdateWinSxSProgressUi(pct, "分析中", msg);
                    ReportProgress(pct, "WinSxS 元件空間分析中");
                });
                UpdateWinSxSProgressUi(100, "✔ 分析完成", report, isDone: true);
                return "WinSxS 元件存放區分析已完成";
            });
        }
        finally
        {
            timer.Stop();
            sw.Stop();
            BtnAnalyzeWinSxS.IsEnabled = true;
            BtnRunWinSxS.IsEnabled = true;
        }
    }

    private async void BtnRunWinSxSCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        BtnAnalyzeWinSxS.IsEnabled = false;
        BtnRunWinSxS.IsEnabled = false;

        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => TxtWinSxSElapsed.Text = $"已耗時 {sw.Elapsed:mm\\:ss}";
        TxtWinSxSElapsed.Text = "已耗時 00:00";
        UpdateWinSxSProgressUi(3, IsDryRun ? "模擬預覽" : "深度清理中", "正在啟動 DISM 元件存放區清理作業（期間請勿關閉程式）...");
        timer.Start();

        try
        {
            await RunBusyAsync("正在執行 WinSxS 系統元件深度清理...", async _ =>
            {
                var ok = await _networkService.RunWinSxSCleanupAsync(IsDryRun, AppendLog, (pct, msg) =>
                {
                    UpdateWinSxSProgressUi(pct, IsDryRun ? "模擬預覽" : "深度清理中", msg);
                    ReportProgress(pct, "WinSxS 深度清理進行中");
                });

                if (ok)
                {
                    var doneMsg = IsDryRun
                        ? "模擬預覽完成：將執行 DISM WinSxS 舊版元件深度清理"
                        : $"WinSxS 系統元件深度清理已完成（耗時 {sw.Elapsed:mm\\:ss}）";
                    UpdateWinSxSProgressUi(100, "✔ 清理完成", doneMsg, isDone: true);
                    return doneMsg;
                }
                else
                {
                    var failMsg = "WinSxS 清理未完成（請確認已使用系統管理員權限）";
                    UpdateWinSxSProgressUi(0, "未完成", failMsg, isDone: false);
                    return failMsg;
                }
            });
        }
        finally
        {
            timer.Stop();
            sw.Stop();
            BtnAnalyzeWinSxS.IsEnabled = true;
            BtnRunWinSxS.IsEnabled = true;
        }
    }

    private async void BtnScanLargeFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var scope = (CmbLargeScope.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "user_folders";
        var minMbStr = (CmbLargeMinSize.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "100";
        long minBytes = long.TryParse(minMbStr, out var mb) ? mb * 1024L * 1024L : 100L * 1024L * 1024L;

        await RunCancellableScanAsync("正在掃描大檔案空間佔用排行...", async ct =>
        {
            var files = await _largeFileService.ScanLargeFilesAsync(scope, minBytes, 25, AppendLog, ct);
            _largeFiles.Clear();
            foreach (var f in files) _largeFiles.Add(f);
            EmptyLargeFilesCard.Visibility = _largeFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_largeFiles.Count == 0)
                TxtEmptyLargeFiles.Text = $"掃描完成：在選定範圍內未發現超過 {minMbStr} MB 的本機大檔案（已自動略過 OneDrive 雲端預留檔）。";

            var totalTop = CleanupItem.FormatBytes(_largeFiles.Sum(f => f.SizeBytes));
            return _largeFiles.Count > 0
                ? $"大檔案掃描完成：列出前 {_largeFiles.Count} 大檔案（合計 {totalTop}）"
                : $"掃描完成：在此範圍未發現超過 {minMbStr} MB 的檔案";
        });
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

        await RunCancellableScanAsync("正在以 SHA-256 三階段精準掃描重複大檔案...", async ct =>
        {
            var found = await _dupEmptyService.ScanDuplicatesAsync(_dupScanScope, minBytes, AppendLog, ReportProgress, ct);
            _duplicateFiles.Clear();
            foreach (var f in found) _duplicateFiles.Add(f);

            DupResultsSection.Visibility = _duplicateFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateDupEmptyHintVisibility($"掃描完成：未發現超過 {minMbStr} MB 的重複大檔案（已自動排除硬連結與雲端預留檔）。");
            var totalBytes = _duplicateFiles.Sum(f => f.SizeBytes);
            TxtDupSummaryHeader.Text = $"重複大檔案：共 {_duplicateFiles.Count} 個多餘副本（可釋放 {CleanupItem.FormatBytes(totalBytes)}）";
            return _duplicateFiles.Count > 0
                ? $"重複檔案掃描完成：發現 {_duplicateFiles.Count} 個副本（可省 {CleanupItem.FormatBytes(totalBytes)}）"
                : $"掃描完成：未發現超過 {minMbStr} MB 的重複大檔案";
        });
    }

    private async void BtnScanEmptyFolders_Click(object sender, RoutedEventArgs e)
    {
        await RunCancellableScanAsync("正在安全掃描空資料夾...", async ct =>
        {
            var found = await _dupEmptyService.ScanEmptyFoldersAsync(_dupScanScope, AppendLog, ct);
            _emptyFolders.Clear();
            foreach (var f in found) _emptyFolders.Add(f);

            EmptyFoldersSection.Visibility = _emptyFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateDupEmptyHintVisibility("掃描完成：目前選定目錄中沒有多餘的空資料夾。");
            TxtEmptyFolderHeader.Text = $"空資料夾：共 {_emptyFolders.Count} 個可安全移除項目";
            return _emptyFolders.Count > 0
                ? $"空資料夾掃描完成：找到 {_emptyFolders.Count} 個空資料夾"
                : "掃描完成：目前目錄中沒有多餘的空資料夾";
        });
    }

    private void UpdateDupEmptyHintVisibility(string? emptyMessage = null)
    {
        bool bothEmpty = _duplicateFiles.Count == 0 && _emptyFolders.Count == 0;
        EmptyDupHintCard.Visibility = bothEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (bothEmpty && !string.IsNullOrWhiteSpace(emptyMessage))
            TxtEmptyDupHint.Text = emptyMessage;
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
            $"確定要將已勾選的 {selected.Count} 個重複副本（合計 {CleanupItem.FormatBytes(selected.Sum(x => x.SizeBytes))}）移至 Windows 資源回收筒嗎？\n（原始保留檔案完全不會被刪除；若磁碟不支援回收筒或容量不足將自動略過保護）",
            "確認清理重複檔案",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes || _isBusy) return;

        await RunBusyAsync("正在將勾選重複副本安全移至資源回收筒...", async _ =>
        {
            var (removed, freed, removedItems) = await _dupEmptyService.CleanDuplicatesWithResultsAsync(selected, IsDryRun, AppendLog);
            if (!IsDryRun)
            {
                foreach (var item in removedItems)
                    _duplicateFiles.Remove(item);

                DupResultsSection.Visibility = _duplicateFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtDupSummaryHeader.Text = $"重複大檔案：剩餘 {_duplicateFiles.Count} 個副本（合計 {CleanupItem.FormatBytes(_duplicateFiles.Sum(f => f.SizeBytes))}）";
                UpdateDupEmptyHintVisibility("所有選定的重複副本均已安全移至資源回收筒。");
            }

            int failedCount = selected.Count - removed;
            var failSuffix = !IsDryRun && failedCount > 0 ? $"（{failedCount} 個無法移入回收筒已安全保留）" : "";
            return $"重複檔案清理完成：{(IsDryRun ? "模擬" : "已")}移除 {removed} 個副本，釋放 {CleanupItem.FormatBytes(freed)}{failSuffix}";
        });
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

        await RunBusyAsync("正在二次複檢並移除勾選的空資料夾...", async _ =>
        {
            var (removed, removedItems) = await _dupEmptyService.CleanEmptyFoldersWithResultsAsync(selected, IsDryRun, AppendLog);
            if (!IsDryRun)
            {
                foreach (var item in removedItems)
                    _emptyFolders.Remove(item);

                EmptyFoldersSection.Visibility = _emptyFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtEmptyFolderHeader.Text = $"空資料夾：剩餘 {_emptyFolders.Count} 個項目";
                UpdateDupEmptyHintVisibility("已清理完成，目前沒有待處理的重複檔案或空資料夾。");
            }

            int skippedCount = selected.Count - removed;
            var skipSuffix = !IsDryRun && skippedCount > 0 ? $"（{skippedCount} 個已非空或受保護已保留）" : "";
            return $"空資料夾清理完成：{(IsDryRun ? "模擬" : "已")}移除 {removed} 個空資料夾{skipSuffix}";
        });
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
        if (st.RunsElevated && !IsDryRun && ProcessRunner.IsAdministrator() &&
            await AutoMaintenanceService.DowngradeElevatedTaskAsync())
        {
            AppendLog("[安全性] 已將自動維護排程由最高權限改為一般權限。");
            st = await _autoMaintService.GetStatusAsync();
        }

        TxtAutoMaintSummary.Text = st.ScheduleSummary;
        TxtAutoMaintNext.Text = $"下次執行：{st.NextRunTime}";
        TxtAutoMaintLast.Text = $"上次執行：{st.LastRunTime}";

        if (st.IsEnabled)
        {
            TxtAutoMaintBadge.Text = "● 已啟用";
            TxtAutoMaintBadge.Foreground = BrushEmeraldFg;
            AutoMaintStatusPill.Background = BrushEmeraldBg;
            AutoMaintStatusPill.BorderBrush = BrushEmeraldBorder;
        }
        else
        {
            TxtAutoMaintBadge.Text = "● 未啟用";
            TxtAutoMaintBadge.Foreground = BrushMutedFg;
            AutoMaintStatusPill.Background = BrushMutedBg;
            AutoMaintStatusPill.BorderBrush = BrushMutedBorder;
        }
    }

    private async void BtnEnableAutoMaint_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var freqKey = (CmbAutoMaintFreq.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "weekly_sun";
        bool cleanTemp = ChkAutoTemp.IsChecked == true;
        bool flushDns = ChkAutoDns.IsChecked == true;

        if (!cleanTemp && !flushDns)
        {
            MessageBox.Show("請至少勾選一項自動維護項目。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await RunBusyAsync("正在設定 Windows 工作排程器自動維護任務...", async _ =>
        {
            var ok = await _autoMaintService.EnableScheduleAsync(freqKey, cleanTemp, flushDns, IsDryRun, AppendLog);
            await RefreshAutoMaintStatusAsync();
            return ok
                ? (IsDryRun ? "模擬預覽完成：將註冊 Windows 定期自動維護排程" : "已成功啟用 Windows 定期自動維護排程")
                : "排程設定未完成（請確認系統權限或查看詳細內容）";
        });
    }

    private async void BtnDisableAutoMaint_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在停用並移除自動維護排程...", async _ =>
        {
            var ok = await _autoMaintService.DisableScheduleAsync(IsDryRun, AppendLog);
            await RefreshAutoMaintStatusAsync();
            if (IsDryRun) return "模擬預覽：將移除定期自動維護排程";
            return ok ? "已停用定期自動維護排程" : "停用排程未完成（請確認是否需管理員權限或查看詳細內容）";
        });
    }

    private async void BtnRunAutoMaintNow_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在立即測試執行自動維護任務...", async _ =>
        {
            var ok = await _autoMaintService.RunNowAsync(IsDryRun, AppendLog);
            await RefreshAutoMaintStatusAsync();
            return ok
                ? "自動維護測試執行完成"
                : File.Exists(_autoMaintService.ConfigPath)
                    ? "自動維護已執行，但部分項目未完成（請查看詳細內容）"
                    : $"尚未建立自動維護設定（{Path.GetFileName(_autoMaintService.ConfigPath)}），請先點「啟用 / 更新自動維護排程」";
        });
    }

    private void BtnOpenAutoMaintLog_Click(object sender, RoutedEventArgs e) => _autoMaintService.OpenMaintenanceLog();

    // ==================== 效能、記憶體、磁碟最佳化與啟動項 ====================
    private async void BtnPowerPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not string planKey) return;
        await RunBusyAsync("正在切換電源計畫...", async _ =>
        {
            await _networkService.SetPowerPlanAsync(planKey, IsDryRun, AppendLog);
            _activePowerPlan = ProcessRunner.GetActivePowerPlanName();
            TxtActivePowerPlan.Text = $"目前：{_activePowerPlan}";
            TxtPowerPlanBrief.Text = $"電源計畫：{_activePowerPlan}";
            return IsDryRun ? $"模擬預覽：切換電源計畫 ({planKey})" : $"電源計畫已切換為：{_activePowerPlan}";
        });
    }

    private async void BtnTrimMemory_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在整理背景程序工作集以釋放閒置記憶體...", async _ =>
        {
            var (trimmed, freedMb) = await _memoryService.OptimizeMemoryAsync(IsDryRun, AppendLog);
            await RefreshRamCardOnlyAsync();
            return IsDryRun
                ? "模擬預覽完成：將整理背景程序閒置工作集"
                : $"記憶體釋放完成：整理 {trimmed} 個程序，即時釋放約 {freedMb:0.0} MB";
        });
    }

    private async void BtnOpenRamModal_Click(object sender, RoutedEventArgs e)
    {
        DetailWindow.ShowRamDetail(this, IsDryRun, AppendLog);
        try { await RefreshRamCardOnlyAsync(); } catch { /* ignore */ }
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

        bool needsRestart = false;
        bool needsExplorer = false;

        await RunBusyAsync("正在套用效能與遊戲加速微調...", async _ =>
        {
            var (applied, skipped) = await _tweakCatalog.ApplyTweaksAsync(selected, _backupService, "效能與遊戲加速微調快照", IsDryRun, AppendLog);
            needsRestart = _tweakCatalog.LastApplyNeedsRestart;
            needsExplorer = _tweakCatalog.LastApplyNeedsExplorerRestart;
            UpdateOptimizationSummary();
            ReloadSnapshots();

            var restartTag = !IsDryRun && needsRestart ? "（部分項目需重開機生效）" : "";
            var summary = $"效能優化完成：已套用 {applied} 項" + (skipped > 0 ? $"（略過 {skipped} 項）" : "") + (IsDryRun ? "（模擬預覽）" : "，已自動備份快照") + restartTag;
            AppendLog(summary);
            return summary;
        });

        try { await HandlePostTweakRestartNoticeAsync(needsRestart, needsExplorer); }
        catch (Exception ex) { AppendLog($"[後續提醒異常] {ex.Message}"); }
    }

    private async void BtnRevertPerformance_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _performanceTweaks.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0) return;

        bool needsRestart = false;
        bool needsExplorer = false;

        await RunBusyAsync("正在還原效能設定為預設值...", async _ =>
        {
            var count = await _tweakCatalog.RevertTweaksAsync(selected, IsDryRun, AppendLog);
            needsRestart = _tweakCatalog.LastRevertNeedsRestart;
            needsExplorer = _tweakCatalog.LastRevertNeedsExplorerRestart;
            UpdateOptimizationSummary();

            var restartTag = !IsDryRun && needsRestart ? "（部分項目需重開機生效）" : "";
            var summary = $"已還原 {count} 項效能設定為系統預設值{restartTag}";
            AppendLog(summary);
            return summary;
        });

        try { await HandlePostTweakRestartNoticeAsync(needsRestart, needsExplorer); }
        catch (Exception ex) { AppendLog($"[後續提醒異常] {ex.Message}"); }
    }

    private async void BtnReloadDisks_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在偵測硬碟型號、SSD/HDD 類型與健康狀態...", async _ =>
        {
            await ReloadDisksInternalAsync();
            return $"已偵測 {_diskItems.Count} 個本機磁碟槽";
        });
    }

    private async void BtnOptimizeSingleDiskMain_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.DataContext is not DiskOptimizeItem disk) return;
        await RunBusyAsync($"正在對 {disk.HeaderTitle} 執行 {disk.RecommendedActionLabel}...", async _ =>
        {
            var ok = await _diskService.OptimizeDriveAsync(disk, IsDryRun, AppendLog);
            return ok
                ? $"{disk.HeaderTitle}（{disk.MediaBadge}）已完成 {disk.RecommendedActionLabel}"
                : $"{disk.HeaderTitle} 最佳化未完成（請確認已使用系統管理員權限）";
        });
    }

    private async void BtnOptimizeAllDisks_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _diskItems.Count == 0) return;
        await RunBusyAsync("正在對所有本機磁碟執行智慧最佳化...", async _ =>
        {
            int okCount = 0;
            var snapshot = _diskItems.ToList();
            foreach (var d in snapshot)
            {
                if (await _diskService.OptimizeDriveAsync(d, IsDryRun, AppendLog))
                    okCount++;
            }
            return $"磁碟智慧最佳化完成：成功處理 {okCount} / {snapshot.Count} 個磁碟槽";
        });
    }

    private void BtnReloadStartup_Click(object sender, RoutedEventArgs e)
    {
        ReloadStartupItems();
        SetStatusOnly($"已重新載入 {_startupApps.Count} 個開機啟動項目");
    }

    private void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.DataContext is not StartupAppItem item) return;
        var targetState = !item.IsEnabled;
        _ = _startupService.SetStartupEnabled(item, targetState, IsDryRun, AppendLog);
        // 永遠透過 BindingExpression 重新同步 OneWay 綁定，避免覆寫本地值破壞後續綁定
        BindingOperations.GetBindingExpression(cb, ToggleButton.IsCheckedProperty)?.UpdateTarget();
    }

    // ==================== 隱私與預載 App ====================
    private void BtnSelectSafePrivacy_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _privacyTweaks)
            t.IsSelected = t.Risk == RiskLevel.Safe;
        SetStatusOnly("已切換為僅勾選「安全」等級隱私項目");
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

        bool needsRestart = false;
        bool needsExplorer = false;

        await RunBusyAsync("正在套用隱私與去廣告微調...", async _ =>
        {
            var (applied, skipped) = await _tweakCatalog.ApplyTweaksAsync(selected, _backupService, "隱私與去廣告微調快照", IsDryRun, AppendLog);
            needsRestart = _tweakCatalog.LastApplyNeedsRestart;
            needsExplorer = _tweakCatalog.LastApplyNeedsExplorerRestart;
            UpdateOptimizationSummary();
            ReloadSnapshots();

            var restartTag = !IsDryRun && needsRestart ? "（部分項目需重開機生效）" : "";
            var summary = $"隱私優化完成：已套用 {applied} 項" + (skipped > 0 ? $"（略過 {skipped} 項）" : "") + (IsDryRun ? "（模擬預覽）" : "，已自動備份快照") + restartTag;
            AppendLog(summary);
            return summary;
        });

        try { await HandlePostTweakRestartNoticeAsync(needsRestart, needsExplorer); }
        catch (Exception ex) { AppendLog($"[後續提醒異常] {ex.Message}"); }
    }

    private async void BtnRevertPrivacy_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _privacyTweaks.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0) return;

        bool needsRestart = false;
        bool needsExplorer = false;

        await RunBusyAsync("正在還原隱私設定為系統預設值...", async _ =>
        {
            var count = await _tweakCatalog.RevertTweaksAsync(selected, IsDryRun, AppendLog);
            needsRestart = _tweakCatalog.LastRevertNeedsRestart;
            needsExplorer = _tweakCatalog.LastRevertNeedsExplorerRestart;
            UpdateOptimizationSummary();

            var restartTag = !IsDryRun && needsRestart ? "（部分項目需重開機生效）" : "";
            var summary = $"已還原 {count} 項隱私設定為系統預設值{restartTag}";
            AppendLog(summary);
            return summary;
        });

        try { await HandlePostTweakRestartNoticeAsync(needsRestart, needsExplorer); }
        catch (Exception ex) { AppendLog($"[後續提醒異常] {ex.Message}"); }
    }

    private async void BtnScanBloat_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在掃描本機已安裝的預載 UWP App...", async _ =>
        {
            await _debloatService.ScanInstalledAsync(_bloatApps.ToList(), AppendLog);
            BloatScanHintCard.Visibility = Visibility.Collapsed;
            var installed = _bloatApps.Count(a => a.IsInstalled == true);
            return $"預載 App 掃描完成：偵測到 {installed} 個可選移除項目";
        });
    }

    private async void BtnRemoveBloat_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var targets = _bloatApps.Where(a => a.IsSelected && a.IsInstalled == true).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show("請先點擊「掃描已安裝」並勾選要移除的預載應用。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"確定要{(IsDryRun ? "模擬" : "")}移除已勾選的 {targets.Count} 個內建應用程式嗎？\n（日後隨時可於 Microsoft Store 重新安裝）",
            "確認移除預載 App",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes || _isBusy) return;

        await RunBusyAsync("正在移除勾選的預載 App...", async _ =>
        {
            var count = await _debloatService.RemoveSelectedAsync(targets, IsDryRun, AppendLog);
            return $"預載 App 清理完成：共處理 {count} 個項目";
        });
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
        _wingetCts = CancellationTokenSource.CreateLinkedTokenSource(_appCts.Token);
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
                TxtEmptyUpdates.Text = "本機尚未安裝或未啟用 winget（Microsoft 應用程式安裝程式），請至 Microsoft Store 安裝「應用程式安裝程式」後再試。";
                summary = "本機尚未安裝 winget（應用程式安裝程式）";
            }
            else if (_wingetApps.Count == 0)
            {
                TxtUpdatesSubtitle.Text = "所有軟體皆已是最新版本";
                TxtEmptyUpdates.Text = "掃描完成：本機可透過 winget 管理的應用程式目前皆已是最新版本！";
                summary = "軟體版本掃描完成：所有軟體皆已為最新";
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
        catch (Exception ex)
        {
            AppendLog($"[winget 掃描失敗] {ex.Message}");
            summary = $"軟體掃描失敗：{ex.Message}";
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
        _wingetCts = CancellationTokenSource.CreateLinkedTokenSource(_appCts.Token);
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
        catch (Exception ex)
        {
            AppendLog($"[winget 更新失敗] {ex.Message}");
            summary = $"軟體更新失敗：{ex.Message}";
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
        SetStatusOnly("已重新偵測作用中網路介面卡");
    }

    private async void BtnDnsPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not string preset) return;
        try { await ApplyDnsPresetByKeyAsync(preset); }
        catch (Exception ex) { AppendLog($"[DNS 套用失敗] {ex.Message}"); }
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

        await RunBusyAsync($"正在套用 {config.Name}...", async _ =>
        {
            var ok = await _networkService.SetDnsPresetAsync(adapter, config.Name, config.Primary, config.Secondary, IsDryRun, AppendLog);
            ReloadAdapters();
            return ok
                ? $"DNS 已更新：{adapter.Name} → {config.Name}" + (IsDryRun ? "（模擬預覽）" : "")
                : "DNS 變更未完成（需系統管理員權限，原因見詳細內容）";
        });
    }

    private async void BtnRestoreDns_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (CmbAdapters.SelectedItem is not NetworkAdapterItem adapter)
        {
            MessageBox.Show("請先選擇一張已連線的網路介面卡。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var backup = _networkService.GetDnsBackup(adapter);
        if (backup is null)
        {
            MessageBox.Show(
                $"「{adapter.Name}」沒有可還原的 DNS 備份。\n\nWinPulse 會在變更 DNS 前自動備份原本的設定。",
                "還原原本 DNS", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"要把「{adapter.Name}」的 DNS 還原為 {backup.CapturedAt:yyyy-MM-dd HH:mm} 備份的設定嗎？\n\n{backup.Original.Describe()}",
            "還原原本 DNS", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        await RunBusyAsync("正在還原原本的 DNS...", async _ =>
        {
            var ok = await _networkService.RestoreOriginalDnsAsync(adapter, IsDryRun, AppendLog);
            ReloadAdapters();
            return ok
                ? $"DNS 已還原：{adapter.Name}" + (IsDryRun ? "（模擬預覽）" : "")
                : "DNS 還原未完成（需系統管理員權限，原因見詳細內容）";
        });
    }

    private async void BtnPingTest_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在對 4 個節點進行延遲與掉封包診斷（約 2 秒）...", async _ =>
        {
            var report = await _networkService.RunLatencyDiagnosticAsync(AppendLog);
            ListPingNodes.ItemsSource = report.Nodes;

            TxtPingOverallGrade.Text = report.OverallGrade;
            PingOverallPill.Background = GetFrozenBrush(report.OverallColor, BrushSkyBorder);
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
            return report.ShortSummary;
        });
    }

    private async void BtnPingApplyBestDns_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || string.IsNullOrWhiteSpace(_recommendedDnsPresetKey)) return;
        try { await ApplyDnsPresetByKeyAsync(_recommendedDnsPresetKey); }
        catch (Exception ex) { AppendLog($"[套用建議 DNS 失敗] {ex.Message}"); }
    }

    private async void BtnPingRestoreDhcp_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        try { await ApplyDnsPresetByKeyAsync("dhcp"); }
        catch (Exception ex) { AppendLog($"[恢復 DHCP 失敗] {ex.Message}"); }
    }

    private async void BtnFlushDns_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在清除 DNS 快取...", async _ =>
        {
            await _networkService.FlushDnsAsync(IsDryRun, AppendLog);
            return "DNS 解析快取已清除";
        });
    }

    private async void BtnResetNetwork_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var confirm = MessageBox.Show(
            $"確定要{(IsDryRun ? "模擬" : "")}重設 Winsock 與 TCP/IP 嗎？\n\n手動設定的固定 IP、閘道與 DNS 會被清除，且無法由 WinPulse 還原；若有使用固定 IP，請先記下設定。",
            "確認重設網路堆疊",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes || _isBusy) return;

        await RunBusyAsync("正在重設網路堆疊...", async _ =>
        {
            await _networkService.ResetNetworkStackAsync(IsDryRun, AppendLog);
            return "Winsock / TCP-IP 重設作業結束";
        });
    }

    private async void BtnRunSfc_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在執行 SFC 系統檔案修復...", async _ =>
        {
            await _networkService.RunSfcScanAsync(IsDryRun, AppendLog, (pct, _) =>
                ReportProgress(pct, "SFC 系統檔案掃描進行中"));
            return "SFC 系統檔案掃描結束";
        });
    }

    private async void BtnRunDism_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在執行 DISM 系統映像修復...", async _ =>
        {
            await _networkService.RunDismRepairAsync(IsDryRun, AppendLog, (pct, _) =>
                ReportProgress(pct, "DISM 系統映像修復進行中"));
            return "DISM 系統映像修復結束";
        });
    }

    private async void BtnRestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在重新啟動檔案總管...", async _ =>
        {
            await _networkService.RestartExplorerAsync(IsDryRun, AppendLog);
            return "檔案總管已重新啟動";
        });
    }

    // ==================== 備份與還原中心 ====================
    private async void BtnCreateRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在建立 Windows 系統還原點...", async _ =>
        {
            var ok = await _backupService.CreateSystemRestorePointAsync("WinPulse 手動系統還原點", IsDryRun, AppendLog);
            return ok ? "Windows 系統還原點已建立" : "系統還原點未建立（請點右側「詳細內容」檢視原因）";
        });
    }

    private void BtnOpenWinRestore_Click(object sender, RoutedEventArgs e) => _backupService.OpenWindowsSystemRestore();

    private void BtnOpenBackupFolder_Click(object sender, RoutedEventArgs e) => _backupService.OpenBackupFolder();

    private async void BtnRestoreSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.DataContext is not BackupSnapshot snap) return;
        try { await RestoreSnapshotWithConfirmAsync(snap); }
        catch (Exception ex) { AppendLog($"[還原快照失敗] {ex.Message}"); }
    }

    private async Task RestoreSnapshotWithConfirmAsync(BackupSnapshot snap)
    {
        var confirm = MessageBox.Show(
            $"確定要{(IsDryRun ? "模擬" : "")}還原快照「{snap.Description}」嗎？\n\n建立時間：{snap.CreatedAtFormatted}\n包含紀錄：{snap.SummaryText}",
            "確認還原快照",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes || _isBusy) return;

        await RunBusyAsync("正在還原登錄檔備份快照...", async _ =>
        {
            var (restored, failed) = await _backupService.RestoreSnapshotAsync(snap, IsDryRun, AppendLog);
            _tweakCatalog.RefreshStatus(_privacyTweaks);
            _tweakCatalog.RefreshStatus(_performanceTweaks);
            UpdateOptimizationSummary();
            return $"快照「{snap.Description}」還原完成：已恢復 {restored} 項設定" + (failed > 0 ? $"（略過 {failed} 項）" : "");
        });
    }
}
