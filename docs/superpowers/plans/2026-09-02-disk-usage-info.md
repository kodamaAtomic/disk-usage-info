# DiskUsageInfo 実装プラン

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Windows のディスク使用状況をサンバースト円グラフとツリーで可視化し、整理候補（一時/キャッシュ・再生成可能・一時拡張子・長期未使用・重複）を提示してごみ箱へ送れる WPF アプリを作る。

**Architecture:** `DiskUsageInfo.Core`（net10.0、UI 非依存: スキャナ・ツリーモデル・整理判定・重複検出）と `DiskUsageInfo.App`（net10.0-windows、WPF、手書き MVVM、サンバースト自前描画、ごみ箱）の2プロジェクト + Core の xUnit テスト。スキャンはワーカータスク + `BlockingCollection` の待ち行列で並列化し、完了後にボトムアップで集計する。

**Tech Stack:** .NET 10 SDK 10.0.400-preview / ランタイム 10.0.9、C# 14、WPF、`System.IO.Enumeration`、`Microsoft.VisualBasic.FileIO`（ごみ箱、`UseWindowsForms` 経由）、xUnit。

**Spec:** `docs/superpowers/specs/2026-09-02-disk-usage-info-design.md`

## Global Constraints

- ターゲット: Core は `net10.0`、App とテストは `net10.0-windows`
- NuGet 依存はテストプロジェクト（xUnit 一式）以外ゼロ
- `Nullable` / `ImplicitUsings` 有効（テンプレート既定）
- UI 文言は日本語固定。設定の永続化なし
- 削除はごみ箱移動のみ（完全削除は実装しない）
- 最終アクセス日時は判定に使わない（ツールチップの参考表示のみ）
- コミットは各タスク末尾で行う（ユーザーの指示に従い、指示が無ければコミット手順はスキップしてよい）
- すべてのコマンドはリポジトリルート `C:\Users\<user>\source\repos\disk-usage-info` で実行する

---

## ファイル構成

```
DiskUsageInfo.sln
.gitignore
src/DiskUsageInfo.Core/
  DiskUsageInfo.Core.csproj
  Scanning/FsNode.cs              ツリーノード（Detach / FullPath）
  Scanning/DirectoryScanner.cs    並列スキャン + ボトムアップ集計
  Cleanup/CleanupCategory.cs      enum
  Cleanup/KnownLocations.cs       既知パス一覧と前方一致
  Cleanup/CleanupAnalyzer.cs      整理判定
  Duplicates/DuplicateFinder.cs   重複検出（DuplicateGroup 含む）
src/DiskUsageInfo.App/
  DiskUsageInfo.App.csproj
  App.xaml / App.xaml.cs          未処理例外ハンドラ
  MainWindow.xaml / .cs           3ペイン + ツールバー + ダイアログ
  Controls/SunburstControl.cs     サンバースト描画
  ViewModels/ObservableObject.cs
  ViewModels/RelayCommand.cs
  ViewModels/SizeFormat.cs        バイト数の表示
  ViewModels/CleanupLabels.cs     カテゴリ表示名
  ViewModels/NodeViewModel.cs     ツリー行
  ViewModels/CleanupGroupViewModel.cs / CleanupItemViewModel.cs
  ViewModels/MainViewModel.cs
  Services/RecycleBin.cs
  Services/ShellOpen.cs
tests/DiskUsageInfo.Core.Tests/
  DiskUsageInfo.Core.Tests.csproj
  TempTree.cs                     一時ディレクトリにツリーを作るヘルパ
  FsNodeTests.cs
  DirectoryScannerTests.cs
  KnownLocationsTests.cs
  CleanupAnalyzerTests.cs
  DuplicateFinderTests.cs
```

---

### Task 1: ソリューションの土台

**Files:**
- Create: `DiskUsageInfo.sln`, `.gitignore`
- Create: `src/DiskUsageInfo.Core/DiskUsageInfo.Core.csproj`
- Create: `src/DiskUsageInfo.App/DiskUsageInfo.App.csproj`（テンプレート生成後に編集）
- Create: `tests/DiskUsageInfo.Core.Tests/DiskUsageInfo.Core.Tests.csproj`（テンプレート生成後に編集）

**Interfaces:**
- Produces: 3プロジェクトと参照関係。以降のタスクは `dotnet build` / `dotnet test` が通る状態から始める。

- [ ] **Step 1: プロジェクト生成**

```powershell
dotnet new gitignore
dotnet new sln -n DiskUsageInfo
dotnet new classlib -n DiskUsageInfo.Core -o src/DiskUsageInfo.Core -f net10.0
dotnet new wpf -n DiskUsageInfo.App -o src/DiskUsageInfo.App -f net10.0
dotnet new xunit -n DiskUsageInfo.Core.Tests -o tests/DiskUsageInfo.Core.Tests -f net10.0
dotnet sln add src/DiskUsageInfo.Core src/DiskUsageInfo.App tests/DiskUsageInfo.Core.Tests
dotnet add src/DiskUsageInfo.App reference src/DiskUsageInfo.Core
dotnet add tests/DiskUsageInfo.Core.Tests reference src/DiskUsageInfo.Core
Remove-Item src/DiskUsageInfo.Core/Class1.cs
Remove-Item tests/DiskUsageInfo.Core.Tests/UnitTest1.cs
```

- [ ] **Step 2: Core の csproj を編集**

`src/DiskUsageInfo.Core/DiskUsageInfo.Core.csproj` を次の内容にする（テストから `internal set` を使うため `InternalsVisibleTo` を追加）:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <InternalsVisibleTo Include="DiskUsageInfo.Core.Tests" />
  </ItemGroup>

</Project>
```

- [ ] **Step 3: App の csproj を編集**

`src/DiskUsageInfo.App/DiskUsageInfo.App.csproj` を次の内容にする。`UseWindowsForms` はごみ箱 API（`Microsoft.VisualBasic.FileIO`、`Microsoft.VisualBasic.Forms.dll` に同梱）のため。WinForms の暗黙 using は WPF の型名（`MessageBox` 等）と衝突するので外す。

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseWPF>true</UseWPF>
    <!-- Microsoft.VisualBasic.FileIO（ごみ箱へ移動）のため。UI は WPF のみ -->
    <UseWindowsForms>true</UseWindowsForms>
  </PropertyGroup>

  <ItemGroup>
    <Using Remove="System.Windows.Forms" />
    <Using Remove="System.Drawing" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\DiskUsageInfo.Core\DiskUsageInfo.Core.csproj" />
  </ItemGroup>

</Project>
```

- [ ] **Step 4: テストプロジェクトの TFM を `net10.0-windows` にする**

`tests/DiskUsageInfo.Core.Tests/DiskUsageInfo.Core.Tests.csproj` の `<TargetFramework>net10.0</TargetFramework>` を `<TargetFramework>net10.0-windows</TargetFramework>` に変更する（ACL とジャンクションのテストで Windows API を使う）。他はテンプレートのまま。

- [ ] **Step 5: 空テストで配線確認**

`tests/DiskUsageInfo.Core.Tests/SmokeTests.cs`:

```csharp
namespace DiskUsageInfo.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void Test_project_runs() => Assert.True(true);
}
```

- [ ] **Step 6: ビルドとテスト**

Run: `dotnet build DiskUsageInfo.sln` → 成功（警告 0 が望ましい）
Run: `dotnet test DiskUsageInfo.sln` → `SmokeTests` 1件 PASS

xUnit のバージョン（v2/v3）はテンプレート任せでよい。`[Fact]` / `Assert` の使い方は以降すべて両対応。

- [ ] **Step 7: SmokeTests.cs を削除してコミット**

```powershell
Remove-Item tests/DiskUsageInfo.Core.Tests/SmokeTests.cs
git add -A
git commit -m "chore: scaffold solution (Core, WPF app, tests)"
```

---

### Task 2: FsNode

**Files:**
- Create: `src/DiskUsageInfo.Core/Cleanup/CleanupCategory.cs`
- Create: `src/DiskUsageInfo.Core/Scanning/FsNode.cs`
- Test: `tests/DiskUsageInfo.Core.Tests/FsNodeTests.cs`

**Interfaces:**
- Produces:
  - `enum CleanupCategory { None, TempCache, Regenerable, TempExtension, Stale, Duplicate }`
  - `FsNode(string name, FsNode? parent, bool isDirectory, long size, FileAttributes attributes, DateTime lastWriteUtc, DateTime lastAccessUtc, bool isCloudPlaceholder = false)`
  - プロパティ: `Name, Parent, Children (List<FsNode>?; ファイルは null), IsDirectory, Size (internal set), FileCount (internal set), LastWriteUtc (internal set), LastAccessUtc, Attributes, AccessDenied (internal set), IsCloudPlaceholder, Cleanup (public set), FullPath`
  - `void Detach()`: 親の `Children` から外し、祖先の `Size` / `FileCount` を減算

- [ ] **Step 1: 失敗するテストを書く**

`tests/DiskUsageInfo.Core.Tests/FsNodeTests.cs`:

```csharp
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
```

- [ ] **Step 2: テストが失敗することを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: ビルドエラー（`FsNode` が存在しない）

- [ ] **Step 3: 実装**

`src/DiskUsageInfo.Core/Cleanup/CleanupCategory.cs`:

```csharp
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
```

`src/DiskUsageInfo.Core/Scanning/FsNode.cs`:

```csharp
using DiskUsageInfo.Core.Cleanup;

namespace DiskUsageInfo.Core.Scanning;

/// <summary>スキャン結果のツリーノード。ディレクトリは Children を持ち、ファイルは null。</summary>
public sealed class FsNode
{
    public FsNode(string name, FsNode? parent, bool isDirectory, long size,
                  FileAttributes attributes, DateTime lastWriteUtc, DateTime lastAccessUtc,
                  bool isCloudPlaceholder = false)
    {
        Name = name;
        Parent = parent;
        Children = isDirectory ? new List<FsNode>() : null;
        Size = size;
        FileCount = isDirectory ? 0 : 1;
        Attributes = attributes;
        LastWriteUtc = lastWriteUtc;
        LastAccessUtc = lastAccessUtc;
        IsCloudPlaceholder = isCloudPlaceholder;
    }

    /// <summary>ルートはスキャン対象のフルパス、それ以外はエントリ名。</summary>
    public string Name { get; }
    public FsNode? Parent { get; }
    /// <summary>サイズ降順（スキャナが集計時に並べ替える）。ファイルは null。</summary>
    public List<FsNode>? Children { get; }
    public bool IsDirectory => Children is not null;
    /// <summary>ディレクトリは配下合計。</summary>
    public long Size { get; internal set; }
    public int FileCount { get; internal set; }
    /// <summary>ディレクトリは自身と配下の最大値。</summary>
    public DateTime LastWriteUtc { get; internal set; }
    /// <summary>参考値。NTFS 既定では更新されないため判定に使わない。</summary>
    public DateTime LastAccessUtc { get; }
    public FileAttributes Attributes { get; }
    public bool AccessDenied { get; internal set; }
    /// <summary>OneDrive 等のオンデマンドファイル。ディスクを消費しないためサイズ 0。</summary>
    public bool IsCloudPlaceholder { get; }
    public CleanupCategory Cleanup { get; set; }

    public string FullPath => Parent is null ? Name : Path.Join(Parent.FullPath, Name);

    /// <summary>親から外し、祖先の Size / FileCount を減算する（削除後の更新用）。</summary>
    public void Detach()
    {
        if (Parent is null) throw new InvalidOperationException("ルートは切り離せません。");
        Parent.Children!.Remove(this);
        for (var p = Parent; p is not null; p = p.Parent)
        {
            p.Size -= Size;
            p.FileCount -= FileCount;
        }
    }
}
```

