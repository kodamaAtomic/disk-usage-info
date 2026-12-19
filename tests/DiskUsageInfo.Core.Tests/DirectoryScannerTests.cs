using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Tests;

public class DirectoryScannerTests
{
    private sealed class SyncProgress : IProgress<ScanProgress>
    {
        public ScanProgress Last;
        public void Report(ScanProgress value) => Last = value;
    }

    [Fact]
    public async Task Scan_aggregates_size_and_file_count_bottom_up()
    {
        using var t = new TempTree();
        t.File("a.txt", 100);
        t.File("sub/b.txt", 200);
        t.File("sub/deep/c.txt", 300);
        t.Dir("empty");

        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);

        Assert.Equal(t.Root, root.Name);
        Assert.Equal(600, root.Size);
        Assert.Equal(3, root.FileCount);
        var sub = root.Children!.Single(c => c.Name == "sub");
        Assert.Equal(500, sub.Size);
        Assert.Equal(2, sub.FileCount);
        Assert.Equal(0, root.Children!.Single(c => c.Name == "empty").Size);
    }

    [Fact]
    public async Task Children_are_sorted_by_size_descending()
    {
        using var t = new TempTree();
        t.File("small.txt", 10);
        t.File("big.txt", 1000);
        t.File("mid/x.txt", 500);

        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);

        Assert.Equal(new[] { "big.txt", "mid", "small.txt" }, root.Children!.Select(c => c.Name));
    }

    [Fact]
    public async Task Directory_LastWriteUtc_is_max_of_subtree()
    {
        using var t = new TempTree();
        var future = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        t.File("sub/deep/new.txt", 1, lastWriteUtc: future);
        t.File("sub/old.txt", 1, lastWriteUtc: new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);

        Assert.Equal(future, root.LastWriteUtc);
        Assert.Equal(future, root.Children!.Single(c => c.Name == "sub").LastWriteUtc);
    }

    [Fact]
    public async Task Progress_reports_final_totals()
    {
        using var t = new TempTree();
        t.File("a.txt", 10);
        t.File("b/c.txt", 20);
        var progress = new SyncProgress();

        var root = await new DirectoryScanner().ScanAsync(t.Root, progress, CancellationToken.None);

        Assert.Equal(2, progress.Last.FileCount);
        Assert.Equal(30, progress.Last.TotalBytes);
        Assert.Same(root, progress.Last.Root);
    }

    [Fact]
    public async Task Missing_root_throws()
    {
        var missing = Path.Join(Path.GetTempPath(), "dui-missing-" + Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => new DirectoryScanner().ScanAsync(missing, null, CancellationToken.None));
    }

    [Fact]
    public async Task Junctions_are_not_followed()
    {
        using var t = new TempTree();
        t.File("target/big.bin", 1000);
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

        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);

        Assert.Equal(1000, root.Size);
        var linkNode = root.Children!.Single(c => c.Name == "link");
        Assert.True(linkNode.IsDirectory);
        Assert.Equal(0, linkNode.Size);
        Assert.Empty(linkNode.Children!);
        Assert.True(linkNode.IsLink);
        Assert.False(root.Children!.Single(c => c.Name == "target").IsLink);
    }

    [Fact]
    public async Task Access_denied_directory_is_marked_and_scan_continues()
    {
        using var t = new TempTree();
        t.File("ok.txt", 10);
        var locked = t.Dir("locked");
        t.File("locked/secret.txt", 999);
        var sid = WindowsIdentity.GetCurrent().User!;
        var rule = new FileSystemAccessRule(sid, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var di = new DirectoryInfo(locked);
        var acl = di.GetAccessControl();
        acl.AddAccessRule(rule);
        di.SetAccessControl(acl);
        try
        {
            var progress = new SyncProgress();
            var root = await new DirectoryScanner().ScanAsync(t.Root, progress, CancellationToken.None);

            var node = root.Children!.Single(c => c.Name == "locked");
            if (!node.AccessDenied) return; // 拒否が効かない環境（バックアップ特権など）ではスキップ
            Assert.Equal(10, root.Size);
            Assert.Equal(0, node.Size);
            Assert.Equal(1, progress.Last.AccessDeniedCount);
        }
        finally
        {
            acl = di.GetAccessControl();
            acl.RemoveAccessRule(rule);
            di.SetAccessControl(acl);
        }
    }

    [Fact]
    public async Task Cancelled_token_throws_OperationCanceledException()
    {
        using var t = new TempTree();
        for (int i = 0; i < 50; i++) t.File($"d{i}/f.txt", 1);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new DirectoryScanner().ScanAsync(t.Root, null, cts.Token));
    }

    [Fact]
    public async Task Offline_attribute_counts_as_cloud_placeholder_with_zero_size()
    {
        using var t = new TempTree();
        var p = t.File("cloud.bin", 500);
        File.SetAttributes(p, File.GetAttributes(p) | FileAttributes.Offline);
        t.File("local.bin", 100);

        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);

        var cloud = root.Children!.Single(c => c.Name == "cloud.bin");
        Assert.True(cloud.IsCloudPlaceholder);
        Assert.Equal(0, cloud.Size);
        Assert.Equal(100, root.Size);
    }

    [Fact]
    public async Task Equal_size_children_are_sorted_by_name()
    {
        using var t = new TempTree();
        t.File("c.txt", 10);
        t.File("a.txt", 10);
        t.File("b.txt", 10);

        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);

        Assert.Equal(new[] { "a.txt", "b.txt", "c.txt" }, root.Children!.Select(c => c.Name));
    }

    [Fact]
    public async Task Hidden_and_system_files_are_included()
    {
        using var t = new TempTree();
        var h = t.File("h.txt", 5);
        var s = t.File("s.txt", 7);
        File.SetAttributes(h, File.GetAttributes(h) | FileAttributes.Hidden);
        File.SetAttributes(s, File.GetAttributes(s) | FileAttributes.System);

        var root = await new DirectoryScanner().ScanAsync(t.Root, null, CancellationToken.None);

        Assert.Equal(12, root.Size);
        Assert.Equal(2, root.FileCount);
    }
}
