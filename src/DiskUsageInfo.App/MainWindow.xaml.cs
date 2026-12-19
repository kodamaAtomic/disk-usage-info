using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiskUsageInfo.App.Services;
using DiskUsageInfo.App.ViewModels;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private FsNode? _scrolledTo;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.TreeChanged += (_, _) => Sunburst.Refresh();
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = _vm.SelectedPath };
        if (dlg.ShowDialog(this) == true) _vm.SelectedPath = dlg.FolderName;
    }

    private void StaleDays_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private void CleanupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (((ListBox)sender).SelectedItem is CleanupItemViewModel item) _vm.SelectedNode = item.Node;
    }

    private void Tree_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tree.SelectedItem is not NodeViewModel item) return;
        // 描き直し（スキャン中は毎秒）で同じノードの行が選び直されただけなら、ユーザーのスクロール位置を保つ
        if (item.Node != _scrolledTo)
        {
            _scrolledTo = item.Node;
            Tree.ScrollIntoView(item);
        }
        // キー操作中は次の ↑↓ が新しい行から続くようにフォーカスも移す（他の入力欄からは奪わない）
        if (Tree.IsKeyboardFocusWithin && Tree.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c) c.Focus();
    }

    /// <summary>→ 展開、← 折りたたみ（折りたたみ済みなら親へ）、Enter でサンバーストの中心にする。</summary>
    private void Tree_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.SelectedRow is not { } row) return;
        switch (e.Key)
        {
            case Key.Right when row.HasChildren: row.IsExpanded = true; break;
            case Key.Left when row.IsExpanded: row.IsExpanded = false; break;
            case Key.Left when row.Parent is not null: _vm.SelectedRow = row.Parent; break;
            case Key.Enter: ShowInSunburst(row); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Tree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedRow is { } row) ShowInSunburst(row);
    }

    // シェブロンのダブルクリックは 2 回のトグルで打ち消し合うので、行のダブルクリックまで伝えない
    private void Chevron_MouseDoubleClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void ShowInSunburst(NodeViewModel row)
    {
        if (row.HasChildren) _vm.DisplayRoot = row.Node; // SunburstControl と同じ条件
    }

    private void Breadcrumb_Click(object sender, RoutedEventArgs e)
        => _vm.DisplayRoot = (Core.Scanning.FsNode)((Button)sender).Tag;

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var target = _vm.CheckedItems.FirstOrDefault()?.FullPath ?? _vm.SelectedNode?.FullPath;
        if (target is null)
        {
            MessageBox.Show(this, "項目を選択してください。", "エクスプローラーで開く");
            return;
        }
        ShellOpen.RevealInExplorer(target);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanModify) return;
        // スキャンのルート（親なし）はごみ箱へ送らない（Detach できないため）
        var items = _vm.CheckedItems.Where(i => i.Node.Parent is not null).ToList();
        if (items.Count == 0)
        {
            MessageBox.Show(this, "ごみ箱へ移動する項目にチェックを入れてください。", "ごみ箱へ移動");
            return;
        }
        var total = SizeFormat.Format(items.Sum(i => i.Node.Size));
        var answer = MessageBox.Show(this,
            $"{items.Count:N0} 件、合計 {total} をごみ箱へ移動します。よろしいですか？",
            "確認", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;

        // 深いパスから先に消す（親子を両方チェックした場合に子が「見つからない」にならないように）
        var byPath = items.ToDictionary(i => i.FullPath, i => i.Node);
        var paths = byPath.Keys.OrderByDescending(p => p.Length).ToList();

        _vm.IsDeleting = true;
        _vm.ProgressText = $"ごみ箱へ移動中: {paths.Count:N0} 件";
        IReadOnlyList<(string Path, string? Error)> results;
        try
        {
            results = await Task.Run(() => RecycleBin.Send(paths));
        }
        finally
        {
            _vm.IsDeleting = false;
        }

        await _vm.RemoveDeletedAsync(results.Where(r => r.Error is null).Select(r => byPath[r.Path]));

        var failed = results.Where(r => r.Error is not null).ToList();
        if (failed.Count > 0)
        {
            MessageBox.Show(this,
                "移動できなかった項目:\n" + string.Join("\n", failed.Select(f => $"{f.Path}: {f.Error}")),
                "エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
