# 天正深读生产接线（切片 #2）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把天正深读（COM 读参 + .NET 桥炸开）的产物变成可消费的墙体几何、房间候选与障碍集，并让深读成为扫描流程的默认步骤（带人工授权门禁与诚实降级）。

**Architecture:** Core 只放契约记录与两张 overlay 并列表；Data/Semantic 放四个纯函数模块（`WallGeometryBuilder` / `RoomReconstructor` / `ObstacleCollector` / `DeepReadPolicy`）；Cli 负责 COM/桥编排、审计与 stdout 加性键；View 只做只读叠加与人工确认。房间候选置信度上限 0.75，低于闸口 0.8，因此“人工确认”是结构性保证而非文档约定。

**Tech Stack:** .NET 8 / C#、ACadSharp 3.8.35（pinned）、xUnit + SkippableFact、Avalonia（View）、AutoCAD 2014 COM + T20 电气 V5.0 .NET 桥、中望 CAD 2025 COM。

**Spec:** `docs/superpowers/specs/2026-12-12-tarch-deepread-production-wiring-design.md`

## Global Constraints

- 不新建项目、不新增 NuGet 依赖；ACadSharp 保持 3.8.35。
- 一切加性：overlay JSON 字段、stdout 键、审计 kind 只增不改；`--no-deep` 与不带新参数时既有输出逐字不变。
- 房间候选置信度**上限 0.75**；未确认候选不得被任何写入型 handler 消费。
- 只支持轴对齐房间；旋转房间 `InscribeRect=null` + `Rotated`，不近似。
- 深读**不改变准入等级**（census 仍判 Yellow），只逐实体松绑。
- 空读 ≠ 不存在：COM 空读不得据此判定“无墙/无房间”。
- 退出码：理解侧降级 = 0；确认/写入失败 = 1；未执行 = 2；非法输入 = 3。skip 不得计作 pass。
- 真实图纸、标本、overlay、`audit.db`、报告不入 git、不上传；证据只写 `outputs/...` 相对路径。
- 提交署名用环境变量，不改 git config：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`。
- `dotnet test` 一次只传一个项目（多项目会 MSB1008 不运行）；全 sln 门禁连续两轮 0 失败，超时 ≥30 min。
- push / 更新 PR / 合并分别等用户显式授权，本计划不含任何推送步骤。
- COM `SaveAs` 与桥通道路径一律绝对化（相对路径实测 `E_FAIL`）。

## File Structure

| 文件 | 职责 |
|---|---|
| `src/CadAgent.Core/RoomModel.cs`（新） | `WallSegment`/`InscribeRect`/`RoomCandidate`/`RoomCandidateFlags`/`ObstacleItem`/`ObstacleSource`/`WallSource`/`ClearanceRule` 契约记录 |
| `src/CadAgent.Core/PolygonNormalizer.cs`（新） | 多边形归一（量化/去重/起点/方向）与 `PolygonHash`，保证同图同值 |
| `src/CadAgent.Core/SemanticOverlay.cs`（改） | 新增 `RoomCandidates`、`Obstacles` 两表 + `Load` 空归一 + `UpsertRoomCandidate` |
| `src/CadAgent.Core/Skills/SkillPackage.cs`（改） | 可选 `rooms.yaml` → `RoomNames`（strict，空/重复拒绝） |
| `src/CadAgent.Data/Semantic/RoomNameLexicon.cs`（新） | 内置默认房名词表 + skill 词表并集（Ordinal 去重） |
| `src/CadAgent.Data/Semantic/RoomDetector.cs`（改） | 词表参数化（可选参，旧调用逐字兼容） |
| `src/CadAgent.Data/Semantic/WallGeometryBuilder.cs`（新） | 三源收敛成 `WallSegment`，冲突置 `SourceConflict` |
| `src/CadAgent.Data/Semantic/RoomReconstructor.cs`（新） | noding → 闭合环 → 房名归属 → 多边形/内接矩形/Flags/置信度 |
| `src/CadAgent.Data/Semantic/ObstacleCollector.cs`（新） | 障碍集（含 `GeometryAvailable=false` 语义） |
| `src/CadAgent.Data/Semantic/DeepReadPolicy.cs`（新） | 纯函数判定是否深读、跳过原因与指引 |
| `src/CadAgent.Cli/CommandRouter.DeepRead.cs`（新） | 默认自动化编排、前置检查、授权门禁、审计、stdout 加性键 |
| `src/CadAgent.Cli/CommandRouter.Rooms.cs`（新） | `semantic rooms` / `semantic confirm-room` |
| `src/CadAgent.Cli/CommandRouter.cs`（改） | scan 流程接入编排；子命令路由 |
| `src/CadAgent.View/ViewModels/RoomCandidateViewModel.cs`（新） | 候选列表、确认/驳回、stale 徽章、定位 |
| `src/CadAgent.View/ViewModels/CanvasViewModel.cs`（改） | `RoomOverlays`/`ObstacleOverlays` 只读叠加 + 冲突叠加扩展点 |
| `src/CadAgent.View/Controls/DrawingCanvas.cs`（改） | 叠加绘制（恒定设备像素线宽，不参与命中/包围盒） |
| `docs/verification/tarch-deepread-protocol.md`（新） | 真机与标本验收协议、前置检查清单、逐图记录口径 |

---

### Task 1: Core 契约记录、多边形归一与 overlay 两张表

**Files:**
- Create: `src/CadAgent.Core/RoomModel.cs`
- Create: `src/CadAgent.Core/PolygonNormalizer.cs`
- Modify: `src/CadAgent.Core/SemanticOverlay.cs`
- Test: `tests/CadAgent.Core.Tests/PolygonNormalizerTests.cs`
- Test: `tests/CadAgent.Core.Tests/SemanticOverlayRoomTablesTests.cs`

**Interfaces:**
- Consumes: 既有 `SemanticClass`、`Provenance`（`src/CadAgent.Core/SemanticModel.cs`）、`RuleForce`（`src/CadAgent.Core/Rules/RuleModel.cs`）。**不新增 `Provenance` 成员，不扩 `SemanticClass`。**
- Produces（后续任务逐字依赖这些签名）:
  - `enum WallSource { ExplodeCenterline, NativeParams, LayerConvention }`
  - `record WallSegment(string Handle, double X1, double Y1, double X2, double Y2, double TotalWidth, double? Height, bool IsArc, WallSource Source, string? SheetId, bool SourceConflict)`
  - `record InscribeRect(double X, double Y, double Width, double Depth)`
  - `[Flags] enum RoomCandidateFlags { None=0, Assumed=1, Rotated=2, Unassigned=4, SourceConflict=8, AreaMismatch=16 }`
  - `record RoomCandidate(string Id, string? Name, string? SheetId, IReadOnlyList<double> Polygon, InscribeRect? InscribeRect, double AreaM2, double Confidence, Provenance Provenance, IReadOnlyList<string> EvidenceHandles, RoomCandidateFlags Flags, string PolygonHash, bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs)`
  - `enum ObstacleSource { Native, Explode, LayerConvention, BlockFingerprint }`
  - `record ObstacleItem(string Handle, SemanticClass Class, string Kind, double[]? Bbox, IReadOnlyList<double>? Outline, ObstacleSource Source, string? SheetId, bool GeometryAvailable)`
  - `record ClearanceRule(SemanticClass Class, string Kind, double MinDistanceMm, string Standard, string Clause, RuleForce Force)`
  - `static class PolygonNormalizer { static IReadOnlyList<double> Normalize(IReadOnlyList<double> poly); static string Hash(IReadOnlyList<double> poly); }`
  - `SemanticOverlay.RoomCandidates` / `SemanticOverlay.Obstacles`（`List<T>`）/ `UpsertRoomCandidate(RoomCandidate)` / `UpsertObstacle(ObstacleItem)`

- [ ] **Step 1: 写失败测试（多边形归一与哈希可复现）**

`tests/CadAgent.Core.Tests/PolygonNormalizerTests.cs`:

```csharp
using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#2 T1：多边形归一——量化 1e-6、去连续重复点、起点取字典序最小、方向统一顺时针；
/// 哈希对顶点循环移位与反向遍历不变（同图同值），对 1e-6 以上变化敏感。</summary>
public class PolygonNormalizerTests
{
    private static double[] Sq(double x0, double y0, double s) =>
        new[] { x0, y0, x0 + s, y0, x0 + s, y0 + s, x0, y0 + s };

    [Fact]
    public void Hash_RotatedAndReversedSamePolygon_IsEqual()
    {
        var a = PolygonNormalizer.Hash(Sq(0, 0, 1000));
        // 循环移位：从第二个顶点起，末尾补回第一个点
        var shifted = new[] { 1000d, 0, 1000, 1000, 0, 1000, 0, 0 };
        // 反向遍历（逆时针 → 归一后应翻回顺时针）
        var reversed = new[] { 0d, 0, 0, 1000, 1000, 1000, 1000, 0 };
        Assert.Equal(a, PolygonNormalizer.Hash(shifted));
        Assert.Equal(a, PolygonNormalizer.Hash(reversed));
    }

    [Fact]
    public void Normalize_QuantizesBelowOneMicronAndDropsConsecutiveDuplicates()
    {
        var poly = new[] { 0d, 0, 1000.0000001, 0, 1000.0000002, 0, 1000d, 1000, 0, 1000 };
        var n = PolygonNormalizer.Normalize(poly);
        Assert.Equal(8, n.Count);              // 三个近重复点收敛为一个
        Assert.Equal(1000d, n[2]);             // 量化到 1e-6 网格
    }

    [Fact]
    public void Hash_ChangeBeyondQuantum_Changes()
    {
        Assert.NotEqual(PolygonNormalizer.Hash(Sq(0, 0, 1000)),
                        PolygonNormalizer.Hash(Sq(0, 0, 1000.001)));
    }

    [Fact]
    public void Normalize_DegeneratePolygon_Throws()
    {
        Assert.Throws<ArgumentException>(() => PolygonNormalizer.Normalize(new[] { 0d, 0 }));
        Assert.Throws<ArgumentException>(() => PolygonNormalizer.Normalize(new[] { 0d, 0, 0, 1e-9 }));
        Assert.Throws<ArgumentException>(() => PolygonNormalizer.Normalize(new double[] { }));
    }

    [Fact]
    public void Normalize_NonFinite_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            PolygonNormalizer.Normalize(new[] { 0d, 0, double.NaN, 0, 10d, 10, 0, 10 }));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~PolygonNormalizerTests"`
Expected: 编译失败（`PolygonNormalizer` 不存在）——这就是 RED。

- [ ] **Step 3: 写实现**

`src/CadAgent.Core/PolygonNormalizer.cs`:

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CadAgent.Core;

/// <summary>
/// 房间多边形归一与哈希（切片#2 spec §7）：量化 1e-6 → 去连续重复点 → 起点取字典序最小顶点
/// → 方向统一顺时针。目的：同一房间的顶点循环移位/反向遍历必须得到同一个 PolygonHash，
/// 否则确认状态会在重扫后被误判为 stale。
/// </summary>
public static class PolygonNormalizer
{
    public const double Quantum = 1e-6;