- [ ] **Step 4: テストが通ることを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: 4件 PASS

- [ ] **Step 5: コミット**

```powershell
git add -A
git commit -m "feat(core): add FsNode tree model and CleanupCategory"
```

---

### Task 3: DirectoryScanner（基本スキャンと集計）

**Files:**
- Create: `src/DiskUsageInfo.Core/Scanning/DirectoryScanner.cs`
- Create: `tests/DiskUsageInfo.Core.Tests/TempTree.cs`
- Test: `tests/DiskUsageInfo.Core.Tests/DirectoryScannerTests.cs`

**Interfaces:**
- Consumes: `FsNode`（Task 2）
- Produces:
  - `readonly record struct ScanProgress(long FileCount, long TotalBytes, int AccessDeniedCount)`
  - `DirectoryScanner { int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount; Task<FsNode> ScanAsync(string rootPath, IProgress<ScanProgress>? progress, CancellationToken ct) }`
  - 返るツリーは集計済み・`Children` サイズ降順

- [ ] **Step 1: テストヘルパを書く**

`tests/DiskUsageInfo.Core.Tests/TempTree.cs`:

```csharp
namespace DiskUsageInfo.Core.Tests;

/// <summary>%TEMP% 配下に使い捨てのディレクトリツリーを作る。</summary>
internal sealed class TempTree : IDisposable
{
    public string Root { get; } = Path.Join(Path.GetTempPath(), "dui-test-" + Guid.NewGuid().ToString("N"));

    public TempTree() => Directory.CreateDirectory(Root);

    public string Dir(string relative)
    {
        var p = Path.Join(Root, relative);
        Directory.CreateDirectory(p);
        return p;
    }

    public string File(string relative, int size, DateTime? lastWriteUtc = null, byte fill = 0)
    {
        var p = Path.Join(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        var bytes = new byte[size];
        Array.Fill(bytes, fill);
        System.IO.File.WriteAllBytes(p, bytes);
        if (lastWriteUtc is { } t) System.IO.File.SetLastWriteTimeUtc(p, t);
        return p;
    }

    /// <summary>ファイルまたはディレクトリの最終更新日時を設定する。ディレクトリは中身を作った後に呼ぶ。</summary>
    public void Touch(string relative, DateTime lastWriteUtc)
    {
        var p = Path.Join(Root, relative);
        if (Directory.Exists(p)) Directory.SetLastWriteTimeUtc(p, lastWriteUtc);
        else System.IO.File.SetLastWriteTimeUtc(p, lastWriteUtc);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
```

- [ ] **Step 2: 失敗するテストを書く**

`tests/DiskUsageInfo.Core.Tests/DirectoryScannerTests.cs`:

```csharp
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

        await new DirectoryScanner().ScanAsync(t.Root, progress, CancellationToken.None);

        Assert.Equal(2, progress.Last.FileCount);
        Assert.Equal(30, progress.Last.TotalBytes);
    }

    [Fact]
    public async Task Missing_root_throws()
    {
        var missing = Path.Join(Path.GetTempPath(), "dui-missing-" + Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => new DirectoryScanner().ScanAsync(missing, null, CancellationToken.None));
    }
}
```

- [ ] **Step 3: テストが失敗することを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: ビルドエラー（`DirectoryScanner` が存在しない）

- [ ] **Step 4: 実装**

`src/DiskUsageInfo.Core/Scanning/DirectoryScanner.cs`:

```csharp
using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.ExceptionServices;

namespace DiskUsageInfo.Core.Scanning;

public readonly record struct ScanProgress(long FileCount, long TotalBytes, int AccessDeniedCount);

/// <summary>
/// ディレクトリツリーを並列にスキャンして FsNode ツリーを返す。
/// ワーカー N 本がディレクトリ待ち行列を消費し、各ディレクトリの直下のみ列挙する。
/// リパースポイントは辿らず、アクセス拒否は AccessDenied を付けて続行する。
/// </summary>
public sealed class DirectoryScanner
{
    // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: OneDrive 等のオンデマンドファイル（.NET の enum に名前が無い）
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0,          // 既定は Hidden|System をスキップするので明示的に 0
        IgnoreInaccessible = false,    // アクセス拒否を例外で受け取り AccessDenied を付ける
        RecurseSubdirectories = false, // 再帰は自前
    };

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    private sealed class Counters
    {
        public long Files;
        public long Bytes;
        public int Denied;
        public int Pending;
    }

    public async Task<FsNode> ScanAsync(string rootPath, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        rootPath = Path.GetFullPath(rootPath);
        var info = new DirectoryInfo(rootPath);
        if (!info.Exists) throw new DirectoryNotFoundException($"ディレクトリが見つかりません: {rootPath}");
        var root = new FsNode(rootPath, null, true, 0, info.Attributes, info.LastWriteTimeUtc, info.LastAccessTimeUtc);

        var c = new Counters { Pending = 1 };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var queue = new BlockingCollection<FsNode>();
        queue.Add(root);

        var timer = progress is null ? null : new Timer(
            _ => progress.Report(new ScanProgress(Volatile.Read(ref c.Files), Volatile.Read(ref c.Bytes), Volatile.Read(ref c.Denied))),
            null, 200, 200);

        var workers = new Task[Math.Max(1, MaxDegreeOfParallelism)];
        for (int i = 0; i < workers.Length; i++)
        {
            workers[i] = Task.Run(() =>
            {
                try
                {
                    foreach (var dir in queue.GetConsumingEnumerable(cts.Token))
                    {
                        var subdirs = ScanOneLevel(dir, c);
                        Interlocked.Add(ref c.Pending, subdirs.Count);
                        foreach (var d in subdirs) queue.Add(d);
                        if (Interlocked.Decrement(ref c.Pending) == 0) queue.CompleteAdding();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    cts.Cancel(); // 他のワーカーが待ち続けないようにする
                    throw;
                }
            }, cts.Token);
        }

        var all = Task.WhenAll(workers);
        try
        {
            await all.ConfigureAwait(false);
        }
        catch
        {
            if (timer is not null) await timer.DisposeAsync().ConfigureAwait(false);
            var real = all.Exception?.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException);
            if (real is not null) ExceptionDispatchInfo.Throw(real);
            throw;
        }

        if (timer is not null) await timer.DisposeAsync().ConfigureAwait(false);
        Aggregate(root);
        progress?.Report(new ScanProgress(c.Files, c.Bytes, c.Denied));
        return root;
    }

    /// <summary>dir の直下を列挙して子ノードを作り、再帰対象のサブディレクトリを返す。</summary>
    private static List<FsNode> ScanOneLevel(FsNode dir, Counters c)
    {
        var subdirs = new List<FsNode>();
        try
        {
            var entries = new FileSystemEnumerable<FsNode>(dir.FullPath, (ref FileSystemEntry e) => ToNode(ref e, dir), Options);
            foreach (var node in entries)
            {
                dir.Children!.Add(node);
                if (node.IsDirectory)
                {
                    if ((node.Attributes & FileAttributes.ReparsePoint) == 0) subdirs.Add(node);
                }
                else
                {
                    Interlocked.Increment(ref c.Files);
                    Interlocked.Add(ref c.Bytes, node.Size);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            dir.AccessDenied = true;
            Interlocked.Increment(ref c.Denied);
        }
        return subdirs;
    }

    private static FsNode ToNode(ref FileSystemEntry entry, FsNode parent)
    {
        var attrs = entry.Attributes;
        bool cloud = (attrs & (RecallOnDataAccess | FileAttributes.Offline)) != 0;
        bool isDir = entry.IsDirectory;
        long size = isDir || cloud ? 0 : entry.Length;
        return new FsNode(entry.FileName.ToString(), parent, isDir, size, attrs,
            entry.LastWriteTimeUtc.UtcDateTime, entry.LastAccessTimeUtc.UtcDateTime, cloud);
    }

    /// <summary>ボトムアップに Size / FileCount / LastWriteUtc を確定し、Children をサイズ降順にする。</summary>
    private static void Aggregate(FsNode dir)
    {
        long size = 0;
        int files = 0;
        var last = dir.LastWriteUtc;
        foreach (var child in dir.Children!)
        {
            if (child.IsDirectory) Aggregate(child);
            size += child.Size;
            files += child.FileCount;
            if (child.LastWriteUtc > last) last = child.LastWriteUtc;
        }
        dir.Size = size;
        dir.FileCount = files;
        dir.LastWriteUtc = last;
        dir.Children.Sort(static (a, b) => b.Size.CompareTo(a.Size));
    }
}
```

- [ ] **Step 5: テストが通ることを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: 全件 PASS（FsNode 4件 + Scanner 5件）

- [ ] **Step 6: コミット**

```powershell
git add -A
git commit -m "feat(core): add parallel DirectoryScanner with bottom-up aggregation"
```

---

### Task 4: DirectoryScanner（ジャンクション・アクセス拒否・中止・プレースホルダ）

**Files:**
- Modify: `src/DiskUsageInfo.Core/Scanning/DirectoryScanner.cs`（テストが落ちた箇所のみ）
- Test: `tests/DiskUsageInfo.Core.Tests/DirectoryScannerTests.cs`（追記）

**Interfaces:**
- Consumes / Produces: Task 3 と同じ。挙動の追加のみ。

- [ ] **Step 1: テストを追記**

`DirectoryScannerTests.cs` の先頭に using を追加:

```csharp
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
```

クラス内に追記:

```csharp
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
```

