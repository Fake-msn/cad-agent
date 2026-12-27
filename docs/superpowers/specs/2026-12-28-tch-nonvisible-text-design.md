# TCH 剩余类解码与点亮补齐 · Batch 13：非可见文本类 TCH_ERRORMSG + TCH_NORTHTHUMB 设计 spec

**日期**：2026-12-28　**状态**：已实现（closure 见 §6）　**前置**：Batch 1–12（Batch 12 提交 `3128cd8`，分支 `feat/tch-drawingindex`）

## 0. 目标与范围

**目标**：完成 census 中最后两个文本/标注类 `TCH_ERRORMSG`（TDbPromptMark）与 `TCH_NORTHTHUMB`（TDbSymbNorthThumb）的解码、overlay/矩阵点亮与标本断言。两类均为 `TDbCurveEntity` 直接派生（非 TDbSymbWithText）。

**范围内**：
- `TCH_ERRORMSG`：legacy V5 内联 / V6 文本流、own=2/3 结构化解码（提示文本 + 位置 + 参数字段），overlay 文本记录、矩阵点亮、2 标本断言；
- `TCH_NORTHTHUMB`：legacy own=1/2 + V8/V10 新路 own=3 结构化解码（北向锚点/角度/参数字段；标本文本串空），overlay 空文本元数据记录点亮矩阵、2 标本断言。

**范围外**：`TCH_ERRORMSG` 新路（own≥4 / outer ver≥7，无标本 fail-closed）与消息框样式/几何；`TCH_NORTHTHUMB` 北向箭头图形；几何类（`TCH_OPENING`/`TCH_COLUMN`/…）留后续。

## 1. 分母（5 标本实测）

| 标本 | TCH_ERRORMSG | TCH_NORTHTHUMB | 备注 |
|---|---|---|---|
| arch-s1 | 0 | **1**（V8 流 ver=10/own=3） | 北向符号文本空 |
| arch-s2 | 0 | 0 | |
| arch-s3 | **1**（V5 legacy ver=5/own=3，块内） | **1**（V5 legacy ver=5/own=1） | 错误文本 `重合的墙体` |
| elec-tdbe-01 | 0 | 0 | |
| elec-tdbe-02 | **1**（V6 文本流 ver=6/own=3，块内） | 0 | 错误文本 `重合的墙体` |
| 合计 | **2/2** | **2/2** | overlay 记录各 2 条 |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 TCH_ERRORMSG（TDbPromptMark，V10 `0x1c304380`）

- 继承 `TDbCurveEntity`：公共层同 `TCH_TEXT`（outer ver、d8/d10/tbf、TEntityFields、XDataMap；V6 容器字符串走文本流）。
- own 层（`readUChar own`，V10 闸 `own > 4 → 0x12d`；本批支持 legacy own 2..3）：

```
legacy（own 2..3；两标本均 own=3）：
    int       v158 (+0x158；BitLong)
    uchar     v15c (+0x15c)
    string    Text (+0x150；legacy V5 内联 / V6 文本流 UTF-16，去尾部 NUL)
    Point2d   p168 (+0x168；主数据流 2 × raw double；文本位置)
    double    d180 (+0x180；实测 40)
    double    d188 (+0x188；实测 40)
    double    d190 (+0x190；实测 0)
    if own > 2：ushort u198 (+0x198；BitShort；arch-s3 14694 / elec-02 6592)
own ≥4（新路 ver18 + TDReadItem）：无标本 fail-closed
```

### 2.2 TCH_NORTHTHUMB（TDbSymbNorthThumb，V10 `0x1c379d50`）

- 继承 `TDbCurveEntity`：公共层同上（V8 流为 TEntityBase 标准布局）。
- own 层（`readUChar own`，V10 闸 `own > 3 → 0x12d`）：

```
legacy（own <3；arch-s3 实测 own=1）：
    Point2d p150 (+0x150；主数据流 2 × raw double；北向符号锚点)
    double  d168 (+0x168；实测 12)
    double  d170 (+0x170；实测 1.551922945)
    if own <2：默认 v180=5.0、u188=7、Text=""（不读 p198）
    else (own=2)：HardPointerId +0x178；double v180；ushort u188；string Text (+0x190)；Point2d p198 (+0x198)
own == 3（V8/V10 新路；arch-s1 实测）：
    ver18 = readUChar (0x11=V8 / 0x12=V10)
    TDReadItem(Point2d)  → p150（主数据流 2 × raw double）
    TDReadItem(double)   → d168
    TDReadItem(double)   → d170
    TDReadHardPointerId  → +0x178（句柄流）
    TDReadItem(double)   → v180
    TDReadItem(ushort)   → u188
    readString           → Text (+0x190；UTF-16，实测空)
    TDReadItem(Point2d)  → p198（主数据流 2 × raw double，实测 (0,0)）
```

### 2.3 渲染语义与披露

