using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace WinPulseOptimizer.Services;

public sealed record UpdateCheckResult(
    bool Success,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message,
    string? AssetName = null,
    string? AssetDownloadUrl = null,
    long AssetSizeBytes = 0,
    string? ChecksumsUrl = null)
{
    public bool CanSelfUpdate => HasUpdate && !string.IsNullOrWhiteSpace(AssetDownloadUrl);

    public string EditionLabel =>
        string.Equals(AssetName, UpdateCheckService.StandaloneAssetName, StringComparison.OrdinalIgnoreCase)
            ? "獨立攜帶版 (Standalone)"
            : "輕量攜帶版 (Light)";

    public string FormattedSize => AssetSizeBytes > 0
        ? (AssetSizeBytes >= 1024L * 1024L
            ? $"{AssetSizeBytes / (1024.0 * 1024.0):0.0} MB"
            : $"{AssetSizeBytes / 1024.0:0} KB")
        : "未知大小";
}

public sealed record StagedUpdateResult(
    bool Success,
    string StagedExePath,
    string TargetExePath,
    string Message,
    bool Sha256Verified);

public static class UpdateCheckService
{
    public const string CurrentVersionText = "2.9.0";
    public const string LightAssetName = "WinPulse-Portable-Light-win-x64.zip";
    public const string StandaloneAssetName = "WinPulse-Portable-Standalone-win-x64.zip";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";
    public const string StagingFolderName = "_update_staging";
    public const string ApplyUpdateArg = "--apply-update";
    public const string PostUpdateCleanupArg = "--post-update-cleanup";

    private const string LatestReleaseApi = "https://api.github.com/repos/c07411994-star/WinPulse-Optimizer/releases/latest";
    private const string FallbackReleasesPage = "https://github.com/c07411994-star/WinPulse-Optimizer/releases";
    private const string TrustedAssetPrefix = "https://github.com/c07411994-star/WinPulse-Optimizer/releases/download/";
    private const long StandaloneSizeThresholdBytes = 20L * 1024L * 1024L;
    private const long MaxDownloadBytes = 350L * 1024L * 1024L;

    private static readonly string[] TrustedDownloadHosts =
    [
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    ];

    private static readonly HttpClient SharedApiClient = CreateApiClient();
    private static readonly HttpClient SharedDownloadClient = CreateDownloadClient();

