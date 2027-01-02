# 能力缺口整改 第一批（G6-1 ① 出图版拆分 + G1-2 锚点符号渲染）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 按 v2 spec §4 第一批落地两项：① 增加「按图框批量导出 PNG 单页」的出图版拆分（G6-1 ①）；② 让 1 点锚点类（`TCH_PIPEFITTING/PIPEVALVE/FLANGE/EQUIPMENT/BLOCK_INSERT`）在 View 渲染为定位标记（G1-2）。

**Architecture:** G6-1① 拆为三层：Core 纯函数 `SheetExportPlanner`（幅面→文件名/像素尺寸，可单测）→ View headless `SheetExportMode`（复用 `RenderSnapshotProvider.RenderPng` 逐幅面落 PNG）→ CLI `sheet export`（复制 `RunVisionGraphic` 的 View 子进程 relay 模式）。G1-2 在 `TchRenderItems` 内对 1 点折线记录追加两条斜线（× 定位标记），不改解码器/侧车。

**Tech Stack:** .NET 8 / C#、xUnit、Avalonia.Headless（`RenderSnapshotProvider`）、System.Text.Json。

**Spec:** `docs/superpowers/specs/2027-01-03-capability-gap-remediation-design-v2.md`（§3.1 G6-1 / G1-2；§4 第一批）

## Global Constraints

- 不引入新依赖（不新增 NuGet；PDF 打包不在本批）。
- 不改 `TchOverlay`/侧车字段、不改解码器、不改 `BlockFingerprint` 既有哈希。
- `tch:` 前缀图元一律 `Locked: true`；不伪造未重建的块几何（G1-2 只画定位标记并在 spec 披露）。
- 提交身份用环境变量 `Fake-msn`；push/PR/合并需用户逐次授权；`outputs/` 与标本不入库；`.cs/.md` 统一 LF；`git diff --check` 通过。
- 每任务：先写失败测试 → 最小实现 → 定向测试绿 → 提交；控制器随后跑受影响测试类与全量门禁。

---

### Task 1: Core `SheetExportPlanner`（幅面→导出目标纯函数）

**Files:**
- Create: `src/CadAgent.Core/SheetExportPlanner.cs`
- Test: `tests/CadAgent.Core.Tests/SheetExportPlannerTests.cs`

**Interfaces:**
- Consumes: `CadAgent.Core.SheetRecord`（`SheetId`、`Name`、`Number`、`FrameBounds`）
- Produces: `SheetExportTarget(string SheetId, string FileName, double MinX, double MinY, double MaxX, double MaxY, int WidthPx, int HeightPx)`；`SheetExportPlanner.Plan(IReadOnlyList<SheetRecord>?, int widthPx)`、`DefaultWidthPx = 2400`、`MaxWidthPx = 8000`

- [ ] **Step 1: 写失败测试**

```csharp
using CadAgent.Core;
using Xunit;

namespace CadAgent.Core.Tests;

public class SheetExportPlannerTests
{
    private static SheetRecord Sheet(string id, string name, string? number, double w, double h) =>
        new(id, name, number, null, null, null, (0, 0, w, h), null, new Dictionary<string, string>());

    [Fact]
    public void Plan_ScalesHeightByAspectRatio()
    {
        var t = Assert.Single(SheetExportPlanner.Plan(new[] { Sheet("S1", "图框1", "建施-01", 400, 300) }, 2400));
        Assert.Equal(2400, t.WidthPx);
        Assert.Equal(1800, t.HeightPx);
        Assert.Equal("建施-01.png", t.FileName);
    }

    [Fact]
    public void Plan_ZeroOrNonFiniteBounds_AreSkipped()
    {
        var sheets = new[]
        {
            Sheet("S1", "退化", null, 0, 100),
            Sheet("S2", "正常", null, 100, 100),
        };
        var t = Assert.Single(SheetExportPlanner.Plan(sheets, 500));
        Assert.Equal("S2", t.SheetId);
    }

    [Fact]
    public void Plan_SanitizesFileName_FallsBackToName_ThenSheetId_DedupesSuffix()
    {
        var sheets = new[]
        {
            Sheet("S1", "图签:试/验", "图/号", 10, 10),
            Sheet("S2", "同图号", "图_号", 10, 10),
            Sheet("S3", "   ", null, 10, 10),
        };
        IReadOnlyList<SheetExportTarget> r = SheetExportPlanner.Plan(sheets, 100);
        Assert.Equal("图_号.png", r[0].FileName);
        Assert.Equal("图_号-2.png", r[1].FileName);
        Assert.Equal("S3.png", r[2].FileName);
    }

    [Fact]
    public void Plan_NullOrEmpty_IsEmpty_AndNonPositiveWidthThrows()
    {
        Assert.Empty(SheetExportPlanner.Plan(null, 100));
        Assert.Empty(SheetExportPlanner.Plan(Array.Empty<SheetRecord>(), 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => SheetExportPlanner.Plan(null, 0));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**：`dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~SheetExportPlannerTests"` → 预期编译失败（类型不存在）。

