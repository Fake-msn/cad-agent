# TCH 剩余类解码与点亮补齐 · Batch 8：TCH_RADIUSDIM 设计 spec

**日期**：2026-12-27　**状态**：已实现（closure 见 §6）　**前置**：Batch 7（本地 `feat/tch-drawingname` `d979fbb`，TCH_SYMB_SECTION 4/4）

## 0. 目标与范围

**目标**：完成半径标注类 `TCH_RADIUSDIM`（TDbRadiusDim，继承 TDbCurveEntity）的「RE 规格 → 解码器/默认文本重建 → 渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」闭环。

**范围内**：`TCH_RADIUSDIM` legacy own=1 解码（85 标本全为 legacy own=1、flags=0、无自定义文本串）；按 `GetDefaultText` / `GetDefaultTextPos` / `GetDimText` 重建 `R<半径>` 文本、字高、旋转与默认点位；支持 flags&4 自定义文本与 flags&2 自定义文本点；overlay/矩阵/渲染文本。

**范围外**：`own=2` 加密新路（标本未观测 → fail-closed）；真正解析 TCH dimstyle 句柄（当前按 dimstyle 默认值：字高 3.0mm、比例 1、十进制精度 0；标本 85 条 flags 全 0，flags&4/&2 仅合成测试覆盖）；半径尺寸几何线渲染；直径标注（flags bit4）样本未出现，仅按 `GetDefaultText` 公式合成覆盖。

## 1. 分母（5 标本 census 实测）

| 标本 | TCH_RADIUSDIM census | 解出 | 空文本 | overlay 记录 | 模型空间非空（渲染口径） | 块内跳过 |
|---|---|---|---|---|---|---|
| arch-s1 | 0 | 0 | 0 | 0 | 0 | 0 |
| arch-s2 | 0 | 0 | 0 | 0 | 0 | 0 |
| arch-s3 | 85 | 85 | 0 | 85 | 20 | 65 |
| elec-tdbe-01 | 0 | 0 | 0 | 0 | 0 | 0 |
| elec-tdbe-02 | 0 | 0 | 0 | 0 | 0 | 0 |
| 合计 | **85** | **85（100%）** | 0 | 85 | 20 | 65 |

文本分布：`R9000` 20、`R10200` 1、`R13000` 32、`R16500` 32；层均为 `A-ANNO-DIMS`。

## 2. RE 规格

### 2.1 own 层字段（TDbRadiusDim::dwgInFields V10 `0x1c288910`）

```
readUChar own                          (V10 闸 <3；实测 legacy=1)
legacy own<2：
    flags = readUShort(BitShort)       (+0x150；85 标本均 0；bit4=直径，bit2/bit1 见下)
    HardPointerId                      (+0x1b0；dimstyle 句柄，句柄流)
    d188 = readDouble                  (+0x188；实测 17.812/11.37 等)
    p158 = readPoint3d                 (+0x158；主数据流 3 BitDouble (X,Y,Z))
    p170 = readPoint2d                 (+0x170；主数据流 raw double 点对)
    if flags & 4：text = readString    (+0x190 自定义文本)
    if flags & 2：customPos = readPoint2d (+0x198 自定义文本位置)
own == 2 (新路，标本未观测)：own18 + TDReadItem 同构字段 → 本批 fail-closed
```
注：`IsDiameter = (flags >> 4) & 1`。

### 2.2 默认文本 / 字高 / 点位 / 旋转

- **半径**：`GetRadius` = `hypot(p158 - p170)`（标本 `9000.00000896` 等，四舍五入为 `9000` 等）。
- **文本**：`flags&4` 非空 → 自定义串；否则 `GetDefaultText`（dimstyle 默认十进制精度 0、比例 1）：半径 `"R" + F0(radius)`；直径 `"%%c" + F0(2×radius)`。标本生成 `R9000`/`R10200`/`R13000`/`R16500`。
- **字高**：dimstyle 默认 `3.0mm × d8`（d8=150 → 450；d8=100 → 300）。
- **默认点位**：
  - `GetDimStartPoint`（`GetEndAngle` 等价比例 `d8`）：`start = p170 + unit(p170→p158) × d8×d188`；
  - `GetDefaultTextPos`（半径分支）：方向 `ang = angle(start→p170)`，中心偏移法向 `(1.5×d8)`；按对齐 5 居中文本换算等价左基点：`pos = start + normal(ang+π/2) × (1.5×d8)`（中心与左缘相差字宽/2，左缘与文本宽度无关）。
