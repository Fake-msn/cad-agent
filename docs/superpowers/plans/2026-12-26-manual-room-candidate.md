# 画封闭图形设为房间（manual room candidate）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 用户画封闭 2D 图形（GUI 矩形/多段线新工具或既有图元）→ 一键"设为房间"→ 进候选面（待确认）→ 既有确认链 → Room 标注 → 布灯过闸。

**Architecture:** Core 纯几何判定 `ManualRoomGeometry`（闭合多段线/圆/4 线四边形/容差）；Data `AddPolylineHandler`（新步种 `add-polyline`）+ `ManualRoomService`（构候选/去重/幂等）复用 `PolygonNormalizer`/`LargestInscribedRect`/`UpsertRoomCandidate`；CLI `semantic make-room` 与 GUI 房间候选 Tab「从选中图形设为房间」同走该服务；确认/驳回/`/rooms`/布灯闸全走既有链路零改动。

**Tech Stack:** .NET 8 / ACadSharp / Avalonia / xUnit / SQLite 审计链。

**Spec:** `docs/superpowers/specs/2026-12-26-manual-room-candidate-design.md`（executor 必读，含字段口径表与错误口径表）

## Global Constraints

- 仓/分支：worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-chat-dialog`，分支 `feat/chat-dialog`（堆叠在 PR#64 上，不 push）。
- 提交身份用环境变量（绝不改 git config）：
  `GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "..."`
- TDD：每任务先写失败测试→跑红→最小实现→跑绿→提交；关键行为做一次变异自检（改坏→必红→还原）。
- 拒收一律明文原因（spec §7 关键词），不硬造几何；落盘先于审计（`overlay.Save` 抛异常时不得留声称成功的审计行）。
- 只改覆盖层不改图纸；Yellow 图允许 make-room（同 semantic map 口径），写图闸照旧拦。
- 中文文案/注释；不破坏既有输出面；每任务测试命令：
  `dotnet test tests/<项目>.Tests/<项目>.Tests.csproj --filter "FullyQualifiedName~<Class>" --nologo -v q`
- Core 测试项目=`CadAgent.Core.Tests`，Data=`CadAgent.Data.Tests`，CLI=`CadAgent.Cli.Tests`，View=`CadAgent.View.Tests`。
- 样例数据/标本只读（不动 `outputs/specimens`、`outputs/acceptance`）；本切片产物只写覆盖层与工作副本。

---

### Task 1: Core — ManualRoomGeometry（纯几何判定）

**Files:**
- Create: `src/CadAgent.Core/ManualRoomGeometry.cs`
- Test: `tests/CadAgent.Core.Tests/ManualRoomGeometryTests.cs`

**Interfaces:**
- Consumes: 无（纯函数）。
- Produces:
  - `enum ManualRoomShape { ClosedPolyline, Circle, Quad }`
  - `readonly record struct LineSeg(double X1, double Y1, double X2, double Y2)`
  - `sealed record ManualRoomGeometryResult(bool Ok, IReadOnlyList<double>? Polygon, string Reason)`（工厂 `Success(poly)` / `Refuse(reason)`）
  - `static class ManualRoomGeometry`：
    - `ManualRoomGeometryResult FromClosedPolyline(IReadOnlyList<double> vertices)`（vertices 平面 `[x1,y1,…]`）
    - `ManualRoomGeometryResult FromCircle(double cx, double cy, double radius)`（内接方形：半边长 `r/√2`）
    - `ManualRoomGeometryResult FromQuad(IReadOnlyList<LineSeg> lines, double tolerance)`
    - `ManualRoomGeometryResult ChainQuad(LineSeg seed, IReadOnlyList<LineSeg> pool, double tolerance)`（seed 链走收 ≤4 边；≥5 边→「非四边形」）
    - `double SignedArea(IReadOnlyList<double> poly)`（shoelace）
    - `bool IsAxisAligned(IReadOnlyList<double> poly, double eps = 1e-6)`

- [ ] **Step 1: 写失败测试**

```csharp
using CadAgent.Core;
using Xunit;

namespace CadAgent.Core.Tests;

public class ManualRoomGeometryTests
{
    private static readonly double[] Rect = { 100, 100, 5100, 100, 5100, 4100, 100, 4100 };
    private static readonly LineSeg[] RectLines =
    {
        new(100, 100, 5100, 100), new(5100, 100, 5100, 4100),
        new(5100, 4100, 100, 4100), new(100, 4100, 100, 100),
    };

    [Fact]
    public void ClosedPolyline_FourVertices_Ok()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(Rect);
        Assert.True(r.Ok);
        Assert.Equal(8, r.Polygon!.Count);
    }

    [Fact]
    public void ClosedPolyline_TwoVertices_Refuses_VertexCount()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(new double[] { 0, 0, 1, 1 });
        Assert.False(r.Ok);
        Assert.Contains("顶点不足", r.Reason);
    }

    [Fact]
    public void ClosedPolyline_ZeroArea_Refuses()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(new double[] { 0, 0, 100, 0, 200, 0 });
        Assert.False(r.Ok);
        Assert.Contains("零面积", r.Reason);
    }

    [Fact]
    public void ClosedPolyline_SelfIntersectingBowtie_Refuses()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(new double[] { 0, 0, 100, 100, 100, 0, 0, 100 });
        Assert.False(r.Ok);
        Assert.Contains("自交", r.Reason);
    }

    [Fact]
    public void Circle_InscribedSquare_AreaMatches()
    {
        var r = ManualRoomGeometry.FromCircle(0, 0, 1000);
        Assert.True(r.Ok);
        // 内接方形面积 = 2r²
        Assert.Equal(2_000_000, Math.Abs(ManualRoomGeometry.SignedArea(r.Polygon!)), 3);
    }

    [Fact]
    public void Circle_NonPositiveRadius_Refuses()
    {
        Assert.Contains("半径非法", ManualRoomGeometry.FromCircle(0, 0, 0).Reason);
    }

    [Fact]
    public void Quad_FourLines_Ok_AreaMatches()
    {
        var r = ManualRoomGeometry.FromQuad(RectLines, 10);
        Assert.True(r.Ok);
        Assert.Equal(5000.0 * 4000.0, Math.Abs(ManualRoomGeometry.SignedArea(r.Polygon!)), 3);
    }

    [Fact]
    public void Quad_CornerGapWithinTolerance_Ok_BeyondTolerance_Refuses()
    {
        var gapped = new[]
        {
            new LineSeg(100, 100, 5110, 100), new LineSeg(5100, 100, 5100, 4100),
            new LineSeg(5100, 4100, 100, 4100), new LineSeg(100, 4100, 100, 100),
        };
        Assert.True(ManualRoomGeometry.FromQuad(gapped, tolerance: 10).Ok);
        var r = ManualRoomGeometry.FromQuad(gapped, tolerance: 5);
        Assert.False(r.Ok);
        Assert.Contains("不成闭环", r.Reason);
    }

    [Fact]
    public void ChainQuad_SeedLine_FindsRectangle_FromPool()
    {
        var pool = RectLines.Concat(new[] { new LineSeg(9000, 9000, 9100, 9000) }).ToList();
        var r = ManualRoomGeometry.ChainQuad(RectLines[0], pool, 10);
        Assert.True(r.Ok);
        Assert.Equal(8, r.Polygon!.Count);
    }

    [Fact]
    public void ChainQuad_BranchingCorner_Refuses_DuanDianFenQi()
    {
        var pool = RectLines.Concat(new[] { new LineSeg(5100, 100, 6000, 100) }).ToList(); // 角点再挂一条
        var r = ManualRoomGeometry.ChainQuad(RectLines[0], pool, 10);
        Assert.False(r.Ok);
        Assert.Contains("端点分歧", r.Reason);
    }

    [Fact]
    public void ChainQuad_FiveSidedLoop_Refuses_NotQuad()
    {
        var five = new[]
        {
            new LineSeg(0, 0, 100, 0), new LineSeg(100, 0, 100, 100), new LineSeg(100, 100, 50, 150),
            new LineSeg(50, 150, 0, 100), new LineSeg(0, 100, 0, 0),
        };
        var r = ManualRoomGeometry.ChainQuad(five[0], five, 10);
        Assert.False(r.Ok);
        Assert.Contains("非四边形", r.Reason);
    }

    [Fact]
    public void IsAxisAligned_RectTrue_RotatedFalse()
    {
        Assert.True(ManualRoomGeometry.IsAxisAligned(Rect));
        Assert.False(ManualRoomGeometry.IsAxisAligned(new double[] { 0, 0, 100, 50, 0, 100, -50, 50 }));
    }
}
```

- [ ] **Step 2: 跑红**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ManualRoomGeometryTests" --nologo -v q`
Expected: 编译错（`ManualRoomGeometry` 未定义）→ 加签名骨架（`throw new NotImplementedException()`）→ 断言红。

