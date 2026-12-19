namespace DiskUsageInfo.Core.Cleanup;

public enum CleanupCategory
{
    None,
    TempCache,      // 既知の一時/キャッシュ場所（安全度: 高）
    Regenerable,    // node_modules / bin / obj など再生成可能（中）
    TempExtension,  // .tmp .log などの拡張子（中）
    Stale,          // 長期未使用（低）
    Duplicate,      // 重複ファイル（UI が設定）
}
