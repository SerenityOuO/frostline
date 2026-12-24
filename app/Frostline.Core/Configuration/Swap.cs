namespace Frostline;

/// <summary>
/// 把寫好的檔案或資料夾換到正式位置。檔案剛寫完時，防毒軟體常會打開來掃，這段期間改名、刪除都會失敗，等一下再試就好。
/// </summary>
static class Swap
{
    public static void File(string from, string to) => Patiently(() => System.IO.File.Move(from, to, true));

    public static void Folder(string from, string to)
    {
        if (Directory.Exists(to)) Patiently(() => Directory.Delete(to, true));
        Patiently(() => Directory.Move(from, to));
    }

    public static void Remove(string folder) => Patiently(() => { if (Directory.Exists(folder)) Directory.Delete(folder, true); });

    public static void Patiently(Action work)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { work(); return; }
            catch (Exception e) when (attempt < 12 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(attempt * 15); }
        }
    }
}
