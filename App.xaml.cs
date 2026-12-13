using System.Windows;

namespace WinPulseOptimizer;

public partial class App : Application
{
    private const string MutexName = @"Local\WinPulseOptimizer_SingleInstance_Mutex_v2";
    private const string WakeEventName = @"Local\WinPulseOptimizer_WakeUp_Event_v2";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _wakeEvent;
    private ManualResetEventSlim? _stopListenerEvent;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isElevatedRestart = e.Args.Any(a => a.Equals("--elevated", StringComparison.OrdinalIgnoreCase));
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        _instanceMutex = new Mutex(false, MutexName);
        bool acquired = false;
        try
        {
            // 若為 UAC 提權重啟，最多等待 3 秒讓原本非管理員行程完成關閉釋放鎖
            acquired = _instanceMutex.WaitOne(isElevatedRestart ? TimeSpan.FromSeconds(3) : TimeSpan.Zero, false);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }

        if (!acquired)
        {
            // 喚醒已常駐在系統匣或背景中的現有視窗，防止雙開
            try
            {
                if (EventWaitHandle.TryOpenExisting(WakeEventName, out var existingWake))
                {
                    existingWake.Set();
                    existingWake.Dispose();
                }
            }
            catch { /* ignore */ }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        _ownsMutex = true;
        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        _stopListenerEvent = new ManualResetEventSlim(false);

        var mainWindow = new MainWindow(startMinimized);
        MainWindow = mainWindow;

        var wakeThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _wakeEvent, _stopListenerEvent.WaitHandle };
            while (true)
            {
                int signaled = WaitHandle.WaitAny(handles);
                if (signaled == 1) break; // stop
                mainWindow.RestoreFromTray();
            }
        })
        {
            IsBackground = true,
            Name = "WinPulseWakeListener"
        };
        wakeThread.Start();

        if (!startMinimized)
        {
            mainWindow.Show();
        }
    }

    public void ReleaseSingleInstanceForRelaunch()
    {
        _stopListenerEvent?.Set();
        if (_ownsMutex && _instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { /* ignore */ }
            _ownsMutex = false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stopListenerEvent?.Set();
        _wakeEvent?.Dispose();
        _stopListenerEvent?.Dispose();
        if (_ownsMutex && _instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { /* ignore */ }
            _ownsMutex = false;
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
