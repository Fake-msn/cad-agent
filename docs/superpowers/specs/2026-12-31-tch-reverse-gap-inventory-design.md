# 天正 TCH 读写未逆向缺口盘点与闭环 spec

**日期**：2026-12-31　**状态**：已闭环（读侧 Task 1–8 全部落地；Task 9 写回按控制器裁决 R3 延后；Task 10 文件外依赖披露收口完成，closure 见 §5）
**基线**：`feat/tch-rectstair`（含 Batch 24–31；`origin/main` = PR #73 squash `2be17d7`）+ 写回分支 `feat/tch-writeback`（`8fd9816`）

## 0. 目的

盘点「还没逆向、会影响程序读/写天正图纸」的部分，并约定：
1. 每个缺口对应一个可独立验收的任务（Read 类：解码 → overlay → 渲染 → 支持矩阵 → 标本/合成测试；Write 类：往返保真）。
2. **fail-closed 的部分每个任务都必须派独立审查**（spec 合规 + 质量 + fail-closed 清单核对 + 负向用例存在性），自动化执行。

## 1. 读侧缺口

### 1.1 原未点亮类（13 个，Task 1–7 已全部点亮；静态矩阵 24 → 37）

按标本实例总数降序（arch-s1/s2/s3、elec-tdbe-01/02 合计）。**状态**：13/13 已点亮，静态矩阵 **37**（未点亮类 0）；每类均有 Core 解码器 + 合成测试 + 标本断言 + 负向用例，映射如下：

| 类 | 实例数（s1/s2/s3/elec01/elec02） | 合计 | 说明 | 状态 / Task / commit | 落地产物 |
| --- | --- | --- | --- | --- | --- |
| `TCH_EQUIPMENT` | 15 / 0 / 121 / 0 / 66 | **202** | 设备布置；最大未点亮类 | ✅ Task 5（`157fea0`，fix `7702c9f`）→ 33 | 202/202 解出；插入定位点 1 点锚点（块引用未重建） |
| `TCH_PIPEFITTING` | 0 / 0 / 35 / 0 / 0 | 35 | 给排水管件 | ✅ Task 4a（`1dbe098`）→ 29 | 35/35 解出；定位点 1 点锚点 |
| `TCH_HANDRAIL` | 4 / 0 / 26 / 0 / 0 | 30 | 栏杆（独立对象，非楼梯内部 temp rail） | ✅ Task 1（`2f97b80`，fix `9ab5495`）→ 25 | 30/30 解出；两侧边折线 + 首尾连线 |
| `TCH_CABLETRY` | 0 / 0 / 0 / 7 / 23 | 30 | 桥架 | ✅ Task 2（`b5abe83`）→ 26 | 30/30 解出；矩形轮廓 4 条开放边折线 |
| `TCH_EFITTING` | 0 / 0 / 0 / 3 / 16 | 19 | 电气附件 | ✅ Task 3（`b6866c0`，fix `2457daf`）→ 27 | 19/19 解出；弯头/三通轮廓开放边 |
| `TCH_PIPE` | 0 / 0 / 15 / 0 / 0 | 15 | 给排水管线 | ✅ Task 4a（`1dbe098`）→ 29 | 15/15 解出；水平中心线开放折线 |
| `TCH_PATH_ARRAY` | 3 / 9 / 0 / 0 / 0 | 12 | 路径阵列 | ✅ Task 6（`a51ae67`，fix `2247d32`）→ 35 | 12/12 解出；路径折线（块阵列未重建） |
| `TCH_BLOCK_INSERT` | 8 / 0 / 0 / 0 / 0 | 8 | 天正块插入（属性/嵌套块） | ✅ Task 6（`a51ae67`，fix `2247d32`）→ 35 | 8/8 解出；插入定位点 1 点锚点（块引用未重建） |
| `TCH_PIPEVALVE` | 0 / 0 / 4 / 0 / 0 | 4 | 阀门 | ✅ Task 4b（`210cd8c`，fix `2ffc69a`）→ 32 | 4/4 解出；插入定位点 1 点锚点（块引用未重建） |
| `TCH_FLANGE` | 0 / 0 / 4 / 0 / 0 | 4 | 法兰 | ✅ Task 4b（`210cd8c`，fix `2ffc69a`）→ 32 | 4/4 解出；定位点 1 点锚点（terminal 线未重建） |
| `TCH_DOUBLELINEPIPE` | 0 / 0 / 2 / 0 / 0 | 2 | 双线管 | ✅ Task 4b（`210cd8c`，fix `2ffc69a`）→ 32 | 2/2 解出；中心线 + ±Width/2 双线 |
| `TCH_WATERTANK` | 0 / 0 / 1 / 0 / 0 | 1 | 水箱 | ✅ Task 7（`c72ee3a`）→ 37 | 1/1 解出；主矩形 + 孔矩形闭合折线 |
| `TCH_RECT` | 0 / 0 / 0 / 1 / 0 | 1 | 矩形（电气侧） | ✅ Task 7（`c72ee3a`）→ 37 | 1/1 解出；矩形轮廓闭合折线 |

