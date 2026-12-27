# TCH 剩余类解码与点亮补齐 · Batch 4：TCH_ELEVATION 设计 spec

**日期**：2026-12-26　**状态**：已实现（closure 见 §6）　**前置**：Batch 3（本地 `feat/tch-drawingname` `40fe0bb`，TCH_DRAWINGNAME 81/81）

## 0. 目标与范围

**目标**：按父切片流程完成第四个文本标注类 `TCH_ELEVATION`（TDbSymbElevation + TDbSymbWithText）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」闭环。

**范围内**：`TCH_ELEVATION` 三容器解码（V5/V6 内联、V6 文本流容器、V8/V10 加密路）、`TEntityFields` 字段类型补齐（bool/整数等）、overlay/侧车复用 `TchOverlay.Texts`、只读文本图元、支持矩阵点亮、3 个有样标本 601/601 全量断言与样本表。

**范围外**：`own ver < 2` 的老版本转换（标本未观测，含 `GetDefaultTextLocation`/旋转改写，实现 fail-closed）；`text2`/`temp1`/`temp2`/`d1b8`/`b1d8` 等已校验但不渲染的次字段语义；其余文本类与几何类留后续批次。

## 1. 分母（5 标本 census 实测）

| 标本 | TCH_ELEVATION census | 解出 | 空文本 | overlay Elevation | 模型空间非空（渲染口径） | 块内/纸面跳过 |
|---|---|---|---|---|---|---|
| arch-s1 | 320 | 320 | 0 | 320 | 309 | 11（block 4+7） |
| arch-s2 | 23 | 23 | 0 | 23 | 22 | 1（block） |
| arch-s3 | 258 | 258 | 0 | 258 | 238 | 20（block） |
| elec-tdbe-01 | 0 | 0 | 0 | 0 | 0 | 0 |
| elec-tdbe-02 | 0 | 0 | 0 | 0 | 0 | 0 |
| 合计 | **601** | **601（100%）** | 0 | 601 | 569 | 32（全为块内） |

## 2. RE 规格

逆向目标同 Batch 1–3：`C:\Tangent\TElecT20V5\sys22x64\tch_kernal.arx`（V5）与 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 TDbSymbWithText 公共层

`TDbSymbElevation::dwgInFields`（V10 `0x1c378590`）→ `TDbSymbWithText::dwgInFields`（V10 `0x1c37a9a0`）→ `TDbCurveEntity::dwgInFields`（`AcDbEntity` + `TEntityBase`）。

**TDbSymbWithText own 层**（`readUChar ver_w`，实测 legacy=3 / 新路=4）：
```
ver_w < 4 (legacy)：
    HardPointerId             (句柄流)
    d158 = readDouble         (+0x158；纸面字高 mm，实测 3.5)
    if ver_w >= 2：d160 = readDouble；HardPointerId
    if ver_w >= 3：u170 = readUShort(BitShort)；否则默认 7
ver_w == 4 (V8/V10 新路)：
    own ver18 = readUChar     (0x11=V8 / 0x12=V10)
    TDReadItem(double)  → d158
    TDReadItem(double)  → d160
    TDReadHardPointerId
    TDReadItem(ushort)  → u170
```
Batch 2 的 `TchMultiLeaderDecoder` 已实现同款逻辑；本批抽为共享 `TchSymbWithTextCodec`（`TryReadLegacy` / `TryReadStreamNew` / `DecNext`），ML 改为复用（行为不变，ML 741/741 与全部 ML 单测保持绿）。

### 2.2 TDbSymbElevation own 层字段

`readUChar own`（V10 闸 `<6`；实测 legacy=3、V8/V10=5）：
```
own < 5 (legacy，实绩 2..4)：
    flags = readUChar                     (+0x178；实测 50 / 0)
    anchor = readPoint2d                  (+0x180；主数据流 raw double 点对 (X,Y))
    text1 = readString                    (+0x198；V5 内联 GBK / V6 文本流 UTF-16)
    readDouble                            (+0x1a0)
    if flags & 4：readDouble              (+0x1b0)
    if flags & 8：readDouble              (+0x1a8)
    if own >= 2：
        readDouble                        (+0x1b8；实测默认 -1000)
        readUChar                         (+0x1d8；实测 7/123)
        readPoint2d ×2                    (temp1/temp2；主数据流 raw 点对)
        readString                        (+0x1e0；text2，实测空串)
        if own >= 4：readUChar            (+0x200)
        （own == 2 时点写入 textPt/lowTextPt；格式相同）
    own < 2：未观测且含默认点/旋转改写 → 实现 fail-closed null
own == 5 (V8/V10 新路)：
    own ver18 = readUChar                 (0x11/0x12)
    TDReadItem(uchar)  → flags
    readPoint2d → anchor                  (主数据流 raw×2)
    readString → text1                    (文本流 UTF-16)
    TDReadItem(double) → +0x1a0
    if flags & 4：TDReadItem(double) → +0x1b0
    if flags & 8：TDReadItem(double) → +0x1a8
    TDReadItem(double) → +0x1b8
    TDReadItem(uchar)  → +0x1d8
    readPoint2d ×2 → temp1/temp2          (主数据流 raw×2)
    readString → text2                    (文本流 UTF-16)
    TDReadItem(uchar)  → +0x200
```
实测 V5 样本 `own=3`（arch-s2/s3），V8 样本 `own=5`（arch-s1）。

