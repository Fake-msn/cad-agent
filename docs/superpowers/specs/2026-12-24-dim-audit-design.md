# 假尺寸审计（dim_audit）切片·设计 spec

**日期**：2026-12-24　**状态**：设计定稿待批准　**前置**：天正位流解码切片已合并（PR#62 / main 6723aa4）

## 0. 目标与范围

把 maiyulao-cad v11.7.0（MIT）的假尺寸审计移植进本产品，交付只读审计口：读图纸 → 构建归一化场景 → 尺寸适配（普通 DIMENSION + TCH_DIMENSION2 两类归一）→ 上游同源判据（**锚点吸附审计** + **链式闭合审计**）→ JSON 报告。业务直击监理/审图：抓「锚点落在可滑动基准上（假锚点）」「尺寸链断链/重叠」「标注数字与实测几何不符」。

**范围内**：`dim_audit.rs` 两类判据逐行忠实移植；场景切片（NormalizedScene 依赖子集 + rstar 查询语义最小等价物）；尺寸适配器（两类来源归一、按 handle 去重）；CLI 只读查看口 `archinfo dimaudit` + `archinfo extract` 增顶层 `dimAudit` 段；`TarchDecodedRecord` 增可选 `DimensionRun` 字段透出已解出的天正量测串。
**范围外**：DXF 尺寸提取（普通 DIMENSION 经 ACadSharp 读，DXF 能读则同路径自然成立、不额外保证；TCH 侧沿用 `tarchDecode: unavailable` 口径）；UI/报告渲染集成；结果回写/修复建议；尺寸容差自定义配置（沿用 ScaleContext 派生）；角度/半径/直径/坐标标注类型（上游口径仅 linear/aligned——非这两类**计数披露**不静默丢）。

**已定分叉**（用户裁定）：
- **交付面**：CLI + JSON 先行（`archinfo dimaudit <图纸>` → stdout JSON）。
- **尺寸源**：两类都做（普通 DIMENSION + TCH_DIMENSION2）。
- **场景底座**：方案 B —— 场景切片全量移植（按 dim_audit 依赖闭包取，不搬 render/tessellation），判据逐行忠实，不另造近似判据。

## 1. 架构与审计 session 口径

### 1.1 分层（依赖单向）

```
DWG 原件 ──┬─► [提取层A 普通 DIMENSION] 炸开件读 DIMENSION 实体（ACadSharp）
           └─► [提取层B TCH_DIMENSION2] 原图天正解码记录 TarchDecodedRecord.DimensionRun
                     │
                     ▼
             [尺寸适配层] DimGeomAdapter → DimGeomRecord[]（两类归一 + 按 handle 去重）
                     │
[场景层] 炸开件几何 + ②墙线 → NormalizedScene 子集（entities + entity_rtree）
                     │
                     ▼
             [审计层] DimAudit.RunDimGeomAudit（dim_audit.rs 逐行移植，消费 ScaleContext）
                     │  DimGeomAuditResult
                     ▼
             [CLI/消费] archinfo dimaudit → JSON；archinfo extract 增 dimAudit 段
```

- 审计层与场景层为纯函数（零 I/O、零 ACadSharp/DrawingSession 依赖；坐标输入即用）。
- 场景层不依赖 ACadSharp：提取/装配由 Data 层完成（与 TArch 分层同构）。

### 1.2 审计 session 口径（已定）

- **场景** = 炸开件几何 + ②墙线。
  - 炸开件几何：炸开后的全部可投影 2D 实体（LINE/LWPOLYLINE/ARC/CIRCLE 等，含炸开物化出的 TCH 展开几何）构建 `SceneEntity` 集；这是锚点吸附审计的「基准约束」来源。
  - ②墙线：archinfo 规则路由命中的墙层折线（`ArchInfoContext.Walked` 世界坐标折线）作为具名基准并入 scene（使 `nearestLayer` 带业务层名）。② 不可用（无 rules）时不阻断：仅用炸开件几何。
