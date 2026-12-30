# TCH_SPACE 全局配置 / 句柄流 / 孔拓扑守卫 · Batch 19 spec

**日期**：2026-12-29　**状态**：已实现（closure 见 §7）　**前置**：Batch 18（TCH_SPACE 文本/孔/填充，提交 `ca38a89`）

## 0. 目标与范围

**目标**：补齐 Batch 18 披露的三项逆向/解码残余：
1. **全局 `TDbConfig`（`TCH_DBCONFIG`）**：解码非图元全局对象的房间显示方式（+0x34）与面积精度（+0x1f8），接入 `TchSpaceDecoder` 与 `TchOverlayDecoder`；真实标本的显示方式 19（仅面积 + `m²`）与精度 2 使房间文本行为从 Batch 18 的默认回退（1 / Name+Area / 无单位）修正为原生行为。
2. **硬指针句柄流对齐解析**：按 `TEntityBase`/`TEntityFields`/`TDbSpace` 原生读取顺序消费 `TchRawPayload.HandleBytes`，映射文本样式（+0x2b0）、软指针、填充图层（+0x370）、面积文本样式（+0x2d0）与 `TEntityFields` 类型 208 的 `房间面积图层`。
3. **孔拓扑守卫**：不重写私有 `TGRegion2D` 布尔库；以孔全部顶点严格位于外环内、孔边不与外环/其他孔相交或接触、孔之间不重叠/不包含为守卫条件；非法拓扑 fail-closed 返回 null。

**范围外**（按用户确认的 Batch 19 边界）：
- 非 SOLID 填充图案线：实体仅保存样式名/比例/角度，图案定义在外部/全局配置；当前 138 条 TCH_SPACE 标本 `HasHatch` 全 false 且样式 `SOLID`，无真实图案标本，等真实标本再补；`RenderKind.Hatch` 已支持 SOLID 实填与非 SOLID 边界。
- `TGRegion2D::SubtractBy` 私有布尔库不重写；孔布尔差集以 EvenOdd 挖岛等效，拓扑越界时守卫拒绝而非猜测结果。
- 句柄流只映射空间直接引用的样式/图层句柄；不解析样式/图层对象内部定义。

## 1. 分母与配置实测

| 标本 | TCH_DBCONFIG | 版本 | 房间显示方式（+0x34） | 面积精度（+0x1f8） | TCH_SPACE | 房间文本 |
|---|---|---|---|---|---|---|
| arch-s1 | 1 个 | 11（R2010，文本流存串） | 19（0x13：面积 + 单位，无名称/编号） | 2 | 10 | 10（每房间仅 Area，如 `5.75m²`） |
| arch-s3 | 1 个 | 8（legacy 内联串） | 19 | 2 | 128 | 128（每房间仅 Area，如 `143.68m²`） |
| elec-tdbe-01 | 1 个 | 11 | 1 | 2 | 0 | 0 |

**对 Batch 18 实测的修正**：Batch 18 在无全局配置时回退显示方式 1，得出 276 条 Name+Area 文本与无单位面积；接入真实配置后，arch-s1/arch-s3 显示方式为 19，实际每房间只生成 1 条 Area 文本（`m²` 单位），文本数量 276 → 138。位置示例：
- 51B：`AreaText="5.75m²"`，仅 Area 文本，`y=170935.6770668134`（`ly + 0.5×175`，纯面积分支符号与名称分支相反），`h=175`；句柄 `TextStyle=0x51E`、`HatchLayer=0x51F`、`AreaTextStyle=0x51E`、`AreaLayer=null`。
- 17C0：`AreaText="143.68m²"`，仅 Area 文本，`y=-290651.3249673182`（`ly + 0.5×245`），`h=245`；句柄 `TextStyle=0xF43`、`HatchLayer=0xF44`、`AreaTextStyle=0xF43`、`AreaLayer=null`。

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 TDbConfig（`TDbConfig::dwgInFields` @0x1c246800）

- `GetDwgGlobal` @0x1c245b00 在 NOD 字典查找 `TCH_DBCONFIG` 对象；`GetSpaceDispMode` @0x1c034d30 返回 +0x34；`GetSpaceAreaPrecision` @0x1c081a10 返回 +0x1f8；`GetDwgGlobal` 为空时回退显示方式 1、精度 2。
- 解码布局（版本 4..11 接受；版本 <4/≥12 fail-closed 返回 null）：version u8 → 2 doubles → BitShort → u8×2 → 显示方式 u8（+0x34）→ u8；v<7 直接返回精度 2；v≥7 继续 2 doubles、u8×2、BitLong、2 doubles、12 串 + 12 doubles、4 串 + 2 doubles、2 串 + 2 doubles、8 个 1-bit bool（+0x160..17c）、8 个 BitShort、double（+0x1f0）、精度 u8（≤8，否则 fail-closed）。
- 串来源：若捕获到文本流（R2010 非图元对象有独立文本流）用 UTF-16 读串；否则在主流内联 ANSI。
- 实测三标本的 8 个 +0x160..17c 字段均为 1-bit bool（非 32 位整数）；精度均为 2；显示方式为 19/19/1。

