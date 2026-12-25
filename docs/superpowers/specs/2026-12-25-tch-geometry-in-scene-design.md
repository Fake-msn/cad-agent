# TCH 几何入场景（tch_geometry_in_scene）切片·设计 spec

**日期**：2026-12-25　**状态**：已收口（见 §7 closure）　**前置**：PR #65（TCH_DIMENSION2 两代结构化解码，待合）；dim-audit 切片（PR #63 已合）

## 0. 目标与范围

**痛点**：`archinfo dimaudit` 在真实天正图纸上锚点/链异常量偏大——arch-s1 实测 835 锚点 / 926 链（均截断），真炸开件场景实测 646 / 945。根因不是判据错，而是**场景（NormalizedScene）缺了 TCH 自有几何 / 块内几何**，TCH 尺寸锚点无约束可吸。

**目标**：
1. 让 dim-audit 的 `NormalizedScene` 覆盖 TCH 自有几何与 INSERT 块内几何（含变换），把「TCH 尺寸锚点落在场景外」造成的假孤立/假断链压下来；
2. 让 **headless（identity，无 AutoCAD 炸开）** 与 **真炸开件** 两条链的场景口径一致；
3. 把 TCH 记录的空间归属（模型空间 vs 块定义内）补对，块内局部坐标不再被当世界坐标审计。

**范围内**：T1 归因定位；T2 块内 TCH 实体归属修正；T3 场景块展开；T4 原生解码 TCH 实体几何并入场景；T5 坐标帧/锚点语义核对 + golden 重生成 + 收口。

**范围外**：编辑/回写；UI/报告渲染；非几何 TCH 字段的全量语义化；块内 TCH 尺寸按 INSERT 多实例展开入审计（本切片先「排除 + 计数披露」，留后续按需另开）；普通 DIMENSION 提取口径变更。

**已定分叉（用户 2026-12-25 作答）**：四项全选——「锚点对不上先查因（T1 先行）+ 炸开/块内几何入场景 + 原生解码 TCH 实体几何 + 块内 TCH 实体归属修正」，以 arch-s1 835 锚点 / 926 链偏大（TCH 自定义尺寸锚点落在非原生几何上）为靶子。

## 1. 现状实测（设计依据，可复现）

### 1.1 两条场景链的审计结果（arch-s1）

生成链：`DrawingSession.Load(副本) + TarchDecodeService.DecodeFile(原件) → DimAuditService.Run(..., ArchRuleSet.Empty, null, "ok", false, [])`。

| 场景来源 | 实体量 | dimCount | 来源 (ord, tarch, dedupe) | anchorTotal | chainTotal |
|---|---|---|---|---|---|
| 原件（identity-override，golden 口径） | 4,991 | 2020 | (12, 2008, 0) | **835**（截断） | **926**（截断） |
| 真炸开件（`outputs/archinfo-acceptance/s1/...exploded.dwg`） | 130,864（LINE 118,037 等） | 2008 | (0, 2008, 0) | **646**（截断） | **945**（截断） |

→ 真炸开把 TCH 展开成原生几何后，锚点只降 835→646，主因并不止「没炸开」。

### 1.2 TCH 解码记录的几何形态（arch-s1，2287 条）

- 带 `PointTriples` 的记录 1,013 条，仅限：`TCH_DIMENSION2` 668、`TCH_TEXT` 231、`TCH_OPENING` 59、`TCH_DRAWINGNAME` 32、`TCH_SPACE` 10、`TCH_EQUIPMENT` 10、`TCH_MULTILEADER` 3。
- **无任何几何**：`TCH_WALL` 305、`TCH_ELEVATION` 320、`TCH_CURTAIN_WALL` 57、`TCH_COLUMN` 46、`TCH_AXIS_LABEL` 20、`TCH_ARROW` 142 等。

### 1.3 块内 TCH 实体（块局部坐标被误当世界坐标）