- **尺寸** = 原图 TCH 测量段 + 炸开件普通 DIMENSION，**按 handle 去重**（§3.4）。
- **空间/过滤**：`active_space` 沿用上游口径传模型空间名（scene 实体按 `space` 过滤）；`norm_bbox` 来自 CLI `--bbox`（可选，归一化布局坐标；缺省 None 同上游）。
- **容差**：全部经已移植的 `ScaleContext`（`MmOrRelDiag` 等，禁硬编码常量），与上游 `run_dim_geom_audit(..., scale_ctx)` 同参同义。`ScaleContext` 只吃 `$INSUNITS`+图幅跨度+文字高，与「图纸比例/注释比例」无关。
- **坐标、比例与块缩放**：审计全部在 CAD 单位内做几何比较，场景与尺寸同取炸开件 WCS（炸开就地把 INSERT 缩放烘焙进模型坐标）；图纸比例/注释/显示比例不参与距离。`DIMLFAC` 按上游乘入 `measured`/`shown`。未炸开的嵌套块内 DIMENSION 不入集（只读顶层 `doc.Entities`——宁可少收不引入块内比例误差）。炸开后非均匀缩放的圆弧会成为 `ELLIPSE`，场景按 `ProjectedArc`（非正交 u/v 轴）投影照常作约束，不因缺约束误报 orphaned。
- **session 行为**：同 `archinfo extract`/`tarch` 惯例——原件只读（SHA 记账，前后不变）、不落源侧 sidecar（dimaudit 的项目级 tarch 解码缓存见 §4.1）、脱敏输出（无绝对路径）。需要炸开时复用 extract 的「副本入项目 → 炸开」编排（含 `--no-explode` 语义不适用：dimaudit 必须炸开件才有普通 DIMENSION 与场景；炸开不可用按 §5 降级披露）。

## 2. 移植清单与忠实度策略（方案 B）

源基线：`outputs/maiyulao-cad-v1170`（tag v11.7.0 / e0c34b0）。**红线：只取 v11.7.0 树；v12/main 树是 AGPL 区，一行不取。**

| C# 落点（`src/CadAgent.Core/Cad/`） | 移植源（v11.7.0） | 职责 |
|---|---|---|
| `DimAudit/DimAuditModels.cs` | dim_audit.rs 结构体区 34–100 + 常量 29–30 | `DimGeomRecord`、`DimAnchorAnomaly`、`DimChainInterval`、`DimChainAnomaly`、`DimGeomAuditResult`；枚举 `DimAnchorKind`{AnchorSnapDrift,AnchorOrphaned}、`DimChainKind`{ChainGap,ChainOverlap,ChainSumMismatch}、`DimChainIntervalKind`{StartGap,InternalGap,EndGap,Overlap}、`DimSeverity`{High,Medium,Low}；上限 `MaxDimAnchorAnomalies=200`、`MaxDimChainAnomalies=100` |
| `DimAudit/DimAudit.cs` | dim_audit.rs 判据主体（`run_dim_geom_audit` 829、`audit_dim_anchors` 851 起、链式闭合与全部内部助手，至测试模块前） | 两类判据逐函数移植；含截断计数与排序语义 |
| `Scene/SceneEntity.cs` + `Scene/NormalizedScene.cs` | scene_ir/types.rs（1578 行中 dim_audit 依赖子集） | `SceneEntity`：`handle_hex`/`layer`/`space`/`etype`/`bbox`/`vertices`/`points`/`curve_segments`/`projected_arc`/`text`/`text_middle_point`/`closed`/`is_closed`/`nonplot_in_source`/`occluded_by_wipeout`；`NormalizedScene`：`entities` + `entity_rtree`（只取判据实际触达字段，按编译+测试锁闭包） |
| `Scene/PolyCurveSeg.cs` + `Scene/ProjectedArc.cs` | cad-kernel/src/transform.rs（730 行中 `PolyCurveSeg` 枚举与 `ProjectedArc` 及其被调用方法） | 段/弧投影表示 |
| `Scene/GeometryCore.cs` | geometry_core.rs 助手闭包：`dist_pt_seg`、`nearest_segment_point` 及其递归被调用助手 | 点-线段距离/最近点 |
| `Scene/AabbSpatialIndex.cs` | rstar 调用点语义（`AABB` 构造 + 查询集合，**不移植 rstar 本体**） | 最小 AABB 空间索引：批量载入、AABB 相交查询；语义与 rstar 调用点等价（测试对拍钉死，见 §5） |
| 复用 `Cad/ScaleContext.cs` | cad-kernel ScaleContext（已移植，401 绿） | 容差派生，不重造 |

