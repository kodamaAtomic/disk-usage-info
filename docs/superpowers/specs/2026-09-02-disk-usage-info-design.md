# DiskUsageInfo 設計書

作成日: 2026-09-02

## 目的

Windows PC のディスク使用状況を可視化し、容量が逼迫したときに「何を消せばよいか」を即座に判断できるようにするデスクトップアプリ。

Windows 標準のプロパティ表示は「どのフォルダが大きいか」「それは消してよいものか」「使っていないものか」が分からない。本アプリは Linux の Baobab / Filelight のようなサンバースト円グラフで容量の内訳を示し、加えて整理候補（一時ファイル・キャッシュ・再生成可能物・長期未使用・重複）を自動判定して提示する。

## スコープ（v1）

含む:

- ドライブまたは任意フォルダのスキャン（進捗表示・中止可）
- ツリー表示 + サンバースト円グラフ + 整理候補一覧の3ペイン
- 整理候補の自動判定（4カテゴリ）と、オンデマンドの重複検出
- 選択項目をごみ箱へ移動、エクスプローラーで開く

含まない（将来課題）:

- ディスク上の実サイズ（クラスタ端数・NTFS 圧縮）
- 設定の永続化
- ごみ箱を経由しない完全削除
- 複数ドライブの同時スキャン
- 矩形ツリーマップ表示

## 技術選定

- .NET 10（`net10.0` / `net10.0-windows`）、C#
- UI: WPF（SDK 同梱、追加依存なし）
- サンバーストは WPF の `Canvas` + `Path` で自前描画
- ごみ箱移動は `Microsoft.VisualBasic.FileIO.FileSystem`（WindowsDesktop 共有フレームワーク同梱）
- MVVM はフレームワークを使わず手書き（`INotifyPropertyChanged` の小さな基底クラスと `ICommand` 実装）
- テスト: xUnit（テストプロジェクト以外の NuGet 依存はゼロ）

## プロジェクト構成

```
DiskUsageInfo.sln
├─ src/DiskUsageInfo.Core/            net10.0  クラスライブラリ
│    Scanning/   FsNode, DirectoryScanner, ScanProgress
│    Cleanup/    CleanupCategory, CleanupAnalyzer, KnownLocations
│    Duplicates/ DuplicateFinder, DuplicateGroup
├─ src/DiskUsageInfo.App/             net10.0-windows  WPF
│    MainWindow.xaml(.cs)
│    Controls/   SunburstControl
│    ViewModels/ MainViewModel, NodeViewModel, CleanupItemViewModel, ObservableObject, RelayCommand
│    Services/   RecycleBin, ShellOpen
└─ tests/DiskUsageInfo.Core.Tests/    xUnit
```

Core は UI と Windows Shell に依存しない。App は Core を参照する。テストは Core のみを対象とする。

## 1. 画面構成

MainWindow 1枚。

```
┌ ツールバー ─────────────────────────────────────────────────┐
│ [C:\ ▾][フォルダ選択…] [スキャン][中止]  進捗: 123,456 件 / 250 GB │
├ 左 (TreeView) ──┬ 中央 (サンバースト) ──┬ 右 (整理候補) ──────┤
│ C:\  250GB 100% │  C:\ > Users > <user> │ ☑ 一時/キャッシュ 12GB│
│ ├Users 120GB 48%│      ○○○ 円グラフ ○○○  │ ☑ 再生成可能  8GB    │
│ ├Windows 40GB   │   hover→ツールチップ  │ ☐ 長期未使用 30GB    │
│ ...             │   click→そのフォルダへ│ ☐ 一時ファイル拡張子 │
│                 │                       │ [重複を探す] 重複 3GB│
│                 │                       │ [エクスプローラで開く]│
│                 │                       │ [ごみ箱へ移動]        │
└─────────────────┴───────────────────────┴─────────────────────┘
 未使用しきい値: [365] 日      アクセス拒否: 12 フォルダ
```

