# TCH 剩余类解码与点亮补齐 · Batch 10：TCH_INDEXPOINTER 设计 spec

**日期**：2026-12-28　**状态**：已实现（closure 见 §6）　**前置**：Batch 1–9（Batch 9 提交 `f731f40`，分支 `feat/tch-drawingindex`）

## 0. 目标与范围

**目标**：完成文本标注类 `TCH_INDEXPOINTER`（TDbSymbIndexPointer + TDbSymbWithText）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 5 标本来样断言」闭环。

**范围内**：`TCH_INDEXPOINTER` 两容器结构化解码（V5 legacy 内联、V8/V10 加密流）、Up/Down 文本、索引/图号及子索引对多记录入 `TchOverlay.Texts`、支持矩阵点亮、5 标本全量断言与样本表。

**范围外**：索引标志的矢量几何（引线/圆/折线/填充等）；`XDataMap`（`T20d10` 点索引样式等，5 标本均为空）；精确字体度量偏移（`GetText2BaseRatio` 全局配置默认值、`GetTextExtends` 文本外框、`OutCircleTextAlignment` 等）；其余文本类（`TCH_AXIS_LABEL` 22、`TCH_COORD` 15）与几何类留后续。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_INDEXPOINTER 实例 | 解出 | Up/Down 非空 | 列表对 | overlay 文本记录 |
|---|---|---|---|---|---|---|
| arch-s1 | AC1027 V8 加密流（ver=10/own=5） | 29 | 29 | 12 / 12 | 0 | 82（12 UP + 12 DOWN + 29 INDEX + 29 DRAWING） |
| arch-s2 | — | 0 | — | — | — | 0 |
| arch-s3 | AC1018 V5 legacy（ver=5/own=3） | 45 | 45 | 14 / 14 | 4 条 1 对 | 126（14 UP + 14 DOWN + 45 INDEX + 45 DRAWING + 4 对子索引 8） |
| elec-tdbe-01 | — | 0 | — | — | — | 0 |
| elec-tdbe-02 | — | 0 | — | — | — | 0 |
| 合计 | — | **74** | **74（100%）** | 26 | 4 | **208** |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 own 层字段

- `TDbSymbIndexPointer::dwgInFields`（V10 `0x1c378a60`）→ `TDbSymbWithText::dwgInFields`（V10 `0x1c37a9a0`）→ `TDbCurveEntity::dwgInFields`（公共层同 Batch 4：TEntityBase + TEntityFields + XDataMap；V8 流布局同其他 `TDbSymbWithText` 派生类）。
- TDbSymbWithText own 层复用 `TchSymbWithTextCodec`（legacy ver_w≤3 / 新路 ver_w=4）。
- `TDbSymbIndexPointer` own 层（`readUChar ver`，V10 闸 `ver > 5 → 0x12d`；legacy ver ≤4，新路 ver=5）：

```
legacy（ver ≤4；5 标本 arch-s3 实测 ver=3）：
    uchar  PointIndexStyle (+0x178；实测 0/1)
    Point2d p1 (+0x180；主数据流 2 × raw double)
    Point2d p2 (+0x198；主数据流 2 × raw double)
    double RadiusRaw (+0x1b0；嵌入 DrawingIndex 半径，实测 5)
    double TextBaseLen (+0x1b8；GetTextBaseLen 基准长度，实测正负 13.9~30.8)
    double Aux1C0 (+0x1c0；实测 74.9/89.7/128.6/5/-5)
    string IndexLabel   (+0x1d8；GetIndexLabel)
    string DrawingLabel (+0x1e0；GetDrawingLabel)
    string UpText       (+0x1c8；NeedDrawUpText)
    string DownText     (+0x1d0；GetText2/NeedDrawDownText)
    if ver > 1：
        uchar count1；count1 × string → 列表 +0x228（SubDrawings）
        uchar count2；count2 × string → 列表 +0x1e8（SubIndexes）
    if ver < 3：默认 v268=-1000、v270=3、v278=0、poly 空、v310=0、Text3=""
    else：
        double v268 (+0x268；GetText2BaseRatio，实测 -1000=用全局默认)
        double v278 (+0x278)
        uchar  v270 (+0x270；dim 位置样式，实测 3)
        Poly2D (+0x280；TchExport2::ReadPoly2D)
        double v310 (+0x310；GetTextBaseLen2，实测 0)
        string Text3 (+0x318；GetText3)
    if ver < 4：线型默认 ByLayer；else HardPointerId +0x320（句柄流，不占主/文本流）
ver == 5（V8/V10 新路；5 标本 arch-s1 实测）：
    ver18 = readUChar (0x11=V8 / 0x12=V10)
    TDReadItem(uchar)   → PointIndexStyle (+0x178)
    TDReadItem(Point2d) → p1 (+0x180；主数据流 2 × raw double)
    TDReadItem(Point2d) → p2 (+0x198；主数据流 2 × raw double)
    TDReadItem(double)  → RadiusRaw (+0x1b0)
    TDReadItem(double)  → TextBaseLen (+0x1b8)
    TDReadItem(double)  → Aux1C0 (+0x1c0)
    readString → IndexLabel (+0x1d8)
    readString → DrawingLabel (+0x1e0)
    readString → UpText (+0x1c8)
    readString → DownText (+0x1d0)
    TDReadItem(uchar) count1；count1 × readString → 列表 +0x228
    TDReadItem(uchar) count2；count2 × readString → 列表 +0x1e8
    TDReadItem(double) → v268 (+0x268)
    TDReadItem(double) → v278 (+0x278)
    TDReadItem(uchar)  → v270 (+0x270)
    TchExport2::ReadPoly2D(+0x280)
    TDReadItem(double) → v310 (+0x310)
    readString → Text3 (+0x318)
    TDReadHardPointerId → +0x320（句柄流，不占主/文本流）
```

