using DiskUsageInfo.Core.Cleanup;

namespace DiskUsageInfo.App.ViewModels;

public static class CleanupLabels
{
    public static string Title(CleanupCategory c) => c switch
    {
        CleanupCategory.TempCache => "一時/キャッシュ",
        CleanupCategory.Regenerable => "再生成可能",
        CleanupCategory.TempExtension => "一時ファイル拡張子",
        CleanupCategory.Stale => "長期未使用",
        CleanupCategory.Duplicate => "重複",
        _ => "",
    };

    public static string Safety(CleanupCategory c) => c switch
    {
        CleanupCategory.TempCache => "高",
        CleanupCategory.Regenerable or CleanupCategory.TempExtension or CleanupCategory.Duplicate => "中",
        CleanupCategory.Stale => "低",
        _ => "",
    };

    public static string Badge(CleanupCategory c) => c switch
    {
        CleanupCategory.TempCache => "一時",
        CleanupCategory.Regenerable => "再生成",
        CleanupCategory.TempExtension => "拡張子",
        CleanupCategory.Stale => "未使用",
        CleanupCategory.Duplicate => "重複",
        _ => "",
    };
}
