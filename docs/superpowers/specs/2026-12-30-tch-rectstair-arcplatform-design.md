# TCH_RECTSTAIR 弧形平台补齐 · Batch 27 设计 spec

**日期**：2026-12-30　**状态**：已实现（closure 见 §4）　**前置**：Batch 26（`0c76070`）

## 0. 范围

**目标**：补齐 arcPlatform（flags bit3）平台轮廓圆弧表达；其余残余（箭头/outRail/侧梁/双 evaRadius）保持披露。

- `ExplodeTo`：arcPlatform 时平台多边形第二个节点（Up）bulge=π（反汇编 uVar23/uVar24 = 0x400921fb54442d18 = π；非 arc 置 0），其余节点 bulge=0。
- 实现：`TchRectStairDecoder` allowedFlags 增 bit3（0x6060F）；平台轮廓在 arcPlatform 时构造 `TchOutline`（节点顺序仍 `[UpShift, Up, Origin, MidShift]` + slab1!=slab2 额外节点）并用 `TchPointScan.TessellateOutline(...,16)` 细分；面积>0 时反转；非 arc 保持 4/6 点直边原行为。
- 残余：箭头符号（bit10）、outRail(bit13)、侧梁(bit20/21)、双 evaRadius(bit22)、legacy/stream 非标本容器变体仍 fail-closed。

## 1. 验收

- Core 新增 `Decode_ArcPlatform_TessellatesSlabOutlineWithBulge`：flags|8 解出、SlabOutline 点数>4、全部有限、面积大于直边矩形（2650×1610）、栏杆 2 折线不变；原 fail-closed 改用 double eva bit22/connectRail 非法位。
- 全量门禁见 §4。

## 4. Closure（2026-12-30 实测）

- 交付：arcPlatform 平台 bulge π 细分；Core `TchRectStairDecoderTests` 7 例全过（新增 arcPlatform 1 例）。
- 门禁：`dotnet test CadAgent.sln -v minimal` **5243 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 26 新增 Core 1 例）。
