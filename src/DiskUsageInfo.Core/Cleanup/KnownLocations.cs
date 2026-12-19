namespace DiskUsageInfo.Core.Cleanup;

/// <summary>「安全に消せる」既知の一時/キャッシュディレクトリの一覧。前方一致で判定する。</summary>
public sealed class KnownLocations
{
    private readonly string[] _paths;

    public KnownLocations(IEnumerable<string> paths)
    {
        _paths = paths
            .Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
            .ToArray();
    }

    public IReadOnlyList<string> Paths => _paths;

    public bool Contains(string directoryPath)
    {
        foreach (var known in _paths)
        {
            if (directoryPath.Length >= known.Length
                && directoryPath.StartsWith(known, StringComparison.OrdinalIgnoreCase)
                && (directoryPath.Length == known.Length || directoryPath[known.Length] == Path.DirectorySeparatorChar))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>実行環境から既知パスを解決する。存在しないもの・ルート化できないものは捨てる。</summary>
    public static KnownLocations CreateDefault()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var candidates = new List<string>
        {
            Path.GetTempPath(),
            Path.Join(windows, "Temp"),
            Path.Join(windows, "SoftwareDistribution", "Download"),
            Path.Join(local, "Microsoft", "Windows", "INetCache"),
            Path.Join(local, "Microsoft", "Windows", "Explorer"),
            Path.Join(local, "Microsoft", "Windows", "WER"),
            Path.Join(programData, "Microsoft", "Windows", "WER"),
            Path.Join(profile, ".nuget", "packages"),
            Path.Join(local, "NuGet", "v3-cache"),
            Path.Join(roaming, "npm-cache"),
            Path.Join(local, "npm-cache"),
            Path.Join(local, "pip", "cache"),
            Path.Join(local, "uv", "cache"),
            Path.Join(profile, ".cargo", "registry"),
        };
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType == DriveType.Fixed) candidates.Add(Path.Join(drive.Name, "$Recycle.Bin"));
        }
        candidates.AddRange(ExpandProfiles(Path.Join(local, "Google", "Chrome", "User Data"), "Cache"));
        candidates.AddRange(ExpandProfiles(Path.Join(local, "Microsoft", "Edge", "User Data"), "Cache"));
        candidates.AddRange(ExpandProfiles(Path.Join(local, "Mozilla", "Firefox", "Profiles"), "cache2"));

        return new KnownLocations(candidates.Where(p => Path.IsPathRooted(p) && Directory.Exists(p)));
    }

    /// <summary>parent 直下の各ディレクトリ（プロファイル）に child があればそのパスを返す。ワイルドカード1段の展開。</summary>
    private static IEnumerable<string> ExpandProfiles(string parent, string child)
    {
        if (!Directory.Exists(parent)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(parent))
        {
            var p = Path.Join(dir, child);
            if (Directory.Exists(p)) yield return p;
        }
    }
}
