# TCH 剩余类解码与点亮补齐（tch_remaining_classes）切片·设计 spec

**日期**：2026-12-26　**状态**：Batch 1 已实现（closure 见 §6）　**前置**：PR #67（解析支持矩阵点亮，已 squash 合入 main `9184a1b`）

## 0. 目标与范围

**痛点**（PR #67 收尾时用户提问）：`TCH_WALL`/`TCH_DIMENSION2` 点亮后，5 个真实标本仍有大量未解析天正对象；elec-tdbe-01 的 159 个未解析里约 110 个是纯文字/标注类（不占几何空间），却与几何类一样让整图 Yellow 只读、锁死修改。同时通用 `TarchDecodeService` 对文本类只做启发式扫描（点位噪声大、无字高、无渲染图元），AC1018 旧格式大面积解不出。

**目标**：
1. **按类分批补齐解码与点亮**：以 5 个样板文件各自的 `UnparsedCensus` 为分母，每类走完整闭环「RE 规格 → 解码器/点位 → 渲染图元 → 矩阵点亮 → 单测 + 标本来样断言」；**先文本标注类，再几何类**。
2. **闸口细化**：只让「占几何空间」的未解析类阻断修改（Yellow 只读 / Red 不可用保持原语义）；纯标注类未解析仅警示（新增 `Advisory`：允许修改，带警示文案），不破坏既有防假 Green / T3 收紧语义。

**范围内（Batch 1，本 PR）**：
- `TCH_TEXT` 全量结构化解码（覆盖 5 标本全部三种载荷布局）→ `TchOverlay.Texts` → 渲染 Text 图元 → 支持矩阵点亮 → 会话级矩阵/侧车 → 样本断言；
- 闸口细化（标注类清单 + `Advisory` 级别 + 所有消费方适配）；
- 5 标本 census 分母表与后续批次排期落档。

**范围外（后续批次，逐类交付）**：
- 其他文本/标注类：`TCH_MULTILEADER`、`TCH_DRAWINGNAME`、`TCH_MTEXT`、`TCH_ELEVATION`、`TCH_ARROW`、`TCH_DRAWINGINDEX`、`TCH_INDEXPOINTER`、`TCH_AXIS_LABEL`、`TCH_SYMB_SECTION`、`TCH_COORD`、`TCH_RADIUSDIM`、`TCH_ERRORMSG`、`TCH_NORTHTHUMB`；
- 几何类：`TCH_OPENING`、`TCH_COLUMN`、`TCH_CURTAIN_WALL`、`TCH_RUPTURE`、`TCH_RECTSTAIR`/`TCH_LINESTAIR`/`TCH_HANDRAIL`、`TCH_SLAB`、`TCH_EQUIPMENT`、`TCH_CABLETRY`、`TCH_EFITTING`、`TCH_PIPE`/`TCH_PIPEFITTING`/`TCH_PIPEVALVE`/`TCH_FLANGE`/`TCH_DOUBLELINEPIPE`、`TCH_WATERTANK`、`TCH_BLOCK_INSERT`、`TCH_PATH_ARRAY`、`TCH_RECT`、`TCH_SPACE`；
- 编辑/回写；非文本类的 RE 规格（各批次补入 §2.2）。

## 1. 5 标本 census 分母（实测，PR #67 同口径）

`DwgReader` 通知侧未解析对象普查（`UnparsedCensus`）；总数为全部 TCH 类之和。已点亮类 = `TCH_WALL` + `TCH_DIMENSION2`（PR #67）。

| 标本 | DWG | census 总数 | 类数 | 已点亮（WALL+DIM2） | 剩余 / 类数 | 其中 TCH_TEXT |
|---|---|---|---|---|---|---|
| arch-s1 | AC1027 | 2287 | 24 | 973（305+668） | 1314 / 22 | **240** |
| arch-s2 | AC1018 | 121 | 7 | 0 | 121 / 7 | **43** |
| arch-s3 | AC1018 | 3474 | 31 | 832（696+136） | 2642 / 29 | **506** |
| elec-tdbe-01 | AC1018 | 205 | 11 | 46（40+6） | 159 / 9 | **48** |
| elec-tdbe-02 | AC1027 | 342 | 7 | 0 | 342 / 7 | **45** |
| 合计 | — | 6429 | 42（并集） | 1851 | 4578 | **882** |

各标本类分布（按数量降序；Batch 1 以 `TCH_TEXT` 为分母）：

- **arch-s1**（2287）：TCH_DIMENSION2 668、TCH_ELEVATION 320、TCH_WALL 305、**TCH_TEXT 240**、TCH_MULTILEADER 166、TCH_ARROW 142、TCH_DRAWINGINDEX 73、TCH_OPENING 63、TCH_RUPTURE 62、TCH_CURTAIN_WALL 57、TCH_COLUMN 46、TCH_DRAWINGNAME 32、TCH_INDEXPOINTER 29、TCH_AXIS_LABEL 20、TCH_EQUIPMENT 15、TCH_SPACE 10、TCH_RECTSTAIR 9、TCH_BLOCK_INSERT 8、TCH_LINESTAIR 8、TCH_HANDRAIL 4、TCH_MTEXT 3、TCH_SYMB_SECTION 3、TCH_PATH_ARRAY 3、TCH_NORTHTHUMB 1。
- **arch-s2**（121）：**TCH_TEXT 43**、TCH_ELEVATION 23、TCH_MULTILEADER 17、TCH_COORD 15、TCH_ARROW 13、TCH_PATH_ARRAY 9、TCH_DRAWINGNAME 1。
- **arch-s3**（3474）：TCH_WALL 696、**TCH_TEXT 506**、TCH_MULTILEADER 340、TCH_ARROW 322、TCH_OPENING 265、TCH_ELEVATION 258、TCH_COLUMN 214、TCH_CURTAIN_WALL 143、TCH_DIMENSION2 136、TCH_SPACE 128、TCH_EQUIPMENT 121、TCH_RADIUSDIM 85、TCH_INDEXPOINTER 45、TCH_LINESTAIR 45、TCH_PIPEFITTING 35、TCH_MTEXT 33、TCH_HANDRAIL 26、TCH_PIPE 15、TCH_DRAWINGNAME 14、TCH_RUPTURE 12、TCH_RECTSTAIR 8、TCH_DRAWINGINDEX 6、TCH_SLAB 5、TCH_PIPEVALVE 4、TCH_FLANGE 4、TCH_AXIS_LABEL 2、TCH_DOUBLELINEPIPE 2、TCH_SYMB_SECTION 1、TCH_NORTHTHUMB 1、TCH_WATERTANK 1、TCH_ERRORMSG 1。
- **elec-tdbe-01**（205）：**TCH_TEXT 48**、TCH_WALL 40、TCH_DRAWINGNAME 33、TCH_MULTILEADER 28、TCH_OPENING 20、TCH_COLUMN 18、TCH_CABLETRY 7、TCH_DIMENSION2 6、TCH_EFITTING 3、TCH_RECT 1、TCH_MTEXT 1。
- **elec-tdbe-02**（342）：TCH_MULTILEADER 190、TCH_EQUIPMENT 66、**TCH_TEXT 45**、TCH_CABLETRY 23、TCH_EFITTING 16、TCH_ERRORMSG 1、TCH_DRAWINGNAME 1。

## 2. RE 规格

逆向目标：`C:\Tangent\TElecT20V5\sys22x64\tch_kernal.arx`（V5，SHA `f610fd68…`）与 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），经 Ghidra 12.1.4 / REA 6.7.0。

### 2.1 Batch 1：`TCH_TEXT`（TDbText）

**类函数**（V10 地址 `0x1c39e7c0`；V5 `0x1c2fde20`）：
`TDbText::dwgInFields` → `TDbCurveEntity::dwgInFields`（仅 `AcDbEntity::dwgInFields` + `TEntityBase::DwgInFields`，无额外字段）。