- [ ] **Step 3: 最小实现**

```csharp
// src/CadAgent.Core/ManualRoomGeometry.cs
namespace CadAgent.Core;

public enum ManualRoomShape { ClosedPolyline, Circle, Quad }

public readonly record struct LineSeg(double X1, double Y1, double X2, double Y2);

public sealed record ManualRoomGeometryResult(bool Ok, IReadOnlyList<double>? Polygon, string Reason)
{
    public static ManualRoomGeometryResult Success(IReadOnlyList<double> poly) => new(true, poly, "");
    public static ManualRoomGeometryResult Refuse(string reason) => new(false, null, reason);
}

public static class ManualRoomGeometry
{
    private const double Eps = 1e-6;

    public static ManualRoomGeometryResult FromClosedPolyline(IReadOnlyList<double> vertices)
    {
        if (vertices.Count < 6 || vertices.Count % 2 != 0)
            return ManualRoomGeometryResult.Refuse("顶点不足（至少 3 个点）");
        return Validate(vertices);
    }

    public static ManualRoomGeometryResult FromCircle(double cx, double cy, double radius)
    {
        if (!(radius > 0) || !double.IsFinite(radius))
            return ManualRoomGeometryResult.Refuse("半径非法（必须 > 0）");
        double h = radius / Math.Sqrt(2.0);
        return ManualRoomGeometryResult.Success(new[] { cx - h, cy - h, cx + h, cy - h, cx + h, cy + h, cx - h, cy + h });
    }

    public static ManualRoomGeometryResult FromQuad(IReadOnlyList<LineSeg> lines, double tolerance)
    {
        if (lines.Count != 4) return ManualRoomGeometryResult.Refuse("非四边形（需恰 4 条边）");
        return SolveLoop(lines, tolerance, seed: null);
    }

    public static ManualRoomGeometryResult ChainQuad(LineSeg seed, IReadOnlyList<LineSeg> pool, double tolerance)
        => SolveLoop(pool, tolerance, seed);

    public static double SignedArea(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        double s = 0;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            s += poly[2 * i] * poly[2 * j + 1] - poly[2 * j] * poly[2 * i + 1];
        }
        return s / 2.0;
    }

    public static bool IsAxisAligned(IReadOnlyList<double> poly, double eps = 1e-6)
    {
        int n = poly.Count / 2;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double dx = Math.Abs(poly[2 * j] - poly[2 * i]);
            double dy = Math.Abs(poly[2 * j + 1] - poly[2 * i + 1]);
            if (dx > eps && dy > eps) return false;
        }
        return true;
    }

    private static ManualRoomGeometryResult SolveLoop(
        IReadOnlyList<LineSeg> lines, double tolerance, LineSeg? seed)
    {
        LineSeg first = seed ?? lines[0];
        var pool = (seed is null ? lines.Skip(1) : lines.Where(l => l != first)).ToList();
        double sx = first.X1, sy = first.Y1;
        double cx = first.X2, cy = first.Y2;
        var corners = new List<(double X, double Y)> { (sx, sy), (cx, cy) };
        int used = 1;
        while (true)
        {
            if (used >= 3 && Dist(cx, cy, sx, sy) <= tolerance)
                return used == 4
                    ? Validate(Flatten(corners))
                    : ManualRoomGeometryResult.Refuse("非四边形（恰需 4 条边）");
            var nexts = new List<(LineSeg Seg, double Nx, double Ny)>();
            foreach (var l in pool)
            {
                if (Dist(l.X1, l.Y1, cx, cy) <= tolerance) nexts.Add((l, l.X2, l.Y2));
                else if (Dist(l.X2, l.Y2, cx, cy) <= tolerance) nexts.Add((l, l.X1, l.Y1));
            }
            if (nexts.Count == 0) return ManualRoomGeometryResult.Refuse("不成闭环");
            if (nexts.Count > 1) return ManualRoomGeometryResult.Refuse("端点分歧（角点有多条续接边）");
            var pick = nexts[0];
            pool.Remove(pick.Seg);
            used++;
            if (used > 4) return ManualRoomGeometryResult.Refuse("非四边形（链走发现多于 4 条边）");
            cx = pick.Nx; cy = pick.Ny;
            if (!(used >= 3 && Dist(cx, cy, sx, sy) <= tolerance)) corners.Add((cx, cy));
        }
    }

    private static ManualRoomGeometryResult Validate(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        if (n < 3) return ManualRoomGeometryResult.Refuse("顶点不足（至少 3 个点）");
        if (Math.Abs(SignedArea(poly)) < Eps) return ManualRoomGeometryResult.Refuse("零面积");
        if (HasSelfIntersection(poly)) return ManualRoomGeometryResult.Refuse("自交");
        return ManualRoomGeometryResult.Success(poly);
    }

    private static bool HasSelfIntersection(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        for (int i = 0; i < n; i++)
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue; // 相邻（首尾共点不算）
                int i2 = (i + 1) % n, j2 = (j + 1) % n;
                if (ProperlyIntersect(poly[2 * i], poly[2 * i + 1], poly[2 * i2], poly[2 * i2 + 1],
                        poly[2 * j], poly[2 * j + 1], poly[2 * j2], poly[2 * j2 + 1]))
                    return true;
            }
        return false;
    }

    private static bool ProperlyIntersect(double ax, double ay, double bx, double by,
        double cx2, double cy2, double dx, double dy)
    {
        double d1 = Cross(cx2, cy2, dx, dy, ax, ay), d2 = Cross(cx2, cy2, dx, dy, bx, by);
        double d3 = Cross(ax, ay, bx, by, cx2, cy2), d4 = Cross(ax, ay, bx, by, dx, dy);
        return ((d1 > Eps && d2 < -Eps) || (d1 < -Eps && d2 > Eps))
            && ((d3 > Eps && d4 < -Eps) || (d3 < -Eps && d4 > Eps));
    }

    private static double Cross(double ax, double ay, double bx, double by, double px, double py)
        => (bx - ax) * (py - ay) - (by - ay) * (px - ax);

    private static double Dist(double ax, double ay, double bx, double by)
        => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    private static IReadOnlyList<double> Flatten(List<(double X, double Y)> pts)
    {
        var flat = new List<double>(pts.Count * 2);
        foreach (var (x, y) in pts) { flat.Add(x); flat.Add(y); }
        return flat;
    }
}
```