**TEntityFields 实测字段**：全部 74 条均含 2 个动态字段：
- `标注位置点` type **2**（char/uchar 8 bit，值 2）；
- `标注文字样式ID` type **208**（`AcDbHardPointerId`，filer +0x88，句柄流独立承载，主/文本数据流无位消费）。
本批扩展 `TchPayloadCodec.ReadEntityFields` 支持 type 208（不消费主/文本位，句柄流路径），其余未知类型仍 fail-closed。

### 2.2 文本语义与渲染（含简化披露）

- **取用顺序 / 句柄**：按 `UP → DOWN → INDEX → DRAWING → (每个列表对) SUB_INDEX → SUB_DRAWING → TEXT3` 顺序输出；`TchOverlayDecoder` 对多记录依次赋 `handle`、`handle#2`、`handle#3`…
  - 文本非空才输出（Up/Down 可为空；INDEX/DRAWING 标本全非空；Text3 标本全空）。
  - 列表对语义（`GetText`）：`list2[i-1] → IndexLabel`、`list1[i-1] → DrawingLabel`（各生成一行/一条 TDbText，与嵌入 DrawingIndex 的 INDEX/DRAWING 对应）。
  - 列表长度不一致（`list1.Count != list2.Count`）fail-closed 返回 null（不再静默丢弃多余项）。
- **字高**：`paperHeight × scale`（arch-s1 `3.5×50=175`；arch-s3 模型 `3.5×100=350`、块内 `3.5×200=700`）。
- **旋转**：`归一化(layoutRotation + textRotation)`（5 标本实测 0/1.6e-15）。
- **锚点（简化布局，按 RE GetTextBasePoint/GetIndexCenter 骨架）**：
  - 基准点 `base = p2 + polar(layoutRotation, TextBaseLen × scale)`（RE `GetTextBasePoint` 同式）；
  - UP/DOWN：`base ± rotate(layout+π/2) × height`（RE `FUN_1c009960/FUN_1c007320` local 偏移 + `GetText2BaseRatio`；`v268=-1000` 回退全局默认，取比例 1.0）；
  - 基础 INDEX/DRAWING：以 `base` 为中心；两者并存时 INDEX 上移 `+0.5h`、DRAWING 下移 `-0.5h`；
  - 子索引对 i（1-based）：中心 `base + polar(layoutRotation, 2 × max(0,RadiusRaw) × scale × i)`，再按 INDEX/DRAWING 上/下 `±0.5h` 排布；
  - TEXT3：`base`。
- **已知简化/范围外（显式披露）**：
  - 引线/圆/折线/填充等矢量几何不渲染（文本类批次只渲染文本）；Poly2D 完整消费校验不存储；
  - 精确字体度量/对齐（`GetTextExtends`、`OutCircleTextAlignment`、`GetText2BaseRatio` 全局默认值具体数、`GetTextRatio` 字段 `文字字高系数`）未复刻，锚点采用上述确定性公式；
  - 嵌入 DrawingIndex 圆符号本批只输出其 INDEX/DRAWING 文本，不输出其 SCALE/几何；
  - XDataMap 分支（`T20d10` 点索引样式等）标本全空，未点亮。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 角色 | 文本 | X | Y | 字高 |
