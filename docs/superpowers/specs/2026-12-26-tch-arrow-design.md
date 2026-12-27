# TCH 剩余类解码与点亮补齐 · Batch 6：TCH_ARROW 设计 spec

**日期**：2026-12-27　**状态**：已实现（closure 见 §6）　**前置**：Batch 5（本地 `feat/tch-drawingname` `5e2c1fc`，TCH_MTEXT 37/37）

## 0. 目标与范围

**目标**：完成第六个文本标注类 `TCH_ARROW`（TDbSymbArrow，继承 TDbSymbWithText）的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」闭环。

**范围内**：`TCH_ARROW` 三容器解码（V5/V6 内联、V6 文本流容器可读文本流、V8/V10 加密路）、text1/text2（show2）文本、存储文本点位与 V8 零哨兵默认点位还原、`GetTextBaseDir` 旋转规则、overlay/矩阵/渲染文本、3 有样标本 477/477 全量断言与样本表。

**范围外**：箭头折线几何本身渲染（本批仍只点亮文本；polyline 仅用于方向/默认点位计算并校验）；native `ExplodeOrDraw2d` 中 `show2` 分支的精确逐像素偏移（仅按存储点位与默认公式）；`+0x160` 文本旋转（实测全部 0；native Arrow 绘制链使用 GetTextBaseDir）；CAD 文本转义 `%%%` 未展开（原样保留）。

## 1. 分母（5 标本 census 实测）

| 标本 | TCH_ARROW census | 解出 | 空文本 | text2（show2） | overlay Arrow 记录 | 模型空间非空（渲染口径） | 块内跳过 |
|---|---|---|---|---|---|---|---|
| arch-s1 | 142 | 142 | 0 | 0 | 142 | 133 | 9（block 4+4+1） |
| arch-s2 | 13 | 13 | 0 | 13 | 26（13+13#2） | 26 | 0 |
| arch-s3 | 322 | 322 | 0 | 0 | 322 | 304 | 18（block 2+16） |
| elec-tdbe-01 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| elec-tdbe-02 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| 合计 | **477** | **477（100%）** | 0 | 13 | 490 | 463 | 27（全为块内） |

## 2. RE 规格

逆向目标同 Batch 1–5：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 own 层字段

`TDbSymbArrow::dwgInFields`（V10 `0x1c3774f0`）→ `TDbSymbWithText::dwgInFields`（`TchSymbWithTextCodec` 复用）→ `TDbCurveEntity::dwgInFields`（`TEntityBase`）。

```
readUChar own                            (V10 闸 <7；实测 legacy=4 / V8/V10=6)
own < 6 (legacy)：
    arrowType = readUChar                (+0x178；实测 1/2/3)
    text1 = readString                   (+0x210)
    p1 = readPoint3d                     (+0x218；主数据流 3 BitDouble (X,Y,Z))
    ReadPoly2D(+0x180)                   (flag uchar；BitShort count；每点 raw Point2d (X,Y) + BitDouble bulge)
    if own > 1：readDouble               (+0x230；实测 3.0)
    if own > 2：readUChar                (+0x238；实测 1)
    if own >= 4：
        readDouble                       (+0x240；实测默认 -1000)
        showText2 = readBool             (+0x248；1 bit)
        text2 = readString               (+0x250)
        p2 = readPoint3d                 (+0x258；主数据流 3 BitDouble (X,Y,Z))
    own 2..5 支持；own<2 未观测 → fail-closed
own == 6 (V8/V10 新路)：
    own18 = readUChar                    (0x11=V8 / 0x12=V10)
    TDReadItem(uchar) → arrowType        (文本流加密数字串)
    readString → text1                   (文本流 UTF-16)
    TDReadItem(Point3d) → p1             (主数据流 3 BitDouble，流内序 (Y,Z,X))
    ReadPoly2D(+0x180)                   (同 legacy 主数据流格式)
    TDReadItem(double) → +0x230
    TDReadItem(uchar)  → +0x238
    TDReadItem(double) → +0x240
    TDReadItem(bool)   → showText2
    readString → text2                   (文本流 UTF-16)
    TDReadItem(Point3d) → p2             (主数据流 3 BitDouble，流内序 (Y,Z,X))
```
实测：V8 arch-s1 142 条 p1/p2 均存 `(0,0,0)` 哨兵（6 bit 三连压缩零 `10 10 10`）；legacy arch-s2/s3 p1/p2 为显式文本位置。

