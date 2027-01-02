# 容差字面量（`1e-*`）只读审计 spec（2027-01-03）

> 状态：只读审计记录（当时不改任何代码）；本轮仅把侧边会话的逐条台账落盘为仓库文件。
> 基线：main 代码树（审计时 `9f71a8e`）。
> 配套逐条台账（含 315 处明细与判定码）：`docs/superpowers/audits/2027-01-03-tolerance-literals-ledger.md`。

## 0 背景与目标

G2-1 只审结了四项（Affine / ManualRoomGeometry / SheetModel / NativeLive BboxTolerance），余下大量 `1e-*` 容差字面量没有依据盘点。本审计**全量**扫一遍：判断每个字面量属于「有依据 / 保护性 / 需补依据 / 疑似真问题」，避免「错改正常值」，并给出改值前必看的级联风险地图。

## 1 范围与方法

- 扫描模式 `1e-\d+`，覆盖 main 全仓 **64 个文件、263 行（代码 211 + 纯注释 52）、315 处 `1e-*` 出现**。
- 逐行人工判定并存判定码（逐条台账见配套文件）；必要时对守卫分支做了调用点核对（例：`BlockFingerprint:730/734` 的 `while` 已由前置 `Finite(...)` 排除发散）。
- 本次为**只读**审计，未改任何源码、测试或 golden。

## 2 判定口径（判定码）

| 码 | 含义 | 处置 |
|---|---|---|
| REV | 逆向/上游来源（如 `@0x…`、`tarch_binary.rs:1306`、`Tasd1hshd1dhsj123`、`dimension2_stream`、`cad-kernel`） | 不动 |
| MEAS | 实测校准（如 2026-12-04 零长段实测） | 不动 |
| KEEP-AUDITED | G2-1 已审结四项（Affine / ManualRoomGeometry / SheetModel / NativeLive BboxTolerance） | 不动 |
| INT | 整数性校验（`|v-round|>1e-6 → null/false`，fail-closed，标本 100% 解出率佐证） | 不动 |
| GUARD / GUARD-VERIFIED | 数值保护（防除零/退化/死循环）；VERIFIED=已核前置 `Finite` 守卫 | 不动 |
| DOC / UNIT | 文档/设计裁定；单位与标准默认（INSUNITS 11/12/13→1e-7/1e-6/1e-3、BM25 K1/B） | 不动 |
| OTHER | 逐条人工看过：相对公式下限、tie-break、局部常量 | 不动 |
| NEED-COMMENT | 值本身合理但缺依据注释 | 只补注释 |
| W1–W5 | 观察项：**无证据前不动** | 先补证据 |

## 3 统计（对台账重算，以逐条台账为准）

代码行 211：GUARD 95、**OTHER 42**、INT 20、REV 15、NEED-COMMENT 8、DOC 6、KEEP-AUDITED 4、UNIT 3、MEAS 2、GUARD-VERIFIED 2、W1 3、W1-AUDITED 2、W2 3、W3 1、W4 3、W5 2；纯注释 52 行另计；合计 263 行 / 315 处 `1e-*`。

> 勘误：侧边会话摘要曾写「OTHER 50」（其分项合计 219≠211）；用判定脚本对 `ledger2` 重算得 OTHER 42（合计 211），以台账为准。

## 4 结论

**没有一处需要改值**。唯一「真问题」是 W5（死代码 + 契约与实现不符，无线上影响）；另有 W1–W4 观察项与 8 处 NEED-COMMENT；其余均为有依据/保护性/已审结。