**忠实度纪律**：
1. 判据逻辑逐函数对照移植（函数名保留上游名便于逐行审计），不做「语义近似」「简化合并」。
2. 所有阈值/容差从 `ScaleContext` 与上游常量派生；移植中发现的 bare 常量原样保留并注明上游出处。
3. 上游对 NaN 不 panic 的排序/比较语义（`total_cmp`）在 C# 侧用确定性等价实现（单测钉住 NaN 行为）。
4. 闭包边界以「`run_dim_geom_audit` 可编译 + 上游测试全绿」为准，不搬无关 scene 能力（渲染/贴图/rich_ir 一律不取）。

## 3. 尺寸适配器与 DimensionRun 记录层扩展

### 3.1 记录层扩展：`TarchDecodedRecord` 增可选 `DimensionRun`

天正解码已产出 TCH_DIMENSION2 量测串（`TchDimension2.ExtractRunInline/_Stream`），但现仅在内部 `TarchDecodedFields` 保留（`Measurements`/`MeasurementLabels`/`DirectionRad`/`DimlineOffset`/`ObjectScale`/`Start`/`DimensionRunUnavailableReason`）。本切片**在公共记录层增一个可选字段**透出：

- `TarchDecodedRecord` 增 `TchDimensionRunView? DimensionRun`（默认 null；**非 TCH_DIMENSION2 类记录为 null**；TCH_DIMENSION2 类记录恒非 null——量测串未解出时 `Measurements` 为空且 `UnavailableReason` 给出失败原因，不把失败原因吞成 null）。
- `TchDimensionRunView` 字段（全部来自已解出的 fields，不新增解码）：`AnchorX`、`AnchorY`（可空）、`DirectionRad`（可空）、`DimlineOffset`（可空）、`ObjectScale`（可空）、`ObjectScaleSource`（可空）、`Measurements`（段长数组，未解出为空）、`MeasurementLabels`（候选文本）、`UnavailableReason`（可空）。
- **既有输出面零变化**：`TarchJson.Project` 10 键投影与 `archinfo tarch` / extract `tarch` 段字节不变（DimensionRun 不进该投影）；`TarchDecodeStore` 旧侧车无此字段=null 容错读取；`ValidateRecords` 对 DimensionRun 做有限性校验（数值须有限，坏数据丢弃该字段并 warning，不拒整条）。
- 理由：dim_audit 需要原图 TCH 量测段作为尺寸源；把透出做在记录层，才能让适配器与测试不依赖 internal 类型（TArch 切片 R-3 已为记录层定过兼容纪律）。

### 3.2 普通 DIMENSION 适配（炸开件）

- 来源：炸开件中的线性/对齐 `Dimension` 实体（ACadSharp 读取，按 `space`/`layer` 取）。
- 映射 `DimGeomRecord`：`handle`、`layer`、`text_xy`（标注文本中点）、`defpoint1`、`defpoint2`、`dim_line_point`、`axis_u`（aligned=unit(defpoint2−defpoint1)；linear=按 rotation/oblique 方向）、`shown`（实体覆盖文本；无覆盖文本为样式格式化值，取不到则空串）、`measured_cad`（实体测量值）、`parsed_shown`（上游同源解析：`parse_dim_physical_value` 回退 `parse_first_number`，解析失败 null）。
- **入集过滤沿用上游口径**：动态约束层（`*LayerNameForDynamicConstraint`）、标准注释文本（`is_standard_dim_annotation`：EQ/TYP/REF/均分 等）、描述性/范围文本（`is_descriptive_or_range_dim`）不入审计集，计数披露（`skippedAnnotationText` + warning）。
- **非 linear/aligned 类型**（angular/radial/diameter/ordinate）不计入审计集，**计数披露**（`skippedNonLinear: n` + warning），不静默丢。

### 3.3 TCH_DIMENSION2 适配（原图解码记录 → DimGeomRecord[]）

