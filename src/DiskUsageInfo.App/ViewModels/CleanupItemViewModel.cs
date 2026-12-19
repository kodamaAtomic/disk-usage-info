using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.ViewModels;

public sealed class CleanupItemViewModel : ObservableObject
{
    private bool _isChecked;

    public CleanupItemViewModel(FsNode node, bool isKeep = false, string groupLabel = "")
    {
        Node = node;
        IsKeep = isKeep;
        Name = groupLabel.Length == 0 ? node.Name : $"{groupLabel} {(isKeep ? "[保持] " : "")}{node.Name}";
    }

    public FsNode Node { get; }
    // パス文字列は表示された行と削除対象の分だけ都度組み立てる（数十万件を一括生成すると秒単位で止まる）
    public string FullPath => Node.FullPath;
    /// <summary>名前列。重複はグループ番号と [保持] を前置する。</summary>
    public string Name { get; }
    /// <summary>場所列（親フォルダのフルパス）。</summary>
    public string Folder => Node.Parent?.FullPath ?? "";
    public string SizeText => SizeFormat.Format(Node.Size);
    public string LastWriteText => Node.LastWriteUtc.ToLocalTime().ToString("yyyy/MM/dd");
    /// <summary>重複グループの先頭（最新）。削除対象にしない。</summary>
    public bool IsKeep { get; }
    public bool CanCheck => !IsKeep;
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}