### 2.2 文本点位（定案）

- **legacy**：直接使用存储 `p1`（text1）与 `p2`（text2）的 `(X,Y)`；实测其与箭头几何关系符合原生默认布局（arch-s3 type2 为线段中点 ± 左法线 0.3×字高；type1 为起点沿方向外移 0.3×字高；type3 为中线法向 0.3×字高并按文字宽度沿方向偏移）。
- **V8 零哨兵 `(0,0)`**：按原生默认公式（`0.3×字高`）从箭头几何还原：
  - type1 主文本：`pts[0] - 首段方向 × 0.3h`；
  - type2 主/次文本：中点 `± 左法线 × 0.3h`；
  - type3：中点 `- 左法线 × 0.3h`（未复现文字宽度沿向偏移，见范围外）；
  - 其他 type：按 type2 公式。
- **文字高度**：`paperHeight`（TDbSymbWithText `+0x158`，实测 3.5）× `d8`（比例 50/150/300 等，有效域 (0,1e6) 否则 1.0）→ 175/525/700/1050。

### 2.3 文本旋转（GetTextBaseDir 规则）

`TDbSymbArrow::ExplodeOrDraw2d` 用 `GetTextBaseDir`（V10 `0x1c3602a0`）经 `Wcs2Layout` + 归一化作为文本旋转；`+0x160` 在全部 477 样本为 0，且 Arrow 绘制链未使用该字段。实现规则：

- `type` 1/3：首段方向（`atan2(dy, dx)`）；
- `type` 2：文本点到首段投影在段内 → 首段方向；投影为负 → 比较到两端点距离取首段方向或 `+π`；
- `type` 4：末段方向 `+π`；
- 最终 `归一化(GetTextBaseDir - 布局旋转 d10)` 到 `[0,2π)`（接近 `2π` 夹到 0）。
- **已知简化**：text2 旋转复用 text1 的 `GetTextBaseDir` 结果（arch-s2 13 条 `#2` 与 text1 同角）；两文本点分处不同侧时未分别求向。
- 实测 arch-s2（布局旋转 5.7667）：C62 `0.38%` → 6.254152787 rad（≈358.3°），C6F `3.97%` → `π/2`；arch-s3 type1 → `π/2`/`3π/2`，type3 → `π`。

### 2.4 渲染与文本

- **text1** 始终记录（`DxfClass="TCH_ARROW"`，Handle 原样）；**text2** 仅在 `showText2=true` 且非空时追加记录，句柄为 `{handle}#2`（避免渲染句柄冲突；渲染句柄 `tch:{handle}:t` / `tch:{handle}#2:t`，均两冒号）。
- 文本原样保留（含 arch-s1 type3 `1%%%`/`2%%%` 原始串；CAD `%%%` 转义未展开，范围外）。
- 样本表（标本来样断言基准）：

| 标本 | handle | 文本 | X | Y | 字高 | 旋转(rad) | 层 | 空间 |
|---|---|---|---|---|---|---|---|---|
| arch-s1 | 10B | 1%%% | 197853.84 | -141910.31 | 175.0 | 0 | DIM_SYMB | 模型 |
| arch-s1 | 262 | 1% | 103308.24 | 293221.70 | 175.0 | 3π/2 | DIM_SYMB | 模型 |
| arch-s1 | 2D0A | 下 | 66697.73 | 170851.09 | 175.0 | 3π/2 | DIM_SYMB | 模型 |
| arch-s2 | C62 | 0.38% | 17113975.03 | 30288442.33 | 1050.0 | 6.254152787 | HT-A-Anno-Mark | 模型 |
| arch-s2 | C62#2 | 185.21 | 17113648.16 | 30287903.76 | 1050.0 | 6.254152787 | HT-A-Anno-Mark | 模型 |
| arch-s2 | C6F | 3.97% | 17120321.21 | 30265375.01 | 1050.0 | π/2 | HT-A-Anno-Mark | 模型 |
| arch-s3 | F72 | 上2F | 4076.17 | 13300.18 | 525.0 | π/2 | DIM_SYMB | 模型 |
| arch-s3 | 12CD | 1:20 | 73153.18 | 112857.88 | 525.0 | π/2 | DIM_SYMB | 模型 |
| arch-s3 | 5F86 | i=2% | 14617.22 | 29004.68 | 700.0 | π | DIM_SYMB | block:A$C6D8E7A41 |