> 这 13 类点亮后，带它们的整图不再因「未点亮类」落在 Yellow（读影响写根因消除）；仍未重建的块引用/运行期依赖按各类 spec §披露 与 `2026-12-31-tch-external-deps-design.md` §2 披露，不写成已重建。

### 1.2 已点亮类的 fail-closed / 披露残余（读不完整）

| 类 | 仍 fail-closed（拒绝解码或拒绝分支） | 披露未重建（可解码，几何/渲染不完整） |
| --- | --- | --- |
| `TCH_RECTSTAIR` | legacy/stream 非标本 own/ver 组合；flags 其它未观测位（side beam bit20/21 已在 Task 8 点亮） | 箭头头部（`g_nArrowLen`/`g_nArrowWidth` 为 `LoadConfig` 运行期配置，不在载荷内）；「上/下」`TDbText` 文字；`ExplodeTo` 216–231 行 `dVar19` 的 `d1b8` 项；`size1|size2 <= eps` 退化平台差值线分支；侧梁 `TDbCurveStair` 交点裁剪分支（直线楼梯不可达） |
| `TCH_LINESTAIR` | legacy own<=2 且带侧梁位（+0x1a0 未随载荷读入）；`elec-notext` 8 条 `TextBytes == null` 仍 fail-closed | 箭头；XData `T20d1`；侧梁 `TDbCurveStair` 交点裁剪分支（直线楼梯不可达） |
| `TCH_SPACE` | 孔拓扑守卫（非法拓扑拒绝） | 3D；legacy own 1..3 |
| `TCH_SLAB` | `own == 3`；stream 容器；非 `(0,0,1)` 法向；非零可见性位图 | hatch 图案 |
| `TCH_COLUMN` | legacy own < 4 | 标签文本；关联墙布尔外轮廓；块内渲染；3D |
| `TCH_CURTAIN_WALL` | legacy cOwn ≥ 3 | 分格栅格；3D |
| `TCH_OPENING` | — | 标签文本；链接墙；弧墙；3D；kind 4；非零段数 |
| 文本/标注类（15 类） | 各类 XDataMap 非样本分支 | `TCH_DRAWINGINDEX` 图名/数字样式；`TCH_INDEXPOINTER` 几何/样式；`TCH_AXIS_LABEL` 精确轴点排布；`TCH_COORD` 新路/几何；`TCH_ERRORMSG` 几何；`TCH_NORTHTHUMB` 几何 |

### 1.3 文件外依赖（逆向也拿不到，只能披露/配置化）

完整披露表（来源 / 影响类 / 处置）与可配置化设计选项见 `docs/superpowers/specs/2026-12-31-tch-external-deps-design.md`（Task 10 收口）。摘要：

