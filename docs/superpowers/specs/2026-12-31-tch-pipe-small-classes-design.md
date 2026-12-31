# TCH 读写缺口闭环 · Task 4b：TCH_PIPEVALVE / TCH_FLANGE / TCH_DOUBLELINEPIPE 设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Task 4a（`TCH_PIPE`/`TCH_PIPEFITTING`，静态矩阵 29）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1

## 0. 目标与范围

**目标**：完成 `TCH_PIPEVALVE`（`TDbPipeValve`，arch-s3 4）、`TCH_FLANGE`（`TDbFlangeFitting`，arch-s3 4）、`TCH_DOUBLELINEPIPE`（`TDbDoubleLinePipe`，arch-s3 2）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本来样断言」闭环（静态矩阵 29 → 32）。

**范围内**：
- `TDbPipeValve::dwgInFields @0x1c0dcf20`（`tch_pipewire.arx` SHA `9c76830b…`）legacy ver=5 内联串：`TEntityBase` 公共头 + `TDbPipeAttachment::dwgInFields @0x1c009770`（attachVer<2）+ `valveVer==2` 字段 + 句柄流三引用（attached `+0x188`、block2d `+0x190`、block3d `+0x198`）；输出 1 点插入定位点。
- `TDbFlangeFitting::dwgInFields @0x1c068410`：`TEntityBase` 公共头 + `TDbPipeFitting @0x1c0d2990` / `TDbPipeNode @0x1c178740` / `TPipeInterface @0x1c177170` + `flangeVer` 0..2；输出 1 点定位点。
- `TDbDoubleLinePipe::dwgInFields @0x1c01f130`：`TDbPipe @0x1c0ba580`（`TDbPipePrototype @0x1c182350` + `pipeVer==2`）+ `doubleLineVer` 0..2；2D 中心线 + ±Width/2 双线（3 条 2 点开放折线）。
- 进入 `TchOverlay.PipeValves` / `Flanges` / `DoubleLinePipes`、侧车加性 `pipeValves` / `flanges` / `doubleLinePipes`、`TchSupportMatrix`（32 条）、`TchSessionSupportMatrix`、`TchRenderItems`。

**范围外 / 残余**：
- 阀门 2D 块引用几何（block2d 块定义 + `GetInsertScale @0x1c0da580` 的象限镜像/运行期 `GetPScale` 回退 + `GetAngle @0x1c0da2a0` 实体字段 `VALVE_ANGLE`）、`HasFlange(+0x1ac)!=0` 的 `DrawFlange2d @0x1c0d8b80`：不重建（披露；相关分支 fail-closed）。
- 法兰 `DrawTerminal @0x1c062370` 焊缝单线/法兰四线（依赖邻接双线管 `GetShowWidth @0x1c01c050`、`GetEndPointLinkType @0x1c01bcb0`、运行期 PS 配置 `GetDoubleLinePipeShowDnType`）：不重建（披露）。
- 双线管断管缺口（`GetBrokenCurves @0x1c01a8b0` 邻接件 `+0x1d0/+0x218` 投影/断口）、竖直管（`DrawVerPipe2d @0x1c018de0`）、`GetHideCurve` 子段裁剪、标签文本 `DrawLabelText`、3D、句柄流指针目标解析：fail-closed 或披露。
- 运行期 `TDbPsConfig` ShowDnType 1/2 会改宽度为 `OuterDn` / `OuterDn−2×PIPE_THICK`；载荷不含 PS 配置，解码以 `+0x358` 为宽度并披露。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_PIPEVALVE | 解出 | TCH_FLANGE | 解出 | TCH_DOUBLELINEPIPE | 解出 |
|---|---|---|---|---|---|---|---|
| arch-s1 | — | 0 | — | 0 | — | 0 | — |
| arch-s2 | — | 0 | — | 0 | — | 0 | — |
| arch-s3 | AC1018 legacy ver=5（内联串） | 4 | 4 | 4 | 4 | 2 | 2 |
| elec-tdbe-01 | — | 0 | — | 0 | — | 0 | — |
| elec-tdbe-02 | — | 0 | — | 0 | — | 0 | — |
| 合计 | — | **4** | **4（100%）** | **4** | **4（100%）** | **2** | **2（100%）** |

