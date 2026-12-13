using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WinPulseOptimizer.Services;

namespace WinPulseOptimizer;

public partial class MiniMonitorWindow : Window
{
    private readonly Func<Task<double>> _onQuickBoost;
    private readonly Action _onRestoreMain;
    private readonly Action _onHidden;
    private readonly Action<double, double>? _onPositionSaved;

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

        var area = SystemParameters.WorkArea;
        double defaultLeft = area.Right - Width - 20;
        double defaultTop = area.Top + 20;

        double targetLeft = savedLeft ?? defaultLeft;
        double targetTop = savedTop ?? defaultTop;

        // 多螢幕防呆：若原本座標已超出目前虛擬桌面範圍，自動歸回主螢幕右上角
        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        if (targetLeft < vLeft || targetLeft + Width > vRight || targetTop < vTop || targetTop + Height > vBottom)
        {
            targetLeft = defaultLeft;
            targetTop = defaultTop;
        }

        Left = targetLeft;
        Top = targetTop;
    }

    public void UpdateTelemetry(LiveTelemetrySnapshot snap)
    {
        TxtMiniCpu.Text = $"{snap.CpuUsagePercent}%";
        TxtMiniCpu.Foreground = PickBrush(snap.CpuUsagePercent, "#38BDF8", "#F59E0B", "#EF4444");

        TxtMiniRam.Text = $"{snap.RamUsagePercent}%";
        TxtMiniRam.Foreground = PickBrush(snap.RamUsagePercent, "#34D399", "#F59E0B", "#EF4444");
    }

    private static SolidColorBrush PickBrush(int pct, string okHex, string warnHex, string highHex)
    {
        string hex = pct >= 88 ? highHex : (pct >= 75 ? warnHex : okHex);
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            _onPositionSaved?.Invoke(Left, Top);
        }
    }

    private void BtnOpenMain_Click(object sender, RoutedEventArgs e) => _onRestoreMain();

    private async void BtnMiniBoost_Click(object sender, RoutedEventArgs e)
    {
        BtnMiniBoost.IsEnabled = false;
        TxtMiniBoostLabel.FontFamily = new FontFamily("Microsoft JhengHei UI");
        TxtMiniBoostLabel.FontSize = 10;
        TxtMiniBoostLabel.Text = "...";
        try
        {
            double freedMb = await _onQuickBoost();
            TxtMiniBoostLabel.Text = freedMb > 0 ? $"+{freedMb:0}M" : "OK";
            await Task.Delay(2200);
        }
        finally
        {
            TxtMiniBoostLabel.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            TxtMiniBoostLabel.FontSize = 10.5;
            TxtMiniBoostLabel.Text = "\uE945";
            BtnMiniBoost.IsEnabled = true;
        }
    }

    private void BtnHide_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onHidden();
    }
}