- 来源：`TarchDecodedRecord` 中 DxfClass 为 TCH_DIMENSION2 且 `DimensionRun != null` 且 `Measurements` 非空的记录。**T8 路线史存档**（另一窗口路线，已被 §3.3.1 #65 closure 取代；现行实测见 §3.3.1）：5 个标本（s1/s2/s3/elec-01/elec-02）的 TCH_DIMENSION2 量测串全部未解出（s1 668 条 stream 全 `not_found`，s3 133 条 `decode-error`+3 条 `not_found`，elec-01 6 条失败；与上游黑盒 inspect `metadata_only` 一致）→ TCH 源端到端产出 0 条，属上游启发式提取器在标本 payload 族上的能力边界（非移植回归）；适配器路径以合成 `DimensionRun` 单测钉住（T2）。
- 一段 = 一条 `DimGeomRecord`：`axis_u=(cos DirectionRad, sin DirectionRad)`；第 i 段 `defpoint1 = anchor + axis_u·Σ_{j<i} Measurements[j]`、`defpoint2 = defpoint1 + axis_u·Measurements[i]`；`measured_cad = Measurements[i]`；`dim_line_point = anchor + normal·DimlineOffset`（normal=axis_u 法向；偏移或方向缺失时不臆造：缺方向→丢弃该记录+warning；缺偏移→dim_line_point 取 anchor）。
- `shown` 配对：`MeasurementLabels` 条数 == 段数且非空 → 逐段按序配对（上游文本序即标注序）；**不匹配不猜**，shown 置空串、`parsed_shown=null` + warning `dim2 标注文本与段数不匹配（{handle}）`——几何链审计仍生效，显示口径检查按上游「缺 parsed_shown 即跳过」语义自然降级。
- 非有限值（NaN/∞）的段丢弃 + warning，不拖累整条记录。
- `text_xy` 对 TCH 侧未解码（文本位置不在量测串内）：取该段 `dim_line_point` 沿线中点并向输出契约披露该语义（§4 注记），不标称「文本位置」。

### 3.3.1 加密路解码落地（2026-12-25 closure）

T8 之后天正 `TCH_DIMENSION2` 加密路已完成逆向并接入（`TchEncDim2Decoder`，Core）：
主数据流 + 文本流三流分离捕获 → 配对加密数值串解密（V8 `ver18=0x11` / V10 `ver18=0x12`）→
量测串/文本表（`flags & 4` 原文直读）解出，`TarchDecodeService` 用解出结果覆盖 `DimensionRun`。
实测（与 T8 口径同链，golden 按新实测重生成）：

| 标本 | TCH_DIMENSION2 条数 | 解出 | tarchDimension2（逐段展开） |
|---|---|---|---|
| arch-s1（AC1027 加密路 V8） | 668 | 668/668 | **2008** |
| arch-s2 / elec-tdbe-02 | 0 | — | 0 |
| arch-s3（AC1018 旧格式 V5） | 136 | 136/136 | **1060** |
| elec-tdbe-01（AC1018 旧格式 V5） | 6 | 6/6 | **25** |

- arch-s1 新实测：`dimensionCount=2020`（ordinary 12 + tarchDimension2 2008 − deduped 0）、
  `anchorTotal=835`（Truncated）、`chainTotal=926`（Truncated）、`warnings=21`
  （21 条 `dim2 标注文本与段数不匹配`：23 条带文本记录中仅 2 条标签数与段数相等）。
- arch-s3 新实测：`dimensionCount=1060`、`anchorTotal=653`（Truncated）、`chainTotal=99`（未截断）、
  `warnings=2`（原有 REGION 警告 + 659F 标注文本与段数不匹配）。
- elec-tdbe-01 新实测：`dimensionCount=25`、`anchorTotal=4`、`chainTotal=0`、`warnings=0`。
- 坐标帧：主数据流 origin 三点位在 AC1027 加密路流内顺序为 (Y, Z, X)（实测：与 exploded DXF 坐标集
  对拍，第 1 值 ∈ Y 值集 480/668、第 3 值 ∈ X 值集 367/668；按 `X=第3, Y=第1` 映射段端点精确命中
  DXF 坐标对）；AC1018 旧格式为标准 (X, Y, Z)。两路方向位均直接可作 `DirectionRad`。
- 披露：arch-s1/arch-s3 锚点异常量大（835/653，均截断）主要来自 TCH 尺寸锚点落在非原生几何上
  （TCH 自定义实体不在 ACadSharp 场景内）——为当前切片实测真相，是否后续补 TCH 几何入场景另议。
- 捕获口径：`RawBytes` 保持 R-9 金标基准不变；`ClassBytes` 为类专有数据起点起的原始字节
  （AC1027 加密路与 AC1018 V5 内联路均从这里解码）。