**own 层字段序（V5 kernel 与 V10 legacy 路一致）**：
```
ver2 = readUChar                       (≤2；实测恒 2)
HardPointerId                          (句柄流，不占主流)
text = readString/readVariableText      (文本流)
insert = readPoint3d                    (3 × BitDouble)
height = readDouble                     (纸面字高 mm：实测 3.5 / 5.0 / 8.64)
rotation = readDouble                   (弧度；实测 0 与 5.7667≈330°)
b1 = readUChar                          (样式/对齐枚举；实测 5/7/8)
if ver2 > 1: b2 = readUChar             (实测 0)
```
**V10 新路（own ver2 ≥ 3，实测 V8 样本 ver2=4）**：
```
own ver18 = readUChar                  (0x11=V8 / 0x12=V10)
TDReadHardPointerId                    (句柄流)
text = readString                      (文本流 UTF-16)
insert = TDReadItem(Point3d)            (主数据流 3 × BitDouble，顺序见下)
height = TDReadItem(double)            (文本流加密串解密)
rotation = TDReadItem(double)
b1 = TDReadItem(byte/uchar)
b2 = TDReadItem(uchar)
if ver2 ≥ 4: 2 × TDReadItem(SoftPointerId) (句柄流)
```

**公共层 `TEntityBase::DwgInFields`（V5 kernel ver<7；PR #65 已解，V8/V10 新路见 §archive 11/12 号）**：
- 旧路（`ver<7`：实测 5/6）：`ver` → `d8`（ver>1，标注比例，实测 50/100/200/400/500）→ `d10`（ver>2，实测 0）→ `tbf`（ver>3，实测 0）→ `TEntityFields` count（ver>4，BitLong，实测 0）→ [ver>5] `TDbXDataMap`（V5 内联串或 R2010+ 文本流串 BEGIN/END，实测均空表）。
- 新路（`ver≥9`：实测 10=V8；`ver` + `ver18=0x11/0x12`）：`d8`/`d10`/`tbf` 为文本流加密数（GUID1 layout + ver18 密钥、trim 规则同 PR #65 `TchEncDim2Decoder.Dec`）；主数据流依次 `BitLong fieldCnt`（实测 0）→ XDataMap 条目（本次实测空表）→ GUID2 + layout 串。

**三种载荷容器（5 标本全覆盖）**：

| 容器 | 标本 | 判定 | 字符串位置 | 点/数位置 |
|---|---|---|---|---|
| V5/V6 内联 | arch-s2、arch-s3、elec-tdbe-01 | `ver` 5/6，`TextBytes` 为空 | 主数据流 `BitShort len + len 字节（含结尾 NUL，GB18030/ASCII）` | 主数据流明文 BitDouble/raw byte（ver=6 先内联 XDataMap BEGIN/END） |
| V6 文本流 | elec-tdbe-02（容器 AC1027，TArch ver=6） | `ver` 6，`TextBytes` 非空 | 文本流 `ReadVariableText`（BitShort 单元数 + UTF-16LE）；XDataMap BEGIN/END 也在流内 | 主数据流明文；句柄在句柄流 |
| V8/V10 加密路 | arch-s1（ver=10, ver18=0x11） | `ver≥9` | 文本流（GUID1 / d8 / d10 / tbf / BEGIN/END / GUID2 / layout / text / 4×加密数） | `insert` = 主数据流 3×BitDouble；其余数/字节 = 文本流加密串 |

**实测关键事实**：
- 插入点坐标序：**V5/V6 容器为标准 `(X, Y, Z)`**；**V8/V10 加密路为 `(Y, Z, X)`**（与 TCH_DIMENSION2 PR #65 同源顺序）。证据：arch-s1 `handle=17B` 直读 `[-131569.99, 0, 12802.52]`，按 (Y,Z,X) 得 X=12802.52、Y=-131569.99 落在原生 bbox X[-70314.9,455135.4] Y[-188416.8,304339.4]；若按 (X,Y,Z) 则 X=-131569.99 越界。elec-01 `handle=10197A8` 直读 `(-273215.90, 203081.945)` 按 (X,Y,Z) 落在原生 bbox X[-349966.6,322833.4] Y[-255711.4,259469.9]；若交换则 Y=-273215.9 越界。
- 内联串尾部 NUL 计入长度（`消防控制室` 10 字节、长度 11），需剥离；短 ASCII 串（如 `"1"` 长度 2 含 NUL）走 ASCII 兜底，不能交给 `TchTextCodec.DecodeByteString`（长度<2 时其返回 null）。
- 渲染字高 = own `height`（纸面 mm，实测 3.5/5.0/8.64）× TEntityBase `d8`（标注比例，实测 50/100/200/400/500）；`d8` 非有限、≤0 或 ≥1e6（荒谬上限守卫）时按 1.0 回落（与 `TarchAssembler.DecodeTextHeight` 同口径）。
- 实测解出率（全量，5 标本）：**882/882 全部结构化解出**（872 条非空文本 + 10 条空文本）；逐标本：arch-s1 240/240（233+7）、arch-s2 43/43（42+1）、arch-s3 506/506（505+1）、elec-tdbe-01 48/48（47+1）、elec-tdbe-02 45/45（45+0）。
- 样本断言基准（来自全量实测，测试以容差断言）：

| 标本 | handle | text | X | Y | height（缩放后） | rot(rad) |
|---|---|---|---|---|---|---|
| arch-s1 | 17B | 详幕施 | 12802.52 | -131569.99 | 1400.00 | 0 |
| arch-s1 | 182 | 不保温不上人屋面 | -5155.82 | -143917.89 | 175.00 | 0 |
| arch-s2 | A15 | 丰   安   路 | 17144625.43 | 30263046.84 | 4320.00 | 5.7667 |
| arch-s2 | 10 | ""（空文本） | 59366.52 | 53135.64 | 250.00 | 0 |
| arch-s3 | 276 | 消防控制室 | 81827.90 | 20947.25 | 350.00 | 0 |
| arch-s3 | 277 | 配套用房 | 81464.75 | 35424.09 | 350.00 | 0 |
| elec-01 | 1551C | 液位显示仪 | 181201.52 | 226204.89 | 175.00 | 0 |
| elec-01 | 10197A8 | 弱电系统图（一） | -273215.90 | 203081.94 | 500.00 | 0 |
| elec-02 | 5931F | 柴油发电机房接地见详图 | -63441.49 | 141077.74 | 350.00 | 0 |

### 2.2 后续批次 RE 现状（排期，不在本 PR 实现）

