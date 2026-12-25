# TCH 剩余类解码与点亮补齐 · Batch 2：TCH_MULTILEADER 设计 spec

**日期**：2026-12-26　**状态**：已实现（closure 见 §6）　**前置**：Batch 1（PR #68 已 squash 合入 main `0cbdd3b`）

## 0. 目标与范围

**目标**：按父切片流程（`docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md` §0）完成第二个文本标注类 `TCH_MULTILEADER` 的「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」闭环。

**范围内**：`TCH_MULTILEADER`（TDbSymbMultiLeader + TDbSymbWithText）三容器结构化解码（V5/V6 内联、V6 文本流容器、V8/V10 加密路）、overlay/侧车复用 `TchOverlay.Texts`、渲染只读文本图元（两行文本以 `\n` 连接）、支持矩阵点亮、5 标本全量断言与样本表。

**范围外**：引线折线渲染（引线顶点已按格式解码/校验，但顶点次序语义未定，本批只渲染文本）；其余文本类（`TCH_DRAWINGNAME` 81、`TCH_MTEXT`、`TCH_ELEVATION`、`TCH_ARROW` 等）与几何类留后续批次。

## 1. 分母（5 标本 census 实测）

| 标本 | TCH_MULTILEADER census | 解出 | 空文本 | overlay Texts（ML） | 模型空间非空（渲染口径） | 块内/纸面跳过 |
|---|---|---|---|---|---|---|
| arch-s1 | 166 | 166 | 0 | 166 | 162 | 4（block） |
| arch-s2 | 17 | 17 | 0 | 17 | 17 | 0 |
| arch-s3 | 340 | 340 | 0 | 340 | 302 | 38（block） |
| elec-tdbe-01 | 28 | 28 | 0 | 28 | 28 | 0 |
| elec-tdbe-02 | 190 | 190 | 0 | 190 | 104 | 86（block） |
| 合计 | **741** | **741（100%）** | 0 | 741 | 613 | 128 |

## 2. RE 规格

逆向目标同 Batch 1：`C:\Tangent\TElecT20V5\sys22x64\tch_kernal.arx`（V5）与 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 继承链与 own 层字段

`TDbSymbMultiLeader::dwgInFields`（V10 `0x1c3794e0`）→ `TDbSymbWithText::dwgInFields`（V10 `0x1c37a9a0`）→ `TDbCurveEntity::dwgInFields`（仅 `AcDbEntity` + `TEntityBase`）。

**TDbSymbWithText own 层**（`readUChar ver_w`，V10 闸 ≤4）：
```
ver_w < 4 (legacy)：
    HardPointerId             (句柄流)
    d158 = readDouble         (+0x158；实测 3.5 = 纸面字高 mm)
    if ver_w >= 2：d160 = readDouble；HardPointerId
    if ver_w >= 3：u170 = readUShort(BitShort)；否则默认 7
ver_w >= 4 (V10/V8 新路)：
    own ver18 = readUChar     (0x11=V8 / 0x12=V10)
    TDReadItem(double)  → d158
    TDReadItem(double)  → d160
    TDReadHardPointerId
    TDReadItem(ushort)  → u170
```
实测：V5/V6 样本 `ver_w=3`；V8 样本 `ver_w=4`、`own18=0x11`。

**TDbSymbMultiLeader own 层**（`readUChar ver2`，V10 闸 <8）：
```
ver2 < 7 (legacy)：
    b178 = readUChar
    p180 = readPoint2d          (主数据流 2 × raw double = 文本锚点 XY)
    d198 = readDouble
    b1e8 = readUChar
    s1, s2 = readString ×2      (两行文本；s2 可为空)
    count = readUChar
    count × readPoint2d         (引线顶点，主数据流 2 × raw double)
    if ver2 > 1：readDouble
    if ver2 < 3：d210=-1000, b17c=3, d218=0（默认）
    else：d210=readDouble, b17c=readUChar, readDouble
    if ver2 < 4：b224=0
    else：b224=readUChar, readPoint2d → p228
    if ver2 > 4：readPoint3d ×2 → p240/p258
    if ver2 == 6：readString ×2
ver2 == 7 (V8/V10 新路，V10 仅此新值实测)：
    own ver18 = readUChar
    TDReadItem(uchar)  → b178
    readPoint2d        → p180（主数据流 raw double ×2）
    TDReadItem(double) → d198
    TDReadItem(uchar)  → b1e8
    readString → s1；readString → s2
    TDReadItem(uchar)  → count；count × readPoint2d（主数据流 raw×2）
    TDReadItem(double) → d1e0；TDReadItem(double) → d210；TDReadItem(uchar) → b17c；
    TDReadItem(double) → d218；TDReadItem(uchar) → b224；
    readPoint2d → p228；readPoint3d ×2 → p240/p258（主数据流，BitDouble）
```
实测：V5/V6 样本 `ver2=3`（arch-s2/s3）或 `5`（elec-01/elec-02）；V8 样本 `ver2=7`。所有 Point2d（p180/引线/p228）在两种路径下均为**主数据流 raw double 点对**；TDReadItem 数值串位于文本流（V8/V10 加密）或主数据流 / 文本流明文（V5/V6）。

