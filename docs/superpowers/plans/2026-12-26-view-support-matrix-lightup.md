# View 层解析支持矩阵点亮 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在 View 层把已解天正类（`TCH_WALL`、`TCH_DIMENSION2`）真正「点亮」——支持矩阵有真实实现并接入闸口，解码几何进入渲染模型（只读图元），census 警示按矩阵拆分（elec-tdbe-01：`205 个未解析天正对象` → `159 个未解析 + 46 个已支持已解析显示`）。

**Architecture:** Core 纯登记表 `TchSupportMatrix : ISupportMatrix`（点亮 `TCH_WALL`/`TCH_DIMENSION2`，带解码器与实测证据）→ Data 在 `DrawingSession` 既有 DWG 单次读取中顺带解码 `TchOverlay`（墙折线 + DIMENSION2 量测记录），working 副本路径经 `TchOverlayStore` 侧车恢复（镜像 `UnparsedCensusStore` 约定）→ View 把 overlay 注入 `RenderModelBuilder.Build(session)` 产出 `Locked=true` 的 `tch:` 句柄渲染图元，并把 `EditViewModel`/`VisionScanMode` 闸口与 `MainWindow` census 警示切到真实矩阵。

**Tech Stack:** .NET 8 / C#、xunit + Xunit.SkippableFact、Avalonia.Headless、`System.Text.Json`、vendored ACadSharp 3.8.35（MIT，CadAgent 补丁）。

**Spec:** `docs/superpowers/specs/2026-11-20-cad-agent-terminal-design.md` §11（解析支持矩阵渐进点亮）+ §4.2（准入闸口）；`docs/superpowers/specs/2026-12-25-tch-geometry-in-scene-design.md` §7.6（停损披露清单）。

## 证据基线（205 提示的实证定位）

- **图纸**：`outputs/specimens/elec-tdbe/elec-tdbe-01.dwg`（主检出，gitignored）
- **产品项目目录（sidecar 落点）**：`.superpowers/worktrees/feat-chat-dialog/` —— `.cadagent/unparsed.json`（12-26 02:20 写入），`SourcePath` 指向上面的 elec-tdbe-01.dwg
- **205 = 11 个天正类**（`unparsed.json` 原文，按计数降序）：

| 类 | 数 | 点亮状态（本切片后） |
|---|---|---|
| TCH_TEXT | 48 | 未点亮 |
| **TCH_WALL** | 40 | **点亮**（#66：`TchWallGeomDecoder`，elec-01 40/40、s1 305/305、s3 696/696） |
| TCH_DRAWINGNAME | 33 | 未点亮 |
| TCH_MULTILEADER | 28 | 未点亮 |
| TCH_OPENING | 20 | 未点亮 |
| TCH_COLUMN | 18 | 未点亮 |
| TCH_CABLETRY | 7 | 未点亮 |
| **TCH_DIMENSION2** | 6 | **点亮**（#65：`TchEncDim2Decoder`/`TchDim2V5Decoder`，elec-01 6/6→25 段、s1 668/668、s3 136/136） |
| TCH_EFITTING | 3 | 未点亮 |
| TCH_RECT | 1 | 未点亮 |
| TCH_MTEXT | 1 | 未点亮 |

- 点亮后实测期望：**未解析 159**（205−46，仍 Yellow 只读审查）；**已支持已解析显示 46**（TCH_WALL 40、TCH_DIMENSION2 6）；渲染新增 40 条墙折线 + 25 条尺寸段线（+ 配对的标注文本）。
- 现状缺口：CLI 侧解码（`TarchDecodeService`/`TchGeomService`）产物不进 View；`ISupportMatrix` 全仓只有 `EmptySupportMatrix`（恒 false）。

## Global Constraints

- **提交身份用环境变量**（不改 git config）：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit …`。
- **语料不入库**：标本只在 `outputs/` 下；测试用 `[SkippableFact]` + `Skip.If(path is null, "…标本不在场")`，在场必真断言。测试不得在标本目录落 working sidecar（先 `File.Copy` 到临时目录再打开）。
- **Core 解码层零 I/O、零 ACadSharp 依赖**：`TchSupportMatrix` 为纯静态登记表，不吃 I/O / ACadSharp。
- **不变量（防假 Green）**：未点亮类永远不得被矩阵放行；点亮类必须满足「解码器已入库 + 实测解出率 100% + 几何进入渲染模型」（R-2）。闸口 `GateDetector.Inspect` 判定逻辑不改，只换传入矩阵。
- **只读图元**：TCH 渲染图元一律 `Locked=true`（`EditRouting` 路由到 `Locked` 意图 → 只读拒绝）；不得允许编辑写回 TCH 对象。
- **专项范围**：本切片只接 View 层（EditViewModel / VisionScanMode / MainWindow / RenderModelBuilder / DrawingSession）；**CLI 的 `new EmptySupportMatrix()` 调用点本切片不动**（`CommandRouter*` 6 处保持现状；CLI 闸口夹具大量以 TCH_WALL 为「未解析」通用夹具，留待 CLI 点亮切片统一迁移）。
- **既有夹具语义迁移**：View 层测试用 `TCH_WALL` 当「未解析通用类」的夹具（`UnparsedStateNoteHeadlessTests`、`EditViewModelTests`、`VisionScanModeTests`）必须改用**未点亮类**（统一用 `TCH_OPENING`）；`GateDetectorTests` 本身用 `EmptySupportMatrix`/`FakeMatrix` 不受影响。
- **实测数字只信实测**：205 / 46 / 159 / 40 / 25 来自 elec-tdbe-01 实测；解码器与 golden 既有数字不手改。
- **验证命令（按项目跑，避免全 sln 超时）**：
  - `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~TchSupportMatrix"`
  - `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~TchOverlay|FullyQualifiedName~UnparsedCensus|FullyQualifiedName~GateDetector"`
  - `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~Tch|FullyQualifiedName~UnparsedStateNote|FullyQualifiedName~Edit|FullyQualifiedName~VisionScan"`
  - 收口：`dotnet test CadAgent.sln`（全量，0 失败为准；Skip 为标本/环境门控）

## Rulings（计划层裁定）

- **R-1（支持矩阵登记）**：`TchSupportMatrix : ISupportMatrix` 放 `src/CadAgent.Core/Cad/Tarch/`（`CadAgent.Core` 命名空间下）；`IsSupported(cppClassName)` 按 **DXF 类名**（大小写不敏感、Trim）匹配点亮表。census brief 的 `CppClassName` 字段实为通知里的 DXF 类名（`TCH_WALL` 等），直接可匹配。登记项含 `Decoder` 与 `Evidence` 文本（spec §11 证据口径）。
- **R-2（点亮口径）**：类点亮 ⇔（a）有入库解码器产出可显示几何/量测；（b）5 标本实测解出率 100%；（c）几何进 View 渲染模型。首批 = `TCH_WALL`、`TCH_DIMENSION2`；其余 9 类保持未点亮（停损清单 §7.6）。
- **R-3（overlay 数据流）**：`TchOverlay(Walls, DimRecords)` 随 `DrawingSession` 携带；`LoadDwg` 在既有 `DwgReader.Read()` 同一趟读里用 `reader.TchPayloads.Items` 解码（**不二次读盘**）；working 副本分支由 sidecar `TchOverlayStore`（`.cadagent/tch-overlay.json`，`SourcePath+SourceHash` fail-closed、有限写、原子写，镜像 `UnparsedCensusStore`/`TarchDecodeStore`）恢复；DXF 源不产生 TCH overlay（保留调用方传入的 `persistedTch`）。
- **R-4（渲染图元）**：`TchRenderItems.Build(overlay, doc)`：墙 → `RenderKind.Polyline`（`Handle = tch:{handle}:{polyIndex}`，`Closed = poly.Closed`，`Locked=true`）；DIMENSION2 → 经 `DimGeomAdapter.AdaptTarch`（dim-audit 同口径，块内 `Space != null` 自动排除）产 `DimGeomRecord` → `Line(DefPoint1→DefPoint2)`（`Handle = tch:{handle}:{segIndex}`，`Locked=true`）+ 标注 `Text`（`Shown` 非空且 `ObjectScale` 为有限正数时 `TextHeight = 3.0 × ObjectScale`；`RotationDeg` 取轴角；`Handle = tch:{handle}:{segIndex}:t`；无比例则不出文字，不造假字高）。`Layer = rec.Layer ?? "0"`，颜色按图元所属图层色解析（缺层回退白）。`Space != null` 的墙不注入。注入点只在 `RenderModelBuilder.Build(DrawingSession)`（模型幅面全图）；布局幅面 `ComposeSheetLayout` 的视口内模型与 `BuildViewport` 暂不含 TCH（披露为限制）。
- **R-5（警示口径）**：`UnparsedCensus.SplitBy(matrix) → UnparsedSplit(SupportedCount, UnsupportedCount, Supported, Unsupported)`；`MainWindow` stateNotes 经 `SupportMatrixNotes.Build(census, TchSupportMatrix.Instance)` 生成：
  - 未点亮数 > 0 → `含 {UnsupportedCount} 个未解析天正对象，显示不完整（只读审查）`（与旧文案逐字同形，数字=未点亮类对象数）
  - 已点亮数 > 0 → `另 {SupportedCount} 个已支持天正对象已解析显示（TCH_WALL 40、TCH_DIMENSION2 6）`（类名按 census 登记序/计数）
