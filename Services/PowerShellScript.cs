using System.Globalization;
using System.Text;

namespace WinPulseOptimizer.Services;

/// <summary>
/// 產生可安全經由 `powershell.exe -Command -` 標準輸入執行的腳本文字。
/// </summary>
public static class PowerShellScript
{
    /// <summary>
    /// 將任意字串轉為純 ASCII 的 PowerShell 字串運算式。
    /// Windows PowerShell 5.1 以主控台 OEM 字碼頁（繁中為 CP950）解讀 stdin，直接寫入中文會變成亂碼，
    /// 因此非 ASCII 字元（含會被 PowerShell 視為引號的彎引號）一律改以 \uXXXX 表示。
    /// </summary>
    public static string ToLiteral(string value)
    {
        if (value.All(c => c is >= ' ' and <= '~'))
            return $"'{value.Replace("'", "''")}'";

        var sb = new StringBuilder(value.Length * 3);
        foreach (var c in value)
        {
            if (c == '\\') sb.Append(@"\\");
            else if (c == '\'') sb.Append("''");
            else if (c is >= ' ' and <= '~') sb.Append(c);
            else sb.Append(@"\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        return $"([regex]::Unescape('{sb}'))";
    }

    /// <summary>
    /// 經由 stdin 執行時，多行區塊必須以空白行結尾才會執行；
    /// 否則 PowerShell 會在 EOF 靜默丟棄整個區塊，並仍回傳結束代碼 0。
    /// </summary>
    public static string PrepareForStdin(string script) => script.TrimEnd() + "\n\n";
}