（`FromClosedPolyline` 内 `Validate` 的调用已在上方完整给出；`Eps` 常量 1e-6。行为由 12 个测试逐条钉死。）

- [ ] **Step 4: 跑绿**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ManualRoomGeometryTests" --nologo -v q`
Expected: 12/12 PASS。

- [ ] **Step 5: 变异自检**（例：把 `FromQuad` 的容差判成 `<= tolerance * 2` → `BeyondTolerance_Refuses` 必红；还原）。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Core/ManualRoomGeometry.cs tests/CadAgent.Core.Tests/ManualRoomGeometryTests.cs
git commit -m "feat(room): ManualRoomGeometry 纯判定——闭合多段线/圆内接方形/4线四边形/容差链走"
```

---

### Task 2: Data — AddPolylineHandler（step kind `add-polyline`）

**Files:**
- Modify: `src/CadAgent.Data/Handlers/LineHandlers.cs`（追加 `AddPolylineHandler` 类）
- Modify: `src/CadAgent.Data/Handlers/EditHandlers.cs:226`（`HandlerRegistry.All()` 注册）
- Test: `tests/CadAgent.Data.Tests/HandlerTests.cs`（追加用例；镜像既有夹具 `DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine)`）

**Interfaces:**
- Consumes: `HandlerHelpers.AsDrawing/RejectBlockParam/RejectUnsupportedSpace/TryResolveAddCollection/ResolveLayer/OptString`（`src/CadAgent.Data/Handlers/HandlerHelpers.cs` 既有）
- Produces: `AddPolylineHandler.Kind == "add-polyline"`，params `{points:[偶数个 double], closed:bool, layer?, space?, layout?}`；成功 `StepResult(true,"",handle)`。

- [ ] **Step 1: 写失败测试**（追加进 `HandlerTests`）

```csharp
[Fact]
public void AddPolyline_Closed_RoundTripsLwPolyline()
{
    var r = new AddPolylineHandler().Apply(_session,
        P("""{"points":[0,0,100,0,100,50,0,50],"closed":true,"layer":"ROOM-A"}"""));
    Assert.True(r.Ok);
    var pl = _session.Doc.Entities.OfType<ACadSharp.Entities.LwPolyline>().Single();
    Assert.True(pl.IsClosed);
    Assert.Equal(4, pl.Vertices.Count);
    Assert.Equal("ROOM-A", pl.Layer?.Name);
}

[Fact]
public void AddPolyline_OddCoords_Refuses()
{
    var r = new AddPolylineHandler().Apply(_session, P("""{"points":[0,0,100],"closed":true}"""));
    Assert.False(r.Ok);
    Assert.Contains("至少 3 个点", r.Error);
}

[Fact]
public void AddPolyline_TooFewPoints_Refuses()
{
    var r = new AddPolylineHandler().Apply(_session, P("""{"points":[0,0,100,0],"closed":true}"""));
    Assert.False(r.Ok);
}

[Fact]
public void HandlerRegistry_ContainsAddPolyline()
{
    Assert.Contains(HandlerRegistry.All(), h => h.Kind == "add-polyline");
}
```

- [ ] **Step 2: 跑红**：`dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~AddPolyline" --nologo -v q` → 编译错（缺类型）→ 骨架→断言红。

- [ ] **Step 3: 最小实现**

```csharp
/// <summary>add-polyline（manual-room 切片）：params {points:[x1,y1,…] 偶数个, closed?, layer?, space?, layout?}。</summary>
public sealed class AddPolylineHandler : IStepHandler
{
    public string Kind => "add-polyline";
    public StepResult Apply(IDrawingSession session, JsonElement p)
    {
        var s = HandlerHelpers.AsDrawing(session);
        if (HandlerHelpers.RejectBlockParam(p) is { } blockRejected) return blockRejected;
        if (HandlerHelpers.RejectUnsupportedSpace(p) is { } spaceRejected) return spaceRejected;
        if (!HandlerHelpers.TryResolveAddCollection(s, p, out var target, out string spaceError))
            return new StepResult(false, spaceError, "");
        if (!p.TryGetProperty("points", out var ptsEl) || ptsEl.ValueKind != JsonValueKind.Array)
            return new StepResult(false, "add-polyline 缺少 points 数组", "");
        var coords = new List<double>();
        foreach (var v in ptsEl.EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || !double.IsFinite(d))
                return new StepResult(false, "add-polyline points 含非数值", "");
            coords.Add(d);
        }
        if (coords.Count < 6 || coords.Count % 2 != 0)
            return new StepResult(false, "多段线至少 3 个点且坐标为偶数个", "");
        bool closed = p.TryGetProperty("closed", out var cEl) && cEl.ValueKind == JsonValueKind.True;
        var vertices = new List<LwPolyline.Vertex>();
        for (int i = 0; i < coords.Count; i += 2) vertices.Add(new LwPolyline.Vertex(coords[i], coords[i + 1]));
        var pl = new LwPolyline(vertices)
        {
            IsClosed = closed,
            Layer = HandlerHelpers.ResolveLayer(s, HandlerHelpers.OptString(p, "layer"))
        };
        target!.Add(pl);
        return new StepResult(true, "", pl.Handle.ToString());
    }
}
```

