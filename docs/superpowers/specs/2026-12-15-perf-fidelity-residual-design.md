# 性能与保真残余（切片 #4）设计

状态：已确认（§1 架构 / §2 错误处理与降级 / §3 测试与验收，2026-12-15 用户逐节拍板）。
范围：性能残余走「可解释+披露」（不承诺 <150ms）；保真残余核心扩面（签名/哈希五类实体 + 整圆弧区分 + 有理样条往返）。
上游：#3 验收/CI 已合并 main（f5c2a29，本地 main=9f2b952）。项3 大图性能主体 PR#37 已交付（索引/裁剪、两阶段 LOD、位图缓存、Refined 快照、异步加载、census v2、ComputeHash 修订缓存、CadAgent.PerfBaseline）；本切片清其残余。

## 0. 背景与目标

项3 泛化验证（12 图真实语料）结论：索引/缓存机制泛化，**全量重绘成本与 LOD 阈值不泛化**——95.8 万图元图（B户型 3.7.dwg）Refined/快照大幅超 150ms；且 `headless-win11.json` 基线在布局内容同源后未重跑。保真侧：Ellipse/Spline/Dimension/Leader/Image 五类实体的往返语义签名与 ComputeHash 只含公共字段；有理样条 Z/Weights 只有内存构造验证、无 DXF 文件往返；整圆弧 end=2π 与 end=0 在签名腿取模后不可区分。#4 目标：把性能超时变成**可复测、可解释、显式披露**的事实（非达标承诺），并把保真签名/哈希扩面到上述五类与整圆弧/有理样条缺口。

## 1. 已锁定决策

| 编号 | 决策 | 来源 |
|---|---|---|
| D4-1 | 性能口径＝**只做可解释+披露**：不承诺 <150ms；深挖超时根因（分段数据）、给分级阈值与样本范围披露、刷新 headless-win11 基线；性能架构改造（瓦片/增量/异步快照）不做 | 用户拍板 |
| D4-2 | 保真范围＝**核心扩面**：Ellipse/Spline/Dimension/Leader/Image 五类签名+ComputeHash 单列专属字段 + 有理样条 Z/Weights 真实往返 + 整圆弧 end=2π/end=0 签名腿区分；属性级丢失机制判定、DxfRecordName 真实背书留档不做 | 用户拍板 |
| D4-3 | 有理样条样本＝**语料优先+合成兜底**：12 图语料实有则真实往返；无则 DxfWriter 落盘→DxfReader 读回的文件级合成往返，证据等级如实标注 SyntheticFile | 用户拍板 |
| D4-4 | 落地形态＝方案 A：PerfBaseline 常驻成本分解指标（可复测），非一次性剖析 | 用户选定 |
| D4-5 | 哈希值扩面后相对旧版变化＝沿 item2/项3b 先例接受并披露；**不做哈希版本化**（YAGNI） | 沿先例裁定 |

## 2. 不变量

1. **不为过线调宽阈值而不披露**：性能数字仍超阈→如实记录分段根因；分级阈值的每档取值与理由写协议，不得静默放宽。
2. **不伪造语料证据**：合成兜底必须标注 SyntheticFile，不冒充真实语料；CI/worktree 无语料→corpus 用例门控跳过如实，不造空语料、不以合成图冒充基线数字。
3. **不假绿判别力**：五类扩面逐字段变异必改签名/哈希；整圆 end=0 vs end=2π 签名必须不同；测试先红后绿口径钉住。
4. **不改既有语义**：公共字段回归不降级；tier 只是阈值分档，不改变渲染语义；G12 容差口径不变。
5. **脱敏**：协议/spec 不含绝对路径/机名/用户名（沿 #3 稳健双查口径）；基线 JSON 沿既有 headless-win11.json 形态。
6. **诚实连带披露**：扩面改变哈希值→旧 overlay「来源哈希不一致」是诚实行为不抑制；spec/协议写明。
7. **证据等级如实**：95.8 万图元档为实测样本；**千万级未验证，如实留档**，不得外推。

## 3. 架构、组件与数据流