- **旋转**：`归一化(ang(start→p170) − 布局旋转 d10)`；`flags&2` 时用自定义位置与 `angle(p158→p170)`。
- **自定义文本点**：`flags&2` 直接采用存储点 + 半径方向角。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 文本 | X | Y | 字高 | 旋转(rad) | 层 | 空间 |
|---|---|---|---|---|---|---|---|---|
| arch-s3 | 1651 | R9000 | 79962.41 | 4010.59 | 450.0 | 5.4369 | A-ANNO-DIMS | 模型 |
| arch-s3 | 1653 | R9000 | 80698.89 | 108586.63 | 300.0 | 0.8463 | A-ANNO-DIMS | 模型 |

## 3. 实现设计

- **Core**：新增 `TchRadiusDimDecoder.Decode(main, textStream) → TchTextGeom?`（legacy own=1、flags&4/&2、默认文本/字高/点位/旋转；fail-closed）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_RADIUSDIM` 分支（进 `Texts`，`DxfClass="TCH_RADIUSDIM"`）；`TchSupportMatrix` 增第 10 条登记项。
- **View**：复用 `TchRenderItems` 文本通道。

## 4. 验收与测试

- Core `TchRadiusDimDecoderTests`（12 例）：默认 R 文本/点位/字高/旋转、直径 `%%c`、自定义文本、自定义点、布局旋转减法、非有限/零半径、全前缀截断、own 0/2/3 越界、ver7/8。
- Data `TchRadiusDimSpecimenTests`：arch-s3 85/85 + 空文本 0 + 文本分布 + 模型/块内分布 + 2 组样本值。
- Data overlay/store/session/rebuild：合成 RadiusDimV5 解码、侧车往返、会话矩阵 RadiusDim 独占点亮、arch-s3 旧侧车缺 Section+RadiusDim 源重建。
- View：`TchRenderItems` RadiusDim 文本图元（Locked/层/字高）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchRadiusDimDecoder` | 新增 Core 解码器（legacy own=1） |
| `TchOverlayDecoder` | `TCH_RADIUSDIM` 进 `Texts` |
| `TchSupportMatrix` | 新增 `TCH_RADIUSDIM` 登记项（静态矩阵 9→10 条） |
| `tch-overlay.json` | 无 schema 变更 |

## 6. Closure（2026-12-27 实测）

- **Batch 8 交付**：`TchRadiusDimDecoder`（legacy own=1、默认文本重建、点位/字高/旋转公式、flags&4/&2）；RadiusDim 入 overlay/矩阵/渲染文本。
- **标本实测**：arch-s3 **85/85** 解出，空文本 0；overlay 85 条，模型空间 20、块内 65；文本 `R9000` 20/`R10200` 1/`R13000` 32/`R16500` 32；样本表断言全绿。
- **门禁**（worktree `feat/tch-drawingname`）：`dotnet test CadAgent.sln` **4750 通过 / 0 失败 / 47 跳过**（Core 899、Data 1720、View 849、Cli 615 等 11 个项目全绿）；临时探针已删。
- **未决/后续**：真正解析 dimstyle 句柄参数（文本样式/实际字高与精度）、own=2 新路、半径尺寸几何线；其余文本类（`TCH_DRAWINGINDEX` 79、`TCH_INDEXPOINTER` 74、`TCH_AXIS_LABEL` 22、`TCH_COORD` 15）与几何类留后续批次。非可见文本类 `TCH_ERRORMSG`（drawText=0）与 `TCH_NORTHTHUMB`（文本空）留几何/符号批次。