- 166 个块中，`R54QA3H5` 块定义内嵌有 8 条 `TCH_DIMENSION2`（handle `1D4F,1D50,1D51,1D52,1D54,1D55,1D56,1D57`；该块原生实体 handle `1D48..1D4E` 后跳空 `1D4F..1D57` 再续 `1D58`，可对号）。
- 实测 1D4F 解码锚点 `(343128.9, -225558.2)` 正是块内 LINE `1D48`/`1D49` 的端点（**块局部坐标**）；该块在模型空间以 `(-151416.64, 82325.55)` / `(-151416.64, 68361.67)` 两处 INSERT（scale=1）插入，世界坐标在另一处。
- 现 audit 按世界坐标审计这批记录 → 必然孤立/错链（排序后孤立锚点样本头部即 `1D4F/1D50/1D51/1D52`）。

### 1.4 锚点坐标与图面几何对不上（T1 待查因）

- 例 318D（层 `PUB_DIM`）：解码 `anchor=(-431434.9513, 20512.1001)`、`dir=π`、`offset=9.2481`、segments `[1060,1500,1500,1060,1280×5]`；数值自洽，但 exploded 模型空间**负 x 区域无任何实体**，同 y 带（`20512~20513`）的真几何在 `x≈+432510 / +433994` 一侧。
- 说明部分锚点存在**坐标帧 / 锚点语义**层面的问题，不是"往场景里加几何"能解决的；需要 T1 逐条归因。

### 1.5 块展开单独做的收益（探针，非结论）

- 用 `BlockWalker`（含嵌套块变换）走出 324,764 条线段；截断后的 200 条孤立锚点里，落在块几何 1 / 5 / 25 / 100 单位内的仅 0 / 0 / 2 / 6 条（194 条 >100）。
- 单独做「块展开」收益有限——必须与 T1 归因、T2 归属、T4 TCH 原生几何合起来看。

## 2. 设计（按阶段推进，T1 先行，有决策门）

```
原件 DWG ──┬─► TarchDecodeService（现有）+ 空间归属（T2）
           │        └─► TCH 几何解码（T4：TCH_WALL/COLUMN/…）──┐
           ├─► SceneBuilder（现有 native 类型）
           │        ├─► + INSERT 块展开（T3，Affine 变换）       ├─► NormalizedScene
           │        └─► + TCH 原生几何注入（T4）                 │
           └─► DimAuditService.Run（现有）◄──────────────────────┘
                     └─► T5 坐标帧/锚点语义修正 + golden 重生成 + 收口
```

### 2.1 T1 归因定位（先行，产出实测清单）

- 诊断（测试/harness 或一次性工具，结论归档 `outputs/tch-geom-scene/`）把 5 标本的每条锚点异常归入互斥类别：
  1. `block-local`：记录属于块定义内（T2 元数据/块区间实测）；
  2. `scene-missing`：场景无对应 TCH 几何（原图 identity 无炸开）；
  3. `frame-mismatch`：锚点参数自洽但坐标/语义与图面几何对不上（如 §1.4）；
  4. `genuine`：真孤立/真假锚点。
- 同时核对真炸开件场景的 `block-local`（块内 dim 是否仍在 exploded 中）与 `frame-mismatch` 占比。
- **验收**：5 标本 `anchorTotal` == 四类计数之和（逐条可追）；给出各类占比与处置结论（哪些由 T2/T3/T4 消、哪些需 T5 修帧/语义）；据此确认 T4 的类优先级。
- 若 T1 证明「场景缺 TCH 墙/柱几何」确为主因，T4 全力投入；否则如实缩减 T4 范围。

### 2.2 T2 块内 TCH 实体归属修正

