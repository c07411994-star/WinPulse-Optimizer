using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

/// <summary>取消後必須丟出例外；若回傳部分結果，介面會當成完整掃描顯示。</summary>
public sealed class ScanCancellationTests : IDisposable
{
    private readonly TempDirectory _tmp = new();
    private readonly CancellationTokenSource _cts = new();

    public ScanCancellationTests()
    {
        _tmp.Write("same", "a.bin");
        _tmp.Write("same", "b.bin");
        Directory.CreateDirectory(_tmp.PathOf("empty"));
    }

    public void Dispose()
    {
        _cts.Dispose();
        _tmp.Dispose();
    }

    [Fact]
    public async Task LargeFiles()
    {
        Assert.Equal(2, (await new LargeFileScannerService().ScanLargeFilesAsync(_tmp.Root, 1, ct: _cts.Token)).Count);
        _cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new LargeFileScannerService().ScanLargeFilesAsync(_tmp.Root, 1, ct: _cts.Token));
    }

    [Fact]
    public async Task EmptyFolders()
    {
        Assert.Single(await new DuplicateAndEmptyCleanerService().ScanEmptyFoldersAsync(_tmp.Root, ct: _cts.Token));
        _cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new DuplicateAndEmptyCleanerService().ScanEmptyFoldersAsync(_tmp.Root, ct: _cts.Token));
    }

    [Theory]
    [InlineData("階段 1/3")]
    [InlineData("階段 2/3")]
    [InlineData("階段 3/3")]
    public async Task Duplicates_AtEveryStage(string stage)
    {
        var service = new DuplicateAndEmptyCleanerService();
        Assert.Single(await service.ScanDuplicatesAsync(_tmp.Root, 1, ct: _cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ScanDuplicatesAsync(
            _tmp.Root, 1,
            onProgress: (_, status) => { if (status.StartsWith(stage)) _cts.Cancel(); },
            ct: _cts.Token));
    }

    // 數 GB 的單一檔案也要能中途停止，不必等整個檔案讀完
    [Fact]
    public void Hashing_StopsInsideOneFile()
    {
        _cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(
            () => DuplicateAndEmptyCleanerService.ComputeFullSha256(_tmp.PathOf("a.bin"), _cts.Token));
    }

    [Fact]
    public void Hashing_MatchesStandardSha256()
    {
        var path = _tmp.PathOf("big.bin");
        var data = new byte[3 * 1024 * 1024 + 17];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(path, data);
        Assert.Equal(
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)),
            DuplicateAndEmptyCleanerService.ComputeFullSha256(path, default));
    }

    [Fact]
    public void TempScan()
    {
        _cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => SafeFileCleaner.Scan(_tmp.Root, "*", [], ct: _cts.Token));
    }
}
