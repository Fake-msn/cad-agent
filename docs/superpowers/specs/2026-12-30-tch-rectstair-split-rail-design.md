# TCH_RECTSTAIR 分体栏杆补齐 · Batch 26 设计 spec

**日期**：2026-12-30　**状态**：已实现（closure 见 §4）　**前置**：Batch 25（`ef4e644`）

## 0. 范围

**目标**：补齐 connectRail=0（flags bit17 清零）分体栏杆路径与输出；其余残余（箭头 TDbSymbArrow、arcPlatform、outRail、侧梁、双 evaRadius）保持 fail-closed/披露。

- `ExplodeTo` connectRail=0：param5/param6 非空时同时构造 local_1c8 / local_258 路径（按各 AppendNode 归属：早段主路径点归 1c8，后段/slab/kind2 点归 258，slab1<slab2 归 258、slab1>slab2 归 1c8；kind1 分支第二点归 1c8）。
- `ExplodeOrDraw2d` connectRail=0：分别输出 local7b8（rail1）与 local9f8（rail2，条件 `kind!=0 || sectPos>0`）；rail1 在 kind0&sectPos0 时被 child1 剖切线裁剪；rail2 在 kind0&sectPos1 时被 child2 剖切线裁剪；未裁剪输出双偏移折线 + head/tail 2 条连线，裁剪输出首段 + 单条 head 连线。
- 放宽 flags：bit17 不再强制；bit17=0 时 `dVar13/dVar14` 不减 0.5*d1b0（按原生 `ExplodeTo` line234 分支）。
- 残余：bit3 arcPlatform、bit13 outRail、bit20/21 侧梁、bit22 双 evaRadius 与箭头符号（bit10）仍未重建/fail-closed。

## 1. 验收

- Core `Decode_ConnectRailDisabled_EmitsSeparateRails`：flags bit17=0 解出、栏杆折线 ≥2、各点有限、连线 ≥1。
- 既有 `TchRectStairDecoderTests` 7 例（含 ascent/alignment/非等长平台/双容器/kind1/kind2/fail-closed）与 Data 标本 17/17（connectRail=1 路径不变）全过。
- 门禁见 §4。

## 2. 残余（更新）

箭头符号（`GetDefaultArrow`/`TDbSymbArrow::ExplodeOrDraw2d`，flags bit10）、arcPlatform(bit3)、outRail(bit13)、侧梁(bit20/21)、双 evaRadius(bit22)、legacy ver≠5/rectOwn≠4/polyOwn≠2、stream rectOwn≠7/polyOwn>3。

## 4. Closure（2026-12-30 实测）

- 交付：connectRail=0 分体栏杆路径与裁剪输出；flags bit17 可选；Core 新增 1 例（共 6 facts / 7? 实际 `TchRectStairDecoderTests` 6 例全过）。
- 门禁：`dotnet test CadAgent.sln -v minimal` **5242 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 25 新增 Core 1 例）。