`HandlerRegistry.All()`（EditHandlers.cs:226）列表追加 `new AddPolylineHandler(),`。

- [ ] **Step 4: 跑绿**（同上 filter → 4/4 PASS；如 `_session.Doc` 属性名不符，按 `DrawingSession` 既有成员调整——`HandlerTests` 已有 `_session.Summarize()` 先例）。
- [ ] **Step 5: 提交**：`git add src/CadAgent.Data/Handlers/LineHandlers.cs src/CadAgent.Data/Handlers/EditHandlers.cs tests/CadAgent.Data.Tests/HandlerTests.cs` + `git commit -m "feat(step): add-polyline 处理器（LwPolyline 闭合/层/空间口径）并注册"`

---

### Task 3: Data — ManualRoomService（候选构造/去重/幂等）

**Files:**
- Create: `src/CadAgent.Data/Semantic/ManualRoomService.cs`
- Test: `tests/CadAgent.Data.Tests/ManualRoomServiceTests.cs`（夹具镜像 `RoomConfirmationServiceTests` 的 `Cand` 构造与 `HandlerTests` 的 `DxfFixture`）

**Interfaces:**
- Consumes: `ManualRoomGeometry`（T1）、`PolygonNormalizer.Normalize/Hash`（Core）、`RoomReconstructor.LargestInscribedRect`（**同程序集 internal 可直调**）、`SemanticOverlay.UpsertRoomCandidate`、`RoomCandidate`（Core/RoomModel.cs:34）。
- Produces:
  - `static class ManualRoomService`
  - `sealed record MakeResult(bool Ok, RoomCandidate? Candidate, string Error)`（`Fail(reason)`）
  - `MakeResult Create(SemanticOverlay overlay, DrawingSession session, IReadOnlyList<string> handles, string? name, double tolerance = 10, string? sheetId = null)`
  - 成功后候选字段严格按 spec §4 表：`Id="room-manual-"+hash[..8]`、`Provenance=HumanConfirmed`、`Confidence=1.0`、`Confirmed=false`、`Rejected=false`、`Flags=Rotated|None`、`InscribeRect=非轴对齐? null : LargestInscribedRect`、`AreaM2=|SignedArea|/1e6`、`Polygon=Normalize(raw)`、`PolygonHash=Hash(raw)`、`EvidenceHandles=handles`。
  - 去重：overlay 内已有同 `PolygonHash` 候选（任意来源）→ 原地更新（沿用既有 `Id`，`Name/Provenance/EvidenceHandles` 更新，`Confirmed=false/ConfirmedBy=null/ConfirmedTs=null/Rejected=false` 强复位）；无 → 新 `Id`。失败路径不得改 overlay。

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using Xunit;

namespace CadAgent.Data.Tests;

public class ManualRoomServiceTests : IDisposable
{
    private readonly string _path;
    private readonly DrawingSession _session;

    public ManualRoomServiceTests()
    {
        _path = DxfFixture.CreateTempDxf(doc =>
        {
            var layer = new Layer("ROOM-A");
            doc.Layers.Add(layer);
            var pts = new List<LwPolyline.Vertex>
            {
                new(100, 100), new(5100, 100), new(5100, 4100), new(100, 4100),
            };
            doc.Entities.Add(new LwPolyline(pts) { IsClosed = true, Layer = layer });
        });
        _session = DrawingSession.Load(_path);
    }
    public void Dispose() => File.Delete(_path);

    private string HandleOf<T>() => _session.Doc.Entities.OfType<T>().Single().Handle.ToString();

    [Fact]
    public void Create_ClosedPolyline_CandidateFieldsPerSpec()
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { HandleOf<LwPolyline>() }, "商铺", sheetId: "S0");
        Assert.True(r.Ok);
        var c = r.Candidate!;
        Assert.StartsWith("room-manual-", c.Id);
        Assert.Equal("商铺", c.Name);
        Assert.Equal(Provenance.HumanConfirmed, c.Provenance);
        Assert.Equal(1.0, c.Confidence);
        Assert.False(c.Confirmed);
        Assert.False(c.Rejected);
        Assert.Equal(20.0, c.AreaM2, 1);                       // 5m×4m
        Assert.Equal(RoomCandidateFlags.None, c.Flags);        // 轴对齐
        Assert.NotNull(c.InscribeRect);
        Assert.Equal(64, c.PolygonHash.Length);
        Assert.Single(o.RoomCandidates);
    }

    [Fact]
    public void Create_NullName_StoredAsNull() // 显示层回退 (未命名)
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { HandleOf<LwPolyline>() }, null);
        Assert.True(r.Ok);
        Assert.Null(r.Candidate!.Name);
    }

    [Fact]
    public void Create_Idempotent_SameGeometry_SameId_NoTwin()
    {
        var o = new SemanticOverlay();
        string h = HandleOf<LwPolyline>();
        var r1 = ManualRoomService.Create(o, _session, new[] { h }, "A");
        var r2 = ManualRoomService.Create(o, _session, new[] { h }, "B");
        Assert.Equal(r1.Candidate!.Id, r2.Candidate!.Id);
        Assert.Single(o.RoomCandidates);
        Assert.Equal("B", o.RoomCandidates[0].Name);
    }

    [Fact]
    public void Create_SameGeometryAsScanCandidate_UpdatesInPlace_KeepsScanId_ResetsConfirm()
    {
        var o = new SemanticOverlay();
        var manual = ManualRoomService.Create(o, _session, new[] { HandleOf<LwPolyline>() }, null).Candidate!;
        var scanTwin = manual with
        {
            Id = "room-9F1", Provenance = Provenance.NativeParameter, Confidence = 0.75,
            Confirmed = true, ConfirmedBy = "x", ConfirmedTs = DateTimeOffset.UnixEpoch, Rejected = true,
        };
        o = new SemanticOverlay();
        o.UpsertRoomCandidate(scanTwin);
        var r = ManualRoomService.Create(o, _session, new[] { HandleOf<LwPolyline>() }, "新名");
        Assert.True(r.Ok);
        Assert.Single(o.RoomCandidates);
        Assert.Equal("room-9F1", o.RoomCandidates[0].Id);      // 沿用扫描 Id
        Assert.Equal("新名", o.RoomCandidates[0].Name);
        Assert.Equal(Provenance.HumanConfirmed, o.RoomCandidates[0].Provenance);
        Assert.False(o.RoomCandidates[0].Confirmed);            // 强复位待确认
        Assert.False(o.RoomCandidates[0].Rejected);
    }

    [Fact]
    public void Create_UnknownHandle_Refuses_NoOverlayMutation()
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { "FFFFF" }, "x");
        Assert.False(r.Ok);
        Assert.Contains("不支持的图元类型", r.Error);
        Assert.Empty(o.RoomCandidates);
    }

    [Fact]
    public void Create_ThreeHandles_Refuses()
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { "1", "2", "3" }, "x");
        Assert.False(r.Ok);
    }
}
```

- [ ] **Step 2: 跑红** → 骨架红。
- [ ] **Step 3: 最小实现（骨架代码）**

```csharp
// src/CadAgent.Data/Semantic/ManualRoomService.cs
using ACadSharp.Entities;
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

