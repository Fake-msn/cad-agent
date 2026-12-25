# TCH 几何入场景 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 让 dim-audit 的 `NormalizedScene` 覆盖 TCH 自有几何与 INSERT 块内几何，修正块内 TCH 实体空间归属，压低 arch-s1/s3 的假孤立/假断链异常量并让 headless 与真炸开口径一致。

**Architecture:** 四层各司其职：ACadSharp 捕获层（新增载荷空间归属字段）→ Core 解码层（`Cad/Tarch/` 新增 TCH 实体几何解码器，零 I/O 零 ACadSharp）→ Data 场景层（`SceneBuilder` 增块展开 + TCH 几何注入）→ 审计/CLI 消费层（块内 TCH 尺寸排除 + golden 重生成）。T1 归因先行，T4 原生几何按类设门禁。

**Tech Stack:** .NET 8 / C#、xunit + Xunit.SkippableFact、`System.Text.Json`、vendored ACadSharp 3.8.35（MIT，CadAgent 补丁）。

**Spec:** `docs/superpowers/specs/2026-12-25-tch-geometry-in-scene-design.md`

## Global Constraints

- **提交身份用环境变量**（不改 git config）：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit …`。
- **语料不入库**：标本只在 `outputs/` 下；测试用 `[SkippableFact]` + `Skip.If(path is null, "…标本不在场")`，在场必真断言（不 vacuous 跳过）。`outputs/` gitignored，归档结论不提交。
- **10 键查看口投影不变**：`TarchRecordView` / `TarchJson.Project` 仍 10 键；新增空间归属字段不进该投影；旧侧车缺字段=null 容错（null=模型空间语义）。
- **golden 实测重生成、不手改数字**：每次数值变化后用同链一次性生成器重跑并同步 `ExpectedTarchDimension2`/`DimAuditGoldenTests` 断言；生成器用完删除不入库。
- **Core 解码层零 I/O、零 ACadSharp 依赖**：`src/CadAgent.Core/Cad/Tarch/` 只吃 `byte[]`；几何结果类型用纯值类型。
- **ACadSharp IO 测试程序集 `DisableTestParallelization = true` 不动、不新增并行**。
- **解码确定性**：无 `DateTime.Now`/随机/线程；同输入同输出。
- **验收命令（按项目跑，避免全 sln 超时）**：
  - `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -c Release --filter "FullyQualifiedName~CadAgent.Core.Tests.Tarch"`
  - `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~CadAgent.Data.Tests.Tarch|FullyQualifiedName~DimAudit"`
  - `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj -c Release --filter "FullyQualifiedName~DimAudit|FullyQualifiedName~ArchInfo"`
- **合并前**：Data.Tests 全量 + Core/CLI 相关集全绿、ISTQB 审查无阻断。

## Rulings（计划层裁定）

- **R-1（空间归属字段）**：`TchRawPayload` 末尾追加 `byte EntityMode = 0, ulong? OwnerBlockHandle = null`。取值来自 `CadEntityTemplate.EntityMode`（ACadSharp：`0`=块内实体，`1`=图纸空间，`2`=模型空间）；`EntityMode==0` 时 `OwnerBlockHandle = entityTemplate.OwnerHandle`（块记录句柄），其余 null。
- **R-2（记录层 Space）**：`TarchDecodedRecord` 末尾追加 `string? Space = null`：`null`=模型空间（默认/旧侧车兼容）、`"paper"`=图纸空间、`"block:{块名}"`=块定义内（块名按 `doc.BlockRecords[handle].Name` 解析，解析不到 `"block:{handle:X}"`）。10 键投影不变。
- **R-3（块内 dim 排除）**：`DimGeomAdapter.AdaptTarch` 跳过 `rec.Space is not null` 的 `TCH_DIMENSION2`，并加确定性 warning：`块内/非模型空间 TCH_DIMENSION2 已排除: {n} 条`。不改 `dimensionSources` 5 字段。
- **R-4（块展开句柄与层）**：`SceneBuilder` 展开 INSERT：句式柄路径 `"{insertHandle}:{index}"`（嵌套逐层 `:` 叠接）；层名照既有 `ResolveLayer(e, rules)` 口径（R-9）；`Insert` 自身仍按 Annotation 跳过不入场景。环守卫=块名访问栈 + 最大深度 32。
- **R-5（TCH 几何注入）**：`TchGeomRecord(Handle, DxfClass, Layer, Space, Polylines)`；注入场景时 `EType = DxfClass`（如 `TCH_WALL`）、`HandleHex = "tch:{handle}:{polyIndex}"`、`Layer = Layer ?? "0"`、`Space = Model`；`Space is not null` 的几何不注入；有注入时附 warning `TCH 几何注入: {n} 条`。
- **R-6（T4 逐类门禁）**：每类解码器必须给出 (a) 合成单测、(b) arch-s1 真实标本解出率断言（实测值写入测试）、(c) 注入后 dim-audit `anchorTotal/chainTotal` 实测对比。解不动/不达标的类：如实停损披露、不注入、不阻塞其他类。
- **R-7（T1 归档）**：T1 诊断跑完把归因 JSON/结论写 `outputs/tch-geom-scene/t1-census/`（gitignored）；诊断测试临时文件用完删除、不入库。

---

### Task 1: T1 归因定位（诊断 + 归因清单归档）

**Files:**
- Create（临时，完成后删除）: `tests/CadAgent.Data.Tests/DimAudit/TmpT1CensusTests.cs`
- Output（gitignored 归档）: `outputs/tch-geom-scene/t1-census/arch-s1.census.json`、`arch-s1.report.md`

**Interfaces:**
- Consumes: `TarchSpecimens.ArchS1()`、`DrawingSession.Load`、`TarchDecodeService.DecodeFile`、`DimAuditService.Run`、`SceneBuilder.Build`。
- Produces: 归因清单与占比结论（喂 T2/T4/T5 优先级）。

- [ ] **Step 1: 写诊断测试（临时）**