- [ ] **Step 2: テストを実行**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: 4件とも PASS（Task 3 の実装がそのまま満たすはず）。落ちた場合は落ちた挙動だけを `DirectoryScanner.cs` で直す。想定される修正点:
- ジャンクションが辿られる → `ToNode` で `entry.Attributes` に `ReparsePoint` が入っているか確認（`FileSystemEntry.Attributes` は入る）
- アクセス拒否で例外が伝播する → `ScanOneLevel` の catch が `FileSystemEnumerable` の `foreach` 開始（列挙子生成）を含んでいるか確認

- [ ] **Step 3: コミット**

```powershell
git add -A
git commit -m "test(core): cover junctions, access denied, cancellation, cloud placeholders"
```

---

### Task 5: KnownLocations

**Files:**
- Create: `src/DiskUsageInfo.Core/Cleanup/KnownLocations.cs`
- Test: `tests/DiskUsageInfo.Core.Tests/KnownLocationsTests.cs`

**Interfaces:**
- Produces:
  - `KnownLocations(IEnumerable<string> paths)`: フルパス化・末尾区切り除去して保持
  - `IReadOnlyList<string> Paths`
  - `bool Contains(string directoryPath)`: 既知パスと同一またはその配下なら true（大文字小文字無視）
  - `static KnownLocations CreateDefault()`: 実行環境から既知パスを解決（存在するものだけ）

- [ ] **Step 1: 失敗するテストを書く**

`tests/DiskUsageInfo.Core.Tests/KnownLocationsTests.cs`:

```csharp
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
```

- [ ] **Step 2: テストが失敗することを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: ビルドエラー（`KnownLocations` が存在しない）

- [ ] **Step 3: 実装**

`src/DiskUsageInfo.Core/Cleanup/KnownLocations.cs`:

```csharp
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
```

- [ ] **Step 4: テストが通ることを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: 全件 PASS

- [ ] **Step 5: コミット**

```powershell
git add -A
git commit -m "feat(core): add KnownLocations for temp/cache path matching"
```

---

### Task 6: CleanupAnalyzer

**Files:**
- Create: `src/DiskUsageInfo.Core/Cleanup/CleanupAnalyzer.cs`
- Test: `tests/DiskUsageInfo.Core.Tests/CleanupAnalyzerTests.cs`

**Interfaces:**
- Consumes: `FsNode`, `CleanupCategory`, `KnownLocations`, `DirectoryScanner`（テストで実ツリーを作るため）
- Produces: `static void CleanupAnalyzer.Analyze(FsNode root, TimeSpan staleThreshold, DateTime nowUtc, KnownLocations known)`
  - 全ノードの `Cleanup` を設定し直す。該当ノードの配下は `None` にする

- [ ] **Step 1: 失敗するテストを書く**

`tests/DiskUsageInfo.Core.Tests/CleanupAnalyzerTests.cs`:

```csharp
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
}
```

- [ ] **Step 2: テストが失敗することを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: ビルドエラー（`CleanupAnalyzer` が存在しない）

- [ ] **Step 3: 実装**

`src/DiskUsageInfo.Core/Cleanup/CleanupAnalyzer.cs`:

```csharp
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Cleanup;

/// <summary>
/// ツリーを一巡して各ノードの Cleanup を設定する。
/// 優先順位: TempCache > Regenerable > TempExtension > Stale。該当したノードの配下は None にする。
/// </summary>
public static class CleanupAnalyzer
{
    private static readonly HashSet<string> RegenerableNames =
        new(StringComparer.OrdinalIgnoreCase) { "node_modules", ".vs", "__pycache__" };

    private static readonly HashSet<string> BuildOutputNames =
        new(StringComparer.OrdinalIgnoreCase) { "bin", "obj" };

    private static readonly HashSet<string> ProjectExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".csproj", ".fsproj", ".vbproj", ".vcxproj", ".sln", ".slnx" };

    private static readonly HashSet<string> TempExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp", ".bak", ".old", ".log", ".dmp", ".etl", ".chk", ".crdownload", ".part" };

    public static void Analyze(FsNode root, TimeSpan staleThreshold, DateTime nowUtc, KnownLocations known)
    {
        var cutoff = nowUtc - staleThreshold;
        Visit(root, root.FullPath, cutoff, known);
    }

    private static void Visit(FsNode node, string path, DateTime cutoff, KnownLocations known)
    {
        node.Cleanup = Classify(node, path, cutoff, known);
        if (node.Children is null) return;
        if (node.Cleanup != CleanupCategory.None)
        {
            foreach (var child in node.Children) Clear(child);
            return;
        }
        foreach (var child in node.Children)
        {
            // TempCache の前方一致はディレクトリにしか要らないので、ファイルにはパスを組み立てない
            Visit(child, child.IsDirectory ? Path.Join(path, child.Name) : path, cutoff, known);
        }
    }

    private static void Clear(FsNode node)
    {
        node.Cleanup = CleanupCategory.None;
        if (node.Children is null) return;
        foreach (var child in node.Children) Clear(child);
    }

    private static CleanupCategory Classify(FsNode node, string path, DateTime cutoff, KnownLocations known)
    {
        if (node.IsDirectory)
        {
            if (known.Contains(path)) return CleanupCategory.TempCache;
            if (IsRegenerable(node)) return CleanupCategory.Regenerable;
        }
        else if (IsTempFile(node.Name))
        {
            return CleanupCategory.TempExtension;
        }
        if (node.Size > 0 && node.LastWriteUtc < cutoff) return CleanupCategory.Stale;
        return CleanupCategory.None;
    }

    private static bool IsRegenerable(FsNode dir)
    {
        if (RegenerableNames.Contains(dir.Name)) return true;
        if (!BuildOutputNames.Contains(dir.Name) || dir.Parent is null) return false;
        foreach (var sibling in dir.Parent.Children!)
        {
            if (!sibling.IsDirectory && ProjectExtensions.Contains(Path.GetExtension(sibling.Name))) return true;
        }
        return false;
    }

    private static bool IsTempFile(string name)
        => name.StartsWith("~$", StringComparison.Ordinal) || TempExtensions.Contains(Path.GetExtension(name));
}
```

- [ ] **Step 4: テストが通ることを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: 全件 PASS

- [ ] **Step 5: コミット**

```powershell
git add -A
git commit -m "feat(core): add CleanupAnalyzer (temp/cache, regenerable, temp extension, stale)"
```

---

### Task 7: DuplicateFinder

**Files:**
- Create: `src/DiskUsageInfo.Core/Duplicates/DuplicateFinder.cs`
- Test: `tests/DiskUsageInfo.Core.Tests/DuplicateFinderTests.cs`

**Interfaces:**
- Consumes: `FsNode`, `DirectoryScanner`（テスト）
- Produces:
  - `sealed record DuplicateGroup(long FileSize, IReadOnlyList<FsNode> Files)`（`Files` は `LastWriteUtc` 降順）
  - `DuplicateFinder { long MinFileSize { get; init; } = 1 MB; Task<IReadOnlyList<DuplicateGroup>> FindAsync(FsNode root, IProgress<int>? progress, CancellationToken ct) }`
  - 結果は `FileSize` 降順。`progress` はハッシュ計算済みファイル数

- [ ] **Step 1: 失敗するテストを書く**

`tests/DiskUsageInfo.Core.Tests/DuplicateFinderTests.cs`:

```csharp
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
```

- [ ] **Step 2: テストが失敗することを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: ビルドエラー（`DuplicateFinder` が存在しない）

- [ ] **Step 3: 実装**

`src/DiskUsageInfo.Core/Duplicates/DuplicateFinder.cs`:

```csharp
using System.Security.Cryptography;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.Core.Duplicates;

/// <summary>内容が同一のファイル群。Files は LastWriteUtc 降順（先頭が「保持」候補）。</summary>
public sealed record DuplicateGroup(long FileSize, IReadOnlyList<FsNode> Files);

/// <summary>
/// サイズ → 先頭 64 KB の SHA-256 → 全体の SHA-256 の3段階で重複を絞り込む。
/// ponytail: ハッシュは逐次実行。遅ければ Parallel.ForEach でグループ単位に並列化する。
/// </summary>
public sealed class DuplicateFinder
{
    private const int HeadBytes = 64 * 1024;

    public long MinFileSize { get; init; } = 1L << 20;

    public Task<IReadOnlyList<DuplicateGroup>> FindAsync(FsNode root, IProgress<int>? progress, CancellationToken ct)
        => Task.Run(() => Find(root, progress, ct), ct);

    private IReadOnlyList<DuplicateGroup> Find(FsNode root, IProgress<int>? progress, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<FsNode>>();
        Collect(root, bySize);

        int hashed = 0;
        var result = new List<DuplicateGroup>();
        foreach (var (size, files) in bySize)
        {
            if (files.Count < 2) continue;
            foreach (var headGroup in GroupByHash(files, HeadBytes, ref hashed, progress, ct))
            {
                foreach (var fullGroup in GroupByHash(headGroup, null, ref hashed, progress, ct))
                {
                    fullGroup.Sort(static (a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));
                    result.Add(new DuplicateGroup(size, fullGroup));
                }
            }
        }
        result.Sort(static (a, b) => b.FileSize.CompareTo(a.FileSize));
        return result;
    }

    private void Collect(FsNode node, Dictionary<long, List<FsNode>> bySize)
    {
        if (node.Children is null)
        {
            if (node.Size < MinFileSize || node.IsCloudPlaceholder) return;
            if (!bySize.TryGetValue(node.Size, out var list)) bySize[node.Size] = list = new List<FsNode>();
            list.Add(node);
            return;
        }
        foreach (var child in node.Children) Collect(child, bySize);
    }

    /// <summary>headBytes が null なら全体をハッシュする。読めないファイルは除外。2件以上のグループのみ返す。</summary>
    private static List<List<FsNode>> GroupByHash(List<FsNode> files, int? headBytes, ref int hashed,
                                                  IProgress<int>? progress, CancellationToken ct)
    {
        var groups = new Dictionary<string, List<FsNode>>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var key = TryHash(f.FullPath, headBytes);
            progress?.Report(++hashed);
            if (key is null) continue;
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new List<FsNode>();
            g.Add(f);
        }
        return groups.Values.Where(g => g.Count >= 2).ToList();
    }

    private static string? TryHash(string path, int? headBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
            if (headBytes is null) return Convert.ToHexString(SHA256.HashData(fs));
            var buffer = new byte[headBytes.Value];
            int read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, read)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
```

- [ ] **Step 4: テストが通ることを確認**

Run: `dotnet test tests/DiskUsageInfo.Core.Tests`
Expected: 全件 PASS

- [ ] **Step 5: コミット**

```powershell
git add -A
git commit -m "feat(core): add DuplicateFinder (size -> head hash -> full hash)"
```

---

### Task 8: App の骨格（MVVM 基盤・スキャン・ツリー）