public sealed record ManualRoomMakeResult(bool Ok, RoomCandidate? Candidate, string Error)
{
    public static ManualRoomMakeResult Fail(string error) => new(false, null, error);
    public static ManualRoomMakeResult Success(RoomCandidate c) => new(true, c, "");
}

public static class ManualRoomService
{
    public static ManualRoomMakeResult Create(SemanticOverlay overlay, DrawingSession session,
        IReadOnlyList<string> handles, string? name, double tolerance = 10, string? sheetId = null)
    {
        if (handles.Count == 0) return ManualRoomMakeResult.Fail("未提供图形句柄");
        var entities = new List<Entity>();
        foreach (string raw in handles)
        {
            var hit = FindModelEntity(session, raw);
            if (hit is null) return ManualRoomMakeResult.Fail($"不支持的图元类型（句柄 {raw} 不存在或非支持类型）");
            entities.Add(hit);
        }
        ManualRoomGeometryResult geo;
        if (entities.Count == 1)
        {
            geo = entities[0] switch
            {
                LwPolyline pl when pl.IsClosed => ManualRoomGeometry.FromClosedPolyline(VerticesOf(pl)),
                LwPolyline => ManualRoomGeometryResult.Refuse("未闭合（多段线 IsClosed=false）"),
                Circle c => ManualRoomGeometry.FromCircle(c.Center.X, c.Center.Y, c.Radius),
                Line ln => ManualRoomGeometry.ChainQuad(Seg(ln),
                    session.Doc.Entities.OfType<Line>().Select(Seg).ToList(), tolerance),
                _ => ManualRoomGeometryResult.Refuse("不支持的图元类型"),
            };
        }
        else if (entities.Count == 4 && entities.All(e => e is Line))
        {
            geo = ManualRoomGeometry.FromQuad(entities.Cast<Line>().Select(Seg).ToList(), tolerance);
        }
        else
        {
            return ManualRoomMakeResult.Fail("不支持的图元类型（需 1 个闭合多段线/圆/线，或 4 条线）");
        }
        if (!geo.Ok) return ManualRoomMakeResult.Fail(geo.Reason);

        IReadOnlyList<double> norm = PolygonNormalizer.Normalize(geo.Polygon!);
        string hash = PolygonNormalizer.Hash(geo.Polygon!);
        double area = Math.Abs(ManualRoomGeometry.SignedArea(geo.Polygon!)) / 1e6;
        bool axis = ManualRoomGeometry.IsAxisAligned(norm);
        InscribeRect? rect = axis ? RoomReconstructor.LargestInscribedRect(norm) : null;
        var flags = axis ? RoomCandidateFlags.None : RoomCandidateFlags.Rotated;
        var existing = overlay.RoomCandidates.FirstOrDefault(c => c.PolygonHash == hash);
        string id = existing?.Id ?? "room-manual-" + hash[..8];
        var cand = new RoomCandidate(id, string.IsNullOrWhiteSpace(name) ? null : name, sheetId,
            norm, rect, area, 1.0, Provenance.HumanConfirmed, handles.ToList(), flags, hash,
            false, null, null, false);
        overlay.UpsertRoomCandidate(cand);
        return ManualRoomMakeResult.Success(cand);
    }

    private static Entity? FindModelEntity(DrawingSession session, string raw)
    {
        string hex = raw.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        hex = hex.ToUpperInvariant();
        if (hex.Length == 0) return null;
        Entity? hit = session.Doc.Entities.FirstOrDefault(e =>
            string.Equals(e.Handle.ToString(), hex, StringComparison.OrdinalIgnoreCase));
        if (hit is not null) return hit;
        if (ulong.TryParse(hex, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out ulong dec))
        {
            string asHex = dec.ToString("X");
            hit = session.Doc.Entities.FirstOrDefault(e =>
                string.Equals(e.Handle.ToString(), asHex, StringComparison.OrdinalIgnoreCase));
        }
        return hit;
    }

    private static List<double> VerticesOf(LwPolyline pl)
    {
        var flat = new List<double>(pl.Vertices.Count * 2);
        foreach (var v in pl.Vertices) { flat.Add(v.Location.X); flat.Add(v.Location.Y); }
        return flat;
    }

    private static LineSeg Seg(Line l) => new(l.StartPoint.X, l.StartPoint.Y, l.EndPoint.X, l.EndPoint.Y);
}
```

（`RoomConfirmation` 链零改动：候选落 overlay 后 `semantic rooms`/`/rooms`/Tab 自动可见；确认走 `RoomConfirmationService.Confirm`。）


- [ ] **Step 4: 跑绿**：`dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ManualRoomServiceTests" --nologo -v q` → 6/6 PASS。
- [ ] **Step 5: 变异自检**（例：去重时 `PolygonHash` 比较改为 `Id` → `SameGeometryAsScanCandidate` 必红；还原）。
- [ ] **Step 6: 提交**：`git add ...` + `git commit -m "feat(room): ManualRoomService——人工几何构候选/同哈希去重/幂等（字段按 spec §4）"`

---

### Task 4: CLI — `semantic make-room`

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.MakeRoom.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（semantic 分发 switch 加 `"make-room"`；`UnknownSemanticSubcommand` 可用列表加 `make-room`）
- Test: `tests/CadAgent.Cli.Tests/SemanticMakeRoomTests.cs`

**Interfaces:**
- Consumes: `ManualRoomService.Create`（T3）、`OpenAudit/Identity/LoadOrReject/SemanticOverlayPath/SemanticJsonOpts/RequireOption/GetOption`（CommandRouter 既有，镜像 `SemanticConfirmRoom` `src/CadAgent.Cli/CommandRouter.Rooms.cs:107`）。
- Produces: 子命令 `semantic make-room --drawing <p> --handles <h1[,h2,..]> [--name <n>] [--tolerance <t>]`；成功 stdout JSON `{id,name,areaM2,polygonHash}` exit 0；失败 stderr `设为房间失败: <reason>` exit 1；审计 `source="semantic"`、`kind="manual-room-created"`（params `{id,name,polygonHash,areaM2,handles}`）/`"manual-room-rejected"`（params `{handles,reason}`）。

