# TCH 剩余类解码与点亮补齐 · Batch 7：TCH_SYMB_SECTION 设计 spec

**日期**：2026-12-27　**状态**：已实现（closure 见 §6）　**前置**：Batch 6（本地 `feat/tch-drawingname` `568f1d2`，TCH_ARROW 477/477）

## 0. 目标与范围

**目标**：完成剖切符号类 `TCH_SYMB_SECTION`（TDbSymbSection，继承 TDbSymbWithText）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」闭环。

**范围内**：`TCH_SYMB_SECTION` legacy own 1/2 与 V8/V10 新路 own=3 解码；text1 文本与双端位置（+0x220/+0x238）；V8 局部偏移 + 默认点位公式（字高 + 6×比例）还原；overlay/矩阵/渲染文本。

**范围外**：剖切符号折线几何渲染；索引 text2（`+0x280`/`+0x290`/索引位置 +0x250/+0x268/索引旋向与对齐）与角标文本（样本均为空，未点亮）；V8 尾向角精确取值的进一步验证（当前取 +0x2a8 字段）；标高点/视图方向等其它图形元素。

## 1. 分母（5 标本 census 实测）

| 标本 | TCH_SYMB_SECTION census | 解出 | 空文本 | overlay 记录 | 模型空间非空（渲染口径） | 块内 |
|---|---|---|---|---|---|---|
| arch-s1 | 3 | 3 | 0 | 6（3×2 端） | 6 | 0 |
| arch-s2 | 0 | 0 | 0 | 0 | 0 | 0 |
| arch-s3 | 1 | 1 | 0 | 2（1×2 端） | 2 | 0 |
| elec-tdbe-01 | 0 | 0 | 0 | 0 | 0 | 0 |
| elec-tdbe-02 | 0 | 0 | 0 | 0 | 0 | 0 |
| 合计 | **4** | **4（100%）** | 0 | 8 | 8 | 0 |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 own 层字段

`TDbSymbSection::dwgInFields`（V10 `0x1c37a0e0`）→ `TDbSymbWithText::dwgInFields`（`TchSymbWithTextCodec` 复用）→ `TDbCurveEntity::dwgInFields`（`TEntityBase`）。

```
readUChar own                           (闸 <4；实测 legacy=1、V8=3)
own < 3 (legacy)：
    flag = readUChar                     (+0x178；实测 1)
    d210 = readDouble                    (+0x210；头端方向角)
    pcnt = readUChar                     (顶点数；实测 2)
    pcnt × readPoint2d                   (+0x180 折线；主数据流 raw Point2d)
    text1 = readString                   (+0x218；实测 "1"/"2")
    loc1 = readPoint2d                   (+0x220)
    loc2 = readPoint2d                   (+0x238)
    if own >= 2：
        text2 = readString               (+0x280)
        idx1/idx2 = readPoint2d          (+0x250/+0x268)
        d290 = readDouble、ushort +0x2a0、HardPointerId +0x288、d298 = readDouble、d2a8 = readDouble
own == 3 (V8/V10 新路，实测)：
    own18 = readUChar                    (0x11=V8 / 0x12=V10)
    TDReadItem(uchar)  → flag
    TDReadItem(double) → d210
    TDReadItem(uchar)  → pcnt
    pcnt × TDReadItem(Point2d) → 折线（主数据流 raw×2）
    readString → text1                   (文本流 UTF-16)
    TDReadItem(Point2d) ×2 → loc1/loc2   (主数据流 raw×2；实测为近 0 局部偏移)
    readString → text2                   (标本空)
    TDReadItem(Point2d) ×2 → idx1/idx2
    TDReadItem(double/ushort/double/double) → d290/+0x2a0/d298/d2a8(尾向角)
    TDReadItem(uchar) → lcnt；lcnt × TDReadItem(Point2d) → +0x2b8 列表
    TDReadItem(ushort/double/double/uchar/double) → +0x2f8/+0x300/+0x308/+0x310/+0x318
```

### 2.2 点位与渲染语义（定案）

- **绘制两处**：`TDbSymbSection::ExplodeOrDraw2d` 在 text1 块中依次调用 `GetTextLocation(...,0)` 与 `GetTextLocation(...,1)` 并各绘制一次 → 同一 text1 在剖切符号两端各一条文本记录（句柄原样与 `#2` 后缀）。
- **legacy**：直接使用存储的 `loc1`（+0x220）与 `loc2`（+0x238）绝对坐标。
- **V8/V10**：新路存储为近 0 的本地偏移；`GetWcsTextPt`/`GetEcsOriginPt` 以 `GetDefaultTextLocation` 为原点：
  - 默认极距 = 字高 + `flag!=0 ? 6×比例 : 0`（由 legacy 样本 `1425 = 3.5×150 + 6×150` 与 V8 `550 = 5×50 + 6×50` 实证）；
  - `loc1 = poly[0] + polar(d210, dist) + 存储偏移`；`loc2 = poly[^1] + polar(d2a8, dist) + 存储偏移`。