```csharp
// tests/CadAgent.Data.Tests/DimAudit/TmpT1CensusTests.cs（临时）
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;
using CadAgent.Data;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tarch;
using CadAgent.Data.Tests.Tarch;

namespace CadAgent.Data.Tests.DimAudit;

public class TmpT1CensusTests
{
    [SkippableFact]
    public void Census_ArchS1()
    {
        string? s1 = TarchSpecimens.ArchS1();
        Skip.If(s1 is null, "arch-s1 不在场");
        string tmp = Directory.CreateTempSubdirectory("t1-census").FullName;
        string copy = Path.Combine(tmp, "s1.dwg");
        File.Copy(s1!, copy);
        var exploded = DrawingSession.Load(copy);
        var tarch = TarchDecodeService.DecodeFile(copy);
        var view = DimAuditService.Run(exploded, tarch, ArchRuleSet.Empty, null, "ok", false, Array.Empty<string>());
        var (scene, _) = SceneBuilder.Build(exploded, ArchRuleSet.Empty);

        // 块内 handle 区间（原生实体 handle 的 min/max；MCAD 未知实体不在 BlockRecords 里，靠 handle 区间推断）
        var ranges = new List<(ulong Lo, ulong Hi, string Name)>();
        foreach (var br in exploded.Doc.BlockRecords)
        {
            if (br.Name is "*Model_Space" or "*Paper_Space") continue;
            var hs = br.Entities.Select(e => e.Handle).Where(h => h != 0).ToList();
            if (hs.Count > 0) ranges.Add((hs.Min(), hs.Max(), br.Name));
        }
        static ulong Hex(string s) => Convert.ToUInt64(s, 16);

        var rows = new List<object>();
        int blockLocal = 0, near = 0, far = 0;
        foreach (var a in view.AnchorAnomalies)
        {
            if (a.Kind != DimAnchorKind.AnchorOrphaned) continue;
            ulong h = Hex(a.Handle);
            string? blk = ranges.Where(r => r.Lo <= h && h <= r.Hi).Select(r => r.Name).FirstOrDefault();
            string cls;
            if (blk is not null) { cls = "block-local"; blockLocal++; }
            else
            {
                double d = NearestSceneDist(scene, a.X, a.Y);
                cls = d <= 25.0 ? "near-scene" : "far-from-scene";
                if (cls == "near-scene") near++; else far++;
            }
            rows.Add(new { a.Handle, a.AnchorWhich, a.X, a.Y, a.Layer, a.MeasuredCad, cls, blk });
        }
        Directory.CreateDirectory(Path.Combine(DimAuditGolden.RepoRoot(), "outputs", "tch-geom-scene", "t1-census"));
        string outPath = Path.Combine(DimAuditGolden.RepoRoot(), "outputs", "tch-geom-scene", "t1-census", "arch-s1.census.json");
        File.WriteAllText(outPath, JsonSerializer.Serialize(new
        {
            anchorTotal = view.AnchorTotal,
            classified = rows.Count,
            blockLocal, near, far,
            totalAnchorsSeen = view.AnchorAnomalies.Count,
            rows,
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"anchorTotal={view.AnchorTotal} seen={view.AnchorAnomalies.Count} blockLocal={blockLocal} near={near} far={far}");
    }

    private static double NearestSceneDist(NormalizedScene scene, double x, double y)
    {
        double best = double.PositiveInfinity;
        foreach (var e in scene.Entities)
        {
            if (x < e.Bbox.MinX - best || x > e.Bbox.MaxX + best || y < e.Bbox.MinY - best || y > e.Bbox.MaxY + best) continue;
            for (int i = 0; i + 1 < e.Points.Count; i++) best = Math.Min(best, SegDist(x, y, e.Points[i], e.Points[i + 1]));
            if (e.Points.Count == 1) { double dx = x - e.Points[0].X, dy = y - e.Points[0].Y; best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy)); }
            if (e.CurveSegments is { } segs)
                foreach (var s in segs)
                {
                    if (s is PolyCurveSeg.Line l) best = Math.Min(best, SegDist(x, y, l.A, l.B));
                    else if (s is PolyCurveSeg.Arc arc) best = Math.Min(best, ArcDist(x, y, arc.ProjectedArc));
                    else if (s is PolyCurveSeg.Shallow sh) best = Math.Min(best, SegDist(x, y, sh.A, sh.B));
                }
            if (e.ProjectedArc is { } pa) best = Math.Min(best, ArcDist(x, y, pa));
        }
        return best;
    }
    private static double SegDist(double x, double y, Vec2 a, Vec2 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 <= 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / l2, 0, 1);
        double qx = a.X + t * dx, qy = a.Y + t * dy;
        return Math.Sqrt((x - qx) * (x - qx) + (y - qy) * (y - qy));
    }
    private static double ArcDist(double x, double y, ProjectedArc a)
    {
        double best = double.PositiveInfinity;
        const int N = 64;
        for (int i = 0; i <= N; i++)
        {
            var p = a.Point(a.Start + Math.Abs(a.Sweep) * i / N);
            double dx = x - p.X, dy = y - p.Y;
            best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy));
        }
        return best;
    }
}
```

- [ ] **Step 2: 跑诊断并归档**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~TmpT1CensusTests" -v minimal --logger "console;verbosity=detailed"`
Expected: 输出 `anchorTotal=835 seen=200 ... blockLocal=<n> near=<n> far=<n>`（`seen` 为截断后 200 条；`blockLocal+near+far==seen`）。把结论（三类占比 + far-from-scene 样本 handle 列表 + 对 318D 这类锚点的人工核对结果）写入 `outputs/tch-geom-scene/t1-census/arch-s1.report.md`。

- [ ] **Step 3: 删临时测试**

```bash
rm tests/CadAgent.Data.Tests/DimAudit/TmpT1CensusTests.cs
```

- [ ] **Step 4: 提交（可选，仅当计划纳入归档文本时）**

```bash
# T1 产出在 outputs/（gitignored）→ 本任务不产生仓库改动，无需提交
```

---

### Task 2: T2a ACadSharp 捕获空间归属字段

**Files:**
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/TchRawPayloadCapture.cs`
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamReaders/DwgObjectReader.cs`（`captureTchPayload` 末尾 `TchCapture.Add` 处）
- Test: `tests/CadAgent.Data.Tests/Tarch/TchPayloadCaptureTests.cs`

**Interfaces:**
- Produces: `TchRawPayload(…, byte[]? ClassBytes = null, byte EntityMode = 0, ulong? OwnerBlockHandle = null)`。

- [ ] **Step 1: 写失败测试**

在 `TchPayloadCaptureTests.cs` 追加：

