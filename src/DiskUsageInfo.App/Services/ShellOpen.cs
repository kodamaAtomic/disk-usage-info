using System.Diagnostics;

namespace DiskUsageInfo.App.Services;

public static class ShellOpen
{
    public static void RevealInExplorer(string path)
        => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
}