    /// <summary>归一为 [x1,y1,x2,y2,…]（首尾不重复）。少于 3 个有效顶点或非有限 → ArgumentException。</summary>
    public static IReadOnlyList<double> Normalize(IReadOnlyList<double> poly)
    {
        if (poly is null) throw new ArgumentNullException(nameof(poly));
        if (poly.Count < 6 || poly.Count % 2 != 0)
            throw new ArgumentException($"多边形顶点数非法: {poly.Count}（须 ≥3 点且为偶数个分量）", nameof(poly));

        var pts = new List<(long X, long Y)>(poly.Count / 2);
        for (int i = 0; i < poly.Count; i += 2)
        {
            double x = poly[i], y = poly[i + 1];
            if (!double.IsFinite(x) || !double.IsFinite(y))
                throw new ArgumentException($"多边形含非有限分量: ({x}, {y})", nameof(poly));
            long qx = (long)Math.Round(x / Quantum, MidpointRounding.AwayFromZero);
            long qy = (long)Math.Round(y / Quantum, MidpointRounding.AwayFromZero);
            if (pts.Count > 0 && pts[^1] == (qx, qy)) continue;   // 连续重复点
            pts.Add((qx, qy));
        }
        if (pts.Count > 1 && pts[0] == pts[^1]) pts.RemoveAt(pts.Count - 1);  // 显式闭合点
        if (pts.Count < 3)
            throw new ArgumentException($"量化后有效顶点不足 3 个（{pts.Count}）——退化多边形", nameof(poly));

        // 有向面积（正值=逆时针）；统一为顺时针，使反向遍历归一到同一序列
        double area2 = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i]; var q = pts[(i + 1) % pts.Count];
            area2 += (double)p.X * q.Y - (double)q.X * p.Y;
        }
        if (area2 > 0) pts.Reverse();

        int start = 0;
        for (int i = 1; i < pts.Count; i++)
            if (pts[i].X < pts[start].X || (pts[i].X == pts[start].X && pts[i].Y < pts[start].Y)) start = i;
        if (start != 0) pts = Enumerable.Range(0, pts.Count).Select(k => pts[(start + k) % pts.Count]).ToList();

        var outList = new List<double>(pts.Count * 2);
        foreach (var p in pts) { outList.Add(p.X * Quantum); outList.Add(p.Y * Quantum); }
        return outList;
    }

    /// <summary>归一后按量化整数（InvariantCulture）串接取 SHA-256 十六进制小写；退化/非有限 → ArgumentException。</summary>
    public static string Hash(IReadOnlyList<double> poly)
    {
        var n = Normalize(poly);
        var sb = new StringBuilder(n.Count * 24);
        for (int i = 0; i < n.Count; i += 2)
        {
            sb.Append(((long)Math.Round(n[i] / Quantum, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture))
              .Append(',')
              .Append(((long)Math.Round(n[i + 1] / Quantum, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture))
              .Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
```

`src/CadAgent.Core/RoomModel.cs`:

```csharp
using CadAgent.Core.Rules;

namespace CadAgent.Core;

/// <summary>墙几何来源（切片#2 spec §7 优先级：ExplodeCenterline &gt; NativeParams &gt; LayerConvention）。</summary>
public enum WallSource { ExplodeCenterline, NativeParams, LayerConvention }

/// <summary>收敛后的墙段：中心线两点 + 总厚 + 高度（不可得为 null）+ 直弧 + 来源 + 幅面 + 是否多源冲突。</summary>
public sealed record WallSegment(
    string Handle, double X1, double Y1, double X2, double Y2,
    double TotalWidth, double? Height, bool IsArc,
    WallSource Source, string? SheetId, bool SourceConflict);

/// <summary>房间内最大内接轴对齐矩形（null = 旋转/退化，禁止自动布灯）。</summary>
public sealed record InscribeRect(double X, double Y, double Width, double Depth);

[Flags]
public enum RoomCandidateFlags
{
    None = 0,
    Assumed = 1,          // 有房名无闭合墙环：禁止自动布灯
    Rotated = 2,          // 非轴对齐：InscribeRect = null
    Unassigned = 4,       // 房名落点不在任何环内：只列证据不归属
    SourceConflict = 8,   // 墙几何多源冲突，已按优先级取一并披露
    AreaMismatch = 16     // 与图面标注面积偏差 > 20%（只披露，不修正几何）
}

/// <summary>
/// 房间候选（overlay-only，不写图纸、不进 DrawingHash）。置信度上限 0.75 &lt; 闸口 0.8 →
/// 必须人工确认（Confirmed=true + ConfirmedBy）才能被写入型 handler 消费。
/// Polygon 为归一后的世界坐标 [x1,y1,…]（首尾不重复）。
/// </summary>
public sealed record RoomCandidate(
    string Id, string? Name, string? SheetId,
    IReadOnlyList<double> Polygon, InscribeRect? InscribeRect,
    double AreaM2, double Confidence, Provenance Provenance,
    IReadOnlyList<string> EvidenceHandles, RoomCandidateFlags Flags, string PolygonHash,
    bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs);

/// <summary>障碍集来源（深读优先，图层约定与块指纹兜底）。</summary>
public enum ObstacleSource { Native, Explode, LayerConvention, BlockFingerprint }

/// <summary>
/// 障碍项。GeometryAvailable=false 表示“存在但不可测”（bbox null/退化）——
/// 消费方必须按障碍处理，不得当作无障碍（反假绿关键口径，spec §11）。
/// </summary>
public sealed record ObstacleItem(
    string Handle, SemanticClass Class, string Kind,
    double[]? Bbox, IReadOnlyList<double>? Outline,
    ObstacleSource Source, string? SheetId, bool GeometryAvailable);

/// <summary>净距规则（院标 skill 提供；#1 消费。无配置 → 内置默认并标 rule-source=builtin-default）。</summary>
public sealed record ClearanceRule(
    SemanticClass Class, string Kind, double MinDistanceMm,
    string Standard, string Clause, RuleForce Force);
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~PolygonNormalizerTests"`
Expected: PASS 5/5。

- [ ] **Step 5: 写 overlay 两张表的失败测试**

`tests/CadAgent.Core.Tests/SemanticOverlayRoomTablesTests.cs`:

```csharp
using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#2 T1：overlay 新增 RoomCandidates/Obstacles 两表——JSON 加性（旧文件无键 → 空表）、
/// Upsert 按 Id/Handle 幂等、Save→Load 往返保留确认状态。</summary>
public class SemanticOverlayRoomTablesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "overlay-rooms-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static RoomCandidate Cand(string id, bool confirmed = false) => new(
        id, "商铺", "S0", new[] { 0d, 0, 4000, 0, 4000, 3000, 0, 3000 },
        new InscribeRect(200, 200, 3600, 2600), 12.0, 0.75, Provenance.GeometryInference,
        new[] { "21E00" }, RoomCandidateFlags.None, PolygonNormalizer.Hash(new[] { 0d, 0, 4000, 0, 4000, 3000, 0, 3000 }),
        confirmed, confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null);

    [Fact]
    public void Load_LegacyJsonWithoutNewTables_YieldsEmptyLists()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        File.WriteAllText(p, "{\"Annotations\":[],\"Mappings\":[],\"Version\":7}");
        var o = SemanticOverlay.Load(p);
        Assert.NotNull(o.RoomCandidates);
        Assert.NotNull(o.Obstacles);
        Assert.Empty(o.RoomCandidates);
        Assert.Empty(o.Obstacles);
        Assert.Equal(7, o.Version);
    }

    [Fact]
    public void Load_ExplicitNullTables_NormalizesToEmpty()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        File.WriteAllText(p, "{\"RoomCandidates\":null,\"Obstacles\":null}");
        var o = SemanticOverlay.Load(p);
        Assert.Empty(o.RoomCandidates);
        Assert.Empty(o.Obstacles);
    }

    [Fact]
    public void UpsertRoomCandidate_SameId_ReplacesAndKeepsSingleRow()
    {
        var o = new SemanticOverlay();
        o.UpsertRoomCandidate(Cand("R1"));
        o.UpsertRoomCandidate(Cand("R1", confirmed: true));
        Assert.Single(o.RoomCandidates);
        Assert.True(o.RoomCandidates[0].Confirmed);
        Assert.Equal("Fake-msn", o.RoomCandidates[0].ConfirmedBy);
    }

    [Fact]
    public void UpsertObstacle_SameHandle_Replaces()
    {
        var o = new SemanticOverlay();
        var item = new ObstacleItem("3F1", SemanticClass.Column, "柱", new[] { 0d, 0, 600, 600 },
            null, ObstacleSource.Native, "S0", true);
        o.UpsertObstacle(item);
        o.UpsertObstacle(item with { GeometryAvailable = false, Bbox = null });
        Assert.Single(o.Obstacles);
        Assert.False(o.Obstacles[0].GeometryAvailable);
    }

    [Fact]
    public void SaveLoad_RoundTrip_PreservesCandidatesAndObstacles()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        var o = new SemanticOverlay();
        o.UpsertRoomCandidate(Cand("R1", confirmed: true));
        o.UpsertObstacle(new ObstacleItem("3F1", SemanticClass.Wall, "墙",
            new[] { 0d, 0, 4000, 240 }, null, ObstacleSource.Explode, "S0", true));
        int v = o.Version;
        o.Save(p);
        var back = SemanticOverlay.Load(p);
        Assert.Equal(v + 1, back.Version);
        Assert.Single(back.RoomCandidates);
        Assert.True(back.RoomCandidates[0].Confirmed);
        Assert.Equal("商铺", back.RoomCandidates[0].Name);
        Assert.Single(back.Obstacles);
        Assert.Equal(SemanticClass.Wall, back.Obstacles[0].Class);
    }
}
```

- [ ] **Step 6: 运行确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~SemanticOverlayRoomTablesTests"`
Expected: 编译失败（`RoomCandidates`/`Obstacles`/`UpsertRoomCandidate`/`UpsertObstacle` 不存在）。

- [ ] **Step 7: 改 `SemanticOverlay`**

在 `src/CadAgent.Core/SemanticOverlay.cs` 的 `BlockDefTdb` 之后追加（沿用既有加性注释口径）：

```csharp
    // 切片#2（spec §6）：房间候选与障碍集两张独立表——overlay-only，不写图纸、不进 DrawingHash。
    // JSON 加性：旧 overlay 无此字段 → null → Load 归一为空 List（消费端免判空）。
    public List<RoomCandidate> RoomCandidates { get; set; } = new();
    public List<ObstacleItem> Obstacles { get; set; } = new();
```

`Load` 内既有三行 `??= new()` 之后追加：

```csharp
        overlay.RoomCandidates ??= new();
        overlay.Obstacles ??= new();
```

在 `UpsertAnnotation` 附近追加两个 Upsert（键分别为 `Id` 与 `Handle`，Ordinal）：

```csharp
    /// <summary>按 Id 幂等替换（确认/驳回/stale 都走这里，保证单行）。</summary>
    public void UpsertRoomCandidate(RoomCandidate c)
    {
        int i = RoomCandidates.FindIndex(x => string.Equals(x.Id, c.Id, StringComparison.Ordinal));
        if (i >= 0) RoomCandidates[i] = c; else RoomCandidates.Add(c);
    }

    /// <summary>按 Handle 幂等替换（重扫整表刷新由调用方先 Clear 再逐条 Upsert）。</summary>
    public void UpsertObstacle(ObstacleItem o)
    {
        int i = Obstacles.FindIndex(x => string.Equals(x.Handle, o.Handle, StringComparison.Ordinal));
        if (i >= 0) Obstacles[i] = o; else Obstacles.Add(o);
    }
```

- [ ] **Step 8: 运行确认通过 + 回归 Core**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj`
Expected: 全绿（新增 10 例），既有 Core 用例 0 失败。

- [ ] **Step 9: 提交**

```bash
git add src/CadAgent.Core/RoomModel.cs src/CadAgent.Core/PolygonNormalizer.cs src/CadAgent.Core/SemanticOverlay.cs tests/CadAgent.Core.Tests/PolygonNormalizerTests.cs tests/CadAgent.Core.Tests/SemanticOverlayRoomTablesTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(core): 房间候选/障碍集契约与 overlay 加性两表"
```

### Task 2: 房名词表 skill 化（`rooms.yaml` + `RoomNameLexicon`）

**Files:**
- Modify: `src/CadAgent.Core/Skills/SkillPackage.cs`（`LoadDirectory` 增可选 `rooms.yaml`；新增 `RoomsFileDto`）
- Create: `src/CadAgent.Data/Semantic/RoomNameLexicon.cs`
- Modify: `src/CadAgent.Data/Semantic/RoomDetector.cs`（词表参数化，删除私有硬编码数组）
- Create: `examples/skills/electrical/rooms.yaml`
- Test: `tests/CadAgent.Core.Tests/SkillLoaderRoomNamesTests.cs`
- Test: `tests/CadAgent.Data.Tests/RoomNameLexiconTests.cs`

**Interfaces:**
- Consumes: `SkillLoader.LoadDirectory(string dir)`、`InvalidSkillException`、YamlDotNet `Deserializer`（camelCase，既有实例复用）。
- Produces:
  - `SkillPackage.RoomNames`（`IReadOnlyList<string>`，无 `rooms.yaml` → 空数组）
  - `static class RoomNameLexicon { static IReadOnlyList<string> Default { get; } static IReadOnlyCollection<string> Resolve(IReadOnlyList<SkillPackage>? packages); }`
  - `RoomDetector.Detect(DrawingSession, SemanticOverlay?, IReadOnlyCollection<string>? roomNames = null)`
  - `RoomDetector.DetectWalked(IReadOnlyList<WalkedEntity>, SemanticOverlay?, IReadOnlyCollection<string>? roomNames = null)`
  - `RoomDetector.AnnotateRoomsWalked(IReadOnlyList<WalkedEntity>, SemanticOverlay, IReadOnlyCollection<string>? roomNames = null)`
  - 词表唯一来源＝`RoomNameLexicon`（不变量 10 单点同源；`RoomDetector` 不得再持有自己的房名数组）

- [ ] **Step 1: 写失败测试（skill 词表加载与 strict 校验）**

`tests/CadAgent.Core.Tests/SkillLoaderRoomNamesTests.cs`:

```csharp
using CadAgent.Core.Skills;

namespace CadAgent.Core.Tests;

/// <summary>切片#2 T2：可选 rooms.yaml —— 无文件→空；空串/重复名→InvalidSkillException（strict parity with aliases.yaml）。</summary>
public class SkillLoaderRoomNamesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "skill-rooms-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private void WriteSkill(string? roomsYaml)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "skill.yaml"),
            "name: test-skill\nversion: 1.0.0\ndiscipline: 电气\ndrawingType: 平面\ndescription: t\n");
        if (roomsYaml is not null) File.WriteAllText(Path.Combine(_dir, "rooms.yaml"), roomsYaml);
    }

    [Fact]
    public void LoadDirectory_NoRoomsFile_YieldsEmpty()
    {
        WriteSkill(null);
        Assert.Empty(SkillLoader.LoadDirectory(_dir).RoomNames);
    }

    [Fact]
    public void LoadDirectory_RoomNames_LoadedInFileOrder()
    {
        WriteSkill("names:\n  - 商铺\n  - 变配电站\n  - 电井\n");
        var pkg = SkillLoader.LoadDirectory(_dir);
        Assert.Equal(new[] { "商铺", "变配电站", "电井" }, pkg.RoomNames);
    }

    [Fact]
    public void LoadDirectory_EmptyOrNullName_Throws()
    {
        WriteSkill("names:\n  - 商铺\n  - \"\"\n");
        Assert.Throws<InvalidSkillException>(() => SkillLoader.LoadDirectory(_dir));
    }

    [Fact]
    public void LoadDirectory_DuplicateName_Throws()
    {
        WriteSkill("names:\n  - 商铺\n  - 商铺\n");
        Assert.Throws<InvalidSkillException>(() => SkillLoader.LoadDirectory(_dir));
    }

    [Fact]
    public void LoadDirectory_NamesNotAList_Throws()
    {
        WriteSkill("names: 商铺\n");
        Assert.Throws<InvalidSkillException>(() => SkillLoader.LoadDirectory(_dir));
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~SkillLoaderRoomNamesTests"`
Expected: 编译失败（`SkillPackage.RoomNames` 不存在）。

- [ ] **Step 3: 实现 `rooms.yaml` 加载**

`src/CadAgent.Core/Skills/SkillPackage.cs`：`SkillPackage` 类内 `Symbols` 之后加

```csharp
    /// <summary>可选 rooms.yaml 的房名词表（切片#2 spec §5）；无文件→空数组。院标可扩，内置默认见 RoomNameLexicon。</summary>
    public IReadOnlyList<string> RoomNames { get; init; } = Array.Empty<string>();
```

`LoadDirectory` 内 `var symbols = ...` 之后加 `var roomNames = LoadRoomNames(Path.Combine(dir, "rooms.yaml"));`，并在返回对象初始化器里加 `RoomNames = roomNames,`。新增私有方法（放在 `LoadAliases` 之后，沿用同一 strict 口径）：

```csharp
    private static IReadOnlyList<string> LoadRoomNames(string path)
    {
        if (!File.Exists(path))
            return Array.Empty<string>();

        RoomsFileDto? dto;
        try
        {
            dto = Deserializer.Deserialize<RoomsFileDto>(File.ReadAllText(path));
        }
        catch (YamlException ex)
        {
            throw new InvalidSkillException($"rooms.yaml: {ex.Message}", ex);
        }

        if (dto is null)
            throw new InvalidSkillException("rooms.yaml: empty document");
        if (dto.Names is null)
            return Array.Empty<string>();

        var names = new List<string>(dto.Names.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in dto.Names)
        {
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidSkillException("rooms.yaml: name must not be empty");
            string name = raw.Trim();
            if (!seen.Add(name))
                throw new InvalidSkillException($"rooms.yaml: duplicate name '{name}' in skill package");
            names.Add(name);
        }
        return names;
    }

    /// <summary>rooms.yaml DTO：names 必须是字符串序列；标量会被 YamlDotNet 判为类型错误 → InvalidSkillException。</summary>
    private sealed class RoomsFileDto
    {
        public List<string>? Names { get; set; }
    }
```

注意：`names: 商铺`（标量而非序列）会让 `Deserializer.Deserialize<RoomsFileDto>` 抛 `YamlException`，被上面的 catch 包成 `InvalidSkillException`——这正是 `LoadDirectory_NamesNotAList_Throws` 期望的路径，不要额外加宽松分支。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~SkillLoaderRoomNamesTests"`
Expected: PASS 5/5。

- [ ] **Step 5: 写词表并集与检测器参数化的失败测试**

`tests/CadAgent.Data.Tests/RoomNameLexiconTests.cs`:

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Skills;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T2：词表并集（内置默认 + skill，Ordinal 去重）与 RoomDetector 词表参数化——
/// 内置默认逐字保留旧 13 个房名（兼容回归），skill 词表决定“商铺/电井”这类真实图名能否命中。</summary>
public class RoomNameLexiconTests : IDisposable
{
    private readonly string _path;
    public RoomNameLexiconTests() => _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("WALL"));
        var wall = doc.Layers.First(l => l.Name == "WALL");
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(6000, 0), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 4000), EndPoint = (XYZ)new XY(6000, 4000), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(0, 4000), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(6000, 0), EndPoint = (XYZ)new XY(6000, 4000), Layer = wall });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(3000, 2000), Value = "商铺", Height = 5 });
    });
    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Default_PreservesLegacyThirteenNames()
    {
        Assert.Contains("客厅", RoomNameLexicon.Default);
        Assert.Contains("卧室", RoomNameLexicon.Default);
        Assert.Contains("走廊", RoomNameLexicon.Default);
        Assert.Equal(13, RoomNameLexicon.Default.Count);
        Assert.DoesNotContain("商铺", RoomNameLexicon.Default);   // 内置默认不擅自扩，扩由院标 skill 决定
    }

    [Fact]
    public void Resolve_WithSkillNames_UnionsAndDeduplicatesOrdinal()
    {
        var pkg = new SkillPackage
        {
            Manifest = new SkillManifest("t", "1.0.0", "", "", ""),
            RoomNames = new[] { "商铺", "客厅", "商铺 " },   // "商铺 " 带空格须 trim 后去重
        };
        var lex = RoomNameLexicon.Resolve(new[] { pkg });
        Assert.Contains("商铺", lex);
        Assert.Contains("客厅", lex);
        Assert.Equal(lex.Count, lex.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Resolve_NullPackages_ReturnsDefaultOnly()
    {
        var lex = RoomNameLexicon.Resolve(null);
        Assert.Equal(RoomNameLexicon.Default.Count, lex.Count);
    }

    [Fact]
    public void Detect_WithoutSkillLexicon_DoesNotMatchShopName()
    {
        var rooms = RoomDetector.Detect(DrawingSession.Load(_path), new SemanticOverlay());
        Assert.Empty(rooms);                     // 旧行为：词表里没有“商铺”
    }

    [Fact]
    public void Detect_WithSkillLexicon_MatchesShopName()
    {
        var lex = RoomNameLexicon.Resolve(new[]
        {
            new SkillPackage { Manifest = new SkillManifest("t", "1.0.0", "", "", ""), RoomNames = new[] { "商铺" } },
        });
        var rooms = RoomDetector.Detect(DrawingSession.Load(_path), new SemanticOverlay(), lex);
        var shop = Assert.Single(rooms);
        Assert.Equal("商铺", shop.Name);
        Assert.Equal(6000, shop.Width, 0);
        Assert.Equal(4000, shop.Depth, 0);
    }
}
```

- [ ] **Step 6: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomNameLexiconTests"`
Expected: 编译失败（`RoomNameLexicon` 不存在、`Detect` 无三参重载）。

- [ ] **Step 7: 实现 `RoomNameLexicon` 并参数化 `RoomDetector`**

`src/CadAgent.Data/Semantic/RoomNameLexicon.cs`:

```csharp
using CadAgent.Core.Skills;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 房名词表唯一来源（切片#2 spec §7）：内置默认逐字保留 RoomDetector 旧 13 词（兼容回归），
/// 院标 skill 的 rooms.yaml 追加真实图名（商铺/楼梯/变配电站/电井…）。
/// 并集按 Ordinal 去重，顺序＝默认词表在前、各包按传入序追加（确定性，便于诊断）。
/// </summary>
public static class RoomNameLexicon
{
    public static IReadOnlyList<string> Default { get; } = new[]
    {
        "客厅", "卧室", "主卧", "次卧", "厨房", "卫生间", "餐厅",
        "办公室", "会议室", "走廊", "阳台", "书房", "储物",
    };

    public static IReadOnlyCollection<string> Resolve(IReadOnlyList<SkillPackage>? packages)
    {
        var set = new HashSet<string>(Default, StringComparer.Ordinal);
        if (packages is not null)
            foreach (var pkg in packages)
                foreach (var raw in pkg.RoomNames)
                {
                    string name = raw.Trim();
                    if (name.Length > 0) set.Add(name);
                }
        return set;
    }
}
```

`src/CadAgent.Data/Semantic/RoomDetector.cs`：删除 `private static readonly string[] RoomNames`，改为三处签名加可选参并在方法首行解析词表（旧调用逐字兼容）：

```csharp
    public static IReadOnlyList<RoomInfo> Detect(DrawingSession session, SemanticOverlay? overlay,
        IReadOnlyCollection<string>? roomNames = null)
        => DetectWalked(BlockWalker.Walk(session.Doc, session.Sheets).ToList(), overlay, roomNames);

    internal static IReadOnlyList<RoomInfo> DetectWalked(IReadOnlyList<WalkedEntity> walked,
        SemanticOverlay? overlay, IReadOnlyCollection<string>? roomNames = null)
    {
        var names = roomNames ?? RoomNameLexicon.Default;
        // ……原有墙体收集逻辑不变，房名命中判定改为 names.Contains(name)
    }

    internal static void AnnotateRoomsWalked(IReadOnlyList<WalkedEntity> walked, SemanticOverlay overlay,
        IReadOnlyCollection<string>? roomNames = null)
    {
        var names = roomNames ?? RoomNameLexicon.Default;
        // ……原有逻辑不变，房名命中判定改为 names.Contains(name)
    }
```

`AnnotateRooms(session, overlay)` 同步加第三可选参并透传。类注释补一行：词表来源＝`RoomNameLexicon`（不得在本类内再持有房名数组）。

`examples/skills/electrical/rooms.yaml`（新建，院标可改）：

```yaml
# 房名词表（切片#2）：内置默认 13 词之外的真实图名，按项目院标增补。
names:
  - 商铺
  - 楼梯
  - 楼梯间
  - 变配电站
  - 配电间
  - 电井
  - 走道
  - 走廊
  - 消防控制室
  - 电梯厅
```

- [ ] **Step 8: 运行确认通过 + 既有房间检测回归**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomNameLexiconTests|FullyQualifiedName~RoomDetectorTests"`
Expected: 全绿；`RoomDetectorTests` 既有用例 0 失败（内置默认词表兼容）。

- [ ] **Step 9: 提交**

```bash
git add src/CadAgent.Core/Skills/SkillPackage.cs src/CadAgent.Data/Semantic/RoomNameLexicon.cs src/CadAgent.Data/Semantic/RoomDetector.cs examples/skills/electrical/rooms.yaml tests/CadAgent.Core.Tests/SkillLoaderRoomNamesTests.cs tests/CadAgent.Data.Tests/RoomNameLexiconTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(semantic): 房名词表 skill 化并参数化 RoomDetector"
```

---

### Task 3: `WallGeometryBuilder`（三源收敛 + 冲突披露）

**Files:**
- Create: `src/CadAgent.Data/Semantic/WallGeometryBuilder.cs`
- Test: `tests/CadAgent.Data.Tests/WallGeometryBuilderTests.cs`

**Interfaces:**
- Consumes: `WalkedEntity`（`BlockWalker.cs:17`）、`NativeEntityParam`（`Core/Cad/NativeEntityParam.cs`）、`ExplodeEvidence`（`Core/Cad/ExplodeEvidence.cs`，`CenterlineJson` 载荷字段序 `kind`/`p1`/`p2`/`width`）、`SemanticOverlay.Annotations`、`ConventionLibrary.ClassForLayer`、Task 1 的 `WallSegment`/`WallSource`。
- Produces:
  - `static class WallGeometryBuilder { static IReadOnlyList<WallSegment> Build(IReadOnlyList<WalkedEntity> walked, IReadOnlyList<NativeEntityParam> native, IReadOnlyList<ExplodeEvidence> explode, SemanticOverlay overlay); }`
  - 中心线 JSON 解析：`internal static bool TryParseCenterline(string json, out double X1, out double Y1, out double X2, out double Y2, out double Width)`（畸形行返回 false，不抛；与 View 的 `TryParseCenterline` 同口径，但**各自独立实现**——View 侧不得引用 Data 内部方法，避免跨项目耦合）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/WallGeometryBuilderTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T3：墙几何三源收敛——优先级 ExplodeCenterline &gt; NativeParams &gt; LayerConvention；
/// 多源不一致置 SourceConflict；参数缺失如实置 null/0，不猜。</summary>
public class WallGeometryBuilderTests
{
    private const string CenterlineJson =
        "{\"kind\":\"line\",\"p1\":[0,0,0],\"p2\":[6000,0,0],\"width\":240}";

    private static NativeEntityParam Native(string handle, double left, double right, double height, bool isArc = false)
        => new(handle, "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string>
            {
                ["LeftWidth"] = left.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RightWidth"] = right.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Height"] = height.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["IsArc"] = isArc ? "1" : "0",
            },
            new[] { 0d, 0, 6000, 240 }, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体");

    private static ExplodeEvidence Explode(string handle, string? json) => new(
        handle, "TDbWall", "ImpEntity", "A建筑-W墙体", new[] { 0d, 0, 6000, 240 },
        true, 1, 0, Array.Empty<ExplodePrimitive>(), new Dictionary<string, string>(),
        json, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Build_ExplodeCenterline_WinsAndCarriesWidth()
    {
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E00", 120, 120, 3000) },
            new[] { Explode("21E00", CenterlineJson) },
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(WallSource.ExplodeCenterline, s.Source);
        Assert.Equal(240, s.TotalWidth, 6);
        Assert.Equal(3000, s.Height);
        Assert.False(s.IsArc);
        Assert.Equal(0, s.X1, 6); Assert.Equal(6000, s.X2, 6);
    }

    [Fact]
    public void Build_NativeOnly_DerivesAxisAlignedCenterlineFromBbox()
    {
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E01", 100, 140, 2800) },
            Array.Empty<ExplodeEvidence>(),
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(WallSource.NativeParams, s.Source);
        Assert.Equal(120, s.Y1, 6);            // bbox 高度 240 → 中心线 y=120
        Assert.Equal(120, s.Y2, 6);
        Assert.Equal(240, s.TotalWidth, 6);    // Left+Right
        Assert.Equal(2800, s.Height);
    }

    [Fact]
    public void Build_NativeMissingRightWidth_UsesSymmetricAssumptionAndNoConflict()
    {
        var p = new NativeEntityParam("21E02", "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string> { ["LeftWidth"] = "100", ["Height"] = "3000" },
            new[] { 0d, 0, 6000, 200 }, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体");

        var s = Assert.Single(WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(), new[] { p }, Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
        Assert.Equal(200, s.TotalWidth, 6);    // 对称墙假设：2×LeftWidth，口径写在实现注释里
        Assert.False(s.SourceConflict);
    }

    [Fact]
    public void Build_ReadNotOk_NativeIgnored_FallsBackToLayerConvention()
    {
        var bad = new NativeEntityParam("21E03", "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string>(), new[] { 0d, 0, 6000, 240 }, DateTimeOffset.UnixEpoch,
            ReadOk: false, "A建筑-W墙体");
        var walked = new[] { Walked(LineOnWallLayer(), "21E03", "A建筑-W墙体") };

        var s = Assert.Single(WallGeometryBuilder.Build(
            walked, new[] { bad }, Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
        Assert.Equal(WallSource.LayerConvention, s.Source);
        Assert.Equal(0, s.TotalWidth, 6);      // 未知厚度如实为 0，不用默认值冒充
        Assert.Null(s.Height);
    }

    [Fact]
    public void Build_ConflictingSources_TakesHigherPriorityAndFlagsConflict()
    {
        // 中心线宽度 240 与 native Left+Right=400 不一致 → 取 Explode 值 + SourceConflict
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E04", 200, 200, 3000) },
            new[] { Explode("21E04", CenterlineJson) },
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(240, s.TotalWidth, 6);
        Assert.True(s.SourceConflict);
    }

    [Fact]
    public void Build_MalformedCenterlineJson_FallsBackWithoutThrowing()
    {
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E05", 120, 120, 3000) },
            new[] { Explode("21E05", "{\"kind\":\"arc\"}") },
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(WallSource.NativeParams, s.Source);
        Assert.False(s.SourceConflict);
    }

    [Fact]
    public void Build_OverlayWallAnnotationWithoutConventionLayer_IsIncluded()
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertAnnotation(new SemanticAnnotation("77:1", SemanticClass.Wall,
            Provenance.HumanConfirmed, 1.0, "人工确认", "S0"));
        var walked = new[] { Walked(LineOnLayer("MY-CUSTOM"), "77:1", "MY-CUSTOM") };

        var s = Assert.Single(WallGeometryBuilder.Build(
            walked, Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), overlay));
        Assert.Equal(WallSource.LayerConvention, s.Source);
        Assert.Equal("S0", s.SheetId);
    }

    [Fact]
    public void Build_NonWallAndDegenerate_AreSkipped()
    {
        var walked = new[]
        {
            Walked(LineOnWallLayer(zeroLength: true), "21E06", "A建筑-W墙体"),   // 零长段
            Walked(LineOnLayer("DIM-照明"), "21E07", "DIM-照明"),                 // 非墙类
        };
        Assert.Empty(WallGeometryBuilder.Build(
            walked, Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
    }

    // ---- helpers ----
    private static ACadSharp.Entities.Line LineOnWallLayer(bool zeroLength = false) => new()
    {
        StartPoint = new CSMath.XYZ(0, 0, 0),
        EndPoint = zeroLength ? new CSMath.XYZ(0, 0, 0) : new CSMath.XYZ(6000, 0, 0),
        Layer = new ACadSharp.Tables.Layer("A建筑-W墙体"),
    };

    private static ACadSharp.Entities.Line LineOnLayer(string name) => new()
    {
        StartPoint = new CSMath.XYZ(0, 0, 0),
        EndPoint = new CSMath.XYZ(6000, 0, 0),
        Layer = new ACadSharp.Tables.Layer(name),
    };

    private static WalkedEntity Walked(ACadSharp.Entities.Entity e, string handlePath, string canonicalLayer)
        => new(e, handlePath, canonicalLayer, 0, 0, "S0",
            new[] { (0d, 0d), (e is ACadSharp.Entities.Line l ? (l.EndPoint.X, l.EndPoint.Y) : (0d, 0d)) });
}
```

> 注：`ExplodePrimitive` 的构造签名以 `src/CadAgent.Core/Cad/ExplodeEvidence.cs` 为准；若它是 positional record，本测试用 `Array.Empty<ExplodePrimitive>()` 即可，无需构造实例。

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~WallGeometryBuilderTests"`
Expected: 编译失败（`WallGeometryBuilder` 不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Data/Semantic/WallGeometryBuilder.cs`:

```csharp
using System.Globalization;
using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 墙几何三源收敛（切片#2 spec §7）。优先级 ExplodeCenterline &gt; NativeParams &gt; LayerConvention：
/// · Explode：CenterlineJson(kind=line) 直接给中心线与 width；
/// · Native：TDbWall 的 bbox + LeftWidth/RightWidth/Height/IsArc 推导轴对齐中心线
///   （bbox 长边为走向、短边为厚度；厚度取 Left+Right，只有单边时按对称墙取 2×该值——
///   这是**显式口径**而非猜测，写在常量名与注释里，审计可追）；
/// · LayerConvention：图层约定/人工确认的墙线，几何用遍历世界坐标点，厚度未知即 0、Height=null。
/// 多源同时命中且厚度不一致 → 取高优先级值并置 SourceConflict=true（不静默择一）。
/// ReadOk=false 的 native 行一律忽略（空读/失败读不得当事实，不变量 9）。
/// </summary>
public static class WallGeometryBuilder
{
    private const double WidthTolerance = 1e-6;

    public static IReadOnlyList<WallSegment> Build(
        IReadOnlyList<WalkedEntity> walked,
        IReadOnlyList<NativeEntityParam> native,
        IReadOnlyList<ExplodeEvidence> explode,
        SemanticOverlay overlay)
    {
        var wallHandles = overlay.Annotations
            .Where(a => a.Class == SemanticClass.Wall)
            .Select(a => a.TargetHandle)
            .ToHashSet(StringComparer.Ordinal);

        // 句柄 → 各源事实
        var byHandle = new Dictionary<string, Entry>(StringComparer.Ordinal);

        foreach (var w in walked)
        {
            if (w.Entity is not Line line) continue;
            bool isWall = wallHandles.Contains(w.HandlePath)
                || ConventionLibrary.ClassForLayer(w.CanonicalLayer) == SemanticClass.Wall;
            if (!isWall) continue;
            if (w.WorldPoints.Count < 2) continue;
            var p0 = w.WorldPoints[0]; var p1 = w.WorldPoints[1];
            if (Math.Abs(p1.X - p0.X) < 1e-6 && Math.Abs(p1.Y - p0.Y) < 1e-6) continue;  // 零长段
            byHandle[w.HandlePath] = new Entry(w.HandlePath, w.SheetId,
                p0.X, p0.Y, p1.X, p1.Y, 0, null, false, WallSource.LayerConvention);
        }

        foreach (var n in native)
        {
            if (!n.ReadOk) continue;
            if (!IsWallClass(n)) continue;
            if (!TryFromNative(n, out var seg)) continue;
            Merge(byHandle, seg, preferNativeOverConvention: true);
        }

        foreach (var e in explode)
        {
            if (string.IsNullOrWhiteSpace(e.CenterlineJson)) continue;
            if (!TryParseCenterline(e.CenterlineJson!, out double x1, out double y1,
                    out double x2, out double y2, out double width)) continue;
            var seg = new Entry(e.Handle, null, x1, y1, x2, y2, width, null, false,
                WallSource.ExplodeCenterline);
            Merge(byHandle, seg, preferNativeOverConvention: false);
        }

        // native 的 Height/IsArc 补到更高优先级来源上（参数与几何分源时不丢参数）
        foreach (var n in native)
        {
            if (!n.ReadOk || !IsWallClass(n)) continue;
            if (!byHandle.TryGetValue(n.Handle, out var cur)) continue;
            if (cur.Height is null && TryDouble(n.Params, "Height", out double h))
                byHandle[n.Handle] = cur with { Height = h };
            if (!cur.IsArc && TryBool(n.Params, "IsArc", out bool arc))
                byHandle[n.Handle] = cur with { IsArc = arc };
        }

        return byHandle.Values
            .OrderBy(v => v.Handle, StringComparer.Ordinal)
            .Select(v => new WallSegment(v.Handle, v.X1, v.Y1, v.X2, v.Y2,
                v.TotalWidth, v.Height, v.IsArc, v.Source, v.SheetId, v.SourceConflict))
            .ToList();
    }

    /// <summary>中心线 JSON（kind=line, p1/p2=[x,y,(z)], width）；结构不合法/非 line/非有限 → false（畸形行跳过计数，不抛）。</summary>
    internal static bool TryParseCenterline(string json,
        out double X1, out double Y1, out double X2, out double Y2, out double Width)
    {
        X1 = Y1 = X2 = Y2 = Width = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("kind", out var kind)
                || kind.ValueKind != JsonValueKind.String
                || !string.Equals(kind.GetString(), "line", StringComparison.Ordinal)) return false;
            if (!root.TryGetProperty("p1", out var p1) || !root.TryGetProperty("p2", out var p2)) return false;
            if (!TryXY(p1, out double x1, out double y1)) return false;
            if (!TryXY(p2, out double x2, out double y2)) return false;
            double width = root.TryGetProperty("width", out var w)
                && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 0;
            if (!double.IsFinite(width)) return false;
            X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; Width = width;
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool TryXY(JsonElement e, out double x, out double y)
    {
        x = y = 0;
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 2) return false;
        if (e[0].ValueKind != JsonValueKind.Number || e[1].ValueKind != JsonValueKind.Number) return false;
        x = e[0].GetDouble(); y = e[1].GetDouble();
        return double.IsFinite(x) && double.IsFinite(y);
    }

    private static bool IsWallClass(NativeEntityParam n) =>
        n.Class == SemanticClass.Wall
        || n.ObjectName.StartsWith("TDbWall", StringComparison.Ordinal)
        || ConventionLibrary.ClassForLayer(n.Layer ?? "") == SemanticClass.Wall;

    /// <summary>bbox 长边为走向、短边为厚度；厚度优先 Left+Right，只有单边按对称墙 2×。</summary>
    private static bool TryFromNative(NativeEntityParam n, out Entry seg)
    {
        seg = null!;
        var b = n.Bbox;
        if (b is null || b.Length < 4) return false;
        if (!b.All(double.IsFinite)) return false;
        double dx = b[2] - b[0], dy = b[3] - b[1];
        if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6) return false;   // 退化

        bool horizontal = Math.Abs(dx) >= Math.Abs(dy);
        double x1 = horizontal ? b[0] : (b[0] + b[2]) / 2;
        double x2 = horizontal ? b[2] : (b[0] + b[2]) / 2;
        double y1 = horizontal ? (b[1] + b[3]) / 2 : b[1];
        double y2 = horizontal ? (b[1] + b[3]) / 2 : b[3];

        double width = 0;
        bool hasLeft = TryDouble(n.Params, "LeftWidth", out double left);
        bool hasRight = TryDouble(n.Params, "RightWidth", out double right);
        if (hasLeft && hasRight) width = left + right;
        else if (hasLeft) width = left * 2;        // SymmetricWallAssumption（显式口径）
        else if (hasRight) width = right * 2;

        double? height = TryDouble(n.Params, "Height", out double h) ? h : null;
        bool isArc = TryBool(n.Params, "IsArc", out bool a) && a;

        seg = new Entry(n.Handle, null, x1, y1, x2, y2, width, height, isArc, WallSource.NativeParams);
        return true;
    }

    private static void Merge(Dictionary<string, Entry> map, Entry incoming, bool preferNativeOverConvention)
    {
        if (!map.TryGetValue(incoming.Handle, out var cur)) { map[incoming.Handle] = incoming; return; }

        // 优先级：Explode > Native > LayerConvention
        bool replace = incoming.Source == WallSource.ExplodeCenterline
            || (preferNativeOverConvention && cur.Source == WallSource.LayerConvention);
        var chosen = replace ? incoming : cur;
        var other = replace ? cur : incoming;

        bool conflict = chosen.TotalWidth > 0 && other.TotalWidth > 0
            && Math.Abs(chosen.TotalWidth - other.TotalWidth) > WidthTolerance;

        map[incoming.Handle] = chosen with
        {
            SheetId = chosen.SheetId ?? other.SheetId,
            Height = chosen.Height ?? other.Height,
            IsArc = chosen.IsArc || other.IsArc,
            TotalWidth = chosen.TotalWidth > 0 ? chosen.TotalWidth : other.TotalWidth,
            SourceConflict = cur.SourceConflict || conflict,
        };
    }

    private static bool TryDouble(IReadOnlyDictionary<string, string> p, string key, out double v)
    {
        v = 0;
        return p.TryGetValue(key, out var raw)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
            && double.IsFinite(v);
    }

    private static bool TryBool(IReadOnlyDictionary<string, string> p, string key, out bool v)
    {
        v = false;
        if (!p.TryGetValue(key, out var raw)) return false;
        string s = raw.Trim();
        if (s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) { v = true; return true; }
        if (s == "0" || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) { v = false; return true; }
        return false;
    }

    private sealed record Entry(string Handle, string? SheetId,
        double X1, double Y1, double X2, double Y2,
        double TotalWidth, double? Height, bool IsArc, WallSource Source)
    {
        public bool SourceConflict { get; init; }
    }
}
```

> `Entry` 用 `with` 表达式需要它是 record；`SourceConflict` 用 `{ get; init; }` 以便 `with` 覆写。若编译器对 positional record 追加 init 属性有异议，改为全 positional（末位加 `bool SourceConflict`）并在所有构造点显式传 `false`。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~WallGeometryBuilderTests"`
Expected: PASS 8/8。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/WallGeometryBuilder.cs tests/CadAgent.Data.Tests/WallGeometryBuilderTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(semantic): 墙几何三源收敛与冲突披露"
```

### Task 4: `RoomReconstructor`（闭合环 → 房名归属 → 内接矩形）

**Files:**
- Create: `src/CadAgent.Data/Semantic/RoomReconstructor.cs`
- Test: `tests/CadAgent.Data.Tests/RoomReconstructorTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `RoomCandidate`/`InscribeRect`/`RoomCandidateFlags`/`PolygonNormalizer`；Task 3 的 `WallSegment`；`Provenance`。
- Produces:
  - `sealed record RoomAnchor(string Handle, string Name, double X, double Y, string? SheetId)`
  - `sealed record RoomLabelArea(string Name, double AreaM2)`（图面标注面积，用于 `AreaMismatch` 披露；可为空表）
  - `static class RoomReconstructor`：
    - `const double NodeTolerance = 50`、`AxisAlignToleranceDeg = 1.0`、`GridStep = 100`、`AreaMismatchRatio = 0.20`、`MaxConfidence = 0.75`
    - `static IReadOnlyList<RoomCandidate> Reconstruct(IReadOnlyList<WallSegment> walls, IReadOnlyList<RoomAnchor> anchors, IReadOnlyList<RoomLabelArea>? labelAreas = null)`
    - `static RoomAnchor AnchorFromWalked(WalkedEntity w, string name)`（供 Task 7 从 `BlockWalker` 结果造锚点，句柄＝`HandlePath`）
    - `internal static bool PointInPolygon(double x, double y, IReadOnlyList<double> poly)`
  - `Id` 口径：`"room-" + anchor.Handle`（句柄跨重扫稳定 → 确认状态不会因 Id 漂移而失效）。
  - `PolygonHash` 口径：有闭合环 → `PolygonNormalizer.Hash(Polygon)`；`Assumed`/`Unassigned`（无环）→ `""`。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/RoomReconstructorTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T4：房间重建——noding 闭合环、房名归属（嵌套取最小环）、最大内接轴对齐矩形、
/// 轴对齐判定、Flags 与置信度上限 0.75（必须人工确认是结构性保证）。</summary>
public class RoomReconstructorTests
{
    /// <summary>轴对齐矩形房间的四条墙（中心线），thickness=240 表示有墙参数。</summary>
    private static WallSegment[] RectWalls(double x0, double y0, double x1, double y1,
        double thickness = 240, WallSource src = WallSource.NativeParams, string sheet = "S0")
    {
        WallSegment W(string h, double ax, double ay, double bx, double by) =>
            new(h, ax, ay, bx, by, thickness, 3000, false, src, sheet, false);
        return new[]
        {
            W("w1", x0, y0, x1, y0), W("w2", x1, y0, x1, y1),
            W("w3", x1, y1, x0, y1), W("w4", x0, y1, x0, y0),
        };
    }

    private static RoomAnchor Anchor(string handle, string name, double x, double y, string sheet = "S0")
        => new(handle, name, x, y, sheet);

    [Fact]
    public void Reconstruct_ClosedRectWithAnchor_YieldsConfirmedShapeCandidate()
    {
        var rooms = RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000), new[] { Anchor("t1", "商铺", 3000, 2000) });

        var r = Assert.Single(rooms);
        Assert.Equal("room-t1", r.Id);
        Assert.Equal("商铺", r.Name);
        Assert.Equal("S0", r.SheetId);
        Assert.Equal(24.0, r.AreaM2, 6);                    // 6000×4000 mm → 24 m²
        Assert.Equal(0.75, r.Confidence, 6);                 // 三证齐全
        Assert.True(r.Confidence < 0.8);                     // 不变量 2
        Assert.Equal(RoomCandidateFlags.None, r.Flags);
        Assert.NotNull(r.InscribeRect);
        Assert.Equal(0, r.InscribeRect!.X, 6);
        Assert.Equal(0, r.InscribeRect.Y, 6);
        Assert.Equal(6000, r.InscribeRect.Width, 6);         // 矩形房间：内接＝自身（边界算内含）
        Assert.Equal(4000, r.InscribeRect.Depth, 6);
        Assert.False(r.Confirmed);
        Assert.Equal(4, r.EvidenceHandles.Count);
    }

    [Fact]
    public void Reconstruct_LayerConventionOnly_LowerConfidence()
    {
        var rooms = RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000, thickness: 0, src: WallSource.LayerConvention),
            new[] { Anchor("t2", "走廊", 3000, 2000) });

        Assert.Equal(0.6, Assert.Single(rooms).Confidence, 6);
    }

    [Fact]
    public void Reconstruct_AnchorOutsideAnyRing_IsUnassigned()
    {
        var rooms = RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000), new[] { Anchor("t3", "商铺", 50000, 50000) });

        var r = Assert.Single(rooms);
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Unassigned));
        Assert.Empty(r.Polygon);
        Assert.Equal("", r.PolygonHash);
        Assert.Null(r.InscribeRect);
        Assert.Equal(0.4, r.Confidence, 6);
    }

    [Fact]
    public void Reconstruct_NoRingAtAll_AnchorOnly_IsAssumedAndNotAutoPlaceable()
    {
        var rooms = RoomReconstructor.Reconstruct(
            Array.Empty<WallSegment>(), new[] { Anchor("t4", "商铺", 100, 100) });

        var r = Assert.Single(rooms);
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Assumed));
        Assert.Null(r.InscribeRect);
        Assert.Equal(0.4, r.Confidence, 6);
    }

    [Fact]
    public void Reconstruct_RotatedRing_FlaggedAndNoInscribeRect()
    {
        // 45° 菱形环：所有墙段都不轴对齐
        WallSegment W(string h, double ax, double ay, double bx, double by) =>
            new(h, ax, ay, bx, by, 240, 3000, false, WallSource.NativeParams, "S0", false);
        var walls = new[]
        {
            W("r1", 0, 0, 4000, 4000), W("r2", 4000, 4000, 8000, 0),
            W("r3", 8000, 0, 4000, -4000), W("r4", 4000, -4000, 0, 0),
        };

        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { Anchor("t5", "商铺", 4000, 0) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Rotated));
        Assert.Null(r.InscribeRect);
        Assert.NotEqual("", r.PolygonHash);          // 环是真实的，只是不可自动布灯
    }

    [Fact]
    public void Reconstruct_NestedRings_AnchorGoesToSmallest()
    {
        var outer = RectWalls(0, 0, 20000, 20000);
        var inner = new[]
        {
            new WallSegment("i1", 5000, 5000, 9000, 5000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i2", 9000, 5000, 9000, 9000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i3", 9000, 9000, 5000, 9000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i4", 5000, 9000, 5000, 5000, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };

        var r = Assert.Single(RoomReconstructor.Reconstruct(
            outer.Concat(inner).ToArray(), new[] { Anchor("t6", "电井", 7000, 7000) }));
        Assert.Equal(16.0, r.AreaM2, 6);      // 4000×4000，不是 400 m² 的外环
        Assert.Equal(4, r.EvidenceHandles.Count);
        Assert.Contains("i1", r.EvidenceHandles);
    }

    [Fact]
    public void Reconstruct_DuplicateNames_KeepsSeparateCandidates()
    {
        var a = RectWalls(0, 0, 6000, 4000);
        var b = new[]
        {
            new WallSegment("b1", 20000, 0, 26000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("b2", 26000, 0, 26000, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("b3", 26000, 4000, 20000, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("b4", 20000, 4000, 20000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };

        var rooms = RoomReconstructor.Reconstruct(a.Concat(b).ToArray(), new[]
        {
            Anchor("t7", "商铺", 3000, 2000), Anchor("t8", "商铺", 23000, 2000),
        });

        Assert.Equal(2, rooms.Count);
        Assert.Equal(new[] { "room-t7", "room-t8" }, rooms.Select(r => r.Id).OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(rooms, r => Assert.Equal("商铺", r.Name));
    }

    [Fact]
    public void Reconstruct_GapBelowNodeTolerance_StillCloses()
    {
        // 门洞断线：端点差 30mm（< NodeTolerance 50mm）应吸附成环
        var walls = new[]
        {
            new WallSegment("g1", 0, 0, 6000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("g2", 6030, 0, 6030, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("g3", 6030, 4000, 0, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("g4", 0, 4000, 0, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };

        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { Anchor("t9", "商铺", 3000, 2000) }));
        Assert.NotEqual("", r.PolygonHash);
        Assert.NotNull(r.InscribeRect);
    }

    [Fact]
    public void Reconstruct_GapAboveNodeTolerance_DoesNotFakeARoom()
    {
        var walls = new[]
        {
            new WallSegment("h1", 0, 0, 6000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("h2", 6400, 0, 6400, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),  // 400mm 缺口
            new WallSegment("h3", 6400, 4000, 0, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("h4", 0, 4000, 0, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };

        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { Anchor("t10", "商铺", 3000, 2000) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Assumed));   // 诚实：不 buffer 强闭合成假房间
        Assert.Null(r.InscribeRect);
    }

    [Fact]
    public void Reconstruct_WallSourceConflict_Flagged()
    {
        var walls = RectWalls(0, 0, 6000, 4000).Select(w => w with { SourceConflict = true }).ToArray();
        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { Anchor("t11", "商铺", 3000, 2000) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.SourceConflict));
    }

    [Fact]
    public void Reconstruct_LabelAreaMismatch_DisclosesWithoutChangingGeometry()
    {
        var rooms = RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000),
            new[] { Anchor("t12", "商铺", 3000, 2000) },
            new[] { new RoomLabelArea("商铺", 100.0) });        // 实际 24 m²，偏差 > 20%

        var r = Assert.Single(rooms);
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.AreaMismatch));
        Assert.Equal(24.0, r.AreaM2, 6);                          // 几何不被“修正”
    }

    [Fact]
    public void Reconstruct_IsDeterministic_SameInputSameIdsAndHashes()
    {
        var walls = RectWalls(0, 0, 6000, 4000);
        var anchors = new[] { Anchor("t13", "商铺", 3000, 2000) };
        var a = RoomReconstructor.Reconstruct(walls, anchors);
        var b = RoomReconstructor.Reconstruct(walls.Reverse().ToArray(), anchors);   // 输入顺序打乱
        Assert.Equal(a[0].Id, b[0].Id);
        Assert.Equal(a[0].PolygonHash, b[0].PolygonHash);
        Assert.Equal(a[0].Polygon, b[0].Polygon);
    }

    [Fact]
    public void Reconstruct_LShapedRoom_InscribeRectIsLargestAxisAlignedInside()
    {
        // L 形：6000×4000 减去右上 3000×2000
        WallSegment W(string h, double ax, double ay, double bx, double by) =>
            new(h, ax, ay, bx, by, 240, 3000, false, WallSource.NativeParams, "S0", false);
        var walls = new[]
        {
            W("L1", 0, 0, 6000, 0), W("L2", 6000, 0, 6000, 2000), W("L3", 6000, 2000, 3000, 2000),
            W("L4", 3000, 2000, 3000, 4000), W("L5", 3000, 4000, 0, 4000), W("L6", 0, 4000, 0, 0),
        };

        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { Anchor("t14", "商铺", 1500, 1000) }));
        Assert.Equal(18.0, r.AreaM2, 6);                 // 24 − 6 = 18 m²
        Assert.NotNull(r.InscribeRect);
        // 最大内接轴对齐矩形应为 6000×2000（下半部），面积 12 m²
        Assert.Equal(12.0, r.InscribeRect!.Width * r.InscribeRect.Depth / 1e6, 6);
        Assert.True(r.InscribeRect.X >= 0 && r.InscribeRect.Y >= 0);
    }

    [Fact]
    public void PointInPolygon_BoundaryCountsAsInside()
    {
        var poly = new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 };
        Assert.True(RoomReconstructor.PointInPolygon(3000, 2000, poly));
        Assert.True(RoomReconstructor.PointInPolygon(0, 0, poly));        // 顶点
        Assert.True(RoomReconstructor.PointInPolygon(3000, 0, poly));     // 边上
        Assert.False(RoomReconstructor.PointInPolygon(6001, 2000, poly));
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomReconstructorTests"`
Expected: 编译失败（`RoomReconstructor`/`RoomAnchor` 不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Data/Semantic/RoomReconstructor.cs`:

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>房名锚点（句柄 = WalkedEntity.HandlePath，跨重扫稳定）。</summary>
public sealed record RoomAnchor(string Handle, string Name, double X, double Y, string? SheetId);

/// <summary>图面标注面积（房名 → m²），仅用于 AreaMismatch 披露，不参与几何计算。</summary>
public sealed record RoomLabelArea(string Name, double AreaM2);

/// <summary>
/// 房间重建（切片#2 spec §7）：墙中心线 noding → 平面图面遍历取闭合环 → 房名锚点归属（嵌套取最小环）
/// → 多边形面积 → 最大内接轴对齐矩形 → 轴对齐判定。
/// 口径（全部可复现，默认值写死）：noding 容差 50mm；轴对齐判定 ≤1°；内接矩形 100mm 网格离散搜索，
/// 面积并列取 X 最小再 Y 最小；嵌套取面积最小环；AreaMismatch 阈值 20%。
/// 置信度上限 0.75 &lt; 闸口 0.8：必须人工确认才能被写入型 handler 消费（不变量 2）。
/// 无闭合环 → 不出几何候选，只出 Assumed（禁止自动布灯）；不 buffer 强闭合造假房间（spec §14）。
/// </summary>
public static class RoomReconstructor
{
    public const double NodeTolerance = 50;
    public const double AxisAlignToleranceDeg = 1.0;
    public const double GridStep = 100;
    public const double AreaMismatchRatio = 0.20;
    public const double MaxConfidence = 0.75;
    private const double ConfNoWallParams = 0.6;
    private const double ConfAssumed = 0.4;

    public static RoomAnchor AnchorFromWalked(WalkedEntity w, string name) =>
        new(w.HandlePath, name, w.WorldX, w.WorldY, w.SheetId);

    public static IReadOnlyList<RoomCandidate> Reconstruct(
        IReadOnlyList<WallSegment> walls,
        IReadOnlyList<RoomAnchor> anchors,
        IReadOnlyList<RoomLabelArea>? labelAreas = null)
    {
        var rings = ExtractRings(walls);           // (Polygon, AreaM2, Evidence, AxisAligned, HasWidth, Conflict)
        var labels = (labelAreas ?? Array.Empty<RoomLabelArea>())
            .GroupBy(l => l.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().AreaM2, StringComparer.Ordinal);

        var result = new List<RoomCandidate>();
        foreach (var a in anchors.OrderBy(a => a.Handle, StringComparer.Ordinal))
        {
            var hit = rings.Where(r => PointInPolygon(a.X, a.Y, r.Polygon))
                           .OrderBy(r => r.AreaM2).ThenBy(r => r.PolygonHash, StringComparer.Ordinal)
                           .FirstOrDefault();

            if (hit is null)
            {
                bool anyRing = rings.Count > 0;
                var flags = anyRing ? RoomCandidateFlags.Unassigned : RoomCandidateFlags.Assumed;
                result.Add(Make(a, null, "", 0, ConfAssumed, flags, labels, Array.Empty<string>(),
                    axisAligned: false, hasWidth: false));
                continue;
            }

            double conf = hit.HasWidth && hit.AxisAligned ? MaxConfidence
                        : hit.HasWidth ? MaxConfidence
                        : ConfNoWallParams;
            var f = RoomCandidateFlags.None;
            if (!hit.AxisAligned) f |= RoomCandidateFlags.Rotated;
            if (hit.Conflict) f |= RoomCandidateFlags.SourceConflict;
            result.Add(Make(a, hit.Polygon, hit.PolygonHash, hit.AreaM2, conf, f, labels,
                hit.Evidence, hit.AxisAligned, hit.HasWidth));
        }
        return result;
    }

    private static RoomCandidate Make(RoomAnchor a, IReadOnlyList<double>? polygon, string hash,
        double areaM2, double confidence, RoomCandidateFlags flags,
        IReadOnlyDictionary<string, double> labels, IReadOnlyList<string> evidence,
        bool axisAligned, bool hasWidth)
    {
        if (labels.TryGetValue(a.Name, out double labeled) && labeled > 0 && areaM2 > 0
            && Math.Abs(areaM2 - labeled) / labeled > AreaMismatchRatio)
            flags |= RoomCandidateFlags.AreaMismatch;

        var poly = polygon ?? Array.Empty<double>();
        InscribeRect? rect = axisAligned && poly.Count >= 6 ? LargestInscribedRect(poly) : null;
        if (rect is null && poly.Count >= 6 && !flags.HasFlag(RoomCandidateFlags.Rotated))
            flags |= RoomCandidateFlags.Assumed;      // 有环但内接矩形退化（面积 0）→ 不可自动布灯

        return new RoomCandidate(
            Id: "room-" + a.Handle,
            Name: a.Name,
            SheetId: a.SheetId,
            Polygon: poly,
            InscribeRect: rect,
            AreaM2: areaM2,
            Confidence: Math.Min(confidence, MaxConfidence),
            Provenance: hasWidth ? Provenance.NativeParameter : Provenance.GeometryInference,
            EvidenceHandles: evidence,
            Flags: flags,
            PolygonHash: hash,
            Confirmed: false, ConfirmedBy: null, ConfirmedTs: null);
    }

    // ---------- 环提取 ----------

    private sealed record Ring(IReadOnlyList<double> Polygon, string PolygonHash, double AreaM2,
        IReadOnlyList<string> Evidence, bool AxisAligned, bool HasWidth, bool Conflict);

    private static IReadOnlyList<Ring> ExtractRings(IReadOnlyList<WallSegment> walls)
    {
        // 1) noding：端点量化到 NodeTolerance 网格
        var nodeIndex = new Dictionary<(long, long), int>();
        var nodeXY = new List<(double X, double Y)>();
        int Node(double x, double y)
        {
            var key = ((long)Math.Round(x / NodeTolerance, MidpointRounding.AwayFromZero),
                       (long)Math.Round(y / NodeTolerance, MidpointRounding.AwayFromZero));
            if (nodeIndex.TryGetValue(key, out int i)) return i;
            nodeXY.Add((key.Item1 * NodeTolerance, key.Item2 * NodeTolerance));
            return nodeIndex[key] = nodeXY.Count - 1;
        }

        var edges = new List<(int A, int B, WallSegment W)>();
        var edgeSeen = new HashSet<(int, int)>();
        var nodeEdges = new Dictionary<int, List<int>>();     // node → 半边 id 列表（双向各一条）
        var half = new List<(int From, int To, WallSegment W)>();

        foreach (var w in walls)
        {
            int a = Node(w.X1, w.Y1), b = Node(w.X2, w.Y2);
            if (a == b) continue;                              // 量化后退化
            var key = a < b ? (a, b) : (b, a);
            if (!edgeSeen.Add(key)) continue;                  // 重复墙线（双面墙）只取一条
            edges.Add((a, b, w));
        }
        for (int i = 0; i < edges.Count; i++)
        {
            half.Add((edges[i].A, edges[i].B, edges[i].W));
            half.Add((edges[i].B, edges[i].A, edges[i].W));
            Add(nodeEdges, edges[i].A, 2 * i);
            Add(nodeEdges, edges[i].B, 2 * i + 1);
        }

        // 2) 面遍历：每条半边只走一次，在节点处取“相对来向最顺时针”的出边
        var used = new bool[half.Count];
        var rings = new List<Ring>();
        var seenHash = new HashSet<string>(StringComparer.Ordinal);

        for (int start = 0; start < half.Count; start++)
        {
            if (used[start]) continue;
            var loop = new List<int>();          // 半边 id 序列
            var nodes = new List<int>();
            int cur = start;
            int guard = 0;
            while (!used[cur] && guard++ < half.Count + 1)
            {
                used[cur] = true;
                loop.Add(cur);
                nodes.Add(half[cur].From);
                int to = half[cur].To;
                int next = NextHalfEdge(nodeEdges, half, to, cur);
                if (next < 0) break;
                cur = next;
            }
            if (nodes.Count < 3) continue;

            var poly = new List<double>(nodes.Count * 2);
            foreach (int n in nodes) { poly.Add(nodeXY[n].X); poly.Add(nodeXY[n].Y); }

            double area2 = 0;
            for (int i = 0; i < nodes.Count; i++)
            {
                var p = nodeXY[nodes[i]]; var q = nodeXY[nodes[(i + 1) % nodes.Count]];
                area2 += p.X * q.Y - q.X * p.Y;
            }
            if (Math.Abs(area2) < 1e-9) continue;              // 退化
            if (area2 > 0) continue;                            // 只取顺时针＝有界面（外轮廓为逆时针）

            IReadOnlyList<double> normalized;
            string hash;
            try { normalized = PolygonNormalizer.Normalize(poly); hash = PolygonNormalizer.Hash(poly); }
            catch (ArgumentException) { continue; }              // 量化后不足 3 点
            if (!seenHash.Add(hash)) continue;

            var evidences = new List<string>();
            bool axis = true, hasWidth = true, conflict = false;
            foreach (int hid in loop)
            {
                var w = half[hid].W;
                evidences.Add(w.Handle);
                if (!IsAxisAligned(w)) axis = false;
                if (w.TotalWidth <= 0 || w.Source == WallSource.LayerConvention) hasWidth = false;
                if (w.SourceConflict) conflict = true;
            }
            rings.Add(new Ring(normalized, hash, Math.Abs(area2) / 2 / 1e6,
                evidences.OrderBy(h => h, StringComparer.Ordinal).Distinct(StringComparer.Ordinal).ToList(),
                axis, hasWidth, conflict));
        }
        return rings.OrderBy(r => r.PolygonHash, StringComparer.Ordinal).ToList();
    }

    private static void Add(Dictionary<int, List<int>> map, int key, int value)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<int>();
        list.Add(value);
    }

    /// <summary>在节点 to 处，从入边 incoming 的“反向”起按逆时针找第一条未用出边（＝最顺时针转），得到面边界。</summary>
    private static int NextHalfEdge(Dictionary<int, List<int>> nodeEdges, List<(int From, int To, WallSegment W)> half,
        int at, int incoming)
    {
        if (!nodeEdges.TryGetValue(at, out var candidates)) return -1;
        double inAngle = Angle(half[incoming].To, half[incoming].From, half, incoming);   // 反向角
        int best = -1; double bestDelta = double.MaxValue;
        foreach (int c in candidates)
        {
            if (c == incoming) continue;
            double outAngle = AngleOut(half[c], half);
            double delta = Norm(outAngle - inAngle);
            if (delta < bestDelta - 1e-12) { bestDelta = delta; best = c; }
        }
        return best;
    }

    private static double Angle(int from, int to, List<(int From, int To, WallSegment W)> half, int id)
        => Math.Atan2(half[id].From - half[id].To, 0) + Math.PI;   // 占位，实际用 AngleOut 的反向

    private static double AngleOut((int From, int To, WallSegment W) h, List<(int From, int To, WallSegment W)> half)
        => h.W is null ? 0 : Math.Atan2(h.W.Y2 - h.W.Y1, h.W.X2 - h.W.X1);

    private static double Norm(double a)
    {
        const double TwoPi = 2 * Math.PI;
        double r = a % TwoPi;
        if (r < 0) r += TwoPi;
        return r;
    }

    private static bool IsAxisAligned(WallSegment w)
    {
        double dx = w.X2 - w.X1, dy = w.Y2 - w.Y1;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) return false;
        double deg = Math.Abs(Math.Atan2(dy, dx) * 180 / Math.PI);
        deg = Math.Min(deg % 90, 90 - deg % 90);
        return deg <= AxisAlignToleranceDeg;
    }

    // ---------- 几何工具 ----------

    /// <summary>射线法；边界（含顶点、边）算内含——矩形房间的内接矩形才能等于自身。</summary>
    internal static bool PointInPolygon(double x, double y, IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        if (n < 3) return false;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = poly[2 * i], yi = poly[2 * i + 1];
            double xj = poly[2 * j], yj = poly[2 * j + 1];
            if (OnSegment(x, y, xi, yi, xj, yj)) return true;
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    private static bool OnSegment(double px, double py, double x1, double y1, double x2, double y2)
    {
        const double eps = 1e-6;
        if (Math.Abs((x2 - x1) * (py - y1) - (px - x1) * (y2 - y1)) > eps * Math.Max(1, Math.Abs(x2 - x1) + Math.Abs(y2 - y1)))
            return false;
        return px >= Math.Min(x1, x2) - eps && px <= Math.Max(x1, x2) + eps
            && py >= Math.Min(y1, y2) - eps && py <= Math.Max(y1, y2) + eps;
    }

    /// <summary>最大内接轴对齐矩形：GridStep 离散网格枚举 (左,右,下,上) 四条网格线组合，
    /// 要求四角与四边采样点全部内含；面积并列取 X 最小再 Y 最小 → 唯一解。退化（面积 0）→ null。</summary>
    internal static InscribeRect? LargestInscribedRect(IReadOnlyList<double> poly)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < poly.Count; i += 2)
        {
            minX = Math.Min(minX, poly[i]); maxX = Math.Max(maxX, poly[i]);
            minY = Math.Min(minY, poly[i + 1]); maxY = Math.Max(maxY, poly[i + 1]);
        }
        double gx0 = Math.Floor(minX / GridStep) * GridStep;
        double gy0 = Math.Floor(minY / GridStep) * GridStep;
        int nx = (int)Math.Floor((maxX - gx0) / GridStep);
        int ny = (int)Math.Floor((maxY - gy0) / GridStep);
        if (nx < 1 || ny < 1) return null;

        // 网格点内含预计算
        var ok = new bool[nx + 1, ny + 1];
        for (int i = 0; i <= nx; i++)
            for (int j = 0; j <= ny; j++)
                ok[i, j] = PointInPolygon(gx0 + i * GridStep, gy0 + j * GridStep, poly);

        InscribeRect? best = null; double bestArea = 0;
        for (int l = 0; l <= nx; l++)
            for (int r = l + 1; r <= nx; r++)
                for (int b = 0; b <= ny; b++)
                    for (int t = b + 1; t <= ny; t++)
                    {
                        double area = (r - l) * (double)(t - b);
                        if (area <= bestArea) continue;                 // 并列时保留先到者＝X/Y 更小
                        if (!RectInside(ok, l, r, b, t, poly, gx0, gy0)) continue;
                        bestArea = area;
                        best = new InscribeRect(gx0 + l * GridStep, gy0 + b * GridStep,
                            (r - l) * GridStep, (t - b) * GridStep);
                    }
        return bestArea > 0 ? best : null;
    }

    /// <summary>四角 + 四边按 GridStep 采样全部内含才算可行（只测四角会让凹形房间给出越界矩形）。</summary>
    private static bool RectInside(bool[,] ok, int l, int r, int b, int t,
        IReadOnlyList<double> poly, double gx0, double gy0)
    {
        for (int i = l; i <= r; i++)
        {
            if (!ok[i, b] || !ok[i, t]) return false;
            if (!PointInPolygon(gx0 + i * GridStep, gy0 + b * GridStep, poly)) return false;
            if (!PointInPolygon(gx0 + i * GridStep, gy0 + t * GridStep, poly)) return false;
        }
        for (int j = b; j <= t; j++)
        {
            if (!ok[l, j] || !ok[r, j]) return false;
            if (!PointInPolygon(gx0 + l * GridStep, gy0 + j * GridStep, poly)) return false;
            if (!PointInPolygon(gx0 + r * GridStep, gy0 + j * GridStep, poly)) return false;
        }
        // 内部采样（凹形可能四边合法但中心越界）
        for (int i = l + 1; i < r; i += 2)
            for (int j = b + 1; j < t; j += 2)
                if (!PointInPolygon(gx0 + i * GridStep, gy0 + j * GridStep, poly)) return false;
        return true;
    }
}
```

> 实现注意（两处必须按此收口，否则测试会红）：
> 1. `NextHalfEdge` 里的角度必须用**节点坐标**算，不能用 `WallSegment` 原始端点（noding 后端点已被量化）。上面示例中 `Angle`/`AngleOut` 的占位实现要替换为：`AngleOut = Atan2(nodeXY[To].Y - nodeXY[From].Y, nodeXY[To].X - nodeXY[From].X)`，入边反向角 `inAngle = AngleOut(incoming) + π`，即把 `nodeXY` 传入这两个辅助函数。
> 2. 内接矩形四重循环在大房间是 O(n⁴)；`GridStep=100`、房间 40 m×40 m 时 n≈400 会超时。实现时先用 `ok` 行列前缀和把 `RectInside` 降为 O(1) 判定（每行/每列连续内含段），或对 `nx/ny > 200` 的房间回退到“逐行最大直方图”算法。**必须在实现里写明所选算法与其复杂度**，并保留 `LargestInscribedRect` 为唯一入口（不变量 10）。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomReconstructorTests"`
Expected: PASS 14/14。若 `Reconstruct_LShapedRoom_...` 因内接矩形搜索口径不同而红，修正实现而不是放宽断言（12 m² 是该 L 形的真实最大内接轴对齐矩形）。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/RoomReconstructor.cs tests/CadAgent.Data.Tests/RoomReconstructorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(semantic): 房间闭合环重建与最大内接轴对齐矩形"
```

### Task 5: `ObstacleCollector`（障碍集，含“存在但不可测”口径）

**Files:**
- Create: `src/CadAgent.Data/Semantic/ObstacleCollector.cs`
- Test: `tests/CadAgent.Data.Tests/ObstacleCollectorTests.cs`

**Interfaces:**
- Consumes: Task 1 `ObstacleItem`/`ObstacleSource`；Task 3 `WallSegment`；`WalkedEntity`；`SemanticOverlay.Annotations`；`NativeEntityParam`；`ExplodeEvidence`；`ConventionLibrary.ClassForLayer`。
- Produces:
  - `static class ObstacleCollector { static IReadOnlyList<ObstacleItem> Collect(IReadOnlyList<WalkedEntity> walked, SemanticOverlay overlay, IReadOnlyList<NativeEntityParam> native, IReadOnlyList<ExplodeEvidence> explode, IReadOnlyList<WallSegment> walls); }`
  - `static readonly IReadOnlyCollection<SemanticClass> ObstacleClasses`（= Wall, Column, Door, Window, Equipment, Device；**不含** Annotation/Auxiliary/Lighting/Axis/Room/Unknown）
  - `Kind` 口径：优先 native `ObjectName`（如 `TDbColumn`），否则 `Class.ToString()`。
  - 来源优先级：`Native > Explode > BlockFingerprint > LayerConvention`。
  - `GeometryAvailable=false` 的判定：bbox 为 null、分量非有限、或 `max-min < 1e-6` 双向退化且无 outline。**消费方必须按障碍处理**（#1 据此判 `Skipped(obstacle-geometry-unavailable)`）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/ObstacleCollectorTests.cs`:

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T5：障碍集采集——类别白名单、来源优先级、bbox 退化 → GeometryAvailable=false
/// （反假绿关键口径：不可测 ≠ 无障碍）、按句柄去重且顺序确定。</summary>
public class ObstacleCollectorTests
{
    private static NativeEntityParam Native(string h, SemanticClass c, string obj, double[]? bbox,
        bool readOk = true, string? layer = null)
        => new(h, obj, c, new Dictionary<string, string>(), bbox, DateTimeOffset.UnixEpoch, readOk, layer);

    private static ExplodeEvidence Explode(string h, double[]? bbox) => new(
        h, "TDbEquipment", "ImpEntity", "EQUIP-箱柜", bbox, true, 1, 0,
        Array.Empty<ExplodePrimitive>(), new Dictionary<string, string>(), null, DateTimeOffset.UnixEpoch);

    private static WalkedEntity Walked(string handle, string layer, SemanticClass cls,
        params (double X, double Y)[] pts)
        => new(new Line { StartPoint = (XYZ)new XY(pts[0].X, pts[0].Y), EndPoint = (XYZ)new XY(pts[^1].X, pts[^1].Y),
                Layer = new Layer(layer) },
            handle, layer, pts[0].X, pts[0].Y, "S0", pts);

    private static SemanticOverlay OverlayWith(string handle, SemanticClass cls)
    {
        var o = new SemanticOverlay();
        o.UpsertAnnotation(new SemanticAnnotation(handle, cls, Provenance.HumanConfirmed, 1.0, "人工确认", "S0"));
        return o;
    }

    [Fact]
    public void Collect_NativeColumn_BboxAndKindFromObjectName()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            new[] { Native("C1", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 600, 600 }) },
            Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(SemanticClass.Column, i.Class);
        Assert.Equal("TDbColumn", i.Kind);
        Assert.Equal(ObstacleSource.Native, i.Source);
        Assert.True(i.GeometryAvailable);
        Assert.Equal(new[] { 0d, 0, 600, 600 }, i.Bbox);
    }

    [Fact]
    public void Collect_DegenerateBbox_IsObstacleWithGeometryUnavailable()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            new[] { Native("C2", SemanticClass.Column, "TDbColumn", new[] { 100d, 100, 100, 100 }) },
            Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.False(i.GeometryAvailable);      // 不可测
        Assert.Null(i.Bbox);
    }

    [Fact]
    public void Collect_ReadNotOk_DoesNotProduceNativeItem()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), OverlayWith("C3", SemanticClass.Column),
            new[] { Native("C3", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 600, 600 }, readOk: false) },
            Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(ObstacleSource.LayerConvention, i.Source);   // 退回标注来源，不冒充 native
        Assert.False(i.GeometryAvailable);
    }

    [Fact]
    public void Collect_SameHandleInNativeAndExplode_DedupesToHigherPriority()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            new[] { Native("E1", SemanticClass.Equipment, "TDbEquipment", new[] { 0d, 0, 500, 300 }) },
            new[] { Explode("E1", new[] { 10d, 10, 520, 320 }) },
            Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(ObstacleSource.Native, i.Source);
        Assert.Equal(new[] { 0d, 0, 500, 300 }, i.Bbox);
    }

    [Fact]
    public void Collect_NonObstacleClasses_Excluded()
    {
        var overlay = new SemanticOverlay();
        foreach (var (h, c) in new[]
        {
            ("A1", SemanticClass.Annotation), ("A2", SemanticClass.Auxiliary),
            ("A3", SemanticClass.Lighting), ("A4", SemanticClass.Axis),
            ("A5", SemanticClass.Room), ("A6", SemanticClass.Unknown),
        })
            overlay.UpsertAnnotation(new SemanticAnnotation(h, c, Provenance.LayerInference, 0.8, "", "S0"));

        var walked = new[]
        {
            Walked("A1", "TEL_TEXT", SemanticClass.Annotation, (0, 0), (100, 0)),
            Walked("A3", "DIM-照明", SemanticClass.Lighting, (0, 0), (100, 0)),
        };
        Assert.Empty(ObstacleCollector.Collect(walked, overlay,
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>()));
    }

    [Fact]
    public void Collect_WallsComeFromWallSegmentsWithOutline()
    {
        var walls = new[]
        {
            new WallSegment("W1", 0, 0, 6000, 0, 240, 3000, false, WallSource.ExplodeCenterline, "S0", false),
        };
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), walls);

        var i = Assert.Single(items);
        Assert.Equal(SemanticClass.Wall, i.Class);
        Assert.Equal(ObstacleSource.Explode, i.Source);
        Assert.Equal(new[] { 0d, 0, 6000, 0 }, i.Outline);
        Assert.True(i.GeometryAvailable);
    }

    [Fact]
    public void Collect_ConventionLayerDoor_IncludedWithWalkedOutline()
    {
        var walked = new[] { Walked("D1", "A建筑-C门窗", SemanticClass.Door, (0, 0), (900, 0)) };
        var items = ObstacleCollector.Collect(walked, new SemanticOverlay(),
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(SemanticClass.Door, i.Class);
        Assert.Equal(ObstacleSource.LayerConvention, i.Source);
        Assert.Equal(new[] { 0d, 0, 900, 0 }, i.Outline);
        Assert.Equal("S0", i.SheetId);
    }

    [Fact]
    public void Collect_OutputIsOrderedByHandleOrdinal()
    {
        var native = new[]
        {
            Native("Z9", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 10, 10 }),
            Native("A1", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 10, 10 }),
        };
        var items = ObstacleCollector.Collect(Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            native, Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());
        Assert.Equal(new[] { "A1", "Z9" }, items.Select(i => i.Handle));
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ObstacleCollectorTests"`
Expected: 编译失败（`ObstacleCollector` 不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Data/Semantic/ObstacleCollector.cs`:

```csharp
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 障碍集采集（切片#2 spec §7）。只做“有哪些东西不能压”，不做净距判定（那是 #1 的 ClearanceChecker）。
/// 来源优先级 Native &gt; Explode &gt; BlockFingerprint &gt; LayerConvention；同句柄去重后按 Handle 序输出（确定性）。
/// GeometryAvailable=false ＝“存在但不可测”：bbox 缺失/非有限/双向退化且无 outline。
/// 消费方**必须**按障碍处理，不得当作无障碍（反假绿，spec §11）。
/// </summary>
public static class ObstacleCollector
{
    public static readonly IReadOnlyCollection<SemanticClass> ObstacleClasses = new[]
    {
        SemanticClass.Wall, SemanticClass.Column, SemanticClass.Door,
        SemanticClass.Window, SemanticClass.Equipment, SemanticClass.Device,
    };