- [ ] **Step 1: 写失败测试**（构造临时项目目录 + 夹具 DXF（同 T3 的闭合 LwPolyline）+ 调 CommandRouter 入口；镜像 `tests/CadAgent.Cli.Tests/` 既有 `semantic` 子命令测试的调用方式——找既有 `ConfirmRoom` 测试对照其 `CommandRouter.Run` 调用形态，保持同形）

```csharp
// 要点断言（测试名即契约）：
// [Fact] MakeRoom_ClosedPolyline_Ok_ReceiptAndOverlayAndAudit()
//   exit 0；stdout JSON 含 room-manual- 前缀 id / areaM2=20 / polygonHash；
//   .cadagent/semantic.json 里有该候选（Confirmed=false）；
//   审计含 manual-room-created 行。
// [Fact] MakeRoom_UnknownHandle_Exit1_StderrAndRejectedAudit()
//   exit 1；stderr 含 设为房间失败 与 不支持的图元类型；审计含 manual-room-rejected。
// [Fact] MakeRoom_Tolerance_ParseInvariant()
//   --tolerance 5 → 成功路径仍过；--tolerance abc → exit 1 明文（容差非法）。
```

- [ ] **Step 2: 跑红**。
- [ ] **Step 3: 实现**（骨架，镜像 `SemanticConfirmRoom` 的审计先行/落盘先于审计）：

```csharp
// src/CadAgent.Cli/CommandRouter.MakeRoom.cs
namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>semantic make-room：选中封闭图形 → 人工房间候选（待确认，spec §2.1/§5）。</summary>
    private static int SemanticMakeRoom(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string drawingPath = RequireOption(args, "--drawing");
        string handlesRaw = RequireOption(args, "--handles");
        string? name = GetOption(args, "--name");
        double tolerance = 10;
        if (GetOption(args, "--tolerance") is string ts
            && (!double.TryParse(ts, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out tolerance)
                || !(tolerance > 0) || !double.IsFinite(tolerance)))
        {
            stderr.WriteLine($"容差非法: {ts}（需 > 0 的数值）");
            return 1;
        }
        var handles = handlesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;
        var drawing = LoadOrReject(() => DrawingSession.Load(drawingPath), drawingPath, session, audit, op, stderr);
        if (drawing is null) return 1;
        string hash = drawing.ComputeHash();
        string? sheetId = drawing.Sheets.FirstOrDefault()?.SheetId;
        var r = CadAgent.Data.Semantic.ManualRoomService.Create(overlay, drawing, handles, name, tolerance, sheetId);
        void Audit(string kind, object payload) =>
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "semantic", kind, r.Candidate?.Id ?? handlesRaw, JsonSerializer.Serialize(payload), hash, hash, "", ""));
        if (!r.Ok)
        {
            Audit("manual-room-rejected", new { handles, reason = r.Error });
            stderr.WriteLine("设为房间失败: " + r.Error);
            return 1;
        }
        overlay.Save(overlayPath); // 落盘先于审计
        Audit("manual-room-created", new
        {
            id = r.Candidate!.Id, name = r.Candidate.Name, polygonHash = r.Candidate.PolygonHash,
            areaM2 = r.Candidate.AreaM2, handles,
        });
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            id = r.Candidate.Id, name = r.Candidate.Name, areaM2 = r.Candidate.AreaM2,
            polygonHash = r.Candidate.PolygonHash,
        }, SemanticJsonOpts));
        return 0;
    }
}
```

分发（`CommandRouter.cs` semantic switch）：`"make-room" => SemanticMakeRoom(args, agentDir, session, stdout, stderr),`；`UnknownSemanticSubcommand` 文案加 `|make-room`。（既有测试若钉了该文案逐字，同步更新并说明。）

- [ ] **Step 4: 跑绿**：`dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~MakeRoom" --nologo -v q`。
- [ ] **Step 5: 提交**：`feat(cli): semantic make-room——人工房间候选子命令（落盘先于审计）`

---

### Task 5: View — GUI 绘图工具（矩形 / 多段线）

**Files:**
- Modify: `src/CadAgent.View/ViewModels/EditViewModel.cs`（`EditTool` 枚举 :13；新 `DrawRectAsync/DrawPolylineAsync`；`KindFor` :433）
- Modify: `src/CadAgent.View/MainWindow.cs`（工具条 `Tool(...)` 两枚；`OnCanvasToolClick` :3227 两 case；`SetActiveTool` :2925 清多段线缓冲）
- Test: `tests/CadAgent.View.Tests/EditToolPolylineTests.cs`（新；headless 夹具镜像 `MainWindowHeadlessTests` 的 `DxfFixture`+`MainWindow` 构造）

**Interfaces:**
- Consumes: `EditViewModel.ApplyAsync(EditTool, JsonElement)`（:97 同形）、`RunEditAsync`、`TryPointTarget`、`Canvas.PendingPoint/SetPendingPoint/Scale/Options.Interaction.PickTolerancePx`、`_editBusy` 闸（既有）。
- Produces: `EditTool.Rect/Polyline`；`DrawRectAsync(x1,y1,x2,y2, layer?, space?, layout?)`；`DrawPolylineAsync(points, layer?, space?, layout?)`；UI 工具「矩形」「多段线」（多段线：逐点点击、点回首点闭环收尾、切工具清缓冲）。

- [ ] **Step 1: 写失败测试**

```csharp
// tests/CadAgent.View.Tests/EditToolPolylineTests.cs —— 夹具同 MainWindowHeadlessTests：
// temp 项目 + audit.db + DxfFixture.CreateTempDxf(一条线) + MainViewModel + MainWindow(vm, identity, gate, planVm)
// [AvaloniaFact] DrawRect_TwoClicks_AddsClosedLwPolyline()
//   window.LeftTabs!.SelectedIndex = 0?（工具栏常驻即可）；SetActiveTool(Rect) 等价于点「矩形」按钮：
//   调 window.Canvas.ToolClickHandler!(200, 300) + (5200, 4300) 两击
//   → 等 _editBusy 释（轮询 window 既有等待助手/Dispatcher.UIThread.RunJobs）
//   → _session.Doc.Entities.OfType<LwPolyline>().Single().IsClosed == true 且 4 顶点；
//     审计含 view-edit 与新 tx（既有 tx 断言口径）。
// [AvaloniaFact] DrawRect_ZeroHeight_RefusedWithMessage()：两击同 y → 无新实体 + 错误行文本含 宽高不能为 0。
// [AvaloniaFact] Polyline_ClicksThenCloseAtFirstPoint_AddsClosed()
//   3 次普通点击 + 第 4 次点回首点（容差内）→ 成 3 顶点闭合多段线（或 4 次普通点+回点）。
// [AvaloniaFact] Polyline_TwoPointsOnly_NoEntity_NoTx()
//   2 次点击后切工具（SetActiveTool(Select) 等价）→ 无实体新增、无 tx。
```

