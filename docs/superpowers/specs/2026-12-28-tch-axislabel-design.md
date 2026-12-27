# TCH 剩余类解码与点亮补齐 · Batch 11：TCH_AXIS_LABEL 设计 spec

**日期**：2026-12-28　**状态**：已实现（closure 见 §6）　**前置**：Batch 1–10（Batch 10 提交 `e22464f`，分支 `feat/tch-drawingindex`）

## 0. 目标与范围

**目标**：完成文本标注类 `TCH_AXIS_LABEL`（TDbAxisLabelSet）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 5 标本来样断言」闭环。

**范围内**：`TDbAxisLabelSet` 两容器结构化解码（V5 legacy 内联、V8/V10 加密流）、轴段端点与标签列表（flags/文本/偏移/可选 4 double）解析、标签文本入 `TchOverlay.Texts`、支持矩阵点亮、5 标本全量断言与样本表。

**范围外**：轴线段/轴线（圆圈/箭头/引线/折线等）矢量几何；精确轴点布置（`GetLabelCenter` 依赖文本外框与图元布置，本批按轴段均匀排布并显式披露）；轴号圈的嵌入文字图元（TDbSymbDrawingIndex 子实体由文字标签串体现，不展开几何）；剩余文本类 `TCH_COORD`（15）与 `TCH_ERRORMSG`/`TCH_NORTHTHUMB` 及几何类留后续。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_AXIS_LABEL 实例 | 解出 | 标签文本 | 备注 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V8 加密流（ver=10/own=7） | 20 | 20 | 53 | #20 为块内（owner=7492, em=0） |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5/own=4） | 2 | 2 | 21 | 两条均块内（owner=55, em=0；10+11 标签） |
| elec-tdbe-01 | — | 0 | — | 0 | |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **22** | **22（100%）** | **74** | |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 own 层字段

- `TDbAxisLabelSet::dwgInFields`（V10 `0x1c22f420`）→ `TDbCurveEntity::dwgInFields`（公共层同 Batch 1`TCH_TEXT`：TEntityBase + TEntityFields + XDataMap；V8 流布局同其他 TDbCurveEntity 派生类，无 TDbSymbWithText 头）。
- `TDbAxisLabelSet` own 层（`readUChar own`，V10 闸 `own > 7 → 0x12d`）：

```
own 字节后（所有分支）：
    f150 (+0x150)：own<3 ? readUChar : readShort（BitShort）
legacy（own < 7；实测 own=4）：
    HardPointerId +0x200（句柄流，不占主/文本位）
    Point2d p160 (+0x160；主数据流 2 × raw double)
    Point2d p178 (+0x178；主数据流 2 × raw double)
    double bulge (+0x158；BitDouble)
    if own < 6：count = readUChar；else count = readShort
    count × label item：
        flags：own<3 ? readUChar : readShort（实测 s3: 0/0x1/0x30）
        string 文本（Text）
        double d0（+0x10；实测轴号间距/偏移类值）
        if own > 2：flags&0x80 → double d1；flags&0x100 → double d2
        if own > 4：flags&0x400 → double d3；flags&0x800 → double d4
    double +0x1e0 (V1E0)
    double +0x1e8 (V1E8)
    if own < 3：+0x1f0 = +0x1e8；else double +0x1f0 (V1F0)
    double +0x1f8 (V1F8)
    if own < 2：默认层 AXIS_TEXT；else HardPointerId +0x208（句柄流）
    if own > 3：u210 = readShort
    if own > 4：u212 = readShort
own == 7（V8/V10 新路；实测 arch-s1）：
    ver18 = readUChar (0x11=V8 / 0x12=V10)
    HardPointerId（句柄流）
    TDReadItem(Point2d) → p160（主数据流 2 × raw double）
    TDReadItem(Point2d) → p178（主数据流 2 × raw double）
    TDReadItem(double) → bulge
    TDReadItem(ushort) → count
    count × label item：
        TDReadItem(ushort) → flags
        readString → 文本（UTF-16）
        TDReadItem(double) → d0
        flags&0x80 → double d1；flags&0x100 → double d2；flags&0x400 → double d3；flags&0x800 → double d4
    TDReadItem(double) → V1E0
    TDReadItem(double) → V1E8
    TDReadItem(double) → V1F0
    TDReadItem(double) → V1F8
    HardPointerId（句柄流）
    TDReadItem(ushort) → u210
    TDReadItem(ushort) → u212
```