```csharp
[SkippableFact]
public void DwgReader_Captures_SpaceOwnership()
{
    var path = TarchSpecimens.ArchS1();
    Skip.If(path is null, "arch-s1 标本不在场");
    using var reader = new DwgReader(path);
    var doc = reader.Read();
    var blk = doc.BlockRecords.First(b => b.Name == "R54QA3H5");
    var inBlock = reader.TchPayloads.Items.Single(x => x.Handle == 0x1D4F);
    Assert.Equal(0, inBlock.EntityMode);
    Assert.Equal(blk.Handle, inBlock.OwnerBlockHandle);
    var model = reader.TchPayloads.Items.Single(x => x.Handle == 0x12);
    Assert.Equal(2, model.EntityMode);
    Assert.Null(model.OwnerBlockHandle);
}
```

- [ ] **Step 2: 跑测确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~DwgReader_Captures_SpaceOwnership" -v minimal`
Expected: 编译失败（`TchRawPayload` 无 `EntityMode`/`OwnerBlockHandle`）。

- [ ] **Step 3: 实现**

`TchRawPayloadCapture.cs` 的 record 改为：

```csharp
public sealed record TchRawPayload(
    ulong Handle, string DxfClassName, byte[] RawBytes, ulong? LayerHandle,
    byte[]? TextBytes = null, byte[]? HandleBytes = null, byte[]? ClassBytes = null,
    byte EntityMode = 0, ulong? OwnerBlockHandle = null);
```

`DwgObjectReader.cs` 的 `TchCapture.Add` 改为：

```csharp
this.TchCapture.Add(new TchRawPayload(
    this._currentHandle, c.DxfName, raw, entityTemplate.LayerHandle, textRaw, handleRaw, classRaw,
    entityTemplate.EntityMode, entityTemplate.OwnerHandle));
```

- [ ] **Step 4: 跑测确认通过**

Run: 同上 → Expected: PASS（1 通过）。
（若 `OwnerBlockHandle` 实测不是块记录句柄，按 `doc.BlockRecords` 中实际值调整断言并在提交说明披露。）

- [ ] **Step 5: 提交**

```bash
git add src/third-party/ACadSharp/ACadSharp/IO/TchRawPayloadCapture.cs src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamReaders/DwgObjectReader.cs tests/CadAgent.Data.Tests/Tarch/TchPayloadCaptureTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(tarch): 捕获 TCH 载荷空间归属（EntityMode/OwnerBlockHandle）"
```

---

### Task 3: T2b `TarchDecodedRecord.Space` + `DecodeFile` 归属映射

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TarchAssembler.cs`（`TarchDecodedRecord` 末尾加 `string? Space = null`）
- Modify: `src/CadAgent.Data/Tarch/TarchDecodeService.cs`（`DecodeFile` 建块名表 + `DecodeOne` 盖 Space）
- Test: `tests/CadAgent.Data.Tests/Tarch/TarchDecodeServiceTests.cs`

**Interfaces:**
- Consumes: `TchRawPayload.EntityMode/OwnerBlockHandle`（Task 2）。
- Produces: `TarchDecodedRecord.Space`（R-2 口径）；`DecodeFile` 新口径。

- [ ] **Step 1: 写失败测试**

在 `TarchDecodeServiceTests.cs` 追加（若已有同类 `SkippableFact` 可并列）：

```csharp
[SkippableFact]
public void DecodeFile_AssignsSpace_BlockVsModel()
{
    var path = TarchSpecimens.ArchS1();
    Skip.If(path is null, "arch-s1 标本不在场");
    var records = TarchDecodeService.DecodeFile(path!);
    var inBlock = records.Single(r => r.Handle == "1D4F");
    Assert.Equal("block:R54QA3H5", inBlock.Space);
    var model = records.Single(r => r.Handle == "12");
    Assert.Null(model.Space);
}
```

- [ ] **Step 2: 跑测确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~DecodeFile_AssignsSpace_BlockVsModel" -v minimal`
Expected: 编译失败（`TarchDecodedRecord` 无 `Space`）。

- [ ] **Step 3: 实现**

`TarchAssembler.cs` record 第 13 参后追加：`, string? Space = null`。

`TarchDecodeService.cs`：

```csharp
// DecodeFile 内（读 doc 之后）：
var blockNames = new Dictionary<ulong, string>();
foreach (var br in doc.BlockRecords)
    blockNames[br.Handle] = br.Name;

foreach (var payload in reader.TchPayloads.Items)
{
    string handle = payload.Handle.ToString("X");
    string? layer = payload.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var name) ? name : null;
    string? space = payload.EntityMode switch
    {
        2 => null,
        1 => "paper",
        _ => payload.OwnerBlockHandle is ulong oh && blockNames.TryGetValue(oh, out var bn)
            ? "block:" + bn
            : "block:" + (payload.OwnerBlockHandle?.ToString("X") ?? "?"),
    };
    records.Add(DecodeOne(payload, handle, layer, space));
}
```

`DecodeOne` 签名改 `internal static TarchDecodedRecord DecodeOne(TchRawPayload payload, string handle, string? layer, string? space = null)`，把 `try` 内外的返回统一为：

```csharp
// 末尾兜底：
TarchDecodedRecord 结果 = …;
return space is null ? 结果 : 结果 with { Space = space };
```

（`try` 成功返回与 `catch` 的 `FallbackWithDimensionRun(...)` 两条路径都要盖 `space`；已有 `OverlayDimension2` 返回的 `record` 也同样是 `with { Space = space }`。）

- [ ] **Step 4: 跑测确认通过**

Run: 同 Step 2 → Expected: PASS；再跑 `--filter "FullyQualifiedName~CadAgent.Data.Tests.Tarch"` 全绿（现有 55+ 测试不得回归）。