- [ ] **Step 2: 跑红**。
- [ ] **Step 3: 实现**

```csharp
// EditViewModel.cs
public enum EditTool { Select, Line, Text, Move, Delete, ChangeLayer, InsertBlock, SetText, Rect, Polyline }

public Task<EditResult> DrawRectAsync(double x1, double y1, double x2, double y2,
    string? layer = null, string? space = null, string? layout = null)
{
    if (x1 == x2 || y1 == y2)
        return Task.FromResult(new EditResult(false, "", "矩形宽高不能为 0"));
    var args = new Dictionary<string, object?>
    {
        ["points"] = new[] { x1, y1, x2, y1, x2, y2, x1, y2 },
        ["closed"] = true, ["layer"] = layer,
    };
    AddSpace(args, space, layout);
    return ApplyAsync(EditTool.Rect, JsonSerializer.SerializeToElement(args));
}

public Task<EditResult> DrawPolylineAsync(IReadOnlyList<double> points,
    string? layer = null, string? space = null, string? layout = null)
{
    if (points.Count < 6 || points.Count % 2 != 0)
        return Task.FromResult(new EditResult(false, "", "多段线至少 3 个点且坐标为偶数个"));
    var args = new Dictionary<string, object?> { ["points"] = points, ["closed"] = true, ["layer"] = layer };
    AddSpace(args, space, layout);
    return ApplyAsync(EditTool.Polyline, JsonSerializer.SerializeToElement(args));
}

private static string KindFor(EditTool tool) => tool switch
{
    // …既有分支不变…
    EditTool.Rect => "add-polyline",
    EditTool.Polyline => "add-polyline",
    _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, "未知编辑工具")
};
```

```csharp
// MainWindow.cs 工具条（Tool(...) 定义处之后）：
Tool("矩形", EditTool.Rect, "画矩形：两击对角点 → 闭合多段线（经审计管线，Yellow 图拦）");
Tool("多段线", EditTool.Polyline, "画闭合多段线：逐点点击，点回首点成环收尾（模型空间）");

// 字段：private readonly List<(double X, double Y)> _polyPoints = new();
// SetActiveTool 开头：_polyPoints.Clear(); if (Canvas is not null) Canvas.SetPendingPoint(null);

// OnCanvasToolClick switch 追加：
case EditTool.Rect:
{
    if (Canvas.PendingPoint is (double x1, double y1))
    {
        if (!TryPointTarget(x1, y1, out PointTarget t1) || !TryPointTarget(wx, wy, out PointTarget t2))
        { Canvas.SetPendingPoint(null); return true; }
        Canvas.SetPendingPoint(null);
        if (t1.Intent != t2.Intent) { SetEditError(CrossSpaceMessage); return true; }
        _ = RunEditAsync(() => t1.Intent == EditSpaceIntent.Paper
            ? Edit.DrawRectAsync(t1.X, t1.Y, t2.X, t2.Y, space: PaperSpace, layout: _currentLayoutName)
            : Edit.DrawRectAsync(t1.X, t1.Y, t2.X, t2.Y));
    }
    else if (TryPointTarget(wx, wy, out _)) Canvas.SetPendingPoint((wx, wy));
    return true;
}
case EditTool.Polyline:
{
    if (!TryPointTarget(wx, wy, out PointTarget ptp)) return true;
    if (ptp.Intent != EditSpaceIntent.Model) { SetEditError("多段线工具仅支持模型空间"); return true; }
    double closeTol = Canvas.Options.Interaction.PickTolerancePx / Math.Max(Canvas.Scale, 1e-9);
    if (_polyPoints.Count >= 3 && Math.Sqrt((wx - _polyPoints[0].X) * (wx - _polyPoints[0].X)
        + (wy - _polyPoints[0].Y) * (wy - _polyPoints[0].Y)) <= closeTol)
    {
        var flat = new List<double>(_polyPoints.Count * 2);
        foreach (var (px, py) in _polyPoints) { flat.Add(px); flat.Add(py); }
        _polyPoints.Clear();
        Canvas.SetPendingPoint(null);
        _ = RunEditAsync(() => Edit.DrawPolylineAsync(flat));
        return true;
    }
    _polyPoints.Add((wx, wy));
    Canvas.SetPendingPoint((wx, wy));
    return true;
}
```

（`EditSpaceIntent.Model` 若枚举名不同按 `TryPointTarget` 既有分支的实际枚举调整——`OnCanvasToolClick` Line 分支同名处可查。）

- [ ] **Step 4: 跑绿**：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~EditToolPolylineTests" --nologo -v q` → 4/4 PASS。
- [ ] **Step 5: 提交**：`feat(view): GUI 矩形/封闭多段线绘图工具——add-polyline 走既有写图闸（Yellow 拦）`

---

### Task 6: View — 房间候选 Tab「从选中图形设为房间」

**Files:**
- Modify: `src/CadAgent.View/MainWindow.cs`（房间候选 Tab 构建块 :1144-1215：加名字框 + 按钮 + `TryMakeRoomFromSelection`）
- Test: `tests/CadAgent.View.Tests/MainWindowHeadlessTests.cs`（追加；或新 `MakeRoomUiTests.cs` 镜像其夹具）

**Interfaces:**
- Consumes: `ManualRoomService.Create`（T3）、`Canvas.SelectedHandle`、`_roomOverlay/_roomOverlayPath/_writeAudit/_auditIdentity`（Tab 构建块既有）、`RoomCandidateViewModel.Refresh()`、`SetRoomOverlayError(string?)`（既有错误行）。
- Produces: `MainWindow.TryMakeRoomFromSelection()`（按钮 Click 调用；可 headless 直调）→ `EditResult` 风格 `bool`；名字输入框 `RoomNameInput`；按钮 `MakeRoomButton`（Content「从选中图形设为房间」）。

- [ ] **Step 1: 写失败测试**（夹具：DXF 含闭合 LwPolyline（ROOM-A 层）+ MainWindow；选中需走画布：先 `ToolClickHandler` 以 Select 模式点击该多段线所在坐标命中（利用其顶点中点附近世界坐标；如命中不可控，测试允许直接驱动 `Canvas` 选择状态——以既有 headless 用例的画布点选先例为准）；候选断言走 `window.RoomCandidates!.Rows`）

