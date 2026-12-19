using System.Windows;
using System.Windows.Controls;
using DiskUsageInfo.App.ViewModels;

namespace DiskUsageInfo.App;

/// <summary>
/// 整理候補リストの行スタイル。グループ行は GroupRow（全幅ヘッダー）、項目行はテーマの GridView 行スタイル。
/// Fluent テーマは ListView の View が GridView のとき ItemContainerStyle をトリガーで設定するので、
/// ListView 側で ItemContainerStyle="{x:Null}" にしてこのセレクターを有効にし、項目行の既定スタイルはここで実行時に引く。
/// </summary>
public sealed class GroupRowStyleSelector : StyleSelector
{
    public Style? GroupRow { get; set; }

    public override Style? SelectStyle(object item, DependencyObject container)
        => item is CleanupGroupViewModel
            ? GroupRow
            : (Style?)((FrameworkElement)container).TryFindResource(GridView.GridViewItemContainerStyleKey);
}
