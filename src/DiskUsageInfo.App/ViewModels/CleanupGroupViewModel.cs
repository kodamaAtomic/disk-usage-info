using System.ComponentModel;
using DiskUsageInfo.Core.Cleanup;

namespace DiskUsageInfo.App.ViewModels;

public sealed class CleanupGroupViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _bulkUpdate;

    public CleanupGroupViewModel(CleanupCategory category, IEnumerable<CleanupItemViewModel> items)
    {
        Category = category;
        Items = items.ToList();
        TotalSize = Items.Where(i => !i.IsKeep).Sum(i => i.Node.Size);
        foreach (var item in Items) item.PropertyChanged += OnItemChanged;
    }

    public CleanupCategory Category { get; }
    public IReadOnlyList<CleanupItemViewModel> Items { get; }
    /// <summary>削除で空く合計（保持項目を除く）。</summary>
    public long TotalSize { get; }
    public string Header => $"{CleanupLabels.Title(Category)}  {SizeFormat.Format(TotalSize)}  ({Items.Count:N0} 件, 安全度: {CleanupLabels.Safety(Category)})";
    /// <summary>表示先の行リスト。展開 / 折りたたみで項目行を出し入れしてもらう。</summary>
    internal CleanupRows? Owner { get; set; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value)) Owner?.OnExpandedChanged(this);
        }
    }

    /// <summary>全選択 / 全解除。一部だけ選択中は null（不確定表示）。</summary>
    public bool? IsChecked
    {
        get
        {
            int checkable = 0, on = 0;
            foreach (var i in Items)
            {
                if (i.IsKeep) continue;
                checkable++;
                if (i.IsChecked) on++;
            }
            return on == 0 ? false : on == checkable ? true : null;
        }
        set
        {
            _bulkUpdate = true;
            foreach (var i in Items) if (!i.IsKeep) i.IsChecked = value == true;
            _bulkUpdate = false;
            OnPropertyChanged();
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_bulkUpdate && e.PropertyName == nameof(CleanupItemViewModel.IsChecked)) OnPropertyChanged(nameof(IsChecked));
    }
}