    private const double Degenerate = 1e-6;

    public static IReadOnlyList<ObstacleItem> Collect(
        IReadOnlyList<WalkedEntity> walked,
        SemanticOverlay overlay,
        IReadOnlyList<NativeEntityParam> native,
        IReadOnlyList<ExplodeEvidence> explode,
        IReadOnlyList<WallSegment> walls)
    {
        var map = new Dictionary<string, ObstacleItem>(StringComparer.Ordinal);

        // 1) 墙：来自已收敛的 WallSegment（三源优先级已在 WallGeometryBuilder 决定）
        foreach (var w in walls)
            Put(map, new ObstacleItem(w.Handle, SemanticClass.Wall, "Wall",
                BboxOf(w.X1, w.Y1, w.X2, w.Y2), new[] { w.X1, w.Y1, w.X2, w.Y2 },
                ToSource(w.Source), w.SheetId, true));

        // 2) 图层约定/人工确认（最低优先级，先入表，后续被高优先级覆盖）
        var annotated = overlay.Annotations
            .Where(a => ObstacleClasses.Contains(a.Class))
            .GroupBy(a => a.TargetHandle, StringComparer.Ordinal)
            .Select(g => (Handle: g.Key, Class: g.OrderByDescending(a => a.Confidence).First().Class,
                          Sheet: g.First().SheetId))
            .ToList();
        var walkedByHandle = walked.GroupBy(w => w.HandlePath, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var a in annotated)
        {
            walkedByHandle.TryGetValue(a.Handle, out var w);
            var outline = OutlineOf(w);
            Put(map, new ObstacleItem(a.Handle, a.Class, a.Class.ToString(),
                BboxOfOutline(outline), outline, ObstacleSource.LayerConvention,
                a.Sheet ?? w?.SheetId, GeometryAvailable: IsAvailable(BboxOfOutline(outline), outline)));
        }
        foreach (var w in walked)      // 无标注但图层约定命中
        {
            var cls = ConventionLibrary.ClassForLayer(w.CanonicalLayer);
            if (!ObstacleClasses.Contains(cls)) continue;
            var outline = OutlineOf(w);
            Put(map, new ObstacleItem(w.HandlePath, cls, cls.ToString(),
                BboxOfOutline(outline), outline, ObstacleSource.LayerConvention,
                w.SheetId, GeometryAvailable: IsAvailable(BboxOfOutline(outline), outline)));
        }

        // 3) 炸开证据
        foreach (var e in explode)
        {
            var cls = ClassOf(e.RxClass, overlay, e.Handle);
            if (!ObstacleClasses.Contains(cls)) continue;
            Put(map, new ObstacleItem(e.Handle, cls, e.RxClass, e.Bbox, null,
                ObstacleSource.Explode, null, IsAvailable(e.Bbox, null)));
        }

        // 4) COM 原生读参（最高优先级；ReadOk=false 一律忽略——空读≠不存在）
        foreach (var n in native)
        {
            if (!n.ReadOk) continue;
            var cls = n.Class != SemanticClass.Unknown ? n.Class
                    : ConventionLibrary.ClassForLayer(n.Layer ?? "");
            if (!ObstacleClasses.Contains(cls)) continue;
            Put(map, new ObstacleItem(n.Handle, cls, n.ObjectName, n.Bbox, null,
                ObstacleSource.Native, null, IsAvailable(n.Bbox, null)));
        }

        return map.Values.OrderBy(i => i.Handle, StringComparer.Ordinal).ToList();
    }