- **捕获上下文**：ACadSharp 捕获补丁在 `captureTchPayload` 时记录载荷所属空间（Model / Paper / 块记录 handle+名）→ `TchRawPayload` 增 `BlockHandle`（或等价字段；模型空间为 null）。
- **记录层**：`TarchDecodedRecord` 增可选空间归属字段（`null`=模型空间兼容旧侧车；块内=块名/句柄）；**10 键查看口投影不变**（`TarchRecordView` 不加键）；侧车旧文件无字段=null 容错。
- **审计层**：`DimGeomAdapter.AdaptTarch` 只收模型空间 TCH_DIMENSION2；块内记录**排除**并加确定性 warning 披露（`块内 TCH_DIMENSION2 已排除: n 条`），不静默吞。块内 dim 的「按 INSERT 变换展开」不在本切片（范围外）。
- **验收**：`R54QA3H5` 的 8 条 dim2 不再产生世界坐标锚点异常；warning 计数=8；其余 4 标本核对无块内 dim（若实测有，同口径处理并披露）；golden 随 T5 重生成。

### 2.3 T3 场景块展开（INSERT → NormalizedScene）

- `SceneBuilder` 支持 `Insert` 展开：按 `Affine.InsertAffine` 逐层叠加变换（平移/旋转/缩放/基点；嵌套块递归，环守卫=块名访问栈，深度上限如 32）。
- 块内支持类型沿用现有集合：`LINE / LWPOLYLINE / POLYLINE2D（含 bulge 弧）/ ARC / CIRCLE / ELLIPSE / POINT / SOLID / 3DFACE`。
- 变换语义：点/顶点施加刚体+缩放仿射；圆/弧/椭圆（含 bulge 弧）按 `ProjectedArc` 的 `(center, u, v)` 基向量变换（非均匀缩放下自然成椭圆）；镜像（行列式<0）时扫掠方向/绕向随变换校正。
- 句柄路径：块内实体 `HandleHex = "{insertHandle}:{i}"`（或与 BlockWalker 同 convention，避免与顶层句柄撞键）；层名按 R-9 规则路由；块内标注/非几何实体静默跳过，不支持类型并入既有 skipped 计数 warning。
- **验收**：单测钉死平移 / 旋转 / 均匀缩放 / 非均匀缩放（弧→椭圆）/ 嵌套 / 环守卫 / 退化空实体；s1 实测披露新增 scene 实体数与 dim-audit 前后对比。

### 2.4 T4 原生解码 TCH 实体几何 → 场景

- **优先级（按 arch-s1 数量与锚点靶子）**：`TCH_WALL`(305) → `TCH_COLUMN`(46) → `TCH_CURTAIN_WALL`(57) → `TCH_OPENING`(63) → `TCH_AXIS_LABEL`(20)。
- **方法**：沿用 TCH_DIMENSION2 的逆向路径——Ghidra 反编译各类 `dwgInFields`/own 层字段（AC1027 V8/V10 加密路 + AC1018 V5 内联路，按 dim2 已有两代架构）；解出几何（墙基线/双线/轮廓多段线/Bulge/点列等）。
- **落点**：
  - Core `Cad/Tarch/`：逐类解码器（如 `TchWallGeomDecoder`），输出 `TchGeomRecord(Handle, Class, Layer, Polylines/Segments/Arcs)`；
  - Data：`SceneBuilder` 消费 TCH 几何 → `SceneEntity`（`EType` 标 `TCH_<CLASS>`，`Layer`=载荷层名，`HandleHex="tch:{handle}"`），与原生/块展开实体同入场景；
  - 不改 `TarchRecordView` 10 键投影（几何字段不进 10 键）；需要查看口/侧车透出时另加可选字段（旧侧车容错）。
- **逐类门禁**：每类独立验收——标本解出率（arch-s1 该数 / 全量直方图）、几何与图面/DXF 对拍样本、注入场景后 dim-audit `anchorTotal/chainTotal` 实测对比；**解不动的类如实停损披露、不入场景**（不阻塞已得类）。
- **重复几何**：真炸开件场景已含 TCH 炸开几何 + 原生注入几何可能并存——几何冗余不影响吸附判据，但必须在验收表里列出「identity + TCH 注入」与「真炸开」两口径的 `anchor/chain` 对比与差异说明。
- **验收**：至少 `TCH_WALL` 解出并注入后 arch-s1 identity 口径锚点/链异常实测下降（数值如实记录）；其余类按门禁推进或停损披露。