- **R-6（闸口接线）**：View 两处 `GateDetector.Inspect(..., new EmptySupportMatrix())` → `TchSupportMatrix.Instance`（`EditViewModel.ApplyCore`、`VisionScanMode.Run`）。`GateDetector` 代码不改。CLI 6 处不动（见 Global Constraints）。
- **R-7（只读路由文案）**：`EditRouting.Route` 的 `Locked` 分支按句柄前缀区分：`tch:` → `"天正对象只读（已解析显示，不参与编辑）"`；其余保持 `"视口边框只读"`（现有测试依赖逐字，不改）。
- **Deferred（本计划不做，明示披露）**：① 未点亮 9 类（`TCH_TEXT` 48 等 159 个）的解码需逐类 census+RE，是后续切片；② CLI 闸口矩阵接线；③ 布局幅面视口内模型不含 TCH；④ TCH 编辑写回；⑤ `TchOverlayStore` 沿用单文件多源互斥限制（同 `UnparsedCensusStore`）；⑥ View 的 `EditViewModel` 审计字段 `unparsedCount` 仍记 census 总数（语义=原始 census 数，不改）。

---

### Task 1: `TchSupportMatrix`（Core 支持矩阵登记表）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`

**Interfaces:**
- Consumes: `CadAgent.Core.ISupportMatrix`（`bool IsSupported(string cppClassName)`）
- Produces: `TchSupportEntry(string DxfClassName, string Decoder, string Evidence)`；`TchSupportMatrix.Instance`（单例）；`IReadOnlyList<TchSupportEntry> Supported`；`bool IsSupported(string cppClassName)`

- [ ] **Step 1: Write the failing test**

`tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchSupportMatrixTests
{
    [Theory]
    [InlineData("TCH_WALL", true)]
    [InlineData("tch_wall", true)]
    [InlineData(" TCH_DIMENSION2 ", true)]
    [InlineData("TCH_OPENING", false)]
    [InlineData("TCH_TEXT", false)]
    [InlineData("TCH_COLUMN", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("ACDBLINE", false)]
    public void IsSupported_MatchesLitClassesCaseInsensitive(string className, bool expected)
    {
        Assert.Equal(expected, TchSupportMatrix.Instance.IsSupported(className));
    }

    [Fact]
    public void IsSupported_Null_IsFalse()
    {
        Assert.False(TchSupportMatrix.Instance.IsSupported(null!));
    }

    [Fact]
    public void Instance_ImplementsISupportMatrix_WithTwoLitEntriesAndEvidence()
    {
        Assert.IsAssignableFrom<ISupportMatrix>(TchSupportMatrix.Instance);
        IReadOnlyList<TchSupportEntry> lit = TchSupportMatrix.Instance.Supported;
        Assert.Equal(2, lit.Count);
        Assert.Contains(lit, e => e.DxfClassName == "TCH_WALL" && e.Decoder.Length > 0 && e.Evidence.Length > 0);
        Assert.Contains(lit, e => e.DxfClassName == "TCH_DIMENSION2" && e.Decoder.Length > 0 && e.Evidence.Length > 0);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~TchSupportMatrix"`
Expected: FAIL — `TchSupportMatrix` 不存在（编译失败）。

- [ ] **Step 3: Write minimal implementation**

`src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`:

```csharp
namespace CadAgent.Core.Cad.Tarch;

/// <summary>已点亮类登记项（解析支持矩阵，spec §11）：DXF 类名 + 解码器 + 实测证据。</summary>
public sealed record TchSupportEntry(string DxfClassName, string Decoder, string Evidence);

/// <summary>
/// 解析支持矩阵（View 层点亮首个切片）：按 DXF 类名判定「已支持」。
/// 点亮口径（R-2）：解码器已入库且 5 标本实测解出率 100%、几何进入 View 渲染模型；
/// 其余天正类（TCH_TEXT/TCH_OPENING/TCH_COLUMN/…）保持未点亮。
/// 纯静态登记表：零 I/O、零 ACadSharp 依赖。
/// </summary>
public sealed class TchSupportMatrix : ISupportMatrix
{
    public static readonly TchSupportMatrix Instance = new();

    private static readonly TchSupportEntry[] Entries =
    {
        new("TCH_WALL", "TchWallGeomDecoder",
            "arch-s1 305/305、arch-s3 696/696、elec-tdbe-01 40/40（#66 TchGeomServiceTests）"),
        new("TCH_DIMENSION2", "TchEncDim2Decoder/TchDim2V5Decoder",
            "arch-s1 668/668、arch-s3 136/136、elec-tdbe-01 6/6（#65 解码器单测+golden）"),
    };

    private readonly HashSet<string> _lit =
        new(Entries.Select(e => e.DxfClassName), StringComparer.OrdinalIgnoreCase);

    private TchSupportMatrix() { }

    /// <summary>已点亮类（确定性顺序 = 登记顺序）。</summary>
    public IReadOnlyList<TchSupportEntry> Supported => Entries;

    public bool IsSupported(string cppClassName) =>
        !string.IsNullOrWhiteSpace(cppClassName) && _lit.Contains(cppClassName.Trim());
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~TchSupportMatrix"`
Expected: PASS（12 例）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs
git commit -m "feat(tarch): TchSupportMatrix 支持矩阵登记表（点亮 TCH_WALL/TCH_DIMENSION2）"
```

---

### Task 2: `TchOverlay` + `TchOverlayStore`（Data overlay 模型与侧车）

**Files:**
- Create: `src/CadAgent.Data/Tarch/TchOverlay.cs`
- Create: `src/CadAgent.Data/Tarch/TchOverlayStore.cs`
- Test: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`

**Interfaces:**
- Consumes: `CadAgent.Core.Cad.Tarch.TchGeomRecord`/`TchGeomPolyline`/`TarchDecodedRecord`；`TarchJson.Opts`（camelCase + 枚举字符串 + WhenWritingNull，定义在 `CadAgent.Data.Tarch`）
- Produces:
  - `TchOverlay(IReadOnlyList<TchGeomRecord> Walls, IReadOnlyList<TarchDecodedRecord> DimRecords)`、`TchOverlay.Empty`、`bool IsEmpty`
  - `TchOverlayStore.Load(string projectDir, string sourcePath) → TchOverlay`（失败/失配/损坏 → `Empty`）
  - `TchOverlayStore.Save(string projectDir, string sourcePath, TchOverlay overlay) → bool`（尽力写原子落盘）

- [ ] **Step 1: Write the failing test**

`tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`:

```csharp
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TchOverlayStoreTests
{
    private static TchOverlay SampleOverlay() => new(
        new[]
        {
            new TchGeomRecord("29E", "TCH_WALL", "WALL", null,
                new[]
                {
                    new TchGeomPolyline(new[] { (99573.857, 291257.94), (99573.857, 290057.94) }, false),
                }),
        },
        new[]
        {
            new TarchDecodedRecord("318D", "TCH_DIMENSION2", TarchEntityKind.Dimension, "PUB_DIM", null,
                Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
                "none", 10, Array.Empty<string>(),
                new TchDimensionRunView(10.0, 20.0, 0.0, 5.0, 50.0, null,
                    new[] { 100.0, 200.0 }, new[] { "100", "200" }, null)),
        });

    private static (string ProjectDir, string Source) MakeSource(string content = "dummy")
    {
        string projectDir = Directory.CreateTempSubdirectory("tch-overlay-store").FullName;
        string source = Path.Combine(projectDir, "src.dxf");
        File.WriteAllText(source, content);
        return (projectDir, source);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsWallsAndDims()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord wall = Assert.Single(loaded.Walls);
            Assert.Equal("29E", wall.Handle);
            Assert.Equal("TCH_WALL", wall.DxfClass);
            Assert.Equal("WALL", wall.Layer);
            Assert.Null(wall.Space);
            TchGeomPolyline poly = Assert.Single(wall.Polylines);
            Assert.False(poly.Closed);
            Assert.Equal(2, poly.Points.Count);
            Assert.Equal(99573.857, poly.Points[0].X, 9);
            Assert.Equal(291257.94, poly.Points[0].Y, 9);

            TarchDecodedRecord dim = Assert.Single(loaded.DimRecords);
            Assert.Equal("318D", dim.Handle);
            Assert.Equal("TCH_DIMENSION2", dim.DxfClass);
            Assert.Equal("PUB_DIM", dim.Layer);
            TchDimensionRunView run = dim.DimensionRun!;
            Assert.Equal(10.0, run.AnchorX);
            Assert.Equal(20.0, run.AnchorY);
            Assert.Equal(new[] { 100.0, 200.0 }, run.Measurements);
            Assert.Equal(new[] { "100", "200" }, run.MeasurementLabels);
            Assert.Equal(50.0, run.ObjectScale);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SourceChanged_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            File.WriteAllText(source, "changed");
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_MissingOrCorrupt_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty); // 侧车缺失
            Directory.CreateDirectory(Path.Combine(projectDir, ".cadagent"));
            File.WriteAllText(Path.Combine(projectDir, ".cadagent", "tch-overlay.json"), "{not-json");
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty); // 损坏 fail-closed
        }
        finally { Directory.Delete(projectDir, true); }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~TchOverlayStore"`
Expected: FAIL — `TchOverlay`/`TchOverlayStore` 不存在。

- [ ] **Step 3: Write minimal implementation**

`src/CadAgent.Data/Tarch/TchOverlay.cs`:

```csharp
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// DrawingSession 携带的已解 TCH 产物（点亮类）：TCH_WALL 几何 + TCH_DIMENSION2 量测记录。
/// 只含已点亮类；其余天正类不进 overlay（仍按 census 未解析披露）。不可变。
/// </summary>
public sealed record TchOverlay(
    IReadOnlyList<TchGeomRecord> Walls,
    IReadOnlyList<TarchDecodedRecord> DimRecords)
{
    public static readonly TchOverlay Empty =
        new(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>());

    public bool IsEmpty => Walls.Count == 0 && DimRecords.Count == 0;
}
```

`src/CadAgent.Data/Tarch/TchOverlayStore.cs`:

```csharp
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// TCH overlay 侧车（&lt;projectDir&gt;/.cadagent/tch-overlay.json）：working copy 丢失 TCH 载荷后
/// 二次加载仍可渲染已解类。约定镜像 <see cref="UnparsedCensusStore"/> / <see cref="TarchDecodeStore"/>：
/// SourcePath+SourceHash 失配/损坏一律 fail-closed 空；Save 尽力写 + 原子写；单文件多源互斥限制同前者。
/// </summary>
public static class TchOverlayStore
{
    private sealed record PointDto(double X, double Y);
    private sealed record PolylineDto(IReadOnlyList<PointDto> Points, bool Closed);
    private sealed record WallDto(string Handle, string DxfClass, string? Layer, string? Space,
        IReadOnlyList<PolylineDto> Polylines);
    private sealed record Sidecar(string SourcePath, string SourceHash,
        IReadOnlyList<WallDto> Walls, IReadOnlyList<TarchDecodedRecord> DimRecords, string? Producer = null);

    private static readonly string ProducerId =
        "CadAgent/" + (typeof(TchOverlayStore).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(TchOverlayStore).Assembly.GetName().Version?.ToString() ?? "unknown");

    private static string SidecarPath(string projectDir) =>
        Path.Combine(projectDir, ".cadagent", "tch-overlay.json");

    private static string HashOf(string sourcePath)
    {
        using var fs = File.OpenRead(sourcePath);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public static TchOverlay Load(string projectDir, string sourcePath)
    {
        string p = SidecarPath(projectDir);
        if (!File.Exists(p) || !File.Exists(sourcePath)) return TchOverlay.Empty;
        try
        {
            var sc = JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(p), TarchJson.Opts);
            if (sc == null || sc.SourcePath != Path.GetFullPath(sourcePath)
                || sc.SourceHash != HashOf(sourcePath)
                || sc.Walls == null || sc.DimRecords == null)
                return TchOverlay.Empty;
            var walls = sc.Walls.Select(w => new TchGeomRecord(
                w.Handle, w.DxfClass, w.Layer, w.Space,
                w.Polylines.Select(pl => new TchGeomPolyline(
                    pl.Points.Select(pt => (pt.X, pt.Y)).ToList(), pl.Closed)).ToList())).ToList();
            return new TchOverlay(walls, sc.DimRecords);
        }
        catch { return TchOverlay.Empty; }
    }

    public static bool Save(string projectDir, string sourcePath, TchOverlay overlay)
    {
        try
        {
            string p = SidecarPath(projectDir);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            var sc = new Sidecar(
                Path.GetFullPath(sourcePath),
                HashOf(sourcePath),
                overlay.Walls.Select(w => new WallDto(
                    w.Handle, w.DxfClass, w.Layer, w.Space,
                    w.Polylines.Select(pl => new PolylineDto(
                        pl.Points.Select(pt => new PointDto(pt.X, pt.Y)).ToList(), pl.Closed)).ToList())).ToList(),
                overlay.DimRecords.ToList(),
                ProducerId);
            string tmp = p + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(sc, TarchJson.Opts));
            File.Move(tmp, p, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~TchOverlayStore"`
Expected: PASS（3 例）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Data/Tarch/TchOverlay.cs src/CadAgent.Data/Tarch/TchOverlayStore.cs tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs
git commit -m "feat(tarch): TchOverlay 模型 + TchOverlayStore 侧车（镜像 census 约定）"
```

---

### Task 3: `TchOverlayDecoder` + `DrawingSession` 同读携带 overlay

**Files:**
- Create: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`
- Modify: `src/CadAgent.Data/DrawingSession.cs:1-14`（usings 补 `CadAgent.Data.Tarch`）、`:112-120`（`Unparsed` 属性后新增 `TchOverlay` + 内部 ctor 扩参）、`:154-196`（`Load` 增 `persistedTch` 参数与三处分支）、`:229-236`（`LoadDwg` 返回值加 overlay 同读解码）
- Test: `tests/CadAgent.Data.Tests/Tarch/TchOverlayDecoderTests.cs`

**Interfaces:**
- Consumes: `TchGeomService.DecodePayloads(payloads, layerNames, blockNames, out skipped)`（internal 同程序集）；`TarchDecodeService.DecodeOne(payload, handle, layer, space)`（internal 同程序集）；`TchSpaceOwnership.Label(entityMode, ownerBlockHandle, blockNames)`（internal 同程序集）
- Produces:
  - `TchOverlayDecoder.Decode(IReadOnlyList<TchRawPayload> payloads, CadDocument doc) → TchOverlay`
  - `DrawingSession.TchOverlay { get; }`（默认 `TchOverlay.Empty`）
  - `DrawingSession.Load(string path, UnparsedCensus? persisted = null, bool trustEmptySource = false, TchOverlay? persistedTch = null)`

- [ ] **Step 1: Write the failing test**

`tests/CadAgent.Data.Tests/Tarch/TchOverlayDecoderTests.cs`（用现有 `TchSyntheticPayloads` 合成负载，不依赖标本）：

```csharp
using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TchOverlayDecoderTests
{
    [Fact]
    public void Decode_SyntheticWallAndDim_ReturnsOverlay_IgnoresOtherClasses()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.Dim2V5(0xB2, null, 1, 2, new[] { 10.0 }),
            TchSyntheticPayloads.Dim2EncV10(0xC3, null, 3, 4, new[] { 5.0 }),
            new TchRawPayload(0xD4, "TCH_SPACE", new byte[] { 1 }, null),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchGeomRecord wall = Assert.Single(overlay.Walls);
        Assert.Equal("A1", wall.Handle);
        Assert.Equal(2, wall.Polylines.Single().Points.Count);
        Assert.Equal(new[] { "B2", "C3" }, overlay.DimRecords.Select(r => r.Handle));
        Assert.All(overlay.DimRecords, r => Assert.NotEmpty(r.DimensionRun!.Measurements));
    }

    [Fact]
    public void Decode_NoPayloads_ReturnsEmpty()
    {
        Assert.True(TchOverlayDecoder.Decode(Array.Empty<TchRawPayload>(), new CadDocument()).IsEmpty);
    }

    [Fact]
    public void DrawingSession_InternalCtor_CarriesOverlay_AndDefaultIsEmpty()
    {
        var doc = new CadDocument();
        var overlay = new TchOverlay(
            new[] { new TchGeomRecord("A1", "TCH_WALL", null, null, new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, false) }) },
            Array.Empty<TarchDecodedRecord>());

        var withOverlay = new DrawingSession("x.dwg", doc, null, overlay);
        var without = new DrawingSession("x.dwg", doc);

        Assert.Same(overlay, withOverlay.TchOverlay);
        Assert.True(without.TchOverlay.IsEmpty);
    }

    [Fact]
    public void Load_DxfSource_WithPersistedTch_CarriesOverlay()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        try
        {
            var overlay = new TchOverlay(
                new[] { new TchGeomRecord("A1", "TCH_WALL", "WALL", null, new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, false) }) },
                Array.Empty<TarchDecodedRecord>());
            DrawingSession session = DrawingSession.Load(dxf, null, false, overlay);
            Assert.Same(overlay, session.TchOverlay);
        }
        finally { File.Delete(dxf); }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~TchOverlayDecoder"`