    private static ObstacleSource ToSource(WallSource s) => s switch
    {
        WallSource.ExplodeCenterline => ObstacleSource.Explode,
        WallSource.NativeParams => ObstacleSource.Native,
        _ => ObstacleSource.LayerConvention,
    };

    /// <summary>高优先级覆盖低优先级；同级保留先入者（墙 → 标注 → 炸开 → native 的顺序里，后者优先级更高）。</summary>
    private static void Put(Dictionary<string, ObstacleItem> map, ObstacleItem item)
    {
        if (!map.TryGetValue(item.Handle, out var cur)) { map[item.Handle] = item; return; }
        if (Rank(item.Source) >= Rank(cur.Source))
            map[item.Handle] = item with
            {
                SheetId = item.SheetId ?? cur.SheetId,
                Outline = item.Outline ?? cur.Outline,
                Bbox = item.Bbox ?? cur.Bbox,
                GeometryAvailable = item.GeometryAvailable || cur.GeometryAvailable,
            };
    }

    private static int Rank(ObstacleSource s) => s switch
    {
        ObstacleSource.Native => 3,
        ObstacleSource.Explode => 2,
        ObstacleSource.BlockFingerprint => 1,
        _ => 0,
    };

    private static SemanticClass ClassOf(string rxClass, SemanticOverlay overlay, string handle)
    {
        var ann = overlay.Annotations.FirstOrDefault(a =>
            string.Equals(a.TargetHandle, handle, StringComparison.Ordinal));
        if (ann is not null && ObstacleClasses.Contains(ann.Class)) return ann.Class;
        if (rxClass.StartsWith("TDbWall", StringComparison.Ordinal)) return SemanticClass.Wall;
        if (rxClass.StartsWith("TDbColumn", StringComparison.Ordinal)) return SemanticClass.Column;
        if (rxClass.StartsWith("TDbEquipment", StringComparison.Ordinal)) return SemanticClass.Equipment;
        return SemanticClass.Unknown;
    }