**Files:**
- Create: `src/DiskUsageInfo.App/ViewModels/ObservableObject.cs`
- Create: `src/DiskUsageInfo.App/ViewModels/RelayCommand.cs`
- Create: `src/DiskUsageInfo.App/ViewModels/SizeFormat.cs`
- Create: `src/DiskUsageInfo.App/ViewModels/CleanupLabels.cs`
- Create: `src/DiskUsageInfo.App/ViewModels/NodeViewModel.cs`
- Create: `src/DiskUsageInfo.App/ViewModels/MainViewModel.cs`
- Modify: `src/DiskUsageInfo.App/App.xaml.cs`
- Modify: `src/DiskUsageInfo.App/MainWindow.xaml`, `MainWindow.xaml.cs`（テンプレートを置き換え）

**Interfaces:**
- Consumes: `DirectoryScanner`, `ScanProgress`, `FsNode`, `CleanupCategory`
- Produces:
  - `ObservableObject { bool SetProperty<T>(ref T field, T value, string? name); void OnPropertyChanged(string? name) }`
  - `RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand { void RaiseCanExecuteChanged() }`
  - `static string SizeFormat.Format(long bytes)`
  - `static class CleanupLabels { Title(CleanupCategory), Safety(CleanupCategory), Badge(CleanupCategory) }`
  - `NodeViewModel(FsNode node, NodeViewModel? parent) { Node, Name, SizeText, Percent, PercentText, Badge, Children (遅延), IsExpanded, IsSelected, NodeViewModel? Reveal(FsNode target) }`
  - `MainViewModel { Drives, SelectedPath, IsScanning, ProgressText, AccessDeniedCount, TreeRoots, DisplayRoot, SelectedNode, Breadcrumbs, ScanCommand, CancelCommand, Task ScanAsync() }`
  - `MainViewModel` の `_root` フィールドと `RebuildTree()` は後続タスクが使う

- [ ] **Step 1: MVVM 基盤**

`src/DiskUsageInfo.App/ViewModels/ObservableObject.cs`:

```csharp
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DiskUsageInfo.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
```

`src/DiskUsageInfo.App/ViewModels/RelayCommand.cs`:

```csharp
using System.Windows.Input;

namespace DiskUsageInfo.App.ViewModels;

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => execute();
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
```

`src/DiskUsageInfo.App/ViewModels/SizeFormat.cs`:

```csharp
namespace DiskUsageInfo.App.ViewModels;

public static class SizeFormat
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Format(long bytes)
    {
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.##} {Units[u]}";
    }
}
```

`src/DiskUsageInfo.App/ViewModels/CleanupLabels.cs`:

```csharp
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
```

- [ ] **Step 2: NodeViewModel**

`src/DiskUsageInfo.App/ViewModels/NodeViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.ViewModels;

/// <summary>ツリーの1行。Children は最初にアクセスされたときに生成する。</summary>
public sealed class NodeViewModel(FsNode node, NodeViewModel? parent) : ObservableObject
{
    private ObservableCollection<NodeViewModel>? _children;
    private bool _isExpanded;
    private bool _isSelected;

    public FsNode Node { get; } = node;
    public NodeViewModel? Parent { get; } = parent;
    public string Name => Node.Name;
    public string SizeText => SizeFormat.Format(Node.Size);
    public double Percent => Node.Parent is { Size: > 0 } p ? 100.0 * Node.Size / p.Size : 100;
    public string PercentText => $"{Percent:0.#}%";
    public string Badge => CleanupLabels.Badge(Node.Cleanup);

    public ObservableCollection<NodeViewModel> Children
        => _children ??= new ObservableCollection<NodeViewModel>((Node.Children ?? []).Select(c => new NodeViewModel(c, this)));

    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    /// <summary>target までの経路を展開し、target の ViewModel を返す。配下に無ければ null。</summary>
    public NodeViewModel? Reveal(FsNode target)
    {
        var chain = new Stack<FsNode>();
        for (var n = target; n is not null && n != Node; n = n.Parent) chain.Push(n);
        var vm = this;
        while (chain.Count > 0)
        {
            var next = chain.Pop();
            vm.IsExpanded = true;
            var child = vm.Children.FirstOrDefault(c => c.Node == next);
            if (child is null) return null;
            vm = child;
        }
        return vm;
    }
}
```

- [ ] **Step 3: MainViewModel（スキャンとツリーまで）**

`src/DiskUsageInfo.App/ViewModels/MainViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly DirectoryScanner _scanner = new();
    private CancellationTokenSource? _cts;
    private FsNode? _root;
    private string _selectedPath;
    private bool _isScanning;
    private string _progressText = "";
    private int _accessDeniedCount;
    private FsNode? _displayRoot;
    private FsNode? _selectedNode;

    public MainViewModel()
    {
        Drives = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => d.Name)
            .ToList();
        _selectedPath = Drives.FirstOrDefault() ?? @"C:\";
        ScanCommand = new RelayCommand(async () => await ScanAsync(), () => !IsScanning);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsScanning);
    }

    public IReadOnlyList<string> Drives { get; }
    public string SelectedPath { get => _selectedPath; set => SetProperty(ref _selectedPath, value); }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (!SetProperty(ref _isScanning, value)) return;
            ScanCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
        }
    }

    public string ProgressText { get => _progressText; set => SetProperty(ref _progressText, value); }
    public int AccessDeniedCount { get => _accessDeniedCount; private set => SetProperty(ref _accessDeniedCount, value); }

    public ObservableCollection<NodeViewModel> TreeRoots { get; } = new();

    /// <summary>サンバーストの中心ノード。</summary>
    public FsNode? DisplayRoot
    {
        get => _displayRoot;
        set
        {
            if (SetProperty(ref _displayRoot, value)) OnPropertyChanged(nameof(Breadcrumbs));
        }
    }

    public IReadOnlyList<FsNode> Breadcrumbs
    {
        get
        {
            var list = new List<FsNode>();
            for (var n = DisplayRoot; n is not null; n = n.Parent) list.Add(n);
            list.Reverse();
            return list;
        }
    }

    /// <summary>3ペインで共有する選択ノード。設定するとツリー側の経路を展開して選択する。</summary>
    public FsNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (!SetProperty(ref _selectedNode, value) || value is null) return;
            if (TreeRoots.FirstOrDefault()?.Reveal(value) is { } vm) vm.IsSelected = true;
        }
    }

    public RelayCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }

    public async Task ScanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        _root = null;
        TreeRoots.Clear();
        DisplayRoot = null;
        SelectedNode = null;
        AccessDeniedCount = 0;
        _cts = new CancellationTokenSource();
        var progress = new Progress<ScanProgress>(p =>
        {
            ProgressText = $"{p.FileCount:N0} 件 / {SizeFormat.Format(p.TotalBytes)}";
            AccessDeniedCount = p.AccessDeniedCount;
        });
        try
        {
            _root = await _scanner.ScanAsync(SelectedPath, progress, _cts.Token);
            RebuildTree();
            DisplayRoot = _root;
            ProgressText = $"完了: {_root.FileCount:N0} 件 / {SizeFormat.Format(_root.Size)}";
        }
        catch (OperationCanceledException)
        {
            ProgressText = "中止しました";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ProgressText = ex.Message;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsScanning = false;
        }
    }

    /// <summary>ツリーの ViewModel を作り直し、選択ノードまで展開する（判定・削除後の更新用）。</summary>
    private void RebuildTree()
    {
        TreeRoots.Clear();
        if (_root is null) return;
        var rootVm = new NodeViewModel(_root, null) { IsExpanded = true };
        TreeRoots.Add(rootVm);
        if (SelectedNode is { } sel && rootVm.Reveal(sel) is { } vm) vm.IsSelected = true;
    }
}
```

- [ ] **Step 4: App.xaml.cs に未処理例外ハンドラ**

`src/DiskUsageInfo.App/App.xaml.cs` を次の内容にする:

```csharp
using System.Windows;

namespace DiskUsageInfo.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.ToString(), "予期しないエラー", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
    }
}
```

- [ ] **Step 5: MainWindow（ツールバー・ツリー・空のペイン）**

`src/DiskUsageInfo.App/MainWindow.xaml` を次の内容にする:

```xml
<Window x:Class="DiskUsageInfo.App.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="DiskUsageInfo" Height="800" Width="1280">
  <DockPanel>
    <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="6">
      <ComboBox Width="80" ItemsSource="{Binding Drives}" SelectedItem="{Binding SelectedPath}" />
      <TextBox Width="360" Margin="6,0" Text="{Binding SelectedPath}" VerticalContentAlignment="Center" />
      <Button Content="フォルダ選択…" Click="BrowseFolder_Click" Padding="8,2" />
      <Button Content="スキャン" Command="{Binding ScanCommand}" Margin="12,0,0,0" Padding="12,2" />
      <Button Content="中止" Command="{Binding CancelCommand}" Margin="6,0" Padding="12,2" />
      <TextBlock Text="{Binding ProgressText}" VerticalAlignment="Center" Margin="12,0" />
    </StackPanel>

    <StatusBar DockPanel.Dock="Bottom">
      <TextBlock Text="{Binding AccessDeniedCount, StringFormat='アクセス拒否: {0} フォルダ'}" />
    </StatusBar>

    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="3*" />
        <ColumnDefinition Width="Auto" />
        <ColumnDefinition Width="4*" />
        <ColumnDefinition Width="Auto" />
        <ColumnDefinition Width="3*" />
      </Grid.ColumnDefinitions>

      <TreeView Grid.Column="0" ItemsSource="{Binding TreeRoots}"
                VirtualizingStackPanel.IsVirtualizing="True"
                VirtualizingStackPanel.VirtualizationMode="Recycling"
                SelectedItemChanged="Tree_SelectedItemChanged">
        <TreeView.ItemContainerStyle>
          <Style TargetType="TreeViewItem">
            <Setter Property="IsExpanded" Value="{Binding IsExpanded, Mode=TwoWay}" />
            <Setter Property="IsSelected" Value="{Binding IsSelected, Mode=TwoWay}" />
            <EventSetter Event="Selected" Handler="TreeViewItem_Selected" />
          </Style>
        </TreeView.ItemContainerStyle>
        <TreeView.ItemTemplate>
          <HierarchicalDataTemplate ItemsSource="{Binding Children}">
            <StackPanel Orientation="Horizontal">
              <Border Background="#FFE0B2" CornerRadius="3" Padding="3,0" Margin="0,0,4,0"
                      Visibility="{Binding Badge, Converter={x:Static local:StringToVisibility.Instance}}">
                <TextBlock Text="{Binding Badge}" FontSize="10" />
              </Border>
              <TextBlock Text="{Binding Name}" />
              <TextBlock Text="{Binding SizeText}" Foreground="Gray" Margin="8,0,0,0" />
              <Rectangle Width="{Binding Percent}" Height="8" Fill="SteelBlue" Margin="8,0,0,0" VerticalAlignment="Center" />
              <TextBlock Text="{Binding PercentText}" Foreground="Gray" Margin="4,0,0,0" />
            </StackPanel>
          </HierarchicalDataTemplate>
        </TreeView.ItemTemplate>
      </TreeView>

      <GridSplitter Grid.Column="1" Width="4" HorizontalAlignment="Stretch" />

      <Border Grid.Column="2" x:Name="SunburstHost">
        <TextBlock Text="円グラフ（Task 9 で実装）" HorizontalAlignment="Center" VerticalAlignment="Center" Foreground="Gray" />
      </Border>

      <GridSplitter Grid.Column="3" Width="4" HorizontalAlignment="Stretch" />

      <Border Grid.Column="4" x:Name="CleanupHost">
        <TextBlock Text="整理候補（Task 10 で実装）" HorizontalAlignment="Center" VerticalAlignment="Center" Foreground="Gray" />
      </Border>
    </Grid>
  </DockPanel>
</Window>
```

