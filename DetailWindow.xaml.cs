using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinPulseOptimizer.Models;
using WinPulseOptimizer.Services;

namespace WinPulseOptimizer;

public partial class DetailWindow : Window
{
    private static readonly SolidColorBrush BannerSuccessBg = FreezeBrush("#122721");
    private static readonly SolidColorBrush BannerSuccessBorder = FreezeBrush("#10B981");
    private static readonly SolidColorBrush BannerSuccessFg = FreezeBrush("#6EE7B7");
    private static readonly SolidColorBrush BannerWarnBg = FreezeBrush("#291E0F");
    private static readonly SolidColorBrush BannerWarnBorder = FreezeBrush("#F59E0B");
    private static readonly SolidColorBrush BannerWarnFg = FreezeBrush("#FDE68A");

    private readonly MemoryOptimizeService _memoryService = new();
    private readonly DiskOptimizeService _diskService = new();
    private Func<Task>? _refreshAsync;
    private bool _isRefreshing;
    private bool _dryRun;
    private Action<string>? _logCallback;

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public DetailWindow()
    {
        InitializeComponent();
        WindowChromeHelper.EnableDarkTitleBar(this);
    }

    private void ShowBanner(string message, bool isWarning = false)
    {
        TxtBannerFeedback.Text = message;
        BannerFeedback.Background = isWarning ? BannerWarnBg : BannerSuccessBg;
        BannerFeedback.BorderBrush = isWarning ? BannerWarnBorder : BannerSuccessBorder;
        TxtBannerFeedback.Foreground = isWarning ? BannerWarnFg : BannerSuccessFg;
        BannerFeedback.Visibility = Visibility.Visible;
    }