### 2.5 T5 坐标帧 / 锚点语义核对 + golden 重生成 + 收口

- 按 T1 结论：若为解码帧错误（如某批记录坐标系/符号问题）修 `TchEncDim2Decoder` / `TchDim2V5Decoder` 的映射并补单测；若为锚点语义（如 origin 非测量段起点）调整适配口径并在 spec 披露。
- 重生成 5 份 `tests/fixtures/dim-audit-golden/*.json`（同生成链，实测不手改）；同步 `ExpectedTarchDimension2`、`dimensionSources` 守恒与样本断言。
- 补单测：块内 TCH 排除（合成侧车/记录）、SceneBuilder 块展开、TCH 几何解码（合成+真实标本）、TCH 几何注入场景。
- 文档：本 spec 回填 closure 实测表（每标本 before/after `anchorTotal/chainTotal`、TCH 几何注入计数、块内排除计数）。
- 收口门禁：Core/Data/CLI 相关全量；合并前 ISTQB 审查；按 `docs/superpowers/plans/2026-12-25-tch-geometry-in-scene.md` 分批绿。

## 3. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchRawPayload` | 增可选空间归属字段（ACadSharp 捕获补丁；旧调用默认 null） |
| `TarchDecodedRecord` | 增可选空间归属字段；`TarchJson.Project` 10 键不变；旧侧车缺字段=null 容错 |
| dim-audit `dimensionSources` | 不改 5 字段结构；块内排除走 `warnings` 披露计数（不新增 JSON 键） |
| dim-audit `warnings` | 新增两类确定性披露：块内 dim 排除 n 条；TCH 几何注入/解码失败统计 |
| `SceneBuilder` | 签名增可选 TCH 几何入参（默认空 = 既有行为）；块展开默认开启（T3 后如影响既有测试仅 golden 重生成） |
| golden | 5 份 dim-audit golden 按最终实测重生成；`ExpectedTarchDimension2` 同步 |

## 4. 风险与兜底

- **T4 每类逆向工作量不确定**：按类设门禁与停损，解不出的类如实披露；不为了凑数放宽解码校验。
- **块展开可能引入新几何噪声**：只收既有支持实体类型；非均匀缩放下按 `ProjectedArc` 基向量变换；环/深度守卫防炸内存。
- **真炸开 vs identity 两口径差异**：验收表并列两种场景的 before/after 数字；不以单一口径宣称"修好"。
- **golden 数字大幅变化**：全部按新实测量测重生成、不手改；变更在 PR 说明中列出。
- **块内 dim 排除可能少报**：依「宁可少报不造假」口径先排除+披露；后续如需按 INSERT 变换展开另开切片。

## 5. 批次切分

| 批 | 内容 | 验收 |
|---|---|---|
| T1 | 归因定位（诊断工具 + 归因清单） | 5 标本异常全量归类、计数守恒、结论表归档；T4 优先级确认 |
| T2 | 块内 TCH 实体归属（捕获元数据 + 记录层 + audit 排除披露） | 8 条块内 dim2 不再入世界审计 + warning；单测 |
| T3 | SceneBuilder INSERT 块展开（仿射/嵌套/弧） | 单测（平移/旋转/缩放/非均匀/嵌套/环）；s1 实测计数披露 |
| T4 | 原生 TCH 几何解码逐类（TCH_WALL → …）；注入场景 | 每类解出率 + 注入后 dim-audit 前后对比；停损披露 |
| T5 | 坐标帧/语义修正（按 T1）+ golden 重生成 + 收口 | 5 golden 重生成；Core/Data/CLI 门禁绿；ISTQB 无阻断 |

## 6. 验收与测试策略