`Window` 要素に `xmlns:local="clr-namespace:DiskUsageInfo.App"` を追加する（`StringToVisibility` のため）。

`src/DiskUsageInfo.App/StringToVisibility.cs`（空文字ならバッジを隠す）:

```csharp
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace DiskUsageInfo.App;

public sealed class StringToVisibility : IValueConverter
{
    public static readonly StringToVisibility Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
```

`src/DiskUsageInfo.App/MainWindow.xaml.cs`:

```csharp
using System.Windows;
using System.Windows.Controls;
using DiskUsageInfo.App.ViewModels;

namespace DiskUsageInfo.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = _vm.SelectedPath };
        if (dlg.ShowDialog(this) == true) _vm.SelectedPath = dlg.FolderName;
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        => _vm.SelectedNode = (e.NewValue as NodeViewModel)?.Node;

    private void TreeViewItem_Selected(object sender, RoutedEventArgs e)
    {
        // Selected は子からもバブルするので、自分自身が選ばれたときだけスクロールする
        if (ReferenceEquals(sender, e.OriginalSource) && sender is TreeViewItem item) item.BringIntoView();
    }
}
```

- [ ] **Step 6: ビルドと動作確認**

Run: `dotnet build src/DiskUsageInfo.App` → 成功
Run: `dotnet run --project src/DiskUsageInfo.App`（バックグラウンド起動）

確認項目（windev-mcp の `app_launch` + `ui_screenshot` が使えればそれで、無ければ手動）:
- ウィンドウが開き、ドライブ一覧に `C:\` がある
- 小さいフォルダ（例: このリポジトリ）を選んでスキャン → ツリーにサイズ降順で表示、進捗テキストが「完了: N 件 / X MB」になる
- `C:\` をスキャン → 進捗が更新され、中止ボタンで「中止しました」になる
- ツリーの行にサイズ・割合バー・割合が出る

- [ ] **Step 7: コミット**

```powershell
git add -A
git commit -m "feat(app): WPF shell with scan toolbar and size tree"
```

---

### Task 9: SunburstControl

**Files:**
- Create: `src/DiskUsageInfo.App/Controls/SunburstControl.cs`
- Modify: `src/DiskUsageInfo.App/MainWindow.xaml`（`SunburstHost` の中身を置き換え）
- Modify: `src/DiskUsageInfo.App/MainWindow.xaml.cs`（パンくずクリック）

**Interfaces:**
- Consumes: `FsNode`, `CleanupCategory`, `SizeFormat`, `MainViewModel.DisplayRoot / SelectedNode / Breadcrumbs`
- Produces: `SunburstControl : Canvas` 依存プロパティ `Root (FsNode?, TwoWay)`, `SelectedNode (FsNode?, TwoWay)`, `MaxDepth (int, 5)`, `HighlightCleanup (bool)`、メソッド `void Refresh()`

- [ ] **Step 1: コントロール実装**

`src/DiskUsageInfo.App/Controls/SunburstControl.cs`:

```csharp
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DiskUsageInfo.App.ViewModels;
using DiskUsageInfo.Core.Cleanup;
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.Controls;

/// <summary>
/// サンバースト円グラフ。Root を中心に MaxDepth 段まで、1セグメント = 1 Path で描く。
/// ディレクトリをクリックすると Root がそのノードになり、中心円をクリックすると一つ上に戻る。
/// </summary>
public sealed class SunburstControl : Canvas
{
    private const double MinSweepDeg = 0.5;

    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(
        nameof(Root), typeof(FsNode), typeof(SunburstControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SunburstControl)d).Rebuild()));

    public static readonly DependencyProperty SelectedNodeProperty = DependencyProperty.Register(
        nameof(SelectedNode), typeof(FsNode), typeof(SunburstControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SunburstControl)d).UpdateSelection()));

    public static readonly DependencyProperty MaxDepthProperty = DependencyProperty.Register(
        nameof(MaxDepth), typeof(int), typeof(SunburstControl),
        new PropertyMetadata(5, (d, _) => ((SunburstControl)d).Rebuild()));

    public static readonly DependencyProperty HighlightCleanupProperty = DependencyProperty.Register(
        nameof(HighlightCleanup), typeof(bool), typeof(SunburstControl),
        new PropertyMetadata(false, (d, _) => ((SunburstControl)d).Rebuild()));

    public FsNode? Root { get => (FsNode?)GetValue(RootProperty); set => SetValue(RootProperty, value); }
    public FsNode? SelectedNode { get => (FsNode?)GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }
    public int MaxDepth { get => (int)GetValue(MaxDepthProperty); set => SetValue(MaxDepthProperty, value); }
    public bool HighlightCleanup { get => (bool)GetValue(HighlightCleanupProperty); set => SetValue(HighlightCleanupProperty, value); }

    private readonly Dictionary<FsNode, Path> _paths = new();
    private readonly DispatcherTimer _resizeTimer;
    private Path? _selectedPath;

    public SunburstControl()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); Rebuild(); };
        SizeChanged += (_, _) => { _resizeTimer.Stop(); _resizeTimer.Start(); };
    }

    /// <summary>判定結果が変わったときなど、外部から再描画する。</summary>
    public void Refresh() => Rebuild();

    private void Rebuild()
    {
        Children.Clear();
        _paths.Clear();
        _selectedPath = null;
        var root = Root;
        if (root is null || ActualWidth < 20 || ActualHeight < 20) return;

        double cx = ActualWidth / 2, cy = ActualHeight / 2;
        double radius = Math.Min(cx, cy) - 4;
        double r0 = radius * 0.18;
        double ring = (radius - r0) / Math.Max(1, MaxDepth);

        var center = new Ellipse
        {
            Width = r0 * 2, Height = r0 * 2,
            Fill = Brushes.WhiteSmoke, Stroke = Brushes.Gray,
            Cursor = root.Parent is null ? Cursors.Arrow : Cursors.Hand,
            ToolTip = Tip(root),
        };
        SetLeft(center, cx - r0);
        SetTop(center, cy - r0);
        center.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (root.Parent is not null) Root = root.Parent;
        };
        Children.Add(center);

        if (root.Size <= 0) return;
        double angle = 0;
        int hueIndex = 0;
        foreach (var child in root.Children!)
        {
            double sweep = 360.0 * child.Size / root.Size;
            if (sweep < MinSweepDeg) break; // サイズ降順なので以降はすべて小さい
            double hue = hueIndex++ * 137.508 % 360; // 黄金角で隣同士の色相を離す
            AddArc(child, 1, angle, sweep, hue, cx, cy, r0, ring);
            angle += sweep;
        }
        UpdateSelection();
    }

    private void AddArc(FsNode node, int depth, double start, double sweep, double hue,
                        double cx, double cy, double r0, double ring)
    {
        double rIn = r0 + (depth - 1) * ring, rOut = rIn + ring;
        bool dimmed = HighlightCleanup && node.Cleanup == CleanupCategory.None;
        var path = new Path
        {
            Data = BuildArc(cx, cy, rIn, rOut, start, sweep),
            Fill = dimmed ? Brushes.LightGray
                          : new SolidColorBrush(Hsv(hue, node.IsDirectory ? 0.65 - depth * 0.07 : 0.3, 0.72 + depth * 0.05)),
            Stroke = Brushes.White,
            StrokeThickness = 0.5,
            ToolTip = Tip(node),
            Cursor = Cursors.Hand,
        };
        path.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            SelectedNode = node;
            if (node.IsDirectory && node.Children!.Count > 0) Root = node;
        };
        Children.Add(path);
        _paths[node] = path;

        if (depth >= MaxDepth || node.Children is null || node.Size <= 0) return;
        double angle = start;
        foreach (var child in node.Children)
        {
            double childSweep = sweep * child.Size / node.Size;
            if (childSweep < MinSweepDeg) break;
            AddArc(child, depth + 1, angle, childSweep, hue, cx, cy, r0, ring);
            angle += childSweep;
        }
    }

    private void UpdateSelection()
    {
        if (_selectedPath is not null)
        {
            _selectedPath.Stroke = Brushes.White;
            _selectedPath.StrokeThickness = 0.5;
            SetZIndex(_selectedPath, 0);
        }
        _selectedPath = SelectedNode is { } n && _paths.TryGetValue(n, out var p) ? p : null;
        if (_selectedPath is not null)
        {
            _selectedPath.Stroke = Brushes.Black;
            _selectedPath.StrokeThickness = 2;
            SetZIndex(_selectedPath, 1);
        }
    }

    /// <summary>12時方向を 0°、時計回りの扇形（ドーナツの一片）。</summary>
    private static StreamGeometry BuildArc(double cx, double cy, double rIn, double rOut, double startDeg, double sweepDeg)
    {
        sweepDeg = Math.Min(sweepDeg, 359.99); // 360° ちょうどは始点=終点で描けない
        double a0 = startDeg * Math.PI / 180, a1 = (startDeg + sweepDeg) * Math.PI / 180;
        bool large = sweepDeg > 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(rOut, a0), isFilled: true, isClosed: true);
            ctx.ArcTo(P(rOut, a1), new Size(rOut, rOut), 0, large, SweepDirection.Clockwise, true, false);
            ctx.LineTo(P(rIn, a1), true, false);
            ctx.ArcTo(P(rIn, a0), new Size(rIn, rIn), 0, large, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        return g;

        Point P(double r, double a) => new(cx + r * Math.Sin(a), cy - r * Math.Cos(a));
    }

    private static Color Hsv(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = (h / 60) switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private static string Tip(FsNode n)
    {
        var pct = n.Parent is { Size: > 0 } p ? $"{100.0 * n.Size / p.Size:0.#}%" : "100%";
        return $"{n.Name}\n{SizeFormat.Format(n.Size)} ({pct})\n最終更新: {n.LastWriteUtc.ToLocalTime():yyyy/MM/dd}\n最終アクセス(参考): {n.LastAccessUtc.ToLocalTime():yyyy/MM/dd}";
    }
}
```

- [ ] **Step 2: MainWindow に組み込む**

`MainWindow.xaml` の `Window` 要素に `xmlns:ctrl="clr-namespace:DiskUsageInfo.App.Controls"` を追加し、`SunburstHost` の `Border` を次に置き換える:

```xml
      <DockPanel Grid.Column="2">
        <ItemsControl DockPanel.Dock="Top" ItemsSource="{Binding Breadcrumbs}" Margin="4">
          <ItemsControl.ItemsPanel>
            <ItemsPanelTemplate>
              <WrapPanel Orientation="Horizontal" />
            </ItemsPanelTemplate>
          </ItemsControl.ItemsPanel>
          <ItemsControl.ItemTemplate>
            <DataTemplate>
              <StackPanel Orientation="Horizontal">
                <Button Content="{Binding Name}" Tag="{Binding}" Click="Breadcrumb_Click" Padding="6,1" Margin="0,0,2,0" />
                <TextBlock Text="›" VerticalAlignment="Center" Margin="0,0,4,0" />
              </StackPanel>
            </DataTemplate>
          </ItemsControl.ItemTemplate>
        </ItemsControl>
        <ctrl:SunburstControl x:Name="Sunburst"
                              Root="{Binding DisplayRoot, Mode=TwoWay}"
                              SelectedNode="{Binding SelectedNode, Mode=TwoWay}" />
      </DockPanel>
