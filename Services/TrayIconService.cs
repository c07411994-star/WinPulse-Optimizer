using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace WinPulseOptimizer.Services;

public sealed class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static TrayIconService? _activeInstance;

    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _contextMenu;
    private readonly Font _boldFont;
    private readonly Icon _customIcon;
    private int _boostInFlight;
    private bool _disposed;

    public TrayIconService(
        Action onRestoreMain,
        Action onToggleMiniMonitor,
        Func<Task<double>> onQuickTrimMemory,
        Action onExitApp)
    {
        _customIcon = CreateBrandIcon();

        _contextMenu = new WinForms.ContextMenuStrip();
        var itemOpen = new WinForms.ToolStripMenuItem("開啟 WinPulse 主視窗");
        _boldFont = new Font(itemOpen.Font, FontStyle.Bold);
        itemOpen.Font = _boldFont;
        itemOpen.Click += (_, _) => onRestoreMain();

        var itemMini = new WinForms.ToolStripMenuItem("切換懸浮效能監控條");
        itemMini.Click += (_, _) => onToggleMiniMonitor();

        var itemBoost = new WinForms.ToolStripMenuItem("立即釋放閒置記憶體");
        itemBoost.Click += async (_, _) =>
        {
            if (Interlocked.CompareExchange(ref _boostInFlight, 1, 0) != 0)
                return;
            try
            {
                double freedMb = await onQuickTrimMemory();
                ShowBalloon("WinPulse 記憶體釋放", freedMb > 0
                    ? $"已安全整理背景工作集，即時釋放約 {freedMb:0.0} MB 記憶體。"
                    : "已完成背景工作集整理。");
            }
            catch (Exception ex)
            {
                ShowBalloon("WinPulse 記憶體釋放失敗", ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _boostInFlight, 0);
            }
        };

        var itemExit = new WinForms.ToolStripMenuItem("完全結束 WinPulse");
        itemExit.Click += (_, _) => onExitApp();

        _contextMenu.Items.Add(itemOpen);
        _contextMenu.Items.Add(itemMini);
        _contextMenu.Items.Add(itemBoost);
        _contextMenu.Items.Add(new WinForms.ToolStripSeparator());
        _contextMenu.Items.Add(itemExit);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _customIcon,
            Text = "WinPulse — 系統優化與監控",
            Visible = true,
            ContextMenuStrip = _contextMenu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                onRestoreMain();
        };

        _activeInstance = this;
    }

    internal static void DisposeActiveInstance()
    {
        try
        {
            Interlocked.Exchange(ref _activeInstance, null)?.Dispose();
        }
        catch
        {
            // ignore cleanup errors during crash/exit
        }
    }

    public void UpdateHoverText(int cpuPct, int ramPct)
    {
        if (_disposed) return;
        // NotifyIcon.Text 上限為 63 字元
        var text = $"WinPulse｜CPU {cpuPct}%・RAM {ramPct}%";
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed) return;
        _notifyIcon.BalloonTipTitle = title;
        _notifyIcon.BalloonTipText = message;
        _notifyIcon.BalloonTipIcon = WinForms.ToolTipIcon.Info;
        _notifyIcon.ShowBalloonTip(2500);
    }

    private static Icon CreateBrandIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgPath = CreateRoundedRect(new Rectangle(1, 1, 30, 30), 8);
            using var bgBrush = new LinearGradientBrush(
                new Point(0, 0),
                new Point(32, 32),
                Color.FromArgb(14, 165, 233),
                Color.FromArgb(37, 99, 235));
            g.FillPath(bgBrush, bgPath);

            // 白色心電脈衝／閃電圖騰
            using var pen = new Pen(Color.White, 2.6f)
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            PointF[] pulse =
            [
                new(6f, 17f),
                new(11f, 17f),
                new(14f, 9f),
                new(18f, 23f),
                new(21f, 15f),
                new(26f, 15f)
            ];
            g.DrawLines(pen, pulse);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.CompareExchange(ref _activeInstance, null, this);
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _boldFont.Dispose();
        _customIcon.Dispose();
    }
}