- **字高**：`paperHeight × d8`（V8 5×50=250；legacy 3.5×150=525）。
- **旋转**：`归一化(布局旋转 d10 + 文本旋转 +0x160)`；样本均为 0。
- **文本**：text1 原样（"1"/"2"）；样本 text2 与索引均空，本批不渲染（范围外）。

### 2.3 样本表（标本来样断言基准）

| 标本 | handle | 文本 | X1 | Y1 | X2 | Y2 | 字高 | 旋转 | 层 | 空间 |
|---|---|---|---|---|---|---|---|---|---|---|
| arch-s1 | 2085 | 2 | -145411.81 | 213302.92 | -132533.91 | 213302.92 | 250.0 | 0 | DIM_SYMB | 模型 |
| arch-s1 | 254B | 1 | 78768.14 | 97211.31 | 78767.29 | 121324.16 | 250.0 | 0 | DIM_SYMB | 模型 |
| arch-s1 | 34C9 | 1 | 15025.13 | 426102.90 | 15025.13 | 445422.33 | 250.0 | 0 | DIM_SYMB | 模型 |
| arch-s3 | 4D24 | 1 | -5762.09 | 33524.69 | 92158.16 | 33517.22 | 525.0 | 0 | DIM_SYMB | 模型 |

## 3. 实现设计

- **Core**：新增 `TchSectionDecoder.Decode(main, textStream) → TchSectionGeom?`（`Text/X1/Y1/X2/Y2/Height/RotationRad`）；legacy own 1/2、V8/V10 own=3；fail-closed。
- **Data**：`TchOverlayDecoder` 新增 `TCH_SYMB_SECTION` 分支（每条两记录，第二记录句柄 `#2`）；`TchSupportMatrix` 增第 9 条登记项。
- **View**：复用 `TchRenderItems` 文本通道（`tch:{handle}:t` / `tch:{handle}#2:t`）。

## 4. 验收与测试

- Core `TchSectionDecoderTests`（10 例）：legacy own1/own2、own 0/3/7 越界、全前缀截断、非有限/非法几何、V8 零偏移默认双端点位、V8 局部偏移叠加与布局旋转、流错误路径（缺流/own/own18/ver18/截断）。
- Data `TchSectionSpecimenTests`：2 有样标本 4/4 实例 + 8 条双端记录 + 4 组样本值。
- Data overlay/store/session/rebuild：合成 SectionV5 双记录、侧车 Section 往返、会话矩阵 Section 独占点亮、arch-s3 旧侧车缺 Section 源重建。
- View：`TchRenderItems` Section 双端文本图元（Locked/DIM_SYMB/`tch:2085:t` 与 `tch:2085#2:t`）；elec-01 e2e 不变（无 Section）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchSectionDecoder` | 新增 Core 解码器与 `TchSectionGeom` |
| `TchOverlayDecoder` | `TCH_SYMB_SECTION` 进 `Texts`（每条 2 记录，第二条 `#2`） |
| `TchSupportMatrix` | 新增 `TCH_SYMB_SECTION` 登记项（静态矩阵 8→9 条） |
| `tch-overlay.json` | 无 schema 变更 |

## 6. Closure（2026-12-27 实测）

- **Batch 7 交付**：`TchSectionDecoder`（legacy/V8 新路、双端位置、V8 默认点位公式）；Section 入 overlay/矩阵/渲染文本。
- **标本实测**：2 有样标本 **4/4** 解出（arch-s1 3、arch-s3 1），空文本 0；双端记录 8 条全部模型空间；样本表断言全绿。
- **门禁**（worktree `feat/tch-drawingname`）：`dotnet test CadAgent.sln` **4733 通过 / 0 失败 / 47 跳过**（Core 886、Data 1717、View 848、Cli 615 等 11 个项目全绿）；临时探针已删。
- **未决/后续**：索引 text2/角标文本、剖切几何线、V8 尾向角精确语义；其余文本类（`TCH_RADIUSDIM` 85、`TCH_DRAWINGINDEX` 79、`TCH_INDEXPOINTER` 74、`TCH_AXIS_LABEL` 22、`TCH_COORD` 15、`TCH_ERRORMSG` 2、`TCH_NORTHTHUMB` 2）与几何类留后续批次。注：`TCH_ERRORMSG`（TDbPromptMark）两标本 drawText=0、`TCH_NORTHTHUMB` 两标本文本串为空，均非可见文本类，宜留几何/符号批次处理。
