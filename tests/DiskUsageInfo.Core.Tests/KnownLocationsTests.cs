using DiskUsageInfo.Core.Cleanup;

namespace DiskUsageInfo.Core.Tests;

public class KnownLocationsTests
{
    [Fact]
    public void Contains_matches_self_and_descendants_case_insensitively()
    {
        var known = new KnownLocations([@"C:\Temp\"]);

        Assert.True(known.Contains(@"C:\Temp"));
        Assert.True(known.Contains(@"C:\Temp\x\y"));
        Assert.True(known.Contains(@"c:\temp\x"));
        Assert.False(known.Contains(@"C:\Temp2"));
        Assert.False(known.Contains(@"C:\"));
    }

    [Fact]
    public void Paths_are_normalized_without_trailing_separator()
    {
        var known = new KnownLocations([@"C:\Temp\", @"C:\Other"]);

        Assert.Equal(new[] { @"C:\Temp", @"C:\Other" }, known.Paths);
    }

    [Fact]
    public void CreateDefault_contains_only_existing_rooted_paths()
    {
        var known = KnownLocations.CreateDefault();

        Assert.NotEmpty(known.Paths); // %TEMP% は必ず存在する
        Assert.All(known.Paths, p => Assert.True(Path.IsPathRooted(p) && Directory.Exists(p), p));
        Assert.Contains(known.Paths, p => string.Equals(p, Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase));
    }
}
