namespace DiskUsageInfo.App.ViewModels;

/// <summary>
/// 整理候補ペインの平坦な行リスト。グループ行（CleanupGroupViewModel）の直後に、展開中ならその項目が並ぶ。
/// グループ化した ListView（GroupStyle）の階層仮想化は数十万件でフォーカス移動やスクロールが数秒固まるため使わない。
/// </summary>
public sealed class CleanupRows : BulkObservableCollection<object>
{
    public void SetGroups(IReadOnlyList<CleanupGroupViewModel> groups)
    {
        foreach (var g in groups) g.Owner = this;
        ReplaceAll(groups.SelectMany(Rows));

        static IEnumerable<object> Rows(CleanupGroupViewModel g)
        {
            yield return g;
            if (!g.IsExpanded) yield break;
            foreach (var item in g.Items) yield return item;
        }
    }

    internal void OnExpandedChanged(CleanupGroupViewModel group)
    {
        var index = IndexOf(group);
        if (index < 0) return;
        if (group.IsExpanded) InsertRange(index + 1, group.Items);
        else RemoveRange(index + 1, group.Items.Count);
    }
}