- **T1 定位**：一次性诊断（产出归档，不入库）；归因表可对每条 handle 复核。
- **单测**：T2 归属（合成 payload/record）；T3 块展开（合成 INSERT + 嵌套 + 非均匀弧）；T4 各类解码（合成 + 真实标本解出率）；T5 注入后适配/排除口径。
- **e2e/golden**：5 标本 `DimAuditGolden` 重生成后逐值断言；`archinfo dimaudit` CLI 标本测同链对拍。
- **口径对比表（最终 spec closure 必填）**：每标本 identity / 真炸开件 / identity+TCH 注入 三种场景的 `anchorTotal / chainTotal / warnings` 与块内排除数。

## 7. closure 实测表（2026-12-25）

收口口径：Tasks 1–7 完成、Task 8 停损、Task 9（T5）收口。全部数字来自 `[GEN]` / 实测运行（未手改 golden）；
golden 终态见 `tests/fixtures/dim-audit-golden/*.json`（`ExpectedTarchDimension2` = 1746 / 0 / 903 / 25 / 0）。

### 7.1 逐标本演进（anchorTotal / chainTotal，identity-override golden 口径）

| 标本 | 基线（T2/T3 前 `1651c24`） | T2c 块内 dim 排除（Task 4 `5575c3c`） | T3 INSERT 块展开（Task 5 `49d1b1a`） | T4 TCH_WALL 注入（Task 7c `54579ae`） | 终态 golden |
|---|---|---|---|---|---|
| arch-s1 | 835 / 926 | 311 / 926 | 0 / 128 | 0 / 128 | **0 / 128** |
| arch-s2 | 10 / 2 | 10 / 2 | 0 / 1 | 0 / 1 | **0 / 1** |
| arch-s3 | 653 / 99 | 556 / 45 | 0 / 0 | 0 / 0 | **0 / 0** |
| elec-tdbe-01 | 4 / 0 | 4 / 0 | 1 / 0 | **0 / 0** | **0 / 0** |
| elec-tdbe-02 | 16 / 30 | 16 / 30 | 1 / 30 | 1 / 30 | **1 / 30** |

### 7.2 块内 TCH_DIMENSION2 排除（T2/T2c，`DimGeomAdapter.AdaptTarch`）

排除条数按 `dimensionCount` / `dimensionSources.tarchDimension2` 实测差计（`deduped`/`skippedNonLinear`/`skippedAnnotationText` 未变）：

| 标本 | dimensionCount | tarchDimension2 | 排除条数 | anchor 变化 |
|---|---|---|---|---|
| arch-s1 | 2020 → 1758 | 2008 → 1746 | 262 | 835 → 311 |
| arch-s3 | 1060 → 903 | 1060 → 903 | 157 | 653 → 556 |
| arch-s2 / elec-tdbe-01 / elec-tdbe-02 | 不变 | 不变 | 0 | 不变 |

- 排除走 `warnings` 披露（`块内/非模型空间 TCH_DIMENSION2 已排除: n 条`，n>0 才发），不改 `dimensionSources` 5 字段、不新增 JSON 键。
- arch-s3 也有块内记录（−157），非仅 arch-s1（实测修正 plan 预期）。
- **记录条数口径（2026-12-26 复验实测）**：被排除的块内 `TCH_DIMENSION2` 记录为 arch-s1 **32 条**、arch-s3 **37 条**（运行时 warning 计数即此记录数）；上表「排除条数」是逐段展开后的 `dimensionCount` 差值（262 / 157 段）。T1 报告里「8 handles」仅指截断 200 条孤立锚点样本内的块内 handle，不是全量块内记录数。

### 7.3 TCH_WALL 几何解码与注入（T4，Task 7b 解码器 + 7c CLI/golden 接线）

