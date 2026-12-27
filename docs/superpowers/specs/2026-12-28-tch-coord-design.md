# TCH 剩余类解码与点亮补齐 · Batch 12：TCH_COORD 设计 spec

**日期**：2026-12-28　**状态**：已实现（closure 见 §6）　**前置**：Batch 1–11（Batch 11 提交 `d62f545`，分支 `feat/tch-drawingindex`）

## 0. 目标与范围

**目标**：完成文本标注类 `TCH_COORD`（TDbSymbCoord + TDbSymbWithText）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 5 标本来样断言」闭环。

**范围内**：`TDbSymbCoord` legacy（V5 own=4 等）结构化解码、坐标显示值 `p198` 按精度格式化为 `X=/Y=`（`IsAB` 时 `A=/B=`）两条文本入 `TchOverlay.Texts`、支持矩阵点亮、5 标本全量断言与样本表。

**范围外**：新路（outer ver≥7 / own=7 加密流）无标本，本批 fail-closed；引线/拐点/箭头的矢量几何；`p180` 世界坐标点与文字实际排布（`GetTextNumberPoint`/MultiLeader 展开链）精确复刻（本批以拐点 p1b0 上下半字高近似，见 §2.3 披露）；非可见标注类 `TCH_ERRORMSG`/`TCH_NORTHTHUMB` 与几何类留后续。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_COORD 实例 | 解出 | overlay 文本记录 |
|---|---|---|---|---|
| arch-s1 | — | 0 | — | 0 |
| arch-s2 | AC1018 V5 legacy（ver=5/own=4） | 15 | 15 | 30（15×X/Y 两条） |
| arch-s3 | — | 0 | — | 0 |
| elec-tdbe-01 | — | 0 | — | 0 |
| elec-tdbe-02 | — | 0 | — | 0 |
| 合计 | — | **15** | **15（100%）** | **30** |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 own 层字段

- `TDbSymbCoord::dwgInFields`（V10 `0x1c377c80`）→ `TDbSymbWithText::dwgInFields`（公共层同 Batch 4–8：TEntityBase + TEntityFields + XDataMap + TDbSymbWithText legacy/new）。
- `TDbSymbCoord` own 层（`readUChar own`，V10 闸 `own > 7 → 0x12d`；本批支持 legacy own 2..6）：

```
legacy（own < 7；实测 own=4）：
    uchar b178 (+0x178；高半字节 = 精度 GetPrecNum=byte>>4，低位 bit0 = IsAB)
    uchar b179 (+0x179；象限，实测 0..3)
    Point2d p180 (+0x180；主数据流 2 × raw double；世界坐标测量点)
    Point2d p198 (+0x198；主数据流 2 × raw double；显示坐标值，实测 = p180/1000)
    Point2d p1b0 (+0x1b0；主数据流 2 × raw double；引线拐点)
    if own > 2：uchar c8 (+0x1c8；箭头样式)
    if own >= 4：double d1d0 (+0x1d0；默认 -1000 实测存储 -1000)
    if own >= 5：double d1d8 (+0x1d8；默认 100000)
    if own >= 6：uchar f8 (+0x1f8)；Point2d p1e0 (+0x1e0)；string TextNumber (+0x200)
    else：TextNumber=""、p1e0 由 GetTextNumberPoint 派生（本批不重算）
own == 7（V8/V10 新路）：TDReadItem 加密流字段序已知，但 5 标本无实例 → 本批 fail-closed
```

**文本语义（`GetText` @ `0x1c35cdd0`）**：
- 精度 `prec = b178 >> 4`（实测 0x30→3）；`IsAB = (b178 & 1) != 0`（实测 0）。
- 格式模板：`%.{prec}f` 与 `%s=%.{prec}f`。
- 前缀：`IsAB=false` → `X` / `Y`（内存实测 `0x1c6f4db8=L"X"`、`0x1c722a88=L"Y"`）；`IsAB=true` → `A` / `B`（`0x1c6eca04=L"A"`、`0x1c70641c=L"B"`）。
- 数值取自 `+0x198` / `+0x1a0`（即 `p198.x` / `p198.y`）；`b179` 仅影响排版方向/引线，不影响文本串。
- 实测 `b178=0x30`、`b179 ∈ 0..3`、`p180=世界坐标(mm)`、`p198=p180/1000`（保留 3 位）；block 记录 d8=0.3、p180 为块局部小坐标而 p198 仍为显示值。

### 2.2 渲染语义（含简化披露）