| 组件 | 位置 | 变更 |
|---|---|---|
| 成本分解指标 | `tools/CadAgent.PerfBaseline`（BenchSession/MetricsModel） | 快照路径分段计时（Crop 裁剪/Draw 绘制/Encode 编码）+ 新计数 `expandedItems`（展开图元数）、`maxInsertDepth`（块展开最大深度）；基线 JSON additive 加字段 |
| 分级阈值 | `src/CadAgent.View/Rendering/RenderOptions.cs` | QualityOptions 加 tier 表：按展开图元数选档（默认档/large 档各一套 Hatch/Text/Tiny 阈值）；`RenderItemDrawer.DecideText/DecideHatch/DecideTiny`（:222-248）按当前档判定；JSON 覆盖继续字段级叠加、fail-open 沿既有 `Load` 口径 |
| 基线与根因 | `tools/CadAgent.PerfBaseline/baselines/headless-win11.json` + `docs/verification/acceptance-3-protocol.md` 同目录新协议文档 | 12 图真实语料重跑（`--corpus --write-baseline`）刷新基线（补掉布局同源后旧数字作废的坑）；根因结论以分段数据书写，样本范围显式披露 |
| 保真扩面·哈希 | `src/CadAgent.Data/DrawingSession.cs:380-453`（ProjectEntity switch） | Ellipse/Spline/Dimension/Leader/Image 五类落专属字段（替代「Other: base fields only」回退）；Arc 整圆区分：`(end-start) mod 2π == 0` → 签名腿写规范标记而非取模角度 |
| 保真扩面·签名 | `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs:463-564`（SemanticEntity switch） | 同五类 case + 整圆区分；G12 容差归一化（:566-581）不变 |
| 有理样条往返 | 同上测试面 | 语料扫描权重非全 1 的 Spline：实有→真实往返用例；无→合成 DXF 文件级往返（落盘→读回），命名/文档标注 SyntheticFile |

**数据流**：PerfBaseline `--corpus` → BenchSession 分段计时 → MetricsModel → baseline JSON → `--compare`（旧基线缺字段=N/A）；RenderOptions tier → Decide* 逐项判定；两 switch 扩面 → 往返/哈希测试锁判别力。

**expandedItems=ItemCount 代位口径**：展开图元数以扁平 RenderItem 列表长度（ItemCount，FlatItem 已展开 Insert/Dimension）代位，maxInsertDepth 取 ParentInsertChain 链长最大值（空列表=0）。

**专项口径（五类专属字段，取真值语义）**：Ellipse=中心/长短轴/起止参数角/法向；Spline=次数/控制点/Knots/Weights/拟合点（含 Z）；Dimension=定义点/标注文字/标志位/样式名；Leader=顶点序列/箭头标志/关联样式；Image=插入点/U-V 向量/尺寸/路径（存取路径形态随 DXF 事实）。实施期以 ACadSharp 实际 API 形状为准，**字段口径不达意可调、判别力不可动**（沿 R4 惯例）。

## 4. 错误处理与降级

| 情形 | 行为 |
|---|---|
| tier 配置缺档/JSON 覆盖损坏 | fail-open 沿既有 `RenderOptions.Load`（:61-78）：坏覆盖忽略沿默认档；缺 large 档即用默认档 |
| 旧 baseline 缺新指标字段 | `--compare` 对缺失字段按 N/A 跳过并提示「字段新增」，不误报回归、不伪造数值；`--compare-current` 同口径 |
| 分段计时和>总时×1.2 | 诊断口径不设硬断言；明显异常仅记 WARN，不 fail 基线（时钟抖动不作假绿也不作假红） |
| 12 图语料缺失（worktree/CI） | corpus 用例与基线刷新门控跳过如实标注；CI 无语料不跑 PerfBaseline corpus，不等价本机 |
| 有理样条语料缺失 | 合成文件级往返兜底并标注 SyntheticFile；语料实有则升级真实往返并改标注 |
| 哈希值变化 | 旧 overlay「来源哈希不一致」=诚实行为不抑制；spec/协议显式披露 |
| 性能数字仍超阈 | 不设硬门禁（沿既定「仅 PASS/TARGET 标注」）；如实记录分段根因；分级阈值逐档理由入协议 |
| 签名扩面判别力 | 变异心算+用例双钉：改任一专属字段→签名/哈希必变；整圆弧两形态签名必不同 |
| 脱敏 | 协议/spec 两查（任意盘符 `[A-Za-z]:[\\/]` + 机名），命中即不通过 |