| 标本 | 解码 TCH_WALL | 入场景 SceneEntity | 跳过（非模型空间/退化） | anchor 前→后 | chain 前→后 | warnings（注入前→后） |
|---|---|---|---|---|---|---|
| arch-s1 | 305 | 303 | 2 | 0 → 0 | 128 → 128 | 23 → 24（+ `TCH 几何注入: 303 条`） |
| arch-s2 | 0 | 0 | 0 | 0 → 0 | 1 → 1 | 1 → 1 |
| arch-s3 | 696 | 681 | 15 | 0 → 0 | 0 → 0 | 3 → 4（+ `TCH 几何注入: 681 条`） |
| elec-tdbe-01 | 40 | 40 | 0 | **1 → 0** | 0 → 0 | 1 → 2（+ `TCH 几何注入: 40 条`） |
| elec-tdbe-02 | 0 | 0 | 0 | 1 → 1 | 30 → 30 | 1 → 1 |

- 解出率：AC1027 arch-s1 305/305；AC1018 arch-s3 696/696；AC1018 elec-tdbe-01 40/40。
- golden 变化仅 `elec-tdbe-01.json`：`anchorTotal 1 → 0`、`anchorSamples` 移除 1 条 `AnchorSnapDrift`（handle `101BAA4`，defpoint1，drift=999.999999999，注入墙线后的假阳性消除）；其余 4 份 golden 字节不变；`ExpectedTarchDimension2` 全标本未变（注入不改尺寸集）。
- arch-s1/s3 注入数百墙线后 anchor/chain 计数不变（arch-s1 chainTotal 128 保持）。

### 7.4 T5 帧 / 锚点语义核对结论（按 T1 归因）

- T1 归因（arch-s1，`anchorTotal=835`，截断分类 200 条）：block-local 36 行 / 8 handles（全在块 `R54QA3H5`·层 `AXIS`：1D4F,1D50..1D52,1D54..1D57）、near-scene 0、far-from-scene 164 行 / 9 handles（全在层 `PUB_DIM`：318D,318E,318F,3190,3191,3193,3194,3195,31BD）。
- 318D 人工核对：20 个锚点全在 y≈20512.1001127 水平行；该行是块 `A$Cfbc11b3a`（位于块定义 `G43QAH5`）的一排 INSERT，即 T1 的 far-from-scene 锚点位于 INSERT 块内容沿线（块内容不入场景 → 判 far 与口径自洽）；最左锚点 −431434.95 在爆炸图中无对应实体（记录为待人工核对，不在本切片处理）。
- **T5 结论**：经 Task 5 块展开后 arch-s1 `anchorTotal=0`，T1 的 far-from-scene 孤儿锚点（318D 等）被块展开吸收；**无需解码器坐标帧修正，无需 `DimGeomAdapter.AdaptTarch` 锚点语义调整**（未改 `TchEncDim2Decoder` / `TchDim2V5Decoder` / `TarchDecodeService` / `DimGeomAdapter`）。
- Task 3 审查裁定闭合（语料断言）：`TarchDecodeServiceTests.DecodeFile_SpaceNeverModelOrPaperSpaceBlock` — arch-s1 解码记录 `Space` 不得含 `*Model_Space` / `*Paper_Space`（ACadSharp `readEntityMode` 契约：EntityMode 0 不适用于模型/图纸空间块定义实体）→ PASS。

### 7.5 三口径对比（spec §6 必填）

| 标本 | identity 基线 | 真炸开件 | identity + 块展开 + TCH 注入（终态） |
|---|---|---|---|
| arch-s1 | 835 / 926（§1.1） | 646 / 945（§1.1 基线实测；本工作树无 exploded 产物，closure 未复测） | **0 / 128** |
| arch-s2 | 10 / 2 | 无产物 | **0 / 1** |
| arch-s3 | 653 / 99 | 无产物 | **0 / 0** |
| elec-tdbe-01 | 4 / 0 | 无产物 | **0 / 0** |
| elec-tdbe-02 | 16 / 30 | 无产物 | **1 / 30** |

说明：真炸开件口径仅有 §1.1 的 arch-s1 基线实测（Task 1 后未再复测）；closure 终态为 identity + 块展开 + TCH 注入口径。