### 3.4 去重与合并

- 去重键：`handle`（规范化大写十六进制，与上游 handle 口径一致）。
- 冲突规则：**原图 TCH 记录优先**；炸开件普通 DIMENSION 若同 handle 已存在 TCH 记录 → 丢弃普通侧（两者 shown/measured 明显不一致时加 warning 披露）；无冲突的普通 DIMENSION 全收。
- 产出附带来源计数：`ordinary` / `tarchDimension2` / `deduped` / `skippedNonLinear`（进输出 JSON，便于对账）。

## 4. CLI 面与输出契约

### 4.1 命令

- `archinfo dimaudit <图纸路径> [--project <目录>] [--rules <yaml>] [--bbox x1,y1,x2,y2]`
  - 只读：原件 SHA 记账、前后核对不变；**源目录无副作用**（不落源侧 sidecar；项目级 tarch 解码缓存 `<project>/.cadagent/tarch-decoded.json` 与 extract 同口径——终审修订）；stdout JSON（脱敏：无绝对路径）。
  - `--rules` 可选（同 extract：默认规则 ← `<agentDir>/arch-rules.yaml` ← 显式文件），用于 ② 墙线层路由具名；缺省不阻断。
  - 流程：副本入项目 → 炸开（复用 extract 编排）→ 炸开件几何构建 scene + ②墙线并入 → 原图 TCH 解码记录（项目级 tarch 解码缓存，与 extract 同口径；源目录无副作用）→ 适配器归一去重 → `RunDimGeomAudit` → 输出。
  - exit：0 成功（含空结果/降级，如实以 JSON 披露）；1 缺文件/原件读失败/炸开工程失败到无法出 JSON。
- `archinfo extract <图纸> ...`：stdout 与 `arch-info.json` 增顶层 `"dimAudit"` 段（**既有键/键序/值字节不变**，同 TArch 切片 R1 输出面口径）；dimAudit 段与 `archinfo dimaudit` 同形。

### 4.2 输出 JSON（camelCase 键 + 枚举成员名串 + WhenWritingNull，与 `TarchJson.Opts` 同参）

```
{
  "status": "ok" | "degraded",
  "dimensionCount": N,
  "dimensionSources": { "ordinary": n1, "tarchDimension2": n2, "deduped": n3, "skippedNonLinear": n4, "skippedAnnotationText": n5 },
  "anchorTotal": n, "anchorTruncated": false, "anchorAnomalies": [ ... ],
  "chainTotal": n,  "chainTruncated": false,  "chainAnomalies": [ ... ],
  "warnings": [ ... ],
  "tarchDecode": null | "unavailable"
}
```

- `anchorAnomalies[]`（上游字段直映）：`handle`、`layer`、`x`、`y`、`shown`、`measuredCad`、`anchorWhich`（`"defpoint1"`|`"defpoint2"`）、`anchorPoint`、`axisDriftCad?`、`axisDriftMm?`、`nearestHandle?`、`nearestLayer?`、`kind`（`AnchorSnapDrift`|`AnchorOrphaned`）、`severity`（`High`|`Medium`|`Low`）。
- `chainAnomalies[]`：`totalHandle`、`totalLayer`、`x`、`y`、`totalShown`、`totalMeasuredCad`、`totalParsed?`、`subHandles`、`subShown`、`subSumMeasuredCad`、`subSumParsed?`、`geometricDiffCad`、`displayedDiff?`、`axisDeg`、`intervals[]`（`kind`=`StartGap`|`InternalGap`|`EndGap`|`Overlap`，`startXy`、`endXy`、`spanCad`）、`kind`（`ChainGap`|`ChainOverlap`|`ChainSumMismatch`）、`severity`（`High`|`Medium`）。
- 注记：TCH 来源的 `x`/`y` 为几何位置（§3.3 口径），输出契约不标称文本位置。
- 契约测试钉死键名、枚举串、截断标志与脱敏（无路径、无机器名）。

## 5. 错误处理、测试与验收

### 5.1 错误处理

