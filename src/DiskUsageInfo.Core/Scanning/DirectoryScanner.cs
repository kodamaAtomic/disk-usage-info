using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.ExceptionServices;

namespace DiskUsageInfo.Core.Scanning;

/// <summary>Root はスキャン中のツリー。サイズは列挙済みの分だけ祖先へ足し込まれていく（並べ替えは完了時）。</summary>
public readonly record struct ScanProgress(long FileCount, long TotalBytes, int AccessDeniedCount, FsNode Root);

/// <summary>
/// ディレクトリツリーを並列にスキャンして FsNode ツリーを返す。
/// ワーカー N 本がディレクトリ待ち行列を消費し、各ディレクトリの直下のみ列挙する。
/// リンク（シンボリックリンク・ジャンクション）は辿らず、アクセス拒否は AccessDenied を付けて続行する。
/// </summary>
public sealed class DirectoryScanner
{
    // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: OneDrive 等のオンデマンドファイル(.NET の enum に名前が無い)
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// NtQueryDirectoryFile に渡すバッファ（バイト）。大きなフォルダでの呼び出し回数を減らす。
    /// 実測（C:\ 387 万件、NVMe）: .NET 既定の 4 KB → 64 KB で 297 秒 → 176 秒。それ以上は効果が薄い。
    /// </summary>
    public int EnumerationBufferSize { get; init; } = 64 * 1024;

    private EnumerationOptions CreateOptions() => new()
    {
        AttributesToSkip = 0,          // 既定は Hidden|System をスキップするので明示的に 0
        IgnoreInaccessible = false,    // アクセス拒否を例外で受け取り AccessDenied を付ける
        RecurseSubdirectories = false, // 再帰は自前
        BufferSize = EnumerationBufferSize,
    };

    private sealed class Counters
    {
        public int Denied;
        public int Pending;
    }

    public async Task<FsNode> ScanAsync(string rootPath, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        rootPath = Path.GetFullPath(rootPath);
        var info = new DirectoryInfo(rootPath);
        if (!info.Exists) throw new DirectoryNotFoundException($"ディレクトリが見つかりません: {rootPath}");
        var root = new FsNode(rootPath, null, true, 0, info.Attributes, info.LastWriteTimeUtc, info.LastAccessTimeUtc);

        var c = new Counters { Pending = 1 };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var queue = new BlockingCollection<FsNode>();
        queue.Add(root);

        var timer = progress is null ? null : new Timer(
            _ => progress.Report(new ScanProgress(root.FileCount, root.Size, Volatile.Read(ref c.Denied), root)),
            null, 200, 200);

        var options = CreateOptions();
        var workers = new Task[Math.Max(1, MaxDegreeOfParallelism)];
        for (int i = 0; i < workers.Length; i++)
        {
            workers[i] = Task.Run(() =>
            {
                try
                {
                    foreach (var dir in queue.GetConsumingEnumerable(cts.Token))
                    {
                        var subdirs = ScanOneLevel(dir, c, options);
                        Interlocked.Add(ref c.Pending, subdirs.Count);
                        foreach (var d in subdirs) queue.Add(d);
                        if (Interlocked.Decrement(ref c.Pending) == 0) queue.CompleteAdding();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    cts.Cancel(); // 他のワーカーが待ち続けないようにする
                    throw;
                }
            }, cts.Token);
        }

        var all = Task.WhenAll(workers);
        try
        {
            await all.ConfigureAwait(false);
        }
        catch
        {
            if (timer is not null) await timer.DisposeAsync().ConfigureAwait(false);
            var real = all.Exception?.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException);
            if (real is not null) ExceptionDispatchInfo.Throw(real);
            throw;
        }

        if (timer is not null) await timer.DisposeAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        Aggregate(root);
        progress?.Report(new ScanProgress(root.FileCount, root.Size, c.Denied, root));
        return root;
    }

    /// <summary>dir の直下を列挙して子ノードを作り、再帰対象のサブディレクトリを返す。</summary>
    private static List<FsNode> ScanOneLevel(FsNode dir, Counters c, EnumerationOptions options)
    {
        var children = new List<FsNode>();
        var subdirs = new List<FsNode>();
        long bytes = 0;
        int files = 0;
        try
        {
            var entries = new FileSystemEnumerable<FsNode>(dir.FullPath, (ref FileSystemEntry e) => ToNode(ref e, dir), options);
            foreach (var node in entries)
            {
                children.Add(node);
                if (node.IsDirectory)
                {
                    if (!node.IsLink) subdirs.Add(node);
                }
                else
                {
                    files++;
                    bytes += node.Size;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            dir.AccessDenied = true;
            Interlocked.Increment(ref c.Denied);
        }
        dir.Children = children; // 列挙し終えてから公開する
        dir.AddToSelfAndAncestors(bytes, files);
        return subdirs;
    }

    private static FsNode ToNode(ref FileSystemEntry entry, FsNode parent)
    {
        var attrs = entry.Attributes;
        bool cloud = (attrs & (RecallOnDataAccess | FileAttributes.Offline)) != 0;
        bool isDir = entry.IsDirectory;
        long size = isDir || cloud ? 0 : entry.Length;
        // リパースポイントのうち、LinkTarget が取れるもの（シンボリックリンク・ジャンクション）だけをリンク扱いにする。
        // OneDrive 等のクラウド同期ルートやプレースホルダもリパースポイントだが LinkTarget は null なので通常のエントリとして扱う。
        bool isLink = (attrs & FileAttributes.ReparsePoint) != 0 && IsLinkEntry(ref entry);
        return new FsNode(entry.FileName.ToString(), parent, isDir, size, attrs,
            entry.LastWriteTimeUtc.UtcDateTime, entry.LastAccessTimeUtc.UtcDateTime, cloud, isLink);
    }

    /// <summary>LinkTarget が読めないリパースポイントはリンク扱い（辿らない・候補にしない）に倒し、ディレクトリ全体を巻き込まない。</summary>
    private static bool IsLinkEntry(ref FileSystemEntry entry)
    {
        try
        {
            return entry.ToFileSystemInfo().LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>ボトムアップに LastWriteUtc を確定し、Children をサイズ降順にする（Size / FileCount はスキャン中に足し込み済み）。</summary>
    private static void Aggregate(FsNode dir)
    {
        var last = dir.LastWriteUtc;
        foreach (var child in dir.Children!)
        {
            if (child.IsDirectory) Aggregate(child);
            if (child.LastWriteUtc > last) last = child.LastWriteUtc;
        }
        dir.LastWriteUtc = last;
        // UI が古い一覧を読んでいる最中かもしれないので、その場で並べ替えずに並べ替えた複製へ差し替える
        var sorted = new List<FsNode>(dir.Children);
        sorted.Sort(static (a, b) =>
        {
            int bySize = b.Size.CompareTo(a.Size);
            return bySize != 0 ? bySize : string.CompareOrdinal(a.Name, b.Name);
        });
        dir.Children = sorted;
    }
}
