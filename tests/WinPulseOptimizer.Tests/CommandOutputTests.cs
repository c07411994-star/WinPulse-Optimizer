using System.Globalization;
using WinPulseOptimizer.Services;
using Xunit;

namespace WinPulseOptimizer.Tests;

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows only";
    }
}

public sealed class CommandOutputTests : IDisposable
{
    private readonly TempDirectory _tmp = new();
    public void Dispose() => _tmp.Dispose();

    // 修正前會寫超出解碼緩衝區，使整個測試程序以 0x80131506 當掉
    [WindowsFact]
    public async Task RunAsync_DecodesLongOemOutput_WithoutCorruptingMemory()
    {
        var file = _tmp.PathOf("out.txt");
        var expected = new string('a', 4000);
        File.WriteAllText(file, expected);

        for (int i = 0; i < 40; i++)
        {
            var res = await ProcessRunner.RunAsync("cmd.exe", $"/d /c type \"{file}\"");
            Assert.Equal(expected, res.StdOut);
            GC.Collect();
        }
    }

    [WindowsFact]
    public async Task RunAsync_DecodesNonAsciiOemOutput()
    {
        (byte[] Bytes, string Text)? sample = CultureInfo.InstalledUICulture.TextInfo.OEMCodePage switch
        {
            437 or 850 => ([0x82], "é"),
            950 => ([0xA4, 0xA4], "中"),
            _ => null
        };
        if (sample is null) return;

        var file = _tmp.PathOf("out.txt");
        File.WriteAllBytes(file, sample.Value.Bytes);
        Assert.Equal(sample.Value.Text, (await ProcessRunner.RunAsync("cmd.exe", $"/d /c type \"{file}\"")).StdOut);
    }
}