- [ ] **Step 3: 最小实现**

`src/CadAgent.Core/SheetExportPlanner.cs`：
```csharp
using System.Text;

namespace CadAgent.Core;

/// <summary>单幅面出图目标：像素尺寸按幅面外接矩形等比放大（宽固定，高四舍五入去远离零）。</summary>
public sealed record SheetExportTarget(
    string SheetId, string FileName, double MinX, double MinY, double MaxX, double MaxY, int WidthPx, int HeightPx);

/// <summary>出图版拆分规划（纯函数）：Fig边框幅面 → 导出文件名/像素尺寸；退化幅面跳过；重名去重。</summary>
public static class SheetExportPlanner
{
    public const int DefaultWidthPx = 2400;
    public const int MaxWidthPx = 8000;

    public static IReadOnlyList<SheetExportTarget> Plan(IReadOnlyList<SheetRecord>? sheets, int widthPx)
    {
        if (widthPx < 1) throw new ArgumentOutOfRangeException(nameof(widthPx));
        var result = new List<SheetExportTarget>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SheetRecord sheet in sheets ?? Array.Empty<SheetRecord>())
        {
            var (minX, minY, maxX, maxY) = sheet.FrameBounds;
            double w = maxX - minX, h = maxY - minY;
            if (!(w > 0) || !(h > 0) || !double.IsFinite(w) || !double.IsFinite(h)) continue;
            int heightPx = (int)Math.Round(widthPx * (h / w), MidpointRounding.AwayFromZero);
            if (heightPx < 1) heightPx = 1;
            string stem = Sanitize(string.IsNullOrWhiteSpace(sheet.Number) ? sheet.Name : sheet.Number!, sheet.SheetId);
            string name = stem;
            int n = 2;
            while (!used.Add(name)) name = $"{stem}-{n++}";
            result.Add(new SheetExportTarget(sheet.SheetId, name + ".png", minX, minY, maxX, maxY, widthPx, heightPx));
        }
        return result;
    }

    private static string Sanitize(string raw, string sheetId)
    {
        string s = string.IsNullOrWhiteSpace(raw) ? sheetId : raw.Trim();
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
            sb.Append(ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || char.IsControl(ch) ? '_' : ch);
        string r = sb.ToString().Trim('.', ' ');
        return r.Length == 0 ? "sheet" : r;
    }
}
```

- [ ] **Step 4: 跑测试确认绿**（同上命令）→ PASS
- [ ] **Step 5: 提交**：`git add src/CadAgent.Core/SheetExportPlanner.cs tests/CadAgent.Core.Tests/SheetExportPlannerTests.cs && git commit -m "feat(sheet-export): 出图版幅面规划（幅面→文件名/像素尺寸，G6-1①）"`

### Task 2: View headless `SheetExportMode`（逐幅面 RenderPng → PNG）

**Files:**
- Create: `src/CadAgent.View/SheetExportMode.cs`
- Modify: `src/CadAgent.View/Program.cs`（在 `--vision-scan`/`--vision-graphic` 分支旁加 `--sheet-export` 分支）
- Test: `tests/CadAgent.View.Tests/SheetExportModeTests.cs`

**Interfaces:**
- Consumes: `SheetExportPlanner.Plan`/`SheetExportTarget`（Task 1）、`RenderSnapshotProvider : IRenderSnapshot`（`RenderPng(sheetId, rect, w, h)`）、`DrawingSession.Load(path, persisted: null, trustEmptySource: false, persistedTch: overlay)`、`TchOverlayStore.Load(projectDir, sourcePath)`。
- Produces: `SheetExportMode.Run(string[] args, TextWriter stdout, TextWriter stderr, IRenderSnapshot? providerOverride = null, DrawingSession? sessionOverride = null) : int`（0=成功，1=用法/闸口/异常）；stdout 输出 JSON：`{"outDir":"...","sheets":[{"sheetId":"S1","file":"建施-01.png","width":2400,"height":1800}]}`。

