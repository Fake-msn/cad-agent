# TCH 剩余类解码与点亮补齐 · Batch 5：TCH_MTEXT 设计 spec

**日期**：2026-12-26　**状态**：已实现（closure 见 §6）　**前置**：Batch 4（本地 `feat/tch-drawingname` `262e760`，TCH_ELEVATION 601/601）

## 0. 目标与范围

**目标**：按父切片流程完成第五个文本标注类 `TCH_MTEXT`（TDbMText，继承 TDbText）的「RE 规格 → 解码器/渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」闭环。

**范围内**：`TCH_MTEXT` 三容器复用 `TDbText` 基础层（V5/V6 内联、V6 文本流容器、V8/V10 加密路）+ MText own 层校验（ver<2 两个 double / ver=2 加密 double×2）；多行说明文本（`\r\n`/`\n` 原样保留，由既有 `RenderTextMetrics` 分行度量）、只读文本图元、支持矩阵点亮、5 标本 37/37 全量断言与样本表。

**范围外**：MText own 两个 double 的版面语义（实测样本外未观测用途，不参与本次渲染）；MText 专用对齐/宽度换行排版（本批按 TDbText 插入点/字高/旋转 + 原串换行渲染）；其余文本类与几何类留后续批次。

## 1. 分母（5 标本 census 实测）

| 标本 | TCH_MTEXT census | 解出 | 空文本 | overlay MTEXT | 模型空间非空（渲染口径） | 块内/纸面跳过 |
|---|---|---|---|---|---|---|
| arch-s1 | 3 | 3 | 0 | 3 | 3 | 0 |
| arch-s2 | 0 | 0 | 0 | 0 | 0 | 0 |
| arch-s3 | 33 | 33 | 0 | 33 | 0 | 33（block 32+1） |
| elec-tdbe-01 | 1 | 1 | 0 | 1 | 1 | 0 |
| elec-tdbe-02 | 0 | 0 | 0 | 0 | 0 | 0 |
| 合计 | **37** | **37（100%）** | 0 | 37 | 4 | 33（全为块内） |

## 2. RE 规格

逆向目标同 Batch 1–4：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与基础层

`TDbMText::dwgInFields`（V10 `0x1c39e6e0`）先调用 `TDbText::dwgInFields`（Batch 1 已解：V5/V6 内联 / V6 文本流 / V8/V10 加密路，见父 spec §2.1 与 `TchTextDecoder`），因此文本串、插入点、纸面字高、旋转、版本/字段表全部与 `TCH_TEXT` 同构。本批将 `TchTextDecoder` 拆出 internal `DecodeWithState`（返回几何 + 主流/文本流游标 + 代际/layout），公共 `Decode` 行为逐字不变（882/882 与全部 Text 单测回归）。

### 2.2 TDbMText own 层字段

```
own = readUChar                          (V10 闸 <3；实测 legacy=0/1，新路=2)
own < 2 (legacy)：
    readDouble ×2                        (+0x1a0 / +0x1a8；主数据流)
own == 2 (新路，实测 V8)：
    own ver18 = readUChar                (0x11=V8 / 0x12=V10)
    TDReadItem(double) ×2                (文本流加密串；密钥取 layout + 本 own ver18)
own > 2：未观测 → fail-closed null
```
实测：arch-s3/elec-01（V5/V6）走 legacy own<2；arch-s1（V8）走 own=2；全量 37/37 通过校验。own 两个 double 语义未定，不参与渲染。

### 2.3 渲染语义（实测确定）

- **文本**：继承 TDbText 文本串原样保留换行（样本含 `\n` 或 `\r\n`，既有 `RenderTextMetrics` 按 `\n` 分行并忽略 `\r`）。
- **锚点/字高/旋转**：继承 TDbText 插入点 `(X,Y)`（V8 按 `(Y,Z,X)` 解）、纸面字高 × d8、旋转原值；样本均落在各标本原生 bbox 内。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 文本 | X | Y | 字高 | 旋转(rad) | 层 | 空间 |
|---|---|---|---|---|---|---|---|---|
| arch-s1 | 2D3 | 602 字 / 15 行，`注：1.墙厚未注明者为200或100厚.…` | 116427.88 | 254437.99 | 252.0 | 0 | A-Text | 模型 |
| arch-s3 | 455D | 648 字 / 16 行，`注：1.墙厚未注明者为200或100厚.…` | -92555.50 | 30504.27 | 840.0 | 0 | A-Text | block:A-XSM |
| arch-s3 | 64FF | 24.509(光伏完成面) | 14594.83 | 36467.24 | 700.0 | 0 | PUB_TEXT | block:A$C6D8E7A41 |
| arch-s3 | 6503 | 24.300(光伏完成面) | 8861.41 | 27328.42 | 700.0 | 0 | PUB_TEXT | block:A$C6D8E7A41 |
| elec-01 | 1020B34 | 629 字 / 17 行（CRLF），`说明：\r\n1.视频安防监控系统…` | -309410.43 | 242797.95 | 646.66 | 0 | _ACM-E-CCTV-AANO | 模型 |

