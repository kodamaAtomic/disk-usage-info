using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Cleanup;

/// <summary>
/// ツリーを一巡して各ノードの Cleanup を設定する。
/// スキャン対象のルートノード自身は常に None（削除対象にしない）。
/// 優先順位: TempCache > Regenerable > TempExtension > Stale。該当したノードの配下は None にする。
/// </summary>
public static class CleanupAnalyzer
{
    private static readonly HashSet<string> RegenerableNames =
        new(StringComparer.OrdinalIgnoreCase) { "node_modules", ".vs", "__pycache__" };

    private static readonly HashSet<string> BuildOutputNames =
        new(StringComparer.OrdinalIgnoreCase) { "bin", "obj" };

    private static readonly HashSet<string> ProjectExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".csproj", ".fsproj", ".vbproj", ".vcxproj", ".sln", ".slnx" };

    private static readonly HashSet<string> TempExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp", ".bak", ".old", ".log", ".dmp", ".etl", ".chk", ".crdownload", ".part" };

    public static void Analyze(FsNode root, TimeSpan staleThreshold, DateTime nowUtc, KnownLocations known)
    {
        var cutoff = nowUtc - staleThreshold;
        // スキャン対象そのものは候補にしない（Parent が無く Detach できない。中身は個別に判定する）
        root.Cleanup = CleanupCategory.None;
        if (root.Children is null) return;
        var path = root.FullPath;
        foreach (var child in root.Children)
        {
            Visit(child, child.IsDirectory ? Path.Join(path, child.Name) : path, cutoff, known);
        }
    }

    private static void Visit(FsNode node, string path, DateTime cutoff, KnownLocations known)
    {
        node.Cleanup = Classify(node, path, cutoff, known);
        if (node.Children is null) return;
        if (node.Cleanup != CleanupCategory.None)
        {
            foreach (var child in node.Children) Clear(child);
            return;
        }
        foreach (var child in node.Children)
        {
            // TempCache の前方一致はディレクトリにしか要らないので、ファイルにはパスを組み立てない
            Visit(child, child.IsDirectory ? Path.Join(path, child.Name) : path, cutoff, known);
        }
    }

    private static void Clear(FsNode node)
    {
        node.Cleanup = CleanupCategory.None;
        if (node.Children is null) return;
        foreach (var child in node.Children) Clear(child);
    }

    private static CleanupCategory Classify(FsNode node, string path, DateTime cutoff, KnownLocations known)
    {
        // シンボリックリンク/ジャンクションは辿っていない（サイズ 0）。削除するとリンク先を消す恐れがあるので候補にしない
        if (node.IsLink) return CleanupCategory.None;
        if (node.IsDirectory)
        {
            if (known.Contains(path)) return CleanupCategory.TempCache;
            if (IsRegenerable(node)) return CleanupCategory.Regenerable;
        }
        else
        {
            // 親ディレクトリが既知パスなら候補（親が該当済みなら配下は Clear されるので、実質ルート直下のファイルだけがここに来る）
            if (known.Contains(path)) return CleanupCategory.TempCache;
            if (IsTempFile(node.Name)) return CleanupCategory.TempExtension;
        }
        if (node.Size > 0 && node.LastWriteUtc < cutoff) return CleanupCategory.Stale;
        return CleanupCategory.None;
    }

    private static bool IsRegenerable(FsNode dir)
    {
        if (RegenerableNames.Contains(dir.Name)) return true;
        if (!BuildOutputNames.Contains(dir.Name) || dir.Parent is null) return false;
        foreach (var sibling in dir.Parent.Children!)
        {
            if (!sibling.IsDirectory && ProjectExtensions.Contains(Path.GetExtension(sibling.Name))) return true;
        }
        return false;
    }

    private static bool IsTempFile(string name)
        => name.StartsWith("~$", StringComparison.Ordinal) || TempExtensions.Contains(Path.GetExtension(name));
}