- **TCH_DRAWINGNAME**（arch-s1 32、s2 1、s3 14、elec-01 33、elec-02 1 = 81）：**已完成（Batch 3）**，见 `docs/superpowers/specs/2026-12-26-tch-drawingname-design.md`（81/81 全解，图名/中心点/字高/旋转入 overlay 与渲染）。
- **TCH_MULTILEADER**（s1 166、s2 17、s3 340、elec-01 28、elec-02 190 = 741）：**已完成（Batch 2）**，见 `docs/superpowers/specs/2026-12-26-tch-multileader-design.md`（741/741 全解，两行文本/锚点/字高入 overlay 与渲染）。
- **TCH_ELEVATION**（s1 320、s2 23、s3 258、elec-01 0、elec-02 0 = 601）：**已完成（Batch 4）**，见 `docs/superpowers/specs/2026-12-26-tch-elevation-design.md`（601/601 全解，锚点/标高文本/字高/旋转入 overlay 与渲染；`TEntityFields` 字段类型按 `TEntityField::DwgIn` 补齐）。
- **TCH_MTEXT**（s1 3、s3 33、elec-01 1，其余 0 = 37）：**已完成（Batch 5）**，见 `docs/superpowers/specs/2026-12-26-tch-mtext-design.md`（37/37 全解，继承 TDbText 基础层 + MText own 校验；多行说明文本入 overlay 与渲染）。
- **TCH_ARROW**（s1 142、s2 13、s3 322 = 477，另 s2 text2 13）：**已完成（Batch 6）**，见 `docs/superpowers/specs/2026-12-26-tch-arrow-design.md`（477/477 全解，text1/text2、存储点位/V8 零哨兵默认点位、GetTextBaseDir 旋转入 overlay 与渲染）。
- **TCH_SYMB_SECTION**（s1 3、s3 1 = 4）：**已完成（Batch 7）**，见 `docs/superpowers/specs/2026-12-26-tch-section-design.md`（4/4 全解，text1 双端记录、V8 默认点位公式入 overlay 与渲染；索引 text2 标本空未点亮）。
- **TCH_RADIUSDIM**（s3 85 = 85）：**已完成（Batch 8）**，见 `docs/superpowers/specs/2026-12-26-tch-radiusdim-design.md`（85/85 全解，legacy own=1、flags=0 默认文本 `R<半径>` 重建入 overlay 与渲染）。
- **TCH_DRAWINGINDEX**（s1 73、s3 6 = 79）：**已完成（Batch 9）**，见 `docs/superpowers/specs/2026-12-27-tch-drawingindex-design.md`（79/79 全解；索引/图号/比例文本入 overlay 与渲染，arch-s1 81 条、arch-s3 12 条记录；XDataMap 图名/数字样式分支标本空留后续）。
- **TCH_INDEXPOINTER**（s1 29、s3 45 = 74）：**已完成（Batch 10）**，见 `docs/superpowers/specs/2026-12-28-tch-indexpointer-design.md`（74/74 全解；Up/Down + 索引/图号 + 子索引对入 overlay 与渲染，208 条记录；`TEntityFields` 支持 type 208；几何/XDataMap 样式留后续）。
- **TCH_AXIS_LABEL**（s1 20、s3 2 = 22）：**已完成（Batch 11）**，见 `docs/superpowers/specs/2026-12-28-tch-axislabel-design.md`（22/22 全解；74 条标签文本入 overlay 与渲染；几何/精确轴点排布留后续）。
- **TCH_COORD**（s2 15 = 15）：**已完成（Batch 12）**，见 `docs/superpowers/specs/2026-12-28-tch-coord-design.md`（15/15 全解；X/Y 坐标文本 30 条入 overlay 与渲染；新路/几何留后续）。
- **TCH_ERRORMSG**（s3 1、elec-02 1 = 2）与 **TCH_NORTHTHUMB**（s1 1、s3 1 = 2）：**已完成（Batch 13）**，见 `docs/superpowers/specs/2026-12-28-tch-nonvisible-text-design.md`（2/2 + 2/2 全解；ERRORMSG 文本 重合的墙体 入 overlay 与渲染；NORTHTHUMB 空文本元数据记录点亮、渲染跳过；几何类留后续）。至此 census 15 个纯标注/文本类全部点亮。
- **TCH_OPENING**（s1 63、s3 265、elec-01 20 = 348）：**已完成（Batch 14）**，见 `docs/superpowers/specs/2026-12-28-tch-opening-design.md`（348/348 全解；legacy V5/V6 + V8/V10 加密流；`GetOutlinePoly` 线性支路 4 点闭合矩形入 `TchOverlay.Openings` 与渲染；标签文本/链接墙/弧墙/3D/kind4/非零段数留后续）。首个几何类点亮（静态矩阵 16→17）。
- **TCH_COLUMN**（s1 46、s3 214、elec-01 18 = 278）：**已完成（Batch 15）**，见 `docs/superpowers/specs/2026-12-28-tch-column-design.md`（278/278 全解；legacy V5/V6 + V8/V10 加密流；`ReadPoly2D` 截面轮廓 + bulge 细分入 `TchOverlay.Columns` 与渲染；标签文本/关联墙布尔外轮廓/块内渲染/3D/legacy own<4 留后续；d328 异常大值已披露）。几何类点亮第 2 个（静态矩阵 17→18）。
- **TCH_CURTAIN_WALL**（s1 57、s3 143 = 200）：**已完成（Batch 16）**，见 `docs/superpowers/specs/2026-12-28-tch-curtain-wall-design.md`（200/200 全解；legacy V5 + V8/V10 加密流；TDbWall 中心线 p1→p2 + bulge 8 段弧采写入 `TchOverlay.CurtainWalls` 与渲染；幕墙行列/分格尺寸字段解码校验保留不渲染；分格栅格/3D/legacy cOwn>=3 留后续）。几何类点亮第 3 个（静态矩阵 18→19）。
- **TCH_SPACE**（s1 10、s3 128 = 138）：**已完成（Batch 17）**，见 `docs/superpowers/specs/2026-12-29-tch-space-design.md`（138/138 全解；legacy V5 own5 + V8/V10 加密流 own8；GetPathPoly 主边界+GetHoleNum 孔 ReadPoly2D + bulge 16 段细分入 `TchOverlay.Spaces` 与渲染；房间文本保留不渲染、孔布尔差集/填充/3D/legacy own1..3 留后续）。几何类点亮第 4 个（静态矩阵 19→20）。
- **TCH_SPACE 深层解码（Batch 18）**：**已完成**，见 `docs/superpowers/specs/2026-12-29-tch-space-fields-design.md`（TEntityBase PScale/LayoutRotation + TEntityFields 捕获；房间文本位置/显示比例/Name/Code/Area 公式与 area 文本；Hatch 元数据与 SOLID 实填渲染；孔布尔链 RE 核对 + EvenOdd 挖岛；全量 138/138、276 条文本项实测）。静态矩阵仍 20 条。
- **TCH_SPACE 全局配置/句柄流/孔守卫（Batch 19）**：**已完成**，见 `docs/superpowers/specs/2026-12-29-tch-space-config-handles-holes-design.md`（TDbConfig 显示方式 19/精度 2 实测；硬指针句柄流样式/填充图层/面积图层；孔拓扑守卫 fail-closed；纯面积分支符号与 stream tbf 计数修正；真实配置下房间文本修正为 138 条 Area + `m²`）。静态矩阵仍 20 条。
- **TCH_RUPTURE**（s1 62、s3 12 = 74）：**已完成（Batch 20）**，见 `docs/superpowers/specs/2026-12-29-tch-rupture-design.md`（74/74 全解；legacy V5 own1 + V8 加密流 ver10 own2；原生 ExplodeOrDraw2d/FUN_1c35aa00 折断符号 6 点锯齿/短段直线分段几何入 `TchOverlay.Ruptures` 与渲染）。几何类点亮第 5 个（静态矩阵 20→21）。
- **TCH_SLAB**（s3 5 = 5）：**已完成（Batch 21）**，见 `docs/superpowers/specs/2026-12-29-tch-slab-design.md`（5/5 全解；legacy V5 own2 板厚/可见性位图/标高/ReadPoly2D 主边界+孔/法向；主边界+孔闭合折线入 `TchOverlay.Slabs` 与渲染；own==3/stream/非 (0,0,1) 法向/非零可见性位图/hatch 图案留后续并 fail-closed 披露）。几何类点亮第 6 个（静态矩阵 21→22）。
- **TCH_LINESTAIR**（s1 8、s3 45 = 53）：**已完成（Batch 22）**，见 `docs/superpowers/specs/2026-12-29-tch-linestair-design.md`（53/53 全解；TDbStair own3/4 + TDbLineStair own2/3 两容器；TDbLineStair::GetSideCurve2d 双侧边 + TDbStair::ExplodeOrDraw2d 踏步线，2DFlag=3 走 GetSectionPoly+PolyClip 折断符号 7 线；分段开放折线入 `TchOverlay.LineStairs` 与渲染；侧梁/箭头/XData T20d1/关联栏杆裁剪/2DFlag 2、4 留后续并 fail-closed 披露）。几何类点亮第 7 个（静态矩阵 22→23）。
- **TCH_LINESTAIR 容器与剖切分支补齐（Batch 23）**：**已完成**，见 `docs/superpowers/specs/2026-12-29-tch-linestair-containers-design.md`（legacy ver8 内联扩展 + tbf 非零计数放行、ver9 mode0x10 文本流容器、2DFlag=2/4 GetSectionPoly+PolyClip 内侧+边界段与 5 条剖切线；`tch-extra` 新标本 73 条中 65/65 可读解出，`elec-notext` 8 条 noText 仍 fail-closed；静态矩阵仍 23 条）。
  - 分母与分布由 `TchLineStairSpecimenTests.TchExtra_LineStairCensus_65Of65_Ver8Ver9And2DFlag2And4` **实测钉死**（可复现，不再依赖一次性探针）：6 文件合计 total=73 / ok=65 / fail=8 / overlay=65；arch-1p-0928 6/6（ver8 6、2DFlag1 6）、arch-b17-18 6/6（ver5、2DFlag1 5 + 2DFlag3 1）、arch-b17-37 6/6（ver5、2DFlag1 5 + 2DFlag2 1）、arch-jt-19 11/11（ver5、2DFlag1 10 + 2DFlag2 1）、struct-2p-stair 36/36（ver9 mode0x10、own4/3、2DFlag1 11 + 2DFlag2 5 + 2DFlag3 15 + 2DFlag4 5）、elec-notext 0/8（ver10 stream 容器且 TextBytes 为空 → fail-closed）。新分支真实数据命中：ver8 6、ver9 36、2DFlag2 7、2DFlag4 5。
  - 提交后的可执行断言覆盖 **9 张**标本（arch-s1、arch-s3、elec-tdbe-01、tch-extra 6 张）的 TDbConfig，实测 `ConfigFlags = 0x0`（bit5 单剖切控制未置位）→ 生产 `DrawingSession.LoadDwg` 传真实 config 时不丢任何 2DFlag==3 楼梯，53/53 与 65/65 分母在生产口径下成立。arch-s2 与 elec-tdbe-02 未断言 `ConfigFlags`：二者在 `TchLineStairSpecimenTests.ZeroDenominatorSpecimens_HaveNoLineStairPayloadOrOverlayRecords` 中被钉死为 TCH_LINESTAIR 零载荷、overlay 零记录，且同属 TCH_SPACE 零分母集合；而 config 在生产中只被 `TchLineStairDecoder` 与 `TchSpaceDecoder` 消费 → 即使其 bit5 为 1 也不可能造成任何丢弃，故对 C1 结论无影响。