- [ ] **Step 1: 写失败测试**（测试文件；`IRenderSnapshot` 用 fake 记录调用并回固定 PNG 字节；`sessionOverride` 用 `DrawingSession.Load(dxf)`，夹具按 `tests/CadAgent.View.Tests/AuditViewModelTests.cs` 的 `DxfPath` 同法写一个含图框的临时 DXF——若复用不到含图框夹具，则用 `SheetExportMode` 新增的 `internal static int RunWithSheets(IReadOnlyList<SheetRecord> sheets, ...)` 直测并把 `Run` 的加载段留作薄壳）：

```csharp
[Fact]
public void Run_WritesOnePngPerSheet_AndPrintsJson()
{
    var provider = new FakeProvider();                       // List<(string sheetId,(double,double,double,double) rect,int w,int h)> Calls
    var sheets = new[] { new SheetRecord("S1","图框1","建施-01",null,null,null,(0,0,400,300),null,new Dictionary<string,string>()) };
    string outDir = Path.Combine(Path.GetTempPath(), $"sheet-export-{Guid.NewGuid():N}");
    var stdout = new StringWriter(); var stderr = new StringWriter();
    try
    {
        int code = SheetExportMode.RunWithSheets(sheets, outDir, 2400, provider, stdout);
        Assert.Equal(0, code);
        Assert.True(File.Exists(Path.Combine(outDir, "建施-01.png")));
        Assert.Equal(new[] { "S1" }, provider.Calls.Select(c => c.sheetId).ToArray());
        Assert.Equal((2400, 1800), (provider.Calls[0].w, provider.Calls[0].h));
        Assert.Contains("\"file\":\"建施-01.png\"", stdout.ToString());
    }
    finally { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); }
}

[Fact]
public void Run_MissingArgs_ReturnsUsageError()
{
    var stdout = new StringWriter(); var stderr = new StringWriter();
    Assert.Equal(1, SheetExportMode.Run(new[] { "--sheet-export" }, stdout, stderr));
    Assert.Contains("用法", stderr.ToString());
}
```

- [ ] **Step 2: 跑测试确认失败**：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~SheetExportModeTests"` → 预期编译失败（`SheetExportMode` 不存在）。

- [ ] **Step 3: 最小实现**

`src/CadAgent.View/SheetExportMode.cs`（要点：`Run` 解析 `--drawing/--out/--project/--width`，`--width` 非法 → stderr+1；`Run` 调 `DrawingSession.Load(drawing, persistedTch: TchOverlayStore.Load(project, drawing))`，再委托 `RunWithSheets(session.Sheets, outDir, width, provider ?? new RenderSnapshotProvider(session), stdout)`；`RunWithSheets` 内 `SheetExportPlanner.Plan` + 逐项 `RenderPng` + `File.WriteAllBytes` + 收集 `{sheetId,file,width,height}` 序列化；任何异常 catch → stderr+1，不吞）。

`Program.cs` 在 `--vision-graphic` 分支后加：
```csharp
        if (args.Contains("--sheet-export"))
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            return SheetExportMode.Run(args, Console.Out, Console.Error);
        }
```

- [ ] **Step 4: 跑测试确认绿**（同上命令）→ PASS
- [ ] **Step 5: 提交**：`git add src/CadAgent.View/SheetExportMode.cs src/CadAgent.View/Program.cs tests/CadAgent.View.Tests/SheetExportModeTests.cs && git commit -m "feat(sheet-export): headless 逐幅面出图（--sheet-export，G6-1①）"`

### Task 3: CLI `sheet export`（View 子进程 relay + 测试缝）

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.Sheet.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（switch 里加 `case "sheet": return Sheet(args, positional, agentDir, session, stdout, stderr);`）
- Test: `tests/CadAgent.Cli.Tests/SheetExportCliTests.cs`

**Interfaces:**
- Consumes: `BuildVisionScanArgs` 同款 View 子进程启动模式（见 `CommandRouter.Relate.cs:56-74` `RunVisionGraphic`）；`Program.cs` 的 `--sheet-export`（Task 2）。
- Produces: 命令 `sheet export --drawing <file> --out <dir> [--width <px>] [--project <dir>]`；测试缝 `internal static Func<string[], (int Code, string Stdout, string Stderr)>? SheetExportRunnerForTests`（生产 null → 拉起 `dotnet <CadAgent.View.dll> --sheet-export ...`，stdout/stderr UTF-8）。