```

`MainWindow.xaml.cs` に追加:

```csharp
    private void Breadcrumb_Click(object sender, RoutedEventArgs e)
        => _vm.DisplayRoot = (Core.Scanning.FsNode)((Button)sender).Tag;
```

- [ ] **Step 3: ビルドと動作確認**

Run: `dotnet build src/DiskUsageInfo.App` → 成功
Run: アプリを起動しリポジトリまたは `C:\Users\<user>` をスキャン

確認項目:
- 中央に円グラフが出て、サイズ降順に色分けされている
- セグメントにホバーで名前・サイズ・割合・日付のツールチップ
- ディレクトリのセグメントをクリック → そのフォルダが中心になり、パンくずが伸び、ツリーもそこまで展開・選択される
- 中心円をクリック → 一つ上に戻る。パンくずのボタンでも移動できる
- ツリーで行を選ぶ → 円グラフの該当セグメントが黒枠になる（表示範囲内の場合）
- ウィンドウをリサイズしてもレイアウトが追従する

- [ ] **Step 4: コミット**

```powershell
git add -A
git commit -m "feat(app): sunburst chart with breadcrumb navigation"
```

---

### Task 10: 整理候補ペインとしきい値

**Files:**
- Create: `src/DiskUsageInfo.App/ViewModels/CleanupItemViewModel.cs`
- Create: `src/DiskUsageInfo.App/ViewModels/CleanupGroupViewModel.cs`
- Modify: `src/DiskUsageInfo.App/ViewModels/MainViewModel.cs`
- Modify: `src/DiskUsageInfo.App/MainWindow.xaml`（`CleanupHost` の中身・ステータスバー・ハイライト切替）
- Modify: `src/DiskUsageInfo.App/MainWindow.xaml.cs`

**Interfaces:**
- Consumes: `CleanupAnalyzer`, `KnownLocations`, `CleanupCategory`, `CleanupLabels`, `SunburstControl.Refresh()`
- Produces:
  - `CleanupItemViewModel(FsNode node, bool isKeep = false, string groupLabel = "") { Node, FullPath, DisplayText, SizeText, LastWriteText, IsKeep, CanCheck, IsChecked }`
  - `CleanupGroupViewModel(CleanupCategory category, IEnumerable<CleanupItemViewModel> items) { Category, Items, TotalSize, Header, IsExpanded, bool? IsChecked }`
  - `MainViewModel` 追加: `StaleDays`, `HighlightCleanup`, `CleanupGroups`, `event AnalysisChanged`, `Task ReanalyzeAsync()`, `RebuildCleanupGroups()`。Task 11 が使うフック `ApplyDuplicateMarks()` と `_duplicates` もここで空実装として置く

- [ ] **Step 1: 項目とグループの ViewModel**

`src/DiskUsageInfo.App/ViewModels/CleanupItemViewModel.cs`:

```csharp
using DiskUsageInfo.Core.Scanning;

namespace DiskUsageInfo.App.ViewModels;

public sealed class CleanupItemViewModel : ObservableObject
{
    private bool _isChecked;

    public CleanupItemViewModel(FsNode node, bool isKeep = false, string groupLabel = "")
    {
        Node = node;
        IsKeep = isKeep;
        FullPath = node.FullPath;
        DisplayText = groupLabel.Length == 0 ? FullPath : $"{groupLabel} {(isKeep ? "[保持] " : "")}{FullPath}";
    }

    public FsNode Node { get; }
    public string FullPath { get; }
    public string DisplayText { get; }
    public string SizeText => SizeFormat.Format(Node.Size);
    public string LastWriteText => Node.LastWriteUtc.ToLocalTime().ToString("yyyy/MM/dd");
    /// <summary>重複グループの先頭（最新）。削除対象にしない。</summary>
    public bool IsKeep { get; }
    public bool CanCheck => !IsKeep;
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}
```

`src/DiskUsageInfo.App/ViewModels/CleanupGroupViewModel.cs`:

```csharp
using System.ComponentModel;
using DiskUsageInfo.Core.Cleanup;

namespace DiskUsageInfo.App.ViewModels;

public sealed class CleanupGroupViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _bulkUpdate;

    public CleanupGroupViewModel(CleanupCategory category, IEnumerable<CleanupItemViewModel> items)
    {
        Category = category;
        Items = items.ToList();
        TotalSize = Items.Where(i => !i.IsKeep).Sum(i => i.Node.Size);
        foreach (var item in Items) item.PropertyChanged += OnItemChanged;
    }

    public CleanupCategory Category { get; }
    public IReadOnlyList<CleanupItemViewModel> Items { get; }
    /// <summary>削除で空く合計（保持項目を除く）。</summary>
    public long TotalSize { get; }
    public string Header => $"{CleanupLabels.Title(Category)}  {SizeFormat.Format(TotalSize)}  ({Items.Count:N0} 件, 安全度: {CleanupLabels.Safety(Category)})";
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }

    /// <summary>全選択 / 全解除。一部だけ選択中は null（不確定表示）。</summary>
    public bool? IsChecked
    {
        get
        {
            int checkable = 0, on = 0;
            foreach (var i in Items)
            {
                if (i.IsKeep) continue;
                checkable++;
                if (i.IsChecked) on++;
            }
            return on == 0 ? false : on == checkable ? true : null;
        }
        set
        {
            _bulkUpdate = true;
            foreach (var i in Items) if (!i.IsKeep) i.IsChecked = value == true;
            _bulkUpdate = false;
            OnPropertyChanged();
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_bulkUpdate && e.PropertyName == nameof(CleanupItemViewModel.IsChecked)) OnPropertyChanged(nameof(IsChecked));
    }
}
```

- [ ] **Step 2: MainViewModel に判定とグループ構築を追加**

`MainViewModel.cs` の using に追加:

```csharp
using DiskUsageInfo.Core.Cleanup;
using DiskUsageInfo.Core.Duplicates;
```

フィールドに追加:

```csharp
    private readonly KnownLocations _known = KnownLocations.CreateDefault();
    private readonly SemaphoreSlim _analysisLock = new(1, 1);
    private IReadOnlyList<DuplicateGroup> _duplicates = [];
    private int _staleDays = 365;
    private bool _highlightCleanup;
```

プロパティに追加:

```csharp
    /// <summary>この日数より前に更新されたものを「長期未使用」とする。変更すると再判定する。</summary>
    public int StaleDays
    {
        get => _staleDays;
        set
        {
            if (SetProperty(ref _staleDays, Math.Max(0, value))) _ = ReanalyzeAsync();
        }
    }

    public bool HighlightCleanup { get => _highlightCleanup; set => SetProperty(ref _highlightCleanup, value); }

    public ObservableCollection<CleanupGroupViewModel> CleanupGroups { get; } = new();

    /// <summary>判定結果（Cleanup）が変わった。サンバーストの再描画に使う。</summary>
    public event EventHandler? AnalysisChanged;
```

`ScanAsync` の `try` 内、`RebuildTree();` の前に `_duplicates = [];` と判定呼び出しを入れる。該当部分を次に置き換える:

```csharp
            _root = await _scanner.ScanAsync(SelectedPath, progress, _cts.Token);
            _duplicates = [];
            await ReanalyzeAsync();
            DisplayRoot = _root;
            ProgressText = $"完了: {_root.FileCount:N0} 件 / {SizeFormat.Format(_root.Size)}";