## 5. 测试与验收

测试面（判别力先行）：

1. **五类实体扩面**：Ellipse/Spline/Dimension/Leader/Image 各≥1 往返用例（语料或合成文件级）；逐字段变异→签名与哈希必变；公共字段回归不降级。
2. **整圆弧区分**：start=0/end=0 与 start=0/end=2π 两 Arc 往返签名必须不同；半圆/任意弧回归不变形。
3. **有理样条 Z/Weights**：语料扫描权重非全 1 样条；实有→真实往返（Z/Weights/Knots 签名全等）；无→合成文件级往返（落盘读回非内存构造）标注 SyntheticFile。
4. **PerfBaseline 新指标**：分段计时非负且分段和≤总时×1.2（抖动容差 20%）、expandedItems/maxInsertDepth 对合成已知图计数正确、tier 选择单测、`RenderConfigArgsTests` 钉新字段、旧 baseline 缺字段 N/A 路径用例。
5. **tier 渲染行为**：同一图元在 large/默认档走不同 Hatch/Text 判定（RenderItemDrawer 既有测试面扩展）。

验收：

- 全 sln 门禁回归全绿（主检出基线 3287/0/17，排 Zwcad live；新用例只增不减）；CI 自动覆盖。
- 12 图真实语料本机重跑：基线 JSON 刷新 + 根因分段数据入协议（样本范围写明：实测样本=B户型 3.7.dwg 约 95.8 万图元档；千万级未验证如实留档）。
- 协议/spec 记录表回填：五类扩面结果、有理样条证据等级、性能根因结论、哈希变化披露。

## 6. 非目标（留后续）

- 性能架构改造：瓦片/增量/异步快照、<150ms 承诺（D4-1 明确不做）。
- 属性级丢失 writer/reader 机制判定、DxfRecordName 真实数据背书（D4-2 留档）。
- verified-empty 真实图纸路径补强（真实两标本 Yellow 现状留档）。
- 哈希版本化（D4-5 不做）。
- 发布/打包流水线、定时 nightly。

## 7. 残余边界（Task 7 实测回填，2026-12-15；分段数字出处=基线 JSON `headless-win11.json` 与 `outputs/perf-baseline/generalization/perf-4.md`）

- 性能证据样本止于 95.8 万图元档（B户型 3.7.dwg itemCount=958135 实测：refinedMs=1527.6、快照暖=1636.8，其中 crop=84.2/draw=1493.2/encode=57.6——Draw 全量逐项绘制为主因）；**千万级未验证**。绝对目标仅标注不设门禁，不承诺 <150ms（D4-1）。
- 合成文件级往返≠真实语料往返：有理样条 Z/Weights 保真证据等级=**SyntheticFile**（SemanticSignature_RationalSpline_FileRoundTrip_PreservesWeights 合成文件级往返）；真实语料 12 图不含有理样条（task4-coverage-probe.txt：顶层/全空间/Hatch 样条有理标志全 0、权重全 1）。
- 分级阈值 tier **默认 `largeMinItems=0` 永不切档（零变化）**，超时图行为未因 tier 改变；`--calibrate` 的 Suggest 建议面仅 Refined 四项（hatchMaxPoints/hatchMinAreaPx2/tinyExtentPx/simplifyStepPx），tier 建议值未扩。换机/换图集需再校准（现无自动建议面）。
- 哈希值扩面后与旧版本不兼容（旧 overlay「来源哈希不一致」属预期，D4-5 接受并披露）。留观边界：`Leader.HasHookline` 入签名未入哈希（语料 0 覆盖）；`ArcIsFullCircle` 三处 1-ULP 刀口；`MaxInsertDepth` 读数受深度守卫截断（12 图全=2）。完整披露见 `docs/verification/perf-fidelity-4-protocol.md`。