    private static IReadOnlyList<double>? OutlineOf(WalkedEntity? w)
    {
        if (w is null || w.WorldPoints.Count < 2) return null;
        var list = new List<double>(w.WorldPoints.Count * 2);
        foreach (var p in w.WorldPoints) { list.Add(p.X); list.Add(p.Y); }
        return list;
    }

    private static double[]? BboxOfOutline(IReadOnlyList<double>? outline)
    {
        if (outline is null || outline.Count < 4) return null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < outline.Count; i += 2)
        {
            minX = Math.Min(minX, outline[i]); maxX = Math.Max(maxX, outline[i]);
            minY = Math.Min(minY, outline[i + 1]); maxY = Math.Max(maxY, outline[i + 1]);
        }
        return new[] { minX, minY, maxX, maxY };
    }

    private static double[] BboxOf(double x1, double y1, double x2, double y2) =>
        new[] { Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2) };

    /// <summary>bbox 缺失/非有限/双向退化且无 outline → 不可测。</summary>
    private static bool IsAvailable(double[]? bbox, IReadOnlyList<double>? outline)
    {
        if (bbox is not null && bbox.Length == 4 && bbox.All(double.IsFinite)
            && (bbox[2] - bbox[0] >= Degenerate || bbox[3] - bbox[1] >= Degenerate))
            return true;
        return outline is { Count: >= 4 };
    }
}
```

> `BboxOf` 返回非空数组，但 `IsAvailable` 仍可能对墙段判 true——墙段来自 `WallGeometryBuilder`，已过滤零长段，因此恒 true；测试 `Collect_WallsComeFromWallSegmentsWithOutline` 钉住这一点。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ObstacleCollectorTests"`
Expected: PASS 8/8。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/ObstacleCollector.cs tests/CadAgent.Data.Tests/ObstacleCollectorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(semantic): 障碍集采集与不可测口径"
```

---

### Task 6: `DeepReadPolicy`（纯函数判定与降级原因）

**Files:**
- Create: `src/CadAgent.Data/Semantic/DeepReadPolicy.cs`
- Test: `tests/CadAgent.Data.Tests/DeepReadPolicyTests.cs`

**Interfaces:**
- Consumes: 无（纯函数，不引 COM/桥/文件）。
- Produces:
  - `sealed record DeepReadInputs(bool RuntimeIsAcad, bool BridgeAvailable, string? BridgeProblem, bool FontPreflightOk, string? MissingFontHint, bool ForeignInstanceRunning, int TchClassCount, bool UserOptedOut)`
  - `sealed record DeepReadDecision(bool RunNative, bool RunExplode, string? SkipReason, string? Guidance)`
  - `static class DeepReadPolicy { static DeepReadDecision Decide(DeepReadInputs inputs); }`
  - `SkipReason` 取值集合（常量，CLI 审计与 stdout 逐字使用）：`opted-out` / `census-zero` / `runtime-not-acad` / `foreign-instance` / `font-missing` / `bridge-unavailable`（**部分降级**：`RunNative=true, RunExplode=false`）。
  - 判定优先序（写进实现注释与测试）：`opted-out → census-zero → runtime-not-acad → foreign-instance → font-missing → bridge-unavailable`。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/DeepReadPolicyTests.cs`:

```csharp
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T6：深读判定纯函数——每个降级原因一条用例，并钉住优先序与“部分降级”口径。</summary>
public class DeepReadPolicyTests
{
    private static DeepReadInputs Ok(
        bool runtimeIsAcad = true, bool bridge = true, string? bridgeProblem = null,
        bool fonts = true, string? fontHint = null, bool foreign = false, int tch = 3257, bool optOut = false)
        => new(runtimeIsAcad, bridge, bridgeProblem, fonts, fontHint, foreign, tch, optOut);

    [Fact]
    public void Decide_AllGood_RunsBothChannels()
    {
        var d = DeepReadPolicy.Decide(Ok());
        Assert.True(d.RunNative);
        Assert.True(d.RunExplode);
        Assert.Null(d.SkipReason);
        Assert.Null(d.Guidance);
    }

    [Fact]
    public void Decide_UserOptedOut_SkipsBothWithoutGuidance()
    {
        var d = DeepReadPolicy.Decide(Ok(optOut: true));
        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("opted-out", d.SkipReason);
        Assert.Null(d.Guidance);          // 用户显式选择，不劝说
    }

    [Fact]
    public void Decide_CensusZero_SkipsBoth()
    {
        var d = DeepReadPolicy.Decide(Ok(tch: 0));
        Assert.Equal("census-zero", d.SkipReason);
        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
    }

    [Fact]
    public void Decide_RuntimeNotAcad_SkipsWithEnvGuidance()
    {
        var d = DeepReadPolicy.Decide(Ok(runtimeIsAcad: false));
        Assert.Equal("runtime-not-acad", d.SkipReason);
        Assert.Contains("CADAGENT_RUNTIME=acad", d.Guidance);
    }

    [Fact]
    public void Decide_ForeignInstance_SkipsAndForbidsKill()
    {
        var d = DeepReadPolicy.Decide(Ok(foreign: true));
        Assert.Equal("foreign-instance", d.SkipReason);
        Assert.Contains("关闭", d.Guidance);
        Assert.DoesNotContain("taskkill", d.Guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decide_FontMissing_SkipsBothWithHumanChoiceGuidance()
    {
        var d = DeepReadPolicy.Decide(Ok(fonts: false, fontHint: "缺 tarch_elec.shx"));
        Assert.Equal("font-missing", d.SkipReason);
        Assert.Contains("tarch_elec.shx", d.Guidance);
        Assert.Contains("由人工决定", d.Guidance);
    }

    [Fact]
    public void Decide_BridgeUnavailable_PartialDegradeNativeOnly()
    {
        var d = DeepReadPolicy.Decide(Ok(bridge: false, bridgeProblem: "TRUSTEDPATHS 未包含桥目录"));
        Assert.True(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("bridge-unavailable", d.SkipReason);
        Assert.Contains("TRUSTEDPATHS", d.Guidance);
        Assert.Contains("CADAGENT_BRIDGE_DLL", d.Guidance);
    }

    [Fact]
    public void Decide_Precedence_OptOutBeatsEverything()
    {
        var d = DeepReadPolicy.Decide(Ok(optOut: true, runtimeIsAcad: false, bridge: false, tch: 0));
        Assert.Equal("opted-out", d.SkipReason);
    }

    [Fact]
    public void Decide_Precedence_CensusZeroBeforeRuntime()
    {
        Assert.Equal("census-zero", DeepReadPolicy.Decide(Ok(tch: 0, runtimeIsAcad: false)).SkipReason);
    }

    [Fact]
    public void Decide_Precedence_RuntimeBeforeForeignInstance()
    {
        Assert.Equal("runtime-not-acad",
            DeepReadPolicy.Decide(Ok(runtimeIsAcad: false, foreign: true)).SkipReason);
    }

    [Fact]
    public void Decide_Precedence_ForeignInstanceBeforeFont()
    {
        Assert.Equal("foreign-instance",
            DeepReadPolicy.Decide(Ok(foreign: true, fonts: false)).SkipReason);
    }

    [Fact]
    public void Decide_Precedence_FontBeforeBridge()
    {
        Assert.Equal("font-missing",
            DeepReadPolicy.Decide(Ok(fonts: false, bridge: false)).SkipReason);
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~DeepReadPolicyTests"`
Expected: 编译失败（`DeepReadPolicy` 不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Data/Semantic/DeepReadPolicy.cs`:

```csharp
namespace CadAgent.Data.Semantic;

/// <summary>深读前置事实（由 CLI 采集后传入；本类型不做任何 IO）。</summary>
public sealed record DeepReadInputs(
    bool RuntimeIsAcad, bool BridgeAvailable, string? BridgeProblem,
    bool FontPreflightOk, string? MissingFontHint,
    bool ForeignInstanceRunning, int TchClassCount, bool UserOptedOut);

/// <summary>
/// 深读判定。SkipReason 描述“被降级的那部分”：部分降级（bridge-unavailable）时 RunNative 仍为 true。
/// Guidance 是给操作者的一次性明文指引（误拒可排障），不做劝说式文案。
/// </summary>
public sealed record DeepReadDecision(bool RunNative, bool RunExplode, string? SkipReason, string? Guidance);

/// <summary>
/// 纯函数判定是否深读（切片#2 spec §7/§11）。优先序固定：
/// opted-out → census-zero → runtime-not-acad → foreign-instance → font-missing → bridge-unavailable。
/// 前置检查失败一律**不启动 COM**（避免孤儿厂商实例，沿用切片B 的桥预检前置口径）。
/// </summary>
public static class DeepReadPolicy
{
    private static readonly DeepReadDecision Skip = new(false, false, null, null);