### 2.2 公共层 TEntityBase / 动态字段表 / XDataMap

与 Batch 1 `TCH_TEXT` 同源，本类额外涉及 `TEntityFields` 动态字段表（`count>0`）：
```
TEntityFields：BitLong count；每条：readString 名称 → readShort 类型标签 → 按类型读值
```
- 5 标本 ML 实测字段表恒为 1 条：名称 `线下文字页宽`，类型 `200`（double），值 `0.0`（主数据流 BitDouble）。
- 容器差异：V5/V6 内联容器名称在主流（GBK 内联串），V6 文本流容器与 V8 加密容器名称/字符串在文本流（UTF-16）；类型标签与 double 值在主流。
- XDataMap（ver>5）：字符串在文本流（V6 容器/V8）或内联主流（V6 内联），条目值在主流；实测均为空表（BEGIN→END）。支持类型集合 3/5/8/0x4005..0x4008/0x4009，未知类型 fail-closed。
- 动态字段表未知类型 fail-closed（返回 null，不猜布局）。

### 2.3 渲染语义（实测确定）

- **文本锚点**：p180 = `(X, Y)`（主数据流 raw double ×2；两种代际一致），V5/V6 与 V8 样本均落在原生模型 bbox 内。
- **文本内容**：`s1` 与 `s2` 去尾部 NUL；两者非空时以 `\n` 连接；空行折叠（s2 空则仅 s1）。
- **字高**：`d158`（纸面 mm，实测恒 3.5）× TEntityBase `d8`（比例，实测 50/100/150/400/500，有效域 (0,1e6) 否则回落 1.0）→ 175/350/525/1400 等。
- **旋转**：最终文本角 = **布局旋转**（`TEntityBase +0x10`，即 `GetLayoutRotation`；`TDbSymbMultiLeader::GetTextPt` 用该角做 `acutPolar` 文本定位，`ExplodeOrDraw2d` 用 `SetLayoutRotation` 传给展开文本）+ **文本旋转**（`TDbSymbWithText +0x160`，`SetTextRotation` 经 `FUN_1c009a60` 归一化到 `[0,2π)`，`IsTextRotated` 以 `|+0x160| > _angSnap` 判定），归一化到 `[0,2π)`。5 标本实测非零：arch-s2 全部 17 条 `5.7667 rad`（330.4°）、arch-s3 3 条 `3π/2 rad`（270°），其余 0；样本表已补 arch-s2 旋转断言。
- **引线**：顶点列表按格式读取校验（count + raw point2d），本批不落盘/不渲染（次序语义未定：arch-s2 单点、elec-01 两点且顺序不单调）。
- **多行文本渲染（审查修正）**：Avalonia `FormattedText` 本身支持 `\n` 绘制（实测 2 行高度=2×单行、宽=最长行），但既有 `RenderItemDrawer.TryScreenBounds`、简化档横线宽度、`RenderItemIndex.TryBox/HitTest`、`DrawingCanvas.TextCullingMarginsWorld/DrawStrike` 均用单行公式（长度含 `\n`、高只算单行）→ 多行会漏命中/错剔除/错包围盒。新增共享 `RenderTextMetrics`（按 `\n` 分行：行数×字高、最长行宽、忽略 `\r`，单行无换行时与原公式一致；`\r` 统一忽略）并统一替换上述消费点；`TextCullingMarginsWorld` 抽为 `RenderTextMetrics.CullingMargins` 可单测；单测覆盖多行命中、`BoundsOf`、剔除边距、简化档逐行像素。
- **旋转展示边界（显式披露）**：`TchTextRecord.RotationRad` → `RenderItem.RotationDeg`（rad×180/π）映射已测试（5.7667→330.4°、3π/2→270°）；`RenderItemDrawer.DrawText` 沿用既有全应用「文本水平绘制（RotationDeg 暂不参与）」策略（见 `DrawingCanvas.cs` 注释），本批不改全局文字旋转绘制与旋转命中盒。
- **样本表（标本来样断言基准）**：