- **TCH_RECTSTAIR（s1 9、s3 8 = 17）：**已完成（Batch 24）**，见 `docs/superpowers/specs/2026-12-30-tch-rectstair-design.md`（17/17 全解；legacy V5 own4 + V10 加密流 own7；ExplodeTo 两跑 TDbLineStair 2DFlag 1/2/3 + 平台矩形轮廓入 `TchOverlay.RectStairs` 与渲染；内部栏杆/箭头符号未重建披露、非 0x60605/ascent/arc/outRail/侧梁/双 eva 等 fail-closed）。几何类点亮第 8 个（静态矩阵 23→24）。
- **TCH_RECTSTAIR 缺口补齐（Batch 25）**：**已完成**，见 `docs/superpowers/specs/2026-12-30-tch-rectstair-gaps-design.md`（内部栏杆绑定路径+±30 偏移+端部连线+kind0 剖切线裁剪；ascent/alignment 0..3/非等长平台 6 节点/第二跑剖切；flags 允许位放宽；箭头/arcPlatform/outRail/侧梁/双 eva 仍 fail-closed 披露）。静态矩阵仍 24 条。
- **TCH_RECTSTAIR 分体栏杆补齐（Batch 26）**：**已完成**，见 `docs/superpowers/specs/2026-12-30-tch-rectstair-split-rail-design.md`（connectRail=0 时 local_1c8/local_258 路径与 rail1/rail2 分别输出/裁剪，flags bit17 可选；其余残余仍披露）。静态矩阵仍 24 条。
- **TCH_RECTSTAIR 弧形平台补齐（Batch 27）**：**已完成**，见 `docs/superpowers/specs/2026-12-30-tch-rectstair-arcplatform-design.md`（arcPlatform Up 节点 bulge=π + TchPointScan 细分平台轮廓，flags bit3 放开；箭头/outRail/侧梁/双 eva 仍披露）。静态矩阵仍 24 条。
- **TCH_RECTSTAIR 箭头路径补齐（Batch 28）**：**已完成**，见 `docs/superpowers/specs/2026-12-30-tch-rectstair-arrow-design.md`（`GetDefaultArrow @0x1c419680` Poly2D 路径：kind0「上」2 点 / kind2「下」4 点 / kind1 两者，弧平台 startSide≠0 时第 2 节点 bulge=−π 细分；`GetElevation`=子跑梯段宽、`GetDistRate`=子跑旋转、`GetStairLength`=L2×踏步数已解；头部尺寸取 `g_nArrowLen`/`g_nArrowWidth`（`LoadConfig` 运行期写入，不在载荷内）与「上/下」TDbText 文字披露未重建；另识别单 evaRadius=flags bit16 仍 fail-closed）。静态矩阵仍 24 条。
- **TCH_RECTSTAIR evaRadius 补齐（Batch 29）**：**已完成**，见 `docs/superpowers/specs/2026-12-30-tch-rectstair-evaradius-design.md`（`GetEvaRadius @0x1c41aa00`：单=flags bit16、双=flags bit22，两条首节点 bulge=tan(π/8) 90° 弧折线 + 一条连接线；`GetMidLeft2d`=原点、`GetUpRight2d`=原点+totalWidth、`GetSlabSize1/2` 与 size1/size2 同式已解；flags 允许位 0x47060F；DASH 线型/LAY_STAIR 图层/颜色与 outRail(bit13)/侧梁(bit20/21) 仍披露或 fail-closed）。静态矩阵仍 24 条。
- **TCH_RECTSTAIR showSlab(bit18) 语义补齐（Batch 30）**：**已完成**，见 `docs/superpowers/specs/2026-12-31-tch-rectstair-showslab-design.md`（`ExplodeOrDraw2d` 平台尺寸正常时仅 bit18 置位才画平台，清零时 `SlabOutline` 为空、overlay 不出空折线；尺寸 ≤ eps 的退化平台差值线分支仍 fail-closed；bit18 置位时平台 temp rail 不改栏杆通道）。静态矩阵仍 24 条。
- **TCH_RECTSTAIR outRail(bit13) 补齐（Batch 31）**：**已完成**，见 `docs/superpowers/specs/2026-12-31-tch-rectstair-outrail-design.md`（`ExplodeTo` 725–891：子跑侧曲线 `GetSideCurve2d(startSide)` 沿子跑 rotation 偏移后两端点，按 ±π/2 叠加 `d220`/`d218`/`treadWidth/2` 生成 1–2 节点；绘制复用 `EmitRail` ±30 + temp stair 2DFlag 2/4 裁剪，`Kind!=0 || sectPos>0` 才画次跑外栏杆；`this[0x1a8]`=Kind 已确认；flags 允许位 0x47260F；`d1b8` 项与侧梁(bit20/21) 披露/fail-closed）。静态矩阵仍 24 条。
- **TCH_HANDRAIL（s1 4、s3 26 = 30）**：**已完成（Task 1）**，见 `docs/superpowers/specs/2026-12-31-tch-handrail-design.md`（30/30 全解；legacy ver5/6 own2 直读 + stream ver10/11 own3 文本流加密；`GetBaseline2d` 首尾 0.001 判重 + `GetSidePoly2d` alignment 0/1/2 两侧边折线（`TGGeDirectionCurve::Offset` 右侧法向 + miter）+ `ExplodeOrDraw2d` 开放时首尾两条连线入 `TchOverlay.Handrails` 与渲染；闭合栏杆/3D/运行期关联楼梯裁剪/style 100/`+0x208`/`+0x1f8` 语义披露或 fail-closed）。几何类点亮第 9 个（静态矩阵 24→25）。
- **TCH_CABLETRY（elec-01 7、elec-02 23 = 30）**：**已完成（Task 2）**，见 `docs/superpowers/specs/2026-12-31-tch-cabletray-design.md`（30/30 全解；`TDbECabletry` 在 `tch_pipebase.arx @0x18002ee90`，父类 `TDbPipeBase`/`TDbInterfacesObj` + `TEntityBase::DwgInFields` + `TDbXDataMap`；legacy ver6 内联/文本流；`TEImpCabletry::MakeCurves @0x1800fa630`/`MakePolyCurve @0x1800fafc0` 由 `Start/End/B/H/Normal` 生成矩形轮廓 4 条开放边折线入 `TchOverlay.CableTrays` 与渲染；非 Z 法向/弧形 `TCable==2`/中心线/隔板/分段标记/3D/`ifVer≥2`/`pipeVer≥3`/边表 披露或 fail-closed）。几何类点亮第 10 个（静态矩阵 25→26）。
- **TCH_EFITTING（elec-01 3、elec-02 16 = 19）**：**已完成（Task 3）**，见 `docs/superpowers/specs/2026-12-31-tch-efitting-design.md`（19/19 全解；`TDbEFitting` 在 `tch_pipebase.arx @0x1800303e0`，父类 `TDbFittingBase`/`TDbInterfacesObj` + `TEntityBase::DwgInFields` + `TDbXDataMap`；legacy ver6 内联/文本流；`FitSrv=CabFit` 按 `Runtime` 2/5 分派弯头 `FUN_1800ddd30` 7 段 / 三通 `FUN_18012edb0` 10 段轮廓开放边折线入 `TchOverlay.EFittings` 与渲染；非 XY 平面/其它 Elbow/Tee/Corner/中心线/隔板/3D/bTransFit 非 v1 披露或 fail-closed）。几何类点亮第 11 个（静态矩阵 26→27）。
- **TCH_PIPE（arch-s3 15）**：**已完成（Task 4a）**，见 `docs/superpowers/specs/2026-12-31-tch-pipe-pipefitting-design.md`（15/15 全解；`TDbPipe` 在 `tch_pipewire.arx @0x1c0ba580`，父类 `TDbPipePrototype`/`TDbCurveEntity` + `TEntityBase::DwgInFields @0x1c49bf40`；legacy ver5 内联/文本流；`GetHideCurve @0x1c0af920`/`DrawHorPipe2d @0x1c0a8010` 水平直线 Start→End 中心线 2 点开放折线入 `TchOverlay.Pipes` 与渲染；弧管/竖直管/端点裁剪/spec-fitting 邻居/标签/流向箭头/3D/运行期线宽披露或 fail-closed）。几何类点亮第 12 个（静态矩阵 27→28）。
- **TCH_PIPEFITTING（arch-s3 35）**：**已完成（Task 4a）**，见 `docs/superpowers/specs/2026-12-31-tch-pipe-pipefitting-design.md`（35/35 全解；`TDbPipeFitting` 在 `tch_pipewire.arx @0x1c0d2990`，父类 `TDbPipeNode`/`TDbEntity`/`TEntityBase`；legacy ver5 内联/文本流；`TPipeInterface::DwgInFields @0x1c177170` + 定位点；`ExplodeOrDraw2d @0x1c0cfbd0` `+0x150==0` 分支输出 `AcDbPoint` 定位标记 1 点折线入 `TchOverlay.PipeFittings`，渲染按 `<2` 点跳过；`+0x150==1` 垂线/`SPEC_FITING`/linked canal/3D 披露或 fail-closed）。几何类点亮第 13 个（静态矩阵 28→29）。
- **TCH_PIPEVALVE（arch-s3 4）**：**已完成（Task 4b）**，见 `docs/superpowers/specs/2026-12-31-tch-pipe-small-classes-design.md`（4/4 全解；`TDbPipeValve` 在 `tch_pipewire.arx @0x1c0dcf20`，父类 `TDbPipeAttachment`/`TDbEntity`/`TEntityBase`；legacy ver5 内联/文本流；`TDbPipeAttachment::dwgInFields @0x1c009770` + valveVer=2 字段 + 句柄流 attached/block2d/block3d；`ExplodeOrDraw2d @0x1c0d9d00` 为块引用（块定义 + 运行期 PScale 不重建）→ 插入定位点 1 点折线入 `TchOverlay.PipeValves`，渲染按 `<2` 点跳过；HasFlange/水平标志/quadrant>3/加密流 fail-closed，块引用与法兰装饰披露）。
- **TCH_FLANGE（arch-s3 4）**：**已完成（Task 4b）**，见 `docs/superpowers/specs/2026-12-31-tch-pipe-small-classes-design.md`（4/4 全解；`TDbFlangeFitting` 在 `tch_pipewire.arx @0x1c068410`，父类 `TDbPipeFitting`/`TDbPipeNode`/`TDbEntity`/`TEntityBase`；legacy ver5 内联/文本流；接口计数=1 terminal、接口 SysType=0、flangeVer 0..2；`ExplodeOrDraw2d @0x1c062a30`→`DrawTerminal @0x1c062370` 焊缝/法兰线依赖邻接双线管 GetShowWidth 与链路类型/运行期 PS 配置 → 仅定位点 1 点折线入 `TchOverlay.Flanges`，渲染按 `<2` 点跳过；SPEC_FITING/非 terminal 接口数/接口枚举/fail-closed，terminal 线披露）。
- **TCH_DOUBLELINEPIPE（arch-s3 2）**：**已完成（Task 4b）**，见 `docs/superpowers/specs/2026-12-31-tch-pipe-small-classes-design.md`（2/2 全解；`TDbDoubleLinePipe` 在 `tch_pipewire.arx @0x1c01f130`，父类 `TDbPipe`/`TDbPipePrototype`/`TDbCurveEntity`/`TEntityBase`；legacy ver5 内联/文本流；`ExplodeOrDraw2d @0x1c0196b0`：中心线 + `TGGeDirectionCurve::Offset @0x1c48cdc0` ±Width/2 双线共 3 条 2 点开放折线入 `TchOverlay.DoubleLinePipes` 与渲染；竖直管/零长/裁剪分支/非零 bulge/未观测枚举 fail-closed；断管缺口（GetBrokenCurves 邻接件）与运行期 PS 配置宽度披露）。
- **TCH_EQUIPMENT（arch-s1 15、arch-s3 121、elec-tdbe-02 66 = 202）**：**已完成（Task 5）**，见 `docs/superpowers/specs/2026-12-31-tch-equipment-design.md`（202/202 全解；`TDbEquipment` 在 `tch_pipewire.arx @0x1c0493c0`，父类 `TDbPipeNode`/`TDbEntity`/`TEntityBase` + `TgDataEncrypt`；三容器 ver5 内联 / ver6 文本流 / ver10 V8 加密文本流（key=0x11、布局 GUID、加密数字串、点/向量流内 (Y,Z,X) 重排）；`ExplodeOrDraw2d @0x1c0428f0`→`_ExplodeOrDraw2d @0x1c048aa0` 为块引用（`+0x1a0` 块记录、`+0x1e8` 插入点、方向、`GetInsertScale @0x1c043740`）→ 仅插入定位点 1 点折线入 `TchOverlay.Equipments`，渲染按 `<2` 点跳过；块引用内容/运行期 PScale 缩放/接口表/非空 XDataMap 等披露或 fail-closed）。几何类点亮第 16 个（静态矩阵 32→33）。
- **TCH_PATH_ARRAY（arch-s1 3、arch-s2 9 = 12）**：**已完成（Task 6）**，见 `docs/superpowers/specs/2026-12-31-tch-patharray-blockinsert-design.md`（12/12 全解；`TDbPolyPathArray` 在 `tch_kernal.arx @0x1c2fdd60`，父类 `TDbPolyCurveEnt @0x1c514260`/`TDbCurveEntity @0x1c4a2f40`/`TEntityBase @0x1c49bf40` + `TgDataEncrypt`；容器 arch-s2 ver5 legacy own0/arrOwn2 直读、arch-s1 ver10 V8 加密文本流 own1/arrOwn3（key=0x11、布局 GUID、点/向量流内 (Y,Z,X) 重排）；`ExplodeOrDraw2d @0x1c2fc290` 为沿路径块引用阵列（`GetUnitWidth @0x1c2fd310`/`GetScaleY @0x1c2fcfa0` 依赖块包围盒）→ 块引用阵列不重建、仅载荷 TGGePoly2D 路径折线入 `TchOverlay.PathArrays` 与渲染；闭合路径/未观测 flags/向量/末 bulge/非 (0,0,1) 等 fail-closed）。几何类点亮第 17 个（静态矩阵 33→34）。
- **TCH_BLOCK_INSERT（arch-s1 8）**：**已完成（Task 6）**，见 `docs/superpowers/specs/2026-12-31-tch-patharray-blockinsert-design.md`（8/8 全解；`TDbBlockInsert` 在 `tch_kernal.arx @0x1c4e8100`，父类 `AcDbBlockReference` + `TEntityBase`；标本类数据布局 = AcDbBlockReference 标准字段块（插入点/缩放/旋转/挤出/hasAtts）+ own ver4/mask0/硬指针 + TEntityBase ver10 文本流；`subWorldDraw @0x1c4e9d60` 为块引用 → 仅插入定位点 1 点折线入 `TchOverlay.BlockInserts`，渲染按 `<2` 点跳过；块内容/属性/ver1/ver2/3/mask!=0/dataFlags 1/3 等披露或 fail-closed）。几何类点亮第 18 个（静态矩阵 34→35）。
- **TCH_WATERTANK（arch-s3 1）**：**已完成（Task 7）**，见 `docs/superpowers/specs/2026-12-31-tch-watertank-rect-design.md`（1/1 全解；`TDbWaterTank` 在 `tch_pipewire.arx @0x1c159930`，父类 `TDbEntity`/`TEntityBase`；容器 arch-s3 ver5 legacy 内联（`TEntityFields` 2 条 SLEEPER_LEN/TANK_ELEV type=200）；`ExplodeOrDraw2d @0x1c157990`→`DrawPlan @0x1c155a60` 按 Shape=1/ShowType=0 重建平面主矩形（中心 +0x150、旋转 +0x240、宽 +0x230×1000、高 +0x238×1000）+ 孔矩形（中心 +0x168、宽=高 +0x218×1000）闭合折线入 `TchOverlay.WaterTanks` 与渲染；水位线/水位块/sleeper/入水口/剖面/圆形支路/3D 等披露或 fail-closed）。几何类点亮第 19 个（静态矩阵 35→36）。
- **TCH_RECT（elec-tdbe-01 1）**：**已完成（Task 7）**，见 `docs/superpowers/specs/2026-12-31-tch-watertank-rect-design.md`（1/1 全解；`TDbRect` 在 `tch_kernal.arx @0x1c309680`，父类 `TDbCurveEntity @0x1c4a2f40`/`TEntityBase @0x1c49bf40`；容器 elec-tdbe-01 ver6 legacy 内联（tbf=1 计数 0、空 XDataMap、ownVer=2）；`GetLowLeft/LowRight/UpRight/UpLeft @0x1c3088a0..0x1c309000` 四角闭合轮廓 + `ExplodeOrDraw2d @0x1c308230` RectFlag 1/2/3 对角线开放折线入 `TchOverlay.Rects` 与渲染；非 (0,0,1) 法向/BasePosition!=0/RectFlag>3/ownVer 0/1/3/文本流等 fail-closed）。几何类点亮第 20 个（静态矩阵 36→37）。
- **其余文本/标注类**与**几何类**：按 §0 清单逐类 RE；几何类沿用 `TCH_WALL`/`TCH_DIMENSION2` 的 Ghidra 字段序 + 合成编码单测路径。