Expected: FAIL — `TchOverlayDecoder` / `DrawingSession.TchOverlay` 不存在。

- [ ] **Step 3: Write implementation**

`src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`:

```csharp
using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// DrawingSession DWG 读取顺带解码（零额外读盘，R-3）：从 DwgReader.TchPayloads 解已点亮类产物——
/// TCH_WALL 几何（TchGeomService.DecodePayloads）+ TCH_DIMENSION2 量测记录（TarchDecodeService.DecodeOne，
/// 仅留 DimensionRun 有量测者；供 DimGeomAdapter 渲染）。其余类不产物。
/// </summary>
public static class TchOverlayDecoder
{
    public static TchOverlay Decode(IReadOnlyList<TchRawPayload> payloads, CadDocument doc)
    {
        if (payloads.Count == 0) return TchOverlay.Empty;

        var layerNames = new Dictionary<ulong, string>();
        foreach (var layer in doc.Layers) layerNames[layer.Handle] = layer.Name;
        var blockNames = new Dictionary<ulong, string>();
        foreach (var br in doc.BlockRecords) blockNames[br.Handle] = br.Name;

        var walls = TchGeomService.DecodePayloads(payloads, layerNames, blockNames, out _);
        var dims = new List<TarchDecodedRecord>();
        foreach (TchRawPayload p in payloads)
        {
            if (!string.Equals(p.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase)) continue;
            string? layer = p.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var name) ? name : null;
            string? space = TchSpaceOwnership.Label(p.EntityMode, p.OwnerBlockHandle, blockNames);
            TarchDecodedRecord rec = TarchDecodeService.DecodeOne(p, p.Handle.ToString("X"), layer, space);
            if (rec.DimensionRun is { Measurements.Count: > 0 }) dims.Add(rec);
        }
        return new TchOverlay(walls, dims);
    }
}
```

`src/CadAgent.Data/DrawingSession.cs` 修改：

```csharp
// 1) 顶部 usings 追加：
using CadAgent.Data.Tarch;
```

```csharp
// 2) Unparsed 属性区（约 :106-120）追加属性 + 内部 ctor 扩参：
public TchOverlay TchOverlay { get; }

internal DrawingSession(string path, CadDocument doc, UnparsedCensus? unparsed = null,
    TchOverlay? tchOverlay = null)
{
    SourcePath = path;
    Doc = doc;
    Unparsed = unparsed ?? UnparsedCensus.Empty;
    TchOverlay = tchOverlay ?? TchOverlay.Empty;
}
```

```csharp
// 3) Load 签名与分支（约 :154-196）：
public static DrawingSession Load(string path, UnparsedCensus? persisted = null,
    bool trustEmptySource = false, TchOverlay? persistedTch = null)
{
    string ext = Path.GetExtension(path).ToLowerInvariant();
    if (ext == ".dwg")
    {
        string workingPath = WorkingPathFor(path);
        if (ShouldLoadWorkingCopy(workingPath))
        {
            var (workingDoc, _) = LoadDxf(workingPath);
            if (persisted is { TotalCount: > 0 })
                return Scanned(new DrawingSession(workingPath, workingDoc, persisted,
                    persistedTch ?? TchOverlay.Empty));
            if (trustEmptySource)
                return Scanned(new DrawingSession(workingPath, workingDoc,
                    UnparsedCensus.Empty, TchOverlay.Empty));
            if (!File.Exists(path))
                throw new InvalidOperationException(
                    "working 副本无源图且无 census，无法核验完整性：请提供源图或删除 working 副本重新导入");
            var (_, rebuilt, rebuiltTch) = LoadDwg(path);
            var rebuiltOverlay = rebuiltTch.IsEmpty ? (persistedTch ?? TchOverlay.Empty) : rebuiltTch;
            return Scanned(new DrawingSession(workingPath, workingDoc, rebuilt, rebuiltOverlay));
        }
        var (dwgDoc, census, tchOverlay) = LoadDwg(path);
        var session = new DrawingSession(workingPath, dwgDoc, census, tchOverlay);
        session.SaveWorking();
        return session;
    }
    if (ext != ".dxf")
        throw new NotSupportedException($"不支持的图纸格式: {ext}");
    var (doc, fresh) = LoadDxf(path);
    var dxfCensus = fresh.TotalCount > 0 ? fresh : persisted;
    return Scanned(new DrawingSession(WorkingPathFor(path), doc, dxfCensus,
        persistedTch ?? TchOverlay.Empty));
}
```

```csharp
// 4) LoadDwg（约 :229-236）：
private static (CadDocument Doc, UnparsedCensus Census, TchOverlay TchOverlay) LoadDwg(string path)
{
    using var reader = new DwgReader(path);
    var messages = new List<string>();
    reader.OnNotification += (_, e) => messages.Add(e.Message);
    var doc = reader.Read();
    return (doc, UnparsedCensus.FromNotifications(messages),
        TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc));
}
```

> 注意：`LoadDwg` 调用点仅两处（`:180` R9 重建、`:184` 首载），按上文同步改三元组解构。

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~TchOverlayDecoder|FullyQualifiedName~DrawingSession"`
Expected: PASS（含既有 DrawingSession 测试不回归）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Data/DrawingSession.cs src/CadAgent.Data/Tarch/TchOverlayDecoder.cs tests/CadAgent.Data.Tests/Tarch/TchOverlayDecoderTests.cs
git commit -m "feat(drawing): DrawingSession 单读捕获 TCH overlay（墙几何 + 尺寸量测）并随会话携带"
```

---

### Task 4: View 渲染注入（`TchRenderItems` + `RenderModelBuilder` + Locked 文案 + MainViewModel overlay 接线）

**Files:**
- Create: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `src/CadAgent.View/Rendering/RenderModel.cs:119-127`（`Build(session, out skipped)` 末尾追加 `items.AddRange(TchRenderItems.Build(session));`）
- Modify: `src/CadAgent.View/Editing/EditRouting.cs:40-43`（Locked 分支按 `tch:` 前缀区分文案）
- Modify: `src/CadAgent.View/ViewModels/MainViewModel.cs:42-55`（载入 persistedTch → 传入 `DrawingSession.Load` → 非空时保存 overlay 侧车；补 `using CadAgent.View.ViewModels` 已有、追加 `using CadAgent.Data.Tarch;`）
- Test: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

**Interfaces:**
- Consumes: `TchOverlay`、`TchGeomRecord`、`TarchDecodedRecord`、`DimGeomAdapter.AdaptTarch(records) → (Dims, Warnings)`、`RenderModelBuilder.LayerColorRgb(Layer?)`、`RenderItem` record、`TchOverlayStore.Load/Save`、`DrawingSession.Load(..., TchOverlay? persistedTch = null)`
- Produces: `TchRenderItems.HandlePrefix = "tch:"`；`TchRenderItems.Build(DrawingSession session)`；`TchRenderItems.Build(TchOverlay overlay, CadDocument doc) → IReadOnlyList<RenderItem>`

- [ ] **Step 1: Write the failing test**

`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`：

```csharp
using ACadSharp;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.Data.Tarch;
using CadAgent.View.Editing;
using CadAgent.View.Rendering;

namespace CadAgent.View.Tests;

