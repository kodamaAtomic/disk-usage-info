using DiskUsageInfo.Core.Cleanup;

namespace DiskUsageInfo.Core.Scanning;

/// <summary>スキャン結果のツリーノード。ディレクトリは Children を持ち、ファイルは null。</summary>
public sealed class FsNode
{
    public FsNode(string name, FsNode? parent, bool isDirectory, long size,
                  FileAttributes attributes, DateTime lastWriteUtc, DateTime lastAccessUtc,
                  bool isCloudPlaceholder = false, bool isLink = false)
    {
        Name = name;
        Parent = parent;
        Children = isDirectory ? new List<FsNode>() : null;
        Size = size;
        FileCount = isDirectory ? 0 : 1;
        Attributes = attributes;
        LastWriteUtc = lastWriteUtc;
        LastAccessUtc = lastAccessUtc;
        IsCloudPlaceholder = isCloudPlaceholder;
        IsLink = isLink;
    }

    /// <summary>ルートはスキャン対象のフルパス、それ以外はエントリ名。</summary>
    public string Name { get; }
    public FsNode? Parent { get; }
    /// <summary>サイズ降順（スキャナが集計時に並べ替える）。ファイルは null。
    /// スキャン中は列挙済みの一覧が丸ごと差し替わるだけで、公開された List は変更されない（UI が並行して読むため）。</summary>
    public List<FsNode>? Children { get; internal set; }
    public bool IsDirectory => Children is not null;
    private long _size;
    private int _fileCount;

    /// <summary>ディレクトリは配下合計（スキャン中は増え続ける）。</summary>
    public long Size { get => _size; internal set => _size = value; }
    public int FileCount { get => _fileCount; internal set => _fileCount = value; }
    /// <summary>ディレクトリは自身と配下の最大値。</summary>
    public DateTime LastWriteUtc { get; internal set; }
    /// <summary>参考値。NTFS 既定では更新されないため判定に使わない。</summary>
    public DateTime LastAccessUtc { get; }
    public FileAttributes Attributes { get; }
    public bool AccessDenied { get; internal set; }
    /// <summary>OneDrive 等のオンデマンドファイル。ディスクを消費しないためサイズ 0。</summary>
    public bool IsCloudPlaceholder { get; }
    /// <summary>シンボリックリンクまたはジャンクション。スキャナは辿らず、整理候補にもしない。</summary>
    public bool IsLink { get; }
    public CleanupCategory Cleanup { get; set; }

    public string FullPath => Parent is null ? Name : Path.Join(Parent.FullPath, Name);

    /// <summary>親から外し、祖先の Size / FileCount を減算する（削除後の更新用）。</summary>
    public void Detach()
    {
        if (Parent is null) throw new InvalidOperationException("ルートは切り離せません。");
        Parent.Children!.Remove(this);
        Parent.AddToSelfAndAncestors(-Size, -FileCount);
    }

    /// <summary>自身と祖先の Size / FileCount に加算する。スキャン中は複数のワーカーから呼ばれる。</summary>
    internal void AddToSelfAndAncestors(long bytes, int files)
    {
        for (var n = this; n is not null; n = n.Parent)
        {
            Interlocked.Add(ref n._size, bytes);
            Interlocked.Add(ref n._fileCount, files);
        }
    }
}