**公共字段表实测**：全部 22 条含 1 个动态字段 `变前项排列编号`（type 0 bool，1 bit）；无 type 208 样本。
**标本字段值**：`f150=0`、`bulge=0`、`V1E0=0`、`V1E8=40`、`V1F0=40`、`V1F8=4`、`u210=7`、`u212=65535`（V8）/未读（legacy own=4）、`d8=50`（s1）/`200`（s3）、`d10≈0`、`tbf=0`、标签 flags 仅 `0/0x1/0x30`（无可选 double 位）。

### 2.2 关键函数依据（V10）

- `GetLabel(i)` → 列表项 string（+0x1a0）；`GetAxis` → 由 p160/p178 与 bulge 构成的曲线段（`TGGeCurveSegment`）；`GetLeaderLen` → +0x1e8（side 0）/ +0x1f0（side 1）×scale；`GetText` 组合嵌入 DrawingIndex 文本；`GetLabelCenter` 按轴方向/偏移/leader 定位。
- 标签串可见文本为列表项文本（如 `1-A`、`A..E`、`1..9`、`1/2`、`1/A`、`DT` 系列等）。

### 2.3 渲染语义（含简化披露）

- **文本记录**：每个非空标签文本（`string.IsNullOrWhiteSpace` 过滤）生成一条 `TchTextRecord`（`DxfClass="TCH_AXIS_LABEL"`）；位置仍按完整标签列表下标均匀排布，句柄按输出顺序为 `handle`、`handle#2`、`handle#3`…（同 IndexPointer 约定）。
- **字高**：类无纸面字高字段，按同族默认纸面 3.5mm × `TEntityBase d8`：arch-s1 175、arch-s3 700。
- **旋转**：`归一化(layoutRotation)`（`TEntityBase +0x10`；5 标本实测 ≈0）。
- **锚点（简化布局）**：沿轴段 `p160 → p178` 均匀排布：第 i 个（共 n 个）取 `t = n==1 ? 0.5 : i/(n-1)`，位置 `p160 + (p178−p160)×t`（单标签取中点，多标签首尾落在轴段端点）。
- **已知简化/范围外（显式披露）**：
  - 轴线段、轴号圆圈、引线/箭头等矢量几何不渲染；
  - 精确标签坐标依赖文本外框、引线长度、flags 位与轴曲线 bulge 的 `GetLabelCenter` 完整链路，本批以轴段均匀排布作为确定性近似；标签项 `flags/d0/d1..d4` 已完整解码保留在模型（`TchAxisLabelItem`），不用于布局猜测；
  - `TCH_AXIS_LABEL` 中嵌入 TDbSymbDrawingIndex 的文本已由标签列表串覆盖，不重复生成子图元。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 文本 | X | Y | 字高 | 备注 |