public class TchRenderItemsTests
{
    [Fact]
    public void Build_WallInjectedAsLockedPolyline_BlockScopedSkipped()
    {
        var overlay = new TchOverlay(
            new[]
            {
                new TchGeomRecord("29E", "TCH_WALL", "WALL", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0) }, false) }),
                new TchGeomRecord("B2", "TCH_WALL", "WALL", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
            Array.Empty<TarchDecodedRecord>());

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem wall = Assert.Single(items);
        Assert.Equal(RenderKind.Polyline, wall.Kind);
        Assert.Equal("tch:29E:0", wall.Handle);
        Assert.Equal("WALL", wall.Layer);
        Assert.True(wall.Locked);
        Assert.False(wall.Closed);
        Assert.Equal(3, wall.Points.Count);
    }

    [Fact]
    public void Build_DimSegmentsAndLabels_InjectedLocked()
    {
        var run = new TchDimensionRunView(0, 0, 0, 0, 50.0, null,
            new[] { 100.0, 200.0 }, new[] { "100", "200" }, null);
        var rec = new TarchDecodedRecord("318D", "TCH_DIMENSION2", TarchEntityKind.Dimension, "PUB_DIM", null,
            Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
            "none", 10, Array.Empty<string>(), run);
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), new[] { rec });

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        List<RenderItem> lines = items.Where(i => i.Kind == RenderKind.Line).ToList();
        List<RenderItem> texts = items.Where(i => i.Kind == RenderKind.Text).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(2, texts.Count);
        Assert.All(lines, l => Assert.True(l.Locked));
        Assert.Contains(lines, l => l.Handle == "tch:318D:0");
        Assert.All(texts, t => Assert.True(t.Locked));
        Assert.Contains(texts, t => t.Text == "100" && t.TextHeight == 150.0 && t.Handle == "tch:318D:0:t");
        Assert.Contains(texts, t => t.Text == "200" && t.Handle == "tch:318D:1:t");
    }

    [Fact]
    public void Build_SessionOverlay_AppendedByRenderModelBuilder()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        try
        {
            var overlay = new TchOverlay(
                new[]
                {
                    new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 0.0) }, false) }),
                },
                Array.Empty<TarchDecodedRecord>());
            DrawingSession session = DrawingSession.Load(dxf, null, false, overlay);

            IReadOnlyList<RenderItem> items = RenderModelBuilder.Build(session);

            Assert.Contains(items, i => i.Handle == "tch:A1:0" && i.Kind == RenderKind.Polyline && i.Locked);
            Assert.Contains(items, i => i.Kind == RenderKind.Line); // 原生 Line 照常
        }
        finally { File.Delete(dxf); }
    }

    [Fact]
    public void EditRouting_LockedTchHandle_ReasonIsTchReadOnly()
    {
        var vp = new LayoutViewportContext("Q1", (0, 0), 100, 100, 100, (0, 0), 0);
        var item = new RenderItem(RenderKind.Polyline, new[] { (0.0, 0.0), (1.0, 0.0) }, "WALL", 0xFFFFFF,
            null, 0, 0, "tch:29E:0", Locked: true);

        EditRoute route = EditRouting.Route(vp, item, (0, 0));

        Assert.Equal(EditSpaceIntent.Locked, route.Intent);
        Assert.Equal("天正对象只读（已解析显示，不参与编辑）", route.Reason);
    }

    [Fact]
    public void MainViewModel_LoadsPersistedTchOverlay_AndPassesToSession()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        string projectDir = Directory.CreateTempSubdirectory("view-tch-overlay").FullName;
        try
        {
            var overlay = new TchOverlay(
                new[]
                {
                    new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 0.0) }, false) }),
                },
                Array.Empty<TarchDecodedRecord>());
            Assert.True(TchOverlayStore.Save(projectDir, dxf, overlay));

            var vm = new CadAgent.View.ViewModels.MainViewModel(dxf, projectDir);

            Assert.Null(vm.ErrorMessage);
            Assert.False(vm.Session.TchOverlay.IsEmpty);
            Assert.Contains(vm.Items, i => i.Handle == "tch:A1:0" && i.Kind == RenderKind.Polyline && i.Locked);
        }
        finally
        {
            File.Delete(dxf);
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }
}
```

> 说明：`LayoutViewportContext` 的构造参数按仓库现状签名核对你写入的测试（`EditViewModelTests`/`EditRouting` 同款；若签名不同按实际构造，断言不变）。

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~TchRenderItems"`
Expected: FAIL — `TchRenderItems` 不存在。

- [ ] **Step 3: Write implementation**

`src/CadAgent.View/Rendering/TchRenderItems.cs`：

```csharp
using ACadSharp;
using ACadSharp.Tables;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tarch;

namespace CadAgent.View.Rendering;

/// <summary>
/// 解析支持矩阵点亮（渲染侧）：已解 TCH 几何 → 只读 RenderItem（R-4）。
/// TCH_WALL 折线（仅模型空间）+ TCH_DIMENSION2 量测段线/标注文本（经 DimGeomAdapter.AdaptTarch，
/// dim-audit 同口径；块内/纸面由 AdaptTarch 排除）。句柄命名空间 tch:{handle}:{i}；
/// 全部 Locked=true（只读图元，不参与编辑）。
/// </summary>
public static class TchRenderItems
{
    public const string HandlePrefix = "tch:";

    /// <summary>TCH_DIMENSION2 标注纸面字高 mm（同 TarchAssembler.Dim2LabelPaperHeightMm）。</summary>
    private const double DimLabelPaperHeightMm = 3.0;

    public static IReadOnlyList<RenderItem> Build(DrawingSession session) =>
        Build(session.TchOverlay, session.Doc);

    public static IReadOnlyList<RenderItem> Build(TchOverlay overlay, CadDocument doc)
    {
        if (overlay.IsEmpty) return Array.Empty<RenderItem>();
        var items = new List<RenderItem>();

        foreach (TchGeomRecord wall in overlay.Walls)
        {
            if (wall.Space is not null) continue;
            string layer = wall.Layer ?? "0";
            uint color = LayerColor(doc, layer);
            int i = 0;
            foreach (TchGeomPolyline poly in wall.Polylines)
            {
                if (poly.Points.Count < 2) { i++; continue; }
                items.Add(new RenderItem(
                    RenderKind.Polyline,
                    poly.Points.Select(p => (p.X, p.Y)).ToList(),
                    layer, color, null, 0, 0,
                    $"{HandlePrefix}{wall.Handle}:{i++}", Closed: poly.Closed, Locked: true));
            }
        }

        var scaleByHandle = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (TarchDecodedRecord rec in overlay.DimRecords)
        {
            if (rec.DimensionRun?.ObjectScale is double s && double.IsFinite(s) && s > 0)
                scaleByHandle[rec.Handle] = s;
        }

        var (dims, _) = DimGeomAdapter.AdaptTarch(overlay.DimRecords);
        int j = 0;
        foreach (DimGeomRecord d in dims)
        {
            uint color = LayerColor(doc, d.Layer);
            int segIndex = j++;
            items.Add(new RenderItem(
                RenderKind.Line,
                new[] { (d.DefPoint1.X, d.DefPoint1.Y), (d.DefPoint2.X, d.DefPoint2.Y) },
                d.Layer, color, null, 0, 0,
                $"{HandlePrefix}{d.Handle}:{segIndex}", Locked: true));

            if (d.Shown.Length > 0 && scaleByHandle.TryGetValue(d.Handle, out double scale))
            {
                double height = DimLabelPaperHeightMm * scale;
                if (double.IsFinite(height) && height > 0)
                {
                    double rotDeg = Math.Atan2(d.AxisU.Y, d.AxisU.X) * 180.0 / Math.PI;
                    items.Add(new RenderItem(
                        RenderKind.Text,
                        new[] { (d.TextXy.X, d.TextXy.Y) },
                        d.Layer, color, d.Shown, height, rotDeg,
                        $"{HandlePrefix}{d.Handle}:{segIndex}:t", Locked: true));
                }
            }
        }
        return items;
    }

    private static uint LayerColor(CadDocument doc, string layerName)
    {
        Layer? layer = null;
        foreach (Layer l in doc.Layers)
        {
            if (string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase)) { layer = l; break; }
        }
        return RenderModelBuilder.LayerColorRgb(layer);
    }
}
```

`src/CadAgent.View/Rendering/RenderModel.cs` 修改（`Build(session, out skippedCount)`）：

```csharp
    public static IReadOnlyList<RenderItem> Build(DrawingSession session, out int skippedCount)
    {
        var items = new List<RenderItem>();
        int skipped = 0;
        foreach (Entity e in session.Doc.Entities)
            Append(e, items, ref skipped, Affine.Identity, rotationDeg: 0, heightScale: 1, byBlockColor: null, depth: 0);
        items.AddRange(TchRenderItems.Build(session));
        skippedCount = skipped;
        return items;
    }
```

`src/CadAgent.View/Editing/EditRouting.cs` 修改：