- [ ] **Step 5: 旧侧车兼容检查**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~TarchDecodeStore" -v minimal`
Expected: PASS（旧侧车缺 `space` 字段反序列化为 null）。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Core/Cad/Tarch/TarchAssembler.cs src/CadAgent.Data/Tarch/TarchDecodeService.cs tests/CadAgent.Data.Tests/Tarch/TarchDecodeServiceTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(tarch): 记录层 Space 归属（block:*/paper/null=模型空间）"
```

---

### Task 4: T2c dim-audit 排除块内 TCH_DIMENSION2 + golden 首轮重生成

**Files:**
- Modify: `src/CadAgent.Data/DimAudit/DimGeomAdapter.cs`（`AdaptTarch` 开头跳过 `rec.Space is not null` + warning）
- Test: `tests/CadAgent.Data.Tests/DimAudit/DimGeomAdapterTarchTests.cs`
- Regenerate: `tests/fixtures/dim-audit-golden/arch-s1.json`（块内 8 条排除后数值变化）
- Modify: `tests/CadAgent.Data.Tests/DimAudit/DimAuditGoldenTests.cs`（`ExpectedTarchDimension2` 同步实测）

**Interfaces:**
- Consumes: `rec.Space`（Task 3）。
- Produces: 审计排除口径 + `warnings` 字符串 `块内/非模型空间 TCH_DIMENSION2 已排除: {n} 条`。

- [ ] **Step 1: 写失败单测**

在 `DimGeomAdapterTarchTests.cs` 追加（沿用文件里已有的合成 record 构造方式，如无则用下方）：

```csharp
[Fact]
public void AdaptTarch_SkipsBlockScopedRecord_WithWarning()
{
    var run = new TchDimensionRunView(0, 0, 0, 0, null, null, new[] { 100.0 }, Array.Empty<string>(), null);
    var rec = new TarchDecodedRecord("AB", "TCH_DIMENSION2", TarchEntityKind.Dimension, "PUB_DIM", null,
        Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
        "stream", 10, Array.Empty<string>(), run, "block:B1");
    var (dims, warnings) = DimGeomAdapter.AdaptTarch(new[] { rec });
    Assert.Empty(dims);
    Assert.Contains(warnings, w => w.Contains("已排除") && w.Contains("1"));
}
```

- [ ] **Step 2: 确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~AdaptTarch_SkipsBlockScopedRecord" -v minimal`
Expected: FAIL（当前仍产出 1 条 dim）。

- [ ] **Step 3: 实现**

`DimGeomAdapter.AdaptTarch` 内：

```csharp
int skippedNonModel = 0;
foreach (var rec in records)
{
    if (!string.Equals(rec.DxfClass, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase)) continue;
    if (rec.Space is not null) { skippedNonModel++; continue; }
    …
}
if (skippedNonModel > 0)
    warnings.Add($"块内/非模型空间 TCH_DIMENSION2 已排除: {skippedNonModel} 条");
```

- [ ] **Step 4: 跑单测**

Run: 同上 → Expected: PASS；再跑 `--filter "FullyQualifiedName~DimGeomAdapter|FullyQualifiedName~DimAuditGolden"`；`ArchS1_E2E_Vs_Golden` 预期先 FAIL（golden 数值变化）——下一步重生成。

- [ ] **Step 5: golden 重生成（临时生成器，用完删）**

创建 `tests/CadAgent.Data.Tests/DimAudit/TmpDimAuditGoldenGen.cs`（临时，用完删除）：

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Data;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tarch;
using CadAgent.Data.Tests.Tarch;

namespace CadAgent.Data.Tests.DimAudit;

public class TmpDimAuditGoldenGen
{
    private static readonly JsonSerializerOptions OutOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [Fact]
    public void Generate()
    {
        string dir = Path.Combine(DimAuditGolden.RepoRoot(), "tests", "fixtures", "dim-audit-golden");
        var specimens = new (string Name, Func<string?> Locate)[]
        {
            ("arch-s1", TarchSpecimens.ArchS1), ("arch-s2", TarchSpecimens.ArchS2),
            ("arch-s3", TarchSpecimens.ArchS3), ("elec-tdbe-01", TarchSpecimens.ElecTdbe01),
            ("elec-tdbe-02", TarchSpecimens.ElecTdbe02),
        };
        foreach (var (name, locate) in specimens)
        {
            string? sp = locate();
            if (sp is null) { Console.WriteLine($"[GEN] {name}: missing"); continue; }
            string tmp = Directory.CreateTempSubdirectory("dimaudit-gen").FullName;
            string copy = Path.Combine(tmp, name + ".dwg");
            File.Copy(sp, copy);
            var exploded = DrawingSession.Load(copy);
            var tarch = TarchDecodeService.DecodeFile(copy);
            var view = DimAuditService.Run(exploded, tarch, ArchRuleSet.Empty, null, "ok", false, Array.Empty<string>());
            Console.WriteLine($"[GEN] {name}: dim={view.DimensionCount} src=({view.DimensionSources.Ordinary},{view.DimensionSources.TarchDimension2},{view.DimensionSources.Deduped}) anchor={view.AnchorTotal} chain={view.ChainTotal} warn={view.Warnings.Count}");
            var golden = new
            {
                name,
                explode = DimAuditGolden.IdentityOverrideExplode,
                dimensionCount = view.DimensionCount,
                dimensionSources = DimAuditGolden.Project(view.DimensionSources),
                anchorTotal = view.AnchorTotal,
                anchorTruncated = view.AnchorTruncated,
                chainTotal = view.ChainTotal,
                chainTruncated = view.ChainTruncated,
                anchorSamples = DimAuditGolden.ProjectAnchors(view.AnchorAnomalies, 3),
                chainSamples = DimAuditGolden.ProjectChains(view.ChainAnomalies, 3),
            };
            File.WriteAllText(Path.Combine(dir, name + ".json"),
                JsonSerializer.Serialize(golden, OutOpts).Replace("\r\n", "\n"));
        }
    }
}
```

跑：

```bash
dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~TmpDimAuditGoldenGen" -v minimal
rm tests/CadAgent.Data.Tests/DimAudit/TmpDimAuditGoldenGen.cs
```

（T4 注入接线后生成器链上再加 `TchGeomService.DecodeFile(copy)` 传 `Run(..., tchGeometry)`。后续任务引用「Task 4 Step 5 生成器」即指本文件按其时点链版本重建。）

把生成器打印的 `[GEN] arch-s1` 的 `tarchDimension2` 值（块内 8 条排除后）填入 `DimAuditGoldenTests.ExpectedTarchDimension2["arch-s1"]`（其余 4 标本若变了也按实测同步；不变则不动）。

- [ ] **Step 6: 跑 golden 测试确认通过 + 提交**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~DimAuditGolden" -v minimal` → PASS（6/6）。

```bash
git add src/CadAgent.Data/DimAudit/DimGeomAdapter.cs tests/CadAgent.Data.Tests/DimAudit/DimGeomAdapterTarchTests.cs tests/CadAgent.Data.Tests/DimAudit/DimAuditGoldenTests.cs tests/fixtures/dim-audit-golden/
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(dimaudit): 排除块内 TCH_DIMENSION2（计数+warning）+ golden 重生成"
```

---

### Task 5: T3 `SceneBuilder` INSERT 块展开

**Files:**
- Modify: `src/CadAgent.Data/DimAudit/SceneBuilder.cs`
- Test: `tests/CadAgent.Data.Tests/DimAudit/SceneBuilderTests.cs`

