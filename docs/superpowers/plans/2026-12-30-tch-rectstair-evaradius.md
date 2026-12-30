# TCH_RECTSTAIR evaRadius 补齐 · Batch 29 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** flags bit16（单 evaRadius）与 bit22（双 evaRadius）解出 `GetEvaRadius` 的两条 90° 弧折线 + 一条连接线。

**Architecture:** `TchRectStairDecoder` 新增纯函数 `BuildEvaRadius`（只用既有原点/旋转/梯段宽/平台尺寸/踏步数），结果作为 `EvaRadiusPolylines` + `EvaRadiusSegments` 经 `TchOverlayDecoder` 走既有折线通道。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA 6.7.0（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-30-tch-rectstair-evaradius-design.md`

## Global Constraints

- 只读逆向：目标 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何：DASH 线型 / LAY_STAIR 图层 / GetEvaRadiusColor 颜色不重建（spec §2.3 披露）。
- flags 允许位 `0x47060F`；outRail(bit13)、侧梁(bit20/21) 仍 fail-closed。
- 标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。

---

### Task 1: evaRadius 解码 + overlay 接线

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs`

**Interfaces:**
- Consumes: `Build` 内既有 `origin/rotation/treadWidth/stairWidth1/stairWidth2/mStairWidth/steps1/steps2/size1/size2/totalWidth/flags`。
- Produces: `TchRectStairGeom.EvaRadiusPolylines`（2 条/组，开放的 90° 弧折线）与 `EvaRadiusSegments`（1 条/组，2 点连接线）。

- [ ] **Step 1: 写失败测试**

```csharp
[Fact]
public void Decode_EvaRadius_SingleAndDouble_EmitsTwoArcsAndLine()
{
    TchRectStairGeom? single = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x10000u), null);
    Assert.NotNull(single);
    Assert.Equal(Flags | 0x10000u, single!.Flags);
    Assert.Equal(2, single.EvaRadiusPolylines.Count);
    Assert.Single(single.EvaRadiusSegments);
    Assert.All(single.EvaRadiusPolylines, pl =>
    {
        Assert.True(pl.Count > 2);
        Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    });
    Assert.Equal(2, single.EvaRadiusSegments[0].Count);

    TchRectStairGeom? dbl = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x400000u), null);
    Assert.NotNull(dbl);
    Assert.Equal(2, dbl!.EvaRadiusPolylines.Count);
    Assert.Single(dbl.EvaRadiusSegments);
    Assert.NotEqual(single.EvaRadiusPolylines[0][0].X, dbl.EvaRadiusPolylines[0][0].X);

    TchRectStairGeom? both = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x10000u | 0x400000u), null);
    Assert.NotNull(both);
    Assert.Equal(4, both!.EvaRadiusPolylines.Count);
    Assert.Equal(2, both.EvaRadiusSegments.Count);

    TchRectStairGeom? none = TchRectStairDecoder.Decode(BuildLegacy(), null);
    Assert.NotNull(none);
    Assert.Empty(none!.EvaRadiusPolylines);
    Assert.Empty(none.EvaRadiusSegments);
}
```

- [ ] **Step 2: 跑测试确认红**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairDecoderTests"`
Expected: 编译失败（`TchRectStairGeom` 无 `EvaRadiusPolylines`）。

- [ ] **Step 3: 实现 `BuildEvaRadius` + record/overlay 接线**

按 spec §2.1 公式实现；弧折线用 `TchPointScan.TessellateOutline(new TchOutline { Flags = 1, Vertices = { (from, bulge), (to, 0) } }, 16)`；`allowedFlags` → `0x47060Fu`；`TchOverlayDecoder` 在 `ArrowPolylines` 之后、平台闭合轮廓之前追加 `EvaRadiusPolylines` 与 `EvaRadiusSegments`（均 `closed:false`）。

- [ ] **Step 4: 跑 Core + Data 测试确认绿**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairDecoderTests"` → 9 通过。
Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairSpecimenTests"` → 3 通过。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs src/CadAgent.Data/Tarch/TchOverlayDecoder.cs tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs docs/superpowers/specs/2026-12-30-tch-rectstair-evaradius-design.md docs/superpowers/plans/2026-12-30-tch-rectstair-evaradius.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "feat(tarch): TCH_RECTSTAIR evaRadius arcs and connector line (Batch 29)"
```

---

### Task 2: 全量门禁 + closure

**Files:**
- Modify: `docs/superpowers/specs/2026-12-30-tch-rectstair-evaradius-design.md`（§4 门禁数字）
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`（Batch 29 行）

- [ ] **Step 1: 跑全量门禁**

Run: `dotnet test CadAgent.sln -v minimal`
Expected: 0 失败；把「通过 / 失败 / 跳过」数字写进 spec §4。

- [ ] **Step 2: 空白检查**

Run: `git diff --check`
Expected: 无输出。

- [ ] **Step 3: 提交 closure**

```bash
git add docs/superpowers/specs/2026-12-30-tch-rectstair-evaradius-design.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "docs: TCH_RECTSTAIR evaRadius batch closure"
```
