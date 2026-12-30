# TCH_RECTSTAIR showSlab(bit18) 语义补齐 · Batch 30 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** flags bit18 清零时不再输出平台轮廓（`ExplodeOrDraw2d` 仅在 `flags>>18&1` 置位且平台尺寸正常时画平台）。

**Architecture:** `TchRectStairDecoder.Build` 在 `showSlab=false` 时把 `SlabOutline` 置空；`TchOverlayDecoder` 仅在轮廓点数 ≥ 2 时追加闭合折线。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA 6.7.0（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-rectstair-showslab-design.md`

## Global Constraints

- 只读逆向：目标 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何：`size1/size2 <= eps` 的退化平台分支（角点差值线）仍 fail-closed 并在 spec 披露；bit18 置位时平台上的 temp rail 不改变栏杆通道。
- flags 允许位 `0x47060F` 不变；outRail(bit13)/侧梁(bit20/21) 仍 fail-closed。
- 标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。

---

### Task 1: bit18 语义 + overlay guard

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs`

**Interfaces:**
- Consumes: `Build` 内既有 `flags`、`slabPoly`、`isArc`。
- Produces: `TchRectStairGeom.SlabOutline` 在 bit18 清零时为空列表；`TchOverlayDecoder` 跳过空平台折线。

- [ ] **Step 1: 写失败测试**

```csharp
[Fact]
public void Decode_ShowSlabOff_OmitsSlabOutline()
{
    uint noSlab = Flags & ~0x40000u;
    TchRectStairGeom? g = TchRectStairDecoder.Decode(BuildLegacy(flags: noSlab), null);
    Assert.NotNull(g);
    Assert.Equal(noSlab, g!.Flags);
    Assert.Empty(g.SlabOutline);
    Assert.NotEmpty(g.Segments);
    Assert.True(g.ArrowPolylines.Count >= 1);
    Assert.Equal(2, g.HandrailPolylines.Count);

    TchRectStairGeom? withSlab = TchRectStairDecoder.Decode(BuildLegacy(), null);
    Assert.NotNull(withSlab);
    Assert.Equal(4, withSlab!.SlabOutline.Count);
}
```

- [ ] **Step 2: 跑测试确认红**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairDecoderTests"`
Expected: `SlabOutline` 仍有 4 点 → 断言失败。

- [ ] **Step 3: 实现**

`Build`：`bool showSlab = (flags & 0x40000u) != 0;`；未置位 `slabOutline = new List<(double X, double Y)>();`，否则走原 arc/直边分支。
`TchOverlayDecoder`：`if (rs.SlabOutline.Count >= 2) polys.Add(new TchGeomPolyline(rs.SlabOutline, true));`

- [ ] **Step 4: 跑 Core + Data 测试确认绿**

Run Core filter → 10 通过；Run Data filter → 3 通过。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs src/CadAgent.Data/Tarch/TchOverlayDecoder.cs tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs docs/superpowers/specs/2026-12-31-tch-rectstair-showslab-design.md docs/superpowers/plans/2026-12-31-tch-rectstair-showslab.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "feat(tarch): TCH_RECTSTAIR showSlab flag gates slab outline (Batch 30)"
```

---

### Task 2: 全量门禁 + closure

**Files:**
- Modify: `docs/superpowers/specs/2026-12-31-tch-rectstair-showslab-design.md`（§4 门禁数字）
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`（Batch 30 行）

- [ ] **Step 1: 跑全量门禁**

Run: `dotnet test CadAgent.sln -v minimal`
Expected: 0 失败；把数字写进 spec §4。

- [ ] **Step 2: 空白检查**

Run: `git diff --check`
Expected: 无输出。

- [ ] **Step 3: 提交 closure**

```bash
git add docs/superpowers/specs/2026-12-31-tch-rectstair-showslab-design.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "docs: TCH_RECTSTAIR showSlab batch closure"
```