空间分布：arch-s1 模型 3；arch-s3 块内 33（`A-XSM` 1、`A$C6D8E7A41` 32，渲染跳过）；elec-01 模型 1。

## 3. 实现设计

- **Core**：`TchTextDecoder` 增 internal `DecodeWithState`（返回 `TchTextDecodeState`，公共 `Decode` 委托）；新增 `TchMTextDecoder.Decode`（复用基础层 + 校验 MText own 字段；结构不符/截断/未知版本/非法 own18 → null）；`TchSupportMatrix` 增 `TCH_MTEXT` 登记项（共 7 条）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_MTEXT` 分支（进 `TchOverlay.Texts`，`DxfClass="TCH_MTEXT"`）；会话矩阵/侧车/working 重建（既有泛化逻辑）自动覆盖。
- **View**：复用 `TchRenderItems` `Texts` 渲染通道（多行沿用 Batch 2 `RenderTextMetrics`）；块内 MTEXT 跳过渲染。

## 4. 验收与测试

- Core `TchMTextDecoderTests`：legacy own 0/1 解析（多行文本/坐标/字高/旋转）、own 2 legacy 无流 fail-closed、own 3 fail-closed、own 字段截断、V8/V10 加密路 own=2、非法 own18、流截断等 8 例；`TchTextDecoderTests` 全量回归。
- Data `TchMTextSpecimenTests`：3 有样标本 37/37 + 空文本 0 + overlay 数 + 模型空间/块内分布 + 样本表（长文本前缀/长度/行数 + 短文本精确值）。
- Data overlay/store/session/rebuild：合成 MTextV5 解码、侧车新增 MTEXT 往返、会话矩阵 MTEXT 独占点亮、elec-01 旧侧车缺 MTEXT 源重建。
- View：`TchRenderItems` MTEXT 多行文本图元（Locked/`tch:1020B34:t`/层/字高）；`SupportMatrixNotesTests` 未点亮纯标注用例改用仍为未点亮的 `TCH_ARROW`；elec-01 e2e 更新为 census 205 = 156 已支持 + 49 未解析（几何 49，纯标注 0），2 冒号文本图元 81（TEXT 19 + ML 28 + DN 33 + MTEXT 1），二次打开一致。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchTextDecoder` | 新增 internal `DecodeWithState`（公共 `Decode` 委托，行为不变） |
| `TchOverlayDecoder` | `TCH_MTEXT` 进 `Texts`（`DxfClass="TCH_MTEXT"`） |
| `TchSupportMatrix` | 新增 `TCH_MTEXT` 登记项（静态矩阵 6→7 条） |
| `tch-overlay.json` | 无 schema 变更 |
| 哨兵/降级 | 结构不符/截断/非有限/版本/own18 非法 → null；旧侧车缺 MTEXT 自动源重建 |

## 6. Closure（2026-12-26 实测）

- **Batch 5 交付**：`TchMTextDecoder`（TDbText 基础层复用 + MText own 校验）；MTEXT 入 overlay/矩阵/渲染文本；`TchTextDecoder.DecodeWithState` 抽取。
- **标本实测**：3 有样标本 **37/37** 解出（arch-s1 3、arch-s3 33、elec-01 1；arch-s2/elec-02 为 0），空文本 0；模型空间可渲染 4（arch-s1 3 + elec-01 1）、块内 33；样本表断言全绿。
- **点亮后 elec-tdbe-01 口径**：census 205 = **156 已支持**（TCH_TEXT 48 + TCH_WALL 40 + TCH_DRAWINGNAME 33 + TCH_MULTILEADER 28 + TCH_DIMENSION2 6 + TCH_MTEXT 1）+ **49 未解析**（几何 49，纯标注 0）；2 冒号文本图元 81（TEXT 19 + ML 28 + DN 33 + MTEXT 1）。
- **门禁**（worktree `feat/tch-drawingname`）：`dotnet test CadAgent.sln` **4685 通过 / 0 失败 / 47 跳过**（Core 852、Data 1705、View 846、Cli 615 等 11 个项目全绿）；临时探针已删。
- **未决/后续**：MText own 两 double 语义与专用排版；其余文本类（`TCH_ARROW`、`TCH_DRAWINGINDEX`、`TCH_INDEXPOINTER`、`TCH_AXIS_LABEL`、`TCH_SYMB_SECTION`、`TCH_COORD`、`TCH_RADIUSDIM`、`TCH_ERRORMSG`、`TCH_NORTHTHUMB`）与几何类留后续批次。
