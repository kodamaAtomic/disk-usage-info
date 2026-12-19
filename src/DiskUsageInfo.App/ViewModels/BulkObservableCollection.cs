using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DiskUsageInfo.App.ViewModels;

/// <summary>
/// まとめて挿入 / 削除し、通知は Reset 1 回にする ObservableCollection。
/// WPF は Range の Add/Remove 通知を受け付けず、1 件ずつ通知すると数万行で UI が固まる。
/// Reset でも仮想化された ListView は可視分のコンテナしか作り直さない。
/// </summary>
public class BulkObservableCollection<T> : ObservableCollection<T>
{
    protected void InsertRange(int index, IEnumerable<T> items)
    {
        CheckReentrancy();
        ((List<T>)Items).InsertRange(index, items);
        RaiseReset();
    }

    protected void RemoveRange(int index, int count)
    {
        CheckReentrancy();
        ((List<T>)Items).RemoveRange(index, count);
        RaiseReset();
    }

    protected void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        var list = (List<T>)Items;
        list.Clear();
        list.AddRange(items);
        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