### 2.3 TEntityFields 动态字段表（知识补齐）

`TEntityField::DwgIn`（V10 `0x1c4fd880`）读取：`readString name` → `readShort type` → 按 type 读值：
- `0` bool（`readBool` 1 bit）；`1/2` char（8 bit）；`3` uchar（8 bit）；`4` short（BitShort）；`5` ushort（BitShort）；`6` int（BitLong）；`7` uint（BitLong）；`100` 嵌套 `TEntityFields`；`101` 字符串；`200` double。

实测 Elevation 字段表：arch-s2 为 `标高注释在右侧` + `type=0` 值 1（bool）；arch-s3 同名 + `type=6` 值 1（int）。Batch 3 及以前仅支持 `type=200`（ML 的 `线下文字页宽`），本批按反编译补齐上述类型；未列类型仍 fail-closed。`TEntityFields::DwgIn`（V10 `0x1c491460`）计数从主流 BitLong 读入，循环 `count` 次 `TEntityField::DwgIn`。

### 2.4 渲染语义（实测确定）

- **锚点**：`+0x180` 点对（主流 raw double `(X,Y)`；两代一致），样本落在各标本原生 bbox 内（V8 与 V5 均验证）。
- **文本**：`text1`（去尾部 NUL）；样本实测 `5.5&结构`、`12.7&装饰铝板`、`513.50`、`-6.200&结构/-5.200&建筑` 等。
- **字高**：`d158`（纸面 mm，实测恒 3.5）× `TEntityBase d8`（比例，实测 50/100/200/300；有效域 (0,1e6) 否则 1.0）→ 175/350/700/1050。
- **旋转**：`归一化(布局旋转 TEntityBase +0x10 + 文本旋转 TDbSymbWithText +0x160)` 到 `[0,2π)`，溢出 fail-closed。实测 arch-s2 全部 23 条 `5.7667 rad`（330.4°），其余 0（浮点尾差 1.6e-15）。
- **可选/次字段**：`flags&4`、`flags&8` 与 `own>=2` 的 `+0x1b8/+0x1d8/temp1/temp2/text2`、`own>=4` 的 `+0x200`、新路 `+0x200` 均按结构读取并校验，本批不进入渲染。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 文本 | X | Y | 字高 | 旋转(rad) | 层 | 空间 |
|---|---|---|---|---|---|---|---|---|
| arch-s1 | 183 | 5.5&结构 | -144643.65 | -4528.98 | 175.0 | 0 | DIM_ELEV | 模型 |
| arch-s1 | 201 | 12.7&装饰铝板 | 281150.02 | 98360.61 | 175.0 | 0 | A-ANN0-ELEV | 模型 |
| arch-s1 | 263 | 12.6&结构 | 293510.44 | 103040.79 | 175.0 | 0 | — | 模型 |
| arch-s2 | C5C | 513.50 | 17018198.64 | 30190613.71 | 1050.0 | 5.7667 | HT-A-Anno-Elev | 模型 |
| arch-s2 | C5E | 512.5 | 17046543.48 | 30328999.76 | 1050.0 | 5.7667 | — | 模型 |
| arch-s2 | C5F | 511.8 | 17204874.97 | 30232904.38 | 1050.0 | 5.7667 | — | 模型 |
| arch-s3 | 10D1 | 12.000 | 53870.91 | 575290.62 | 700.0 | 0 | A-ANN0-ELEV | 模型 |
| arch-s3 | 10D5 | 18.000&结构 | 54210.55 | 875320.97 | 700.0 | 0 | — | 模型 |
| arch-s3 | 173C | -6.200&结构/-5.200&建筑 | 11927.99 | -292016.12 | 350.0 | 0 | — | 模型 |
| arch-s3 | 1816 | -6.700&结构/-6.400&建筑 | 65304.71 | -296038.00 | 350.0 | 0 | — | 模型 |

空间分布：arch-s1 模型 309 / block `H56W4J` 4 / block `4RA3QH54QH54WH` 7；arch-s2 模型 22 / block `A$C2EC40264` 1；arch-s3 模型 238 / block `A$C26C3740B` 20。

## 3. 实现设计

