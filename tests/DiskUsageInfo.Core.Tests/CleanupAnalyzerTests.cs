using System.Diagnostics;
using DiskUsageInfo.Core.Cleanup;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Tests;

public class CleanupAnalyzerTests
{
    private static readonly DateTime Now = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Threshold = TimeSpan.FromDays(365);
    private static readonly KnownLocations NoKnown = new([]);

    private static async Task<FsNode> ScanAndAnalyze(TempTree t, KnownLocations? known = null, TimeSpan? threshold = null)
    {
        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);
        CleanupAnalyzer.Analyze(root, threshold ?? Threshold, Now, known ?? NoKnown);
        return root;
    }

    private static FsNode Find(FsNode root, params string[] names)
    {
        var n = root;
        foreach (var name in names) n = n.Children!.Single(c => c.Name == name);
        return n;
    }

    [Fact]
    public async Task Known_location_is_TempCache_and_children_are_not_listed()
    {
        using var t = new TempTree();
        t.File("cache/x.log", 10);
        t.File("other/y.txt", 10);

        var root = await ScanAndAnalyze(t, new KnownLocations([Path.Join(t.Root, "cache")]));

        Assert.Equal(CleanupCategory.TempCache, Find(root, "cache").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "cache", "x.log").Cleanup); // .log でも親が該当済み
        Assert.Equal(CleanupCategory.None, Find(root, "other").Cleanup);
    }

    [Fact]
    public async Task Bin_and_obj_are_Regenerable_only_next_to_a_project_file()
    {
        using var t = new TempTree();
        t.File("proj/app.csproj", 10);
        t.File("proj/bin/out.dll", 10);
        t.File("proj/obj/x.o", 10);
        t.File("tools/bin/tool.exe", 10);
        t.File("web/node_modules/pkg/index.js", 10);

        var root = await ScanAndAnalyze(t);

        Assert.Equal(CleanupCategory.Regenerable, Find(root, "proj", "bin").Cleanup);
        Assert.Equal(CleanupCategory.Regenerable, Find(root, "proj", "obj").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "tools", "bin").Cleanup);
        Assert.Equal(CleanupCategory.Regenerable, Find(root, "web", "node_modules").Cleanup);
    }

    [Fact]
    public async Task Temp_extensions_and_office_lock_files_are_TempExtension()
    {
        using var t = new TempTree();
        t.File("a.tmp", 10);
        t.File("b.LOG", 10);
        t.File("~$doc.docx", 10);
        t.File("c.txt", 10);

        var root = await ScanAndAnalyze(t);

        Assert.Equal(CleanupCategory.TempExtension, Find(root, "a.tmp").Cleanup);
        Assert.Equal(CleanupCategory.TempExtension, Find(root, "b.LOG").Cleanup);
        Assert.Equal(CleanupCategory.TempExtension, Find(root, "~$doc.docx").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "c.txt").Cleanup);
    }

    [Fact]
    public async Task Stale_uses_strict_threshold_on_last_write()
    {
        using var t = new TempTree();
        t.File("old.txt", 10, lastWriteUtc: Now - Threshold - TimeSpan.FromSeconds(1));
        t.File("edge.txt", 10, lastWriteUtc: Now - Threshold);
        t.File("new.txt", 10, lastWriteUtc: Now);

        var root = await ScanAndAnalyze(t);

        Assert.Equal(CleanupCategory.Stale, Find(root, "old.txt").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "edge.txt").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "new.txt").Cleanup);
    }

    [Fact]
    public async Task Stale_directory_is_listed_once_without_children()
    {
        using var t = new TempTree();
        var old = Now - TimeSpan.FromDays(400);
        t.File("olddir/a.txt", 10, lastWriteUtc: old);
        t.File("olddir/b.txt", 10, lastWriteUtc: old);
        t.Touch("olddir", old);
        t.File("mixed/a.txt", 10, lastWriteUtc: old);
        t.File("mixed/b.txt", 10, lastWriteUtc: Now);

        var root = await ScanAndAnalyze(t);

        Assert.Equal(CleanupCategory.Stale, Find(root, "olddir").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "olddir", "a.txt").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "mixed").Cleanup);
        Assert.Equal(CleanupCategory.Stale, Find(root, "mixed", "a.txt").Cleanup);
    }

    [Fact]
    public async Task Empty_or_zero_size_nodes_are_never_Stale()
    {
        using var t = new TempTree();
        var old = Now - TimeSpan.FromDays(400);
        t.Dir("emptydir");
        t.Touch("emptydir", old);
        t.File("zero.txt", 0, lastWriteUtc: old);

        var root = await ScanAndAnalyze(t);

        Assert.Equal(CleanupCategory.None, Find(root, "emptydir").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "zero.txt").Cleanup);
    }

    [Fact]
    public async Task Reanalyze_resets_previous_result()
    {
        using var t = new TempTree();
        t.File("old.txt", 10, lastWriteUtc: Now - TimeSpan.FromDays(400));
        var root = await ScanAndAnalyze(t);
        Assert.Equal(CleanupCategory.Stale, Find(root, "old.txt").Cleanup);

        CleanupAnalyzer.Analyze(root, TimeSpan.FromDays(1000), Now, NoKnown);

        Assert.Equal(CleanupCategory.None, Find(root, "old.txt").Cleanup);
    }

    [Fact]
    public async Task Scan_root_under_known_location_is_never_a_candidate_but_its_contents_are()
    {
        using var t = new TempTree();
        t.File("a.bin", 10);
        t.File("sub/b.bin", 10);

        var root = await ScanAndAnalyze(t, new KnownLocations([t.Root]));

        Assert.Equal(CleanupCategory.None, root.Cleanup);
        Assert.Equal(CleanupCategory.TempCache, Find(root, "a.bin").Cleanup);
        Assert.Equal(CleanupCategory.TempCache, Find(root, "sub").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "sub", "b.bin").Cleanup);
    }

    [Fact]
    public async Task Scan_root_is_never_Stale_even_if_everything_is_old()
    {
        using var t = new TempTree();
        var old = Now - TimeSpan.FromDays(400);
        t.File("a.txt", 10, lastWriteUtc: old);
        Directory.SetLastWriteTimeUtc(t.Root, old);

        var root = await ScanAndAnalyze(t);

        Assert.Equal(CleanupCategory.None, root.Cleanup);
        Assert.Equal(CleanupCategory.Stale, Find(root, "a.txt").Cleanup);
    }

    [Fact]
    public async Task Reparse_point_directories_are_never_candidates()
    {
        using var t = new TempTree();
        t.File("target/data.bin", 10);
        var link = Path.Join(t.Root, "link");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.Join(t.Root, "target")}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using (var p = Process.Start(psi)!)
        {
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }

        var root = await ScanAndAnalyze(t, new KnownLocations([t.Root]));

        Assert.Equal(CleanupCategory.TempCache, Find(root, "target").Cleanup);
        Assert.Equal(CleanupCategory.None, Find(root, "link").Cleanup);
    }
}