```csharp
// [AvaloniaFact] MakeRoomButton_FromSelectedPolyline_AddsPendingCandidate()
//   选中闭合多段线 → RoomNameInput.Text = "商铺" → 调 window.TryMakeRoomFromSelection()
//   → 返回 true；RoomCandidates.Rows 出现一行（Name=商铺、AreaText 含 20.0、StateText 含 待确认）；
//   .cadagent/semantic.json 落盘该候选（Confirmed=false）；审计含 manual-room-created。
// [AvaloniaFact] MakeRoomButton_NoSelection_RefusesWithMessage()
//   未选中 → 返回 false；错误行文本含 请先在画布选中图形；无候选、无审计创建行。
// [AvaloniaFact] MakeRoomButton_ThenConfirm_RoomAnnotationVisibleToQuery()
//   建候选后：RoomCandidates ConfirmCommand（选中该行）→ Confirmed true → 审计 room-confirmed。
```

- [ ] **Step 2: 跑红**。
- [ ] **Step 3: 实现**（Tab 构建块内，`roomList` 之前/之后均可）：

```csharp
var roomNameInput = new TextBox
{
    Watermark = "房间名（可留空）", Margin = new Thickness(4, 2)
};
RoomNameInput = roomNameInput;
var makeRoom = new Button { Content = "从选中图形设为房间", Margin = new Thickness(4, 2) };
makeRoom.Click += (_, _) => TryMakeRoomFromSelection();
MakeRoomButton = makeRoom;
var makeRoomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
makeRoomRow.Children.Add(makeRoom);
makeRoomRow.Children.Add(roomNameInput);
// 放入房间候选 Tab 面板（与既有 roomOverlayToggles 同层容器内）。

// MainWindow 方法：
internal bool TryMakeRoomFromSelection()
{
    if (Canvas?.SelectedHandle is not string handle)
    {
        SetRoomOverlayError("请先在画布选中图形（闭合多段线 / 圆 / 矩形的一条边）");
        return false;
    }
    try
    {
        var op = _auditIdentity?.Current ?? new OperatorIdentity("unknown", Role.Draw);
        string? sheetId = (Canvas.CurrentSheetId) ?? null; // 若 Canvas 无此属性则传 null（spec §4：无则 null）
        var r = CadAgent.Data.Semantic.ManualRoomService.Create(
            _roomOverlay!, _mainViewModel.Session, new[] { handle }, RoomNameInput?.Text, 10, sheetId);
        void Audit(string kind, object payload) => _writeAudit?.Append(new AuditEntry(
            DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), "view-room",
            "view-room", kind, handle, JsonSerializer.Serialize(payload), "", "", "", ""));
        if (!r.Ok)
        {
            Audit("manual-room-rejected", new { handle, reason = r.Error });
            SetRoomOverlayError(r.Error);
            return false;
        }
        _roomOverlay!.Save(_roomOverlayPath); // 落盘先于审计
        Audit("manual-room-created", new
        {
            id = r.Candidate!.Id, name = r.Candidate.Name, polygonHash = r.Candidate.PolygonHash,
            areaM2 = r.Candidate.AreaM2, handle,
        });
        RoomCandidates!.Refresh();
        SetRoomOverlayError(null);
        return true;
    }
    catch (Exception ex) { SetRoomOverlayError(ex.Message); return false; }
}
```

（`_mainViewModel.Session` 的字段名以 MainWindow 现有成员为准——Tab 构建块里 `SafeDrawingHash(vm)` 的 `vm` 即 `MainViewModel`；字段名实现时对齐。`Role` 枚举/ `OperatorIdentity` 按既有 using 补齐。）

- [ ] **Step 4: 跑绿**：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~MakeRoom" --nologo -v q` → 3/3 PASS；再跑整程序集回归（既有 786 用例基线全绿）。
- [ ] **Step 5: 提交**：`feat(view): 房间候选 Tab「从选中图形设为房间」——ManualRoomService 同入口，落盘先于审计`

---

### Task 7: 真机复验（16#1116_t3）+ 证据归档

**Files:**
- Evidence: `outputs/chat-dialog-acceptance/live-20261225/`（追加手册/截图，不入 git）
- Modify（如需）：`docs/verification/manual-room-acceptance.md`（新建，简短收口记录）

**Interfaces:** 无代码接口——全链真机走查。

- [ ] **Step 1:** 重建：`dotnet build src/CadAgent.Cli/CadAgent.Cli.csproj -v q` 与 View 同。
- [ ] **Step 2:** 新副本：`cp "E:/随机任务 ·Qoder·/outputs/tarch-elec/16#1116_t3.dwg" outputs/chat-dialog-acceptance/live-20261225/work/16#1116_t3_v2.dwg`（原件只读）。
- [ ] **Step 3:** CLI 基线（Green 放行）：`semantic scan --drawing <v2>` → `semantic make-room --drawing <v2> --handles <闭合多段线句柄> --name 商铺`（先用 CLI `run` 矩形计划或画入闭合多段线作几何源——注意本切片后可用 GUI 画，CLI 复验用既有 `run` 计划）→ `semantic rooms` 见候选（待确认）→ `confirm-room --id room-manual-… --drawing <v2>` → 确认成功。
- [ ] **Step 4:** GUI 端到端（含新工具）：起 GUI 于 v2 → 「矩形」两击画 4000×3000 → Select 选矩形一条边 → 房间候选 Tab 填名点「从选中图形设为房间」→ 候选出行（待确认）→ 确认 → 对话 `/rooms` 出该房间 → 对话布灯意图（`layout-lighting` 过闸）→ 确认执行 → 回执 tx + 画布增量 + 工作副本内灯具块实数。
- [ ] **Step 5:** 截图×N + 会话/审计截取落 `live-20261225/`；把「设为房间→确认→布灯」链路写进 `item1-写图线.md` 附录。
- [ ] **Step 6:** 收尾：关 GUI（`Stop-Process -Name CadAgent.View`）、盘点 acad.exe 只留用户实例、`git status` 干净。

---

## Self-Review 备注

- Spec 覆盖：§2.1→T4、§2.2→T6、§2.3→T2+T5、§3→T1、§4→T3、§5→T3/T4/T6、§6→零改动（T7 真机复验）、§7→T1/T4、§8→各任务测试+T7。无缺口。
- 命名一致：`ManualRoomGeometry`/`ManualRoomMakeResult`（T3 返回类型——T4/T6 调用处同型）/`AddPolylineHandler`/`ManualRoomService.Create` 全计划同名。
- 待实现时对齐的既有成员名（已在步骤内标注）：`EditSpaceIntent` 枚举名、`MainWindow` 里 `MainViewModel` 字段名、`Canvas` 是否有 `CurrentSheetId`（无则 sheetId 传 null）。