    private void SetLoading(bool loading, string? message = null)
    {
        if (!string.IsNullOrWhiteSpace(message))
            TxtLoadingMessage.Text = message;
        LoadingCard.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunRefreshSafeAsync()
    {
        if (_refreshAsync is null || _isRefreshing) return;
        _isRefreshing = true;
        BtnRefresh.IsEnabled = false;
        try
        {
            await _refreshAsync();
        }
        catch (Exception ex)
        {
            _logCallback?.Invoke($"[詳細視窗] 重新整理失敗：{ex.Message}");
            ShowBanner($"讀取詳細資訊時發生錯誤：{ex.Message}", isWarning: true);
        }
        finally
        {
            _isRefreshing = false;
            BtnRefresh.IsEnabled = true;
        }
    }

    public static void ShowOsDetail(Window owner, string activePowerPlan)
    {
        var win = new DetailWindow { Owner = owner };
        win.Title = "作業系統與硬體規格";
        win.TxtHeaderTitle.Text = "作業系統與硬體規格";
        win.HeaderTipBadge.ToolTip = "即時讀取本機 Windows 版本、組建編號、處理器、主機板、BIOS 與開機運作時間。";
        win.SetLoading(true, "正在讀取作業系統與硬體規格...");

        List<KeyValueDetail> details = [];

        async Task LoadOsAsync()
        {
            win.SetLoading(true, "正在讀取作業系統與硬體規格...");
            win.PanelOs.Visibility = Visibility.Collapsed;
            try
            {
                details = await Task.Run(() => SystemDetailService.GetOsAndHardwareDetails(activePowerPlan));
                win.ListOsDetails.ItemsSource = details;
                win.EmptyOsCard.Visibility = details.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                win.PanelOs.Visibility = Visibility.Visible;
            }
            finally
            {
                win.SetLoading(false);
            }
        }

        win._refreshAsync = LoadOsAsync;
        win.Loaded += async (_, _) => await win.RunRefreshSafeAsync();

        win.AddFooterButton("複製完整規格", "PrimaryButton", () =>
        {
            if (details.Count == 0)
            {
                win.ShowBanner("系統規格尚在讀取中，請稍候再複製。", isWarning: true);
                return;
            }

            var sb = new StringBuilder();
            foreach (var d in details) sb.AppendLine($"{d.Label}: {d.Value}");
            try
            {
                Clipboard.SetText(sb.ToString());
                win.ShowBanner("已將系統與硬體規格複製到剪貼簿。");
            }
            catch (COMException)
            {
                win.ShowBanner("無法存取剪貼簿（可能正被其他程式佔用），請稍後再試。", isWarning: true);
            }
            catch (Exception ex)
            {
                win.ShowBanner($"複製失敗：{ex.Message}", isWarning: true);
            }
        });
        win.AddFooterButton("Windows 關於設定", "SecondaryButton", () => LaunchShell("ms-settings:about"));
        win.AddFooterButton("系統資訊 (msinfo32)", "SecondaryButton", () => LaunchShell("msinfo32.exe"));

        win.ShowDialog();
    }

    public static void ShowRamDetail(Window owner, bool dryRun, Action<string>? logCallback)
    {
        var win = new DetailWindow { Owner = owner, _dryRun = dryRun, _logCallback = logCallback };
        win.Title = "記憶體監控與佔用排行";
        win.TxtHeaderTitle.Text = "記憶體監控與佔用排行";
        win.HeaderTipBadge.ToolTip = "檢視即時記憶體分配、安全釋放背景閒置工作集，或針對異常高耗能程式快速結束工作。";
        win.BtnRefresh.Visibility = Visibility.Visible;
        win.SetLoading(true, "正在分析即時記憶體佔用排行...");

        async Task LoadRamAsync()
        {
            bool firstLoad = win.PanelRam.Visibility != Visibility.Visible;
            if (firstLoad)
                win.SetLoading(true, "正在分析即時記憶體佔用排行...");
            try
            {
                var report = await Task.Run(SystemDetailService.GetRamDetailReport);
                win.TxtRamUsedDetail.Text = $"{report.UsedPhysGb:0.0} / {report.TotalPhysGb:0.0} GB ({report.UsagePercent}%)";
                win.BarRamDetail.Value = report.UsagePercent;
                win.TxtRamAvailDetail.Text = $"{report.AvailPhysGb:0.0} GB";
                win.TxtRamCommitDetail.Text = $"{report.UsedCommitGb:0.0} / {report.TotalCommitGb:0.0} GB";
                win.ListRamProcesses.ItemsSource = report.TopProcesses;
                win.EmptyRamCard.Visibility = report.TopProcesses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                win.PanelRam.Visibility = Visibility.Visible;
            }
            finally
            {
                win.SetLoading(false);
            }
        }

        win._refreshAsync = LoadRamAsync;
        win.Loaded += async (_, _) => await win.RunRefreshSafeAsync();

        win.AddFooterButton("一鍵釋放閒置記憶體", "EmeraldButton", async () =>
        {
            var (trimmed, freedMb) = await win._memoryService.OptimizeMemoryAsync(win._dryRun, win._logCallback);
            await win.RunRefreshSafeAsync();
            win.ShowBanner(win._dryRun
                ? "模擬預覽完成：實際執行將安全整理背景程序工作集以釋放閒置記憶體。"
                : $"記憶體整理完成：共整理 {trimmed} 個程序，即時釋放約 {freedMb:0.0} MB 可用記憶體。");
        });
        win.AddFooterButton("工作管理員", "SecondaryButton", () => LaunchShell("taskmgr.exe"));
        win.AddFooterButton("資源監視器", "SecondaryButton", () => LaunchShell("resmon.exe"));

        win.ShowDialog();
    }

    public static void ShowDiskDetail(Window owner, bool dryRun, Action<string>? logCallback, Action jumpToCleanup, Action jumpToLargeFiles)
    {
        var win = new DetailWindow { Owner = owner, _dryRun = dryRun, _logCallback = logCallback };
        win.Title = "磁碟健康狀態與智慧最佳化";
        win.TxtHeaderTitle.Text = "磁碟健康與智慧最佳化";
        win.HeaderTipBadge.ToolTip = "自動區分 SSD 與 HDD：SSD 僅執行安全 TRIM 維護壽命與讀寫速度，傳統機械硬碟才執行磁碟重組。";
        win.BtnRefresh.Visibility = Visibility.Visible;
        win.SetLoading(true, "正在偵測本機磁碟型號、SSD/HDD 類型與健康狀態...");

        async Task LoadDrivesAsync()
        {
            bool firstLoad = win.PanelDisk.Visibility != Visibility.Visible;
            if (firstLoad)
                win.SetLoading(true, "正在偵測本機磁碟型號、SSD/HDD 類型與健康狀態...");
            try
            {
                var drives = await win._diskService.LoadDisksAsync(win._logCallback);
                win.ListDrives.ItemsSource = drives;
                win.EmptyDiskCard.Visibility = drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                var alerts = drives
                    .Where(d => d.HealthStatus.Equals("Warning", StringComparison.OrdinalIgnoreCase) ||
                                d.HealthStatus.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (alerts.Count > 0)
                {
                    var names = string.Join("、", alerts.Select(a => $"{a.HeaderTitle} ({a.ModelName})"));
                    win.TxtDiskWarning.Text = $"⚠ 偵測到硬碟健康異常警示：{names}。建議儘早備份該磁碟中的重要資料並使用 CrystalDiskInfo 檢查 SMART 狀態。";
                    win.DiskWarningBanner.Visibility = Visibility.Visible;
                }
                else
                {
                    win.DiskWarningBanner.Visibility = Visibility.Collapsed;
                }

                win.PanelDisk.Visibility = Visibility.Visible;
            }
            finally
            {
                win.SetLoading(false);
            }
        }

        win._refreshAsync = LoadDrivesAsync;
        win.Loaded += async (_, _) => await win.RunRefreshSafeAsync();

        win.AddFooterButton("掃描大檔案空間", "PrimaryButton", () => { win.Close(); jumpToLargeFiles(); });
        win.AddFooterButton("空間清理", "SecondaryButton", () => { win.Close(); jumpToCleanup(); });
        win.AddFooterButton("Windows 儲存設定", "SecondaryButton", () => LaunchShell("ms-settings:storagesense"));

        win.ShowDialog();
    }

    public static void ShowOptimizationDetail(
        Window owner,
        IEnumerable<SystemTweak> safeTweaks,
        IEnumerable<CleanupItem> cleanupItems,
        Action jumpToPrivacy,
        Action jumpToPerformance,
        Action jumpToCleanup)
    {
        var win = new DetailWindow { Owner = owner };
        var safeList = safeTweaks.ToList();
        var cleanList = cleanupItems.ToList();
        var appliedCount = safeList.Count(t => t.IsCurrentlyApplied);
        var pct = safeList.Count > 0 ? (int)Math.Round(appliedCount * 100.0 / safeList.Count) : 0;
        var totalClean = CleanupItem.FormatBytes(cleanList.Sum(c => c.SizeBytes));
        var totalFiles = cleanList.Sum(c => c.FileCount);

        win.Title = "優化進度與可清理明細";
        win.TxtHeaderTitle.Text = "優化進度與可清理明細";
        win.HeaderTipBadge.ToolTip = "檢視一鍵安全優化涵蓋的各項系統設定目前狀態，以及各暫存目錄可釋放空間分布；將滑鼠移至項目旁的 ? 可查看說明。";
        win.PanelOpt.Visibility = Visibility.Visible;

        win.TxtOptPctBadge.Text = $"{pct}%";
        win.TxtOptCountDetail.Text = $"{appliedCount} / {safeList.Count} 項已啟用";
        win.BarOptProgress.Value = pct;
        win.TxtCleanTotalDetail.Text = totalClean;
        win.TxtCleanFilesDetail.Text = $"共偵測 {totalFiles:N0} 個可安全清理檔案";
        win.SubOptTweaks.Content = $"安全優化項目 ({appliedCount}/{safeList.Count})";
        win.SubOptCleanup.Content = $"可清理暫存 ({totalClean})";

        win.ListSafeTweaks.ItemsSource = safeList;
        win.ListCleanSummary.ItemsSource = cleanList;

        win.AddFooterButton("前往空間清理", "PrimaryButton", () => { win.Close(); jumpToCleanup(); });
        win.AddFooterButton("前往隱私保護", "SecondaryButton", () => { win.Close(); jumpToPrivacy(); });
        win.AddFooterButton("前往效能磁碟", "SecondaryButton", () => { win.Close(); jumpToPerformance(); });

        win.ShowDialog();
    }

    private void OptDetailSub_Checked(object sender, RoutedEventArgs e)
    {
        if (ListSafeTweaks is null) return;
        ListSafeTweaks.Visibility = SubOptTweaks.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ListCleanSummary.Visibility = SubOptCleanup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnKillProcess_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not ProcessMemoryInfo proc) return;
        var confirm = MessageBox.Show(
            $"確定要結束「{proc.Name}」嗎？\n（未儲存的工作資料可能會遺失）",
            "確認結束工作",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        btn.IsEnabled = false;
        try
        {
            var (_, msg) = await Task.Run(() => MemoryOptimizeService.KillProcessesByBaseName(proc.BaseName));
            _logCallback?.Invoke(msg);
            ShowBanner(msg);
            await RunRefreshSafeAsync();
        }
        catch (Exception ex)
        {
            _logCallback?.Invoke($"[結束工作] 失敗：{ex.Message}");
            ShowBanner($"結束工作失敗：{ex.Message}", isWarning: true);
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private async void BtnOptimizeSingleDisk_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not DiskOptimizeItem disk) return;
        btn.IsEnabled = false;
        try
        {
            var ok = await _diskService.OptimizeDriveAsync(disk, _dryRun, _logCallback);
            ShowBanner(
                ok
                    ? $"{disk.HeaderTitle}（{disk.MediaBadge}）已完成 {disk.RecommendedActionLabel}。"
                    : $"{disk.HeaderTitle} 最佳化未完成，請確認是否已使用系統管理員權限。",
                isWarning: !ok);
        }
        catch (Exception ex)
        {
            _logCallback?.Invoke($"[磁碟最佳化] 發生錯誤：{ex.Message}");
            ShowBanner($"最佳化發生錯誤：{ex.Message}", isWarning: true);
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private void AddFooterButton(string content, string styleKey, Action onClick)
    {
        var btn = new Button
        {
            Content = content,
            Style = (Style)Application.Current.Resources[styleKey],
            Margin = new Thickness(0, 0, 8, 4),
            Padding = new Thickness(14, 8, 14, 8)
        };
        btn.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex)
            {
                _logCallback?.Invoke($"[詳細視窗] 操作失敗：{ex.Message}");
                ShowBanner($"操作失敗：{ex.Message}", isWarning: true);
            }
        };
        FooterActionsPanel.Children.Add(btn);
    }

    private void AddFooterButton(string content, string styleKey, Func<Task> onClickAsync)
    {
        var btn = new Button
        {
            Content = content,
            Style = (Style)Application.Current.Resources[styleKey],
            Margin = new Thickness(0, 0, 8, 4),
            Padding = new Thickness(14, 8, 14, 8)
        };
        btn.Click += async (_, _) =>
        {
            btn.IsEnabled = false;
            try
            {
                await onClickAsync();
            }
            catch (Exception ex)
            {
                _logCallback?.Invoke($"[詳細視窗] 非同步操作失敗：{ex.Message}");
                ShowBanner($"操作失敗：{ex.Message}", isWarning: true);
            }
            finally
            {
                btn.IsEnabled = true;
            }
        };
        FooterActionsPanel.Children.Add(btn);
    }

    private static void LaunchShell(string target)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        await RunRefreshSafeAsync();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