- **空尺寸集**：`dimensionCount=0` + 空异常表 + warning `未提取到可审计尺寸（普通 DIMENSION 0、TCH_DIMENSION2 0）`；exit 0，如实空不报错。
- **截断**：上限 200/100 随处携带 `anchorTotal/anchorTruncated/chainTotal/chainTruncated`；截断时逐字披露总数与已列数，不静默。
- **单对象异常**：单条 DIMENSION / TCH 记录适配或审计抛错、非有限值 → 跳过该对象 + warning，不杀整批（计数与 warning 可对账）。
- **TCH 解码不可用**（非 DWG / 读失败）：TCH 源计数 0 + `"tarchDecode": "unavailable"` + warning；普通 DIMENSION 路径照常。
- **炸开不可用**（Acad 弹框/超时/不可用）：`status="degraded"` + warning 给原因（弹框文本上浮，同 extract 的 R-O 通道）；scene 退回原件可读几何（若有），**锚点审计跳过**（场景不完整，避免把缺失约束误报成 `AnchorOrphaned`）→ `anchorTotal=0`、`anchorAnomalies=[]` + warning `炸开不可用，场景几何不完整，锚点审计已跳过（链式闭合仍有效）`；链式闭合审计只依赖尺寸集，照常执行。
- **数值安全**：坐标/量测/偏移入审计前有限性检查；NaN 排序/比较按上游语义（单测钉）。

### 5.2 测试

1. **上游测试移植**：dim_audit.rs 内置 7 个 `#[test]` 逐条移植（同场景、同断言；含 1535–1542 对 `dim_anchor_anomalies`/`dim_chain_anomalies` 的断言）。
2. **rstar 语义等价钉**：`AabbSpatialIndex` 对拍暴力遍历（空集、单实体、同坐标平局、零长 bbox、边界包含闭区间、大集合随机）；查询集合相等 + 上游调用点依赖的 tie-break 复现。
3. **适配器单测**：两类映射逐字段；TCH 多段切分与累积；shown 配对（匹配/不匹配/空）；去重（同 handle 冲突 TCH 优先、警告、计数）；非有限丢弃；非线性 skipped 计数；炸开件普通 DIMENSION 的 short 文本为空串路径。
4. **记录层回归**：`TarchDecodedRecord.DimensionRun` 增字段后——`TarchJson.Project` 10 键投影字节恒等、`archinfo tarch` 输出不变、旧侧车兼容（无字段=null）、`ValidateRecords` 对坏 DimensionRun 丢弃+warning。
5. **端到端（语料口径沿用 `CorpusTestLocator` + `SkippableFact`：语料缺失跳过、在场必绿不 vacuous）**：三真图 s1/s2/s3 + elec-tdbe-01/02 跑 `archinfo dimaudit`；期望值一次性实测固化 `tests/fixtures/dim-audit-golden/`（计数/来源计数/抽样异常逐值断言；**实测锚点**（T8 路线史存档，另一窗口路线，已被 §3.3.1 #65 closure 取代；现行实测见 §3.3.1）：s1 12 维/0 锚/0 链、s2 50/10/2、s3 0、elec-01 0、elec-02 428/16/30，5 标本 `tarchDimension2` 均 0，守恒式 `dimensionCount == ordinary + tarchDimension2 − deduped` 全成立）；`archinfo extract` 增 `dimAudit` 段且既有键字节恒等（快照对拍）。
6. **门禁与纪律**：main 基线 4006/0/25；本切片合并前全量门禁绿（语料在场工作树口径，差异须解释）；变异自检红绿证（≥3 项：某容差改硬编码、去重失效、截断标志丢失）；合并前派 C# 测试 ISTQB 审查；ACadSharp IO 测试集合并行禁用沿用。

## 6. 批次切分（受控单任务批次，逐批门禁绿再下一批）