- 每条实例输出 **2 条** `TchTextRecord`（`DxfClass="TCH_COORD"`）：`handle`（`X=`/`A=` 文本）与 `handle#2`（`Y=`/`B=` 文本）。
- 数值格式化：`p198.X.ToString("F{prec}", InvariantCulture)` / `p198.Y...` 拼接前缀。
- 字高：`paperHeight × ScaleOf(d8)`（arch-s2 模型 `3.5×300=1050`；块内 #15 `3.5×0.3=1.05`）。
- 旋转：`归一化(layoutRotation + textRotation)`（arch-s2 实测 `5.766721769 rad`）。
- 锚点（简化）：以引线拐点 `p1b0` 为中心；X 文本上移 `+0.5h`、Y 文本下移 `-0.5h`（真实 MultiLeader 文本间距/方向由字体度量与 quadrant 决定，本批不拟合）。
- **已知简化/范围外**：新路（ver≥7/own=7）无标本 fail-closed；引线/箭头几何不渲染；`p1e0` 派生点与 TextNumber 派生串未重算（own<6 标本为空），own≥6 的存储字段完整解码保留；`b179` 象限不改变文本串（与 RE `GetText` 一致）。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 文本 | X | Y | 字高 | 旋转 |
|---|---|---|---|---|---|---|
| arch-s2 | A20 | X=17065.629 | 17068909.94 | 30286250.86 | 1050 | 5.7667 |
| arch-s2 | A20#2 | Y=30280.211 | 17068909.94 | 30285200.86 | 1050 | 5.7667 |
| arch-s2 | A23 | X=17078.004 | 17077046.98 | 30287340.19 | 1050 | 5.7667 |
| arch-s2 | A23#2 | Y=30283.321 | 17077046.98 | 30286290.19 | 1050 | 5.7667 |
| arch-s2 | 1B4C | X=17065.629 | 13.96 | 8.45 | 1.05 | 5.7667（块内） |
| arch-s2 | 1B4C#2 | Y=30280.211 | 13.96 | 7.40 | 1.05 | 5.7667（块内） |

## 3. 实现设计

- **Core**：新增 `TchCoordDecoder`（`Decode(main, textStream) → TchCoordGeom?`；legacy own 2..6、outer ver≥7 fail-closed）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_COORD` 分支（`handle` / `handle#2` 两条）；`TchSupportMatrix` 增登记项（静态矩阵 13→14 条）；`TchSessionSupportMatrix` 自然覆盖（Texts 类）。
- **View**：复用 `TchRenderItems` 文本通道（只读、`tch:{handle}:t`、模型空间/非空过滤）。
- **侧车**：复用 `texts` 数组，无 schema 变更；旧侧车缺类时 working 泛化重建自动补齐。

## 4. 验收与测试

- Core 12 例（含 ver7/8/10 理论 3 例）：默认 X/Y 格式化与字段、IsAB+精度+旋转、own=2/own=3/own=5/own=6 默认与尾字段、字段表未知、全前缀截断、own/非有限、ver7/8/10 fail-closed。
- Data：arch-s2 15/15（30 记录，含块内 1B4C）；零分母 4 标本；overlay 合成 `CoordV5` 2 记录；侧车 19 文本往返；会话矩阵独占点亮；arch-s2 旧侧车缺失重建 30 条。
- View：Coord 文本图元 Locked/层映射；`SupportMatrixNotesTests` 未点亮标注夹具改 `TCH_ERRORMSG`；LightUp elec-01 不受影响（该标本 0 实例）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchCoordDecoder` | 新增 Core 解码器（legacy own 2..6；新路 fail-closed） |
| `TchOverlayDecoder` | `TCH_COORD` 进 `Texts`（`handle` / `handle#2` 两条） |
| `TchSupportMatrix` | 新增 `TCH_COORD` 登记项（静态矩阵 13→14 条） |
| `tch-overlay.json` | 无 schema 变更 |
| 侧车旧数据 | 缺 Coord 自动源重建（泛化条件） |

## 6. Closure（2026-12-28 实测）

- **Batch 12 交付**：`TchCoordDecoder`（legacy own 2..6；X/Y 坐标格式化）；Coord 入 overlay/矩阵/渲染文本；旧侧车缺类源重建。
- **标本实测**：arch-s2 **15/15** 解出，overlay 30 条记录（15×X/Y）；样本表断言全绿。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **4923 通过 / 0 失败 / 47 跳过**（Core 975、Data 1750、View 916、Cli 615 等 11 项目全绿）；临时探针已删。
- **PR #72 审查修正**：样本表 `arch-s2 1B4C#2` Y 值 6.87→7.40（8.45−1.05），标本测试补 `blkY.X/Y/Height` 与相对不变量断言；补 own=3/own=5 用例。
- **未决/后续**：新路（ver≥7/own=7）解码、引线/箭头几何与精确 MultiLeader 文本排布、`p1e0/TextNumber` 派生重算；非可见标注类 `TCH_ERRORMSG`/`TCH_NORTHTHUMB` 与几何类留后续。
