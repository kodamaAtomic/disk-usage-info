using System.Diagnostics;
using System.IO;
using DiskUsageInfo.Core.Cleanup;
using DiskUsageInfo.Core.Duplicates;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly DirectoryScanner _scanner = new();
    private readonly KnownLocations _known = KnownLocations.CreateDefault();
    private readonly SemaphoreSlim _analysisLock = new(1, 1);
    private readonly DuplicateFinder _dupFinder = new();
    private CancellationTokenSource? _cts;
    private FsNode? _root;
    private IReadOnlyList<DuplicateGroup> _duplicates = [];
    private string _selectedPath;
    private bool _isScanning;
    private bool _isFindingDuplicates;
    private string _progressText = "";
    private int _accessDeniedCount;
    private FsNode? _displayRoot;
    private FsNode? _selectedNode;
    private NodeViewModel? _selectedRow;
    private int _staleDays = 365;
    private bool _highlightCleanup;
    private int _analysisDepth;
    private bool _isAnalyzing;
    private bool _isDeleting;
    private IReadOnlyList<CleanupGroupViewModel> _cleanupGroups = [];

    public MainViewModel()
    {
        Drives = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => d.Name)
            .ToList();
        _selectedPath = Drives.FirstOrDefault() ?? @"C:\";
        ScanCommand = new RelayCommand(async () => await ScanAsync(), () => !IsScanning);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsScanning);
        FindDuplicatesCommand = new RelayCommand(async () => await FindDuplicatesAsync(), () => CanModify);
    }

    public IReadOnlyList<string> Drives { get; }
    public string SelectedPath { get => _selectedPath; set => SetProperty(ref _selectedPath, value); }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (!SetProperty(ref _isScanning, value)) return;
            ScanCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
            RaiseBusyChanged();
        }
    }

    public string ProgressText { get => _progressText; set => SetProperty(ref _progressText, value); }
    public int AccessDeniedCount { get => _accessDeniedCount; private set => SetProperty(ref _accessDeniedCount, value); }

    /// <summary>この日数より前に更新されたものを「長期未使用」とする。変更すると再判定する。</summary>
    public int StaleDays
    {
        get => _staleDays;
        set
        {
            if (SetProperty(ref _staleDays, Math.Max(0, value))) RunReanalyze();
        }
    }

    // async void: 判定中の例外は握りつぶさず DispatcherUnhandledException に届ける(コマンドと同じ扱い)
    private async void RunReanalyze() => await ReanalyzeAsync();

    public bool HighlightCleanup { get => _highlightCleanup; set => SetProperty(ref _highlightCleanup, value); }

    /// <summary>整理候補ペインの行（グループ行 + 展開中グループの項目行）。</summary>
    public CleanupRows CleanupRows { get; } = new();

    /// <summary>サイズ（スキャン中）や判定結果（Cleanup）が変わった。サンバーストの再描画に使う。</summary>
    public event EventHandler? TreeChanged;

    /// <summary>ツリーの可視行（展開状態に応じて増減する）。</summary>
    public TreeRows Rows { get; } = new();

    /// <summary>ツリーで選択中の行。ListView とバインドする。</summary>
    public NodeViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            // 行が消えた（折りたたみ / 再構築）ときの null は共有選択に伝えない
            if (SetProperty(ref _selectedRow, value) && value is not null) SelectedNode = value.Node;
        }
    }

    /// <summary>サンバーストの中心ノード。</summary>
    public FsNode? DisplayRoot
    {
        get => _displayRoot;
        set
        {
            if (SetProperty(ref _displayRoot, value)) OnPropertyChanged(nameof(Breadcrumbs));
        }
    }

    public IReadOnlyList<FsNode> Breadcrumbs
    {
        get
        {
            var list = new List<FsNode>();
            for (var n = DisplayRoot; n is not null; n = n.Parent) list.Add(n);
            list.Reverse();
            return list;
        }
    }

    /// <summary>3ペインで共有する選択ノード。設定するとツリー側の経路を展開して選択する。</summary>
    public FsNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value)) SelectedRow = value is null ? null : Rows.Root?.Reveal(value);
        }
    }

    public RelayCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand FindDuplicatesCommand { get; }

    public bool IsFindingDuplicates
    {
        get => _isFindingDuplicates;
        private set
        {
            if (SetProperty(ref _isFindingDuplicates, value)) RaiseBusyChanged();
        }
    }

    /// <summary>整理判定が背景で走っている(重なった呼び出しは深さで数える)。</summary>
    public bool IsAnalyzing
    {
        get => _isAnalyzing;
        private set
        {
            if (SetProperty(ref _isAnalyzing, value)) RaiseBusyChanged();
        }
    }

    /// <summary>ごみ箱移動の実行中。Window 側が設定する。</summary>
    public bool IsDeleting
    {
        get => _isDeleting;
        set
        {
            if (SetProperty(ref _isDeleting, value)) RaiseBusyChanged();
        }
    }

    /// <summary>ツリー構造を変更してよいか。スキャン・判定・重複検出・削除のどれかが走っていれば false。</summary>
    public bool CanModify => _root is not null && !IsScanning && !IsAnalyzing && !IsFindingDuplicates && !IsDeleting;

    private void RaiseBusyChanged()
    {
        OnPropertyChanged(nameof(CanModify));
        FindDuplicatesCommand.RaiseCanExecuteChanged();
    }

    public async Task FindDuplicatesAsync()
    {
        var root = _root;
        if (root is null || IsFindingDuplicates) return;
        IsFindingDuplicates = true;
        var progress = new Progress<int>(n => ProgressText = $"重複検出中: {n:N0} 件ハッシュ計算済み");
        try
        {
            var groups = await _dupFinder.FindAsync(root, progress, CancellationToken.None);
            if (root != _root) return; // 途中で再スキャンされた
            _duplicates = groups;
            ApplyDuplicateMarks();
            var cleanup = await BuildCleanupGroupsAsync(root);
            if (root != _root) return;
            ApplyCleanupGroups(cleanup);
            RebuildTree();
            TreeChanged?.Invoke(this, EventArgs.Empty);
            ProgressText = $"重複: {groups.Count:N0} グループ / {SizeFormat.Format(groups.Sum(g => g.FileSize * (g.Files.Count - 1)))} 削減可能";
        }
        finally
        {
            IsFindingDuplicates = false;
        }
    }

    public async Task ScanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        ClearResults();
        AccessDeniedCount = 0;
        _cts = new CancellationTokenSource();
        bool done = false;
        var sinceRefresh = Stopwatch.StartNew();
        var progress = new Progress<ScanProgress>(p =>
        {
            if (done) return; // 完了・中止の後に届いた通知で途中のツリーに戻さない
            ProgressText = $"{p.FileCount:N0} 件 / {SizeFormat.Format(p.TotalBytes)}";
            AccessDeniedCount = p.AccessDeniedCount;
            if (Rows.Root is not null && sinceRefresh.ElapsedMilliseconds < 1000) return;
            sinceRefresh.Restart();
            ShowScanning(p.Root);
        });
        try
        {
            var root = await _scanner.ScanAsync(SelectedPath, progress, _cts.Token);
            done = true;
            _root = root;
            OnPropertyChanged(nameof(CanModify));
            await ReanalyzeAsync();
            DisplayRoot ??= root; // スキャン中に移動した中心はそのまま
            ProgressText = $"完了: {root.FileCount:N0} 件 / {SizeFormat.Format(root.Size)}";
        }
        catch (OperationCanceledException)
        {
            ClearResults();
            ProgressText = "中止しました";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ClearResults();
            ProgressText = ex.Message;
        }
        finally
        {
            done = true;
            _cts.Dispose();
            _cts = null;
            IsScanning = false;
        }
    }

    private void ClearResults()
    {
        _root = null;
        Rows.SetRoot(null);
        _cleanupGroups = [];
        CleanupRows.SetGroups(_cleanupGroups);
        _duplicates = [];
        DisplayRoot = null;
        SelectedNode = null;
    }

    /// <summary>スキャン中のツリーを表示する。展開状態・選択・サンバーストの中心は引き継ぐ。</summary>
    private void ShowScanning(FsNode root)
    {
        RebuildTree(root);
        DisplayRoot ??= root;
        TreeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>ツリーの ViewModel を作り直し、展開状態と選択を引き継ぐ（判定・削除後の更新用）。</summary>
    private void RebuildTree() => RebuildTree(_root);

    private void RebuildTree(FsNode? tree)
    {
        var expanded = Rows.Where(r => r.IsExpanded).Select(r => r.Node).ToList(); // 上から順なので親が先に展開される
        var root = Rows.SetRoot(tree);
        foreach (var n in expanded)
            if (root?.Reveal(n) is { } vm) vm.IsExpanded = true; // 削除済みノードは Reveal が null
        SelectedRow = SelectedNode is { } sel ? root?.Reveal(sel) : null;
    }

    /// <summary>整理判定をやり直し、ツリー・整理候補・サンバーストを更新する。判定と候補 VM の組み立ては背景スレッドで行う。</summary>
    public async Task ReanalyzeAsync()
    {
        var root = _root;
        if (root is null) return;
        var days = StaleDays;
        _analysisDepth++;
        IsAnalyzing = true;
        List<CleanupGroupViewModel> groups;
        try
        {
            await _analysisLock.WaitAsync();
            try
            {
                groups = await Task.Run(() =>
                {
                    CleanupAnalyzer.Analyze(root, TimeSpan.FromDays(days), DateTime.UtcNow, _known);
                    ApplyDuplicateMarks();
                    return BuildCleanupGroups(root);
                });
            }
            finally
            {
                _analysisLock.Release();
            }
        }
        finally
        {
            if (--_analysisDepth == 0) IsAnalyzing = false;
        }
        if (root != _root || days != StaleDays) return; // 古い結果は捨てる
        ApplyCleanupGroups(groups);
        RebuildTree();
        TreeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Analyze は Cleanup を全部リセットするので、重複マークを付け直す（他カテゴリは上書きしない）。</summary>
    private void ApplyDuplicateMarks()
    {
        foreach (var g in _duplicates)
            foreach (var f in g.Files)
                if (f.Cleanup == CleanupCategory.None) f.Cleanup = CleanupCategory.Duplicate;
    }

    /// <summary>ツリーを走査して整理候補の VM を組み立てる（数十万件になるので UI スレッドでは呼ばない）。</summary>
    private List<CleanupGroupViewModel> BuildCleanupGroups(FsNode root)
    {
        var groups = new List<CleanupGroupViewModel>();
        var buckets = new Dictionary<CleanupCategory, List<FsNode>>();
        Collect(root, buckets);
        foreach (var cat in new[] { CleanupCategory.TempCache, CleanupCategory.Regenerable, CleanupCategory.TempExtension, CleanupCategory.Stale })
        {
            if (!buckets.TryGetValue(cat, out var nodes)) continue;
            groups.Add(new CleanupGroupViewModel(cat, nodes.OrderByDescending(n => n.Size).Select(n => new CleanupItemViewModel(n))));
        }
        if (_duplicates.Count > 0) groups.Add(BuildDuplicateGroup());
        return groups;
    }

    /// <summary>背景スレッドで BuildCleanupGroups する。ツリーを変更する判定・削除とは排他。</summary>
    private async Task<List<CleanupGroupViewModel>> BuildCleanupGroupsAsync(FsNode root)
    {
        await _analysisLock.WaitAsync();
        try
        {
            return await Task.Run(() => BuildCleanupGroups(root));
        }
        finally
        {
            _analysisLock.Release();
        }
    }

    private void ApplyCleanupGroups(List<CleanupGroupViewModel> groups)
    {
        _cleanupGroups = groups;
        CleanupRows.SetGroups(groups);
    }

    /// <summary>該当ノードを集める。該当したノードの配下には入らない（Duplicate は別扱い）。</summary>
    private static void Collect(FsNode node, Dictionary<CleanupCategory, List<FsNode>> buckets)
    {
        if (node.Cleanup is not CleanupCategory.None and not CleanupCategory.Duplicate)
        {
            if (!buckets.TryGetValue(node.Cleanup, out var list)) buckets[node.Cleanup] = list = new List<FsNode>();
            list.Add(node);
            return;
        }
        if (node.Children is null) return;
        foreach (var child in node.Children) Collect(child, buckets);
    }

    private CleanupGroupViewModel BuildDuplicateGroup()
    {
        var items = new List<CleanupItemViewModel>();
        int index = 0;
        foreach (var g in _duplicates)
        {
            index++;
            var label = $"#{index} ({g.Files.Count} 件 × {SizeFormat.Format(g.FileSize)})";
            for (int k = 0; k < g.Files.Count; k++)
                items.Add(new CleanupItemViewModel(g.Files[k], isKeep: k == 0, groupLabel: label));
        }
        return new CleanupGroupViewModel(CleanupCategory.Duplicate, items);
    }

    /// <summary>チェック済みで保持でない項目。同じノードが複数グループにあれば1つにまとめる。</summary>
    public IReadOnlyList<CleanupItemViewModel> CheckedItems
        => _cleanupGroups.SelectMany(g => g.Items).Where(i => i.IsChecked && !i.IsKeep).DistinctBy(i => i.Node).ToList();

    /// <summary>ごみ箱へ送れたノードをツリーから外し、各ペインを更新する。再スキャンはしない。</summary>
    public async Task RemoveDeletedAsync(IEnumerable<FsNode> nodes)
    {
        // ルート（親なし）は Detach できないので除外する
        var deleted = new HashSet<FsNode>(nodes.Where(n => n.Parent is not null));
        if (deleted.Count == 0) return;

        await _analysisLock.WaitAsync(); // 背景の判定と排他
        try
        {
            // 祖先も削除対象なら、その祖先の Detach で配下ごとツリーから外れるのでスキップ（二重減算防止・順序非依存）
            foreach (var n in deleted)
                if (!Ancestors(n).Skip(1).Any(deleted.Contains)) n.Detach();
        }
        finally
        {
            _analysisLock.Release();
        }

        _duplicates = _duplicates
            .Select(g => new DuplicateGroup(g.FileSize, g.Files.Where(f => !Ancestors(f).Any(deleted.Contains)).ToList()))
            .Where(g => g.Files.Count >= 2)
            .ToList();

        // 表示中心が消えた配下なら、生き残っている最も近い祖先へ移す
        var display = DisplayRoot;
        while (display is not null && Ancestors(display).Any(deleted.Contains)) display = display.Parent;
        _selectedNode = null;
        OnPropertyChanged(nameof(SelectedNode));
        DisplayRoot = display;

        var root = _root;
        if (root is null) return;
        ApplyCleanupGroups(await BuildCleanupGroupsAsync(root));
        RebuildTree();
        TreeChanged?.Invoke(this, EventArgs.Empty);
        ProgressText = $"合計: {root.FileCount:N0} 件 / {SizeFormat.Format(root.Size)}";

        static IEnumerable<FsNode> Ancestors(FsNode n)
        {
            for (var x = n; x is not null; x = x.Parent) yield return x;
        }
    }
}