    public static DeepReadDecision Decide(DeepReadInputs i)
    {
        if (i.UserOptedOut)
            return new DeepReadDecision(false, false, "opted-out", null);

        if (i.TchClassCount <= 0)
            return new DeepReadDecision(false, false, "census-zero",
                "图纸无天正自定义类（census=0），无需深读");

        if (!i.RuntimeIsAcad)
            return new DeepReadDecision(false, false, "runtime-not-acad",
                "深读需 AutoCAD 运行时：设置 CADAGENT_RUNTIME=acad 后重扫（中望运行时不支持 TDb 读参）");

        if (i.ForeignInstanceRunning)
            return new DeepReadDecision(false, false, "foreign-instance",
                "检测到非本次启动的 CAD 实例：请先关闭该实例再重扫（不会代为结束他方会话）");

        if (!i.FontPreflightOk)
            return new DeepReadDecision(false, false, "font-missing",
                $"缺失字体将弹出模态框并阻塞自动化：{i.MissingFontHint}。" +
                "由人工决定“忽略缺失 SHX”或指定替换字体后重扫（不代点）");

        if (!i.BridgeAvailable)
            return new DeepReadDecision(true, false, "bridge-unavailable",
                $"深度读不可用（{i.BridgeProblem}）：仅执行 COM 读参。" +
                "如需中心线/炸开证据，请把桥目录加入 TRUSTEDPATHS，或用 CADAGENT_BRIDGE_DLL 指定桥 DLL 绝对路径");

        return new DeepReadDecision(true, true, null, null);
    }
}
```

> `Skip` 字段未被使用会导致编译告警（本仓库告警会进门禁输出）——删掉该字段，或让 `census-zero` 分支复用它。实现时二选一，不要留未使用成员。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~DeepReadPolicyTests"`
Expected: PASS 12/12。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/DeepReadPolicy.cs tests/CadAgent.Data.Tests/DeepReadPolicyTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(semantic): 深读判定纯函数与降级原因口径"
```

### Task 7: CLI 默认自动化接线（`--auto-deep` / `--no-deep` + 墙体→房间→障碍落盘）

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.DeepRead.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（`SemanticScan` 内，既有 `--native`/`--explode` 块之后、stdout 组装之前）
- Test: `tests/CadAgent.Cli.Tests/DeepReadAutoScanTests.cs`

**Interfaces:**
- Consumes: Task 3/4/5/6 的 `WallGeometryBuilder.Build`、`RoomReconstructor.Reconstruct`、`RoomReconstructor.AnchorFromWalked`、`ObstacleCollector.Collect`、`DeepReadPolicy.Decide`；既有 `CommandRouter.RuntimeFactory` / `ResolveRuntimeName()` / `CreateRuntimeInstance("acad")` / `AcadRuntime.CheckBridgeAvailability()` / `VendorGuard` / `SemanticOverlayPath(agentDir)` / `BlockWalker.Walk` / `RoomNameLexicon.Resolve` / `UnparsedCensus`；stdout 既有键（`version/annotations/ambiguous/sheets/...`）。
- Produces:
  - `internal static DeepReadInputs CollectDeepReadInputs(string[] args, DrawingSession drawing, UnparsedCensus census)`
  - `internal static FontPreflight CheckFontPreflight(DrawingSession drawing)`；`internal sealed record FontPreflight(bool Ok, string? MissingHint)`
  - `internal static void ApplyRoomArtifacts(SemanticOverlay overlay, IReadOnlyList<WallSegment> walls, IReadOnlyList<WalkedEntity> walked, IReadOnlyList<SkillPackage>? packages, string? drawingHash)` → 计算候选与障碍并写 overlay，**保留同 Id 且 PolygonHash 未变的既有确认**
  - `internal static bool MarkStaleRooms(SemanticOverlay overlay, string drawingHash)`（Task 8 复用）
  - stdout 加性键：`roomCandidates`（int）、`obstacles`（int）、`deepRead`（对象 `{ native, explode, degraded, reason, guidance }`，无深读时 `native=0, explode=0, degraded=false, reason="opted-out"|"census-zero"|…`）
  - 审计 kind：`deep-read-attempted`、`deep-read-degraded`、`room-candidates`、`obstacles-collected`
  - 旗标：`--no-deep`（关闭自动深读）；`--auto-deep`（显式开启，与默认等价，为可读性保留）；`--native`/`--explode` 显式给出时行为逐字不变（不叠加自动路径）

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/DeepReadAutoScanTests.cs`:

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>切片#2 T7：scan 默认自动深读——census-zero/非 acad/显式 --no-deep 三条降级路径都不得激活 COM；
/// stdout 加性三键恒在；旧键逐字不变；房间候选与障碍落 overlay 且确认状态在重扫后保留。</summary>
public class DeepReadAutoScanTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deepread-scan-" + Guid.NewGuid().ToString("N"));
    private readonly Func<ICadRuntime?>? _origFactory = CommandRouter.RuntimeFactory;
    private readonly string? _origRuntime = Environment.GetEnvironmentVariable("CADAGENT_RUNTIME");
    private int _runtimeCreations;

    public DeepReadAutoScanTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        CommandRouter.RuntimeFactory = _origFactory;
        if (_origRuntime is null) Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", null);
        else Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", _origRuntime);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private ICadRuntime? MustNotCreateRuntime()
    {
        _runtimeCreations++;
        throw new InvalidOperationException("降级路径不得构造运行时");
    }

    private string PlainDxf()
    {
        string p = Path.Combine(_dir, "plain.dwg");
        File.WriteAllText(Path.Combine(_dir, "plain.dxf"),
            "0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n");
        return p;      // 无天正类 → census 0
    }

    private (int Code, string Stdout, string Stderr) Scan(params string[] extra)
    {
        var args = new List<string> { "semantic", "scan", "--drawing", PlainDxf() };
        args.AddRange(extra);
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--agent-dir").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private static JsonElement Json(string stdout) => JsonDocument.Parse(stdout).RootElement;

    [Fact]
    public void Scan_CensusZero_SkipsDeepReadWithoutTouchingRuntime()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");

        var (code, stdout, _) = Scan();

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("census-zero", deep.GetProperty("reason").GetString());
        Assert.False(deep.GetProperty("degraded").GetBoolean());
        Assert.Equal(0, Json(stdout).GetProperty("roomCandidates").GetInt32());
        Assert.Equal(0, Json(stdout).GetProperty("obstacles").GetInt32());
    }

    [Fact]
    public void Scan_NoDeepFlag_ReportsOptedOutAndKeepsLegacyKeys()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");

        var (code, stdout, _) = Scan("--no-deep");

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var root = Json(stdout);
        Assert.Equal("opted-out", root.GetProperty("deepRead").GetProperty("reason").GetString());
        foreach (var legacy in new[] { "version", "annotations", "ambiguous", "sheets" })
            Assert.True(root.TryGetProperty(legacy, out _), $"旧键缺失: {legacy}");
    }

    [Fact]
    public void Scan_RuntimeNotAcad_DegradesWithGuidanceAndExitZero()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");

        var (code, stdout, stderr) = Scan();

        Assert.Equal(0, code);                                   // 理解侧降级不阻断
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("runtime-not-acad", deep.GetProperty("reason").GetString());
        Assert.True(deep.GetProperty("degraded").GetBoolean());
        Assert.Contains("CADAGENT_RUNTIME=acad", stderr);
        Assert.Contains("CADAGENT_RUNTIME=acad", deep.GetProperty("guidance").GetString());
    }

    [Fact]
    public void Scan_ExplicitNativeFlag_DoesNotDoubleRunAutoPath()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");

        var (code, stdout, _) = Scan("--native");

        Assert.Equal(0, code);
        // 显式 --native 走既有路径：不产生 deepRead.reason（自动路径未介入）
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("explicit-flag", deep.GetProperty("reason").GetString());
        Assert.Equal(0, Json(stdout).GetProperty("nativeRead").GetInt32());
    }

    [Fact]
    public void ApplyRoomArtifacts_PreservesConfirmationAcrossRescan()
    {
        var overlay = new SemanticOverlay();
        var walls = new[]
        {
            new WallSegment("w1", 0, 0, 6000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("w2", 6000, 0, 6000, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("w3", 6000, 4000, 0, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("w4", 0, 4000, 0, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };
        var walked = new[]
        {
            new CadAgent.Data.Semantic.WalkedEntity(
                new ACadSharp.Entities.TextEntity { Value = "商铺", Height = 250,
                    InsertPoint = new CSMath.XYZ(3000, 2000, 0) },
                "t1", "0dt", 3000, 2000, "S0", new[] { (3000d, 2000d) }),
        };
        string hash = "hash-1";

        CommandRouter.ApplyRoomArtifacts(overlay, walls, walked, packages: null, hash);
        Assert.Single(overlay.RoomCandidates);
        var id = overlay.RoomCandidates[0].Id;

        // 人工确认
        overlay.UpsertRoomCandidate(overlay.RoomCandidates[0] with
        { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });

        // 同图重扫：确认必须保留
        CommandRouter.ApplyRoomArtifacts(overlay, walls, walked, packages: null, hash);
        var after = Assert.Single(overlay.RoomCandidates);
        Assert.Equal(id, after.Id);
        Assert.True(after.Confirmed);

        // 图纸变了：确认失效为 stale（Confirmed 归 false）
        bool marked = CommandRouter.MarkStaleRooms(overlay, "hash-2");
        Assert.True(marked);
        Assert.False(overlay.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void ApplyRoomArtifacts_SkillRoomNames_ExtendLexicon()
    {
        var overlay = new SemanticOverlay();
        var walked = new[]
        {
            new CadAgent.Data.Semantic.WalkedEntity(
                new ACadSharp.Entities.TextEntity { Value = "变配电站", Height = 250,
                    InsertPoint = new CSMath.XYZ(100, 100, 0) },
                "t2", "0dt", 100, 100, "S0", new[] { (100d, 100d) }),
        };
        var pkg = new SkillPackage
        {
            Manifest = new SkillManifest("t", "1.0.0", "", "", ""),
            RoomNames = new[] { "变配电站" },
        };

        CommandRouter.ApplyRoomArtifacts(overlay, Array.Empty<WallSegment>(), walked,
            new[] { pkg }, "hash-1");

        var c = Assert.Single(overlay.RoomCandidates);
        Assert.Equal("变配电站", c.Name);
        Assert.True(c.Flags.HasFlag(RoomCandidateFlags.Assumed));   // 无墙环
    }
}
```

> `CommandRouter.Run(args, stdout, stderr)` 的实际签名以 `src/CadAgent.Cli/CommandRouter.cs` 为准（既有 CLI 测试如 `CommandRouterTests.cs` 用的就是它）；`--agent-dir` 的传法照抄既有测试，别新造。

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~DeepReadAutoScanTests"`
Expected: 编译失败（`CollectDeepReadInputs`/`ApplyRoomArtifacts`/`MarkStaleRooms`/`deepRead` 键不存在）。

- [ ] **Step 3: 实现 `CommandRouter.DeepRead.cs`**

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Core.Skills;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#2：scan 的默认自动深读编排（spec §7/§9/§11）。
/// 职责边界：本文件只做 IO 编排（前置检查、运行时构造、审计、overlay 落盘）；
/// 判定逻辑在 DeepReadPolicy（纯函数），几何在 WallGeometryBuilder/RoomReconstructor/ObstacleCollector。
/// 硬约束：前置检查失败**先于**任何运行时构造（不激活 COM，避免孤儿厂商实例）；
/// 一切降级 exit 0 + 审计 + stderr 明文（理解侧降级不阻断）。
/// </summary>
public static partial class CommandRouter
{
    internal sealed record FontPreflight(bool Ok, string? MissingHint);

    /// <summary>采集深读前置事实（不做判定、不启 COM）。TchClassCount 来自 census 各类计数之和。</summary>
    internal static DeepReadInputs CollectDeepReadInputs(string[] args, DrawingSession drawing, UnparsedCensus census)
    {
        bool runtimeIsAcad;
        try { runtimeIsAcad = ResolveRuntimeName() == "acad"; }
        catch (CadRuntimeException) { runtimeIsAcad = false; }   // 未知厂商名：交由既有硬失败路径处理

        var bridge = AcadRuntime.CheckBridgeAvailability();       // 纯只读：DLL 解析 + 空桩扫描 + TRUSTEDPATHS
        var fonts = CheckFontPreflight(drawing);
        return new DeepReadInputs(
            RuntimeIsAcad: runtimeIsAcad,
            BridgeAvailable: bridge.Available,
            BridgeProblem: bridge.Problem,
            FontPreflightOk: fonts.Ok,
            MissingFontHint: fonts.MissingHint,
            ForeignInstanceRunning: VendorGuard.ForeignInstanceRunning(VendorProfiles.Acad),
            TchClassCount: census.Classes?.Sum(c => c.Count) ?? 0,
            UserOptedOut: args.Contains("--no-deep"));
    }

    /// <summary>
    /// 字体前置检查（best-effort）：图纸文字样式引用的 SHX/TTF 若在“图纸同目录 / %WINDIR%\Fonts /
    /// CADAGENT_FONT_PATHS（分号分隔）”都找不到 → 判定会弹“缺少 SHX”模态框并阻塞自动化，交人工决定。
    /// 不是保证：漏判时仍有桥看门狗（≥3600s）兜底，误判时人工可 --no-deep 绕过。
    /// </summary>
    internal static FontPreflight CheckFontPreflight(DrawingSession drawing)
    {
        var dirs = new List<string>();
        try { dirs.Add(Path.GetDirectoryName(Path.GetFullPath(drawing.SourcePath))!); } catch { }
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts"));
        var extra = Environment.GetEnvironmentVariable("CADAGENT_FONT_PATHS");
        if (!string.IsNullOrWhiteSpace(extra))
            dirs.AddRange(extra.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        var missing = new List<string>();
        foreach (var style in drawing.Doc.TextStyles)
        {
            foreach (var raw in new[] { style.Font?.FileName, style.Font?.BigFontFileName })
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string name = Path.GetFileName(raw!);
                if (dirs.Any(d => File.Exists(Path.Combine(d, name)))) continue;
                if (!missing.Contains(name, StringComparer.OrdinalIgnoreCase)) missing.Add(name);
            }
        }
        return missing.Count == 0
            ? new FontPreflight(true, null)
            : new FontPreflight(false, "缺 " + string.Join(", ", missing.OrderBy(x => x, StringComparer.Ordinal)));
    }

    /// <summary>
    /// 由墙段 + 遍历实体 + 词表算出房间候选与障碍集并落 overlay。
    /// 确认状态保留规则：同 Id 且 PolygonHash 未变 → 继承 Confirmed/ConfirmedBy/ConfirmedTs；
    /// 其余一律重置为未确认（几何变了，旧确认不再成立）。障碍集整表替换（本轮事实）。
    /// </summary>
    internal static void ApplyRoomArtifacts(SemanticOverlay overlay, IReadOnlyList<WallSegment> walls,
        IReadOnlyList<WalkedEntity> walked, IReadOnlyList<SkillPackage>? packages, string? drawingHash)
    {
        var lexicon = RoomNameLexicon.Resolve(packages);
        var anchors = new List<RoomAnchor>();
        foreach (var w in walked)
        {
            if (w.Entity is not ACadSharp.Entities.TextEntity t) continue;
            string name = (t.Value ?? "").Trim();
            if (name.Length == 0 || !lexicon.Contains(name)) continue;
            anchors.Add(RoomReconstructor.AnchorFromWalked(w, name));
        }

        var candidates = RoomReconstructor.Reconstruct(walls, anchors);
        var previous = overlay.RoomCandidates.ToDictionary(c => c.Id, StringComparer.Ordinal);
        overlay.RoomCandidates.Clear();
        foreach (var c in candidates)
        {
            if (previous.TryGetValue(c.Id, out var old)
                && string.Equals(old.PolygonHash, c.PolygonHash, StringComparison.Ordinal)
                && old.Confirmed)
            {
                overlay.UpsertRoomCandidate(c with
                { Confirmed = true, ConfirmedBy = old.ConfirmedBy, ConfirmedTs = old.ConfirmedTs });
            }
            else overlay.UpsertRoomCandidate(c);
        }

        overlay.Obstacles.Clear();
        foreach (var o in ObstacleCollector.Collect(walked, overlay,
                     overlay.NativeEntities, overlay.ExplodeEvidence, walls))
            overlay.UpsertObstacle(o);
    }

    /// <summary>图纸哈希变化 → 全部已确认候选失效（Confirmed=false，审计 room-stale 由调用方记）。返回是否有失效。</summary>
    internal static bool MarkStaleRooms(SemanticOverlay overlay, string drawingHash)
    {
        bool any = false;
        for (int i = 0; i < overlay.RoomCandidates.Count; i++)
        {
            var c = overlay.RoomCandidates[i];
            if (!c.Confirmed) continue;
            overlay.RoomCandidates[i] = c with { Confirmed = false, ConfirmedBy = null, ConfirmedTs = null };
            any = true;
        }
        return any;
    }
}
```

> `VendorGuard.ForeignInstanceRunning(...)` 若当前不存在，用既有 `VendorGuard.EnsureNoForeignInstance` 的探测部分抽一个只读方法（不得在其中抛异常/杀进程）；`VendorProfiles.Acad` 名称以 `src/CadAgent.Core/Cad/` 实际定义为准。`style.Font?.FileName` 的属性名以 ACadSharp 3.8.35 的 `TextStyle`/`FontDescriptor` 为准，若字段名不同按实际改，不要新增抽象层。

- [ ] **Step 4: 在 `SemanticScan` 里接线**

在 `src/CadAgent.Cli/CommandRouter.cs` 既有 `--explode` 块**之后**、stdout 组装之前插入：

```csharp
        // 切片#2：默认自动深读（--no-deep 关闭；显式 --native/--explode 时不叠加自动路径，旧行为逐字不变）。
        bool explicitDeepFlags = args.Contains("--native") || args.Contains("--explode");
        string deepReason = explicitDeepFlags ? "explicit-flag" : "opted-out";
        bool deepDegraded = false;
        string? deepGuidance = null;
        int deepNative = nativeRead, deepExplode = explodeRead;

        if (!explicitDeepFlags)
        {
            var inputs = CollectDeepReadInputs(args, drawing, drawing.Unparsed);
            var decision = DeepReadPolicy.Decide(inputs);
            deepReason = decision.SkipReason ?? "ok";
            deepGuidance = decision.Guidance;
            deepDegraded = decision.SkipReason is not null and not "census-zero" and not "opted-out";

            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                session, "semantic", "deep-read-attempted", drawingPath,
                JsonSerializer.Serialize(new
                {
                    runNative = decision.RunNative, runExplode = decision.RunExplode,
                    skipReason = decision.SkipReason, tchClasses = inputs.TchClassCount,
                    bridgeAvailable = inputs.BridgeAvailable, fontPreflightOk = inputs.FontPreflightOk,
                    foreignInstance = inputs.ForeignInstanceRunning,
                }), hash, hash, "", ""));

            if (decision.SkipReason is not null)
            {
                if (deepDegraded)
                {
                    audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                        session, "semantic", "deep-read-degraded", drawingPath,
                        JsonSerializer.Serialize(new { reason = decision.SkipReason, guidance = decision.Guidance }),
                        hash, hash, "", ""));
                    stderr.WriteLine($"自动深读降级（{decision.SkipReason}）：{decision.Guidance}");
                }
            }
            else
            {
                // 真跑：native → explode 复用既有两条通道（各自 try/catch 与降级审计已存在），
                // 然后统一算墙体/房间/障碍并落 overlay。
                (deepNative, deepExplode) = RunDeepReadChannels(drawing, drawingPath, result.Overlay,
                    audit, op, session, hash, decision, stderr);

                var walked = BlockWalker.Walk(drawing.Doc, drawing.Sheets).ToList();
                var walls = WallGeometryBuilder.Build(walked, result.Overlay.NativeEntities,
                    result.Overlay.ExplodeEvidence, result.Overlay);
                ApplyRoomArtifacts(result.Overlay, walls, walked, packages, hash);

                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                    session, "semantic", "room-candidates", drawingPath,
                    JsonSerializer.Serialize(new
                    {
                        count = result.Overlay.RoomCandidates.Count,
                        confirmed = result.Overlay.RoomCandidates.Count(c => c.Confirmed),
                        assumed = result.Overlay.RoomCandidates.Count(c => c.Flags.HasFlag(RoomCandidateFlags.Assumed)),
                        rotated = result.Overlay.RoomCandidates.Count(c => c.Flags.HasFlag(RoomCandidateFlags.Rotated)),
                        unassigned = result.Overlay.RoomCandidates.Count(c => c.Flags.HasFlag(RoomCandidateFlags.Unassigned)),
                        walls = walls.Count,
                    }), hash, hash, "", ""));
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                    session, "semantic", "obstacles-collected", drawingPath,
                    JsonSerializer.Serialize(new
                    {
                        count = result.Overlay.Obstacles.Count,
                        unavailable = result.Overlay.Obstacles.Count(o => !o.GeometryAvailable),
                    }), hash, hash, "", ""));
                result.Overlay.Save(overlayPath);
            }
        }
```

stdout 匿名对象里追加三个键（位置放在既有加性键之后，旧键顺序与名字不动）：

```csharp
            roomCandidates = result.Overlay.RoomCandidates.Count,
            obstacles = result.Overlay.Obstacles.Count,
            deepRead = new
            {
                native = deepNative,
                explode = deepExplode,
                degraded = deepDegraded,
                reason = deepReason,
                guidance = deepGuidance ?? "",
            },
```

`RunDeepReadChannels` 是把既有 `--native` 与 `--explode` 两段代码**提取为同一个私有方法**（单一入口，不变量 10），返回 `(int nativeRead, int explodeRead)`；提取后原 `if (args.Contains("--native"))` / `if (args.Contains("--explode"))` 两块改为调用它，保证显式旗标与自动路径走的是同一份代码——否则就是“两个抄本互相印证”。

- [ ] **Step 5: 运行确认通过 + CLI 全量回归**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~DeepReadAutoScanTests"`
Expected: PASS 6/6。
Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj`
Expected: 全绿（既有 scan/stdout 断言用例 0 失败——若有失败，先确认是不是旧键顺序被动过，加性原则不允许改旧键）。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.DeepRead.cs src/CadAgent.Cli/CommandRouter.cs tests/CadAgent.Cli.Tests/DeepReadAutoScanTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(cli): 扫描默认自动深读并落房间候选与障碍集"
```

### Task 8: 房间确认单一入口 + CLI `semantic rooms` / `confirm-room`

**Files:**
- Create: `src/CadAgent.Data/Semantic/RoomConfirmationService.cs`
- Create: `src/CadAgent.Cli/CommandRouter.Rooms.cs`
- Modify: `src/CadAgent.Core/RoomModel.cs`（`RoomCandidate` 末尾加可选 `bool Rejected = false`）
- Modify: `src/CadAgent.Core/SemanticOverlay.cs`（加 `string? RoomSourceHash`，JSON 加性）
- Modify: `src/CadAgent.Cli/CommandRouter.DeepRead.cs`（`ApplyRoomArtifacts` 写 `RoomSourceHash`、保留 `Rejected`）
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（`semantic` 子命令路由增 `rooms` / `confirm-room`）
- Test: `tests/CadAgent.Data.Tests/RoomConfirmationServiceTests.cs`
- Test: `tests/CadAgent.Cli.Tests/RoomConfirmCliTests.cs`

**Interfaces:**
- Consumes: Task 1 `RoomCandidate`/`SemanticOverlay`；Task 7 `ApplyRoomArtifacts`/`MarkStaleRooms`；既有 `IAuditStore`/`AuditEntry`/`OperatorIdentity`。
- Produces（CLI 与 View 共用同一入口，不变量 10 单点同源）：
  - `sealed record RoomConfirmResult(bool Ok, string Error, RoomCandidate? Candidate)`
  - `static class RoomConfirmationService`：
    - `static RoomConfirmResult Confirm(SemanticOverlay overlay, string id, string confirmedBy, string currentDrawingHash)`
    - `static RoomConfirmResult Reject(SemanticOverlay overlay, string id, string confirmedBy, string currentDrawingHash)`
    - `static IReadOnlyList<RoomCandidate> List(SemanticOverlay overlay, string? sheetId)`
  - CLI：`semantic rooms [--sheet <id>] [--json]`、`semantic confirm-room --id <id> [--reject] [--note <text>]`
  - 语义：`overlay.RoomSourceHash != currentDrawingHash` → 全部已确认候选失效，返回 `Ok=false, Error="房间候选已过期（图纸已变化），请重扫后重新确认"`，调用方记审计 `room-stale` 并 exit 1。驳回后 `Rejected=true`，重扫不得复活（`ApplyRoomArtifacts` 继承 `Rejected`）。

- [ ] **Step 1: 写服务层失败测试**

`tests/CadAgent.Data.Tests/RoomConfirmationServiceTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T8：确认/驳回单一入口——写入 Confirmed/ConfirmedBy、驳回不可复活、
/// 图纸哈希变化即 stale（fail-closed，不静默沿用旧确认）。</summary>
public class RoomConfirmationServiceTests
{
    private static RoomCandidate Cand(string id, string hash = "ph-1", bool confirmed = false, bool rejected = false)
        => new(id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
            new InscribeRect(0, 0, 6000, 4000), 24.0, 0.75, Provenance.NativeParameter,
            new[] { "w1" }, RoomCandidateFlags.None, hash, confirmed,
            confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null, rejected);

    [Fact]
    public void Confirm_SetsConfirmedByAndTimestamp()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1"));

        var r = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");

        Assert.True(r.Ok);
        Assert.True(r.Candidate!.Confirmed);
        Assert.Equal("Fake-msn", r.Candidate.ConfirmedBy);
        Assert.NotNull(r.Candidate.ConfirmedTs);
        Assert.True(o.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void Confirm_UnknownId_FailsClosed()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        var r = RoomConfirmationService.Confirm(o, "room-nope", "Fake-msn", "h1");
        Assert.False(r.Ok);
        Assert.Contains("room-nope", r.Error);
        Assert.Null(r.Candidate);
    }

    [Fact]
    public void Confirm_DrawingHashChanged_IsStaleAndRefused()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1", confirmed: true));

        var r = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h2");

        Assert.False(r.Ok);
        Assert.Contains("过期", r.Error);
        Assert.False(o.RoomCandidates[0].Confirmed);      // 旧确认已失效
        Assert.Null(o.RoomCandidates[0].ConfirmedBy);
    }

    [Fact]
    public void Confirm_RejectedCandidate_CannotBeRevived()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1", rejected: true));

        var r = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");

        Assert.False(r.Ok);
        Assert.Contains("已驳回", r.Error);
        Assert.False(o.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void Reject_SetsRejectedAndClearsConfirmation()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1", confirmed: true));

        var r = RoomConfirmationService.Reject(o, "room-t1", "Fake-msn", "h1");

        Assert.True(r.Ok);
        Assert.True(o.RoomCandidates[0].Rejected);
        Assert.False(o.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void Confirm_IsIdempotent()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1"));
        RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");
        var ts = o.RoomCandidates[0].ConfirmedTs;
        var second = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");
        Assert.True(second.Ok);
        Assert.Single(o.RoomCandidates);
        Assert.Equal(ts, o.RoomCandidates[0].ConfirmedTs);      // 重复确认不改时间戳
    }

    [Fact]
    public void List_FiltersBySheetAndOrdersById()
    {
        var o = new SemanticOverlay();
        o.UpsertRoomCandidate(Cand("room-b") with { SheetId = "S1" });
        o.UpsertRoomCandidate(Cand("room-a") with { SheetId = "S0" });
        o.UpsertRoomCandidate(Cand("room-c") with { SheetId = "S0" });

        var s0 = RoomConfirmationService.List(o, "S0");
        Assert.Equal(new[] { "room-a", "room-c" }, s0.Select(c => c.Id));
        Assert.Equal(3, RoomConfirmationService.List(o, null).Count);
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomConfirmationServiceTests"`
Expected: 编译失败（`RoomConfirmationService`、`RoomSourceHash`、`Rejected` 不存在）。

