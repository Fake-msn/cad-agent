# TCH 剩余类解码与点亮补齐 · Batch 9：TCH_DRAWINGINDEX 设计 spec

**日期**：2026-12-27　**状态**：已实现（closure 见 §6）　**前置**：Batch 1–8（PR #71 已 squash 合入 main `f6f8133`）

## 0. 目标与范围

**目标**：按父切片流程（`docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md` §0）完成文本标注类 `TCH_DRAWINGINDEX`（TDbSymbDrawingIndex + TDbSymbWithText）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 5 标本来样断言」闭环。

**范围内**：`TCH_DRAWINGINDEX` 三容器结构化解码（V5/V6 legacy 内联、V6 文本流、V8/V10 加密路）、overlay/侧车复用 `TchOverlay.Texts`（最多三条记录：索引/图号/比例）、支持矩阵点亮、5 标本全量断言与样本表。

**范围外**：索引符号的圆圈/引线/分割线等矢量几何（本批只渲染文本）；`XDataMap` 相关分支（`T20d1` 是否画图名、`T20d3` 图名、`T20d4` 图名高度、`T20d5/T20d6` 图名偏移、`T20d27` 样式、`T20d28` 对齐等——5 标本 XDataMap 全空，无样本可验证）；其余文本类（`TCH_INDEXPOINTER` 74、`TCH_AXIS_LABEL` 22、`TCH_COORD` 15）与几何类留后续批次。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_DRAWINGINDEX 实例 | 解出 | 空索引串 | overlay 文本记录（INDEX/#2 DRAWING/#3 SCALE） |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V8 加密流 | 73 | 73 | 0 | 73 索引 + 8 比例 = **81**（图号全空，无 #2） |
| arch-s2 | AC1018 | 0 | — | — | 0 |
| arch-s3 | AC1018 V5 legacy | 6 | 6 | 0 | 6 索引 + 6 图号 = **12**（IsDrawScale=0，无 #3） |
| elec-tdbe-01 | AC1018 | 0 | — | — | 0 |
| elec-tdbe-02 | AC1027 | 0 | — | — | 0 |
| 合计 | — | **79** | **79（100%）** | 0 | 93 条记录 |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 own 层字段

- `TDbSymbDrawingIndex::dwgInFields`（V10 `0x1c378210`）→ `TDbSymbWithText::dwgInFields`（V10 `0x1c37a9a0`）→ `TDbCurveEntity::dwgInFields`（公共层同 Batch 4：TEntityBase + TEntityFields + XDataMap；V8 流布局同其他 `TDbSymbWithText` 派生类）。
- TDbSymbWithText own 层与本仓 `TchSymbWithTextCodec` 一致：legacy ver_w≤3（HardPointerId、+0x158 paperHeight、待 ver≥2 +0x160 textRotation、待 ver≥3 +0x170 ushort）；新路 ver_w=4（ver18 + TDReadHardPointerId + TDReadItem double×2 + TDReadHardPointerId + TDReadItem ushort）。
- `TDbSymbDrawingIndex` own 层（`readUChar ver`，V10 闸 `ver > 3 → 0x12d`）：

```
ver < 3 (legacy；5 标本实测 ver=2；ver=0/1 走默认值分支)：
    Point2d  center (+0x178；主数据流 2 × raw double；GetCenter 同此)
    double   d190   (+0x190；半径原始值，GetRadius 平台返回 d190×scale)
    double   d1a0   (+0x1a0；实测恒 0)
    string   indexLabel   (+0x1a8；GetIndexLabel)
    string   drawingLabel (+0x1b0；GetDrawingLabel)
    if ver < 2：默认值
        scaleText = "1:100"；d1d0 = 3.5；IsDrawScale = 0；
        d1d8 = d190 × 9/7；OldStyle = 2；d1e0 = 0
    else (ver == 2)：
        string   scaleText (+0x1c8；GetScaleText)
        HardPointerId +0x1c0（句柄流，不占主数据流）
        double   d1d0  (+0x1d0；GetScaleText 字高 mm)
        double   d1d8  (+0x1d8；GetScaleXDist)
        uchar    IsDrawScale (+0x1b9；IsDrawScale)
        uchar    OldStyle    (+0x1b8；GetOldStyle；实测恒 2)
        double   d1e0  (+0x1e0；实测 0.7 / 0)
ver == 3（V8/V10 新路；5 标本 arch-s1 实测）：
    ver18 = readUChar (0x11=V8 / 0x12=V10)
    TDReadItem(Point2d)  → center (+0x178；主数据流 2 × raw double，顺序 X,Y)
    TDReadItem(double)   → d190 (+0x190)
    TDReadItem(double)   → d1a0 (+0x1a0)
    readString           → indexLabel (+0x1a8)
    readString           → drawingLabel (+0x1b0)
    readString           → scaleText (+0x1c8)
    TDReadHardPointerId  → +0x1c0（句柄流，不占主/文本流）
    TDReadItem(double)   → d1d0 (+0x1d0)
    TDReadItem(double)   → d1d8 (+0x1d8)
    TDReadItem(uchar)    → IsDrawScale (+0x1b9)
    TDReadItem(uchar)    → OldStyle (+0x1b8)
    TDReadItem(double)   → d1e0 (+0x1e0)
    TDReadItem(double)   → d198 (+0x198；实测 6)
```

