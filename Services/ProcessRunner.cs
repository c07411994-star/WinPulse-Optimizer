using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using WinPulseOptimizer.Models;

namespace WinPulseOptimizer.Services;

public sealed record CommandResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0;
}

public static class ProcessRunner
{
    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    // 必須指定 Unicode：預設會把 char[] 當成 ANSI 緩衝區，輸出會變亂碼，
    // 在單位元組字碼頁的系統上更會寫超出緩衝區而破壞記憶體，導致程式當掉
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int MultiByteToWideChar(
        uint codePage,
        uint dwFlags,
        byte[] lpMultiByteStr,
        int cbMultiByte,
        [Out] char[]? lpWideCharStr,
        int cchWideChar);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static string DecodeOemBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;
        uint oemCp = GetOEMCP();
        int charCount = MultiByteToWideChar(oemCp, 0, bytes, bytes.Length, null, 0);
        if (charCount <= 0) return Encoding.UTF8.GetString(bytes);
        var chars = new char[charCount];
        MultiByteToWideChar(oemCp, 0, bytes, bytes.Length, chars, charCount);
        return new string(chars);
    }

    public static string GetActivePowerPlanName()
    {
        IntPtr ptrGuid = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out ptrGuid) == 0 && ptrGuid != IntPtr.Zero)
            {
                var guid = Marshal.PtrToStructure<Guid>(ptrGuid);
                var guidLower = guid.ToString().ToLowerInvariant();

                // 優先對應 Windows 內建標準電源計畫繁體中文名稱
                var builtIn = guidLower switch
                {
                    "381b4222-f694-41f0-9685-ff5bb260df2e" => "平衡 (Balanced)",
                    "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "高效能 (High Performance)",
                    "a1841308-3541-4fab-bc81-f71556f20b4a" => "省電 (Power Saver)",
                    "e9a42b02-d5df-448d-aa00-03f14749eb61" => "終極效能 (Ultimate Performance)",
                    _ => null
                };
                if (builtIn is not null)
                    return builtIn;

                // 非標準／筆電廠商自訂計畫（如 ASUS / MSI / Dell）則透過 Win32 Unicode API 讀取原始名稱
                uint size = 0;
                uint firstErr = PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
                // ERROR_SUCCESS (0) or ERROR_MORE_DATA (234)
                if ((firstErr == 0 || firstErr == 234) && size > 0 && size <= 4096)
                {
                    IntPtr buffer = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        uint actualSize = size;
                        if (PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, buffer, ref actualSize) == 0 &&
                            actualSize > 0 && actualSize <= size)
                        {
                            var friendly = Marshal.PtrToStringUni(buffer, (int)(actualSize / 2)).TrimEnd('\0').Trim();
                            if (!string.IsNullOrWhiteSpace(friendly))
                                return friendly;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }

                return guid.ToString();
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            if (ptrGuid != IntPtr.Zero)
                LocalFree(ptrGuid);
        }

        return "未知電源計畫";
    }

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool RestartAsAdministrator()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        try
        {
            var args = AppPaths.IsPortableMode ? "--elevated --portable" : "--elevated";
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas"
            };
            using var _ = Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // ignore if process never started or already exited
        }
    }

    public static async Task<CommandResult> RunAsync(
        string fileName,
        string arguments,
        Action<string>? onOutputLine = null,
        CancellationToken cancellationToken = default,
        bool useUtf8 = false,
        bool useUnicode = false,
        TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        if (useUnicode)
        {
            psi.StandardOutputEncoding = Encoding.Unicode;
            psi.StandardErrorEncoding = Encoding.Unicode;
        }
        else if (useUtf8)
        {
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
        }

        using var process = new Process { StartInfo = psi };
        using var linkedCts = timeout.HasValue && timeout.Value > TimeSpan.Zero
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (linkedCts is not null && timeout.HasValue)
            linkedCts.CancelAfter(timeout.Value);
        var effectiveCt = linkedCts?.Token ?? cancellationToken;

        try
        {
            process.Start();

            bool useReader = useUnicode || useUtf8;
            Task<string> outTask = useReader
                ? ReadEncodedLinesAsync(process.StandardOutput, onOutputLine, isErr: false, effectiveCt)
                : ReadOemLinesAsync(process.StandardOutput.BaseStream, onOutputLine, isErr: false, effectiveCt);

            Task<string> errTask = useReader
                ? ReadEncodedLinesAsync(process.StandardError, onOutputLine, isErr: true, effectiveCt)
                : ReadOemLinesAsync(process.StandardError.BaseStream, onOutputLine, isErr: true, effectiveCt);

            await Task.WhenAll(outTask, errTask, process.WaitForExitAsync(effectiveCt));
            return new CommandResult(process.ExitCode, outTask.Result.Trim(), errTask.Result.Trim());
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (!cancellationToken.IsCancellationRequested && timeout.HasValue)
                return new CommandResult(-1, string.Empty, $"命令執行逾時（超過 {(int)Math.Ceiling(timeout.Value.TotalSeconds)} 秒），已終止程序。");
            throw;
        }
        catch (Exception ex)
        {
            TryKillProcessTree(process);
            return new CommandResult(-1, string.Empty, ex.Message);
        }
    }

    private static async Task<string> ReadEncodedLinesAsync(
        StreamReader reader,
        Action<string>? onOutputLine,
        bool isErr,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        while (await reader.ReadLineAsync(ct) is { } rawLine)
        {
            var line = rawLine.Contains('\0') ? rawLine.Replace("\0", string.Empty) : rawLine;
            sb.AppendLine(line);
            if (!string.IsNullOrWhiteSpace(line))
                onOutputLine?.Invoke(isErr ? $"[STDERR] {line}" : line);
        }
        return sb.ToString();
    }

    private static async Task<string> ReadOemLinesAsync(
        Stream stream,
        Action<string>? onOutputLine,
        bool isErr,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        using var lineBuf = new MemoryStream();
        var readBuf = new byte[4096];

        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(readBuf, ct)) > 0)
        {
            for (int i = 0; i < bytesRead; i++)
            {
                byte b = readBuf[i];
                if (b == '\n' || b == '\r')
                {
                    if (lineBuf.Length == 0) continue;
                    var line = DecodeOemBytes(lineBuf.ToArray()).Replace("\0", string.Empty).TrimEnd('\r');
                    lineBuf.SetLength(0);
                    sb.AppendLine(line);
                    if (!string.IsNullOrWhiteSpace(line))
                        onOutputLine?.Invoke(isErr ? $"[STDERR] {line}" : line);
                }
                else
                {
                    lineBuf.WriteByte(b);
                }
            }
        }

        if (lineBuf.Length > 0)
        {
            var tail = DecodeOemBytes(lineBuf.ToArray()).Replace("\0", string.Empty).TrimEnd('\r');
            sb.AppendLine(tail);
            if (!string.IsNullOrWhiteSpace(tail))
                onOutputLine?.Invoke(isErr ? $"[STDERR] {tail}" : tail);
        }

        return sb.ToString();
    }

    public static async Task<CommandResult> RunPowerShellAsync(
        string script,
        Action<string>? onOutputLine = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        // 避免使用容易被防毒軟體啟發式誤報的 -EncodedCommand / -ExecutionPolicy Bypass，改用標準管線輸入
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command -",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // 不可帶 BOM：PowerShell 會把 BOM 併入第一行指令而使其失效
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = psi };
        using var linkedCts = timeout.HasValue && timeout.Value > TimeSpan.Zero
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (linkedCts is not null && timeout.HasValue)
            linkedCts.CancelAfter(timeout.Value);
        var effectiveCt = linkedCts?.Token ?? cancellationToken;

        try
        {
            process.Start();

            // 先啟動 stdout / stderr 讀取任務，再寫入 stdin，避免輸出緩衝滿導致管線死鎖
            var outTask = ReadEncodedLinesAsync(process.StandardOutput, onOutputLine, isErr: false, effectiveCt);
            var errTask = ReadEncodedLinesAsync(process.StandardError, onOutputLine, isErr: true, effectiveCt);

            await process.StandardInput.WriteLineAsync("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8".AsMemory(), effectiveCt);
            await process.StandardInput.WriteAsync(PowerShellScript.PrepareForStdin(script).AsMemory(), effectiveCt);
            process.StandardInput.Close();

            await Task.WhenAll(outTask, errTask, process.WaitForExitAsync(effectiveCt));
            return new CommandResult(process.ExitCode, outTask.Result.Trim(), errTask.Result.Trim());
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (!cancellationToken.IsCancellationRequested && timeout.HasValue)
                return new CommandResult(-1, string.Empty, $"PowerShell 腳本執行逾時（超過 {(int)Math.Ceiling(timeout.Value.TotalSeconds)} 秒），已終止程序。");
            throw;
        }
        catch (Exception ex)
        {
            TryKillProcessTree(process);
            return new CommandResult(-1, string.Empty, ex.Message);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    public static Task<SystemOverviewInfo> GetSystemOverviewAsync()
    {
        return Task.Run(() =>
        {
            var info = new SystemOverviewInfo
            {
                IsAdmin = IsAdministrator(),
                ActivePowerPlan = GetActivePowerPlanName()
            };

            // OS Name & Build
            try
            {
                using var cvKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                var productName = cvKey?.GetValue("ProductName")?.ToString() ?? "Windows";
                var buildStr = cvKey?.GetValue("CurrentBuildNumber")?.ToString() ?? Environment.OSVersion.Version.Build.ToString();
                var displayVersion = cvKey?.GetValue("DisplayVersion")?.ToString() ?? "";
                var ubr = cvKey?.GetValue("UBR")?.ToString() ?? "";

                if (int.TryParse(buildStr, out var buildNum) && buildNum >= 22000 && productName.Contains("Windows 10"))
                {
                    productName = productName.Replace("Windows 10", "Windows 11");
                }

                info.OsName = string.IsNullOrWhiteSpace(displayVersion) ? productName : $"{productName} ({displayVersion})";
                info.OsBuild = string.IsNullOrWhiteSpace(ubr) ? $"Build {buildStr}" : $"Build {buildStr}.{ubr}";
            }
            catch
            {
                info.OsName = Environment.OSVersion.VersionString;
            }

            // CPU Name
            try
            {
                using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                info.CpuName = cpuKey?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "未知處理器";
            }
            catch
            {
                info.CpuName = "未知處理器";
            }

            // RAM
            try
            {
                var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref mem))
                {
                    const double gb = 1024d * 1024d * 1024d;
                    info.RamTotalGb = Math.Round(mem.ullTotalPhys / gb, 1);
                    var used = mem.ullTotalPhys - mem.ullAvailPhys;
                    info.RamUsedGb = Math.Round(used / gb, 1);
                    info.RamUsagePercent = (int)mem.dwMemoryLoad;
                }
            }
            catch
            {
                // ignore
            }

            // System Drive
            try
            {
                var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
                var drive = new DriveInfo(sysRoot);
                if (drive.IsReady)
                {
                    const double gb = 1024d * 1024d * 1024d;
                    info.SystemDriveTotalGb = Math.Round(drive.TotalSize / gb, 1);
                    info.SystemDriveFreeGb = Math.Round(drive.AvailableFreeSpace / gb, 1);
                    var used = drive.TotalSize - drive.AvailableFreeSpace;
                    info.SystemDriveUsagePercent = drive.TotalSize > 0
                        ? (int)Math.Round(used * 100.0 / drive.TotalSize)
                        : 0;
                }
            }
            catch
            {
                // ignore
            }

            return info;
        });
    }
}