- [ ] **Step 3: 加字段与服务实现**

`src/CadAgent.Core/RoomModel.cs`：`RoomCandidate` 末位追加可选参数（既有构造点逐字兼容）：

```csharp
    bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs, bool Rejected = false);
```

`src/CadAgent.Core/SemanticOverlay.cs`：`Obstacles` 之后加

```csharp
    // 切片#2（spec §11）：房间候选所依据的图纸哈希——重扫后不一致即全部确认失效（stale）。
    // JSON 加性：旧 overlay 无此字段 → null（视为“无候选依据”，确认一律 fail-closed）。
    public string? RoomSourceHash { get; set; }
```

`Load` 里不需要额外归一（可空引用类型），但要在 `Save` 前确保 `Version++` 既有逻辑不变。

`src/CadAgent.Data/Semantic/RoomConfirmationService.cs`:

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

public sealed record RoomConfirmResult(bool Ok, string Error, RoomCandidate? Candidate);

/// <summary>
/// 房间候选确认/驳回的**唯一入口**（CLI 与 View 共用，不变量 10）。
/// fail-closed 三闸：① Id 不存在 ② 已被驳回 ③ overlay.RoomSourceHash ≠ 当前图纸哈希（候选过期）。
/// 本类不写审计、不落盘——由调用方（CLI/View）按各自 Source 记审计并 Save，避免双写口径分叉。
/// </summary>
public static class RoomConfirmationService
{
    public static RoomConfirmResult Confirm(SemanticOverlay overlay, string id, string confirmedBy, string currentDrawingHash)
    {
        var (ok, error, index) = Locate(overlay, id, currentDrawingHash);
        if (!ok) return new RoomConfirmResult(false, error, null);

        var c = overlay.RoomCandidates[index];
        if (c.Confirmed && c.ConfirmedBy == confirmedBy && c.ConfirmedTs is not null)
            return new RoomConfirmResult(true, "", c);                       // 幂等：不改时间戳

        var updated = c with { Confirmed = true, ConfirmedBy = confirmedBy, ConfirmedTs = DateTimeOffset.UtcNow };
        overlay.RoomCandidates[index] = updated;
        return new RoomConfirmResult(true, "", updated);
    }

    public static RoomConfirmResult Reject(SemanticOverlay overlay, string id, string confirmedBy, string currentDrawingHash)
    {
        var (ok, error, index) = Locate(overlay, id, currentDrawingHash);
        if (!ok) return new RoomConfirmResult(false, error, null);

        var updated = overlay.RoomCandidates[index] with
        { Rejected = true, Confirmed = false, ConfirmedBy = null, ConfirmedTs = null };
        overlay.RoomCandidates[index] = updated;
        return new RoomConfirmResult(true, "", updated);
    }

    public static IReadOnlyList<RoomCandidate> List(SemanticOverlay overlay, string? sheetId) =>
        overlay.RoomCandidates
            .Where(c => sheetId is null || string.Equals(c.SheetId, sheetId, StringComparison.Ordinal))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>定位 + 三闸；stale 时顺带清掉全部已确认（图纸变了，旧确认不再成立）。</summary>
    private static (bool Ok, string Error, int Index) Locate(SemanticOverlay overlay, string id, string currentDrawingHash)
    {
        if (!string.Equals(overlay.RoomSourceHash ?? "", currentDrawingHash, StringComparison.Ordinal))
        {
            for (int i = 0; i < overlay.RoomCandidates.Count; i++)
                if (overlay.RoomCandidates[i].Confirmed)
                    overlay.RoomCandidates[i] = overlay.RoomCandidates[i] with
                    { Confirmed = false, ConfirmedBy = null, ConfirmedTs = null };
            return (false, "房间候选已过期（图纸已变化），请重扫后重新确认", -1);
        }

        int idx = overlay.RoomCandidates.FindIndex(c => string.Equals(c.Id, id, StringComparison.Ordinal));
        if (idx < 0) return (false, $"房间候选不存在: {id}", -1);
        if (overlay.RoomCandidates[idx].Rejected) return (false, $"房间候选已驳回，不得自动复活: {id}", idx);
        return (true, "", idx);
    }
}
```

`src/CadAgent.Cli/CommandRouter.DeepRead.cs` 的 `ApplyRoomArtifacts` 内两处收口：
1. 方法末尾加 `overlay.RoomSourceHash = drawingHash;`
2. 继承分支同时保留 `Rejected`：`c with { Confirmed = true, ConfirmedBy = old.ConfirmedBy, ConfirmedTs = old.ConfirmedTs, Rejected = old.Rejected }`，并且当 `old.Rejected` 为真时**不重置** `Rejected`（写 `Rejected = old.Rejected`）——即驳回状态跨重扫存活。

- [ ] **Step 4: 运行服务层测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomConfirmationServiceTests"`
Expected: PASS 7/7。

- [ ] **Step 5: 写 CLI 层失败测试**

`tests/CadAgent.Cli.Tests/RoomConfirmCliTests.cs`:

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>切片#2 T8：semantic rooms / confirm-room 命令面——列表、确认、驳回、过期拒绝、
/// 审计 kind 与 exit code。</summary>
public class RoomConfirmCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rooms-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _dwg;

    public RoomConfirmCliTests()
    {
        Directory.CreateDirectory(_dir);
        _dwg = Path.Combine(_dir, "plain.dwg");
        File.WriteAllText(Path.Combine(_dir, "plain.dxf"), "0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n");
        // 预置 overlay：两个候选（一个可确认、一个已驳回）+ 与当前图纸一致的 RoomSourceHash
        var overlay = new SemanticOverlay { RoomSourceHash = CurrentHash() };
        overlay.UpsertRoomCandidate(Cand("room-a"));
        overlay.UpsertRoomCandidate(Cand("room-b", rejected: true));
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        overlay.Save(Path.Combine(_dir, ".cadagent", "semantic.json"));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string CurrentHash()
    {
        var so = new StringWriter(); var se = new StringWriter();
        CommandRouter.Run(new[] { "intake", _dwg, "--project", _dir, "--agent-dir", _dir }, so, se);
        return CadAgent.Data.DrawingSession.Load(_dwg).ComputeHash();
    }

    private static RoomCandidate Cand(string id, bool rejected = false) => new(
        id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
        new InscribeRect(0, 0, 6000, 4000), 24.0, 0.75, Provenance.NativeParameter,
        new[] { "w1" }, RoomCandidateFlags.None, "ph-1", false, null, null, rejected);

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--agent-dir").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    [Fact]
    public void Rooms_ListsCandidatesWithStateAndGeometry()
    {
        var (code, stdout, _) = Run("semantic", "rooms", "--drawing", _dwg, "--json");
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        var rooms = doc.RootElement.GetProperty("rooms");
        Assert.Equal(2, rooms.GetArrayLength());
        var a = rooms.EnumerateArray().First(r => r.GetProperty("id").GetString() == "room-a");
        Assert.Equal(24.0, a.GetProperty("areaM2").GetDouble(), 6);
        Assert.Equal(6000.0, a.GetProperty("inscribeRect").GetProperty("width").GetDouble(), 6);
        Assert.False(a.GetProperty("confirmed").GetBoolean());
        Assert.True(a.GetProperty("confidence").GetDouble() < 0.8);      // 不变量 2 可见
    }

    [Fact]
    public void ConfirmRoom_WritesConfirmationAndAudit()
    {
        var (code, _, _) = Run("semantic", "confirm-room", "--id", "room-a", "--drawing", _dwg);
        Assert.Equal(0, code);

        var overlay = SemanticOverlay.Load(Path.Combine(_dir, ".cadagent", "semantic.json"));
        Assert.True(overlay.RoomCandidates.First(c => c.Id == "room-a").Confirmed);

        var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "room-confirmed");
    }

    [Fact]
    public void ConfirmRoom_RejectFlag_WritesRejection()
    {
        var (code, _, _) = Run("semantic", "confirm-room", "--id", "room-a", "--reject", "--drawing", _dwg);
        Assert.Equal(0, code);
        var overlay = SemanticOverlay.Load(Path.Combine(_dir, ".cadagent", "semantic.json"));
        Assert.True(overlay.RoomCandidates.First(c => c.Id == "room-a").Rejected);
    }

    [Fact]
    public void ConfirmRoom_AlreadyRejected_ExitsOneWithReason()
    {
        var (code, _, err) = Run("semantic", "confirm-room", "--id", "room-b", "--drawing", _dwg);
        Assert.Equal(1, code);
        Assert.Contains("已驳回", err);
    }

    [Fact]
    public void ConfirmRoom_UnknownId_ExitsOne()
    {
        var (code, _, err) = Run("semantic", "confirm-room", "--id", "room-zzz", "--drawing", _dwg);
        Assert.Equal(1, code);
        Assert.Contains("room-zzz", err);
    }

    [Fact]
    public void ConfirmRoom_StaleDrawing_RefusesAndMarksStale()
    {
        var overlay = SemanticOverlay.Load(Path.Combine(_dir, ".cadagent", "semantic.json"));
        overlay.UpsertRoomCandidate(Cand("room-a") with { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });
        overlay.RoomSourceHash = "stale-hash";
        overlay.Save(Path.Combine(_dir, ".cadagent", "semantic.json"));

        var (code, _, err) = Run("semantic", "confirm-room", "--id", "room-a", "--drawing", _dwg);

        Assert.Equal(1, code);
        Assert.Contains("过期", err);
        var after = SemanticOverlay.Load(Path.Combine(_dir, ".cadagent", "semantic.json"));
        Assert.False(after.RoomCandidates.First(c => c.Id == "room-a").Confirmed);
        var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "room-stale");
    }
}
```

> `SqliteAuditStore` 的构造签名与 `ReadAll()` 返回形态以 `src/CadAgent.Core/SqliteAuditStore.cs` 为准；既有 CLI 测试（如 `CheckCommandTests.cs`）里已有读审计的写法，照抄不要新造。

- [ ] **Step 6: 实现 CLI 命令面**

`src/CadAgent.Cli/CommandRouter.Rooms.cs`:

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#2：房间候选列表与人工确认（spec §9）。确认逻辑在 RoomConfirmationService（单一入口），
/// 本文件只做参数解析、审计与输出格式。所有失败 exit 1 + stderr 明文；列表命令只读不写审计。
/// </summary>
public static partial class CommandRouter
{
    private static int SemanticRooms(string[] args, string drawingPath, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session,
            OpenAudit(agentDir), Identity(agentDir).Current, stderr);
        if (overlay is null) return 1;

        string? sheet = GetOption(args, "--sheet");
        var rooms = RoomConfirmationService.List(overlay, sheet);

        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                rooms = rooms.Select(c => new
                {
                    id = c.Id, name = c.Name, sheetId = c.SheetId, areaM2 = c.AreaM2,
                    confidence = c.Confidence, flags = c.Flags.ToString(),
                    inscribeRect = c.InscribeRect is null ? null : new
                    { x = c.InscribeRect.X, y = c.InscribeRect.Y, width = c.InscribeRect.Width, depth = c.InscribeRect.Depth },
                    polygon = c.Polygon, polygonHash = c.PolygonHash,
                    confirmed = c.Confirmed, rejected = c.Rejected, evidence = c.EvidenceHandles,
                }),
                roomSourceHash = overlay.RoomSourceHash ?? "",
            }, JsonOpts));
            return 0;
        }

        if (rooms.Count == 0) { stdout.WriteLine("无房间候选（需先 semantic scan 自动深读；无闭合墙环时不出候选）"); return 0; }
        foreach (var c in rooms)
            stdout.WriteLine($"{c.Id}\t{(c.Name ?? "(无名)")}\t{c.SheetId ?? "-"}\t{c.AreaM2:F2}m²\t" +
                $"conf={c.Confidence:F2}\t{(c.Confirmed ? "已确认" : c.Rejected ? "已驳回" : "待确认")}\t{c.Flags}");
        return 0;
    }

    private static int SemanticConfirmRoom(string[] args, string drawingPath, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string id = RequireOption(args, "--id");
        bool reject = args.Contains("--reject");
        string? note = GetOption(args, "--note");

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        DrawingSession drawing;
        try { drawing = DrawingSession.Load(drawingPath); }
        catch (Exception ex)
        {
            stderr.WriteLine($"图纸加载失败: {ex.Message}");
            return 1;
        }
        string hash = drawing.ComputeHash();

        var r = reject
            ? RoomConfirmationService.Reject(overlay, id, op.Account, hash)
            : RoomConfirmationService.Confirm(overlay, id, op.Account, hash);

        void Audit(string kind, object payload) =>
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "semantic", kind, id, JsonSerializer.Serialize(payload), hash, hash, "", ""));

        if (!r.Ok)
        {
            Audit(r.Error.Contains("过期") ? "room-stale" : reject ? "room-rejected-failed" : "room-confirm-failed",
                new { error = r.Error, note });
            overlay.Save(overlayPath);          // stale 时确认已被清除，必须落盘
            stderr.WriteLine(r.Error);
            return 1;
        }

        Audit(reject ? "room-rejected" : "room-confirmed", new
        {
            id, name = r.Candidate!.Name, sheetId = r.Candidate.SheetId,
            polygonHash = r.Candidate.PolygonHash,
            inscribeRect = r.Candidate.InscribeRect,
            note,
        });
        overlay.Save(overlayPath);
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            id, rejected = reject, confirmed = r.Candidate.Confirmed,
            polygonHash = r.Candidate.PolygonHash, inscribeRect = r.Candidate.InscribeRect,
        }, JsonOpts));
        return 0;
    }
}
```

`src/CadAgent.Cli/CommandRouter.cs` 的 `semantic` 子命令分派处（与 `scan`/`map` 同级的 switch）追加：

```csharp
            case "rooms": return SemanticRooms(args, drawingPath, agentDir, session, stdout, stderr);
            case "confirm-room": return SemanticConfirmRoom(args, drawingPath, agentDir, session, stdout, stderr);
```

> `drawingPath` 在这两个子命令里是必需的（要算当前图纸哈希判 stale）；若既有分派处对 `--drawing` 是可选处理，用 `RequireOption(args, "--drawing")` 显式取，缺失时按既有用法错误口径 exit 1。

- [ ] **Step 7: 运行确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RoomConfirmCliTests"`
Expected: PASS 6/6。

- [ ] **Step 8: 提交**

```bash
git add src/CadAgent.Core/RoomModel.cs src/CadAgent.Core/SemanticOverlay.cs src/CadAgent.Data/Semantic/RoomConfirmationService.cs src/CadAgent.Cli/CommandRouter.Rooms.cs src/CadAgent.Cli/CommandRouter.DeepRead.cs src/CadAgent.Cli/CommandRouter.cs tests/CadAgent.Data.Tests/RoomConfirmationServiceTests.cs tests/CadAgent.Cli.Tests/RoomConfirmCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(cli): 房间候选列表与人工确认单一入口"
```

### Task 9: View 只读叠加与房间候选确认面板

**Files:**
- Modify: `src/CadAgent.View/ViewModels/CanvasViewModel.cs`（新增 `RoomOverlay`/`ObstacleOverlay` 记录、两组叠加与开关）
- Modify: `src/CadAgent.View/Controls/DrawingCanvas.cs`（叠加绘制；顺序 [房间, 障碍]，末尾留 #1 冲突叠加持插点注释）
- Create: `src/CadAgent.View/ViewModels/RoomCandidateViewModel.cs`
- Modify: `src/CadAgent.View/MainWindow.axaml` + `MainWindow.axaml.cs`（新 tab：候选列表 + 确认/驳回 + 定位 + stale 徽章）
- Test: `tests/CadAgent.View.Tests/RoomCandidateViewModelTests.cs`
- Test: `tests/CadAgent.View.Tests/CanvasRoomOverlayTests.cs`

**Interfaces:**
- Consumes: Task 1 记录、Task 8 `RoomConfirmationService`；View 既有 `Centerlines`/`ShowCenterlines`/`SetCenterlines` 只读叠加先例（`CanvasViewModel.cs:168-190`）与既有 `SemanticChanged` 刷新时机。
- Produces:
  - `sealed record RoomOverlay(string Id, string? Name, IReadOnlyList<double> Polygon, InscribeRect? Rect, bool Confirmed, bool Rejected)`
  - `sealed record ObstacleOverlay(string Handle, SemanticClass Class, double[]? Bbox, IReadOnlyList<double>? Outline, bool GeometryAvailable)`
  - `CanvasViewModel.Rooms` / `ShowRooms`（默认 false）/ `SetRooms(IReadOnlyList<RoomOverlay>)`；`Obstacles` / `ShowObstacles`（默认 false）/ `SetObstacles(...)`
  - `RoomCandidateViewModel`：`Rows`（`ObservableCollection<RoomCandidateRow>`）、`SelectedRow`、`ConfirmCommand`、`RejectCommand`、`RefreshCommand`、`StatusMessage`、事件 `Confirmed`
  - `sealed record RoomCandidateRow(string Id, string? Name, string? SheetId, string AreaText, string ConfidenceText, string StateText, bool Confirmed, bool Rejected)`
  - 构造：`RoomCandidateViewModel(SemanticOverlay overlay, Func<string> drawingHash, Action<AuditEntry> auditAppend, Action saveOverlay)`
- 不实现：净距冲突叠加（#1 填数据与渲染）；View 内触发 COM 深读（overlay 无深读数据时只显示提示文案）。

- [ ] **Step 1: 写 ViewModel 失败测试**

`tests/CadAgent.View.Tests/RoomCandidateViewModelTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

/// <summary>切片#2 T9：房间候选面板——状态文本、确认/驳回走单一入口、驳回后不可复活、
/// 图纸哈希变化即 stale 且写 room-stale 审计。审计与落盘通过注入的委托断言（不触真实文件）。</summary>
public class RoomCandidateViewModelTests
{
    private static RoomCandidate Cand(string id, bool rejected = false) => new(
        id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
        new InscribeRect(0, 0, 6000, 4000), 24.0, 0.75, Provenance.NativeParameter,
        new[] { "w1" }, RoomCandidateFlags.None, "ph-1", false, null, null, rejected);

    private static (RoomCandidateViewModel vm, SemanticOverlay overlay, List<AuditEntry> audit, int saves)
        Build(string hash = "h1", params RoomCandidate[] candidates)
    {
        var overlay = new SemanticOverlay { RoomSourceHash = hash };
        foreach (var c in candidates) overlay.UpsertRoomCandidate(c);
        var audit = new List<AuditEntry>();
        int saves = 0;
        var vm = new RoomCandidateViewModel(overlay, () => hash, audit.Add, () => saves++);
        return (vm, overlay, audit, saves);
    }

    [Fact]
    public void Rows_ShowStateAndConfidenceBelowGate()
    {
        var (vm, _, _, _) = Build(candidates: new[] { Cand("room-a"), Cand("room-b", rejected: true) });
        vm.RefreshCommand.Execute(null);

        Assert.Equal(2, vm.Rows.Count);
        var a = vm.Rows.First(r => r.Id == "room-a");
        Assert.Equal("待确认", a.StateText);
        Assert.Equal("24.00 m²", a.AreaText);
        Assert.Contains("0.75", a.ConfidenceText);
        Assert.Equal("已驳回", vm.Rows.First(r => r.Id == "room-b").StateText);
    }

    [Fact]
    public void Confirm_SetsStateAppendsAuditAndSaves()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a") });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.ConfirmCommand.Execute(null);

        Assert.True(overlay.RoomCandidates[0].Confirmed);
        Assert.Contains(audit, e => e.Kind == "room-confirmed");
        Assert.Equal("已确认", vm.Rows.First(r => r.Id == "room-a").StateText);
        Assert.Equal("", vm.StatusMessage);
    }

    [Fact]
    public void Confirm_AfterReject_IsRefusedWithStatus()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a", rejected: true) });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.ConfirmCommand.Execute(null);

        Assert.False(overlay.RoomCandidates[0].Confirmed);
        Assert.Contains("已驳回", vm.StatusMessage);
        Assert.DoesNotContain(audit, e => e.Kind == "room-confirmed");
    }

    [Fact]
    public void Confirm_StaleHash_RefusesAndAuditsStale()
    {
        var overlay = new SemanticOverlay { RoomSourceHash = "old" };
        overlay.UpsertRoomCandidate(Cand("room-a") with { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });
        var audit = new List<AuditEntry>();
        var vm = new RoomCandidateViewModel(overlay, () => "new", audit.Add, () => { });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.ConfirmCommand.Execute(null);

        Assert.False(overlay.RoomCandidates[0].Confirmed);
        Assert.Contains("过期", vm.StatusMessage);
        Assert.Contains(audit, e => e.Kind == "room-stale");
    }

    [Fact]
    public void Reject_SetsRejectedAndAppendsAudit()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a") });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.RejectCommand.Execute(null);

        Assert.True(overlay.RoomCandidates[0].Rejected);
        Assert.Contains(audit, e => e.Kind == "room-rejected");
    }

    [Fact]
    public void Commands_WithoutSelection_AreNoOps()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a") });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = null;

        vm.ConfirmCommand.Execute(null);
        vm.RejectCommand.Execute(null);

        Assert.False(overlay.RoomCandidates[0].Confirmed);
        Assert.Empty(audit);
        Assert.Contains("选择", vm.StatusMessage);
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~RoomCandidateViewModelTests"`
Expected: 编译失败（`RoomCandidateViewModel` 不存在）。