- `g_nArrowLen` / `g_nArrowWidth`（`LoadConfig @0x1c0384e0` 运行期写入；`g_nArrowLen` @ `0x1ca88448`）→ 箭头头部尺寸（披露，不画头部）。
- 文字渲染依赖的字体/样式/世界视口（`InitTextStyle`、布局旋转）→ 仅文本记录，不重建字体/排版（披露）。
- `TchGlobalConfig` 中尚未消费的字段（如 `ConfigFlags` 其它位）→ 无逐位证据不消费（披露；`TDbConfig` 缺失走 `ConfigMissing`）。
- 运行期 `PScale`/`CustomPScaleFactor`、`TDbPsConfig`、全局开关、DWG 块表/块定义查询、运行期对象关联、图层/线型、3D → 披露 / fail-closed / 1 点锚点（明细见外依赖 spec §2 E1–E11）。

> 可配置化仅停留在设计级（可空外部上下文插槽，默认未提供 = 现状披露、无写死数值、不伪造来源）；本轮不实现任何代码。

## 2. 写侧（写回）缺口

基线：`feat/tch-writeback`（`88fce15` 往返保真门禁①②、`60e0a23` 标本级覆盖门禁①、`8fd9816` 等长改写端到端 `AC1027 origin+点表 / AC1018 全明文字段`）。

> **状态（R3）**：本节对应的 Task 9 **本轮未执行**——控制器裁决 R3 将其排除（`feat/tch-writeback` 上有并行未提交波），待该分支收口后另轮推进；本结论只披露不关闭。

| 缺口 | 现状（Gate 0 探针结论） | 影响 |
| --- | --- | --- |
| 整文件重写遇重复句柄 `Material` | 2/4 标本写崩 | 写回无法覆盖全部容器 |
| `KeepUnknownEntities` + 捕获补三段位长 | 未实现 | 未知对象保留与文件长度字段不一致 |
| `AcDbObjects` LZ77 压缩字段 | 原位补丁被否决（压缩段不可定点）→ 需整文件重写路径 | 原位改写路径受限 |
| 写回覆盖的类集合 | 等长改写只覆盖已实现字段的类和路径 | 新点亮类若不补写回字段，仍不可改 |

## 3. 执行方式（Subagent-Driven）

- 每个任务：**实现 → 独立审查（spec 合规 + 质量 + fail-closed 核对）**；审查不通过不得进入下一任务。
- **fail-closed 自动化治理**：
  - 每个读类任务必须给出「允许位/支持子集」清单 + 每个拒绝分支至少 1 条负向用例（`Assert.Null`/`Assert.Throws`），否则审查判阻塞。
  - 每个任务的审查必须逐条核对 spec 的 fail-closed 表，确认「未支持分支仍拒绝、已支持分支有正向用例、披露项未写成已支持」。
  - 每次任务收尾须跑全量门禁（`dotnet test CadAgent.sln -v minimal`）并把数字写入该任务 spec §closure。
- 任务清单见 `docs/superpowers/plans/2026-12-31-tch-reverse-gap-closure.md`。

## 4. 任务顺序（按实例数与依赖）

**执行状态**：Task 1–8、10 已完成（读侧闭环）；**Task 9 延后**（控制器裁决 R3：排除本 SDD 轮，避免与 `feat/tch-writeback` 并行未提交波冲突）。静态矩阵 24 → 37（每任务逐类递增：25 → 26 → 27 → 29 → 32 → 33 → 35 → 37；Task 8 侧梁不新增类，保持 37）。