容器实测：arch-s1 全部 `ver=10`、`ver18=0x11`、`ownVer=3`、`XDataMap` 空（直接 BEGIN→END）、`d8=50`、`d10` ≈ 0/1.6e-15、`tbf=0`、`paperHeight=3.5`、`textRotation=0`；arch-s3 全部 `ver=5`、`d8=160`、`tbf=0`、`XDataMap` 未读（ver≤5）、`ownVer=2`，其中 #6 含动态字段表 1 项 `Y方向距离`（type 200 double）。

### 2.2 语义读取函数依据（V10）

- `GetIndexLabel` → +0x1a8；`GetDrawingLabel` → +0x1b0；`GetScaleText` → +0x1c8；`IsDrawScale` → byte +0x1b9；`GetOldStyle` → byte +0x1b8；`GetCenter` → +0x178 Point3d（以 Point2d 存储）；`GetRadius(0)` → d190 × scale（style=1 时用 +0x198）。
- `GetDrawingIndexStyle` / `IsDrawDrawingName` / `GetDrawingNameText` 走 XDataMap（`T20d27` / `T20d1` / `T20d3`；`GetDrawingNameTextHeight` 默认 8.0、`T20d4`）；5 标本 XDataMap 全空 → 样式 0（old style）、不绘制图名。
- `GetTextExtends`/对齐/`T20d28` 等依赖字体度量的偏移未逐像素复刻（见 §2.3 披露）。

### 2.3 渲染语义（实测 + 简化披露）

- **文本集合**：索引串（IndexLabel，角色 `INDEX`）、图号串（DrawingLabel，角色 `DRAWING`）、比例串（ScaleText，角色 `SCALE`；仅 `IsDrawScale != 0` 且非空时输出）。
- **字高**：INDEX/DRAWING = `paperHeight × scale`（arch-s1 3.5×50=175；arch-s3 3.5×160=560）；SCALE = `d1d0 × scale`（3.5×50=175）。
- **旋转**：`归一化(layoutRotation + textRotation)` 到 `[0,2π)`（5 标本实测 0）。
- **文本锚点（简化布局）**：
  - INDEX：仅索引存在时取符号中心 `(centerX, centerY)`；若同时存在图号则上移半字高 `(centerX, centerY + 0.5×h)`；
  - DRAWING：`(centerX, centerY − 0.5×h)`；
  - SCALE：`center + polar(layoutRotation, d1d8 × scale)`（arch-s1 `1:50` 记录 = center + (450, 0)）。
- **已知简化/范围外（显式披露）**：
  - 圆圈、分割线、引线等矢量几何不在本批（文本类批次只渲染文本）；
  - SCALE 的 Y 方向偏移原生按文字外框/`OutCircleTextAlignment`/字段表 `Y方向距离` 计算，依赖字体度量；本批取 0（`d1d8` X 距离保留使用），字段表按既有 `TEntityFields` 规则完整消费不猜测其值；
  - 图名（XDataMap `T20d3`）与数字样式（`T20d27 != 0`）分支无标本，未渲染 / fail-closed 保留为后续；
  - 外部布局旋转/文本旋转仅 0 样本，公式按同族类约定 `layout+text` 归一化。