    private static HttpClient CreateApiClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WinPulseOptimizer/{CurrentVersionText}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static HttpClient CreateDownloadClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WinPulseOptimizer/{CurrentVersionText}");
        return client;
    }

    public static bool IsCurrentBuildStandalone()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                return new FileInfo(exePath).Length >= StandaloneSizeThresholdBytes;
        }
        catch
        {
            // fallback to Light
        }
        return false;
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken ct = default)
    {
        try
        {
            var json = await SharedApiClient.GetStringAsync(LatestReleaseApi, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "") : "";
            var rawUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
            var url = !string.IsNullOrWhiteSpace(rawUrl) &&
                      rawUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                ? rawUrl
                : FallbackReleasesPage;

            var latestClean = tag.TrimStart('v', 'V').Trim();
            bool hasUpdate = false;
            if (Version.TryParse(CurrentVersionText, out var curV) && Version.TryParse(latestClean, out var latV))
            {
                hasUpdate = latV > curV;
            }

            string preferredAsset = IsCurrentBuildStandalone() ? StandaloneAssetName : LightAssetName;
            string fallbackAsset = IsCurrentBuildStandalone() ? LightAssetName : StandaloneAssetName;

            string? chosenName = null;
            string? chosenUrl = null;
            long chosenSize = 0;
            string? fallbackNameFound = null;
            string? fallbackUrlFound = null;
            long fallbackSizeFound = 0;
            string? checksumsUrl = null;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var np) ? np.GetString() : null;
                    var dlUrl = asset.TryGetProperty("browser_download_url", out var up) ? up.GetString() : null;
                    var size = asset.TryGetProperty("size", out var sp) && sp.TryGetInt64(out var sz) ? sz : 0L;

                    if (string.IsNullOrWhiteSpace(name) ||
                        string.IsNullOrWhiteSpace(dlUrl) ||
                        !dlUrl.StartsWith(TrustedAssetPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (name.Equals(ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        checksumsUrl = dlUrl;
                    }
                    else if (name.Equals(preferredAsset, StringComparison.OrdinalIgnoreCase))
                    {
                        chosenName = name;
                        chosenUrl = dlUrl;
                        chosenSize = size;
                    }
                    else if (name.Equals(fallbackAsset, StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackNameFound = name;
                        fallbackUrlFound = dlUrl;
                        fallbackSizeFound = size;
                    }
                }
            }

            if (chosenUrl is null && fallbackUrlFound is not null)
            {
                chosenName = fallbackNameFound;
                chosenUrl = fallbackUrlFound;
                chosenSize = fallbackSizeFound;
            }

            var msg = hasUpdate
                ? (chosenUrl is not null
                    ? $"發現新版本 v{latestClean}（目前為 v{CurrentVersionText}），可直接一鍵下載校驗並自動更新重啟。"
                    : $"發現新版本 v{latestClean}（目前為 v{CurrentVersionText}），是否開啟 GitHub 下載頁面？")
                : $"目前使用的 v{CurrentVersionText} 已是最新版本！";

            return new UpdateCheckResult(
                Success: true,
                HasUpdate: hasUpdate,
                CurrentVersion: CurrentVersionText,
                LatestVersion: latestClean,
                ReleaseUrl: url,
                Message: msg,
                AssetName: chosenName,
                AssetDownloadUrl: chosenUrl,
                AssetSizeBytes: chosenSize,
                ChecksumsUrl: checksumsUrl);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                Success: false,
                HasUpdate: false,
                CurrentVersion: CurrentVersionText,
                LatestVersion: CurrentVersionText,
                ReleaseUrl: FallbackReleasesPage,
                Message: $"無法連線至 GitHub 檢查更新（{ex.Message}）。");
        }
    }

    public static async Task<StagedUpdateResult> DownloadAndStageUpdateAsync(
        UpdateCheckResult update,
        Action<double, string>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        if (!update.CanSelfUpdate || string.IsNullOrWhiteSpace(update.AssetDownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
        {
            return new StagedUpdateResult(false, "", "", "此版本未附帶可自動更新的壓縮包，請改用瀏覽器前往 GitHub 下載。", false);
        }

        var targetExePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(targetExePath) ||
            !File.Exists(targetExePath) ||
            !targetExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new StagedUpdateResult(false, "", "", "無法辨識目前執行檔路徑，請改用手動下載更新。", false);
        }

        var exeDir = Path.GetDirectoryName(targetExePath);
        if (string.IsNullOrWhiteSpace(exeDir) || !IsDirectoryWritable(exeDir))
        {
            return new StagedUpdateResult(
                false,
                "",
                targetExePath,
                $"目前程式目錄無法寫入（{exeDir}），請先點左下角「提權」以系統管理員身分執行，或改由瀏覽器手動下載。",
                false);
        }

        var stagingDir = Path.Combine(exeDir, StagingFolderName);
        try
        {
            CleanDirectorySafe(stagingDir);
            Directory.CreateDirectory(stagingDir);

            var zipPath = Path.Combine(stagingDir, update.AssetName);
            log?.Invoke($"[自動更新] 開始下載 {update.AssetName}（{update.FormattedSize}）...");
            progress?.Invoke(2, $"正在連線下載 v{update.LatestVersion}...");

            await DownloadTrustedFileAsync(
                update.AssetDownloadUrl,
                zipPath,
                update.AssetSizeBytes,
                (downloaded, total) =>
                {
                    if (total > 0)
                    {
                        double pct = Math.Clamp(downloaded * 85.0 / total, 2, 85);
                        progress?.Invoke(pct, $"下載新版 v{update.LatestVersion}：{downloaded / (1024.0 * 1024.0):0.1} / {total / (1024.0 * 1024.0):0.1} MB ({pct:0}%)");
                    }
                    else
                    {
                        progress?.Invoke(35, $"下載新版 v{update.LatestVersion}：{downloaded / (1024.0 * 1024.0):0.1} MB...");
                    }
                },
                ct).ConfigureAwait(false);

            bool shaVerified = false;
            if (!string.IsNullOrWhiteSpace(update.ChecksumsUrl))
            {
                progress?.Invoke(87, "正在驗證 SHA-256 數位指紋...");
                log?.Invoke("[自動更新] 下載 SHA256SUMS.txt 並校驗壓縮包完整性...");

                var sumsPath = Path.Combine(stagingDir, ChecksumsAssetName);
                await DownloadTrustedFileAsync(update.ChecksumsUrl, sumsPath, 64 * 1024, null, ct).ConfigureAwait(false);
                var sumsText = await File.ReadAllTextAsync(sumsPath, ct).ConfigureAwait(false);

                var expectedHash = ParseSha256ForAsset(sumsText, update.AssetName);
                if (string.IsNullOrWhiteSpace(expectedHash))
                {
                    throw new InvalidDataException($"SHA256SUMS.txt 中找不到 {update.AssetName} 的雜湊值，已中止更新。");
                }

                var actualHash = await ComputeFileSha256HexAsync(zipPath, ct).ConfigureAwait(false);
                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"SHA-256 校驗不符（預期 {expectedHash[..12]}…，實得 {actualHash[..12]}…），檔案可能已損毀，已中止更新。");
                }

                shaVerified = true;
                log?.Invoke($"[自動更新] SHA-256 校驗通過：{actualHash[..16]}...");
            }
            else
            {
                log?.Invoke("[自動更新] 該 Release 未附帶 SHA256SUMS.txt，改以 ZIP 結構與執行檔標頭驗證。");
            }

            progress?.Invoke(93, "正在解壓新版主程式...");
            var stagedExePath = Path.Combine(stagingDir, "WinPulseOptimizer.exe");
            ExtractPrimaryExecutable(zipPath, stagedExePath);

            // 驗證 PE 標頭（MZ）與基本檔案大小
            var stagedInfo = new FileInfo(stagedExePath);
            if (!stagedInfo.Exists || stagedInfo.Length < 100 * 1024)
                throw new InvalidDataException("解壓後的新版主程式大小異常，已中止更新。");

            var header = new byte[2];
            using (var fs = File.OpenRead(stagedExePath))
            {
                if (fs.Read(header, 0, 2) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                    throw new InvalidDataException("解壓後的新版主程式不是有效的 Windows 執行檔（缺少 MZ 標頭）。");
            }

            var fvi = FileVersionInfo.GetVersionInfo(stagedExePath);
            log?.Invoke($"[自動更新] 已就緒：{stagedExePath}（版本 {fvi.FileVersion ?? update.LatestVersion}，大小 {stagedInfo.Length / (1024.0 * 1024.0):0.2} MB）");

            // 刪除暫存 zip 減少空間佔用
            try { File.Delete(zipPath); } catch { /* ignore */ }

            progress?.Invoke(100, $"v{update.LatestVersion} 驗證完成，準備自動替換並重啟...");
            return new StagedUpdateResult(true, stagedExePath, targetExePath, "新版已下載並完成驗證。", shaVerified);
        }
        catch (OperationCanceledException)
        {
            CleanDirectorySafe(stagingDir);
            throw;
        }
        catch (Exception ex)
        {
            CleanDirectorySafe(stagingDir);
            log?.Invoke($"[自動更新失敗] {ex.Message}");
            return new StagedUpdateResult(false, "", targetExePath, ex.Message, false);
        }
    }

    public static bool LaunchUpdateHandoff(StagedUpdateResult staged, Action<string>? log = null)
    {
        try
        {
            var pid = Environment.ProcessId;
            var psi = new ProcessStartInfo
            {
                FileName = staged.StagedExePath,
                WorkingDirectory = Path.GetDirectoryName(staged.StagedExePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(ApplyUpdateArg);
            psi.ArgumentList.Add(pid.ToString());
            psi.ArgumentList.Add(staged.TargetExePath);

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                log?.Invoke("[自動更新失敗] 無法啟動新版替換程序。");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[自動更新失敗] 啟動新版替換程序發生錯誤：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 由剛下載解壓至 `_update_staging\WinPulseOptimizer.exe` 的新版主程式以 `--apply-update <parentPid> <targetExePath>` 呼叫。
    /// 全程原生 .NET 實作（零 .bat / .cmd / PowerShell 腳本），等待舊程式關閉後原子替換並自動重啟新版。
    /// </summary>
    public static int RunApplyUpdateHandoff(string[] args)
    {
        int idx = Array.FindIndex(args, a => a.Equals(ApplyUpdateArg, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || idx + 2 >= args.Length)
            return 1;

        if (!int.TryParse(args[idx + 1], out int parentPid) || parentPid <= 0)
            return 1;

        var targetExePath = Path.GetFullPath(args[idx + 2]);
        var currentStagedExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentStagedExe) || !File.Exists(currentStagedExe))
            return 1;

        // 安全防呆：確認自己確實位於 targetExe 同層的 _update_staging 目錄下，避免誤用覆寫任意檔案
        var targetDir = Path.GetDirectoryName(targetExePath);
        var expectedStagingDir = string.IsNullOrWhiteSpace(targetDir)
            ? null
            : Path.GetFullPath(Path.Combine(targetDir, StagingFolderName));
        var currentDir = Path.GetFullPath(Path.GetDirectoryName(currentStagedExe) ?? "");

        if (string.IsNullOrWhiteSpace(expectedStagingDir) ||
            !string.Equals(currentDir.TrimEnd('\\'), expectedStagingDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
            !targetExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        // 1. 等待舊版行程退出釋放檔案鎖定（最多 15 秒）
        try
        {
            using var parent = Process.GetProcessById(parentPid);
            if (!parent.HasExited)
                parent.WaitForExit(15000);
        }
        catch (ArgumentException)
        {
            // 舊行程已結束
        }
        catch
        {
            Thread.Sleep(800);
        }

        // 2. 原子替換舊執行檔（含自動回滾機制）
        var backupPath = targetExePath + ".old";
        Exception? lastError = null;
        bool replaced = false;

        for (int attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                if (File.Exists(backupPath))
                    File.Delete(backupPath);

                bool movedOld = false;
                if (File.Exists(targetExePath))
                {
                    File.Move(targetExePath, backupPath);
                    movedOld = true;
                }

                try
                {
                    File.Copy(currentStagedExe, targetExePath, overwrite: true);
                    replaced = true;
                    break;
                }
                catch
                {
                    if (movedOld && File.Exists(backupPath) && !File.Exists(targetExePath))
                    {
                        try { File.Move(backupPath, targetExePath); } catch { /* ignore */ }
                    }
                    throw;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                Thread.Sleep(200);
            }
        }

        if (!replaced)
        {
            MessageBox.Show(
                $"自動替換主程式失敗（檔案可能仍被鎖定或受防毒阻擋）：\n{lastError?.Message}\n\n原始版本已自動保留，請關閉所有 WinPulse 視窗後再試，或手動從 GitHub 下載更新。",
                "WinPulse 自動更新失敗",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return 3;
        }

        // 3. 啟動已替換完成的正式新版，並指示背景清理 .old 與 _update_staging
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = targetExePath,
                WorkingDirectory = targetDir ?? AppContext.BaseDirectory,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(PostUpdateCleanupArg);
            using var _ = Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"新版檔案已更新完成，但無法自動重新啟動：\n{ex.Message}\n\n請手動開啟 WinPulse 即可使用最新版本。",
                "WinPulse 更新完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        return 0;
    }

    /// <summary>
    /// 於主程式啟動後背景清理先前自動更新遺留的 `.old` 備份檔與 `_update_staging` 目錄。
    /// </summary>
    public static void SchedulePostUpdateCleanup()
    {
        LocalInstallService.SyncInstalledMetadataIfPresent();

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe)) return;
        var exeDir = Path.GetDirectoryName(currentExe);
        if (string.IsNullOrWhiteSpace(exeDir)) return;

        var backupPath = currentExe + ".old";
        var stagingDir = Path.Combine(exeDir, StagingFolderName);
        if (!File.Exists(backupPath) && !Directory.Exists(stagingDir))
            return;

        _ = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 15; attempt++)
            {
                bool allClean = true;
                if (File.Exists(backupPath))
                {
                    try { File.Delete(backupPath); }
                    catch { allClean = false; }
                }

                if (Directory.Exists(stagingDir))
                {
                    try { Directory.Delete(stagingDir, recursive: true); }
                    catch { allClean = false; }
                }

                if (allClean) break;
                await Task.Delay(350).ConfigureAwait(false);
            }
        });
    }

    public static string? ParseSha256ForAsset(string checksumsContent, string assetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsContent) || string.IsNullOrWhiteSpace(assetName))
            return null;

        foreach (var rawLine in checksumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length < 66 || line.StartsWith('#')) continue;

            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            var hash = parts[0].Trim();
            var file = parts[^1].Trim().TrimStart('*');
            if (hash.Length == 64 &&
                hash.All(Uri.IsHexDigit) &&
                file.Equals(assetName, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }
        return null;
    }

    public static async Task<string> ComputeFileSha256HexAsync(string filePath, CancellationToken ct = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hashBytes = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private static async Task DownloadTrustedFileAsync(
        string initialUrl,
        string destinationPath,
        long expectedSizeHint,
        Action<long, long>? onProgress,
        CancellationToken ct)
    {
        var currentUri = new Uri(initialUrl, UriKind.Absolute);
        HttpResponseMessage? response = null;

        try
        {
            for (int redirectCount = 0; redirectCount < 6; redirectCount++)
            {
                ValidateTrustedUri(currentUri);
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                response = await SharedDownloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    var location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location is null)
                        throw new InvalidOperationException("下載伺服器回傳空的重新導向位址。");

                    currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    continue;
                }

                break;
            }

            if (response is null)
                throw new InvalidOperationException("下載重新導向次數過多，已中止。");

            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? expectedSizeHint;
            if (totalBytes > MaxDownloadBytes)
                throw new InvalidDataException($"下載檔案超過安全大小上限（{totalBytes} bytes）。");

            await using var contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long totalRead = 0;
            var sw = Stopwatch.StartNew();
            long lastReportMs = -200;

            int bytesRead;
            while ((bytesRead = await contentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > MaxDownloadBytes)
                    throw new InvalidDataException("下載串流超過安全大小上限，已中止。");

                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);

                if (onProgress is not null && sw.ElapsedMilliseconds - lastReportMs >= 120)
                {
                    lastReportMs = sw.ElapsedMilliseconds;
                    onProgress(totalRead, totalBytes);
                }
            }

            onProgress?.Invoke(totalRead, totalBytes > 0 ? totalBytes : totalRead);
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static void ValidateTrustedUri(Uri uri)
    {
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"拒絕非 HTTPS 下載位址：{uri.Scheme}");

        bool hostOk = TrustedDownloadHosts.Any(h =>
            uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

        if (!hostOk)
            throw new InvalidOperationException($"拒絕非受信任的下載網域：{uri.Host}");
    }

    private static void ExtractPrimaryExecutable(string zipPath, string destinationExePath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? exeEntry = archive.Entries.FirstOrDefault(e =>
            !string.IsNullOrEmpty(e.Name) &&
            e.Name.Equals("WinPulseOptimizer.exe", StringComparison.OrdinalIgnoreCase) &&
            !e.FullName.Contains("..", StringComparison.Ordinal));

        if (exeEntry is null)
            throw new InvalidDataException("更新壓縮包內找不到 WinPulseOptimizer.exe。");

        exeEntry.ExtractToFile(destinationExePath, overwrite: true);
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".winpulse_upd_probe_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CleanDirectorySafe(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // ignore best-effort cleanup
        }
    }
}
