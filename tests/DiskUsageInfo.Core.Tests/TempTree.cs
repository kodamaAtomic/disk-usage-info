namespace DiskUsageInfo.Core.Tests;

/// <summary>%TEMP% 配下に使い捨てのディレクトリツリーを作る。</summary>
internal sealed class TempTree : IDisposable
{
    public string Root { get; } = Path.Join(Path.GetTempPath(), "dui-test-" + Guid.NewGuid().ToString("N"));

    public TempTree() => Directory.CreateDirectory(Root);

    public string Dir(string relative)
    {
        var p = Path.Join(Root, relative);
        Directory.CreateDirectory(p);
        return p;
    }

    public string File(string relative, int size, DateTime? lastWriteUtc = null, byte fill = 0)
    {
        var p = Path.Join(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        var bytes = new byte[size];
        Array.Fill(bytes, fill);
        System.IO.File.WriteAllBytes(p, bytes);
        if (lastWriteUtc is { } t) System.IO.File.SetLastWriteTimeUtc(p, t);
        return p;
    }

    /// <summary>ファイルまたはディレクトリの最終更新日時を設定する。ディレクトリは中身を作った後に呼ぶ。</summary>
    public void Touch(string relative, DateTime lastWriteUtc)
    {
        var p = Path.Join(Root, relative);
        if (Directory.Exists(p)) Directory.SetLastWriteTimeUtc(p, lastWriteUtc);
        else System.IO.File.SetLastWriteTimeUtc(p, lastWriteUtc);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