## 3. 实现设计（Batch 1）

### 3.1 解码器（Core）

新增 `src/CadAgent.Core/Cad/Tarch/TchTextDecoder.cs`（纯函数、零 I/O）：
- `public sealed record TchTextGeom(string Text, double X, double Y, double Height, double RotationRad);`
- `public sealed record TchTextRecord(string Handle, string DxfClass, string? Layer, string? Space, string Text, double X, double Y, double Height, double RotationRad);`
- `public static TchTextGeom? Decode(byte[]? main, byte[]? textStream)`：按 §2.1 三容器解码；任何结构不符/截断/非有限数 → null（单对象容错由上层继续）；空文本仍返回记录（`Text=""`）。V8/V10 own `ver2<3` 的 legacy 路 5 标本未观测（全量 ver2=4），实现 fail-closed 返回 null 不猜。
- 内联串解码：去尾部 NUL，ASCII 直读；否则 `TchTextCodec.DecodeByteString`（失败返回 null）；全空串返回 `""`。
- V8/V10 文本流串读取器：顺序读 `BitShort len + len×2 字节 UTF-16LE`，长度 0 视为空串继续，非法长度/越界 → null；XDataMap 类型码沿用 `TchDim2V5Decoder` 支持集合（3/5/8/0x4005..0x4008/0x4009），未知类型 → null。
- 密钥/trim 复用 `TchEncDim2Decoder.Keys` 与 `TchEncDim2Decoder.Dec`（internal 同程序集）。