| 标本 | handle | 文本 | X | Y | 缩放后字高 | 旋转(rad) |
|---|---|---|---|---|---|---|
| arch-s1 | 170 | 消防救援窗 | 184576.98 | 119028.16 | 175.0 | 0 |
| arch-s1 | 173 | 消防救援窗 | 84576.98 | 119028.16 | 175.0 | 0 |
| arch-s1 | 174 | 结构斜梁 | 175134.68 | 217320.95 | 350.0 | 0 |
| arch-s2 | 24 | 无障碍停车位 | 17051916.76 | 30154605.10 | 1400.0 | 5.7667 |
| arch-s2 | 29 | 无障碍停车位 | 17099741.86 | 30127305.57 | 1400.0 | 5.7667 |
| arch-s3 | 11AA | 消防取水口 | 26274.78 | -310962.17 | 350.0 | 0 |
| arch-s3 | 12CE | 平坡出入口 | 35901.83 | -3436.93 | 350.0 | 0 |
| elec-01 | 11931 | DC24V电源线，ZNRV-2X2.5-JDG20-WC.CC 余同⏎火灾报警总线，ZNRVS-2X1.5-JDG20-WC.CC 余同 | 1287.76 | 220971.92 | 350.0 | 0 |
| elec-01 | 11C47 | 同上两行 | 252887.43 | 255957.47 | 350.0 | 0 |
| elec-02 | 59254 | 接地线：热镀锌扁钢25X4,H=0.3m⏎沿墙明敷，余同 | -160480.12 | 142553.20 | 525.0 | 0 |
| elec-02 | 59270 | LEB   H=0.3m与主筋采用⏎-40x5热镀锌扁钢焊接连通详15D502 | -163900.00 | 139949.54 | 525.0 | 0 |

## 3. 实现设计

- **Core**：`TchPayloadCodec`（从 `TchTextDecoder` 提取的位读公共原语：BitDouble 严格读、UTF-16/内联串、比例、layout、raw Point2d、Point3d）；新增 `TchMultiLeaderDecoder`（`Decode(main, textStream) → TchTextGeom?`，失败返回 null）。
- **Data**：`TchOverlayDecoder` 新增 `TCH_MULTILEADER` 分支（复用 `TchOverlay.Texts`，记录 `DxfClass="TCH_MULTILEADER"`）；`TchSupportMatrix` 增 `TCH_MULTILEADER` 登记项（Decoder=`TchMultiLeaderDecoder`，Evidence=741/741）；`TchSessionSupportMatrix` 自然覆盖（同 Texts）；`DrawingSession` working 分支重建条件泛化为「census 中任一静态已点亮类在 persisted overlay 无产物 → 源重建」（兼容 PR #67/#68 旧侧车缺 ML 记录）。
- **旋转/多行修正波（用户审查）**：ML 旋转角改从 `TEntityBase +0x10`（布局旋转）+ `TDbSymbWithText +0x160`（文本旋转）解码并归一化；多行字盒度量抽 `RenderTextMetrics` 统一修复渲染/索引/剔除/删除线；新增对应单测（Core 12 例含旋转、View `RenderTextMetricsTests` 3 例 + 标本旋转分布断言）。
- **View**：`TchRenderItems` 既有 Texts 文本分支渲染（`tch:{handle}:t`，Locked=true，层色，`\n` 保留两行 + 旋转角来自 `TchTextGeom.RotationRad`）；新增 `RenderTextMetrics` 修复 `RenderItemDrawer`/`RenderItemIndex`/`DrawingCanvas` 的多行字盒度量（见 §2.3）。引线本批不渲染。
- **侧车**：复用 `texts` 数组，无 schema 变更；旧侧车缺 ML 记录时靠重建补齐。