- **TCH_ERRORMSG**：输出 1 条 `TchTextRecord`（句柄原句柄，`DxfClass="TCH_ERRORMSG"`，文本 = `Text`，位置 = `p168`，旋转 = `归一化(layoutRotation)`，字高 = 默认纸面 `3.5 × ScaleOf(d8)`：arch-s3 `3.5×150=525`、elec-02 `3.5×250=875`）。两标本均在块内（Space 非空）。
- **TCH_NORTHTHUMB**：两标本文本串均为空（北向符号无可见文字）；为满足矩阵「overlay 有实际产物才点亮」的口径，输出 **1 条空文本元数据记录**（位置 = `p150`、字高 = `3.5×d8`、旋转 = `归一化(layoutRotation)`、`Text=""`）。渲染层既有「空文本跳过」规则天然不绘制该记录；侧车 `texts` 正常往返；几何图形（北向箭头）不在本批。
- **简化披露**：ERRORMSG 的 `v158/v15c/d180/d188/d190/u198` 已解码保留在模型中，样式/框几何不渲染；字高取同族默认纸面 3.5mm（类无纸面字高字段）；NORTHTHUMB 的 `d168/d170/v180/u188` 保留，角度图形不渲染。
- **样本表**：

| 标本 | 类 | handle | 文本 | X | Y | 字高 | 旋转 | Space |
|---|---|---|---|---|---|---|---|---|
| arch-s3 | TCH_ERRORMSG | 5D3D | 重合的墙体 | 15799.69 | 41199.69 | 525 | 0 | block 非空 |
| elec-02 | TCH_ERRORMSG | 42B0F | 重合的墙体 | 28749.91 | -52511.98 | 875 | 0 | block 非空 |
| arch-s1 | TCH_NORTHTHUMB | 5895 | "" | 100828.75 | 118414.58 | 350 | 0 | 模型 |
| arch-s3 | TCH_NORTHTHUMB | 675E | "" | 58773.51 | -24332.62 | 700 | 0 | 模型 |

## 3. 实现设计

- **Core**：新增 `TchPromptMarkDecoder`（legacy own 2..3；outer ver≥7 / own 越界 fail-closed）与 `TchNorthThumbDecoder`（legacy own 1..2 + V8/V10 own=3）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_ERRORMSG` 与 `TCH_NORTHTHUMB` 分支（各 1 条文本记录；NORTHTHUMB 空文本独占点亮）；`TchSupportMatrix` 增两项登记（静态矩阵 14→16 条）；`TchSessionSupportMatrix` 自然覆盖（Texts 类）。
- **View**：复用 `TchRenderItems` 文本通道（ERRORMSG 渲染；NORTHTHUMB 空文本被既有规则跳过）。
- **侧车**：复用 `texts` 数组（空文本记录可序列化往返），无 schema 变更；`SupportMatrixNotesTests` 未点亮标注夹具改用 `EmptySupportMatrix` / 仅支持 WALL 的测试桩，因 TchClassNature 纯标注白名单全部类均已点亮。

## 4. 验收与测试

- Core：`TchPromptMarkDecoderTests` 8 例（legacy own3/own2、V6 流 NUL、字段表未知、全前缀截断、own/非有限、ver≥7 fail-closed）；`TchNorthThumbDecoderTests` 9 例（legacy own1 默认/own2 尾字段、V8 流、V10 流 Text/旋转、流错误路径/截断、legacy 非有限/字段表、ver7/8）。
- Data：`TchPromptMarkSpecimenTests`（arch-s3 1/1、elec-02 1/1、零分母 3）；`TchNorthThumbSpecimenTests`（arch-s1 1/1、arch-s3 1/1、零分母 3）；overlay 合成 `PromptMarkV5`/`NorthThumbV5`；侧车 21 文本往返（含空文本记录）；会话矩阵含两类；arch-s3 缺失两类源重建。
- View：ERRORMSG 文本图元渲染、NORTHTHUMB 空文本跳过；`SupportMatrixNotesTests` 改用测试桩保持标注未点亮警示路径；LightUp elec-01 不受影响（两类均 0 实例）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchPromptMarkDecoder` / `TchNorthThumbDecoder` | 新增 Core 解码器（ERRORMSG legacy own 2..3；NorthThumb legacy own1..2 + 流 own=3） |
| `TchOverlayDecoder` | `TCH_ERRORMSG` / `TCH_NORTHTHUMB` 进 `Texts`（各 1 条；NORTHTHUMB 空文本） |
| `TchSupportMatrix` | 新增两项登记（静态矩阵 14→16 条，全部 15 个纯标注白名单类完成点亮） |
| `tch-overlay.json` | 无 schema 变更（空文本记录合法且可往返） |
| 侧车旧数据 | 缺类自动源重建（泛化条件） |

## 6. Closure（2026-12-28 实测）

- **Batch 13 交付**：`TchPromptMarkDecoder`、`TchNorthThumbDecoder`；两类入 overlay/矩阵；旧侧车缺类源重建；`SupportMatrixNotesTests` 告警路径改用矩阵桩。
- **标本实测**：`TCH_ERRORMSG` 2/2（arch-s3 + elec-02，文本 `重合的墙体`，均块内）、`TCH_NORTHTHUMB` 2/2（arch-s1 V8 + arch-s3 legacy，空文本元数据记录）；样本表断言全绿。
- **门禁**：`dotnet test CadAgent.sln -v minimal` 全绿——**4966 通过 / 0 失败 / 47 跳过**（总计 5013；Core 1005、Data 1762、View 917、Cli 615 等 11 项目全过；含 PR #72 ISTQB 审查补强 +13 用例）。
- **PR #72 审查补强**：`TCHOverlayDecoder` 的 NORTHTHUMB 记录字高改用 `nt.PaperHeight * nt.ScaleFactor`（去除重复常量）；会话矩阵两类点亮测试拆分为各自独占用例。
- **未决/后续**：`TCH_ERRORMSG` 新路、两类符号几何、其余几何类；至此 census 15 个纯标注/文本类全部点亮。
