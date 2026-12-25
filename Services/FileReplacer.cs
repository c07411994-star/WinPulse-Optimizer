using System.IO;

namespace WinPulseOptimizer.Services;

public static class FileReplacer
{
    /// <summary>
    /// 以 <paramref name="newFile"/> 取代 <paramref name="target"/>，舊檔保留於 <paramref name="backup"/>。
    /// 先完整複製到同目錄的 .new 再改名，因此複製中斷不會影響既有檔案；失敗時擲出例外並回復原檔，可安全重試。
    /// </summary>
    public static void Replace(string newFile, string target, string backup) =>
        Replace(newFile, target, backup, File.Move);

    internal static void Replace(string newFile, string target, string backup, Action<string, string> move)
    {
        var incoming = target + ".new";
        try
        {
            File.Copy(newFile, incoming, overwrite: true);

            // target 不存在代表上次中斷於兩次改名之間，此時 backup 是唯一可用的舊版，不可刪除
            bool hadTarget = File.Exists(target);
            if (hadTarget)
            {
                File.Delete(backup);
                move(target, backup);
            }

            try
            {
                move(incoming, target);
            }
            catch
            {
                if (!File.Exists(target) && File.Exists(backup))
                {
                    try { File.Move(backup, target); } catch { /* 保留 backup，供下次重試或手動復原 */ }
                }
                throw;
            }
        }
        catch
        {
            try { File.Delete(incoming); } catch { /* ignore */ }
            throw;
        }
    }
}