**Interfaces:**
- Consumes: `Affine.InsertAffine/Compose/Apply`（Core）。
- Produces: `SceneBuilder.Build` 展开 INSERT；块内实体 `HandleHex="{insertHandle}:{i}"`（嵌套 `:` 连接）。

- [ ] **Step 1: 写失败测试**（在 `SceneBuilderTests.cs` 追加）

```csharp
[Fact]
public void Build_InsertBlock_TranslatesRotatesScalesGeometry()
{
    var (scene, _) = Build(doc =>
    {
        var br = new BlockRecord("B1");
        doc.BlockRecords.Add(br);
        br.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        doc.Entities.Add(new Insert(br) { InsertPoint = new XYZ(100, 200, 0), Rotation = Math.PI / 2, XScale = 2, YScale = 2 });
    });
    var line = Assert.Single(scene.Entities, e => e.EType == "LINE");
    Assert.Equal(new Vec2(100, 200), line.Points[0]);
    Assert.Equal(100, line.Points[1].X, 9);
    Assert.Equal(220, line.Points[1].Y, 9);
    Assert.Contains(":", line.HandleHex);
}

[Fact]
public void Build_InsertBlock_NonUniformScale_TurnsCircleToEllipseBasis()
{
    var (scene, _) = Build(doc =>
    {
        var br = new BlockRecord("B2");
        doc.BlockRecords.Add(br);
        br.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 10 });
        doc.Entities.Add(new Insert(br) { InsertPoint = new XYZ(50, 60, 0), XScale = 2, YScale = 1 });
    });
    var c = Assert.Single(scene.Entities, e => e.EType == "CIRCLE");
    var pa = c.ProjectedArc!.Value;
    Assert.Equal(50, pa.Center.X, 9);
    Assert.Equal(20, pa.U.X, 9);
    Assert.Equal(10, pa.V.Y, 9);
}

[Fact]
public void Build_InsertBlock_CycleGuard_DoesNotHang()
{
    var (scene, _) = Build(doc =>
    {
        var br = new BlockRecord("BC");
        doc.BlockRecords.Add(br);
        br.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        br.Entities.Add(new Insert(br) { InsertPoint = new XYZ(1, 0, 0) }); // 自指
        doc.Entities.Add(new Insert(br) { InsertPoint = new XYZ(0, 0, 0) });
    });
    Assert.Contains(scene.Entities, e => e.EType == "LINE");
}
```

- [ ] **Step 2: 确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~Build_InsertBlock" -v minimal`
Expected: FAIL（场景无 LINE/CIRCLE：INSERT 被当 Annotation 跳过）。

- [ ] **Step 3: 实现**

`SceneBuilder.Build` 把 `foreach (Entity e in exploded.Doc.Entities)` 改为：

```csharp
foreach (Entity top in exploded.Doc.Entities)
{
    foreach (var (e, handlePath, t) in Expand(top, top.Handle.ToString("X"), Affine.Identity, 0,
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
    {
        var (kind, geo) = Map(e);
        if (kind == MapKind.Annotation) continue;
        if (kind == MapKind.UnsupportedGeometry)
        {
            string typeName = e.GetType().Name.ToUpperInvariant();
            skippedGeometry[typeName] = skippedGeometry.TryGetValue(typeName, out int n) ? n + 1 : 1;
            continue;
        }
        geo = t == Affine.Identity ? geo : Transform(geo!, t);
        Aabb? bbox = ComputeBbox(geo!);
        if (bbox is null) continue;
        if (!IsFinite(geo!, bbox.Value)) { nonFiniteCount++; continue; }
        entities.Add(new SceneEntity
        {
            HandleHex = handlePath,
            EType = geo!.EType,
            Layer = ResolveLayer(e, rules),
            Space = ModelSpace,
            Bbox = bbox.Value,
            Points = geo.Points,
            Closed = geo.Closed,
            CurveSegments = geo.CurveSegments,
            ProjectedArc = geo.ProjectedArc,
            NonplotInSource = !(e.Layer?.PlotFlag ?? true),
            OccludedByWipeout = false,
        });
    }
}
```

辅助（`SceneBuilder` 内新增）：

```csharp
private const int MaxBlockDepth = 32;

private static IEnumerable<(Entity Entity, string HandlePath, Affine T)> Expand(
    Entity e, string path, Affine t, int depth, HashSet<string> stack)
{
    yield return (e, path, t);
    if (e is Insert ins && ins.Block is { } br && depth < MaxBlockDepth && stack.Add(br.Name))
    {
        Affine childT = t.Compose(Affine.InsertAffine(ins));
        int i = 0;
        foreach (Entity child in br.Entities)
        {
            foreach (var w in Expand(child, path + ":" + i, childT, depth + 1, stack))
                yield return w;
            i++;
        }
        stack.Remove(br.Name);
    }
}

private static RawGeometry Transform(RawGeometry geo, Affine t)
{
    List<PolyCurveSeg>? segs = null;
    if (geo.CurveSegments is { } cs)
    {
        segs = new List<PolyCurveSeg>(cs.Count);
        foreach (PolyCurveSeg s in cs)
        {
            switch (s)
            {
                case PolyCurveSeg.Line l:
                    segs.Add(new PolyCurveSeg.Line(Tp(t, l.A), Tp(t, l.B))); break;
                case PolyCurveSeg.Arc a:
                    segs.Add(new PolyCurveSeg.Arc(TransformArc(a.ProjectedArc, t))); break;
                case PolyCurveSeg.Shallow sh:
                    segs.Add(new PolyCurveSeg.Shallow(TransformArc(sh.Arc, t), Tp(t, sh.A), Tp(t, sh.B))); break;
            }
        }
    }
    return geo with
    {
        Points = geo.Points.Select(p => Tp(t, p)).ToArray(),
        CurveSegments = segs,
        ProjectedArc = geo.ProjectedArc is { } pa ? TransformArc(pa, t) : null,
    };
}

private static Vec2 Tp(Affine t, Vec2 p)
{
    var (x, y) = t.Apply(p.X, p.Y);
    return new Vec2(x, y);
}

private static ProjectedArc TransformArc(ProjectedArc a, Affine t)
{
    var (cx, cy) = t.Apply(a.Center.X, a.Center.Y);
    var u = new Vec2(t.A * a.U.X + t.B * a.U.Y, t.C * a.U.X + t.D * a.U.Y);
    var v = new Vec2(t.A * a.V.X + t.B * a.V.Y, t.C * a.V.X + t.D * a.V.Y);
    return new ProjectedArc(new Vec2(cx, cy), u, v, a.Start, a.Sweep);
}
```