```csharp
        if (hit?.Locked == true)
            return new EditRoute(EditSpaceIntent.Locked, false,
                hit.Handle.StartsWith(TchRenderItems.HandlePrefix, StringComparison.Ordinal)
                    ? "天正对象只读（已解析显示，不参与编辑）"
                    : "视口边框只读");
```

`src/CadAgent.View/ViewModels/MainViewModel.cs` 修改（顶部 usings 追加 `using CadAgent.Data.Tarch;`；try 块约 :43-49）：

```csharp
            var persisted = UnparsedCensusStore.LoadTrusted(projectDir, drawingPath, out bool verifiedEmpty);
            var persistedTch = TchOverlayStore.Load(projectDir, drawingPath);
            _session = DrawingSession.Load(drawingPath, persisted, verifiedEmpty, persistedTch);
            if (!verifiedEmpty && File.Exists(drawingPath))
            {
                _ = UnparsedCensusStore.Save(projectDir, drawingPath, _session.Unparsed);
                if (!_session.TchOverlay.IsEmpty)
                    _ = TchOverlayStore.Save(projectDir, drawingPath, _session.TchOverlay);
            }
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~TchRenderItems|FullyQualifiedName~EditRouting"`
Expected: PASS（既有 `视口边框只读` 断言不回归）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.View/Rendering/TchRenderItems.cs src/CadAgent.View/Rendering/RenderModel.cs src/CadAgent.View/Editing/EditRouting.cs tests/CadAgent.View.Tests/TchRenderItemsTests.cs
git commit -m "feat(view): TCH overlay 注入渲染模型（只读 tch: 图元）+ Locked 路由文案区分"
```

---

### Task 5: census 拆分 + 警示文案 + View 闸口接线（点亮）

**Files:**
- Modify: `src/CadAgent.Data/UnparsedCensus.cs`（`using CadAgent.Core;`；新增 `UnparsedSplit` record 与 `UnparsedCensus.SplitBy(ISupportMatrix)`）
- Create: `src/CadAgent.View/ViewModels/SupportMatrixNotes.cs`
- Modify: `src/CadAgent.View/MainWindow.cs:427-431`（stateNotes 改用 `SupportMatrixNotes`）
- Modify: `src/CadAgent.View/ViewModels/EditViewModel.cs:292`、`src/CadAgent.View/VisionScanMode.cs:145`（`new EmptySupportMatrix()` → `TchSupportMatrix.Instance`）
- Test: `tests/CadAgent.Data.Tests/UnparsedCensusTests.cs`（追加 SplitBy 测试）、`tests/CadAgent.Data.Tests/GateDetectorTests.cs`（追加真矩阵测试）、`tests/CadAgent.View.Tests/UnparsedStateNoteHeadlessTests.cs`（夹具迁移+分拆测试）、`tests/CadAgent.View.Tests/EditViewModelTests.cs`（夹具迁移）、`tests/CadAgent.View.Tests/VisionScanModeTests.cs`（夹具迁移）

**Interfaces:**
- Consumes: `TchSupportMatrix.Instance`、`UnparsedCensus.Classes/TotalCount`、`ISupportMatrix`
- Produces: `UnparsedSplit(int SupportedCount, int UnsupportedCount, IReadOnlyList<UnparsedClassBrief> Supported, IReadOnlyList<UnparsedClassBrief> Unsupported)`；`UnparsedCensus.SplitBy(ISupportMatrix matrix) → UnparsedSplit`；`SupportMatrixNotes.Build(UnparsedCensus census, ISupportMatrix matrix) → IReadOnlyList<string>`

- [ ] **Step 1: Write the failing tests**

(a) `tests/CadAgent.Data.Tests/UnparsedCensusTests.cs` 追加：

```csharp
    [Fact]
    public void SplitBy_MatrixSplitsSupportedAndUnsupported()
    {
        var census = new UnparsedCensus(new[]
        {
            new UnparsedClassBrief("TCH_WALL", 40),
            new UnparsedClassBrief("TCH_DIMENSION2", 6),
            new UnparsedClassBrief("TCH_OPENING", 20),
        });

        UnparsedSplit split = census.SplitBy(CadAgent.Core.Cad.Tarch.TchSupportMatrix.Instance);

        Assert.Equal(46, split.SupportedCount);
        Assert.Equal(20, split.UnsupportedCount);
        Assert.Equal(2, split.Supported.Count);
        Assert.Equal("TCH_OPENING", Assert.Single(split.Unsupported).CppClassName);

        UnparsedSplit none = census.SplitBy(new CadAgent.Core.EmptySupportMatrix());
        Assert.Equal(0, none.SupportedCount);
        Assert.Equal(66, none.UnsupportedCount);
    }
```

(b) `tests/CadAgent.Data.Tests/GateDetectorTests.cs` 追加：

```csharp
    [Fact]
    public void Inspect_TchSupportMatrix_LitClassesNotUnsupported()
    {
        var summary = new DrawingSummary("test.dxf", "AC1027", new[] { "0" },
            new[] { new EntityBrief("1", "Line", "0") },
            new[] { new UnknownBrief("2", "TCH_WALL", "TCH_WALL", "Tangent") },
            new[] { UnparsedBrief("TCH_WALL"), UnparsedBrief("TCH_DIMENSION2"), UnparsedBrief("TCH_OPENING") });

        var report = GateDetector.Inspect(summary, CadAgent.Core.Cad.Tarch.TchSupportMatrix.Instance);

        Assert.Equal(GateLevel.Yellow, report.Level);
        Assert.Equal("TCH_OPENING", Assert.Single(report.Unsupported).CppClassName);
        Assert.Contains("只读审查", report.Guidance);
    }

    [Fact]
    public void Inspect_TchSupportMatrix_AllLit_Green()
    {
        var summary = new DrawingSummary("test.dxf", "AC1027", new[] { "0" },
            new[] { new EntityBrief("1", "Line", "0") },
            Array.Empty<UnknownBrief>(),
            new[] { UnparsedBrief("TCH_WALL"), UnparsedBrief("TCH_DIMENSION2") });

        var report = GateDetector.Inspect(summary, CadAgent.Core.Cad.Tarch.TchSupportMatrix.Instance);

        Assert.Equal(GateLevel.Green, report.Level);
        Assert.Empty(report.Unsupported);
    }
```

(c) `tests/CadAgent.View.Tests/UnparsedStateNoteHeadlessTests.cs`：
- 既有夹具迁移：`InjectCensus()`（约 :46）与 `WorkingDegrade_...` 内（约 :110）的 `new UnparsedClassBrief("TCH_WALL", 2)` → `new UnparsedClassBrief("TCH_OPENING", 2)`；注释中 `TCH_WALL×2` 同步改 `TCH_OPENING×2`（既有断言 `含 2 个未解析天正对象，显示不完整（只读审查）` 逐字保留）。
- 新增分拆用例：

```csharp
    [AvaloniaFact]
    public void LitAndUnlitCensus_StateNoteSplitsCounts()
    {
        using var f = new Fixture();
        UnparsedCensusStore.Save(f.ProjectDir, f.DxfPath, new UnparsedCensus(new[]
        {
            new UnparsedClassBrief("TCH_WALL", 2),
            new UnparsedClassBrief("TCH_OPENING", 1),
        }));
        var vm = new MainViewModel(f.DxfPath, f.ProjectDir);
        var window = new MainWindow(vm, new FixedIdentity(new OperatorIdentity("tester", Role.Draw)));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.NotNull(window.StateNote);
            Assert.Contains("含 1 个未解析天正对象，显示不完整（只读审查）", window.StateNote!.Text);
            Assert.Contains("另 2 个已支持天正对象已解析显示（TCH_WALL 2）", window.StateNote.Text);
        }
        finally { window.Close(); }
    }