| 码 | 位置 | 事实 | 影响 / 级联 | 处置 |
|---|---|---|---|---|
| **W5（唯一真问题）** | `ScaleContext.cs:210-215` `PolygonBoundaryEps` | `min(span×1e-5, 1e-6)`：span>0.1 时恒为 1e-6，「相对」分支在真实图纸上永不生效；**且全仓无调用者、无测试**（死代码） | 线上零影响；若将来接线会与注释契约不符 | 不改值；接线前先修契约或删除；`RelationExtractor`/`RoomReconstructor` 各自的 `PointInPolygon` 未用它。**已处置（2027-01-03，本跟进）：删除死代码 `PolygonBoundaryEps`**（`RelationExtractor`/`RoomReconstructor` 仍各自用 `PointInPolygon`） |
| W1 | `TarchDerive.cs:44`、`WallGeometryBuilder.cs:32`、`ObstacleCollector.cs:53`（+已审结 `ManualRoomGeometry`） | 「退化/零宽」阈值在多模块为**绝对 1e-6**，而 `BlockFingerprint`/`PolygonNormalizer` 用 `max(1e-6, 量级×1e-12)` 派生 | 毫米图一致；GIS/微米坐标下两套口径会分歧（同一段线一处判退化、一处不判） | 先补证据（极端坐标标本上的命中差异），再定是否统一单源；**不要直接改** |。**证据（2027-01-03，`outputs/tolerance-audit-evidence/report.md`）**：分叉条件=坐标量级 mag>1e6（BlockFingerprint 派生 eps>1e-6）、mag≥1e7（PolygonNormalizer 量子跳到 1e-5）；4 个标本的模型空间/块定义中均出现跨阈值坐标（模型空间：s2 max 6.156e7、s3 max 1.893e7 ≥1e7，而 s1 max 5.097e6、elec-01 max 2.365e6 <1e7 仅 >1e6；BLOCKS 内 4 标本 max 1.341e7~5.203e7 均 ≥1e7），但线段退化判定实际分叉仅 **arch-s2 ENTITIES 1/598 段（4 标本合计仅 1 段）** → 现语料无实质分歧、**证据不支持改值**（elec-02 无 working.dxf 未入分布；未覆盖 native bbox/explode 宽度/房间多边形路径）。
| W2 | `TchPointScan.cs:211,302`（1e-7）与同文件 1e-6 系列；`:631` 零长 1e-12 | 同一文件三套「同点/零长」阈值；1e-12 远小于项目零长地板 1e-6 | 扫描候选更严→可能留近似重复点，下游在 1e-6 再合并（`TarchAssembler.cs:1047`）；目前被下游掩盖 | 先量化（标本上 1e-7 vs 1e-6 候选数差异）再定 |。**证据（2027-01-03）**：5 标本可达路径上 1e-7 与 1e-6 候选数/点对数**完全一致**（原始扫描 1855 候选、PointsFromTriples 1735 点、bandPairs=0、管道 SameXy 0）→ 无改值收益，**证据不支持改值**。
| W3 | `RoomReconstructor.cs:527` `Math.Round(x,6)` | 硬编码 1e-6 量化，而 `PolygonNormalizer` 用 ScaleContext 派生量子 | 大坐标图纸上房间节点代表点可能与其它模块归一值不一致 | 先确认是否有跨模块比较；确认后再考虑改走单源 |。**证据（2027-01-03）**：静态核查未发现把 `Round(x,6)` 节点坐标与其他模块或 `PolygonNormalizer` 做坐标级比较/哈希；跨模块身份标识只有 `PolygonHash`，由同一 `PolygonNormalizer` 生成（Round 仅作其输入）→ **证据不支持改值**。
| W4 | `DimAudit.cs:1148,1152,1156` | 用 1e-6 判「测量值是否为 10/5/1 的整数倍」以推断显示取整步长 | 噪声>1e-6 时推断落到 0.05 兜底 → 审计分类与 golden（s1 1746 / s3 903）会动 | 先测 TCH 测量值噪声量级；改值需重跑 golden 对账 |。**证据（2027-01-03）**：5 标本 503 个 `ParsedShown` 值中有 0 个落在 (0,1e-5)，阈值取 1e-9..1e-5 翻转数均为 0（不改 golden）；阈值 1e-4 时 elec-02 翻转 19/19/4 个值（k=10/5/1）→ 改 1e-4 会改变推断结果、需重跑对账与 golden 重生成（1e-4 翻转是否真改 `ChainSumMismatch` 未实测；改到 ≤0 亦会翻转）；1e-6 位于稳定平台，**稳健、无需改值**。
| NEED-COMMENT | `TchLineStairDecoder.cs:652`(1e-7)、`TchSlabDecoder.cs:35`(1e-9)、`TchWallGeomDecoder.cs:23`(1e-12)、`SceneBuilder.cs:33,34`、`RelationExtractor.cs:212`、`DimAudit.cs:1190`(15.0+1e-3)、`DimTextParse.cs:179`(0.02+1e-6) | 值合理但无来源说明 | 无行为影响 | 只补注释（来源/单位/为何这个量级）。**已补依据注释（2027-01-03，本跟进）** |