|---|---|---|---|---|---|---|
| arch-s1 | 1C8F | 1-A | 92982.94 | 112150.71 | 175 | 单标签中点 |
| arch-s1 | 1CA6 | A | 63707.94 | 96642.35 | 175 | 5 标签首 |
| arch-s1 | 1CA6#2 | B | 63707.94 | 102216.13 | 175 | |
| arch-s1 | 1CA6#5 | E | 63707.94 | 118937.49 | 175 | 5 标签尾 |
| arch-s1 | 1D53 | 2-A | -224558.16 | 342128.87 | 175 | 块内 |
| arch-s3 | 51 | 1 | -0.31 | 121199.69 | 700 | 块内；10 标签首 |
| arch-s3 | 51#3 | 1/2 | -0.31 | 92044.13 | 700 | 10 标签 i=2/9 处 |
| arch-s3 | 51#10 | 9 | -0.31 | -10000.31 | 700 | 10 标签尾 |
| arch-s3 | 61 | A | 94199.69 | -0.31 | 700 | 11 标签首 |
| arch-s3 | 61#11 | J | -10000.31 | -0.31 | 700 | 11 标签尾 |

## 3. 实现设计

- **Core**：新增 `TchAxisLabelDecoder`（`Decode(main, textStream) → TchAxisLabelGeom?`；`TchAxisLabelItem`/`TchAxisLabelText`）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_AXIS_LABEL` 分支（顺序句柄 `handle/#2/…`）；`TchSupportMatrix` 增登记项（静态矩阵 12→13 条）；`TchSessionSupportMatrix` 自然覆盖（Texts 类）。
- **View**：复用 `TchRenderItems` 文本通道（只读、`tch:{handle}:t`、模型空间/非空过滤；块内/纸面按 Space 跳过）。
- **侧车**：复用 `texts` 数组，无 schema 变更；旧侧车缺类时 working 泛化重建自动补齐。

## 4. 验收与测试

- Core 17 例（含 ver7/8 理论 2 例）：legacy 基础/可选 flags 0x80/0x100/0x400/0x800、own1/own2/own3 默认与短格式、own6 BitShort 计数/flags、计数超 2048 fail-closed、空标签过滤并保留下标位置、字段表 bool/未知、全前缀截断、own 越界/非有限；V8 流、V10 流（flags 双值 + 旋转）、流错误路径/截断、非有限、ver7/8。
- Data：arch-s1 20/20（53 记录）、arch-s3 2/2（21 记录，块内）；零分母 3 标本；overlay 合成 `AxisLabelV5` 2 记录；侧车 17 文本往返；会话矩阵独占点亮；arch-s3 旧侧车缺失重建 21 条。
- View：AxisLabel 文本图元 Locked/层/旋转映射；`SupportMatrixNotesTests` 未点亮标注夹具改 `TCH_COORD`；LightUp elec-01 不受影响（该标本 0 实例）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchAxisLabelDecoder` | 新增 Core 解码器（legacy own≤6 + V8/V10 own=7） |
| `TchOverlayDecoder` | `TCH_AXIS_LABEL` 进 `Texts`（顺序多记录 `handle/#2/…`） |
| `TchSupportMatrix` | 新增 `TCH_AXIS_LABEL` 登记项（静态矩阵 12→13 条） |
| `tch-overlay.json` | 无 schema 变更 |
| 侧车旧数据 | 缺 AxisLabel 自动源重建（泛化条件） |

## 6. Closure（2026-12-28 实测）

- **Batch 11 交付**：`TchAxisLabelDecoder`（legacy own≤6 + V8/V10 own=7；标签项完整解码 flags/d0/d1..d4）；AxisLabel 入 overlay/矩阵/渲染文本；旧侧车缺类源重建。
- **标本实测**：2 有样标本 **22/22** 解出（arch-s1 20、arch-s3 2），标签文本 74 条（53+21）；样本表断言全绿。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **4906 通过 / 0 失败 / 47 跳过**（Core 964、Data 1745、View 915、Cli 615 等 11 项目全绿）；临时探针已删。
- **PR #72 审查补强**：非空标签过滤实现（Core + overlay 用例）；补 own=1/own=3/计数超 2048 用例。
- **未决/后续**：轴线段/圆圈等符号几何、精确 `GetLabelCenter` 排布、`TCH_COORD`（15）与 `TCH_ERRORMSG`/`TCH_NORTHTHUMB` 及几何类留后续。