- ツールバー: ドライブ選択コンボ（`DriveInfo.GetDrives()` の固定ディスク）、フォルダ選択（`Microsoft.Win32.OpenFolderDialog`）、スキャン/中止、進捗テキスト。
- 左ペイン: フォルダツリー（`ListView` + `GridView` の平坦なツリーリスト。列は名前 / サイズ / 親内の割合バー / 件数 / 更新日 / 分類バッジで、列幅はヘッダーのドラッグで変更できる）。子はサイズ降順。展開時に遅延生成し、可視行だけを平坦なリスト（`TreeRows`）に並べる。← → で折りたたみ / 展開、Enter・ダブルクリックでそのフォルダをサンバーストの中心にする。
- 中央ペイン: サンバースト + パンくずリスト。
- 右ペイン: 整理候補を 1 つの `ListView`（`GridView` 列: チェック / 名前 / 場所 / 更新日 / サイズ、列幅変更可）に表示。ツリーと同じく平坦な行リスト（`CleanupRows`）で、カテゴリのグループ行（全幅ヘッダー: シェブロン・全選択チェック・合計サイズ・件数）の直後に、展開中ならその項目がサイズ降順で並ぶ。`GroupStyle` によるグループ化は数十万件で階層仮想化が固まるため使わない。チェックボックスで選択し、「ごみ箱へ移動」「エクスプローラーで開く」を実行。「重複を探す」ボタンで重複検出を実行し、結果を「重複」グループに追加。
- ステータス行: 未使用しきい値（日数、既定 365、変更すると再判定）、アクセス拒否フォルダ数。
- 3ペインは選択ノードを共有する。ツリーで選択 → サンバーストが該当セグメントを強調。サンバーストをクリック → そのフォルダを中心に再描画し、ツリーも展開・選択。
- UI 文言は日本語固定。

## 2. スキャナ（Core/Scanning）

### DirectoryScanner

```csharp
public sealed class DirectoryScanner
{
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;
    public Task<FsNode> ScanAsync(string rootPath, IProgress<ScanProgress>? progress, CancellationToken ct);
}
public readonly record struct ScanProgress(long FileCount, long TotalBytes, int AccessDeniedCount);
```