### 2.2 硬指针句柄流

- `TchRawPayload.HandleBytes` 保存 DWG 句柄引用序列：首字节 `form = code<<4 | counter`，后跟 counter 个大端句柄字节；`code<=5` 直接绝对句柄（0xA 同绝对，0xC 相对参考按 0 处理）；`TchHandleReader` 按此解析，越界/非法 code 返回 null。
- ACadSharp 捕获修正：R2010+ 图元句柄段起点使用公共实体句柄消费后的 `_handlesReader.PositionInBits()`（原固定 `_handleSectionOffset` 会错位）；新增非图元 TCH/TDB 对象捕获（`TchRawPayloadCapture.Objects`，`DwgReader.TchObjects`），按 common data 后位置捕获 raw/class/text/handle。
- `TDbSpace` 句柄消费顺序：
  - `TEntityBase` 头部 `tbf` 位：stream（ver>6）bit1 计数原始值存 `n+5`，bit2 存 `n+3`，实际指针数需减偏移；标本 tbf=1 且计数值 5 → 0 个头部句柄。
  - `TEntityFields` 解析期间类型 208（硬指针）立即消费一个句柄，`房间面积图层` 映射到 `AreaLayerHandle`。
  - legacy own4..7：样式硬指针（+0x2b0）→ `nSoft` 个软指针 → 填充图层硬指针（+0x370）→ own7 面积样式硬指针（+0x2d0；own<7 复制样式句柄）。
  - stream own8..9：样式硬指针 → `nSoft` 个软指针 → 填充图层硬指针 → 面积样式硬指针（位于扣除面积与面积文本高之间）。

### 2.3 孔拓扑守卫

- 原生 `GetSubtractPolyByHoles` @0x1c31d150 逐孔经 `IsInBoundaryRange`（面积差 <1.0）后调用 `TchSubExport::Subtract`/`TGRegion2D::SubtractBy`，仅在结果为单块时替换外环。本实现不重写该布尔库，以守卫 + EvenOdd 等效：
  - 每个孔顶点数 ≥3 且全部严格位于外环内（不允许落在边上）；
  - 孔边与外环边不相交/不相切；
  - 孔与孔边不相交、任一孔首点不严格位于另一孔内（拒绝重叠与包含）；
  - 浮点容差 `eps = 1e-9 × maxAbs`；任一条件不满足返回 null。

## 3. 实现设计

- **Core 新增 `TchConfigDecoder`**：`TchGlobalConfig(Version, RoomDisplayFlag, AreaPrecision)` + `Default=(0,1,2)`；`Decode(main, textStream)` 返回 null 表示无效/截断/版本不支持/精度 >8。
- **Core 新增 `TchHandleReader`**：从 `HandleBytes` 顺序读取句柄引用，错位/越界返回 null。
- **Core `TchSpaceDecoder`**：
  - `Decode(main, textStream, config=null, handleStream=null)`；解析句柄并在 `TchSpaceGeom` 新增 `TextStyleHandle/HatchLayerHandle/AreaTextStyleHandle/AreaLayerHandle`；句柄流存在但不足/非法时 fail-closed。
  - 配置优先：显示方式字段仅在 `DisplayMode==0` 时覆盖，否则用 `config.RoomDisplayFlag`（缺省 1）；面积精度取 `config.AreaPrecision`（缺省 2）；`HasHatch` 与面积公式沿用 Batch 18。
  - 纯面积分支（`!IsDimName && !IsDimCode`）偏移改为 `dy = -AreaDistRatio × areaHeight`（与名称分支符号相反），与 `DrawTextInExplode` 原生减法一致。
  - stream `tbf` 头部计数偏移修正为 bit1 `n+5`、bit2 `n+3`。
  - 孔拓扑守卫接入 `Build`，非法返回 null。
- **Data**：
  - `DrawingSession.LoadDwg` 遍历 `reader.TchObjects`，解码 `TCH_DBCONFIG` 并通过 `TchOverlayDecoder.Decode(items, doc, config)` 注入。
  - `TchOverlayDecoder` 传递 `HandleBytes` 与配置；解析 `HatchLayerHandle`/`AreaLayerHandle` 到图层名；房间文本 Area 使用 areaLayer，其余沿用实体图层。
  - `TchGeomRecord`/`TchOverlayStore.WallDto` 加性新增可选 `HatchLayer`（旧侧车缺省兼容）。
