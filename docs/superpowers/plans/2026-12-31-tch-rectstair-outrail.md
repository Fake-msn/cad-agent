# TCH_RECTSTAIR outRail(bit13) 补齐 · Batch 31 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** flags bit13 置位时按 `ExplodeTo` 725–891 行重建两条外栏杆，并复用 `EmitRail`（±30 偏移 + 首尾连线 + 2DFlag 2/4 裁剪）。

**Architecture:** `TchRectStairDecoder` 新增 `BuildOutRail`（纯函数，输入子跑原点/旋转/宽度/长度/平台尺寸/踏步数/栏杆参数）；结果作为 `OutRailPolylines` + `OutRailSegments` 经 `TchOverlayDecoder` 走既有折线通道；`d1b8` 新增传入 `Build`。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA 6.7.0（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-rectstair-outrail-design.md`

## Global Constraints

- 只读逆向：目标 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何：`dVar19` 的 `d1b8` 项不建模（spec §2.3 披露）；侧梁(bit20/21) 仍 fail-closed。
- flags 允许位 `0x47260F`；标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。

---

### Task 1: outRail 路径 + 绘制 + overlay

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs`

**Interfaces:**
- Consumes: `Build` 内 `o1/o2/rotation/treadWidth/stairWidth1/stairWidth2/size1/size2/len1/len2/handrailD218/handrailD220/handrailD1b0/handrailD1b8/flags/sectPos/c1Start/c1End/c2Start/c2End`。
- Produces: `TchRectStairGeom.OutRailPolylines` / `OutRailSegments`；`Build` 签名增 `double handrailD1b8`；`allowedFlags = 0x47260Fu`。

- [ ] **Step 1: 写失败测试**

```csharp
[Fact]
public void Decode_OutRailFlag_EmitsOutRails()
{
    TchRectStairGeom? g = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x2000u), null);
    Assert.NotNull(g);
    Assert.Equal(Flags | 0x2000u, g!.Flags);
    Assert.Equal(2, g.OutRailPolylines.Count);
    Assert.True(g.OutRailSegments.Count >= 1);
    Assert.All(g.OutRailPolylines, pl =>
    {
        Assert.True(pl.Count >= 2);
        Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    });

    TchRectStairGeom? none = TchRectStairDecoder.Decode(BuildLegacy(), null);
    Assert.NotNull(none);
    Assert.Empty(none!.OutRailPolylines);
    Assert.Empty(none.OutRailSegments);

    TchRectStairGeom? k2 = TchRectStairDecoder.Decode(BuildLegacy(kind: 2, flags: Flags | 0x2000u), null);
    Assert.NotNull(k2);
    Assert.Equal(4, k2!.OutRailPolylines.Count);
    Assert.Equal(4, k2.OutRailSegments.Count);
}
```

- [ ] **Step 2: 跑测试确认红**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal --filter "FullyQualifiedName~TchRectStairDecoderTests"`
Expected: 编译失败（无 `OutRailPolylines`）。

- [ ] **Step 3: 实现**

按 spec §2.1 实现 `BuildOutRail`；`Build` 末尾调用并写 record；`allowedFlags = 0x47260Fu`；解码两路传 `hrD1b8`；`TchOverlayDecoder` 在 evaRadius 之后追加 out-rail 折线/线段（`closed:false`）。

- [ ] **Step 4: 跑 Core + Data 测试确认绿**

Core filter → 11 通过；Data filter → 3 通过。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs src/CadAgent.Data/Tarch/TchOverlayDecoder.cs tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs docs/superpowers/specs/2026-12-31-tch-rectstair-outrail-design.md docs/superpowers/plans/2026-12-31-tch-rectstair-outrail.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "feat(tarch): TCH_RECTSTAIR outRail temp rails (Batch 31)"
```

---

### Task 2: 全量门禁 + closure

**Files:**
- Modify: `docs/superpowers/specs/2026-12-31-tch-rectstair-outrail-design.md`（§4 门禁数字）
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`（Batch 31 行）

- [ ] **Step 1: 跑全量门禁**

Run: `dotnet test CadAgent.sln -v minimal`
Expected: 0 失败；把数字写进 spec §4。

- [ ] **Step 2: 空白检查**

Run: `git diff --check`
Expected: 无输出。

- [ ] **Step 3: 提交 closure**

```bash
git add docs/superpowers/specs/2026-12-31-tch-rectstair-outrail-design.md docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md
git commit -m "docs: TCH_RECTSTAIR outRail batch closure"
```
