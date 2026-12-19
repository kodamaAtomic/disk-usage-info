using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Tests;

public class FsNodeTests
{
    private static readonly DateTime T = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static FsNode Dir(string name, FsNode? parent)
    {
        var n = new FsNode(name, parent, isDirectory: true, 0, FileAttributes.Directory, T, T);
        parent?.Children!.Add(n);
        return n;
    }

    private static FsNode File(string name, FsNode parent, long size)
    {
        var n = new FsNode(name, parent, isDirectory: false, size, FileAttributes.Normal, T, T);
        parent.Children!.Add(n);
        return n;
    }

    [Fact]
    public void FullPath_joins_ancestors()
    {
        var root = Dir(@"C:\", null);
        var sub = Dir("Users", root);
        var file = File("a.txt", sub, 1);

        Assert.Equal(@"C:\Users\a.txt", file.FullPath);
        Assert.Equal(@"C:\", root.FullPath);
    }

    [Fact]
    public void File_has_FileCount_1_and_directory_0()
    {
        var root = Dir(@"C:\", null);
        var file = File("a.txt", root, 1);

        Assert.Equal(1, file.FileCount);
        Assert.Equal(0, root.FileCount);
        Assert.True(root.IsDirectory);
        Assert.False(file.IsDirectory);
    }

    [Fact]
    public void Detach_removes_from_parent_and_subtracts_from_ancestors()
    {
        var root = Dir(@"C:\", null);
        var sub = Dir("sub", root);
        var file = File("a.txt", sub, 100);
        File("b.txt", sub, 50);
        sub.Size = 150; sub.FileCount = 2;
        root.Size = 150; root.FileCount = 2;

        file.Detach();

        Assert.DoesNotContain(file, sub.Children!);
        Assert.Equal(50, sub.Size);
        Assert.Equal(1, sub.FileCount);
        Assert.Equal(50, root.Size);
        Assert.Equal(1, root.FileCount);
    }

    [Fact]
    public void Detach_on_root_throws()
    {
        var root = Dir(@"C:\", null);
        Assert.Throws<InvalidOperationException>(() => root.Detach());
    }
}
