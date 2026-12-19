using System.Security.Cryptography;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Duplicates;

/// <summary>内容が同一のファイル群。Files は LastWriteUtc 降順（先頭が「保持」候補）。</summary>
public sealed record DuplicateGroup(long FileSize, IReadOnlyList<FsNode> Files);

/// <summary>
/// サイズ → 先頭 64 KB の SHA-256 → 全体の SHA-256 の3段階で重複を絞り込む。
/// ponytail: ハッシュは逐次実行。遅ければ Parallel.ForEach でグループ単位に並列化する。
/// </summary>
public sealed class DuplicateFinder
{
    private const int HeadBytes = 64 * 1024;

    public long MinFileSize { get; init; } = 1L << 20;

    public Task<IReadOnlyList<DuplicateGroup>> FindAsync(FsNode root, IProgress<int>? progress, CancellationToken ct)
        => Task.Run(() => Find(root, progress, ct), ct);

    private IReadOnlyList<DuplicateGroup> Find(FsNode root, IProgress<int>? progress, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<FsNode>>();
        Collect(root, bySize);

        int hashed = 0;
        var result = new List<DuplicateGroup>();
        foreach (var (size, files) in bySize)
        {
            if (files.Count < 2) continue;
            foreach (var headGroup in GroupByHash(files, HeadBytes, ref hashed, progress, ct))
            {
                foreach (var fullGroup in GroupByHash(headGroup, null, ref hashed, progress, ct))
                {
                    fullGroup.Sort(static (a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));
                    result.Add(new DuplicateGroup(size, fullGroup));
                }
            }
        }
        result.Sort(static (a, b) => b.FileSize.CompareTo(a.FileSize));
        return result;
    }

    private void Collect(FsNode node, Dictionary<long, List<FsNode>> bySize)
    {
        if (node.Children is null)
        {
            if (node.Size < MinFileSize || node.IsCloudPlaceholder) return;
            if (!bySize.TryGetValue(node.Size, out var list)) bySize[node.Size] = list = new List<FsNode>();
            list.Add(node);
            return;
        }
        foreach (var child in node.Children) Collect(child, bySize);
    }

    /// <summary>headBytes が null なら全体をハッシュする。読めないファイルは除外。2件以上のグループのみ返す。</summary>
    private static List<List<FsNode>> GroupByHash(List<FsNode> files, int? headBytes, ref int hashed,
                                                  IProgress<int>? progress, CancellationToken ct)
    {
        var groups = new Dictionary<string, List<FsNode>>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var key = TryHash(f.FullPath, headBytes);
            progress?.Report(++hashed);
            if (key is null) continue;
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new List<FsNode>();
            g.Add(f);
        }
        return groups.Values.Where(g => g.Count >= 2).ToList();
    }

    private static string? TryHash(string path, int? headBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
            if (headBytes is null) return Convert.ToHexString(SHA256.HashData(fs));
            var buffer = new byte[headBytes.Value];
            int read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, read)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