- [ ] **Step 1: 写失败测试**（`SheetExportCliTests`）：
  - `SheetExport_RequiresDrawingAndOut` → 缺 `--out`：返回非零、stderr 含「用法」、不调用 runner。
  - `SheetExport_PassesThroughViewDecision` → 注入 `SheetExportRunnerForTests = a => (0, "{\"sheets\":[]}", "")`，断言 exit 0、stdout 含 `"sheets"`、且传给 runner 的参数含 `--sheet-export --drawing <dwg> --out <dir>`。
  - `SheetExport_PropagatesNonZeroFromView` → runner 返回 (1,"","boom") → CLI 返回 1、stderr 含 "boom"。

- [ ] **Step 2: 跑测试确认失败**：`dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~SheetExportCliTests"` → 编译失败。

- [ ] **Step 3: 最小实现**：`CommandRouter.Sheet.cs` 内 `private static int Sheet(string[] args, string[] positional, string agentDir, string session, TextWriter stdout, TextWriter stderr)`：`positional.Length < 2 || positional[1] != "export"` → 用法+1；`RequireOption` 风格取 `--drawing`/`--out`；`--width` 透传（缺省不传，由 View 取 `DefaultWidthPx`）；构造 `gargs = ["--sheet-export","--drawing",dwg,"--out",outDir, ("--project", agentDir 的父目录?), ("--width", w)]`；`runner(gargs)` → exit 0 时 stdout 原样写回；非 0 写 stderr 并返回 Code。`CommandRouter.cs` switch 加 `sheet` 分支（与 `relate`/`archinfo` 同形参序）。

- [ ] **Step 4: 跑测试确认绿**（同 Step 2 命令）→ PASS
- [ ] **Step 5: 提交**：`git add src/CadAgent.Cli/CommandRouter.Sheet.cs src/CadAgent.Cli/CommandRouter.cs tests/CadAgent.Cli.Tests/SheetExportCliTests.cs && git commit -m "feat(sheet-export): CLI sheet export 出图版拆分（G6-1①）"`

---

### Task 4: G1-2 1 点锚点类渲染定位标记（`TchRenderItems`）

**Files:**
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Test: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

**Interfaces:**
- Consumes: `TchOverlay.PipeFittings/PipeValves/Flanges/Equipments/BlockInserts`（每项 `TchGeomRecord`，1 点折线）、`RenderItem(RenderKind.Line, points: 2 endpoints, ...)`、`LayerColor(doc, layer)`。
- Produces: `public const double AnchorMarkerHalfSize = 100.0;`（模型单位半幅，定位标记非真实符号几何）；`AddAnchorMarkers(items, doc, records)`：对 `Space == null` 且首条折线恰 1 点的记录，追加两条 `RenderKind.Line`（`Points = [(x-h,y-h),(x+h,y+h)]` 与 `[(x-h,y+h),(x+h,y-h)]`，`Handle = "tch:{rec.Handle}:0"`/`":1"`，`Locked: true`）；多点的记录仍走原 `AddGeometry`；`p2` 之后仍按原 `<2` 点规则。

- [ ] **Step 1: 写失败测试**（新增 2 例 + 改 3 处旧断言）：
  - `Build_PipeFittingsValvesFlanges_RenderAnchorCrossMarkers`：5 个列表各放 1 条 1 点记录 + 1 条 `Space="block:B1"` 块内记录 → 只出 5×2 条 `Line`，句柄/坐标/颜色（按层）与 `Locked` 断言；块内记录不出。
  - `Build_AnchorMarkers_HandleNaming`（或并入上例）：`tch:{handle}:0`/`:1` 连续。
  - 改旧断言（这些用例当前按「1 点跳过」写死）：
    - `Build_EquipmentInsertPointsSkipped_BlockScopedSkipped` → 模型空间 1 点记录现在出 2 条标记线（`Assert.Equal(2, items.Count)`），块内仍不产出；按新口径改名 `Build_EquipmentInsertPoints_RenderAnchorCrossMarkers_BlockScopedSkipped`。
    - `Build_PathArrayRenderedAsLockedOpenPolyline_BlockInsertSkipped_BlockScopedSkipped` → 期望 1 条折线 + 2 条标记线（块内 block 项仍 0）。
    - 其它 `PipeFittings/Valves/Flanges` 1 点相关断言（`TchRenderItemsTests.cs:1075` 附近注释「定位点标记」处）同口径更新。
  - 若 `TchSupportMatrixLightUpTests` 等按 Polylines/Lines 计数断言（折线口径）因新增 Line 失败：仅当断言明确数 `RenderKind.Line` 时同步（预期折线计数不变，因为标记是 `Line` 不是 `Polyline`）。