**已排除的疑点（防止误改）**：`BlockFingerprint.cs:730/734` 的 `while (s <= 1e-12) s += 2π` 看似可被 ±∞ 拖成死循环，实测两个调用点（`AppendArcLocal`/`AppendEllipseLocal`）前都有 `Finite(...)` 守卫 → 安全，不动。

## 5 级联风险地图（改值前必看）

**高扇出（改一处动全身）**
- `ScaleContext.*`（`GeomEps/CoincidentTol/SegmentZeroEps/CoordEqEps…`）→ 被 `BlockFingerprint`、`PolygonNormalizer`、`DimAudit(geomEps)`、`SceneBuilder` 等消费。
- `BlockFingerprint`（`DegenerateFloor 1e-6`、量化 `1e-3`、相似判定 1e-6×…）→ 块指纹 SHA256 → 三级匹配、`SymbolTakeoff` 计数、图例对账 delta、门禁/统计。
- `PolygonNormalizer`（量子 1e-6）→ 房间 `PolygonHash` → 房间身份/去重/侧车。
- TCH 解码器整数性 1e-6 与上限 1024 → 解码成败 → 支持矩阵、未解析 census、View 渲染计数、写回载荷。
- `DimAudit` 取整推断 1e-6 / `geomEps` 下限 1e-9 → 审计异常计数与 golden。

**低扇出（相对安全）**：UI/渲染保护（`DrawingCanvas`、`RenderItemIndex`、`CanvasProjection`、`CanvasViewModel`、`MainWindow`）、`NudgeSolver` 循环保护、`RelationExtractor` 局部 eps、`EditHandlers`。

## 6 安全改动协议（若将来真要动某个值）

1. **单源优先**：多副本常量（如 `DefaultPaperHeight 3.5`、`IntTolerance 1e-6`、退化阈值 1e-6）先收敛到一处，只改单源。
2. **先钉现状**：加特征测试固定当前值下的输出，再改值，双跑（旧/新）产出差异清单归档。
3. **一次只改一个值**，同提交不混改多个容差；跑全量门禁 + golden/census/支持矩阵对账。
4. **fail-closed 型判定**（解码返回 null、审计拒绝）：先量化当前语料命中率（标本 100% 覆盖是现有证据），再评估拒绝集合变化。
5. **观察项一律先补证据**（标本统计 / 噪声测量），证据到位前不动值。

## 7 边界与未做

- 只审 `1e-*` 形态的字面量；非 `1e-*` 形态的阈值（如 `0.5`、`1024`、`15.0`）与派生公式本身不在本次范围（W1/W4 指出的是口径分歧，不是数值错误）。
- 本审计原为只读（未改源码/测试/golden）。**2027-01-03 跟进已按处置执行（`feat/tolerance-audit-followup`）**：W5 删除死代码 `PolygonBoundaryEps`；NEED-COMMENT 8 行补依据注释；W1–W4 补证据（证据不支持改值、未改值；证据 `outputs/tolerance-audit-evidence/report.md`，gitignored）；未改任何容差值与 golden。

## 8 后续开发审查要求（用户 2027-01-03 裁定，长期有效）

开发与审查时必须着重排查三类问题，不能只看「测试能否跑通」：

1. **无依据的「断言」**：不得为了凑当前测试通过而放宽/写死断言或守卫；断言必须钉住**真问题**。所谓真问题＝充分考虑相关组件**调用关系**与**影响面**后做出的判断（例：`BlockFingerprint:730/734` 的循环安全性靠查调用链上的 `Finite(...)` 才判定，而不是看单行代码）。
2. **无依据的「常量」**：新增阈值/恒定值必须写明来源（逆向地址 / 实测校准 / 单位标准 / 推导公式）；凭感觉的魔数（反例：`MaxHeightPx=16000`）不予接受；缺来源注释的走 NEED-COMMENT，不算完成。
3. **「静默跳过」**：任何跳过/丢弃/吞异常都必须**可观察**——结构化输出 + 日志行 + 明确退出码（参考 G6-1 跟进波：`skipped` JSON + stderr + exit 2）。

并且：正确解决一个真问题，必须配套**严格的单元测试 + 集成测试**（含边界/负向/端到端判别力验证，必要时做「改坏→必红→还原」变异自检），确保在解决既有问题的前提下**没有引入新问题**；改共享阈值类常量按 §6 协议执行。
