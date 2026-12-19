using DiskUsageInfo.Core.Duplicates;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Tests;

public class DuplicateFinderTests
{
    private const int Head = 64 * 1024;

    private static async Task<IReadOnlyList<DuplicateGroup>> Find(TempTree t, long minSize = 16)
    {
        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);
        return await new DuplicateFinder { MinFileSize = minSize }.FindAsync(root, null, CancellationToken.None);
    }

    [Fact]
    public async Task Identical_files_form_one_group_newest_first()
    {
        using var t = new TempTree();
        t.File("a/one.bin", 1000, lastWriteUtc: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), fill: 7);
        t.File("b/two.bin", 1000, lastWriteUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), fill: 7);
        t.File("c/three.bin", 1000, fill: 8); // 同サイズ・別内容

        var groups = await Find(t);

        var g = Assert.Single(groups);
        Assert.Equal(1000, g.FileSize);
        Assert.Equal(new[] { "two.bin", "one.bin" }, g.Files.Select(f => f.Name));
    }

    [Fact]
    public async Task Same_head_different_tail_is_not_duplicate()
    {
        using var t = new TempTree();
        var p1 = t.File("x.bin", Head + 100, fill: 1);
        var p2 = t.File("y.bin", Head + 100, fill: 1);
        using (var fs = new FileStream(p2, FileMode.Open, FileAccess.Write))
        {
            fs.Seek(-1, SeekOrigin.End);
            fs.WriteByte(2);
        }

        var groups = await Find(t);

        Assert.Empty(groups);
    }

    [Fact]
    public async Task Files_below_MinFileSize_are_ignored()
    {
        using var t = new TempTree();
        t.File("a.bin", 10, fill: 1);
        t.File("b.bin", 10, fill: 1);

        var groups = await Find(t, minSize: 16);

        Assert.Empty(groups);
    }

    [Fact]
    public async Task Groups_are_sorted_by_size_descending_and_progress_counts_hashes()
    {
        using var t = new TempTree();
        t.File("s1.bin", 100, fill: 1);
        t.File("s2.bin", 100, fill: 1);
        t.File("l1.bin", 5000, fill: 2);
        t.File("l2.bin", 5000, fill: 2);
        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);
        int last = 0;
        var progress = new SyncIntProgress(n => last = n);

        var groups = await new DuplicateFinder { MinFileSize = 16 }.FindAsync(root, progress, CancellationToken.None);

        Assert.Equal(new long[] { 5000, 100 }, groups.Select(g => g.FileSize));
        Assert.Equal(8, last); // 4 ファイル × (先頭ハッシュ + 全体ハッシュ)
    }

    private sealed class SyncIntProgress(Action<int> onReport) : IProgress<int>
    {
        public void Report(int value) => onReport(value);
    }
}