- `System.IO.Enumeration.FileSystemEnumerator<T>` を使い、`FileSystemEntry` から名前・サイズ・属性・更新日時・アクセス日時を直接読む。`FileInfo` を生成しない。
- 1ディレクトリの処理: エントリを列挙し、ファイルは `FsNode` を即時生成、サブディレクトリはリストに溜めて `Parallel.ForEach`（`MaxDegreeOfParallelism`）で再帰。
- リンク（シンボリックリンク・ジャンクション。`FileSystemInfo.LinkTarget` が非 null）のディレクトリは辿らず、サイズ 0 のディレクトリノードとして残す（`IsLink`）。OneDrive 等のクラウド同期ルートやプレースホルダもリパースポイントだが `LinkTarget` は null なので通常のディレクトリ/ファイルとして扱う。
- クラウドプレースホルダ（属性値 `0x400000` = `FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS`、または `FileAttributes.Offline`）はサイズ 0 とし `IsCloudPlaceholder = true`。
- `UnauthorizedAccessException` / `IOException` はそのディレクトリを `AccessDenied = true` として続行する。
- 進捗は `Interlocked` で集計し、200ms 間隔で `progress.Report`。
- 列挙バッファ（`EnumerationOptions.BufferSize`）は既定 64 KB（`EnumerationBufferSize` で変更可）。.NET 既定の 4 KB に対し `C:\` 386 万件で約 1.7 倍（297 秒 → 176 秒、2026-09-03 実測）。並列度は 16 → 32 で数%の差しかないため `Environment.ProcessorCount` のまま。
- 並列化はワーカータスク N 本 + ディレクトリ待ち行列（`BlockingCollection`）で行う。再帰の各段で `Parallel.ForEach` を入れ子にするとスレッドプールのブロックが積み上がるため採らない。
- スキャン完了後、ボトムアップで `Size` / `FileCount` / `LastWriteUtc` を確定し、各ディレクトリの `Children` をサイズ降順に並べ替える（ツリー・サンバースト・整理候補は Core の順序をそのまま使う）。ディレクトリの `LastWriteUtc` は自身の更新日時と配下すべての最大値。
- 中止時は `OperationCanceledException` を投げ、部分ツリーは返さない。

### FsNode

```csharp
public sealed class FsNode
{
    public string Name { get; }
    public FsNode? Parent { get; }
    public bool IsDirectory => Children is not null;
    public List<FsNode>? Children { get; }      // ファイルは null
    public long Size { get; internal set; }     // ディレクトリは配下合計
    public int FileCount { get; internal set; }
    public DateTime LastWriteUtc { get; internal set; }   // ディレクトリは配下の最大
    public DateTime LastAccessUtc { get; }
    public FileAttributes Attributes { get; }
    public bool AccessDenied { get; internal set; }
    public bool IsCloudPlaceholder { get; }
    public CleanupCategory Cleanup { get; set; }         // 判定結果（Duplicate は App が設定）
    public string FullPath { get; }            // 親を辿って結合（キャッシュしない）
    public void Detach();                      // 親から外し、祖先の Size/FileCount を減算
}
```

- ルートの `Name` はスキャン対象のフルパス。
- 100 万ノードで数百 MB 以内を目標とする。文字列は Name のみ保持し、FullPath は都度結合する。

## 3. 整理判定（Core/Cleanup）

```csharp
public enum CleanupCategory { None, TempCache, Regenerable, TempExtension, Stale, Duplicate }
public static class CleanupAnalyzer
{
    public static void Analyze(FsNode root, TimeSpan staleThreshold, DateTime nowUtc, KnownLocations known);
}
```

判定はツリーを一巡して各ノードに `Cleanup` を設定する。優先順位は表の上から。あるノードが該当したら、その配下は判定しない（重複列挙を防ぐ）。

| カテゴリ | 判定 | 安全度 |
|---|---|---|
| TempCache（一時/キャッシュ） | `KnownLocations` のパス一覧に前方一致（大文字小文字無視） | 高 |
| Regenerable（再生成可能） | ディレクトリ名が `node_modules` `.vs` `__pycache__` のいずれか。`bin` `obj` は親ディレクトリに `.csproj .fsproj .vbproj .vcxproj .sln .slnx` のいずれかがある場合のみ（`Program Files` 配下の `bin` を誤検出しない） | 中 |
| TempExtension（一時ファイル拡張子） | ファイルの拡張子が `.tmp .temp .bak .old .log .dmp .etl .chk .crdownload .part`、または名前が `~$` で始まる | 中 |
| Stale（長期未使用） | `LastWriteUtc < nowUtc - staleThreshold`。ディレクトリは配下最大値で判定するため、該当すれば配下すべてが古い | 低 |

### KnownLocations

実行時に `Environment.GetFolderPath` と環境変数から解決する。解決できないパス（環境変数未設定等）は無視する。

- `%TEMP%`、`%SystemRoot%\Temp`
- `%SystemRoot%\SoftwareDistribution\Download`
- 各ドライブの `$Recycle.Bin`
- `%LOCALAPPDATA%\Microsoft\Windows\INetCache`、`...\Explorer`（サムネイルキャッシュ）、`%LOCALAPPDATA%\Microsoft\Windows\WER`、`%ProgramData%\Microsoft\Windows\WER`
- ブラウザ: `%LOCALAPPDATA%\Google\Chrome\User Data\*\Cache`、`%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Cache`、`%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2`（`*` はプロファイル名。ワイルドカード1段のみ）
- 開発ツール: `%USERPROFILE%\.nuget\packages`、`%LOCALAPPDATA%\NuGet\v3-cache`、`%APPDATA%\npm-cache`、`%LOCALAPPDATA%\npm-cache`、`%LOCALAPPDATA%\pip\cache`、`%LOCALAPPDATA%\uv\cache`、`%USERPROFILE%\.cargo\registry`

ワイルドカードを含むパスは `KnownLocations` 生成時にディレクトリ列挙で展開し、固定パス一覧にする（存在しないものは捨てる）。テストのため `KnownLocations` はパス一覧を明示的に渡せるコンストラクタを持つ。

### 補足

- スキャン対象のルートノード自身は常に `None`（削除対象にしない）。ルートが既知パス配下の場合は、ルート直下のファイル・ディレクトリが `TempCache` になる。
- 最終アクセス日時は判定に使わない。NTFS は既定で大容量ボリュームの最終アクセス更新を無効にしているため、信頼できない。ツールチップに参考表示のみ。
- しきい値変更時は `Analyze` を再実行する（1 秒以内を目標）。

## 4. 重複検出（Core/Duplicates）

```csharp
public sealed class DuplicateFinder
{
    public long MinFileSize { get; init; } = 1 << 20;   // 1 MB
    public Task<IReadOnlyList<DuplicateGroup>> FindAsync(FsNode root, IProgress<int>? progress, CancellationToken ct);
}
public sealed record DuplicateGroup(long FileSize, IReadOnlyList<FsNode> Files);  // Files は LastWriteUtc 降順
```

1. `MinFileSize` 以上のファイル（クラウドプレースホルダ除く）をサイズでグループ化し、2件以上のグループのみ残す
2. 先頭 64 KB の SHA-256 で再グループ化し、2件以上のみ残す
3. 全体の SHA-256 で確定する

ハッシュは `System.Security.Cryptography.SHA256`（stdlib）。読めないファイルはそのグループから除外する。

結果は UI 側で「重複」グループとして整理候補ペインに載せる。各グループの先頭（最終更新が最新）は「保持」扱いでチェック不可にする。

重複グループは他カテゴリと重なってよい（TempCache 配下のファイルも重複として列挙する）。`FsNode.Cleanup` は `None` のときだけ `Duplicate` に上書きする（他カテゴリの判定を壊さない）。削除で `Detach` されたノードはすべてのグループから取り除く。`Analyze` は全ノードの `Cleanup` を `None` に戻してから判定するため、しきい値変更後は UI が重複マークを付け直す（重複グループ自体は保持する）。

## 5. サンバースト描画（App/Controls/SunburstControl）

- 依存プロパティ: `Root`（表示中心の FsNode）、`SelectedNode`、`MaxDepth`（既定 5）、`HighlightCleanup`（bool）。
- `Canvas` 上に 1 セグメント = 1 `Path`（`StreamGeometry` で扇形を構築）。中心に半径 r0 の円（クリックで一つ上へ）。
- リングの幅は等幅。角度 0.5° 未満のセグメントは描画しない。
- 色: 表示ルート直下の子ごとに色相を割り当て、深さが増すごとに明度を上げる。ファイルは同じ色相の淡色。
- `HighlightCleanup = true` のとき、`Cleanup != None` のセグメント以外を灰色化する。
- ホバー: `ToolTip`（名前・サイズ・親内の割合・最終更新）。クリック: ディレクトリならそのノードを `Root` に、ファイルなら `SelectedNode` に設定。
- `Root` / `MaxDepth` / `HighlightCleanup` の変更時、およびサイズ変更時に全再構築する。`SelectedNode` の変更は該当 Path の枠線のみ更新する。
- パンくずリストは `Root` の祖先を並べた `ItemsControl`。クリックで `Root` を切り替える。

## 6. ViewModel（App/ViewModels）

- `MainViewModel`: ドライブ一覧、選択パス、スキャン状態（Idle / Scanning / Done）、進捗、ルートノード、表示ルート、選択ノード、しきい値、整理候補グループ、各コマンド。
- `NodeViewModel`: `FsNode` のラッパー。`Children` は展開時に生成（遅延）。サイズ降順。
- `CleanupGroupViewModel` / `CleanupItemViewModel`: カテゴリ別グループと個別項目（チェック状態、保持フラグ）。
- スキャン・重複検出・削除は `Task.Run` で実行し、UI スレッドには進捗と結果のみ戻す。

## 7. 削除とシェル連携（App/Services）

- `RecycleBin.Send(IEnumerable<string> paths)`: `FileSystem.DeleteFile` / `DeleteDirectory`（`UIOption.OnlyErrorDialogs`, `RecycleOption.SendToRecycleBin`）を順に呼ぶ。成功したパスと失敗したパス（例外メッセージ付き）を返す。
- 実行前に「N 件、合計 X GB をごみ箱へ移動します」の確認ダイアログを出す。
- 成功した項目は `FsNode.Detach()` でツリーから外し、ツリー・サンバースト・整理候補を更新する。再スキャンはしない。
- 失敗した項目はダイアログで列挙する。
- `ShellOpen.RevealInExplorer(path)`: `explorer.exe /select,"path"` を起動する。

## 8. エラー処理

| 状況 | 挙動 |
|---|---|
| アクセス拒否・I/O エラー（スキャン中） | そのディレクトリを飛ばし `AccessDenied` を付けて続行。件数をステータス行に表示 |
| スキャン中止 | 部分ツリーを破棄し Idle に戻す |
| 削除失敗（使用中・権限） | 該当項目を失敗一覧に表示。他の項目は続行 |
| 重複検出中の読み取り失敗 | そのファイルを候補から除外して続行 |
| 想定外の例外 | `Application.DispatcherUnhandledException` でメッセージ表示し、アプリは継続 |

## 9. テスト（tests/DiskUsageInfo.Core.Tests）

一時ディレクトリに実ファイルでツリーを作って検証する。モックは使わない。

- DirectoryScanner
  - サイズ・FileCount・LastWriteUtc がボトムアップで正しく集計される
  - ジャンクションを辿らない（`mklink /J` 相当を `Directory.CreateSymbolicLink` で作成）
  - アクセス拒否ディレクトリで止まらず `AccessDenied` が付く（ACL で自分の読み取りを拒否して検証。管理者実行で素通りする場合はスキップ）
  - 中止で `OperationCanceledException`
- CleanupAnalyzer
  - 各カテゴリの判定、しきい値の境界（ちょうど N 日）
  - 優先順位: TempCache の配下にある `.log` は TempCache 側にのみ属し、個別列挙されない
  - Stale なディレクトリの子は個別列挙されない
- DuplicateFinder
  - 同サイズ・内容一致 → 1グループ
  - 同サイズ・先頭 64 KB のみ一致 → グループなし
  - `MinFileSize` 未満は無視
- 手動確認（実装完了時に記録）
  - 実機で `C:\` をスキャンし、所要時間・ピークメモリ・アクセス拒否件数を記録する
  - ごみ箱移動後に Windows のごみ箱に項目があること

## パフォーマンス目標

- SSD 上の `C:\`（100 万ファイル程度）を 30 秒以内にスキャン
- スキャン後のメモリ使用量 500 MB 以内
- サンバーストの再描画（ルート切替）100 ms 以内
- しきい値変更による再判定 1 秒以内

## 未決事項

なし。
