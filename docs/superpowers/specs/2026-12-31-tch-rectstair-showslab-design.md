# TCH_RECTSTAIR showSlab(bit18) 语义补齐 · Batch 30 设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §4）　**前置**：Batch 29（`a4ab154`）

## 0. 范围

**目标**：flags bit18（`ExplodeOrDraw2d` 的 `flags>>18 & 1`，此前已放行但未消费）决定是否输出平台轮廓——置位才输出平台；清零时只出两跑楼梯/栏杆/箭头等其余几何，不再多画平台。

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0 只读。

## 1. RE 事实（复核纠正）

`TDbRectStair::ExplodeOrDraw2d @0x1c413aa0` 的平台段结构（`rect_explode.c` 382–493 行）：

```
if (GetSlabSize1 <= eps || GetSlabSize2 <= eps) {
    // 退化平台：由子跑角点画 1~2 条差值线（用 GetUpRight2d/GetLowRight2d/GetUpLeft2d/GetLowLeft2d）
} else {
    if ((flags >> 18 & 1) != 0) {
        // 画平台（AddTempRail(slab, …) 后 TDbSlab::ExplodeOrDraw2d）
    }
    // bit18 清零：平台尺寸正常时什么也不画
}
```

- 纠正上一轮说法：bit18 不是"插在差值线 else 里"，而是「平台尺寸正常」分支内的开关；尺寸 ≤ eps 的退化分支是另一条路（`size1/size2 <= 0`），本批仍 fail-closed。
- 另：bit18 置位时平台还会挂 temp rail（`TDbSlab::AddTempRail`）；本批不改栏杆输出通道，维持现状。

## 2. 实现

- `TchRectStairDecoder.Build`：`showSlab = (flags & 0x40000u) != 0`；未置位时 `SlabOutline` 为空列表（跳过 arc/直边的轮廓构造与定向），其余几何不变。
- `TchOverlayDecoder`：仅 `SlabOutline.Count >= 2` 时追加闭合折线（避免空折线进记录）。
- flags 允许位不变（`0x47060F`）。

## 3. 验收

- Core 新增 `Decode_ShowSlabOff_OmitsSlabOutline`：`Flags & ~0x40000` → `SlabOutline` 空、其余几何（Segments/箭头/栏杆）仍在；置位时 4 点不变。
- 标本 flags 均为 `0x60605`（bit18 置位），17/17 断言无回归。
- 全量门禁见 §4。

## 4. Closure（2026-12-31 实测）

- 交付：bit18 showSlab 语义（Core `Build` + overlay guard + Core 测试 1 例）。
- Core `TchRectStairDecoderTests` 10 例全过；Data `TchRectStairSpecimenTests` 3 例全过。
- 全量门禁：`dotnet test CadAgent.sln -v minimal` **5276 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 29 的 5275 新增 Core 1 例）。