## 4. 验收与测试

- Core `TchMultiLeaderDecoderTests`：legacy 内联两行/空第二行/ver2=5 尾字段、V6 文本流容器、V8 加密路（两行中文 + raw Point2d 锚点）、字段表未知类型、任意前缀截断、非有限锚点/字高、版本越界、V8 截断等 10 例。
- Data `TchMultiLeaderSpecimenTests`：5 标本 741/741 全解 + 空文本 0 + overlay Texts 数 + 模型空间非空计数 + 样本表（含中文两行、层/空间）。
- Data overlay/store/session/rebuild：合成 ML payload 解码、侧车往返含多行文本、旧侧车缺 ML 源重建、会话矩阵点亮 ML。
- View：渲染 ML 多行文本图元（Locked/`tch:11931:t`/层/字高）；elec-01 e2e 更新为 census 205 = 122 已支持 + 83 未解析（几何 49 + 标注 34），模型空间非空文本图元 47 条（TCH_TEXT 19 + ML 28），二次打开侧车一致。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchOverlayDecoder` | `TCH_MULTILEADER` 进 `Texts`（`DxfClass="TCH_MULTILEADER"`） |
| `TchSupportMatrix` | 新增 `TCH_MULTILEADER` 登记项（4 条） |
| `tch-overlay.json` | 无 schema 变更（texts 数组内 `dxfClass` 区分两类） |
| `DrawingSession` working 重建 | 条件泛化为「静态已点亮类在 persisted overlay 缺失」 |
| `TchPayloadCodec` | 新增 internal 公共位读原语（TchTextDecoder 复用，行为不变） |
| 哨兵/降级 | 解不出返回 null；不伪造文本/坐标；旧侧车缺 ML 自动源重建 |

## 6. Closure（2026-12-26 实测）

- **Batch 2 交付**：`TchMultiLeaderDecoder`（三容器 + TDbSymbWithText/MultiLeader/TEntityFields 全链）；`TCH_MULTILEADER` 入 overlay/矩阵/渲染文本（两行 `\n`）；working 旧侧车重建泛化；`TchPayloadCodec` 抽取。
- **标本实测**：`TCH_MULTILEADER` 5 标本 **741/741** 解出（arch-s1 166、arch-s2 17、arch-s3 340、elec-tdbe-01 28、elec-tdbe-02 190），空文本 0；模型空间非空 613、块内跳过 128；样本表 11 项断言全绿。
- **点亮后 elec-tdbe-01 口径**：census 205 = **122 已支持**（TCH_TEXT 48 + TCH_WALL 40 + TCH_MULTILEADER 28 + TCH_DIMENSION2 6）+ **83 未解析**（几何 49 + 纯标注 34）；渲染模型空间非空文本图元 47（TCH_TEXT 19 + ML 28）+ 25 尺寸标注行。
- **ISTQB 审查（PR #69）**：3 Important + 5 Minor 全部关闭/补强——① 补 V8 文本旋转/V10(0x12) 整路/legacy 负角与 2π 归一化测试；② 补 `BoundsOf`、剔除边距 helper、简化档多行像素断言；③ 补 ML 解码器 XDataMap/字段表/ver2 边界/非有限值/ByteOf/`tbf!=0` fail-closed 与 V8 逐字节截断测试；④ 旋转和溢出守卫 + 测试；⑤ 补 walls 缺失重建/源损坏回落测试；⑥ 补 ML 未点亮 Advisory/notes 测试；⑦ `\r` 口径统一并补边界测试；⑧ 补 View 旋转角度映射断言并显式披露渲染器水平绘制边界。
- **门禁**（worktree `feat/tch-multileader`，ISTQB 补强后）：`dotnet test CadAgent.sln` **4612 通过 / 0 失败 / 47 跳过**（Core 802、Data 1685、View 843、Cli 615 等 11 个项目全绿）；临时探针已删。
- **未决/后续**：引线折线渲染与多行排版留后续；`TCH_DRAWINGNAME`（81）为下一文本类（V8 6 位前缀待定位），随后 `TCH_MTEXT`/`TCH_ELEVATION`/`TCH_ARROW` 等与几何类。
