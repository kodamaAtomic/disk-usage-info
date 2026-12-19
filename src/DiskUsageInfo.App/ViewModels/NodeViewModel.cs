using System.Windows;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.ViewModels;

/// <summary>ツリーの1行。Children は最初にアクセスされたときに生成する。展開状態の変化は owner に通知する。</summary>
public sealed class NodeViewModel(FsNode node, NodeViewModel? parent, TreeRows owner) : ObservableObject
{
    private IReadOnlyList<NodeViewModel>? _children;
    private bool _isExpanded;

    public FsNode Node { get; } = node;
    public NodeViewModel? Parent { get; } = parent;
    public int Level { get; } = parent is null ? 0 : parent.Level + 1;
    public Thickness Indent => new(Level * 16, 0, 0, 0);
    public string Name => Node.Name;
    public string FullPath => Node.FullPath;
    public bool HasChildren => Node.Children is { Count: > 0 };
    /// <summary>Segoe MDL2 Assets: リンク / フォルダ / ファイル</summary>
    public string Glyph => Node.IsLink ? "\uE71B" : Node.IsDirectory ? "\uE8D5" : "\uE7C3";
    public string SizeText => SizeFormat.Format(Node.Size);
    public double Percent => Node.Parent is { Size: > 0 } p ? 100.0 * Node.Size / p.Size : 100;
    public string PercentText => $"{Percent:0.#}%";
    public string CountText => Node.IsDirectory ? Node.FileCount.ToString("N0") : "";
    public string LastWriteText => Node.LastWriteUtc.ToLocalTime().ToString("yyyy/MM/dd");
    public string Badge => CleanupLabels.Badge(Node.Cleanup);

    /// <summary>スキャン中は Node.Children が未整列でサイズも増え続けるので、読んだ時点のサイズで並べる。</summary>
    public IReadOnlyList<NodeViewModel> Children
        => _children ??= (Node.Children ?? [])
            .OrderByDescending(c => c.Size).ThenBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => new NodeViewModel(c, this, owner)).ToList();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value)) owner.OnExpandedChanged(this);
        }
    }

    /// <summary>target までの経路を展開し、target の ViewModel を返す。配下に無ければ null。</summary>
    public NodeViewModel? Reveal(FsNode target)
    {
        var chain = new Stack<FsNode>();
        for (var n = target; n is not null && n != Node; n = n.Parent) chain.Push(n);
        var vm = this;
        while (chain.Count > 0)
        {
            var next = chain.Pop();
            vm.IsExpanded = true;
            var child = vm.Children.FirstOrDefault(c => c.Node == next);
            if (child is null) return null;
            vm = child;
        }
        return vm;
    }
}