（`using CadAgent.Core.Cad;` 需加到 `SceneBuilder.cs`；`PolyCurveSeg` 的 `Shallow` 构造签名以 Core 现有定义为准。）

- [ ] **Step 4: 跑测 + 回归**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~SceneBuilderTests" -v minimal` → 全绿。
再跑 `--filter "FullyQualifiedName~DimAudit"`：golden 可能因块展开变化 → FAIL；用 Task 4 Step 5 的临时生成器重生成 golden、同步 `ExpectedTarchDimension2` 与样本，再跑 DimAudit 全绿，并删除临时生成器。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/DimAudit/SceneBuilder.cs tests/CadAgent.Data.Tests/DimAudit/SceneBuilderTests.cs tests/CadAgent.Data.Tests/DimAudit/DimAuditGoldenTests.cs tests/fixtures/dim-audit-golden/
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(dimaudit): SceneBuilder 展开 INSERT 块几何（仿射/嵌套/环守卫）"
```

---

### Task 6: T4-0 TCH 几何注入管道（骨架，不依赖 RE）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchGeomRecord.cs`
- Modify: `src/CadAgent.Data/DimAudit/SceneBuilder.cs`（`Build` 增可选 `tchGeometry` 参数 + 注入）
- Modify: `src/CadAgent.Data/DimAudit/DimAuditService.cs`（`Run` 增可选 `tchGeometry` 参数并传入）
- Test: `tests/CadAgent.Data.Tests/DimAudit/SceneBuilderTests.cs`

**Interfaces:**
- Produces: `TchGeomPolyline(IReadOnlyList<(double X, double Y)> Points, bool Closed)`；`TchGeomRecord(string Handle, string DxfClass, string? Layer, string? Space, IReadOnlyList<TchGeomPolyline> Polylines)`；`SceneBuilder.Build(exploded, rules, IReadOnlyList<TchGeomRecord>? tchGeometry = null)`；`DimAuditService.Run(…, IReadOnlyList<TchGeomRecord>? tchGeometry = null)`。

- [ ] **Step 1: 写失败测试**

在 `SceneBuilderTests.cs` 追加：

```csharp
[Fact]
public void Build_TchGeometry_InjectedAsSceneEntities_BlockScopedSkipped()
{
    var (scene, warnings) = Build(
        doc => doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) }),
        tchGeometry: new[]
        {
            new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (100.0, 0.0), (100.0, 50.0) }, false) }),
            new TchGeomRecord("B2", "TCH_WALL", "WALL", "block:B1",
                new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
        });
    var wall = Assert.Single(scene.Entities, e => e.EType == "TCH_WALL");
    Assert.Equal("WALL", wall.Layer);
    Assert.StartsWith("tch:", wall.HandleHex);
    Assert.Equal(3, wall.Points.Count);
    AssertAabbNear(new Aabb(0, 0, 100, 50), wall.Bbox);
    Assert.Contains(warnings, w => w.Contains("TCH 几何注入") && w.Contains("1"));
}
```

（`Build` 测试助手加可选参数：`Action<CadDocument> populate, ArchRuleSet? rules = null, IReadOnlyList<TchGeomRecord>? tchGeometry = null`，透传给 `SceneBuilder.Build(session, rules, tchGeometry)`；文件头加 `using CadAgent.Core.Cad.Tarch;`。）

- [ ] **Step 2: 确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~Build_TchGeometry" -v minimal`
Expected: 编译失败（`TchGeomRecord`/新参数不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Core/Cad/Tarch/TchGeomRecord.cs`：

```csharp
namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH 实体几何折线（世界坐标、已由解码器解出；闭合标记）。</summary>
public sealed record TchGeomPolyline(IReadOnlyList<(double X, double Y)> Points, bool Closed);

/// <summary>TCH 实体几何记录（按类解码产物；Space=null 模型空间，非 null 不注入模型场景）。</summary>
public sealed record TchGeomRecord(
    string Handle,
    string DxfClass,
    string? Layer,
    string? Space,
    IReadOnlyList<TchGeomPolyline> Polylines);
```

`SceneBuilder.Build` 签名与注入（在既有循环之后、warnings 之前）：

```csharp
public static (NormalizedScene Scene, IReadOnlyList<string> Warnings) Build(
    DrawingSession exploded, ArchRuleSet rules, IReadOnlyList<TchGeomRecord>? tchGeometry = null)
{
    …
    int tchInjected = 0;
    if (tchGeometry is { Count: > 0 })
    {
        foreach (TchGeomRecord rec in tchGeometry)
        {
            if (rec.Space is not null) continue; // 非模型空间不注入
            int pi = 0;
            foreach (TchGeomPolyline poly in rec.Polylines)
            {
                if (poly.Points.Count < 2) continue;
                var pts = poly.Points.Select(p => new Vec2(p.X, p.Y)).ToArray();
                var geo = new RawGeometry(rec.DxfClass, pts, poly.Closed, null, null);
                Aabb? bbox = ComputeBbox(geo);
                if (bbox is null || !IsFinite(geo, bbox.Value)) continue;
                entities.Add(new SceneEntity
                {
                    HandleHex = $"tch:{rec.Handle}:{pi++}",
                    EType = rec.DxfClass,
                    Layer = rec.Layer ?? "0",
                    Space = ModelSpace,
                    Bbox = bbox.Value,
                    Points = geo.Points,
                    Closed = geo.Closed,
                    CurveSegments = null,
                    ProjectedArc = null,
                    NonplotInSource = false,
                    OccludedByWipeout = false,
                });
                tchInjected++;
            }
        }
        if (tchInjected > 0) warnings.Add($"TCH 几何注入: {tchInjected} 条");
    }
    …
}
```

`DimAuditService.Run` 末尾追加可选参数 `IReadOnlyList<TchGeomRecord>? tchGeometry = null`（放已有参数之后，带默认值），并把 `SceneBuilder.Build(exploded, rules)` 改为 `SceneBuilder.Build(exploded, rules, tchGeometry)`；`using CadAgent.Core.Cad.Tarch;` 已有。

- [ ] **Step 4: 跑测**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~SceneBuilderTests" -v minimal` → PASS；再跑 `--filter "FullyQualifiedName~DimAudit"` → 全绿（默认 null 不改旧行为）。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Cad/Tarch/TchGeomRecord.cs src/CadAgent.Data/DimAudit/SceneBuilder.cs src/CadAgent.Data/DimAudit/DimAuditService.cs tests/CadAgent.Data.Tests/DimAudit/SceneBuilderTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(dimaudit): TCH 几何注入管道（TchGeomRecord → SceneEntity）+ 合成测试"
```

---

### Task 7: T4-1 `TCH_WALL` 原生几何解码 + 注入（MVP 类）

**Files:**
- Create: `outputs/tch-geom-scene/13-wall-geometry.md`（RE 取证归档，gitignored）
- Create: `src/CadAgent.Core/Cad/Tarch/TchWallGeomDecoder.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchWallGeomDecoderTests.cs`
- Create: `src/CadAgent.Data/Tarch/TchGeomService.cs`（`DecodeFile(string dwgPath)` → `IReadOnlyList<TchGeomRecord>`）
- Test: `tests/CadAgent.Data.Tests/Tarch/TchGeomServiceTests.cs`
- Modify（接线）: `src/CadAgent.Cli/CommandRouter.ArchInfo.cs`（dimaudit 调用 `TchGeomService.DecodeFile(workCopy)` 传 `DimAuditService.Run(..., tchGeometry)`）
- Modify（golden 生成链）: `tests/CadAgent.Data.Tests/DimAudit/DimAuditGolden.cs` 或 `DimAuditGoldenTests` 的生成链（加入 `TchGeomService.DecodeFile`）

**Interfaces:**
- Consumes: `TchRawPayload.ClassBytes/TextBytes/EntityMode/OwnerBlockHandle`、`TchEncDim2Decoder`/`TchDim2V5Decoder` 的位读与解密工具、`TchGeomRecord`（Task 6）。
- Produces: `TchWallGeomDecoder.Decode(string handle, string? layer, string? space, byte[] classBytes, byte[]? textBytes)` → `TchGeomRecord?`；`TchGeomService.DecodeFile(string dwgPath)` → `IReadOnlyList<TchGeomRecord>`。

- [ ] **Step 1: RE 取证（输出归档）**

用 Ghidra/REA 反编译 `TDbWall`（V10 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx` 与 V5 `C:\Tangent\TElecT20V5\sys22x64\tch_kernal.arx`）的 `dwgInFields` 及几何字段读取函数（基线/厚度/端头/门窗洞口等），把字段序列、位读类型、加密路（`TDReadItem` 串）或明文、V8/V10/V5 差异写入 `outputs/tch-geom-scene/13-wall-geometry.md`，并记录证据 ID 与样本实测（arch-s1 305 条 `TCH_WALL` 至少 3 条的解码值）。

