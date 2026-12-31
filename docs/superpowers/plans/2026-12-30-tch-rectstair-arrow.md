# TCH_RECTSTAIR 箭头符号路径补齐 · Batch 28 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 让 `TCH_RECTSTAIR` 在 flags bit10（IsArrow）时输出 `GetDefaultArrow` 的 Poly2D 箭头路径（「上」2 点 / 「下」4 点，弧平台 startSide≠0 时带 bulge=−π 细分），头部与文字披露不重建。

**Architecture:** 在 `TchRectStairDecoder` 内新增纯函数 `BuildArrows`（只用既有子跑原点/旋转/梯段宽/梯段长 + 平台参数），结果作为 `TchRectStairGeom.ArrowPolylines` 开放折线，经 `TchOverlayDecoder` 追加进既有 `TchGeomRecord` 折线通道；侧车/session matrix/View 无需新字段。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp（标本读取）、Ghidra 12.1.4 + REA 6.7.0（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-30-tch-rectstair-arrow-design.md`

## Global Constraints

- 只读逆向：不改 REA 脚本 / JDK / jadx / rea.mjs，不 `rea mcp add`；目标 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`）。
- 不伪造几何：箭头头部尺寸（`g_nArrowLen`/`g_nArrowWidth`，`LoadConfig` 运行期写入）与「上/下」文字（TDbText）不重建，spec §2.3 披露。
- flags 允许位保持 `0x6060F`；bit13/bit16/bit20/bit21/bit22 仍 fail-closed。
- 不改既有 golden 数字；标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF，`git diff --check` 通过。
- 提交身份用环境变量 `GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`，不改 git config；push/PR/合并需用户逐次授权。

---

### Task 1: 箭头路径解码 + overlay 接线

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`（record 增 `ArrowPolylines`；`Build` 末尾调用 `BuildArrows`；文件头注释更新）
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`（`isRectStair` 分支追加箭头开放折线）
- Test: `tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs`
- Test: `tests/CadAgent.Data.Tests/Tarch/TchRectStairSpecimenTests.cs`

**Interfaces:**
- Consumes: `Build` 内既有 `o1/o2/len1/len2/stairWidth1/stairWidth2/mStairWidth/steps1/steps2/kind/startSide/rotation/treadWidth/totalWidth/flags/isArc`。
- Produces: `TchRectStairGeom.ArrowPolylines`（`IReadOnlyList<IReadOnlyList<(double X,double Y)>>`，开放折线；kind0=1 条 2 点，kind2=1 条 4 点，kind1=2 条，bit10 未置位=空）。

- [ ] **Step 1: 写失败测试**

```csharp
[Fact]
public void Decode_ArrowFlag_EmitsUpAndDownArrowPaths()
{
    TchRectStairGeom? k0 = TchRectStairDecoder.Decode(BuildLegacy(kind: 0), null);
    Assert.NotNull(k0);
    Assert.Single(k0!.ArrowPolylines);
    Assert.Equal(2, k0.ArrowPolylines[0].Count);

    TchRectStairGeom? k1 = TchRectStairDecoder.Decode(BuildLegacy(kind: 1), null);
    Assert.NotNull(k1);
    Assert.Equal(2, k1!.ArrowPolylines.Count);
    Assert.Equal(2, k1.ArrowPolylines[0].Count);
    Assert.Equal(4, k1.ArrowPolylines[1].Count);

    TchRectStairGeom? k2 = TchRectStairDecoder.Decode(BuildLegacy(kind: 2), null);
    Assert.NotNull(k2);
    Assert.Single(k2!.ArrowPolylines);
    Assert.Equal(4, k2.ArrowPolylines[0].Count);

    TchRectStairGeom? noArrow = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags & ~0x400u), null);
    Assert.NotNull(noArrow);
    Assert.Empty(noArrow!.ArrowPolylines);

    TchRectStairGeom? arc = TchRectStairDecoder.Decode(
        BuildLegacy(kind: 1, startSide: 1, flags: Flags | 8u), null);
    Assert.NotNull(arc);
    Assert.Equal(2, arc!.ArrowPolylines.Count);
    Assert.True(arc.ArrowPolylines[1].Count > 4);
    Assert.All(arc.ArrowPolylines, pl =>
        Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y))));
}
```

- [ ] **Step 2: 跑测试确认红**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairDecoderTests"`
Expected: 编译失败（`TchRectStairGeom` 无 `ArrowPolylines`）。

- [ ] **Step 3: 实现 `BuildArrows` 并接线**

按 spec §2.1 公式实现；`bulge != 0` 时用 `TchPointScan.TessellateOutline(new TchOutline { Flags = 1, Vertices = verts }, 16)`，否则直接按节点列表输出；`TchOverlayDecoder` 在 `HandrailSegments` 之后、平台闭合轮廓之前 `foreach (var ap in rs.ArrowPolylines) polys.Add(new TchGeomPolyline(ap, false));`。

- [ ] **Step 4: 跑 Core + Data 测试确认绿**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairDecoderTests"` → 8 通过。
Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairSpecimenTests"` → 3 通过（标本 17/17 按 kind 断言箭头）。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs src/CadAgent.Data/Tarch/TchOverlayDecoder.cs tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs tests/CadAgent.Data.Tests/Tarch/TchRectStairSpecimenTests.cs docs/superpowers/specs/2026-12-30-tch-rectstair-arrow-design.md docs/superpowers/plans/2026-12-30-tch-rectstair-arrow.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "feat(tarch): TCH_RECTSTAIR default arrow polyline paths (Batch 28)"
```

---

### Task 2: 全量门禁 + closure

**Files:**
- Modify: `docs/superpowers/specs/2026-12-30-tch-rectstair-arrow-design.md`（§4 门禁数字）
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`（Batch 28 行）

- [ ] **Step 1: 跑全量门禁**

Run: `dotnet test CadAgent.sln -v minimal`
Expected: 0 失败；把「通过 / 失败 / 跳过」数字写进 spec §4。

- [ ] **Step 2: 空白与换行检查**

Run: `git diff --check`
Expected: 无输出。

- [ ] **Step 3: 提交 closure**

```bash
git add docs/superpowers/specs/2026-12-30-tch-rectstair-arrow-design.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "docs: TCH_RECTSTAIR arrow batch closure"
```