|---|---|---|---|---|---|---|
| arch-s1 | 16B | UP | 自助洗车棚排水沟 | -138951.34 | -22439.77 | 175 |
| arch-s1 | 16B#2 | DOWN | 参国标24J306 | -138951.34 | -22789.77 | 175 |
| arch-s1 | 16B#3 | INDEX | 2 | -138951.34 | -22527.27 | 175 |
| arch-s1 | 16B#4 | DRAWING | 3-25 | -138951.34 | -22702.27 | 175 |
| arch-s1 | 5888 | INDEX | 1 | 172785.97 | 224436.67 | 350 |
| arch-s1 | 5888#2 | DRAWING | D01 | 172785.97 | 224086.67 | 350 |
| arch-s3 | 4D44 | UP | 散水暗沟 | 78064.36 | 113682.56 | 350 |
| arch-s3 | 4D44#2 | DOWN | 参西南18J812 | 78064.36 | 112982.56 | 350 |
| arch-s3 | 4D44#3 | INDEX | 5 | 78064.36 | 113507.56 | 350 |
| arch-s3 | 4D44#4 | DRAWING | 7 | 78064.36 | 113157.56 | 350 |
| arch-s3 | 4D44#5 | SUB_INDEX | 5a | 79064.36 | 113507.56 | 350 |
| arch-s3 | 4D44#6 | SUB_DRAWING | 4 | 79064.36 | 113157.56 | 350 |
| arch-s3 | 692A | INDEX | 3 | 43521.72 | 87399.83 | 700（块内） |
| arch-s3 | 692A#2 | DRAWING | DT01 | 43521.72 | 86699.83 | 700（块内） |

## 3. 实现设计

- **Core**：新增 `TchIndexPointerDecoder`（`Decode(main, textStream) → TchIndexPointerGeom?`）；`TchPayloadCodec.ReadEntityFields` 增 type 208（`AcDbHardPointerId`，句柄流不占主/文本位）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_INDEXPOINTER` 分支（顺序句柄 `handle/#2/#3…`）；`TchSupportMatrix` 增登记项（静态矩阵 11→12 条）；`TchSessionSupportMatrix` 自然覆盖（Texts 类）。
- **View**：复用 `TchRenderItems` 文本通道（只读、`tch:{handle}:t`、模型空间/非空过滤；块内/纸面按 Space 跳过）。
- **侧车**：复用 `texts` 数组，无 schema 变更；旧侧车缺类时 working 泛化重建自动补齐。

## 4. 验收与测试

- Core 17 例（含 ver7/8 理论 2 例）：legacy 全字段/文本位置、无 Up/Down、own=1/own=2 默认、列表长度不一致 fail-closed、poly 计数超 2048、Poly2D/Text3、字段表 type2/type208 与未知类型、全前缀截断、own 越界/非有限；V8 流、V10 流（子索引 + 旋转）、流列表计数超 255、流错误路径/截断、非有限、ver7/8。
- Data：arch-s1 29/29（82 记录）、arch-s3 45/45（126 记录，含 4 条子索引对、块内 692A）；零分母 3 标本；overlay 合成 `IndexPointerV5` 6 记录；侧车 15 文本往返；会话矩阵独占点亮；arch-s3 旧侧车缺失重建 126 条。
- View：IndexPointer 文本图元 Locked/层/旋转映射；`SupportMatrixNotesTests` 未点亮标注夹具改 `TCH_AXIS_LABEL`；LightUp elec-01 不受影响（该标本 0 实例）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchIndexPointerDecoder` | 新增 Core 解码器（legacy own≤4 + V8/V10 own=5） |
| `TchPayloadCodec.ReadEntityFields` | 新增 type 208（`AcDbHardPointerId`，无主流位消费） |
| `TchOverlayDecoder` | `TCH_INDEXPOINTER` 进 `Texts`（顺序多记录 `handle/#2/…`） |
| `TchSupportMatrix` | 新增 `TCH_INDEXPOINTER` 登记项（静态矩阵 11→12 条） |
| `tch-overlay.json` | 无 schema 变更 |
| 侧车旧数据 | 缺 IndexPointer 自动源重建（泛化条件） |

## 6. Closure（2026-12-28 实测）

- **Batch 10 交付**：`TchIndexPointerDecoder`（legacy own≤4 + V8/V10 own=5）；`TchPayloadCodec` 支持 TEntityField type 208；IndexPointer 入 overlay/矩阵/渲染文本；旧侧车缺类源重建。
- **标本实测**：2 有样标本 **74/74** 解出（arch-s1 29、arch-s3 45），overlay 208 条记录（82+126）；样本表断言全绿。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **4885 通过 / 0 失败 / 47 跳过**（Core 950、Data 1739、View 914、Cli 615 等 11 项目全绿）；临时探针已删。
- **PR #72 审查补强**：列表长度不一致改为 fail-closed（返回 null）；补 own=2、列表超 255、poly 超 2048 用例。
- **未决/后续**：引线/圆等符号几何、XDataMap `T20d10` 样式分支、精确字体度量对齐；其余文本类（`TCH_AXIS_LABEL` 22、`TCH_COORD` 15）与几何类留后续。