| 批 | 内容 | 验收 |
|---|---|---|
| T1 | 模型/枚举 + 普通 DIMENSION 提取（炸开件读） | 单测：线性/对齐映射、非线性 skipped 披露 |
| T2 | `TarchDecodedRecord.DimensionRun` + TCH_DIMENSION2 适配器 + 去重合并 | 单测（合成 DimensionRun）+ tarch 10 键投影回归（TCH 源在 T8 路线史存档中实测为 0，已被 §3.3.1 #65 closure 取代；见 §3.3/§3.3.1/§7） |
| T3 | 场景底座：SceneEntity 子集 + PolyCurveSeg/ProjectedArc + GeometryCore 助手闭包 + AabbSpatialIndex | 单测：距离/最近点对拍、索引对拍暴力 |
| T4 | 场景构建器：炸开件几何 → NormalizedScene；②墙线并入；space/bbox 过滤 | 单测 + 实测样本 scene 计数 |
| T5 | 锚点吸附审计移植 | 上游锚点测试全绿 |
| T6 | 链式闭合审计移植 | 上游链式测试全绿；全判据上游 7 测全绿 |
| T7 | CLI：`archinfo dimaudit` + extract `dimAudit` 段 + 输出契约 | CLI 测试：camelCase/枚举串/脱敏/截断/降级/exit code；extract 既有键恒等 |
| T8 | 端到端 golden + 语料（s1/s2/s3/elec）+ 回归 | 端到端全绿、门禁绿 |
| T9 | 收口：全量门禁 + 变异自检 + ISTQB 审查 + NOTICE/文档 | ISTQB 无阻断；合并前请合并指令 |

## 7. 风险披露

- **TCH_DIMENSION2 协议层不在本切片**：上游有 dimension_chain/标签裁决协议层；本切片取确定性配对（段数==标签数），不匹配如实披露不配对——宁可少报不造假。**T8 路线史存档**（另一窗口路线，已被 §3.3.1 #65 closure 取代；现行实测见 §3.3.1）：5 标本 TCH_DIMENSION2 量测串均未解出（上游 `TchDimension2` 启发式提取对标本 payload 族全数失败，见 §3.3）→ TCH 源端到端 0 条；后续若修上游提取器，重生成 golden 后该源自然生效（适配器与判据已焊好）。
- **坐标帧**（**T8 路线史存档**，另一窗口路线，已被 §3.3.1 #65 closure 取代；现行实测见 §3.3.1）：炸开件与原件同帧（炸开就地展开）为假设；T8 的 s1/s2/s3 实测（identity-override 口径）对账；若发现帧偏移/比例失配（如 object scale 参与），按实测如实处理并披露。
- **rstar 语义差异**：AABB 相交开闭区间与最近邻 tie-break 须对拍钉死；判据依赖的查询语义以对拍绿为准。
- **普通 DIMENSION 的 shown 文本**：ACadSharp 对尺寸文本覆盖/格式化能力有限；取不到 shown → `parsed_shown=null` → 显示口径检查自然跳过，几何口径照常，输出计数披露。
- **场景切片是最大成本**：闭包边界以编译+测试锁死，不搬无关能力；若 T3/T4 实测暴露额外依赖，如实扩闭包并记 ledger。
- **上游 dim_audit.rs 1961 行（含测试）体量大**：T5/T6 拆两批控风险；逐行对照，不「简化」。
- **上游 `audit_doc` 的示意图 regime 门不在本切片**：上游在整图尺寸标注比聚类判为示意图（schematic/diagram）时跳过几何审计；本切片不做该整图门，以适配层的标注文本过滤（标准注释/描述性文本）缓解；若真图实测出现示意图误报，如实披露、后续切片再议。
- **块缩放与多比例详图**：图纸比例/注释比例不影响审计（全在 WCS CAD 单位）；块缩放的影响已分流——非均匀缩放的圆弧炸开后成 `ELLIPSE`（已纳入场景投影）、未炸开的块内 DIMENSION 不入集（少收不误判）、`DIMLFAC` 按活动样式同乘（DSYLE XData 覆盖不解析）。双比例详图并存时链式审计靠同轴/平行带/包含 + `chain_line_tol` 聚类隔离（上游同口径），不跨比例误配。
- **坐标帧**：TCH 尺寸（原图解码）与炸开件几何的同帧假设由 T8 的 s1/s2/s3 实测对账（T8 路线史存档：TCH 量测串未解出，端到端 TCH 源 0 条，同帧问题待提取器修复后重验；已被 §3.3.1 #65 closure 取代；现行实测见 §3.3.1）；若发现帧/比例失配，按实测如实处理并披露，不硬对。

## 8. 许可合规

- dim_audit.rs / scene_ir 子集 / transform.rs / geometry_core.rs 移植：THIRD-PARTY-NOTICES.md 追加条目（源文件 → C# 落点逐项列明，v11.7.0 MIT / e0c34b0）。
- ScaleContext 已有 NOTICE 条目（复用不重加）。
- 取码基线恒 = v11.7.0（e0c34b0）；v12 树零接触。