- [ ] **Step 2: 写 Core 解码器（先写失败测试）**

`TchWallGeomDecoderTests.cs`：

```csharp
public class TchWallGeomDecoderTests
{
    // 真实标本测试（SkippableFact）：arch-s1 的 TCH_WALL 解出率
    [SkippableFact]
    public void RealSpecimen_ArchS1_WallDecodeRate()
    {
        var path = CadAgent.Data.Tests.Tarch.TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 不在场");
        var geoms = CadAgent.Data.Tarch.TchGeomService.DecodeFile(path!);
        var walls = geoms.Where(g => g.DxfClass == "TCH_WALL").ToList();
        Assert.True(walls.Count >= 305, $"TCH_WALL 解出 {walls.Count} < 预期 305"); // 实测下限，按 Step 1 结果钉
        Assert.All(walls, w => Assert.NotEmpty(w.Polylines));
    }
}
```

- [ ] **Step 3: 实现解码器（按 Step 1 字段规格）**

`TchWallGeomDecoder.Decode(...)` 返回 `TchGeomRecord?`（解不出返回 null，不抛）；几何形态为折线（按 Step 1 的墙基线/轮廓字段组装）。`TchGeomService.DecodeFile(dwgPath)`：

```csharp
public static IReadOnlyList<TchGeomRecord> DecodeFile(string dwgPath)
{
    if (!string.Equals(Path.GetExtension(dwgPath), ".dwg", StringComparison.OrdinalIgnoreCase))
        return Array.Empty<TchGeomRecord>();
    using var reader = new DwgReader(dwgPath);
    var doc = reader.Read();
    var blockNames = doc.BlockRecords.ToDictionary(b => b.Handle, b => b.Name);
    var layerNames = doc.Layers.ToDictionary(l => l.Handle, l => l.Name);
    var outList = new List<TchGeomRecord>();
    foreach (var p in reader.TchPayloads.Items)
    {
        if (!string.Equals(p.DxfClassName, "TCH_WALL", StringComparison.OrdinalIgnoreCase)) continue;
        string? layer = p.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var ln) ? ln : null;
        string? space = p.EntityMode switch
        {
            2 => null,
            1 => "paper",
            _ => p.OwnerBlockHandle is ulong oh && blockNames.TryGetValue(oh, out var bn) ? "block:" + bn : "block:?",
        };
        var rec = TchWallGeomDecoder.Decode(p.Handle.ToString("X"), layer, space, p.ClassBytes ?? Array.Empty<byte>(), p.TextBytes);
        if (rec is not null) outList.Add(rec);
    }
    return outList;
}
```

- [ ] **Step 4: 跑 Core + Data 解码测试**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -c Release --filter "FullyQualifiedName~TchWallGeomDecoder" -v minimal`
Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~TchGeomServiceTests" -v minimal`
Expected: PASS（解出率按 Step 1 实测钉；若 <305 如实改断言为实测值并在提交说明披露解出率）。

- [ ] **Step 5: 接 CLI + golden 生成链 + 实测对比**

