using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DiskUsageInfo.App.ViewModels;
using DiskUsageInfo.Core.Cleanup;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.Controls;

/// <summary>
/// サンバースト円グラフ。Root を中心に MaxDepth 段まで、1セグメント = 1 Path で描く。
/// ディレクトリをクリックすると Root がそのノードになり、中心円をクリックすると一つ上に戻る。
/// </summary>
public sealed class SunburstControl : Canvas
{
    private const double MinSweepDeg = 0.5;

    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(
        nameof(Root), typeof(FsNode), typeof(SunburstControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SunburstControl)d).Rebuild()));

    public static readonly DependencyProperty SelectedNodeProperty = DependencyProperty.Register(
        nameof(SelectedNode), typeof(FsNode), typeof(SunburstControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SunburstControl)d).UpdateSelection()));

    public static readonly DependencyProperty MaxDepthProperty = DependencyProperty.Register(
        nameof(MaxDepth), typeof(int), typeof(SunburstControl),
        new PropertyMetadata(5, (d, _) => ((SunburstControl)d).Rebuild()));

    public static readonly DependencyProperty HighlightCleanupProperty = DependencyProperty.Register(
        nameof(HighlightCleanup), typeof(bool), typeof(SunburstControl),
        new PropertyMetadata(false, (d, _) => ((SunburstControl)d).Rebuild()));

    public FsNode? Root { get => (FsNode?)GetValue(RootProperty); set => SetValue(RootProperty, value); }
    public FsNode? SelectedNode { get => (FsNode?)GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }
    public int MaxDepth { get => (int)GetValue(MaxDepthProperty); set => SetValue(MaxDepthProperty, value); }
    public bool HighlightCleanup { get => (bool)GetValue(HighlightCleanupProperty); set => SetValue(HighlightCleanupProperty, value); }

    private readonly Dictionary<FsNode, Path> _paths = new();
    private readonly DispatcherTimer _resizeTimer;
    private Path? _selectedPath;

    public SunburstControl()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); Rebuild(); };
        SizeChanged += (_, _) => { _resizeTimer.Stop(); _resizeTimer.Start(); };
    }

    /// <summary>判定結果が変わったときなど、外部から再描画する。</summary>
    public void Refresh() => Rebuild();

    // 名前の無いセグメント（数千の Path）を UI オートメーションに出さない。UIA クライアントが接続していると、
    // 描き直しのたびに全セグメントの peer 更新で UI が数百 ms 止まる（スキャン中は毎秒）。同じ情報はツリーで読める。
    protected override AutomationPeer OnCreateAutomationPeer() => new LeafAutomationPeer(this);

    private sealed class LeafAutomationPeer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override List<AutomationPeer>? GetChildrenCore() => null;
    }

    private void Rebuild()
    {
        Children.Clear();
        _paths.Clear();
        _selectedPath = null;
        var root = Root;
        if (root is null || ActualWidth < 20 || ActualHeight < 20) return;

        double cx = ActualWidth / 2, cy = ActualHeight / 2;
        double radius = Math.Min(cx, cy) - 4;
        double r0 = radius * 0.18;
        double ring = (radius - r0) / Math.Max(1, MaxDepth);

        var center = new Ellipse
        {
            Width = r0 * 2, Height = r0 * 2,
            Fill = Brushes.WhiteSmoke, Stroke = Brushes.Gray,
            Cursor = root.Parent is null ? Cursors.Arrow : Cursors.Hand,
            ToolTip = Tip(root),
        };
        SetLeft(center, cx - r0);
        SetTop(center, cy - r0);
        center.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (root.Parent is not null) Root = root.Parent;
        };
        Children.Add(center);

        double angle = 0;
        int hueIndex = 0;
        foreach (var (child, sweep) in VisibleChildren(root, 360))
        {
            double hue = hueIndex++ * 137.508 % 360; // 黄金角で隣同士の色相を離す
            AddArc(child, 1, angle, sweep, hue, cx, cy, r0, ring);
            angle += sweep;
        }
        UpdateSelection();
    }

    private void AddArc(FsNode node, int depth, double start, double sweep, double hue,
                        double cx, double cy, double r0, double ring)
    {
        double rIn = r0 + (depth - 1) * ring, rOut = rIn + ring;
        bool dimmed = HighlightCleanup && node.Cleanup == CleanupCategory.None;
        var path = new Path
        {
            Data = BuildArc(cx, cy, rIn, rOut, start, sweep),
            Fill = dimmed ? Brushes.LightGray
                          : new SolidColorBrush(Hsv(hue, node.IsDirectory ? 0.65 - depth * 0.07 : 0.3, 0.72 + depth * 0.05)),
            Stroke = Brushes.White,
            StrokeThickness = 0.5,
            ToolTip = Tip(node),
            Cursor = Cursors.Hand,
        };
        path.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            SelectedNode = node;
            if (node.IsDirectory && node.Children!.Count > 0) Root = node;
        };
        Children.Add(path);
        _paths[node] = path;

        if (depth >= MaxDepth || node.Children is null) return;
        double angle = start;
        foreach (var (child, childSweep) in VisibleChildren(node, sweep))
        {
            AddArc(child, depth + 1, angle, childSweep, hue, cx, cy, r0, ring);
            angle += childSweep;
        }
    }

    /// <summary>
    /// dir の sweep 度を子に配分し、MinSweepDeg 以上になる子だけをサイズ降順で返す。
    /// スキャン中は子が未整列で、サイズも増え続けて親の値と一瞬ずれるため、各サイズを一度だけ読んでその合計で割る。
    /// </summary>
    private static List<(FsNode Node, double Sweep)> VisibleChildren(FsNode dir, double sweep)
    {
        var children = dir.Children!; // スキャン中に読んでも一覧は変わらない（FsNode.Children）
        var sizes = new long[children.Count];
        long total = 0;
        for (int i = 0; i < sizes.Length; i++) total += sizes[i] = children[i].Size;
        var visible = new List<(FsNode Node, double Sweep)>();
        if (total <= 0) return visible;
        for (int i = 0; i < sizes.Length; i++)
        {
            double s = sweep * sizes[i] / total;
            if (s >= MinSweepDeg) visible.Add((children[i], s));
        }
        visible.Sort(static (a, b) =>
        {
            int bySize = b.Sweep.CompareTo(a.Sweep);
            return bySize != 0 ? bySize : string.CompareOrdinal(a.Node.Name, b.Node.Name);
        });
        return visible;
    }

    private void UpdateSelection()
    {
        if (_selectedPath is not null)
        {
            _selectedPath.Stroke = Brushes.White;
            _selectedPath.StrokeThickness = 0.5;
            SetZIndex(_selectedPath, 0);
        }
        _selectedPath = SelectedNode is { } n && _paths.TryGetValue(n, out var p) ? p : null;
        if (_selectedPath is not null)
        {
            _selectedPath.Stroke = Brushes.Black;
            _selectedPath.StrokeThickness = 2;
            SetZIndex(_selectedPath, 1);
        }
    }

    /// <summary>12時方向を 0°、時計回りの扇形（ドーナツの一片）。</summary>
    private static StreamGeometry BuildArc(double cx, double cy, double rIn, double rOut, double startDeg, double sweepDeg)
    {
        sweepDeg = Math.Min(sweepDeg, 359.99); // 360° ちょうどは始点=終点で描けない
        double a0 = startDeg * Math.PI / 180, a1 = (startDeg + sweepDeg) * Math.PI / 180;
        bool large = sweepDeg > 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(rOut, a0), isFilled: true, isClosed: true);
            ctx.ArcTo(P(rOut, a1), new Size(rOut, rOut), 0, large, SweepDirection.Clockwise, true, false);
            ctx.LineTo(P(rIn, a1), true, false);
            ctx.ArcTo(P(rIn, a0), new Size(rIn, rIn), 0, large, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        return g;

        Point P(double r, double a) => new(cx + r * Math.Sin(a), cy - r * Math.Cos(a));
    }

    private static Color Hsv(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = (h / 60) switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private static string Tip(FsNode n)
    {
        var pct = n.Parent is { Size: > 0 } p ? $"{100.0 * n.Size / p.Size:0.#}%" : "100%";
        return $"{n.Name}\n{SizeFormat.Format(n.Size)} ({pct})\n最終更新: {n.LastWriteUtc.ToLocalTime():yyyy/MM/dd}\n最終アクセス(参考): {n.LastAccessUtc.ToLocalTime():yyyy/MM/dd}";
    }
}