- [ ] **Step 3: 实现 ViewModel**

```csharp
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.View.ViewModels;

public sealed record RoomCandidateRow(string Id, string? Name, string? SheetId,
    string AreaText, string ConfidenceText, string StateText, bool Confirmed, bool Rejected);

/// <summary>
/// 房间候选确认面板（切片#2 spec §10）。确认/驳回一律走 RoomConfirmationService（与 CLI 同一入口，
/// 不变量 10）；本类只负责行投影、状态文案与审计/落盘委托调用——不在 View 内触发 COM 深读。
/// </summary>
public sealed class RoomCandidateViewModel : INotifyPropertyChanged
{
    private readonly SemanticOverlay _overlay;
    private readonly Func<string> _drawingHash;
    private readonly Action<AuditEntry> _auditAppend;
    private readonly Action _saveOverlay;
    private RoomCandidateRow? _selected;
    private string _status = "";

    public RoomCandidateViewModel(SemanticOverlay overlay, Func<string> drawingHash,
        Action<AuditEntry> auditAppend, Action saveOverlay)
    {
        _overlay = overlay; _drawingHash = drawingHash;
        _auditAppend = auditAppend; _saveOverlay = saveOverlay;
        RefreshCommand = new RelayCommand(_ => Refresh());
        ConfirmCommand = new RelayCommand(_ => Act(reject: false));
        RejectCommand = new RelayCommand(_ => Act(reject: true));
        Refresh();
    }

    public ObservableCollection<RoomCandidateRow> Rows { get; } = new();
    public ICommand RefreshCommand { get; }
    public ICommand ConfirmCommand { get; }
    public ICommand RejectCommand { get; }

    public RoomCandidateRow? SelectedRow
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; OnChanged(); }
    }

    public string StatusMessage
    {
        get => _status;
        private set { if (_status == value) return; _status = value; OnChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Confirmed;

    private void Refresh()
    {
        Rows.Clear();
        foreach (var c in RoomConfirmationService.List(_overlay, sheetId: null))
            Rows.Add(new RoomCandidateRow(c.Id, c.Name, c.SheetId,
                c.AreaM2 > 0 ? $"{c.AreaM2:F2} m²" : "—",
                $"conf {c.Confidence:F2}",
                c.Confirmed ? "已确认" : c.Rejected ? "已驳回"
                    : c.Flags.HasFlag(RoomCandidateFlags.Assumed) ? "待确认（假定区域，禁自动布灯）"
                    : c.Flags.HasFlag(RoomCandidateFlags.Rotated) ? "待确认（旋转房间，禁自动布灯）"
                    : "待确认",
                c.Confirmed, c.Rejected));
        StatusMessage = Rows.Count == 0
            ? "无房间候选：需先在 CLI 跑 semantic scan（自动深读）；无闭合墙环时不出候选"
            : "";
    }

    private void Act(bool reject)
    {
        if (SelectedRow is null) { StatusMessage = "请先选择一个房间候选"; return; }
        string hash = _drawingHash();
        var r = reject
            ? RoomConfirmationService.Reject(_overlay, SelectedRow.Id, OperatorName(), hash)
            : RoomConfirmationService.Confirm(_overlay, SelectedRow.Id, OperatorName(), hash);

        if (!r.Ok)
        {
            _auditAppend(Entry(hash, r.Error.Contains("过期") ? "room-stale"
                : reject ? "room-rejected-failed" : "room-confirm-failed",
                new { error = r.Error }));
            _saveOverlay();
            StatusMessage = r.Error;
            Refresh();
            return;
        }

        _auditAppend(Entry(hash, reject ? "room-rejected" : "room-confirmed", new
        {
            id = r.Candidate!.Id, name = r.Candidate.Name, sheetId = r.Candidate.SheetId,
            polygonHash = r.Candidate.PolygonHash, inscribeRect = r.Candidate.InscribeRect,
        }));
        _saveOverlay();
        StatusMessage = "";
        Refresh();
        if (!reject) Confirmed?.Invoke();
    }

    private static string OperatorName() =>
        Environment.UserName ?? "unknown";     // View 侧沿用既有身份口径；如需角色，取既有 Identity 提供者的同一实现

    private static AuditEntry Entry(string hash, string kind, object payload) =>
        new(DateTimeOffset.UtcNow, OperatorName(), "绘制", Guid.NewGuid().ToString("N"),
            "view-room", kind, payload.GetType().GetProperty("id")?.GetValue(payload)?.ToString() ?? "",
            System.Text.Json.JsonSerializer.Serialize(payload), hash, hash, "", "");

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
```

> `RelayCommand` 用 View 项目里既有的实现（`CanvasViewModel` 的命令同款），不要新建一个；`AuditEntry` 的字段序以 `src/CadAgent.Core/Audit.cs` 为准，上面按既有 CLI 写法（`ts, account, role, session, source, kind, target, paramsJson, before, after, "", planId`）填。View 侧审计 `Source` 统一用 `"view-room"`，与既有 `view-report` 同风格。

- [ ] **Step 4: 写画布叠加失败测试**

`tests/CadAgent.View.Tests/CanvasRoomOverlayTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

/// <summary>切片#2 T9：房间/障碍叠加是只读的——默认关、Set 替换并通知、不参与命中与包围盒。</summary>
public class CanvasRoomOverlayTests
{
    private static RoomOverlay Room(string id) => new(id, "商铺",
        new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 }, new InscribeRect(0, 0, 6000, 4000), false, false);

    private static ObstacleOverlay Obstacle(string h) =>
        new(h, SemanticClass.Column, new[] { 100d, 100, 700, 700 }, null, true);

    [Fact]
    public void Overlays_DefaultHidden()
    {
        var vm = new CanvasViewModel();
        Assert.False(vm.ShowRooms);
        Assert.False(vm.ShowObstacles);
        Assert.Empty(vm.Rooms);
        Assert.Empty(vm.Obstacles);
    }

    [Fact]
    public void SetRooms_ReplacesAndRaisesPropertyChanged()
    {
        var vm = new CanvasViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.SetRooms(new[] { Room("room-a"), Room("room-b") });

        Assert.Equal(2, vm.Rooms.Count);
        Assert.Contains(nameof(CanvasViewModel.Rooms), raised);
        vm.SetRooms(Array.Empty<RoomOverlay>());
        Assert.Empty(vm.Rooms);
    }

    [Fact]
    public void ShowRooms_ToggleRaisesPropertyChanged()
    {
        var vm = new CanvasViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.ShowRooms = true;
        Assert.Contains(nameof(CanvasViewModel.ShowRooms), raised);
        vm.ShowRooms = true;                       // 同值不重复通知（沿用 ShowCenterlines 口径）
        Assert.Equal(1, raised.Count(n => n == nameof(CanvasViewModel.ShowRooms)));
    }

    [Fact]
    public void SetObstacles_KeepsUnavailableFlagForConsumer()
    {
        var vm = new CanvasViewModel();
        vm.SetObstacles(new[] { Obstacle("c1"), Obstacle("c2") with { GeometryAvailable = false } });
        Assert.Equal(2, vm.Obstacles.Count);
        Assert.Single(vm.Obstacles.Where(o => !o.GeometryAvailable));
    }
}
```

> `CanvasViewModel` 若无无参构造，按既有测试的构造方式（`CanvasViewModelTests` 里的夹具）造实例；不要为测试新加公共构造重载。

- [ ] **Step 5: 实现画布叠加与绘制**

`CanvasViewModel`：完全照 `Centerlines`/`ShowCenterlines`/`SetCenterlines` 的写法加两套（含同值不重复通知、`Set*` 替换后触发重绘的同一事件），并在类注释里写明“只读叠加，不参与命中/选择/包围盒”。

`DrawingCanvas`：在既有中心线绘制分支之后追加房间与障碍绘制，线宽用**恒定设备像素**（与中心线同款换算），颜色：房间多边形＝青色虚线、内接矩形＝青色点线、已确认＝绿色、已驳回＝灰色；障碍按类别着色（Wall 灰、Column 橙、Door/Window 蓝、Equipment/Device 紫），`GeometryAvailable=false` 用红色叉号标记（提示“存在但不可测”）。绘制顺序固定 `[纸面, 视口内模型, 视口框, 中心线, 房间, 障碍]`，并在末尾留一行注释：`// #1 切片在此追加净距冲突叠加（数据源 ClearanceReport）`。

`MainWindow`：新增第 6 个 tab「房间候选」，`DataGrid`/`ListBox` 绑定 `Rows`，两个按钮绑定 `ConfirmCommand`/`RejectCommand`，`StatusMessage` 绑到状态栏；行双击 → 既有 `SelectByHandle`/定位机制平移到该候选 `InscribeRect` 中心（无内接矩形时用多边形首点）。打开图纸与 `SemanticChanged` 时调用 `RoomCandidateViewModel.RefreshCommand`（沿用既有三个刷新时机）。

- [ ] **Step 6: 运行 View 测试确认通过**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~RoomCandidateViewModelTests|FullyQualifiedName~CanvasRoomOverlayTests"`
Expected: PASS 10/10。
Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj`
Expected: 全绿（既有 View 用例 0 失败）。

- [ ] **Step 7: 真机 UI 留证（非门禁）**

手动启动 View 打开一张已跑过自动深读的真实图纸，切到「房间候选」tab，勾选房间与障碍叠加，截图到 `outputs/deepread-view/screen-rooms.png`、`screen-confirm.png`。截图只是留证，不进 CI。

- [ ] **Step 8: 提交**

```bash
git add src/CadAgent.View tests/CadAgent.View.Tests/RoomCandidateViewModelTests.cs tests/CadAgent.View.Tests/CanvasRoomOverlayTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(view): 房间候选确认面板与只读叠加"
```

---

### Task 10: 真机与真实标本验收 + 协议文档

**Files:**
- Create: `tests/CadAgent.Adapters.Acad.Tests/AcadDeepReadRoomLiveTests.cs`
- Create: `docs/verification/tarch-deepread-protocol.md`
- 证据目录（不入 git）：`outputs/deepread-acceptance/`

**Interfaces:**
- Consumes: Task 7 的自动深读全链路；既有 `AcadProbe`/`SkippableFact`/`[Trait("Category","RequiresAutoCAD")]`/`[Collection("AcadLive")]` 守卫；真实标本 `outputs/specimens/elec-tdbe/01`、`02` 与 T3 对照件 `16#1116_t3_export.dwg`。
- Produces: 真机用例 + 验收协议（前置检查清单、逐图记录模板、诚实边界声明）。

- [ ] **Step 1: 写真机用例（守卫齐备，缺环境显式 Skip）**

```csharp
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using Xunit;
using Xunit.SkippableFact;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 切片#2 T10：真机验收——AutoCAD 2014 + T20 电气 V5.0 下自动深读产出墙体/房间候选/障碍集。
/// 四道守卫（任一不满足 → SkippableFact 显式 Skip，原因如实，绝不伪造绿）：
/// ① AutoCAD 探针可用 ② 桥可用（TRUSTEDPATHS/空桩）③ 标本存在 ④ 无外来 CAD 实例。
/// </summary>
[Collection("AcadLive")]
[Trait("Category", "RequiresAutoCAD")]
public class AcadDeepReadRoomLiveTests
{
    private static string SpecimenDir => Path.Combine("outputs", "specimens", "elec-tdbe");

    [SkippableFact]
    public void AutoDeepRead_OnNativeTarchSpecimen_YieldsWallsRoomsObstacles()
    {
        Skip.IfNot(AcadProbe.IsAvailable(), AcadProbe.SkipReason);
        var bridge = AcadRuntime.CheckBridgeAvailability();
        Skip.IfNot(bridge.Available, $"桥不可用: {bridge.Problem}");
        string specimen = Path.Combine(SpecimenDir, "01.dwg");
        Skip.IfNot(File.Exists(specimen), $"标本缺失: {specimen}");

        string work = Path.Combine(Path.GetTempPath(), "deepread-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string dwg = Path.Combine(work, "specimen.dwg");
        File.Copy(specimen, dwg);

        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(new[]
        {
            "semantic", "scan", "--drawing", dwg, "--agent-dir", work,
            "--skill", Path.Combine("examples", "skills", "electrical"),
        }, so, se);

        Assert.Equal(0, code);                                  // 理解侧：即使降级也 exit 0
        using var doc = System.Text.Json.JsonDocument.Parse(so.ToString());
        var root = doc.RootElement;
        var deep = root.GetProperty("deepRead");
        Assert.NotEqual("font-missing", deep.GetProperty("reason").GetString());
        Assert.NotEqual("foreign-instance", deep.GetProperty("reason").GetString());

        var overlay = SemanticOverlay.Load(Path.Combine(work, ".cadagent", "semantic.json"));
        Assert.NotEmpty(overlay.NativeEntities);                  // COM 读参真的读到了
        Assert.Equal(deep.GetProperty("native").GetInt32(), overlay.NativeEntities.Count);
        Assert.Equal(root.GetProperty("obstacles").GetInt32(), overlay.Obstacles.Count);

        // 逐图事实记录（不外推）：写到证据目录，供验收报告引用
        Directory.CreateDirectory(Path.Combine("outputs", "deepread-acceptance"));
        File.AppendAllText(Path.Combine("outputs", "deepread-acceptance", "specimen-01.txt"),
            $"native={overlay.NativeEntities.Count} explode={overlay.ExplodeEvidence.Count} " +
            $"rooms={overlay.RoomCandidates.Count} obstacles={overlay.Obstacles.Count} " +
            $"unavailable={overlay.Obstacles.Count(o => !o.GeometryAvailable)}{Environment.NewLine}");
    }

    [SkippableFact]
    public void AutoDeepRead_OnT3Export_IsSkippedAsCensusZero()
    {
        Skip.IfNot(AcadProbe.IsAvailable(), AcadProbe.SkipReason);
        string t3 = Path.Combine("outputs", "perf-baseline", "corpus", "16#1116_t3_export.dwg");
        Skip.IfNot(File.Exists(t3), $"T3 对照件缺失: {t3}");

        string work = Path.Combine(Path.GetTempPath(), "deepread-t3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(new[]
        {
            "semantic", "scan", "--drawing", t3, "--agent-dir", work,
        }, so, se);

        Assert.Equal(0, code);
        using var doc = System.Text.Json.JsonDocument.Parse(so.ToString());
        Assert.Equal("census-zero", doc.RootElement.GetProperty("deepRead").GetProperty("reason").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("roomCandidates").GetInt32());
    }
}
```

> 标本文件名以 `outputs/specimens/elec-tdbe/` 实际内容为准（可能是 `01.dwg`/`02.dwg` 或带原名）；用 `Directory.GetFiles(SpecimenDir, "*.dwg")` 取首个也可以，但**必须在 Skip 原因里写出实际选中的路径**，不要写死一个不存在的名字让用例永远 Skip（那就是假绿）。

- [ ] **Step 2: 运行真机用例**

Run: `CADAGENT_RUNTIME=acad dotnet test tests/CadAgent.Adapters.Acad.Tests/CadAgent.Adapters.Acad.Tests.csproj --filter "FullyQualifiedName~AcadDeepReadRoomLiveTests"`
Expected: 2 通过，或带明确原因的 Skip（原因必须是环境缺失，不能是断言失败）。运行期间**不得**并行任何其他 CAD 自动化会话。

- [ ] **Step 3: 写验收协议文档**

`docs/verification/tarch-deepread-protocol.md` 必须包含：
1. 前置检查清单（逐条可勾）：`CADAGENT_RUNTIME=acad`；桥可用（TRUSTEDPATHS 含桥目录或 `CADAGENT_BRIDGE_DLL` 绝对路径）；字体预检（缺 SHX 时的人工决定项）；无外来 CAD 实例；所有路径绝对化（相对路径会让 COM `SaveAs` 报 `E_FAIL`）。
2. 授权门禁：NETLOAD 安全框与许可/HASP 需用户本人在场；看门狗 ≥3600 s；误拒排障要给出未信任路径与当前 `SECURELOAD` 值。
3. 命令清单：`semantic scan`（自动深读）、`--no-deep`、`semantic rooms [--json]`、`semantic confirm-room --id <id> [--reject]`。
4. 逐图记录模板：图纸 SHA、census 类数、native/explode 计数、墙段数、房间候选数（含 assumed/rotated/unassigned 分解）、已确认数、障碍数与不可测数、降级原因。
5. 跨机比较字段：git commit、标本 SHA、skill 版本、overlay `RoomSourceHash`、候选 `PolygonHash` 集合、逐图记录。
6. 诚实边界：本切片不产出楼层归属与跨图聚合（#6）；不产出净距与布灯（#1）；深读不升准入等级；结论只对记录的标本成立。

- [ ] **Step 4: 全量门禁两轮**

Run: `dotnet test CadAgent.sln --logger "console;verbosity=normal"`（超时给到 ≥30 min）
Expected: 连续两轮 0 失败；跳过项逐条有原因；`RequiresAutoCAD` 与真机用例状态如实记录（不得把 skip 说成 pass）。

- [ ] **Step 5: 追加 spec 执行记录并提交**

在 `docs/superpowers/specs/2026-12-12-tarch-deepread-production-wiring-design.md` §15 追加：实际命令、提交号、两轮门禁计数、真机与标本逐图结果、未覆盖项与失败项（不删改设计决策）。

```bash
git add docs/verification/tarch-deepread-protocol.md tests/CadAgent.Adapters.Acad.Tests/AcadDeepReadRoomLiveTests.cs docs/superpowers/specs/2026-12-12-tarch-deepread-production-wiring-design.md
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "test(acad): 深读房间真机验收与协议文档"
```

---

## Self-Review

**Spec 覆盖对照**

| spec 章节 | 任务 |
|---|---|
| §5 架构与项目边界（Core/Data/Cli/View/Skill 分层，不新建项目） | T1、T2、T3–T6、T7–T8、T9 |
| §6 数据模型（记录、两张 overlay 表、不扩枚举） | T1；`Rejected`/`RoomSourceHash` 追加在 T8 |
| §7 `WallGeometryBuilder` 三源优先级与冲突披露 | T3 |
| §7 `RoomReconstructor` 与确定性口径（50mm/1°/100mm/20%/哈希归一） | T4 |
| §7 `ObstacleCollector` 与 `GeometryAvailable=false` | T5 |
| §7 `DeepReadPolicy` 判定与降级原因 | T6 |
| §7 房名词表 skill 化 + 内置默认兼容 | T2 |
| §8 数据流（默认自动化编排、审计、stdout 加性键） | T7 |
| §8/§11 确认流与陈旧化（stale、驳回不可复活、跨幅面） | T8（服务）+ T9（View） |
| §9 CLI 契约（`rooms`/`confirm-room`/旗标/退出码/审计 kind） | T7、T8 |
| §10 View 契约（只读叠加、默认关、不触发 COM、损坏不崩） | T9 |
| §11 深读失败矩阵与环境前置三陷阱 | T6（判定）+ T7（编排与前置检查）+ T10（协议清单） |
| §11 房间重建层失败处置（无环/旋转/重名/跨环/冲突/面积偏差） | T4 |
| §12 测试分层、必钉行为、真机与标本矩阵、门禁口径 | 各任务的测试步骤 + T10 |
| §13 与 #6/#1 的接口冻结 | T1（记录字段）+ T4（`InscribeRect`）+ T5（障碍集） |
| §14 风险与对策（不 buffer 强闭合、哈希抖动、词表覆盖、内接矩形反直觉） | T4 的 `Reconstruct_GapAboveNodeTolerance_DoesNotFakeARoom`、`Reconstruct_IsDeterministic_...`、T2 词表、T4 L 形用例 |

未覆盖项（如实记录，不在本计划内）：照度计算、灯具选型、多房间批量、楼层归属与跨图对账（#6）、净距判定与布灯（#1）、`ACAD_TABLE` 解析。

**类型一致性核对**：`WallSegment`/`InscribeRect`/`RoomCandidate`(含末位可选 `Rejected`)/`ObstacleItem`/`RoomAnchor`/`RoomLabelArea`/`DeepReadInputs`/`DeepReadDecision`/`RoomConfirmResult` 的定义在 T1/T4/T6/T8，消费点在 T3–T10 逐字一致；`PolygonNormalizer.Normalize/Hash` 定义在 T1，消费在 T4；`RoomConfirmationService.Confirm/Reject/List` 定义在 T8，消费在 T8（CLI）与 T9（View）。`ApplyRoomArtifacts`/`MarkStaleRooms`/`CollectDeepReadInputs`/`CheckFontPreflight` 定义在 T7，T8 修改 `ApplyRoomArtifacts` 两处（写 `RoomSourceHash`、继承 `Rejected`）。

**占位符扫描**：无 TBD/TODO；所有代码步骤给了可编译的实现或明确的“以实际签名为准 + 不得新造抽象”的指向（`VendorGuard.ForeignInstanceRunning`、`TextStyle.Font` 字段名、`RelayCommand`、`SqliteAuditStore` 构造、标本文件名五处，均写明按现有代码核对而不是留空）。

