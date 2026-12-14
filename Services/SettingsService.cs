using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace WinPulseOptimizer.Services;

public sealed class AppSettings
{
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool SmartRamAutoEnabled { get; set; } = false;
    public int SmartRamThreshold { get; set; } = 80;
    public bool ShowMiniMonitor { get; set; } = false;
    public bool AutoCheckUpdates { get; set; } = true;
    public double? MiniMonitorLeft { get; set; }
    public double? MiniMonitorTop { get; set; }
}

public static class SettingsService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "WinPulseOptimizer";

    private static readonly object SaveLock = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string SettingsPath => Path.Combine(AppPaths.DataRoot, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json);
                if (parsed is not null)
                {
                    parsed.SmartRamThreshold = parsed.SmartRamThreshold switch
                    {
                        75 or 80 or 85 or 90 => parsed.SmartRamThreshold,
                        _ => 80
                    };
                    return parsed;
                }
            }
        }
        catch
        {
            // fallback to defaults
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        lock (SaveLock)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataRoot);
                var json = JsonSerializer.Serialize(settings, JsonOptions);
                var tmpPath = SettingsPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, SettingsPath, overwrite: true);
            }
            catch
            {
                // ignore write failures on read-only media
            }
        }
    }

    public static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(StartupValueName)?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(val))
                return false;

            if (val.StartsWith('"'))
            {
                int endQuote = val.IndexOf('"', 1);
                if (endQuote > 1)
                {
                    var exePath = val[1..endQuote];
                    return File.Exists(exePath);
                }
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetStartWithWindows(bool enable, out string message)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                message = "無法存取目前使用者的開機啟動登錄機碼。";
                return false;
            }

            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    message = "無法取得目前執行檔路徑。";
                    return false;
                }

                var args = AppPaths.IsPortableMode ? "--minimized --portable" : "--minimized";
                key.SetValue(StartupValueName, $"\"{exePath}\" {args}", RegistryValueKind.String);
                message = "已啟用開機自動靜默常駐系統匣。";
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
                message = "已取消開機自動啟動。";
            }

            return true;
        }
        catch (Exception ex)
        {
            message = $"設定開機自動啟動失敗：{ex.Message}";
            return false;
        }
    }
}