### 3.2 Overlay 与持久化（Data）

- `TchOverlay` 增 `Texts`（`IReadOnlyList<TchTextRecord>`，default init 空集合；`IsEmpty` 含 `Texts.Count == 0`）。
- `TchOverlayDecoder.Decode`：遍历 `TCH_TEXT` payload，`TchTextDecoder.Decode(p.ClassBytes, p.TextBytes)` 非 null → `TchTextRecord(handle, "TCH_TEXT", layer, space, ...)` 进 `Texts`。
- `TchOverlayStore`：sidecar 加 `Texts` 数组（DTO 直存 `TchTextRecord`；旧 sidecar 缺字段 → 空数组合容）；Load 对 `Texts` 元素校验（非 null、Handle/DxfClass 非空、Text 非 null、数值有限、Height>0）不符 → 整份降级 Empty（fail-closed 同既有语义）；Save 原子写。
- `TchSupportMatrix`：登记 `TCH_TEXT`（Decoder=`TchTextDecoder`，Evidence=本 spec §2.1 解出率）。
- `TchSessionSupportMatrix.For`：收集 `overlay.Texts` 的 `DxfClass`（静态矩阵已点亮且本次确有产物）。
- `DrawingSession`：working 分支若 persisted overlay 无 Texts 且 persisted census 含 `TCH_TEXT` → 视同缺失，走源重建 overlay（升级旧 sidecar 兼容）；DXF/无源路径维持既有回落。

### 3.3 渲染（View）

- `TchRenderItems.Build`：对 `Texts` 中 `Space == null` 且 `Text` 非空、坐标/字高有限的记录生成 `RenderKind.Text`：`Points=[(X,Y)]`、`Text=Text`、`TextHeight=Height`、`RotationDeg=RotationRad*180/π`、`Layer`=记录层（颜色 `LayerColorRgb`）、`Handle="tch:{handle}:t"`、`Locked=true`（`EditRouting` 已对 `tch:` 前缀统一拦截只读）。
- 空文本、块内/纸面文本不渲染（矩阵仍可点亮/计入）。

### 3.4 闸口细化

新增 `src/CadAgent.Core/Cad/Tarch/TchClassNature.cs`：`IsAnnotationOnly(string? className)` 白名单（仅观测到的 5 标本纯标注类）：
`TCH_TEXT、TCH_MTEXT、TCH_MULTILEADER、TCH_DRAWINGNAME、TCH_DRAWINGINDEX、TCH_INDEXPOINTER、TCH_AXIS_LABEL、TCH_ELEVATION、TCH_ARROW、TCH_COORD、TCH_RADIUSDIM、TCH_DIMENSION2、TCH_SYMB_SECTION、TCH_NORTHTHUMB、TCH_ERRORMSG`。
**未列入（含未知/非天正/TCH_SPACE/TCH_RECT 等）默认按占几何处理（fail-safe 阻断）**。

`GateLevel` 增 `Advisory`（Green < Advisory < Yellow < Red）：
- 无非支持项 → Green；全部未支持且无原生实体 → Red（既有判据不变，Red 优先）；
- 未支持项中存在占几何类（`!IsAnnotationOnly`）→ Yellow（既有 guidance 逐字不变）；
- 未支持项全部为纯标注类且存在原生实体 → **Advisory**：`Unsupported` 列出这些标注项，`Guidance = AdvisoryGuidance`（含「仅警示」「不阻断修改」），**修改放行**。
- `GateDetector.BlocksEdits(report)` = `Level is Yellow or Red`；CLI `GateRefusesRun` 改用之；CLI `intake` exit：Green/Advisory→0、Yellow→2、Red→3；`EditViewModel.ApplyAsync` 仅拦 Yellow/Red，Advisory 编辑成功后把 `gate.Guidance` 并入 `EditResult.Warning`；`VisionScanMode` 仅 Red 拒绝（Advisory 继续，审计带 `level` 字段）。
- **CLI 修改路径不静默**：`run`/`skill run`/`repl`/`agent` 在 Advisory 放行时向 stderr 输出 `AdvisoryGuidance`，并写审计 `gate-advisory`（source 对应 run/skill/repl/agent，params `{level, unsupportedCount, unparsedCount, guidance}`）。
- **export 保真口径更严**：导出的衍生产物会静默丢失未支持天正对象（含纯标注类），因此 `export` 不接受 Advisory——仅 `GateLevel.Green` 放行；Yellow/Red 用原 guidance，Advisory 用导出专属拒绝文案（含「丢失」「拒绝导出」），均 `export-rejected` 留痕且不产衍生产物、先于运行时创建。
- `SupportMatrixNotes.Build` 拆分未支持计数：
  - 几何类 >0：`含 {G} 个未解析天正几何对象，显示不完整（只读审查）`
  - 标注类 >0：`含 {A} 个未解析天正标注对象（仅警示，不阻断修改）`
  - 已支持 >0：`另 {M} 个已支持天正对象已解析显示（…）`（逐字不变）
  顺序：几何 → 标注 → 已支持。

