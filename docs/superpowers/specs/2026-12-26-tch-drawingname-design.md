# TCH 剩余类解码与点亮补齐 · Batch 3：TCH_DRAWINGNAME 设计 spec

**日期**：2026-12-26　**状态**：已实现（closure 见 §6）　**前置**：Batch 2（PR #69 已 squash 合入 main `970221b`）

## 0. 目标与范围

**目标**：按父切片流程完成第三个文本标注类 `TCH_DRAWINGNAME`（TDbDrawingName）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」闭环。

**范围内**：`TCH_DRAWINGNAME` 三容器解码（V5/V6 内联、V6 文本流容器、V8/V10 加密路）、overlay/侧车复用 `TchOverlay.Texts`、只读文本图元（图名 + 字高 + 旋转）、支持矩阵点亮、5 标本 81/81 全量断言与样本表。

**范围外**：比例串（s2，如 `1:100`，独立字高 ds[2]）的次行渲染；版本 legacy `version<2` 的派生底中心点（未观测，fail-closed）；其余文本类（`TCH_MTEXT`、`TCH_ELEVATION`、`TCH_ARROW` 等）与几何类留后续批次。

## 1. 分母（5 标本 census 实测）

| 标本 | TCH_DRAWINGNAME census | 解出 | 空文本 | overlay DN | 模型空间非空（渲染口径） | 空间分布 |
|---|---|---|---|---|---|---|
| arch-s1 | 32 | 32 | 0 | 32 | 32 | 全部模型空间 |
| arch-s2 | 1 | 1 | 0 | 1 | 1 | 模型空间 |
| arch-s3 | 14 | 14 | 0 | 14 | 14 | 全部模型空间 |
| elec-tdbe-01 | 33 | 33 | 0 | 33 | 33 | 全部模型空间 |
| elec-tdbe-02 | 1 | 1 | 0 | 1 | 0 | `block:A$C08235AA1`（块内跳过渲染） |
| 合计 | **81** | **81（100%）** | 0 | 81 | 80 | 模型 80 / 块内 1 |

## 2. RE 规格

### 2.1 函数与 own 层字段

`TDbDrawingName::dwgInFields`（V5 `0x1c233360` / V10 `0x1c2a1130`）→ `TDbCurveEntity::dwgInFields`（`AcDbEntity` + `TEntityBase`）。`TDbDrawingName::GetRotation`（V10 `0x1c0814a0`）返回 `this+0x178`（own 5 doubles 首项 ds[0]）。

**own 层**：`readShort version`（V10 闸 `g_nVersion < version` 拒绝）
```
version > 3（V10/V8 新路，实测 4）：
    own ver18 = readUChar             (0x11=V8 / 0x12=V10)
    TDReadItem Point3d                (+0x150 首点；样本为 0；主数据流 3 BitDouble，流内序 (Y,Z,X))
    readString → s1                   (+0x168 图名；文本流)
    readString → s2                   (+0x170 比例串；如 "1:100" / "" )
    TDReadItem double ×5 → ds[0..4]   (+0x178..+0x198；文本流加密串)
    TDReadHardPointerId ×2            (+0x1a0/+0x1a8；句柄流)
    TDReadItem bool/ushort/ushort     (+0x1b0/+0x1b2/+0x1b4；文本流加密串)
    TDReadItem Point3d                (+0x1c0 中心点；主数据流 3 BitDouble，流内序 (Y,Z,X))
    endRead
version <= 3（legacy，实测 3）：
    readPoint3d                       (+0x150 首点；主数据流 3 BitDouble，(X,Y,Z))
    readString s1 / readString s2     (V5/V6 内联主流 GBK；V6 文本流容器为 UTF-16 流)
    readDouble ×5 → ds[0..4]          (主数据流)
    HardPointerId ×2                  (句柄流)
    bool                              (1 bit)
    ushort ×2                         (BitShort；样本均 1,7)
    version >= 2：readPoint3d          (+0x1c0 中心点；主数据流 3 BitDouble，(X,Y,Z))
    （version < 2 走派生底中心点，5 标本未观测 → 实现 fail-closed null）
```
- **公共层**：与 Batch 1/2 相同（`TEntityBase` + `TEntityFields` 动态字段表 + `XDataMap`）。`TEntityFields`/`XDataMap` 解析已抽为 `TchPayloadCodec.ReadEntityFields/SkipXDataMap` 共用；实测 DRAWINGNAME 字段表 count=0（V8 样本），未知字段类型 fail-closed。
- **锚点**：使用中心点 `+0x1c0`（+0x150 首点在样本 s2/s3/elec-02 为 0；elec-01 首点为 (557117.80,43569.37) 而中心点 (10115.24,202420.34) 落在模型 bbox 内）。V8 新路中心点按 (Y,Z,X) 解 → `X=第三值、Y=第一值`；V5/V6 legacy 标准 (X,Y,Z)。
- **字高**：`ds[1]`（纸面 mm，实测 7.0 或 35.0）× `d8`（标注比例 50/100/200/500；有效域 (0,1e6) 否则 1.0）。实测 350 / 700 / 1400 / 3500。
- **旋转**：`归一化(布局旋转 TEntityBase +0x10 GetLayoutRotation + ds[0])`（`TryNormalizeAngle` 到 `[0,2π)`，溢出 fail-closed）。实测 arch-s2 C88 = `5.7667 rad`（330.4°），其余 80 条为 0。
- **文本**：`s1`（图名）；`s2` 比例串本批不进渲染（独立字高/位置字段未定）。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 文本 | X | Y | 字高 | 旋转(rad) | 层 | 空间 |
|---|---|---|---|---|---|---|---|---|
| arch-s1 | DEB | DT-1 剖面图 | 22383.16 | 125498.67 | 350.0 | 0 | A-ANNO-SYMB | 模型 |
| arch-s1 | 1170 | 卫生间1-2大样图 | -46630.99 | 58639.98 | 350.0 | 0 | A-ANNO-SYMB | 模型 |
| arch-s1 | 1EF5 | 1#自助洗车棚1-D轴~1-A轴立面图 | 61839.61 | -147669.748 | 700.0 | 0 | — | 模型 |
| arch-s2 | C88 | 总平面图 | 17063132.60 | 30127671.46 | 3500.0 | 5.7667 | HT-A-Dims-Symb | 模型 |
| arch-s3 | 2F8 | 防火分区示意图 | -17711.77 | -74100.87 | 1400.0 | 0 | A-ANNO-SYMB | 模型 |
| arch-s3 | 2FC | 一层平面图 | 47300.23 | -24175.33 | 1400.0 | 0 | — | 模型 |
| elec-01 | 118F1 | 地下室A区防火分区一火灾报警及消防联动系统图 | 10115.24 | 202420.34 | 700.0 | 0 | TEL_SYMB | 模型 |
| elec-01 | 11C07 | 地下室B区防火分区一火灾报警及消防联动系统图 | 261714.91 | 237405.89 | 700.0 | 0 | — | 模型 |
| elec-02 | 58EC4 | A区地下室接地平面图 | 130661.97 | -144482.84 | 3500.0 | 0 | TEL_SYMB | block:A$C08235AA1 |