**样本表**：

| 标本 | handle | 类 | 关键值 |
|---|---|---|---|
| arch-s3 | 24B3 | TCH_PIPEVALVE | point(26199.999999999367, 543.775075197278, 0)；dir≈(0,1,0)；attached=0；block2d=24B6；block3d=24BD；quadrant=2；scaleX=225.1666049835747；width1b0=1.7320508075717953；q=(225.1666,225.1666,0,0)；hasFlange=0 |
| arch-s3 | 5D38 | TCH_PIPEVALVE | point(26199.69267447119, -299456.85189812817, 0)；attached=5D36；q=(300,0,0.0710584946696121,440)；hasFlange=0 |
| arch-s3 | 5D39 | TCH_FLANGE | iface point(26199.692674471193, -308526.97331205045, 0)；dir≈(0,1,0)；ifaceHandle=5D36；layer=251A；nodeLabel=`1.0`；flangeVer=2 |
| arch-s3 | 5D4A | TCH_FLANGE | iface point(26199.69267447119, -292200.3134866627, 0)；dir≈(0,-1,0)；ifaceHandle=5D36 |
| arch-s3 | 5D36 | TCH_DOUBLELINEPIPE | Start(26199.69267447119, -292200.3134866627) → End(26199.692674471193, -308526.97331205045)；f338=8163.32991269388；f340=16326.65982538776；width=300；flangeDn=440；flangeThick=24；list1=1 |
| arch-s3 | 5D46 | TCH_DOUBLELINEPIPE | Start(27499.69267447119, -287800.3134866627) → End(27499.692674471193, -308526.97331205045)；f338=10363.32991269388；f340=20726.65982538776 |

**分布**：阀门 4 例均 ver=5 / d8=150 / tbf=0 / FLANGE_STYLE=1 / attachVer=1 / attachSysType=0 / valveVer=2 / quadrant=2 / scaleX=225.1666 / width1b0=1.73205 / hasFlange=0 / horizontalFlag=0；挂接管 0×2、5D36×1、5D46×1；scaleY 225.1666×2 或 300×2；q=(225.1666,225.1666,0,0)×2 或 (300,0,0.071058,440)×2。`TCH_FLANGE` 4 例均 ver=5 / d8=150 / tbf=0 / 4 实体字段（FLANGE_COLOR=256、FLANGE_SPACE=0、SPEC_FITING=0、WELDLINE_COLOR=256）/ nodeVer=1 / nodeFlag=0 / 1 接口 ifVer=1 (F8,F18,F1C,F20)=(0,1,0,0) / nodeLabel=`1.0` / ownVer=1 / flangeVer=2 / layer=251A。`TCH_DOUBLELINEPIPE` 2 例均 ver=5 / d8=150 / protoVer=1 / sysType=0 / modelType=0 / flowDir=1 / bulge=0 / flag1b8=0 / flag1c8=0 / list1=1 / field210=0 / list2=0 / field268=3.0 / drawLabel=0 / pipeVer=2 / radius=30 / dn=300 / weight=0.35 / dnDimType=4 / dnLabel=`DN` / oldDimType=0 / dimText 空 / doubleVer=2 / width=300 / rate=1 / flangeLinkType=1 / flangeDn=440 / flangeThick=24 / spare=0。

## 2. RE 事实（REA/Ghidra 只读）