## 4. 验收与测试

1. **Core 单测**（`TchTextDecoderTests`，合成 `TchTestBitWriter` 负载）：V5/V6 内联（含 ver=6 空 XDataMap、短 ASCII 串、GBK 串）、V6 文本流容器、V8 加密路（含 `(Y,Z,X)` 序、密钥/trim）、截断/非有限/未知 XDataMap 类型 → null、空文本合法。
2. **标本断言**（`SkippableFact`，夹具缺失跳过）：`TchTextDecoder`/`TchOverlay` 逐标本解出总数 = §2.1 分母（arch-s1 240、s2 43、s3 506、elec-01 48、elec-02 45），逐样本表断言 text/X/Y/height/rotation；空文本计数一致。
3. **Overlay/Store/矩阵**：overlay 含 Texts、侧车往返、旧侧车缺 Texts 兼容、坏文本元素降级 Empty、`TchSupportMatrix`/`TchSessionSupportMatrix` 点亮/未点亮、working 重建兼容旧 sidecar。
4. **渲染**：`TchRenderItems` 生成 Text 图元（位置/文本/字高/旋转/层色/Locked/`tch:{handle}:t`）；空文本与块/纸面跳过；`EditRouting` 拦截 `tch:` 句柄只读；MainViewModel/headless 下 elec-01 与 arch-s1 的 TCH_TEXT 图元计数断言。
5. **闸口**：Data 单测（Advisory/Yellow/Red/Green 决策表、annotation-only 清单、默认阻断）；CLI `GatePolicyTests`（Advisory 不拒）、`intake` exit 0 + guidance、`run`/`skill run`/`repl`/`agent` Advisory 警示 + `gate-advisory` 审计、`export` Advisory 仍拒绝且无产物；View `EditViewModelTests`（纯标注 census + 原生实体 → 允许编辑且 Warning 含警示；混入几何类 → 仍拒）、`SupportMatrixNotesTests` 新文案、`VisionScanMode` 审计 level；既有 Yellow/Red 测试不改语义（仅必要时文案/夹具更新）。
6. **门禁**：相关测试项目全绿；合并前 ISTQB（Csharp测试）审查；文档回填 closure 实测。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchOverlay` | 增 `Texts`（init 默认空；位置构造兼容）；`IsEmpty` 含 Texts |
| `tch-overlay.json` | 加性 `texts` 数组；旧 sidecar 缺字段=空数组 |
| `TchSupportMatrix` | 新增 `TCH_TEXT` 登记项（静态矩阵列表增长） |
| `GateLevel` | 新增 `Advisory`（序列化为字符串 "Advisory"）；CLI 退出码 0 |
| `GateReport.Guidance` | 仅 Advisory 新增文案；Yellow/Red/Green 文案逐字不变 |
| `SupportMatrixNotes` | 未解析行拆为几何/标注两行（文案变更，测试同步） |
| CLI `intake` | Advisory 时 `level="Advisory"`、`unsupported` 列标注项、exit 0 |
| CLI `run`/`skill run`/`repl`/`agent` | Advisory 放行时 stderr 警示 + 新审计 kind `gate-advisory`（source=对应命令） |
| CLI `export` | 仅 Green 放行（Advisory 亦 `export-rejected`，导出专属 guidance），保真优先于修改闸 |
| 手改 golden / 标本 | 无（不涉及 golden 重生成） |

## 6. Closure（2026-12-26 实测）

- **Batch 1 交付**：`TchTextDecoder`（3 容器）、`TchTextRecord`/`TchOverlay.Texts`/侧车 `texts`（旧侧车缺字段兼容 + 旧侧车缺 texts 时源重建）、`TchSupportMatrix` 点亮 `TCH_TEXT`、会话级矩阵含 Texts、`TchRenderItems` 只读 Text 图元、`TchClassNature` + `GateLevel.Advisory` + `SupportMatrixNotes` 三行拆分；CLI/View/VisionScan 消费方适配。
- **标本实测**：`TCH_TEXT` 5 标本 **882/882** 解出（arch-s1 240、arch-s2 43、arch-s3 506、elec-tdbe-01 48、elec-tdbe-02 45；其中空文本 10 条：7/1/1/1/0）；§2.1 样本表 10 项断言（文本/坐标/缩放后字高/旋转；含 `(Y,Z,X)` 序与 V6 文本流容器、V5/V6 内联容器）全绿（`TchTextSpecimenTests`）。
- **点亮后 elec-tdbe-01 口径**：census 205 = 已支持 94（TCH_TEXT 48 + TCH_WALL 40 + TCH_DIMENSION2 6）+ 未解析 111（几何类 49 + 纯标注类 62）；渲染额外产出模型空间非空 TCH_TEXT 文本图元 19 条（elec-01 TCH_TEXT 48 条中纸面/块内/空文本按渲染空间规则跳过）+ 尺寸标注文本；样本 `tch:1551C:t` = 液位显示仪 / 字高 175 / TEL_TEXT，二次打开侧车恢复一致。
- **闸口细化实测**：纯标注未解析 census（TCH_TEXT）+ 原生实体 → `Advisory`（不拦修改；EditViewModel 放行并在 Warning 附警示文案；CLI intake exit 0、run 执行 tx-commit 无 run-rejected；VisionScan stdout/审计 level=Advisory）；混入几何类 → 仍 `Yellow` 只读审查；全部未支持且零原生实体 → 仍 `Red`；未知/非天正类默认阻断（fail-safe）。
- **门禁**（worktree `feat/tch-remaining-classes`，ISTQB 补强后）：`dotnet test CadAgent.sln` **4399 通过 / 0 失败 / 47 跳过**（Core 740、Data 1633、View 770、Cli 600 等 11 个项目全绿）；临时探针测试已删，工作区无遗留。
- **ISTQB 审查（PR #68）**：4 Important + 3 Minor 全部关闭/补强——① export 对 Advisory 仍拒绝（仅 Green 放行，导出专属 guidance，保真优先于修改闸）；② CLI `run`/`skill run`/`repl`/`agent` Advisory 放行时 stderr 警示 + 审计 `gate-advisory`；③ legacy 路 `TEntityFields count` 非 0 改 fail-closed；④ 解码器截断/非有限/选择子3/ver2 边界/非法 ver18/GUID/layout/非空 XDataMap/空文本流测试补齐；⑤ 侧车坏文本元素多态用例、渲染跳过条件、elec-01 模型空间非空文本 19 条计数、样本旋转/图层/Space 断言补齐；⑥ `d8` 比例有效域 (0,1e6) 文档化并测 NaN/Inf/负值/1e7 回落；⑦ 更新过时注释。
- **未决/后续**：§2.2 其余文本类（MULTILEADER 741、DRAWINGNAME 81 等）与几何类按批次继续；V8/V10 TCH_TEXT own ver2<3 legacy 路 specimens 未观测，实现 fail-closed 返回 null；`TCH_SPACE`/`TCH_RECT` 等未列入纯标注白名单保持阻断。

## 7. PR #71 ISTQB 审查修复（2026-12-27）

Batch 3–8 全量 diff 合并前审查：0 Critical / 4 Important / 7 Minor 全部关闭。

- **I1** `TchPayloadCodec.ReadEntityFields`（type=100 嵌套）递归深度上限 8，超限 fail-closed；补 depth=8 合法、depth=9/32 返回 null 用例。
- **I2** Elevation / Section / RadiusDim 的 legacy V6 文本流路径统一 `TrimEnd('\0')`，补三条 V6 流 UTF-16 带 `\0` 文本用例。
- **I3** Arrow 补测 `type=4` 末段方向+π、`type=2` 投影为负（文本点在首段起点外侧）分支。
- **I4** Elevation 占位断言 `Assert.Equal(50.0, 50.0)` 替换为 flags 50/54/58 字段对齐实断言；补 flags 前缀截断用例。
- **M1–M7**：RadiusDim ver≥9 fail-closed / flags=4 空串回落 / 直径+自定义文本优先级 / flags&2 自定义点旋转与侧车合成路径；Section V8 flag=0 极距、`tailAngle` 与 d210 区分、legacy V6 流；Arrow type3 零哨兵、退化折线、流路 show2=false（text2 旋转复用 text1 记为已知简化，写入 arrow spec）；Elevation/Arrow/Section legacy 读位失败改为显式 fail-closed + 定向截断用例；零分母标本计数断言（Elevation/MText/Arrow/Section/RadiusDim）；DrawingName version=2、中心点非有限、流文本 NUL；StoreTests Section `4D24#2` 双记录往返；`MTextV5` 合成夹具支持布局旋转 + CRLF 用例。
- **门禁**（ISTQB 修复后）：`dotnet test CadAgent.sln` **4779 通过 / 0 失败 / 47 跳过**（Core 921、Data 1727、View 849、Cli 615 等 11 项目全绿）。