- `CommandRouter.ArchInfo.cs` 的 `ArchInfoDimAudit`：`var tchGeom = TchGeomService.DecodeFile(workCopy);`，`DimAuditService.Run(exploded, tarchRecords, rules, bbox, status, tarchDecodeUnavailable, warnings, tchGeom)`。
- golden 生成器（T5 模板同链）也加 `TchGeomService.DecodeFile(copy)` 传入 `Run`。
- 跑一次实测并记录 before/after：`anchorTotal / chainTotal`（写入提交说明与 `outputs/tch-geom-scene/t4-wall-report.md`）。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Core/Cad/Tarch/TchWallGeomDecoder.cs src/CadAgent.Data/Tarch/TchGeomService.cs src/CadAgent.Cli/CommandRouter.ArchInfo.cs tests/CadAgent.Core.Tests/Tarch/TchWallGeomDecoderTests.cs tests/CadAgent.Data.Tests/Tarch/TchGeomServiceTests.cs tests/CadAgent.Data.Tests/DimAudit/DimAuditGoldenTests.cs tests/fixtures/dim-audit-golden/
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(tarch): TCH_WALL 原生几何解码并入 dim-audit 场景"
```

---

### Task 8: T4-2 其余类逐类门禁（TCH_COLUMN / TCH_CURTAIN_WALL / TCH_OPENING / TCH_AXIS_LABEL）

**Files:**
- Create（逐类）: `src/CadAgent.Core/Cad/Tarch/Tch<Class>GeomDecoder.cs`（如 `TchColumnGeomDecoder`）
- Modify: `src/CadAgent.Data/Tarch/TchGeomService.cs`（按类分发到对应解码器）
- Test: `tests/CadAgent.Core.Tests/Tarch/Tch<Class>GeomDecoderTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchGeomServiceTests.cs`
- Output: `outputs/tch-geom-scene/<class>-geometry.md`（RE 取证归档）

**Interfaces:**
- 复用 Task 7 的 `TchGeomService` 管道：每类按 `DxfClassName` 分派，解不出返回 null。

- [ ] **Step 1（每类循环：COLUMN → CURTAIN_WALL → OPENING → AXIS_LABEL）: RE 取证**

按 Task 7 Step 1 同法反编译对应 `dwgInFields`（V10/V5），归档字段规格；若该类载荷结构含多层引用（如门窗引墙、幕墙引网格）而无法在合理成本内稳定解出：**停损**——在 `outputs/tch-geom-scene/` 写停损说明（原因、已试路径），该类不实现、不注入。

- [ ] **Step 2: 写合成 + 真实标本测试**

每类测试断言最少包含：合成 payload 走 `Decode` 返回非空 `TchGeomRecord`（折线非空）；真实标本 `TchGeomService.DecodeFile(ArchS1)` 中该类解出数 ≥ 实测值（如 `TCH_COLUMN` 46、`TCH_CURTAIN_WALL` 57、`TCH_OPENING` 63、`TCH_AXIS_LABEL` 20）。

```csharp
[SkippableFact]
public void RealSpecimen_ArchS1_ClassDecodeRate()
{
    var path = TarchSpecimens.ArchS1();
    Skip.If(path is null, "arch-s1 不在场");
    var geoms = TchGeomService.DecodeFile(path!);
    Assert.True(geoms.Count(g => g.DxfClass == "TCH_COLUMN") >= 46);
}
```

- [ ] **Step 3: 实现 + 接管道 + 跑测**

`TchGeomService.DecodeFile` 对每类 `DxfClassName` switch 分发；跑 Core/Data TCH 相关测试全绿。

- [ ] **Step 4: 实测对比 + golden 重生成 + 提交**

每类落地后跑一次 dim-audit 实测记录 `anchorTotal/chainTotal`（before/after，归档 outputs），用 Task 4 Step 5 生成器重生成 golden 并同步 `ExpectedTarchDimension2`；提交：

```bash
git add <该类解码器> src/CadAgent.Data/Tarch/TchGeomService.cs <测试> tests/fixtures/dim-audit-golden/ tests/CadAgent.Data.Tests/DimAudit/DimAuditGoldenTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(tarch): TCH_COLUMN/CURTAIN_WALL/OPENING/AXIS_LABEL 几何解码（逐类门禁）"
```

（每类一个提交更佳：`feat(tarch): TCH_COLUMN 几何解码` 等。）

---

### Task 9: T5 坐标帧/锚点语义核对 + golden 终态 + 收口

**Files:**
- Modify（按 Task 1 结论）: `src/CadAgent.Core/Cad/Tarch/TchEncDim2Decoder.cs` / `TchDim2V5Decoder.cs` / `TarchDecodeService.cs` / `DimGeomAdapter.cs`
- Modify: `docs/superpowers/specs/2026-12-25-tch-geometry-in-scene-design.md`（closure 实测表）
- Regenerate: `tests/fixtures/dim-audit-golden/*.json`（全 5 标本终态）
- Modify: `tests/CadAgent.Data.Tests/DimAudit/DimAuditGoldenTests.cs`（`ExpectedTarchDimension2` 终态）

**Interfaces:**
- Consumes: T1 归因清单（`outputs/tch-geom-scene/t1-census/`）；T2/T3/T4 全部改动。

- [ ] **Step 1: 依 T1 结论处理 frame-mismatch**

对 `outputs/tch-geom-scene/t1-census/arch-s1.report.md` 里的 `far-from-scene` 样本（至少 318D）逐条核对：是解码帧错（修解码器映射 + 加单测断言该 handle 新坐标）还是锚点语义（origin 是尺寸线起点而非测量点等：在 `DimGeomAdapter.AdaptTarch` 按披露口径调整并在 spec §2.5 记录）。不允许为降数字而放宽校验。

- [ ] **Step 2: 最终 golden 重生成**

用 Task 4 Step 5 的临时生成器重跑 5 标本（含 `TchGeomService.DecodeFile` 注入），删除临时生成器；`ExpectedTarchDimension2` 与样本按实测同步；跑：

```bash
dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release --filter "FullyQualifiedName~DimAuditGolden" -v minimal
```

Expected: 全绿（6/6 或按新增测试数）。

- [ ] **Step 3: 全量回归**

```bash
dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -c Release --filter "FullyQualifiedName~CadAgent.Core.Tests.Tarch" -v minimal
dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -c Release -v minimal   # 全量（>5 分钟，后台跑）
dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj -c Release --filter "FullyQualifiedName~DimAudit|FullyQualifiedName~ArchInfo" -v minimal
```

Expected: 全绿、0 失败 0 跳过（语料在场）。

- [ ] **Step 4: spec closure 回填**

在 `docs/superpowers/specs/2026-12-25-tch-geometry-in-scene-design.md` 末尾追加「## 7. closure 实测表」：每标本 identity / 真炸开件 / identity+TCH 注入 三口径 `anchorTotal/chainTotal/warnings`、块内排除数、各类 TCH 几何注入数、解出率；并更新状态行为「已收口」。

- [ ] **Step 5: 提交**

```bash
# 按实际改动文件显式暂存（不要把 outputs/ 残留或临时文件带进去）
git add docs/superpowers/specs/2026-12-25-tch-geometry-in-scene-design.md <T5 涉及的 src/tests 文件> tests/fixtures/dim-audit-golden/ tests/CadAgent.Data.Tests/DimAudit/DimAuditGoldenTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(tch-geom): T5 帧/语义修正 + golden 终态 + spec closure"
```

（合并前另按纪律派 C# 测试 ISTQB 审查、拿合并指令。）