## 3. 实现设计

- **Core**：`TchDrawingNameDecoder.Decode(main, textStream) → TchTextGeom?`；`TchPayloadCodec` 增 `ReadEntityFields`/`SkipXDataMap`/`TryNormalizeAngle`（ML 解码器改为复用前两者）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_DRAWINGNAME` 分支（进 `TchOverlay.Texts`，`DxfClass="TCH_DRAWINGNAME"`）；`TchSupportMatrix` 增登记项（5 条）；会话矩阵/侧车/working 重建（泛化逻辑）自动覆盖。
- **View**：复用 `TchRenderItems` 的 `Texts` 渲染通道（`tch:{handle}:t`，Locked，层色，字高，`RotationDeg` rad→deg 映射；多行/旋转沿用 Batch 2 修复后的 `RenderTextMetrics` 与既有水平绘制策略）。

## 4. 验收与测试

- Core `TchDrawingNameDecoderTests`：legacy 合成（锚点/字高/旋转）、负角归一化与溢出 fail-closed、版本越界、全前缀截断、非有限字高、V6 文本流容器、V8 加密路（中心点 Y,Z,X + 布局旋转 5.7667）、V10(0x12) 整路、V8 字段表未知类型、V8 main/text 全前缀截断、ver7/8 不支持等 13 例。
- Data `TchDrawingNameSpecimenTests`：5 标本 81/81 + 空文本 0 + overlay 数 + 模型空间可渲染数 + 9 条样本表（含层/空间/旋转）。
- Data overlay/store/session/rebuild：合成 DN 解码、侧车往返含 DN 旋转、会话矩阵 DN 点亮、PR #69 旧侧车缺 DN 源重建。
- View：`TchRenderItems` DN 文本图元（Locked/`tch:118F1:t`/层/字高）；elec-01 e2e 更新为 census 205 = 155 已支持 + 50 未解析（几何 49 + 标注 1），2 冒号文本图元 80 条（TEXT 19 + ML 28 + DN 33），二次打开一致。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchOverlayDecoder` | `TCH_DRAWINGNAME` 进 `Texts`（`DxfClass="TCH_DRAWINGNAME"`） |
| `TchSupportMatrix` | 新增 `TCH_DRAWINGNAME` 登记项（5 条） |
| `TchPayloadCodec` | 新增 `ReadEntityFields`/`SkipXDataMap`/`TryNormalizeAngle`（ML 复用，行为不变） |
| `tch-overlay.json` | 无 schema 变更 |
| 哨兵/降级 | 结构不符/截断/非有限/版本越界 → null；旧侧车缺 DN 自动源重建 |

## 6. Closure（2026-12-26 实测）

- **Batch 3 交付**：`TchDrawingNameDecoder` 三容器（legacy version=3 / V8/V10 version=4）；DN 入 overlay/矩阵/渲染文本；`TchPayloadCodec` 共享 helpers 抽取（ML 同步复用）。
- **标本实测**：5 标本 **81/81** 解出（32/1/14/33/1），空文本 0；模型空间可渲染 80、块内 1（elec-02 58EC4 跳过渲染）；9 条样本表断言全绿。
- **点亮后 elec-tdbe-01 口径**：census 205 = **155 已支持**（TCH_TEXT 48 + TCH_WALL 40 + TCH_DRAWINGNAME 33 + TCH_MULTILEADER 28 + TCH_DIMENSION2 6）+ **50 未解析**（几何 49 + 纯标注 1 = TCH_MTEXT 1）；2 冒号文本图元 80（19+28+33）+ 25 尺寸线。
- **门禁**（worktree `feat/tch-drawingname`）：`dotnet test CadAgent.sln` **4635 通过 / 0 失败 / 47 跳过**（Core 816、Data 1693、View 844、Cli 615 等 11 个项目全绿）；临时探针已删。
- **未决/后续**：比例串 s2 渲染、version<2 派生中心点；其余文本类（`TCH_MTEXT`、`TCH_ELEVATION`、`TCH_ARROW`、`TCH_DRAWINGINDEX`、`TCH_INDEXPOINTER`、`TCH_AXIS_LABEL`、`TCH_SYMB_SECTION`、`TCH_COORD`、`TCH_RADIUSDIM`、`TCH_ERRORMSG`、`TCH_NORTHTHUMB`）与几何类留后续批次。