**模块归属**：三类均在 `C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx`（SHA256 `9c76830bf8389ffc5e2048ffd0949d8efcf0294adcc10aba53aff4d62a93a90d`）；基类 `TEntityBase::DwgInFields @0x1c49bf40` 与 `TGGeDirectionCurve::Offset @0x1c48cdc0` 在 `tch_kernal.arx`（SHA256 `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`）。只读；REA 会话已关闭；未改 REA 脚本/JDK/jadx。

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbPipeValve::dwgInFields` | `0x1c0dcf20` | `TDbPipeAttachment::dwgInFields` → byte valveVer（>=4 → 0x12d；<3 legacy）；legacy：hardptr `+0x190` / hardptr `+0x198` (句柄流) → string `+0x1a0` → double `+0x1b8` → double `+0x1b0` → bool `+0x1a8` → byte `+0x1e8`；ver>=2：4×double `(+0x1c0,+0x1c8,+0x1d8,+0x1d0)` + bool `+0x1ac`；>=3 走 TgDataEncrypt 未观测 |
| `TDbPipeValve::dwgOutFields` | `0x1c0dd2b0` | 版本 saveVer==6→1 / <0x10→2 / >→3；字段顺序同读；证实 `+0x1c0..+0x1d0` 仅 >6 写 |
| `TDbPipeAttachment::dwgInFields` | `0x1c009770` | `TDbEntity::dwgInFields` → byte ver（>2 → 0x12d；legacy<2：byte `+0x150` → Point3d `+0x158` → Vector3d `+0x170` → softptr `+0x188`(句柄流)） |
| `TDbPipeAttachment::dwgOutFields` | `0x1c009900` | 证实字段序与类型（point +0x1b0 写、vector +0x1d0 写、softptr +0xa0） |
| `TDbPipeValve::TDbPipeValve` | `0x1c0d8610` | 构造默认：`+0x1b8=1.0`、`+0x1c0=1.0`、`+0x1d0/+0x1d8=0`、`+0x1e8=0` |
| `TDbPipeValve::GetInsertScale` | `0x1c0da580` | 实体字段 `CHANGE_WIDTH_UNIT==1` 或邻接 `TDbDoubleLinePipe` → scale=(+0x1b8,+0x1c0,|+0x1b8|)；否则回退 `GetWidth` 与运行期 `GetPScale`；quadrant 1:x 取反 / 2:x,y 取反 / 3:y 取反 |
| `TDbPipeValve::GetWidth` / `GetFlangeDn` / `SetFlangeWidth` / `GetQuadrant` | `0x1c0db1f0` / `0x1c06d420` / `0x1c01e2b0` / `0x1c01c030` | `+0x1b0` / `+0x1d0` / `+0x1d8` / `+0x1e8` |
| `TDbPipeValve::GetAngle` / `SetHasFlange` / `GetFlangeStyle` | `0x1c0da2a0` / `0x1c01e2f0` / `0x1c0da500` | 实体字段 `VALVE_ANGLE` / `+0x1ac` / 实体字段 `FLANGE_STYLE`（默认 1，<5） |
| `TDbPipeValve::GetBlock2d` / `GetBlock3d` | `0x1c01a890` / `0x1c01a8a0` | `+0x190` / `+0x198` |
| `TDbPipeValve::ExplodeOrDraw2d` / `_ExplodeOrDraw2d` | `0x1c0d9d00` / `0x1c0dc950` | 对 block2d 画块引用（插入点 `+0x158`、`GetInsertScale`、角度：`+0x1a8!=0`→`GetAngle`；否则邻接 TDbPipe 端点 1e-5 内时按方向定角，否则 `FUN_1c012b10(0)` 默认）；`HasFlange!=0` 再 `DrawFlange2d` |
| `TDbPipeValve::DrawFlange2d` | `0x1c0d8b80` | 依赖邻接双线管/`GetPScale`/`FLANGE_SPACE`/`FLANGE_STYLE` 绘制法兰线 |
| `TDbPipeValve::GetFlangeHideWidth` | `0x1c0da330` | `pscale×+0x1d8×+0x1b8/100×0.5`（style 2..4 另加倍+space） |
| `TDbDoubleLinePipe::dwgInFields` | `0x1c01f130` | `TDbPipe::dwgInFields` → byte doubleLineVer（>=4 → 0x12d；<3 legacy）：double `+0x358` Width、double `+0x360` Rate、BitShort `+0x350` Flange、double `+0x368` FlangeDn、double `+0x370` FlangeThick、double `+0x378` Spare；ver>1：hardptr `+0x380` (句柄流) |
| `TDbDoubleLinePipe::dwgOutFields` | `0x1c01f340` | 证实字段序/saveVer 2/3；`+0x380` 经 hardptr 写 |
| `TDbDoubleLinePipe::GetWidth/GetFlangeDn/GetFlangeThick/GetFlange/SetRate/GetDoteLayer` | `0x1c01e820` / `0x1c01bde0` / `0x1c01bdf0` / `0x1c01bdd0` / `0x1c012990` / `0x1c01bc80` | `+0x358` / `+0x368` / `+0x370` / `+0x350`(ushort) / `+0x360` / `+0x380` |
| `TDbDoubleLinePipe::ExplodeOrDraw2d` | `0x1c0196b0` | 距离<1e-3 点分支；`\|Δx\|<0.01 && \|Δy\|<0.01` → `DrawVerPipe2d`；否则 `GetHideCurve`（`+0x338/+0x340` 裁剪支路）→ 中心线 `GetBrokenCurves`；两侧线 `TGGeDirectionCurve::Offset(curve, ±width×0.5, 1)`（常量 `0x1c26c1d8=0.5`、`0x1c26ee60=-0.5`；kernal `Offset @0x1c48cdc0` 直线支路 = `acutPolar(angle−π/2, distance)`）；`GetShowWidth` 取宽 |
| `TDbDoubleLinePipe::GetShowWidth` | `0x1c01c050` | 默认 `+0x358`；PS 配置 `GetDoubleLinePipeShowDnType==1` → `OuterDn`，`==2` → `OuterDn−2×PIPE_THICK`；`<0.2×+0x358` 回落 `+0x358` |
| `TDbDoubleLinePipe::GetHideCurve` | `0x1c01be40` | 基曲线 `+0x150` 复制、elevation 0；若 `\|f340\|>0.001 && \|f338\|>0.001 && length>\|f340\| && length>\|f338\|` 走子段裁剪（无标本）；否则返回基础曲线 |
| `TDbDoubleLinePipe::GetBrokenCurves` | `0x1c01a8b0` | 邻接列表 `+0x1d0`(list1) / `+0x218`(list2) 非空时按邻接 `TDbPipeAttachment`/`TDbPipePrototype` 投影切管（断口） |
| `TGGeDirectionCurve::Offset` | `0x1c48cdc0`（kernal） | 直线支路：`angle=acutAngle(start,end)`；两端 `acutPolar(..., angle−π/2, distance)`；弧支路改 bulge 半径 |
| `TDbFlangeFitting::dwgInFields` | `0x1c068410` | `TDbPipeFitting::dwgInFields` → byte flangeVer（>3 → 0x12d；<3 legacy；==2 读 hardptr `+0x1b8`(句柄流)；<2 默认层） |
| `TDbFlangeFitting::dwgOutFields` | `0x1c068500` | 写 flangeVer（saveVer>0xf → 2）与硬指针 |
| `TDbPipeFitting::dwgInFields` / `TDbPipeNode::dwgInFields` | `0x1c0d2990` / `0x1c178740` | 同 Task 4a：TEntityFields → nodeVer<2 legacy → byte `+0x150` → 接口数 → `TPipeInterface::DwgInFields` → string `+0x198` → ownVer<2 → Point3d `+0x1a0` |
| `TPipeInterface::DwgInFields` | `0x1c177170` | ifVer<3 legacy：4×byte（+8/+0x18/+0x1c/+0x20）→ string `+0x28` → softptr `+0x30`(句柄流) → Point3d `+0x38` → Vector3d `+0x50` → (>1) extra string `+0x10` |
| `TDbFlangeFitting::ExplodeOrDraw2d` | `0x1c062a30` | SPEC_FITING → `DrawSpecFitting`；1 接口 → `DrawTerminal`；2 接口 → Elbow 分支；否则 Corner |
| `TDbFlangeFitting::DrawTerminal` | `0x1c062370` | 接口 `+0x30` 解析为双线管时取 `GetShowWidth`/`GetEndPointLinkType`/`+0x368`/`+0x370`，否则宽 400.0；链路=1 画单条焊缝线（`WELDLINE_COLOR`），否则法兰四线（`FLANGE_COLOR`）；方向 `\|dx\|<0.01 && \|dy\|<0.01` 不画 |
| `TDbDoubleLinePipe::GetEndPointLinkType` | `0x1c01bcb0` | 接口 id 匹配 `+0x1b0`/`+0x1c0` → 实体字段 Start/EndPoint_LinkType，否则 `+0x350` |
| `TDbFlangeFitting::DownGradeSave` | `0x1c0532c0` | 旧版写 `FLANGE_SPACE=0`、`SPEC_FITING=0` |

**数据流（实测 10）**：ClassBytes 起点 `ver=5` → `d8`（全 150）→ `d10=0` → `tbf=0` → `TEntityFields`（阀门 1 项 FLANGE_STYLE；法兰 4 项；双线管 11 项含 208/101/200）→ 各类 legacy 字段；句柄流按读取序：阀门 `[attached, block2d, block3d]`、法兰 `[iface, layer]`、双线管 `[arrowLayer, +1b0, +1c0, list1, +600, +260, +380]`，句柄流尾随 1 字节（非本类字段，不消费）。类字节尾部残余位：阀门 98/122 bit、法兰 93 bit、双线管 178 bit 不消费（同既有 legacy 类）。

## 3. 实现设计

- **Core**：`TchPipeValveDecoder`（legacy ver5 / attachVer 0..1 / attachSysType=0 / valveVer=2 / 句柄流 3 引用 / 字段校验 → `LocationMarker` 1 点）、`TchFlangeDecoder`（legacy ver5 / 实体字段 SPEC_FITING 检查 / nodeVer 0..1 / 1 接口 ifVer 0..2 (F8,F18,F1C,F20)=(0,1,0,0) / ownVer 0..1 / flangeVer 0..2 / 句柄流 2 引用 → `LocationMarker` 1 点）、`TchDoubleLinePipeDecoder`（legacy ver5 / TDbPipePrototype + pipeVer 2 观测子集 / doubleLineVer 0..2 / 宽度 + 偏移双线 → `Centerline` + `SideLineA/B`）。
- **Core 支持矩阵**：`TCH_PIPEVALVE`（4/4）、`TCH_FLANGE`（4/4）、`TCH_DOUBLELINEPIPE`（2/2）；29 → 32。
- **Data**：`TchOverlay.PipeValves`/`Flanges`/`DoubleLinePipes`；`TchOverlayDecoder` 三分支（传入 `p.HandleBytes` 给阀门/法兰）；`TchOverlayStore` 加性 `pipeValves`/`flanges`/`doubleLinePipes`；`TchSessionSupportMatrix` 计入三类。
- **View**：`TchRenderItems.Build` 追加三类 `AddGeometry`（阀门/法兰 1 点按 `<2` 点跳过；双线管 3 条开放折线渲染）。
- **侧车重建**：`DrawingSession` `missingSupported` 泛化判定自动覆盖缺新字段旧侧车。

## 4. 验收与测试

- **Core** `TchPipeValveDecoderTests`（18 方法 / 32 执行例）
- **Core** `TchFlangeDecoderTests`（22 方法 / 41 执行例）
- **Core** `TchDoubleLinePipeDecoderTests`（24 方法 / 41 执行例）
- **Core** `TchSupportMatrixTests`：+3 Theory 行（含大小写/空白）、计数 29→32、重命名 `...WithThirtyTwoLitEntriesAndEvidence`、Evidence 4/4、4/4、2/2。
- **Data** `TchPipeValveSpecimenTests`（arch-s3 4/4、样本 24B3/5D38、零分母 4 标本）、`TchFlangeSpecimenTests`（4/4、5D39/5D4A、zero）、`TchDoubleLinePipeSpecimenTests`（2/2、5D36/5D46、zero）。
- **Data** `TchOverlayStoreTests`：往返、旧侧车缺字段、坏元素（三字段逐一）。
- **Data** `TchSessionSupportMatrixTests`：计数 29→32、空 overlay 显式 false×3、3 条 light-only。
- **View** `TchRenderItemsTests`：阀门/法兰 1 点跳过；双线管 3 条折线注入；块内跳过。
- 门禁见 §8。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| valve ver / flange ver / doubleLine ver | ==5 | 0/4/6(255)（`Decode_UnsupportedVersion_FailClosed` ×3） |
| tbf | ==0 | 1/2/3（`Decode_TbfFlags_FailClosed` ×3） |
| d8/d10 | 有限 | NaN/±Inf（`Decode_NonFiniteHeaderDoubles_FailClosed` ×3） |
| EntityFields 类型 | 合法类型表 | 99（`Decode_InvalidEntityFieldType_FailClosed` ×3） |
| valve 句柄流 | 非空且前 3 句柄可读 | null/空/截断/未知 code（`Decode_NullEmptyOrMissingHandleStream_FailClosed`） |
| valve attachVer / attachSysType | 0..1 / 0 | 2/3/255；1/255 |
| valve point/dir | 有限 | NaN/±Inf（`Decode_NonFinitePointOrDir_FailClosed`） |
| valveVer | ==2 | 0/1/3/4/255（`Decode_ValveVersionUnsupported_FailClosed`） |
| valve 标量 `+1b8/+1b0/+1c0/+1c8/+1d8/+1d0` | 有限 ≥0 | NaN/Inf/负（`Decode_NonFiniteOrNegativeScalars_FailClosed`） |
| valve `+0x1a8` 水平标志 | 0（观测） | 1（`Decode_HorizontalFlagSet_FailClosed`） |
| valve quadrant | 0..3 | 4/5/255（`Decode_QuadrantOutOfRange_FailClosed`） |
| valve HasFlange(+0x1ac) | 0（观测） | 1（`Decode_HasFlangeSet_FailClosed`） |
| flange 句柄流（接口） | 非空且接口句柄可读 | null/空/截断/未知 code（`Decode_NullEmptyOrMissingHandleStream_FailClosed`） |
| flangeVer==2 层句柄 | 接口句柄后可读出层句柄（hardptr `+0x1b8`） | 层句柄缺失/截断（`Decode_FlangeVer2MissingOrTruncatedLayerHandle_FailClosed`）；flangeVer 0/1 不读层句柄（`Decode_LegacyFlangeVerWithoutLayerHandle_Accepted`） |
| flange SPEC_FITING | false / 缺省 | true（`Decode_SpecFitingTrue_FailClosed`） |
| flange 实体 double | 有限 | NaN（`Decode_NonFiniteEntityFieldDouble_FailClosed`） |
| flange nodeVer / nodeFlag150 | 0..1 / 0 | 2/3/255；1/255 |
| flange 接口数 | ==1 | 0/2/255（`Decode_InterfaceCountNotTerminal_FailClosed`） |
| flange ifVer | 0..2（>1 额外串） | 3/4/255 |
| flange 接口 (F8,F18,F1C,F20) | (0,1,0,0) | 1/9/255；0/2；1；1 |
| flange 接口 point/dir、loc | 有限 | NaN/±Inf（`Decode_NonFiniteInterfaceOrLocation_FailClosed`） |
| flange ownVer | 0/1 | 2/3/255 |
| flangeVer | 0..2 | 3/4/255 |
| doubleline protoVer / sysType / modelType / flowDir | 0..1 / 0 / 0 / 1 | 2/3/255；1/255；1；0/2 |
| doubleline start/end/labelPoint | 有限 | NaN/±Inf（`Decode_NonFinitePoints_FailClosed`） |
| doubleline 零长/竖直 | 距离≥1e-3 且（\|Δx\|≥0.01 或 \|Δy\|≥0.01） | 零长/双 0.005/0.001（`Decode_ZeroLengthOrVertical_FailClosed`） |
| doubleline bulge | \|bulge\|≤1e-12 | 0.5/NaN/Inf |
| doubleline flag1b8/1c8 | 0/0 | 1/1 |
| doubleline list1 / field210 / list2 | 0..1 / 0 / 0 | 2/255；10；1 |
| doubleline field268 | 有限 >0 | 0/-1/NaN/Inf |
| doubleline pipeVer | ==2 | 0/1/3/5/255 |
| doubleline radius/field2f8/dn/weight | 有限 ≥0 | 负/NaN/Inf |
| doubleline dnDimType | ==4（观测子集） | 0/7/255 |
| doubleline f338/f340 | 有限；裁剪分支（length>\|f340\| 且 >\|f338\| 且均>1e-3）拒绝 | NaN/±Inf；f338=100,f340=200（`Decode_GetHideCurve_NonTrimBoundaries_Accepted`） |
| doubleline oldDimType | 有限 | NaN/Inf |
| doubleline doubleVer | 0..2 | 3/4/255 |
| doubleline width / rate / flangeDn / flangeThick / spare | width>0 有限；rate/spare 有限；Dn/Thick 有限≥0 | 0/-1/NaN/Inf |
| doubleline flangeLinkType | 0/1 | 2/256 |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchPipeValveDecoder` / `TchPipeValveGeom` | 新增 Core 解码器与模型（legacy ver5；插入定位点 1 点折线；块引用披露） |
| `TchFlangeDecoder` / `TchFlangeGeom` / `TchFlangeInterfaceGeom` | 新增 Core 解码器与模型（legacy ver5；1 接口 terminal 定位点 1 点折线；terminal 线披露） |
| `TchDoubleLinePipeDecoder` / `TchDoubleLinePipeGeom` | 新增 Core 解码器与模型（legacy ver5；中心线 + ±Width/2 双线 3 条 2 点开放折线） |
| `TchOverlay` | 新增 `PipeValves`、`Flanges`、`DoubleLinePipes`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_PIPEVALVE`→`PipeValves`、`TCH_FLANGE`→`Flanges`、`TCH_DOUBLELINEPIPE`→`DoubleLinePipes`；阀门/法兰传 `HandleBytes` |
| `TchOverlayStore` | `tch-overlay.json` 加性 `pipeValves`、`flanges`、`doubleLinePipes`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 3 条登记（静态矩阵 29 → 32 条） |
| `TchSessionSupportMatrix` | 计入 `PipeValves`/`Flanges`/`DoubleLinePipes` |
| `TchRenderItems` | 双线管 3 条只读开放折线 `tch:{handle}:{i}`；阀门/法兰 1 点标记按 `<2` 点跳过；块内/纸面不渲染 |

## 7. 披露（未重建）

- 阀门 2D = block2d 块引用（块定义内容 + 插入比例/象限镜像 + 运行期 `GetPScale`/实体字段 `VALVE_ANGLE` 回退）；本解码器仅输出插入定位点 1 点标记并披露块引用几何未重建，不输出假块几何。
- 阀门 `HasFlange==1` 触发 `DrawFlange2d`、`+0x1a8==1` 走 `VALVE_ANGLE`、`quadrant>3`、attachVer/valveVer 加密流：fail-closed。
- 法兰 `DrawTerminal` 焊缝单线/法兰四线（邻接双线管 `GetShowWidth`、链路类型、运行期 PS 配置 `GetDoubleLinePipeShowDnType`、`FLANGE_SPACE`/`FLANGE_COLOR`/`WELDLINE_COLOR` 绘制颜色）：不重建，输出定位点标记并披露。
- 双线管断管缺口（`GetBrokenCurves` 邻接 `+0x1d0` 阀门投影/断口）、`DrawLabelText` 标签文本、`GetHideCurve` 子段裁剪、竖直管 `DrawVerPipe2d`、3D：fail-closed 或披露；`list1Count=1` 标本接受但断口不重建（几何为连续中心线+侧线）。
- 双线管宽度按 `+0x358`（PS 配置 ShowDnType 1/2 时原生改用 OuterDn / OuterDn−2×PIPE_THICK，不在载荷内）披露。
- 句柄流目标对象（块定义、邻接双线管、层）不解析/不建索引；仅阀门/法兰按读取序消费所需句柄值，尾随字节不消费。
- 类字节尾部残余位不消费（同既有 legacy 类）。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchPipeValveDecoder`、`TchFlangeDecoder`、`TchDoubleLinePipeDecoder`；`TchOverlay.PipeValves/Flanges/DoubleLinePipes`、侧车三字段、静态/会话矩阵点亮（29→32）、View 双线管 3 折线渲染；负向用例覆盖全部 fail-closed 分支。
- **标本实测**：arch-s3 TCH_PIPEVALVE 4/4、TCH_FLANGE 4/4、TCH_DOUBLELINEPIPE 2/2；arch-s1/s2、elec-tdbe-01/02 零分母。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5691 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1576、Data 1900/6 skip、View 933/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98；基线 47 跳过不变；较 Task 4a 的 5559 新增 132 例）。`git diff --check` 干净；变更 `.cs/.md` 全 LF；标本/`outputs/` 未入库。
- **残余**：同 §7。