- [ ] **Step 2: 跑测试确认失败**：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~TchRenderItemsTests"` → 新增用例红。

- [ ] **Step 3: 最小实现**：`TchRenderItems.cs`：
  - `Build` 中把 5 个 1 点锚点列表由 `AddGeometry(...)` 换成 `AddAnchorMarkers(...)`（`PipeFittings/PipeValves/Flanges/Equipments/BlockInserts`），其余列表保持 `AddGeometry`。
  - 加 `AddAnchorMarkers`（见 Interfaces；非 1 点记录退回 `AddGeometry` 或忽略——按「首条折线恰 1 点才走标记，否则走 AddGeometry」写）。
  - 顶部类注释补一句：1 点锚点类改为渲染「定位标记（×，半幅 `AnchorMarkerHalfSize` 模型单位）」，非真实符号几何（披露）。

- [ ] **Step 4: 跑测试确认绿**（同 Step 2 命令）→ PASS
- [ ] **Step 5: 提交**：`git add src/CadAgent.View/Rendering/TchRenderItems.cs tests/CadAgent.View.Tests/TchRenderItemsTests.cs && git commit -m "feat(tarch): 1 点锚点类渲染定位标记（G1-2）"`

---

### Task 5: 收口（spec 更新 + 全量门禁 + 证据）

**Files:**
- Modify: `docs/superpowers/specs/2027-01-03-capability-gap-remediation-design-v2.md`（§3.1 G6-1 行注明「① 出图版已落地」、G1-2 行注明「标记渲染已落地（非真实符号几何）」；§4 第一批标 ✅）
- 证据（gitignored）：`outputs/sheet-export/…`（若跑真标本）

- [ ] **Step 1: 更新 v2 spec 状态**（只改对应行，不删历史）
- [ ] **Step 2: 全量门禁**（控制器跑；子代理不跑全量）：`dotnet test CadAgent.sln` → 期望 0 失败；记录数字
- [ ] **Step 3: 提交**：`git add docs/superpowers/specs/2027-01-03-capability-gap-remediation-design-v2.md && git commit -m "docs(spec): v2 第一批收口标注（G6-1① / G1-2）"`

---

## 审查修正（2026-01-03，应用后覆盖上文对应处）

独立审查（对照代码实况）指出以下必须/建议修正；实现时以本节为准。

### 必须改（C）

- **C1（Task 4 受影响旧用例共 4 个，逐个点名）**：
  1. `tests/CadAgent.View.Tests/TchRenderItemsTests.cs:1059 Build_PipeInjected…`（`:1083 Assert.Single` → 将变 3 项：pipe 折线仍 items[0] 之后 2 条标记）
  2. `:1095 Build_PipeValveAndFlangePointsSkipped…`（`:1125 Assert.Equal(3, items.Count)`→7；`:1126` 句柄数组；`:1135-1137` 的 `items[1]/[2]` 索引；新顺序 valve×2、flange×2、3 条折线）
  3. `Build_EquipmentInsertPointsSkipped_BlockScopedSkipped`（1 点模型空间 → 2 条标记线；块内仍 0）
  4. `Build_PathArrayRenderedAsLockedOpenPolyline_BlockInsertSkipped_BlockScopedSkipped`（1 折线 + 2 标记线）
  按新口径更新断言并改用例名（含 `Skipped` 的改为 `…RenderAnchorCrossMarkers…`）。

- **C2（SupportMatrixNotes 文案 + 基准断言同 commit 改）**：`src/CadAgent.View/ViewModels/SupportMatrixNotes.cs:11,31` 的「1 点锚点类仅记录定位点、不渲染」在 G1-2 后失真；同 commit 改文案为「1 点锚点类仅渲染定位标记（×，非真实符号几何）」，并同步金断言：`TchSupportMatrixLightUpTests.cs:37`、`SupportMatrixNotesTests.cs:28,45,101`、`UnparsedStateNoteHeadlessTests.cs:137`。