```

メソッドを追加:

```csharp
    /// <summary>整理判定をやり直し、ツリー・整理候補・サンバーストを更新する。</summary>
    public async Task ReanalyzeAsync()
    {
        var root = _root;
        if (root is null) return;
        var days = StaleDays;
        await _analysisLock.WaitAsync();
        try
        {
            await Task.Run(() => CleanupAnalyzer.Analyze(root, TimeSpan.FromDays(days), DateTime.UtcNow, _known));
        }
        finally
        {
            _analysisLock.Release();
        }
        if (root != _root || days != StaleDays) return; // 古い結果は捨てる
        ApplyDuplicateMarks();
        RebuildCleanupGroups();
        RebuildTree();
        AnalysisChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Analyze は Cleanup を全部リセットするので、重複マークを付け直す（他カテゴリは上書きしない）。</summary>
    private void ApplyDuplicateMarks()
    {
        foreach (var g in _duplicates)
            foreach (var f in g.Files)
                if (f.Cleanup == CleanupCategory.None) f.Cleanup = CleanupCategory.Duplicate;
    }

    private void RebuildCleanupGroups()
    {
        CleanupGroups.Clear();
        if (_root is null) return;
        var buckets = new Dictionary<CleanupCategory, List<FsNode>>();
        Collect(_root, buckets);
        foreach (var cat in new[] { CleanupCategory.TempCache, CleanupCategory.Regenerable, CleanupCategory.TempExtension, CleanupCategory.Stale })
        {
            if (!buckets.TryGetValue(cat, out var nodes)) continue;
            CleanupGroups.Add(new CleanupGroupViewModel(cat, nodes.OrderByDescending(n => n.Size).Select(n => new CleanupItemViewModel(n))));
        }
        if (_duplicates.Count > 0) CleanupGroups.Add(BuildDuplicateGroup());
    }

    /// <summary>該当ノードを集める。該当したノードの配下には入らない（Duplicate は別扱い）。</summary>
    private static void Collect(FsNode node, Dictionary<CleanupCategory, List<FsNode>> buckets)
    {
        if (node.Cleanup is not CleanupCategory.None and not CleanupCategory.Duplicate)
        {
            if (!buckets.TryGetValue(node.Cleanup, out var list)) buckets[node.Cleanup] = list = new List<FsNode>();
            list.Add(node);
            return;
        }
        if (node.Children is null) return;
        foreach (var child in node.Children) Collect(child, buckets);
    }

    private CleanupGroupViewModel BuildDuplicateGroup()
    {
        var items = new List<CleanupItemViewModel>();
        int index = 0;
        foreach (var g in _duplicates)
        {
            index++;
            var label = $"#{index} ({g.Files.Count} 件 × {SizeFormat.Format(g.FileSize)})";
            for (int k = 0; k < g.Files.Count; k++)
                items.Add(new CleanupItemViewModel(g.Files[k], isKeep: k == 0, groupLabel: label));
        }
        return new CleanupGroupViewModel(CleanupCategory.Duplicate, items);
    }
```

- [ ] **Step 3: XAML**

`MainWindow.xaml` の `CleanupHost` の `Border` を次に置き換える:

```xml
      <DockPanel Grid.Column="4">
        <StackPanel DockPanel.Dock="Bottom" Orientation="Horizontal" Margin="4" x:Name="CleanupButtons">
        </StackPanel>
        <ScrollViewer VerticalScrollBarVisibility="Auto">
          <ItemsControl ItemsSource="{Binding CleanupGroups}">
            <ItemsControl.ItemTemplate>
              <DataTemplate>
                <Expander IsExpanded="{Binding IsExpanded}" Margin="2">
                  <Expander.Header>
                    <StackPanel Orientation="Horizontal">
                      <CheckBox IsChecked="{Binding IsChecked}" IsThreeState="False" VerticalAlignment="Center" />
                      <TextBlock Text="{Binding Header}" Margin="4,0" VerticalAlignment="Center" />
                    </StackPanel>
                  </Expander.Header>
                  <ListBox ItemsSource="{Binding Items}" MaxHeight="320"
                           SelectionChanged="CleanupList_SelectionChanged"
                           VirtualizingStackPanel.IsVirtualizing="True"
                           ScrollViewer.HorizontalScrollBarVisibility="Disabled"
                           HorizontalContentAlignment="Stretch">
                    <ListBox.ItemTemplate>
                      <DataTemplate>
                        <DockPanel>
                          <CheckBox DockPanel.Dock="Left" IsChecked="{Binding IsChecked}" IsEnabled="{Binding CanCheck}" VerticalAlignment="Center" />
                          <TextBlock DockPanel.Dock="Right" Text="{Binding SizeText}" Margin="6,0,0,0" MinWidth="70" TextAlignment="Right" />
                          <TextBlock DockPanel.Dock="Right" Text="{Binding LastWriteText}" Foreground="Gray" Margin="6,0,0,0" />
                          <TextBlock Text="{Binding DisplayText}" TextTrimming="CharacterEllipsis" ToolTip="{Binding FullPath}" Margin="4,0,0,0" />
                        </DockPanel>
                      </DataTemplate>
                    </ListBox.ItemTemplate>
                  </ListBox>
                </Expander>
              </DataTemplate>
            </ItemsControl.ItemTemplate>
          </ItemsControl>
        </ScrollViewer>
      </DockPanel>
```

ステータスバーを次に置き換える:

```xml
    <StatusBar DockPanel.Dock="Bottom">
      <TextBlock Text="未使用しきい値:" VerticalAlignment="Center" />
      <TextBox Width="50" Text="{Binding StaleDays}" KeyDown="StaleDays_KeyDown" TextAlignment="Right" />
      <TextBlock Text="日" VerticalAlignment="Center" Margin="0,0,12,0" />
      <TextBlock Text="{Binding AccessDeniedCount, StringFormat='アクセス拒否: {0} フォルダ'}" VerticalAlignment="Center" />
    </StatusBar>
```

パンくずの `ItemsControl` の直後（`SunburstControl` の前）に追加:

```xml
        <CheckBox DockPanel.Dock="Top" Content="整理候補をハイライト" IsChecked="{Binding HighlightCleanup}" Margin="4,0,4,4" />
```

`SunburstControl` に `HighlightCleanup="{Binding HighlightCleanup}"` を追加する。

- [ ] **Step 4: コードビハインド**

`MainWindow.xaml.cs` のコンストラクタに1行追加し、ハンドラを2つ追加する:

```csharp
    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.AnalysisChanged += (_, _) => Sunburst.Refresh();
    }

    private void StaleDays_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
            ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private void CleanupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (((ListBox)sender).SelectedItem is CleanupItemViewModel item) _vm.SelectedNode = item.Node;
    }
```

- [ ] **Step 5: ビルドと動作確認**

Run: `dotnet build src/DiskUsageInfo.App` → 成功
Run: アプリを起動し `C:\Users\<user>` をスキャン

確認項目:
- 右ペインに「一時/キャッシュ」「再生成可能」「一時ファイル拡張子」「長期未使用」のグループが合計サイズ付きで出る（該当が無いカテゴリは出ない）
- グループを展開すると項目がサイズ降順。項目を選ぶとツリーと円グラフがそのノードに同期する
- グループのチェックで全項目が選択/解除され、一部だけ選ぶと不確定表示になる
- しきい値を 30 に変えて Enter → 「長期未使用」が増え、ツリーのバッジと円グラフが更新される
- 「整理候補をハイライト」を ON → 該当以外のセグメントが灰色になる

- [ ] **Step 6: コミット**

```powershell
git add -A
git commit -m "feat(app): cleanup candidates pane, stale threshold, highlight toggle"
```

---

### Task 11: 重複検出ボタン

**Files:**
- Modify: `src/DiskUsageInfo.App/ViewModels/MainViewModel.cs`
- Modify: `src/DiskUsageInfo.App/MainWindow.xaml`（`CleanupButtons` にボタン追加）

**Interfaces:**
- Consumes: `DuplicateFinder`, `DuplicateGroup`, `BuildDuplicateGroup()`, `ApplyDuplicateMarks()`（Task 10）
- Produces: `MainViewModel.FindDuplicatesCommand`, `IsFindingDuplicates`, `Task FindDuplicatesAsync()`

- [ ] **Step 1: ViewModel**

フィールドに追加:

```csharp
    private readonly DuplicateFinder _dupFinder = new();
    private bool _isFindingDuplicates;
```

コンストラクタ末尾に追加:

```csharp
        FindDuplicatesCommand = new RelayCommand(async () => await FindDuplicatesAsync(), () => _root is not null && !IsScanning && !IsFindingDuplicates);
```

`IsScanning` のセッターで `FindDuplicatesCommand.RaiseCanExecuteChanged();` も呼ぶようにする。`ScanAsync` の `finally` は `IsScanning = false` で呼ばれるので追加不要。

プロパティ・メソッドを追加:

```csharp
    public RelayCommand FindDuplicatesCommand { get; }

    public bool IsFindingDuplicates
    {
        get => _isFindingDuplicates;
        private set
        {
            if (SetProperty(ref _isFindingDuplicates, value)) FindDuplicatesCommand.RaiseCanExecuteChanged();
        }
    }

    public async Task FindDuplicatesAsync()
    {
        var root = _root;
        if (root is null || IsFindingDuplicates) return;
        IsFindingDuplicates = true;
        var progress = new Progress<int>(n => ProgressText = $"重複検出中: {n:N0} 件ハッシュ計算済み");
        try
        {
            var groups = await _dupFinder.FindAsync(root, progress, CancellationToken.None);
            if (root != _root) return; // 途中で再スキャンされた
            _duplicates = groups;
            ApplyDuplicateMarks();
            RebuildCleanupGroups();
            RebuildTree();
            AnalysisChanged?.Invoke(this, EventArgs.Empty);
            ProgressText = $"重複: {groups.Count:N0} グループ / {SizeFormat.Format(groups.Sum(g => g.FileSize * (g.Files.Count - 1)))} 削減可能";
        }
        finally
        {
            IsFindingDuplicates = false;
        }
    }
```

- [ ] **Step 2: XAML**

`CleanupButtons` の `StackPanel` に追加:

```xml
          <Button Content="重複を探す" Command="{Binding FindDuplicatesCommand}" Padding="8,2" Margin="0,0,6,0" />
```

- [ ] **Step 3: ビルドと動作確認**

Run: `dotnet build src/DiskUsageInfo.App` → 成功
Run: 起動して、同じ 1 MB 以上のファイルを2か所にコピーしたフォルダをスキャンし「重複を探す」

確認項目:
- 進捗テキストが「重複検出中: N 件…」→「重複: 1 グループ / X MB 削減可能」
- 右ペインに「重複」グループが出て、`#1 (2 件 × X MB) [保持] ...` の行はチェック不可、もう一方はチェック可
- しきい値を変えて再判定しても「重複」グループが残る

- [ ] **Step 4: コミット**

```powershell
git add -A
git commit -m "feat(app): on-demand duplicate detection"
```

---

### Task 12: ごみ箱へ移動・エクスプローラーで開く

**Files:**
- Create: `src/DiskUsageInfo.App/Services/RecycleBin.cs`
- Create: `src/DiskUsageInfo.App/Services/ShellOpen.cs`
- Modify: `src/DiskUsageInfo.App/ViewModels/MainViewModel.cs`
- Modify: `src/DiskUsageInfo.App/MainWindow.xaml`, `MainWindow.xaml.cs`

**Interfaces:**
- Consumes: `FsNode.Detach()`, `CleanupGroups`, `_duplicates`, `RebuildCleanupGroups()`, `RebuildTree()`
- Produces:
  - `static IReadOnlyList<(string Path, string? Error)> RecycleBin.Send(IEnumerable<string> paths)`（`Error` null = 成功）
  - `static void ShellOpen.RevealInExplorer(string path)`
  - `MainViewModel.IReadOnlyList<CleanupItemViewModel> CheckedItems { get; }`, `void RemoveDeleted(IEnumerable<FsNode> nodes)`

- [ ] **Step 1: サービス**

`src/DiskUsageInfo.App/Services/RecycleBin.cs`:

