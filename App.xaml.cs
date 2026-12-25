using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using WinPulseOptimizer.Services;

namespace WinPulseOptimizer;

public partial class App : Application
{
    private const string MutexName = @"Local\WinPulseOptimizer_SingleInstance_Mutex_v2";
    private const string WakeEventName = @"Local\WinPulseOptimizer_WakeUp_Event_v2";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _wakeEvent;
    private ManualResetEventSlim? _stopListenerEvent;
    private Thread? _wakeThread;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;

        if (e.Args.Any(a => a.Equals("--run-maintenance", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                Task.Run(() => AutoMaintenanceService.RunScheduledMaintenanceHeadlessAsync())
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception ex)
            {
                LogFatalException("HeadlessMaintenance", ex);
            }

            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => a.Equals(UpdateCheckService.ApplyUpdateArg, StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int exitCode = 1;
            try
            {
                exitCode = UpdateCheckService.RunApplyUpdateHandoff(e.Args);
            }
            catch (Exception ex)
            {
                LogFatalException("ApplyUpdateHandoff", ex);
            }

            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(a => a.Equals(LocalInstallService.UninstallArg, StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int exitCode = 1;
            try
            {
                exitCode = LocalInstallService.RunUninstaller(e.Args);
            }
            catch (Exception ex)
            {
                LogFatalException("LocalUninstaller", ex);
            }

            Shutdown(exitCode);
            return;
        }

        bool isElevatedRestart = e.Args.Any(a => a.Equals("--elevated", StringComparison.OrdinalIgnoreCase));
        bool isPostUpdateCleanup = e.Args.Any(a => a.Equals(UpdateCheckService.PostUpdateCleanupArg, StringComparison.OrdinalIgnoreCase));
        bool isInstalledLocal = e.Args.Any(a => a.Equals(LocalInstallService.InstalledLocalArg, StringComparison.OrdinalIgnoreCase));
        bool updateFailed = e.Args.Contains(UpdateCheckService.UpdateFailedArg, StringComparer.OrdinalIgnoreCase);
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        bool acquired = false;
        try
        {
            _instanceMutex = CreateSingleInstanceMutex();
            // 若為 UAC 提權、自動更新或本機落地安裝後重啟，最多等待 3 秒讓原本行程完成關閉釋放鎖
            acquired = _instanceMutex.WaitOne((isElevatedRestart || isPostUpdateCleanup || isInstalledLocal || updateFailed) ? TimeSpan.FromSeconds(3) : TimeSpan.Zero, false);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }
        catch (UnauthorizedAccessException)
        {
            // 已有以管理員權限執行的實例持有該 Mutex，視為已啟動並嘗試喚醒
            acquired = false;
        }

        if (!acquired)
        {
            SignalExistingInstanceToWake();
            _instanceMutex?.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        _ownsMutex = true;
        _wakeEvent = CreateWakeEvent();
        _stopListenerEvent = new ManualResetEventSlim(false);

        UpdateCheckService.SchedulePostUpdateCleanup();

        var mainWindow = new MainWindow(startMinimized, isPostUpdateCleanup, isInstalledLocal, updateFailed);
        MainWindow = mainWindow;

        var wakeEvent = _wakeEvent;
        var stopEvent = _stopListenerEvent;
        _wakeThread = new Thread(() =>
        {
            try
            {
                var handles = new WaitHandle[] { wakeEvent, stopEvent.WaitHandle };
                while (!stopEvent.IsSet)
                {
                    int signaled = WaitHandle.WaitAny(handles);
                    if (signaled == 1 || stopEvent.IsSet)
                        break;

                    try
                    {
                        if (!mainWindow.Dispatcher.HasShutdownStarted && !mainWindow.Dispatcher.HasShutdownFinished)
                            mainWindow.RestoreFromTray();
                    }
                    catch
                    {
                        // ignore shutdown race
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // normal exit
            }
            catch
            {
                // prevent unhandled background thread crash
            }
        })
        {
            IsBackground = true,
            Name = "WinPulseWakeListener"
        };
        _wakeThread.Start();

        if (!startMinimized)
        {
            mainWindow.Show();
        }
    }

    private static Mutex CreateSingleInstanceMutex()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var userSid = identity.User;
            if (userSid is not null)
            {
                var security = new MutexSecurity();
                security.AddAccessRule(new MutexAccessRule(userSid, MutexRights.FullControl, AccessControlType.Allow));
                return MutexAcl.Create(initiallyOwned: false, name: MutexName, createdNew: out _, mutexSecurity: security);
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch
        {
            // graceful fallback to default DACL
        }

        return new Mutex(false, MutexName);
    }

    private static EventWaitHandle CreateWakeEvent()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var userSid = identity.User;
            if (userSid is not null)
            {
                var security = new EventWaitHandleSecurity();
                security.AddAccessRule(new EventWaitHandleAccessRule(userSid, EventWaitHandleRights.FullControl, AccessControlType.Allow));
                return EventWaitHandleAcl.Create(
                    initialState: false,
                    mode: EventResetMode.AutoReset,
                    name: WakeEventName,
                    createdNew: out _,
                    eventSecurity: security);
            }
        }
        catch
        {
            // graceful fallback
        }

        return new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
    }

    private static void SignalExistingInstanceToWake()
    {
        // 喚醒已常駐在系統匣或背景中的現有視窗，防止雙開（支援非提權喚醒提權實例）
        try
        {
            if (EventWaitHandleAcl.TryOpenExisting(WakeEventName, EventWaitHandleRights.Modify, out var existingWake))
            {
                using (existingWake)
                {
                    existingWake.Set();
                }
                return;
            }
        }
        catch
        {
            // fallback below
        }

        try
        {
            if (EventWaitHandle.TryOpenExisting(WakeEventName, out var existingWake))
            {
                using (existingWake)
                {
                    existingWake.Set();
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogFatalException("DispatcherUnhandledException", e.Exception);
        TrayIconService.DisposeActiveInstance();
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogFatalException("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void OnCurrentDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogFatalException("AppDomainUnhandledException", ex);

        if (e.IsTerminating)
            TrayIconService.DisposeActiveInstance();
    }

    private static void LogFatalException(string source, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataRoot);
            var logPath = Path.Combine(AppPaths.DataRoot, "crash.log");
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            File.AppendAllText(logPath, entry);
        }
        catch
        {
            // never throw from crash logger
        }
    }

    public void ReleaseSingleInstanceForRelaunch()
    {
        _stopListenerEvent?.Set();
        try { _wakeThread?.Join(300); } catch { /* ignore */ }
        if (_ownsMutex && _instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { /* ignore */ }
            _ownsMutex = false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stopListenerEvent?.Set();
        try { _wakeThread?.Join(500); } catch { /* ignore */ }
        _wakeThread = null;

        _wakeEvent?.Dispose();
        _wakeEvent = null;
        _stopListenerEvent?.Dispose();
        _stopListenerEvent = null;

        if (_ownsMutex && _instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { /* ignore */ }
            _ownsMutex = false;
        }
        _instanceMutex?.Dispose();
        _instanceMutex = null;

        TrayIconService.DisposeActiveInstance();
        base.OnExit(e);
    }
}