```

(d) `tests/CadAgent.View.Tests/EditViewModelTests.cs`：
- `RedDxf()`（约 :672-673）`DxfName/CppClassName = "TCH_WALL"` → `"TCH_OPENING"`（EditViewModel 闸口切到 `TchSupportMatrix` 后 TCH_WALL 会变 Green，Red 夹具必须用未点亮类）；同文件 `Edit_YellowUnparsed_RefusedNoTx_RunRejectedAudit`（约 :871）`new UnparsedClassBrief("TCH_WALL", 2)` → `new UnparsedClassBrief("TCH_OPENING", 2)`；注释同步。
- 新增点亮用例（放在 Yellow 用例旁）：

```csharp
    [Fact]
    public async Task Edit_LitOnlyCensus_GateGreen_EditAllowed()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-edit-lit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectDir, ".cadagent"));
        var census = new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_WALL", 2) });
        try
        {
            DrawingSession session = DrawingSession.Load(dxf, census);
            using var audit = new SqliteAuditStore(Path.Combine(projectDir, ".cadagent", "audit.db"));
            var vm = new EditViewModel(session, audit, new SnapshotStore(Path.Combine(projectDir, ".cadagent", "snapshots")),
                new FixedIdentity(new OperatorIdentity("tester", Role.Draw)),
                new RoleChecker(), projectDir);

            EditResult r = await vm.DrawLineAsync(0, 0, 50, 50);

            Assert.True(r.Ok, r.Error); // 点亮类不再触发只读拦截
            Assert.NotEqual("", r.TxId);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(dxf);
            if (Directory.Exists(projectDir)) Directory.Delete(projectDir, true);
        }
    }
```

(e) `tests/CadAgent.View.Tests/VisionScanModeTests.cs`：`InjectCensus`（约 :72）`new UnparsedClassBrief("TCH_WALL", 2)` → `new UnparsedClassBrief("TCH_OPENING", 2)`。

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~UnparsedCensus|FullyQualifiedName~GateDetector"`
Expected: FAIL — `SplitBy`/`UnparsedSplit` 不存在（视图侧新增分拆用例也必红，`SupportMatrixNotes` 不存在）。

- [ ] **Step 3: Write implementation**

(a) `src/CadAgent.Data/UnparsedCensus.cs`：顶部补 `using CadAgent.Core;`，在 `UnparsedCensus` 类内追加（`ValidateTotal` 之后）：

```csharp
    /// <summary>按支持矩阵拆分 census（点亮口径，R-5）：Supported=matrix.IsSupported 的类及对象数。</summary>
    public UnparsedSplit SplitBy(ISupportMatrix matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        var supported = new List<UnparsedClassBrief>();
        var unsupported = new List<UnparsedClassBrief>();
        int supportedCount = 0, unsupportedCount = 0;
        foreach (UnparsedClassBrief c in Classes)
        {
            if (matrix.IsSupported(c.CppClassName))
            {
                supported.Add(c);
                supportedCount = checked(supportedCount + c.Count);
            }
            else
            {
                unsupported.Add(c);
                unsupportedCount = checked(unsupportedCount + c.Count);
            }
        }
        return new UnparsedSplit(supportedCount, unsupportedCount, supported, unsupported);
    }
```

并在 `UnparsedClassBrief` record 旁追加：

```csharp
/// <summary>census 按支持矩阵拆分结果（点亮口径）：已支持类/未支持类各自的类清单与对象计数。</summary>
public sealed record UnparsedSplit(
    int SupportedCount,
    int UnsupportedCount,
    IReadOnlyList<UnparsedClassBrief> Supported,
    IReadOnlyList<UnparsedClassBrief> Unsupported);
```

(b) `src/CadAgent.View/ViewModels/SupportMatrixNotes.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data;

namespace CadAgent.View.ViewModels;

/// <summary>
/// 支持矩阵点亮后的 census 警示文案（MainWindow stateNotes 单点来源，R-5）：
/// 未点亮类 → 「含 {N} 个未解析天正对象，显示不完整（只读审查）」；
/// 点亮类 → 「另 {M} 个已支持天正对象已解析显示（TCH_WALL 40、TCH_DIMENSION2 6）」。
/// </summary>
public static class SupportMatrixNotes
{
    public static IReadOnlyList<string> Build(UnparsedCensus census, ISupportMatrix matrix)
    {
        if (census.TotalCount == 0) return Array.Empty<string>();
        UnparsedSplit split = census.SplitBy(matrix);
        var notes = new List<string>();
        if (split.UnsupportedCount > 0)
            notes.Add($"含 {split.UnsupportedCount} 个未解析天正对象，显示不完整（只读审查）");
        if (split.SupportedCount > 0)
            notes.Add($"另 {split.SupportedCount} 个已支持天正对象已解析显示（{string.Join("、", split.Supported.Select(c => $"{c.CppClassName} {c.Count}"))}）");
        return notes;
    }
}
```

(c) `src/CadAgent.View/MainWindow.cs`（`:427-431`，顶部 usings 补 `using CadAgent.Core.Cad.Tarch;`）：

```csharp
        var stateNotes = new List<string>();
        // 防假 Green 切片 T3 + 支持矩阵点亮：census 警示按矩阵拆分——未点亮类计入「未解析」，
        // 已点亮类（TCH_WALL/TCH_DIMENSION2）已解析显示（文案单点来源 SupportMatrixNotes）。
        stateNotes.AddRange(SupportMatrixNotes.Build(vm.Session.Unparsed, TchSupportMatrix.Instance));
```

(d) `src/CadAgent.View/ViewModels/EditViewModel.cs`（`:292`，补 `using CadAgent.Core.Cad.Tarch;`）：

```csharp
        GateReport gate = GateDetector.Inspect(_session.Summarize(), TchSupportMatrix.Instance);
```

(e) `src/CadAgent.View/VisionScanMode.cs`（`:145`，补 `using CadAgent.Core.Cad.Tarch;`）：

```csharp
        var gate = GateDetector.Inspect(doc.Summarize(), TchSupportMatrix.Instance);
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~UnparsedCensus|FullyQualifiedName~GateDetector"`
Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~UnparsedStateNote|FullyQualifiedName~EditViewModel|FullyQualifiedName~VisionScan"`
Expected: PASS（含既有夹具迁移后用例）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Data/UnparsedCensus.cs src/CadAgent.View/ViewModels/SupportMatrixNotes.cs src/CadAgent.View/MainWindow.cs src/CadAgent.View/ViewModels/EditViewModel.cs src/CadAgent.View/VisionScanMode.cs tests/CadAgent.Data.Tests/UnparsedCensusTests.cs tests/CadAgent.Data.Tests/GateDetectorTests.cs tests/CadAgent.View.Tests/UnparsedStateNoteHeadlessTests.cs tests/CadAgent.View.Tests/EditViewModelTests.cs tests/CadAgent.View.Tests/VisionScanModeTests.cs
git commit -m "feat(view): census 按支持矩阵拆分警示 + View 闸口接入 TchSupportMatrix（管线 Fixture 迁移到未点亮类）"
```

---

### Task 6: elec-tdbe-01 端到端验收 + 收口

**Files:**
- Test: `tests/CadAgent.View.Tests/TchSupportMatrixLightUpTests.cs`
- 文档：本计划末尾「验收记录」追加实测数字（见 Step 5）

**Interfaces:**
- Consumes: `MainViewModel(drawingPath, projectDir)`、`TarchSpecimens.ElecTdbe01()`（`CadAgent.Data.Tests.Tarch`）、`TchSupportMatrix.Instance`、`SupportMatrixNotes.Build`、`TchRenderItems.HandlePrefix`、`UnparsedCensusStore`/`TchOverlayStore` 侧车
- Produces: 无新公开接口（端到端验收）

- [ ] **Step 1: Write the failing test**

`tests/CadAgent.View.Tests/TchSupportMatrixLightUpTests.cs`：

```csharp
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tests.Tarch;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class TchSupportMatrixLightUpTests
{
    [SkippableFact]
    public void ElecTdbe01_LitClasses_RenderedAndCensusSplit_SidecarRestoredOnReopen()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string projectDir = Directory.CreateTempSubdirectory("tch-lightup").FullName;
        try
        {
            // 复制到临时目录：不得在标本目录落 working sidecar
            string work = Path.Combine(projectDir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, work);

            var vm = new MainViewModel(work, projectDir);
            Assert.Null(vm.ErrorMessage);

            // census 拆分：205 = 46 已支持（TCH_WALL 40 + TCH_DIMENSION2 6）+ 159 未解析
            UnparsedCensus census = vm.Session.Unparsed;
            Assert.Equal(205, census.TotalCount);
            UnparsedSplit split = census.SplitBy(TchSupportMatrix.Instance);
            Assert.Equal(46, split.SupportedCount);
            Assert.Equal(159, split.UnsupportedCount);

            IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, TchSupportMatrix.Instance);
            Assert.Contains(notes, n => n == "含 159 个未解析天正对象，显示不完整（只读审查）");
            Assert.Contains(notes, n => n == "另 46 个已支持天正对象已解析显示（TCH_WALL 40、TCH_DIMENSION2 6）");

            // 渲染注入：40 墙折线 + 25 尺寸段线（#65 golden tarchDimension2=25），全部 Locked
            List<RenderItem> tchItems = vm.Items.Where(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix)).ToList();
            Assert.Equal(40, tchItems.Count(i => i.Kind == RenderKind.Polyline));
            Assert.Equal(25, tchItems.Count(i => i.Kind == RenderKind.Line));
            Assert.All(tchItems, i => Assert.True(i.Locked));

            // 侧车已写；二次打开走 working 分支经侧车恢复 overlay（渲染与拆分一致）
            Assert.True(File.Exists(Path.Combine(projectDir, ".cadagent", "tch-overlay.json")));
            var second = new MainViewModel(work, projectDir);
            Assert.Null(second.ErrorMessage);
            Assert.Equal(205, second.Session.Unparsed.TotalCount);
            Assert.Equal(40, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Polyline));
            Assert.Equal(25, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Line));
        }
        finally
        {
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }
}
```

> 注：`SupportMatrixNotes` 的类清单顺序由 `SplitBy` 遍历 `census.Classes` 顺序决定（`FromNotifications` 按计数降序：TCH_TEXT 48、TCH_WALL 40、…、TCH_DIMENSION2 6）→ 唯一精确串为 `TCH_WALL 40、TCH_DIMENSION2 6`（断言已钉）。

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~TchSupportMatrixLightUp"`
Expected: FAIL（`SupportMatrixNotes`/`TchRenderItems` 尚未实现，或数字未达 205/46/159）。