- **句柄**：`handle`=INDEX；`handle#2`=DRAWING；`handle#3`=SCALE（固定角色后缀，缺角色时后缀仍稳定）。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 角色 | 文本 | X | Y | 字高 | 旋转 |
|---|---|---|---|---|---|---|---|
| arch-s1 | DD8 | INDEX | 1 | 126889.17 | 20938.17 | 175.0 | 0 |
| arch-s1 | 2344 | INDEX | 8 | 68986.92 | 48211.54 | 175.0 | 0 |
| arch-s1 | 2344#3 | SCALE | 1:50 | 69436.92 | 48211.54 | 175.0 | 0 |
| arch-s3 | 4555 | INDEX | 1 | -81759.98 | 13813.59 | 560.0 | 0 |
| arch-s3 | 4555#2 | DRAWING | A20 | -81759.98 | 13253.59 | 560.0 | 0 |
| arch-s3 | 455A | INDEX | 3 | -89260.71 | 10291.15 | 560.0 | 0 |
| arch-s3 | 455A#2 | DRAWING | H23 | -89260.71 | 9731.15 | 560.0 | 0 |

## 3. 实现设计

- **Core**：新增 `TchDrawingIndexDecoder`（`Decode(main, textStream) → TchDrawingIndexGeom?`；TchDrawingIndexText[Role,Text,X,Y,Height,RotationRad]）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_DRAWINGINDEX` 分支（角色→句柄后缀映射入 `TchOverlay.Texts`）；`TchSupportMatrix` 增登记项（静态矩阵 10→11 条）；`TchSessionSupportMatrix` 自然覆盖（Texts 类）。
- **View**：复用 `TchRenderItems` 文本通道（只读、`tch:{handle}:t`、层色、模型空间/非空过滤）。
- **侧车**：复用 `texts` 数组，无 schema 变更；旧侧车缺 DrawingIndex 时 `DrawingSession` working 分支的泛化「census 静态已点亮类在 persisted overlay 缺失 → 源重建」自动补齐（arch-s1 81 条回归）。
- **测试**：Core `TchDrawingIndexDecoderTests`；Data `TchDrawingIndexSpecimenTests` + overlay/store/session/rebuild/合成夹具 `DrawingIndexV5`；View `TchRenderItemsTests`、`SupportMatrixNotesTests` 未点亮标注夹具改用仍未见亮的 `TCH_INDEXPOINTER`。

## 4. 验收与测试

- Core 15 例（含 ver7/8 理论 2 例）：legacy own=2/own=1 默认、ver=1/own=0 全默认、多角色布局、比例文本 XDist/旋转、字段表、V6 文本流（NUL 修剪）、全前缀截断、own 越界/非有限、V8/V10 加密路、流路径截断/非有限/版本越界。
- Data：arch-s1 73/73（81 记录：73 INDEX + 8 #3）、arch-s3 6/6（12 记录：6 INDEX + 6 #2）、零分母 3 标本；overlay 合成 `DrawingIndexV5` 3 记录；侧车往返 13 文本；会话矩阵独占点亮；arch-s1 旧侧车缺失 DrawingIndex 源重建 81 条。
- View：DrawingIndex 文本图元 Locked/层/句柄映射；`SupportMatrixNotesTests` 未点亮夹具改用 `TCH_INDEXPOINTER`；LightUp elec-01 不受影响（该标本 0 实例）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchDrawingIndexDecoder` | 新增 Core 解码器（legacy own≤2 + V8/V10 own=3） |
| `TchOverlayDecoder` | `TCH_DRAWINGINDEX` 进 `Texts`（最多三条记录 `handle/#2/#3`） |
| `TchSupportMatrix` | 新增 `TCH_DRAWINGINDEX` 登记项（静态矩阵 10→11 条） |
| `tch-overlay.json` | 无 schema 变更 |
| 侧车旧数据 | 缺 DrawingIndex 自动源重建（泛化条件） |

## 6. Closure（2026-12-27 实测）

- **Batch 9 交付**：`TchDrawingIndexDecoder`（legacy own≤2 + V8/V10 own=3）；DrawingIndex 入 overlay/矩阵/渲染文本；旧侧车缺类源重建。
- **标本实测**：2 有样标本 **79/79** 解出（arch-s1 73、arch-s3 6），空索引串 0；overlay 93 条记录（arch-s1 81、arch-s3 12）；样本表断言全绿。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **4864 通过 / 0 失败 / 47 跳过**（Core 936、Data 1733、View 913、Cli 615 等 11 项目全绿）；临时探针已删。
- **PR #72 审查补强**：补 legacy ver=1/own=0 默认路径用例；未改 golden/标本数字。
- **未决/后续**：圆圈/引线等符号几何、XDataMap 图名/数字样式分支（标本 XDataMap 全空）、比例文本 Y 偏移字体度量；其余文本类（`TCH_INDEXPOINTER` 74、`TCH_AXIS_LABEL` 22、`TCH_COORD` 15）与几何类留后续。
