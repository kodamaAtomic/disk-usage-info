using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace DiskUsageInfo.App.Services;

public static class RecycleBin
{
    /// <summary>
    /// 各パスをごみ箱へ送る。戻り値の Error が null なら成功。
    /// ponytail: Task.Run から呼ぶ。シェルのエラーダイアログはそのまま出る。
    /// </summary>
    public static IReadOnlyList<(string Path, string? Error)> Send(IEnumerable<string> paths)
    {
        var results = new List<(string, string?)>();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                    FileSystem.DeleteDirectory(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                else
                    FileSystem.DeleteFile(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                results.Add((p, null));
            }
            catch (Exception ex)
            {
                results.Add((p, ex.Message));
            }
        }
        return results;
    }
}