```csharp
using Microsoft.VisualBasic.FileIO;

namespace DiskUsageInfo.App.Services;

public static class RecycleBin
{
    /// <summary>
    /// 各パスをごみ箱へ送る。戻り値の Error が null なら成功。
    /// ponytail: UI スレッドで同期実行。大量削除で固まるなら STA スレッドに逃がす。
    /// </summary>
    public static IReadOnlyList<(string Path, string? Error)> Send(IEnumerable<string> paths)
    {
        var results = new List<(string, string?)>();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                    FileSystem.DeleteDirectory(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                else
                    FileSystem.DeleteFile(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                results.Add((p, null));
            }
            catch (Exception ex)
            {
                results.Add((p, ex.Message));
            }
        }
        return results;
    }
}
```

`src/DiskUsageInfo.App/Services/ShellOpen.cs`:

```csharp
using System.Diagnostics;

namespace DiskUsageInfo.App.Services;

public static class ShellOpen
{
    public static void RevealInExplorer(string path)
        => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
}
```

- [ ] **Step 2: ViewModel**

`MainViewModel.cs` に追加:

```csharp
    /// <summary>チェック済みで保持でない項目。同じノードが複数グループにあれば1つにまとめる。</summary>
    public IReadOnlyList<CleanupItemViewModel> CheckedItems
        => CleanupGroups.SelectMany(g => g.Items)
                        .Where(i => i.IsChecked && !i.IsKeep)
                        .DistinctBy(i => i.Node)
                        .ToList();

    /// <summary>ごみ箱へ送れたノードをツリーから外し、各ペインを更新する。再スキャンはしない。</summary>
    public void RemoveDeleted(IEnumerable<FsNode> nodes)
    {
        var deleted = new HashSet<FsNode>(nodes);
        if (deleted.Count == 0) return;
        foreach (var n in deleted) n.Detach();

        _duplicates = _duplicates
            .Select(g => new DuplicateGroup(g.FileSize, g.Files.Where(f => !deleted.Contains(f)).ToList()))
            .Where(g => g.Files.Count >= 2)
            .ToList();

        // 表示中心が消えた配下なら、生き残っている最も近い祖先へ移す
        var display = DisplayRoot;
        while (display is not null && Ancestors(display).Any(deleted.Contains)) display = display.Parent;
        _selectedNode = null;
        OnPropertyChanged(nameof(SelectedNode));
        DisplayRoot = display;

        RebuildCleanupGroups();
        RebuildTree();
        AnalysisChanged?.Invoke(this, EventArgs.Empty);
        if (_root is not null) ProgressText = $"合計: {_root.FileCount:N0} 件 / {SizeFormat.Format(_root.Size)}";

        static IEnumerable<FsNode> Ancestors(FsNode n)
        {
            for (var x = n; x is not null; x = x.Parent) yield return x;
        }
    }
```

- [ ] **Step 3: XAML とコードビハインド**

`CleanupButtons` の `StackPanel` に追加:

```xml
          <Button Content="エクスプローラーで開く" Click="Reveal_Click" Padding="8,2" Margin="0,0,6,0" />
          <Button Content="ごみ箱へ移動" Click="Delete_Click" Padding="8,2" />
```

`MainWindow.xaml.cs` に using `using DiskUsageInfo.App.Services;` と `using DiskUsageInfo.Core.Scanning;` を追加し、ハンドラを追加:

```csharp
    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var target = _vm.CheckedItems.FirstOrDefault()?.FullPath ?? _vm.SelectedNode?.FullPath;
        if (target is null)
        {
            MessageBox.Show(this, "項目を選択してください。", "エクスプローラーで開く");
            return;
        }
        ShellOpen.RevealInExplorer(target);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var items = _vm.CheckedItems;
        if (items.Count == 0)
        {
            MessageBox.Show(this, "ごみ箱へ移動する項目にチェックを入れてください。", "ごみ箱へ移動");
            return;
        }
        var total = SizeFormat.Format(items.Sum(i => i.Node.Size));
        var answer = MessageBox.Show(this,
            $"{items.Count:N0} 件、合計 {total} をごみ箱へ移動します。よろしいですか？",
            "確認", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;

        // 深いパスから先に消す（親子を両方チェックした場合に子が「見つからない」にならないように）
        var byPath = items.ToDictionary(i => i.FullPath, i => i.Node);
        var results = RecycleBin.Send(byPath.Keys.OrderByDescending(p => p.Length));

        _vm.RemoveDeleted(results.Where(r => r.Error is null).Select(r => byPath[r.Path]));

        var failed = results.Where(r => r.Error is not null).ToList();
        if (failed.Count > 0)
        {
            MessageBox.Show(this,
                "移動できなかった項目:\n" + string.Join("\n", failed.Select(f => $"{f.Path}: {f.Error}")),
                "エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
```

- [ ] **Step 4: ビルドと動作確認**

Run: `dotnet build src/DiskUsageInfo.App` → 成功（`Microsoft.VisualBasic.FileIO` が解決できない場合は `UseWindowsForms` が csproj にあるか確認）
Run: 起動し、テスト用フォルダ（`.tmp` ファイルや古いファイルを入れた使い捨てフォルダ）をスキャン

確認項目:
- 項目をチェックせず「ごみ箱へ移動」→ 案内メッセージ
- 項目をチェックして実行 → 件数・合計サイズの確認ダイアログ → OK でファイルが消え、Windows のごみ箱に入っている
- ツリー・円グラフ・整理候補から消え、親フォルダのサイズが減っている（再スキャンなし）
- 使用中のファイル（メモ帳等で開いたファイルは移動できるので、`type nul > lock.txt` 後に PowerShell で `[IO.File]::Open("lock.txt","Open","Read","None")` で掴む）を対象にすると失敗一覧に出る
- 「エクスプローラーで開く」でチェック項目または選択ノードがエクスプローラーで選択表示される

- [ ] **Step 5: コミット**

```powershell
git add -A
git commit -m "feat(app): send to recycle bin and reveal in explorer"
```

---

### Task 13: 実機検証と記録

**Files:**
- Create: `README.md`
- Modify: `tasks/todo.md`（レビュー節）

**Interfaces:** なし（検証と文書のみ）

- [ ] **Step 1: 全テスト**

Run: `dotnet test DiskUsageInfo.sln`
Expected: 全件 PASS（アクセス拒否テストは環境によりスキップ相当で通る）

- [ ] **Step 2: C:\ の実測**

アプリを Release でビルドして起動し、`C:\` をスキャンする:

```powershell
dotnet build -c Release src/DiskUsageInfo.App
```

記録する値（目標: 30 秒以内 / 500 MB 以内）:
- 所要時間（進捗テキストが「完了」になるまで、手元のストップウォッチでよい）
- ピークメモリ（タスクマネージャーの「コミット済み」または `Get-Process DiskUsageInfo.App | Select PeakWorkingSet64`）
- ファイル数・アクセス拒否フォルダ数
- ルート切替（セグメントクリック）の体感遅延、しきい値変更の再判定時間

目標を超えた場合は原因を1つ特定して直す（候補: `MaxDegreeOfParallelism` の調整、`FullPath` の呼び出し回数、`RebuildCleanupGroups` の項目数）。直せない場合は README に未達として記録する。

- [ ] **Step 3: README**

`README.md`:

```markdown
# DiskUsageInfo

Windows のディスク使用状況をサンバースト円グラフで可視化し、整理候補を提示する WPF アプリ。

## 使い方

1. ドライブを選ぶか「フォルダ選択…」で対象を決めて「スキャン」
2. 左のツリーと中央の円グラフで大きいフォルダを探す（円グラフのクリックで潜る、中心で戻る）
3. 右の「整理候補」からチェックして「ごみ箱へ移動」

整理候補のカテゴリ:

| カテゴリ | 内容 | 安全度 |
|---|---|---|
| 一時/キャッシュ | %TEMP%、Windows\Temp、ブラウザ・NuGet・npm・pip・uv・cargo のキャッシュ、ごみ箱、Windows Update キャッシュ | 高 |
| 再生成可能 | node_modules、.vs、__pycache__、プロジェクトファイル隣の bin/obj | 中 |
| 一時ファイル拡張子 | .tmp .temp .bak .old .log .dmp .etl .chk .crdownload .part、~$ で始まる Office ロックファイル | 中 |
| 長期未使用 | 最終更新がしきい値（既定 365 日）より前。フォルダは配下すべてが古い場合 | 低 |
| 重複 | 「重複を探す」で 1 MB 以上の同内容ファイルを検出。最新の1つは保持 | 中 |

削除はごみ箱への移動のみ。OneDrive などのオンデマンドファイルはサイズ 0 として扱う。

## ビルド

.NET 10 SDK が必要。

    dotnet build DiskUsageInfo.sln
    dotnet test DiskUsageInfo.sln
    dotnet run --project src/DiskUsageInfo.App

## 実測（C:\ スキャン）

（Task 13 で計測した値をここに記入: 所要時間 / ピークメモリ / ファイル数 / アクセス拒否数）
```

Step 2 の実測値で最後の節を埋める。

- [ ] **Step 4: tasks/todo.md にレビュー節を書く**

`tasks/todo.md` の末尾に「## レビュー」節を追加し、実測値・見送った項目・気づいた課題を箇条書きにする。

- [ ] **Step 5: コミット**

```powershell
git add -A
git commit -m "docs: README with usage, categories, and measured C: scan"
```

---

## セルフレビュー（作成時に実施）

- スペック §1 画面構成 → Task 8/9/10/11/12。3ペインの選択共有は `SelectedNode`（Task 8）とサンバーストの TwoWay バインド（Task 9）
- §2 スキャナ → Task 3/4（列挙・並列・リパースポイント・プレースホルダ・アクセス拒否・進捗・中止・集計・並べ替え）
- §3 整理判定 → Task 5/6。優先順位・配下非列挙・境界・再実行リセット
- §4 重複検出 → Task 7/11。保持項目・他カテゴリとの重なり・削除後の除去（Task 12 `RemoveDeleted`）・再判定後のマーク付け直し（Task 10 `ApplyDuplicateMarks`）
- §5 サンバースト → Task 9。0.5° 未満スキップ・色相・ハイライト・ツールチップ・クリック・中心円・パンくず・リサイズ
- §6 ViewModel → Task 8/10/11
- §7 削除 → Task 12。確認ダイアログ・Detach・失敗一覧・エクスプローラー
- §8 エラー処理 → Task 3（拒否続行）、Task 8（未処理例外・中止）、Task 12（失敗一覧）、Task 7（読めないファイル除外）
- §9 テスト → Task 2〜7 の各テスト、Task 13 の実測
- 型名の整合: `ScanProgress(FileCount, TotalBytes, AccessDeniedCount)`、`DuplicateGroup(FileSize, Files)`、`CleanupItemViewModel.FullPath / DisplayText / CanCheck`、`RecycleBin.Send` の戻り値 `(Path, Error)` を全タスクで同一に使用
