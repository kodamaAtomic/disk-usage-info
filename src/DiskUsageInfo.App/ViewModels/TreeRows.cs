using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.ViewModels;

/// <summary>
/// 展開状態に応じた可視行の平坦なリスト（ListView + GridView でツリーを表示するため）。
/// 行の IsExpanded が変わると、その直後に子孫行をまとめて挿入 / 削除する。
/// </summary>
public sealed class TreeRows : BulkObservableCollection<NodeViewModel>
{
    public NodeViewModel? Root { get; private set; }

    /// <summary>ルートを差し替え、第1階層まで展開した状態で並べ直す。null で空にする。</summary>
    public NodeViewModel? SetRoot(FsNode? root)
    {
        Root = root is null ? null : new NodeViewModel(root, null, this);
        ReplaceAll(Root is null ? [] : [Root]);
        if (Root is not null) Root.IsExpanded = true;
        return Root;
    }

    internal void OnExpandedChanged(NodeViewModel node)
    {
        var index = IndexOf(node); // ponytail: O(n)。数万行で気になったら辞書で索引
        if (index < 0) return;     // 祖先が折りたたまれて非表示の行。次に表示されるとき Visible が拾う
        if (node.IsExpanded)
        {
            InsertRange(index + 1, Visible(node));
        }
        else
        {
            var end = index + 1;
            while (end < Count && this[end].Level > node.Level) end++;
            RemoveRange(index + 1, end - index - 1);
        }
    }

    /// <summary>node の可視な子孫（展開済みの子はその配下も）を上から順に。</summary>
    private static IEnumerable<NodeViewModel> Visible(NodeViewModel node)
    {
        foreach (var child in node.Children)
        {
            yield return child;
            if (child.IsExpanded)
                foreach (var d in Visible(child)) yield return d;
        }
    }
}