## 8. PR #73 ISTQB 补强波（2026-12-30，分支 `fix/pr73-istqb`）

合并前 ISTQB 审查结论 C=1 / I=5 / M=11；本波按 reinforce-brief R1～R17 逐条闭合。

### 8.1 产品代码修复（fail-closed / 口径一致）

- **R1（C1）**：`TchLineStairSpecimenTests` 改为镜像生产 `DrawingSession.LoadDwg`——先从 `reader.TchObjects` 解 `TCH_DBCONFIG`/`TDbConfig`，再把真实 `cfg` 同时传给 `TchLineStairDecoder.Decode` 与 `TchOverlayDecoder.Decode`（此前传 `null`，`SingleSectionControl` 守卫被整条跳过，标本测试与生产不等价）。`TchConfigDecoderTests.BuildConfig` 新增 `configFlags` 参数（替掉恒写 `BitLongZero()` 的夹具），补 4 条 `ConfigFlags` 往返/边界用例。
- **R2（I1）**：`TchSpaceDecoder` stream 路径 7 处语义 UTF-16 串补 `?.TrimEnd('\0')`（`str170`/`str178`/`str348`/`str350`/`str360`/`str410`/`str420`），与全仓 8 个解码器及本文件 legacy 路径（`ReadInlineAnsi` 已修剪）口径一致。
- **R3（I2）**：`TchSpaceDecoder.Build` 在孔拓扑检查前加总工作量预算守卫 `work + pair > HoleTopologyWorkBudget(4_000_000) → null`（`work = H·|outer|·maxHolePts`、`pair = H(H−1)/2·maxHolePts²`）。`MaxPolyCount`/`MaxHoleCount` 只是单字段上限，注释已写明真正的工作量上限由预算守卫承担。**已知取舍（保守 fail-closed）**：守卫会拒绝拓扑合法但 `work + pair > 4e6` 的几何，失败形态是静默不进 overlay。典型被拒量级见 `TchSpaceDecoderTests.Decode_LegacyOwn6_TwelveHolesAt200Vertices_TopologicallyValidButOverBudget_FailsClosed`（outer 1024 点 + 12 孔×200 点 → work 2 457 600 + pair 2 640 000 = 5 097 600 > 4 000 000 被拒；实际运算仅约 7.6e6 次 ≈ 百毫秒级）。注意不能拿 2000 点 outer 构造该用例——`ReadPoly` 在 `MaxPolyCount=1024` 处已先 fail-closed，删守卫也不会变红。后续 ticket：按实测语料校准阈值，或改为「超预算 → 降级披露而非静默丢」。
- **R4（I3）**：`TchLineStairDecoder` 的 `stepNum` 上限从 `0xFFFF` 降到 `MaxStepNum = 1024`（三处：legacy / ver9 / stream），与本切片 `MaxPolyCount`/`MaxHoleCount` 口径对齐。
- **R5（I5）**：2DFlag 2/3/4 下 `BuildSection` 返回 null 时由「退回未裁剪的完整侧边+踏步几何」改为 `return null`（fail-closed），与本文件其它 6 处未观测分支一致。
- **R10（M5）**：`TchSpaceDecoder.Build` 的 `effectiveArea` 加有限性守卫（`1e300 × 1e300 = +Inf` 会让 `AreaText` 变 `"Infinitym²"`）。
- **R14（M8）**：`TchOverlay` 新增可观测标记 `ConfigMissing`（不参与 `IsEmpty`/支持矩阵判定），由 `TchOverlayDecoder.Decode` 在 `config is null` 时置位，并随侧车 `configMissing` 字段往返（旧侧车缺字段 → false）。

### 8.2 二选一裁定（保守侧 + 一条测试钉死）

- **R12（M4）Hatch 真彩/比例/角度 → 选 (b) 显式披露**：`HatchScale` / `HatchAngleRad` / `HatchTrueColor` 保持为披露字段，本切片不渲染；渲染只用 `HatchLayer` + 该图层色。理由：真实标本 `HasHatch` 恒 false（无真实数据覆盖），且真彩优先级/比例/角度渲染语义未定，贸然消费会把未验证行为带进渲染。钉死测试：`TchRenderItemsTests.Build_SpaceHatch_ColorIsHatchLayerColor_NotHatchTrueColor`（断言 `hatch.Color == LayerColorRgb(hatchLayer)` 且 `!= HatchTrueColor`）。后续 ticket：真彩/比例/角度渲染。
- **R13（M11）TCH_SLAB 孔拓扑 → 选 (b) 显式声明不校验**：本切片不做孔拓扑校验，孔按原始拓扑原样保留并渲染成独立闭合折线（可能越界/跨边界/重叠/嵌套）。理由：复用 `HolesTopologyValid` 需要先证明 slab 孔的口径与 space 一致（标本 arch-s3 5/5 无孔可验），且 fail-closed 化会静默丢掉当前可渲染的合法 slab。钉死测试：`TchSlabDecoderTests.Decode_LegacyV5_HoleOutsideOuter_IsKeptAsIs`。后续 ticket：对齐 TCH_SPACE 孔拓扑守卫。
- **R14（M8）config 缺失披露口径 → 选保守侧（显式披露，不改默认行为）**：`RoomDisplayFlag=1` / `AreaPrecision=2` 的默认回退保持不变（改默认会静默改变既有图纸的房间文本形态），但新增 `TchOverlay.ConfigMissing` 让调用方可披露。钉死测试：`TchOverlayDecoderTests.Decode_SpaceV5_WithoutConfig_ProducesNameAndUnitlessArea`（1 条房间名 + 1 条无单位面积，与传 config 时的 1 条 `"0.00m²"` 对照）。

### 8.3 语义选择钉死

- **R11（M10）`TchHandleReader` code 0xC**：上游 `DwgStreamReaderBase.HandleReference` 为「参考句柄 − 偏移」，参考句柄为 0 时无符号下溢；本实现**显式取 0（空句柄）**。code 0xA 与上游一致（参考 0 → 偏移值）。注释已从「同构」改为逐 code 说明；钉死测试：`TchSpaceDecoderTests.Decode_LegacyV5_HandleFormBranches_CodeAOffsetsCodeCZeroUnknownCodesFailClosed`。

### 8.4 后续 ticket（不阻塞，本轮不做）

- **N7（D3）`ConfigFlags`（+0x4c）读取偏移独立交叉核对**：`TchConfigDecoder.cs:42-43` 的偏移只有合成往返（同位置写读，无判别力）与「9 张标本全 0」的弱反证。用 Ghidra 侧 `TDbConfig::dwgInFields` 的偏移表独立核对并写入 spec；结论正确则把注释升级为带 RE 出处的一行。误读风险定性：误读为 0 = 保留楼梯（现状行为），误读为 1 = 丢弃，不引入新风险。
- **N10（D4）非 Tarch 测试的 `Assert.True(x == y, msg)` 清理**：约 30 处（Acceptance/Acad/Zwcad/Cli 测试），不在本 PR 改动面内；独立 ticket 处理，避免坏样板扩散到 Batch 24+。`Assert.True(code == 0, stdout + stderr)` 形态改 `Assert.Equal` 会丢诊断输出，只改无诊断消息需求的处。