1. ✅ `TCH_HANDRAIL`（30）——`2f97b80`，fix `9ab5495`；矩阵 24 → 25。spec `2026-12-31-tch-handrail-design.md`。
2. ✅ `TCH_CABLETRY`（30）——`b5abe83`；矩阵 25 → 26。spec `2026-12-31-tch-cabletray-design.md`。
3. ✅ `TCH_EFITTING`（19）——`b6866c0`，fix `2457daf`；矩阵 26 → 27。spec `2026-12-31-tch-efitting-design.md`。
4. ✅ 管线族：4a `TCH_PIPE`（15）+ `TCH_PIPEFITTING`（35）——`1dbe098`，矩阵 27 → 29；4b `TCH_PIPEVALVE`（4）+ `TCH_FLANGE`（4）+ `TCH_DOUBLELINEPIPE`（2）——`210cd8c`，fix `2ffc69a`，矩阵 29 → 32。spec `2026-12-31-tch-pipe-pipefitting-design.md` / `2026-12-31-tch-pipe-small-classes-design.md`。
5. ✅ `TCH_EQUIPMENT`（202）——`157fea0`，fix `7702c9f`；矩阵 32 → 33。spec `2026-12-31-tch-equipment-design.md`。
6. ✅ `TCH_PATH_ARRAY`（12）+ `TCH_BLOCK_INSERT`（8）——`a51ae67`，fix `2247d32`；矩阵 33 → 35。spec `2026-12-31-tch-patharray-blockinsert-design.md`。
7. ✅ 小类打包：`TCH_WATERTANK`(1) + `TCH_RECT`(1)——`c72ee3a`；矩阵 35 → 37（census 类全部点亮，未点亮 0）。spec `2026-12-31-tch-watertank-rect-design.md`。
8. ✅ 已点亮类残余：`TCH_RECTSTAIR` 侧梁 bit20/21 + `TCH_LINESTAIR` 侧梁（同源 `TDbStair::GetSideBeam`）——`dedfbef`，fix `e36c669`（正对照）；矩阵保持 37。spec `2026-12-31-tch-sidebeam-design.md`（含 1.2 残余表更新）。
9. ⏸ 写回缺口：`KeepUnknownEntities` + 三段位长 → 重复句柄 `Material`；写回覆盖扩展——**未执行（R3 延后）**，见 §2 状态。
10. ✅ 文件外依赖（`g_nArrowLen` 等）——披露表与设计级可配置化选项，仅文档；无生产代码/测试改动。spec `2026-12-31-tch-external-deps-design.md`、plan `2026-12-31-tch-external-deps.md`。

每完成一个读类，同步：`TchSupportMatrix` 条目与 evidence、`TchOverlay` 字段与侧车、View 渲染、支持矩阵测试计数（24 → 逐类递增）、父 spec 行。

## 5. Closure（2026-12-31 实测）

- **读侧**：§1.1 的 13 类全部点亮（Task 1–7，矩阵 24 → 37，未点亮类 0）；Task 8 补齐 `TCH_RECTSTAIR` flags bit20/21 与 `TCH_LINESTAIR` 侧梁几何（`TDbStair::GetSideBeam`），并加入 legacy `own<=2` 正对照（`e36c669`）。
- **写侧**：Task 9 按控制器裁决 R3 本轮延后（`feat/tch-writeback` 并行未提交波）；§2 仅披露不关闭。
- **文件外依赖**：Task 10 完成——`2026-12-31-tch-external-deps-design.md` §2 E1–E11 披露表 + §3 设计级可配置化选项（默认不重建 = 披露、无写死数值、不伪造来源）；仅文档，生产代码/测试零改动。
- **全量门禁（Task 8 修复后复跑）**：`dotnet test CadAgent.sln -v minimal` **6008 通过 / 0 失败 / 47 跳过**（11 项目全绿；基线 47 跳过不变；较 Task 8 的 6007 新增 1 例 = `e36c669` 正对照）。
- **分项目**：Core 1862、Data 1928/6 skip、View 936/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98。
- **校验**：改动 `.md` 均 LF；`git diff --check` 干净；标本/`outputs/` 未入库。
- **残余**：§1.2 已点亮类 fail-closed/披露残余按各类 spec；外依赖 E1–E11 维持披露/fail-closed/1 点锚点；可配置化未实现。

## 6. 后续（延后，终审不阻断项）

- **共享辅助去重（F2，延后）**：`TchWaterTankDecoder.cs:171` 与 `TchFlangeDecoder.cs:138` 各自重实现 `ReadEntityFields`（接受类型集不同）而非复用 `TchPayloadCodec.cs:78`；`Finite` 在 13 个新解码器中重复。无已观测缺陷，后续再收敛。