- **Core**：新增 `TchSymbolWithTextCodec`（公共 TDbSymbWithText 头，ML/Elevation 共用）；新增 `TchElevationDecoder.Decode(main, textStream) → TchTextGeom?`；`TchPayloadCodec.ReadEntityFields` 按 §2.3 扩展类型；`TchMultiLeaderDecoder` 改用公共 codec；未知字段类型/截断/非有限/版本越界 fail-closed 返回 null。
- **Data**：`TchOverlayDecoder` 新增 `TCH_ELEVATION` 分支（进 `TchOverlay.Texts`，`DxfClass="TCH_ELEVATION"`）；`TchSupportMatrix` 增登记项（共 6 条）；会话矩阵/侧车/working 重建（既有泛化逻辑）自动覆盖。
- **View**：复用 `TchRenderItems` 的 `Texts` 渲染通道（`tch:{handle}:t`，Locked，层色，字高，`RotationDeg` rad→deg 映射；旋转/多行沿用 Batch 2 修复后的 `RenderTextMetrics` 与既有水平绘制策略）。

## 4. 验收与测试

- Core `TchElevationDecoderTests`（26 例）：legacy 合成（锚点/文本/字高/旋转）、负角归一化与溢出 fail-closed、own 版本 0/1/5/6 fail-closed、own=4 尾字节、`flags` 4/8/50、字段表实测类型 0/6 与全类型（0/1/2/3/4/5/6/7/100/101/200）、未知字段类型、全前缀截断、非有限值、V6 文本流容器、V8/V10 加密路（含 V8/V10 旋转与 `flags` 可选字段、double 字段）、tbf!=0、未知字段类型、main/text 全前缀截断、ver7/8/非法 ver18。
- Data `TchElevationSpecimenTests`：3 有样标本 601/601 + 空文本 0 + overlay 数 + 模型空间可渲染数 + 块内分布 + 10 条样本表（含层/空间/旋转）。
- Data overlay/store/session/rebuild：合成 Elevation 解码、侧车往返含 Elevation、会话矩阵 Elevation 独占点亮、arch-s1 旧侧车缺 Elevation 源重建。
- View：`TchRenderItems` Elevation 文本图元（Locked/`tch:C5C:t`/层/字高/旋转映射）；elec-01 e2e 口径不变（无 Elevation，205 = 155 已支持 + 50 未解析）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchOverlayDecoder` | `TCH_ELEVATION` 进 `Texts`（`DxfClass="TCH_ELEVATION"`） |
| `TchSupportMatrix` | 新增 `TCH_ELEVATION` 登记项（静态矩阵 5→6 条） |
| `TchPayloadCodec.ReadEntityFields` | 字段类型从仅 200 扩展为 0/1/2/3/4/5/6/7/100/101/200；未知仍 fail-closed |
| `TchSymbWithTextCodec` / `TchMultiLeaderDecoder` | 公共头抽取/复用，ML 行为不变（741/741 回归） |
| `tch-overlay.json` | 无 schema 变更 |
| 哨兵/降级 | 结构不符/截断/非有限/版本越界 → null；旧侧车缺 Elevation 自动源重建 |

## 6. Closure（2026-12-26 实测）

- **Batch 4 交付**：`TchElevationDecoder`（legacy own 2..4 / V8/V10 own=5）、共享 `TchSymbWithTextCodec`、`TEntityFields` 字段类型补齐；Elevation 入 overlay/矩阵/渲染文本。
- **标本实测**：3 有样标本 **601/601** 解出（arch-s1 320、arch-s2 23、arch-s3 258；elec-01/02 为 0），空文本 0；模型空间可渲染 569、块内 32；10 条样本表断言全绿。
- **门禁**（worktree `feat/tch-drawingname`）：`dotnet test CadAgent.sln` **4669 通过 / 0 失败 / 47 跳过**（Core 843、Data 1699、View 845、Cli 615 等 11 个项目全绿）；临时探针已删，工作区仅批次文件。
- **回归说明**：`TchPayloadCodec.ReadEntityFields` 类型扩展后，旧 ML/DN 的「未知字段类型」测试从 type 5 改为真正未知的 201（type 5 已按 `TEntityField::DwgIn` 成为合法 ushort）；ML 741/741 与 DN 81/81 标本测试保持绿。
- **未决/后续**：`own<2` legacy 转换、次字段渲染；其余文本类（`TCH_MTEXT`、`TCH_ARROW`、`TCH_DRAWINGINDEX`、`TCH_INDEXPOINTER`、`TCH_AXIS_LABEL`、`TCH_SYMB_SECTION`、`TCH_COORD`、`TCH_RADIUSDIM`、`TCH_ERRORMSG`、`TCH_NORTHTHUMB`）与几何类留后续批次。