- [ ] **Step 3: Run test with full chain（Task 1-5 完成后）**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~TchSupportMatrixLightUp"`
Expected: PASS。若数字与期望不符（如实测已支持类计数不同、或 DIM2 有文本项/无文本项），核对 `TchSupportMatrix` 点亮清单与 `SplitBy` 口径后修正实现/夹具——**不改期望去迁就实现**；把差异记录进 Step 5。

- [ ] **Step 4: 全量门禁**

Run: `dotnet test CadAgent.sln`
Expected: 0 失败（Skip 为环境/标本门控）。同时在主检出项目目录上人工复验产品：打开 `outputs/specimens/elec-tdbe/elec-tdbe-01.dwg` 的副本，状态栏/警示应显示「含 159 个未解析天正对象，显示不完整（只读审查）；另 46 个已支持天正对象已解析显示（TCH_WALL 40、TCH_DIMENSION2 6）」，画布应出现 40 面墙中心线与 25 段尺寸线（点选其中任意 TCH 图元提示「天正对象只读（已解析显示，不参与编辑）」）。

- [ ] **Step 5: 收口记录 + Commit**

在本计划末尾追加「验收记录」小节：实测数字（205→46/159、40 墙、25 段线、文本项数）、残余限制（Deferred 列表）、全量门禁计数。

```bash
git add docs/superpowers/plans/2026-12-26-view-support-matrix-lightup.md tests/CadAgent.View.Tests/TchSupportMatrixLightUpTests.cs
git commit -m "test(view): elec-tdbe-01 支持矩阵点亮端到端验收（205→159 未解析 + 46 已解析显示）"
```

---

## 自检（写计划时已核）

- **Spec 覆盖**：§11 解析支持矩阵渐进点亮 → Task 1/5/6；§4.2 闸口 → Task 5（R-6）；§7.6 停损披露 → R-2/R-7 Deferred；`UnparsedCensus` 防假 Green → Task 5 拆分不改变未点亮类拦截语义。
- **接口一致**：`TchOverlay(Walls, DimRecords)` / `IsEmpty`（Task 2）被 Task 3/4 使用；`TchRenderItems.HandlePrefix`（Task 4）被 Task 4 测试与 Task 6 使用；`UnparsedSplit`/`SplitBy`（Task 5）被 `SupportMatrixNotes` 与 Task 6 使用；`TchSupportMatrix.Instance`（Task 1）被 Task 5 闸口、`SupportMatrixNotes` 调用、Task 6 测试使用。
- **已知需实现时核对**：`LayoutViewportContext` 构造签名（Task 4 测试）、`DimGeomAdapter.AdaptTarch` 对 `TCH_DIMENSION2` 的 `MeasurementLabels` 配对行为（影响 Task 4 文本项与 Task 6 文本项计数，以实测为准）、`doc.Layers`/`doc.BlockRecords` 在 `new CadDocument()` 上的可枚举性（Task 3 测试）。

---

## 验收记录（2026-12-26，Task 6 收口）

**端到端验收测试**：`tests/CadAgent.View.Tests/TchSupportMatrixLightUpTests.cs`
（`ElecTdbe01_LitClasses_RenderedAndCensusSplit_SidecarRestoredOnReopen`，SkippableFact；标本 `elec-tdbe-01.dwg` 先 `File.Copy` 到临时目录再打开，标本目录不落 sidecar）。

命令：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~TchSupportMatrixLightUp"`
结果：通过 1，失败 0，跳过 0（耗时 5 s）。说明：Task 1-5 已在 HEAD 5dc3b2d 落地，本测试写时即全链 GREEN（计划 Step 2 的「先红」为计划编写时点预期）。

**实测数字（elec-tdbe-01，只信实测）**：

- census：`TotalCount = 205`；`SplitBy(TchSupportMatrix.Instance)` → 已支持 46（`TCH_WALL 40`、`TCH_DIMENSION2 6`）+ 未解析 159。类分布（census 顺序）：`TCH_TEXT 48、TCH_WALL 40、TCH_DRAWINGNAME 33、TCH_MULTILEADER 28、TCH_OPENING 20、TCH_COLUMN 18、TCH_CABLETRY 7、TCH_DIMENSION2 6、TCH_EFITTING 3、TCH_RECT 1、TCH_MTEXT 1`。
- 警示文案（`SupportMatrixNotes.Build`，两条精确串均命中）：
  - `含 159 个未解析天正对象，显示不完整（只读审查）`
  - `另 46 个已支持天正对象已解析显示（TCH_WALL 40、TCH_DIMENSION2 6）`
- 渲染注入（`tch:` 句柄）：共 65 项 = 墙折线 40（`RenderKind.Polyline`）+ 尺寸段线 25（`RenderKind.Line`）+ 标注文本 **0**（`RenderKind.Text`）；65/65 `Locked=true`。
  - 文本项实测为 0：6 条 `TCH_DIMENSION2` 记录的 `DimensionRun.ObjectScale` 均为空（V5 旧格式路未给比例），按 R-4「无比例则不出文字，不造假字高」不产 `Text`；另 `MeasurementLabels` 仅 1 条（`101BA9C`，labels=1 与 meas=1 配对），其余 5 条 labels=0。与期望不冲突，按实测记录。
- sidecar：首次打开写出 `.cadagent/tch-overlay.json`；二次 `new MainViewModel(work, projectDir)` 经侧车恢复 overlay，`Unparsed.TotalCount = 205`、墙折线 40、尺寸段线 25（与首次一致）。

**全量门禁**：`dotnet test CadAgent.sln`（worktree 根目录，EXIT=0）
11 个测试程序集全部通过：通过 4292，失败 0，跳过 47，总计 4339
（`Core 687/0/0`、`Data 1608/0/6`、`View 748/0/3`、`Cli 593/0/14`、`Acceptance 194/0/0`、`Acad 201/0/24`、`Zwcad 16/0/0`、`Llm 40/0/0`、`Report 31/0/0`、`PerfBaseline 98/0/0`、`TArchBridge 76/0/0`；Skip 为环境/标本门控）。

**人工 UI 复验**：本验收在无 GUI 环境执行，未启动桌面窗口。状态栏文案由本 e2e 断言（`SupportMatrixNotes` 精确串）+ `UnparsedStateNoteHeadlessTests` 合成窗口测试覆盖；画布 40 墙 + 25 段线及只读路由文案「天正对象只读（已解析显示，不参与编辑）」由 e2e 渲染断言 + `TchRenderItemsTests.EditRouting_LockedTchHandle_ReasonIsTchReadOnly` 覆盖。产品窗口内的人工目视复验留待人工步骤。

**残余限制（Deferred，沿用计划 R 节）**：① 未点亮 9 类（`TCH_TEXT 48` 等共 159 个）的解码需逐类 census+RE，后续切片；② CLI 闸口矩阵接线；③ 布局幅面视口内模型不含 TCH（仅模型幅面全图注入）；④ TCH 编辑写回不做（只读图元）；⑤ `TchOverlayStore` 沿用单文件多源互斥限制（同 `UnparsedCensusStore`）；⑥ View `EditViewModel` 审计字段 `unparsedCount` 仍记 census 总数；⑦ TCH_DIMENSION2 标注文本在无 `ObjectScale` 时不显示（如实测 elec-tdbe-01 文本项为 0）。