- **C3（Task 2 消除占位符）**：测试文件补齐 `using CadAgent.Core; using CadAgent.Data.Vision; using CadAgent.View; using CadAgent.View.Rendering;`；给出 `FakeProvider` 实际实现：
```csharp
private sealed class FakeProvider : IRenderSnapshot
{
    public List<(string sheetId, (double minX, double minY, double maxX, double maxY) rect, int w, int h)> Calls = new();
    public byte[] RenderPng(string sheetId, (double minX, double minY, double maxX, double maxY) rect, int w, int h)
    {
        Calls.Add((sheetId, rect, w, h));
        return new byte[] { 0x89, 0x50, 0x4E, 0x47 };
    }
}
```
`SheetExportMode` 正式签名：`public static int Run(string[] args, TextWriter stdout, TextWriter stderr, IRenderSnapshot? providerOverride = null, DrawingSession? sessionOverride = null)` 与 `internal static int RunWithSheets(IReadOnlyList<SheetRecord> sheets, string outDir, int widthPx, IRenderSnapshot provider, TextWriter stdout)`。

- **C4（JSON 中文不转义）**：`RunWithSheets` 用 `new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }`（先例 `VisionGraphicMode.cs:20`），字段 `sheetId/file/width/height` 小写开头；断言 `"file":"建施-01.png"`。

- **C5（Task 3 参数与用法守卫）**：`gargs` 的 `--project` 写死为 `Path.GetDirectoryName(Path.GetFullPath(agentDir))!`（先例 `CommandRouter.Relate.cs:160`、`CommandRouter.cs:560`）；`--drawing/--out` 用 `GetOption` + 显式用法守卫（缺 → stderr 含「用法」并 return 1），**不得**用会抛 `ArgumentException` 的 `RequireOption`（`:180-181`）。

### 建议改（I）

- **I1**：`AddAnchorMarkers` 判定写死：`rec.Polylines.Count == 1 && rec.Polylines[0].Points.Count == 1` → 2 条 `Line`；否则整条记录走 `AddGeometry`（含 `rec.Hatch` 分支，不绕过）。块内/纸面（`Space != null`）跳过。
- **I2**：`TchSupportMatrixLightUpTests.cs:72,:113` 的 `RenderKind.Line==25` 预期不变（elec-tdbe-01 无 5 类锚点）；本批真正要改的是 `:37` 基准文案（C2）。
- **I3**：`RenderPng` 必须原样传 `SheetExportTarget` 的 `(MinX,MinY,MaxX,MaxY)`（与 `Sheet.FrameBounds` 完全一致，`RenderSnapshotProvider.cs:179` 按相等判 CropToFrame，不得重算/舍入）；单幅面失败（含布局缺视口抛错）→ 整批中止、stderr 报错并 return 1（已写文件保留，不静默跳过）。
- **I4**：`--sheet-export` 分支与其它 headless 入口同口径透传 `CADAGENT_RENDER_CONFIG`（`Program.cs:25-26,37-38` → `RenderOptions.Load(env).Options` 传 `SheetExportMode.Run(..., renderOptions)`；`new RenderSnapshotProvider(session, renderOptions)`）。
- **I5**：`AnchorMarkerHalfSize = 100.0` 为模型单位常量（无 ScaleContext 依据）；在类注释与 v2 spec 披露「定位标记、非真实符号几何；不同单位/缩放图纸视觉大小不同」。
- **I6**：Task 5 的 spec 更新必须按 §5 五态写：G6-1 → **部分闭合**（①出图版已落地，②待写回 P4）；G1-2 → **部分闭合**（定位标记已落地，非符号几何；与 G6-3 符号化仍开放）。不得写「闭合」。
- **I7**：CLI 生产 runner 加 `File.Exists(viewDll)` 守卫（先例 `Relate.cs:59-60`）；测试里 `SheetExportRunnerForTests` 用 try/finally 复位 null（先例 `RelateVisionCliTests.cs:15`）。
- **I8**：Task 2 直接用 `RunWithSheets` 直测（不要造 DXF 图框夹具：`SheetRegistryBuilder` 只认块名含 图框/图签/BORD 或带 图号 属性的 Insert，普通 DXF 只得默认幅面 S0）。

### 提示（M）

- **M1**：Task 1 增 `MaxHeightPx = 16000`：若 `widthPx*(h/w) > MaxHeightPx` 该幅面跳过（add test）。`MaxWidthPx = 8000` 由 View `--width` 校验消费。
- **M2**：`Usage()`（`CommandRouter.cs:1663`）补一行 `sheet export`；`--width` 合法性由 View 校验（CLI 只透传）。
- **M3**：`BuildVisionScanArgs` 定义在 `CommandRouter.cs:605`（`Relate.cs:56-74` 是调用点）。