- **View**：`TchRenderItems` 的 Hatch 记录优先使用 `HatchLayer ?? 实体图层`。
- **ACadSharp**：`TchRawPayloadCapture.Objects`/`AddObject`；`DwgReader.TchObjects`；`DwgObjectReader` 捕获非图元 TCH/TDB 对象及修正 R2010+ 图元句柄起点。

## 4. 验收与测试

- **Core 新增 `TchConfigDecoderTests`（6 例）**：v11 内联串、v11 文本流串、v8 精度 0、v4 默认精度 2、null/空/版本 3/12/精度 9/截断 fail-closed、Default 回退值。
- **Core `TchSpaceDecoderTests` 新增 11 例（共 44 例）**：配置 19 纯面积单文本 `5.75m²` 与正偏移、精度 3 格式化、字段显示覆盖配置、legacy 句柄流样式/软指针/填充图层/面积图层、legacy own7 面积样式、stream 字段面积图层+样式+填充+面积样式、截断句柄 fail-closed、孔在环外/相切/相交/重叠/嵌套 fail-closed、合法离散双孔通过。
- **Data `TchSpaceSpecimenTests` 更新（4 例）**：Scan 解码全局配置并传配置与句柄流；arch-s1 10/10、10 条 Area 文本 `5.75m²`、句柄 0x51E/0x51F/0x51E、配置 v11/19/2；arch-s3 128/128、128 条 Area 文本 `143.68m²`、句柄 0xF43/0xF44/0xF43、配置 v8/19/2；新增 elec-tdbe-01 配置 v11/1/2 断言。
- **Data 合成新增**：`Decode_SpaceV5_GlobalConfigAreaOnlyFlag_ProducesAreaTextWithUnit`（配置 19 单 Area `0.00m²`、y=322.5）。
- **Data 存储/View**：`SaveThenLoad_RoundTripsSpaceHatchMetadata` 增 `HatchLayer` 往返；`Build_SpaceHatchInjectedAsHatchItem_WithHoleSeparatorAndBlockSkipped` 断言 HatchLayer 覆盖图层。
- 全量门禁见 §7 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchGlobalConfig` / `TchConfigDecoder` | 新增；`Default=(0,1,2)` |
| `TchHandleReader` | 新增 internal |
| `TchSpaceDecoder.Decode` | 签名增加可选 `config`、`handleStream`；旧调用兼容 |
| `TchSpaceGeom` | 新增 4 个句柄属性、`AreaLayerHandle`；文本生成行为按真实配置修正 |
| `TchOverlayDecoder.Decode` | 签名增加可选 `config`；旧调用兼容 |
| `TchGeomRecord` / `WallDto` | 新增可选 `HatchLayer`；旧侧车兼容 |
| `TchRenderItems` | Hatch 图层优先 `HatchLayer` |
| ACadSharp | 非图元 TCH/TDB 对象捕获与 R2010+ 句柄起点修正；不改公共 API |
| 房间文本数量 | 真实标本配置 19 下从 276 修正为 138（纯面积 + `m²`） |

## 6. 残余与披露

- 非 SOLID 填充图案线：无真实图案标本，等待样本后另批；当前 `RenderKind.Hatch` 对非 SOLID 仅边界。
- `TGRegion2D` 私有布尔库未重写：守卫拒绝越界拓扑并 fail-closed，不声明与商业布尔库逐点一致。
- 句柄流仅映射直接引用，不解析样式/图层对象内容。
- legacy 版本 <4 全局配置无标本，fail-closed 由上层回退默认 1/2。

## 7. Closure（2026-12-29 实测）

- **Batch 19 交付**：`TchConfigDecoder`（TDbConfig 全局显示方式/精度）、`TchHandleReader` + `TchSpaceDecoder` 句柄流对齐解析、孔拓扑守卫、纯面积文本符号修正与 stream `tbf` 计数修正；ACadSharp 非图元对象捕获；Data 配置注入与 `HatchLayer` 持久化/渲染图层覆盖。
- **标本实测**：arch-s1 配置 v11 显示 19 精度 2、10/10 空间解出、10 条纯面积文本；arch-s3 配置 v8 显示 19 精度 2、128/128、128 条纯面积文本；elec-tdbe-01 配置 v11 显示 1 精度 2、0 空间。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5172 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1147、Data 1820、View 923、Cli 615、Acad 209、Zwcad 16、Acceptance 194、PerfBaseline 98、TArchBridge 76、Llm 43、Report 31；相比 Batch 18 的 5153 新增 19 例：Core 空间解码 +11、配置解码 +6、Data 合成配置 +1、标本配置 +1；临时探针已删）。
- **残余**：同 §6，按用户确认的 Batch 19 边界保留。
