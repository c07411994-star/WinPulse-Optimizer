using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WinPulseOptimizer.Services;

namespace WinPulseOptimizer;

public partial class MiniMonitorWindow : Window
{
    private const double EstimatedWidth = 220;
    private const string BoostIconGlyph = "\uE950";

    private static readonly SolidColorBrush BrushCpuOk = FreezeBrush("#38BDF8");
    private static readonly SolidColorBrush BrushRamOk = FreezeBrush("#34D399");
    private static readonly SolidColorBrush BrushWarn = FreezeBrush("#F59E0B");
    private static readonly SolidColorBrush BrushHigh = FreezeBrush("#EF4444");
    private static readonly FontFamily TextFont = new("Microsoft JhengHei UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Func<Task<double>> _onQuickBoost;
    private readonly Action _onRestoreMain;
    private readonly Action _onHidden;
    private readonly Action<double, double>? _onPositionSaved;
    private bool _allowClose;

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public MiniMonitorWindow(
        Func<Task<double>> onQuickBoost,
        Action onRestoreMain,
        Action onHidden,
        double? savedLeft = null,
        double? savedTop = null,
        Action<double, double>? onPositionSaved = null)
    {
        InitializeComponent();
        _onQuickBoost = onQuickBoost;
        _onRestoreMain = onRestoreMain;
        _onHidden = onHidden;
        _onPositionSaved = onPositionSaved;

        Closing += MiniMonitorWindow_Closing;

        var area = SystemParameters.WorkArea;
        double estW = double.IsNaN(Width) ? EstimatedWidth : Width;
        double defaultLeft = area.Right - estW - 20;
        double defaultTop = area.Top + 20;

        double targetLeft = savedLeft ?? defaultLeft;
        double targetTop = savedTop ?? defaultTop;

        // 多螢幕防呆：若原本座標已超出目前虛擬桌面範圍，自動歸回主螢幕右上角
        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        if (targetLeft < vLeft || targetLeft + estW > vRight || targetTop < vTop || targetTop + Height > vBottom)
        {
            targetLeft = defaultLeft;
            targetTop = defaultTop;
        }

        Left = targetLeft;
        Top = targetTop;
    }

    private void MiniMonitorWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            _onHidden();
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    public void UpdateTelemetry(LiveTelemetrySnapshot snap)
    {
        TxtMiniCpu.Text = $"{snap.CpuUsagePercent}%";
        TxtMiniCpu.Foreground = PickBrush(snap.CpuUsagePercent, BrushCpuOk);

        TxtMiniRam.Text = $"{snap.RamUsagePercent}%";
        TxtMiniRam.Foreground = PickBrush(snap.RamUsagePercent, BrushRamOk);
    }

    private static SolidColorBrush PickBrush(int pct, SolidColorBrush okBrush)
    {
        if (pct >= 88) return BrushHigh;
        if (pct >= 75) return BrushWarn;
        return okBrush;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;

        double prevLeft = Left;
        double prevTop = Top;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 滑鼠按鍵在呼叫 DragMove 前已放開，安全忽略
            return;
        }

        if (Math.Abs(Left - prevLeft) > 0.5 || Math.Abs(Top - prevTop) > 0.5)
            _onPositionSaved?.Invoke(Left, Top);
    }

    private void BtnOpenMain_Click(object sender, RoutedEventArgs e) => _onRestoreMain();

    private async void BtnMiniBoost_Click(object sender, RoutedEventArgs e)
    {
        BtnMiniBoost.IsEnabled = false;
        TxtMiniBoostLabel.FontFamily = TextFont;
        TxtMiniBoostLabel.FontSize = 10;
        TxtMiniBoostLabel.Text = "...";
        try
        {
            double freedMb = await _onQuickBoost();
            if (_allowClose) return;
            TxtMiniBoostLabel.Text = freedMb > 0 ? $"+{freedMb:0}M" : "OK";
            await Task.Delay(2200);
        }
        catch
        {
            if (!_allowClose)
            {
                TxtMiniBoostLabel.Text = "!";
                await Task.Delay(1200);
            }
        }
        finally
        {
            if (!_allowClose)
            {
                TxtMiniBoostLabel.FontFamily = IconFont;
                TxtMiniBoostLabel.FontSize = 10.5;
                TxtMiniBoostLabel.Text = BoostIconGlyph;
                BtnMiniBoost.IsEnabled = true;
            }
        }
    }

    private void BtnHide_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onHidden();
    }
}