### 7.6 停损披露（Task 8，spec §2.4 / R-6）

- `TCH_COLUMN` / `TCH_CURTAIN_WALL` / `TCH_OPENING` / `TCH_AXIS_LABEL` 四类**未解码、不入场景**，留待后续独立切片。
- 已取证：`TCH_COLUMN` V5 kernel `TDbColumn::dwgInFields` @0x1c0cc5f0 = `readPoint3d(this+0x1b0)` + `TchExport2::ReadPoly2D(this+0x1d8)`（新 polyline 序列化格式，需额外逆向；AC1027 路径未反编译）；其余三类未开始取证。详见 `outputs/tch-geom-scene/14-column-geometry.md`。
- 理由：切片主指标（arch-s1 锚点 835→0）已由 T2（块内归属排除）+ T3（INSERT 块展开）达成，`TCH_WALL` 已端到端闭环；当前 arch-s1 / arch-s3 / elec-tdbe-01 anchor 已为 0/0/0，影响面小。

### 7.7 收口验证（Task 9 实测）

| 门禁 | 结果 |
|---|---|
| `DecodeFile_SpaceNeverModelOrPaperSpaceBlock`（语料断言） | 1/1 通过 |
| Data `DimAuditGolden` | 6/6 通过（golden 未改动） |
| Core `CadAgent.Core.Tests.Tarch` | 129/129 通过 |
| CLI `DimAudit\|ArchInfo` | 27/27 通过 |
| Data Tests 全量 | 失败 0 / 通过 1586 / 跳过 6 / 总计 1592（6 条跳过为既有语料缺席类，非本次引入） |

### 7.8 复验（2026-12-26，Task 7 之前实现的独立复核）

在最终树 `57a231d` 上对 Task 1–6 实现做独立复验（不依赖此前测试结论）：

- 计划验收测试重跑：`DwgReader_Captures_SpaceOwnership`、`DecodeFile_AssignsSpace_BlockVsModel`、`AdaptTarch_SkipsBlockScopedRecord_WithWarning`、`DecodeFile_SpaceNeverModelOrPaperSpaceBlock` 4/4 通过；`SceneBuilderTests + DimGeomAdapterTarchTests + DimAuditGolden` 30/30 通过。
- 独立探针（临时测试，跑完删除）对真实标本实测：
  - `arch-s1` 2287 条记录（模型 2177 / 非模型 110）；`TCH_DIMENSION2` 668 = 模型 636 + 块内 32，模型侧段和 **1746**（== golden `tarchDimension2`）；`TCH_WALL` 305 = 模型 303 + 块内 2。
  - `arch-s3` `TCH_DIMENSION2` 136 = 模型 99 + 块内 37，模型侧段和 **903**（== golden）；`TCH_WALL` 696 = 模型 681 + 块内 15。
  - `elec-tdbe-01` `TCH_DIMENSION2` 6 全模型（段和 25 == golden）；`TCH_WALL` 40 全模型。
  - `arch-s1` dim-audit 视图：`dimensionCount=1758`、`sources=(12,1746,0)`、`anchorTotal=0`、`chainTotal=128`、`TchGeomService` `skipped=0`；warnings 含 `TCH 几何注入: 303 条` 与 `块内/非模型空间 TCH_DIMENSION2 已排除: 32 条`。
  - `arch-s1` identity 场景 `SceneBuilder.Build`：实体 46928 = 顶层 3311 + INSERT 块展开 43617（块展开真实生效）。
- golden 自洽：5 个 golden 守恒式 `dimensionCount == ordinary + tarchDimension2 − deduped` 全成立；`ExpectedTarchDimension2` 表（1746/0/903/25/0）与 golden 逐一相等；T1 census（36+0+164=200）守恒（主检出归档副本一致）。
- 结论：Task 1–6 的实现在最终树上复核通过；本次复验仅新增文档口径澄清（§7.2 记录条数口径）与本节记录，无代码/测试改动。