空间分布：arch-s1 模型 133 / block `H56W4J` 4 / `4RA3QH54QH54WH` 4 / `G5R3QH5H` 1；arch-s2 全部模型 26；arch-s3 模型 304 / block `7E` 2 / `A$C6D8E7A41` 16。

## 3. 实现设计

- **Core**：新增 `TchArrowDecoder.Decode(main, textStream) → TchArrowGeom?`（`TchArrowTextGeom`/`TchArrowGeom`）；含 legacy own 2..5、V8/V10 own=6、Poly 解析/校验、位置/旋转计算；结构不符/截断/非有限/未知字段类型/版本越界 → null。
- **Data**：`TchOverlayDecoder` 新增 `TCH_ARROW` 分支（text1 + 可选 text2#2 进 `TchOverlay.Texts`）；`TchSupportMatrix` 增登记项（共 8 条）；会话矩阵/侧车/working 重建自动覆盖。
- **View**：复用 `TchRenderItems` 文本通道（`tch:{handle}:t` / `tch:{handle}#2:t`，Locked，层色，字高，`RotationDeg` 映射；旋转仍沿用既有水平绘制策略）。

## 4. 验收与测试

- Core `TchArrowDecoderTests`（22 例）：legacy type2 text1/text2 位置/高度、show2 false/空 text2、type1/type3 方向、布局旋转减法与归一化、零哨兵默认公式（type2/type1）、own 版本 2/3/5 与越界、字段表合法/未知、全前缀截断、非有限/非法几何、ver7/8、V8/V10 流（YZX 点序/text2/旋转）、流零哨兵、流错误路径与截断。
- Data `TchArrowSpecimenTests`：3 有样标本 477/477 + 空文本 0 + text2 13 + overlay 记录数 + 模型/块内分布 + 9 条样本表。
- Data overlay/store/session/rebuild：合成 ArrowV5 解码（含/不含 show2）、侧车 Arrow/#2 往返、会话矩阵 Arrow 独占点亮、arch-s2 旧侧车缺 Arrow 源重建。
- View：`TchRenderItems` Arrow 主/次文本图元（Locked/层/字高/旋转映射）；`SupportMatrixNotesTests` 未点亮标注夹具改用 `TCH_DRAWINGINDEX`；elec-01 e2e 不变（无 Arrow）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchArrowDecoder` | 新增 Core 解码器与 `TchArrowGeom`/`TchArrowTextGeom` |
| `TchOverlayDecoder` | `TCH_ARROW` 进 `Texts`（text2 句柄 `#2`） |
| `TchSupportMatrix` | 新增 `TCH_ARROW` 登记项（静态矩阵 7→8 条） |
| `tch-overlay.json` | 无 schema 变更（Arrow 记录同样走 texts 数组） |
| 哨兵/降级 | 结构不符/截断/非有限/未知字段/版本越界 → null；旧侧车缺 Arrow 自动源重建 |

## 6. Closure（2026-12-27 实测）

- **Batch 6 交付**：`TchArrowDecoder`（legacy own 2..5 / V8/V10 own=6，text1+text2(show2)，存储点位/V8 零哨兵默认点位，GetTextBaseDir 旋转）；Arrow 入 overlay/矩阵/渲染文本（text2#2 句柄）。
- **标本实测**：3 有样标本 **477/477** 解出（arch-s1 142、arch-s2 13、arch-s3 322；elec-01/02 为 0），空文本 0；text2 13 条（arch-s2#2）；overlay Arrow 记录 490（477+13）；模型空间可渲染 463、块内 27；样本表断言全绿。
- **门禁**（worktree `feat/tch-drawingname`）：`dotnet test CadAgent.sln` **4716 通过 / 0 失败 / 47 跳过**（Core 875、Data 1712、View 847、Cli 615 等 11 个项目全绿）；临时探针已删。
- **未决/后续**：Arrow 折线几何渲染、show2 分支精确偏移、V8 type3 文字宽度沿向偏移、CAD `%%%` 转义；其余文本类（`TCH_RADIUSDIM` 85、`TCH_DRAWINGINDEX` 79、`TCH_INDEXPOINTER` 74、`TCH_AXIS_LABEL` 22、`TCH_COORD` 15、`TCH_SYMB_SECTION` 4、`TCH_ERRORMSG` 2、`TCH_NORTHTHUMB` 2）与几何类留后续批次。
