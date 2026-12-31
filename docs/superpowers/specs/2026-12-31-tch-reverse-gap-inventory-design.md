# 天正 TCH 读写未逆向缺口盘点与闭环 spec

**日期**：2026-12-31　**状态**：待执行（Subagent-Driven 分批落地）
**基线**：`feat/tch-rectstair`（含 Batch 24–31；`origin/main` = PR #73 squash `2be17d7`）+ 写回分支 `feat/tch-writeback`（`8fd9816`）

## 0. 目的

盘点「还没逆向、会影响程序读/写天正图纸」的部分，并约定：
1. 每个缺口对应一个可独立验收的任务（Read 类：解码 → overlay → 渲染 → 支持矩阵 → 标本/合成测试；Write 类：往返保真）。
2. **fail-closed 的部分每个任务都必须派独立审查**（spec 合规 + 质量 + fail-closed 清单核对 + 负向用例存在性），自动化执行。

## 1. 读侧缺口

### 1.1 未点亮类（13 个，census 有样但零解码；静态矩阵 24/37）

按标本实例总数降序（arch-s1/s2/s3、elec-tdbe-01/02 合计）：

| 类 | 实例数（s1/s2/s3/elec01/elec02） | 合计 | 说明 |
| --- | --- | --- | --- |
| `TCH_EQUIPMENT` | 15 / 0 / 121 / 0 / 66 | **202** | 设备布置；最大未点亮类 |
| `TCH_PIPEFITTING` | 0 / 0 / 35 / 0 / 0 | 35 | 给排水管件 |
| `TCH_HANDRAIL` | 4 / 0 / 26 / 0 / 0 | 30 | 栏杆（独立对象，非楼梯内部 temp rail） |
| `TCH_CABLETRY` | 0 / 0 / 0 / 7 / 23 | 30 | 桥架 |
| `TCH_EFITTING` | 0 / 0 / 0 / 3 / 16 | 19 | 电气附件 |
| `TCH_PIPE` | 0 / 0 / 15 / 0 / 0 | 15 | 给排水管线 |
| `TCH_PATH_ARRAY` | 3 / 9 / 0 / 0 / 0 | 12 | 路径阵列 |
| `TCH_BLOCK_INSERT` | 8 / 0 / 0 / 0 / 0 | 8 | 天正块插入（属性/嵌套块） |
| `TCH_PIPEVALVE` | 0 / 0 / 4 / 0 / 0 | 4 | 阀门 |
| `TCH_FLANGE` | 0 / 0 / 4 / 0 / 0 | 4 | 法兰 |
| `TCH_DOUBLELINEPIPE` | 0 / 0 / 2 / 0 / 0 | 2 | 双线管 |
| `TCH_WATERTANK` | 0 / 0 / 1 / 0 / 0 | 1 | 水箱 |
| `TCH_RECT` | 0 / 0 / 0 / 1 / 0 | 1 | 矩形（电气侧） |

> 这 13 类不点亮时，带它们的整图在 `TarchDecodeService`/支持矩阵层面保持 Yellow（不可修改）——这是「读影响写」的根因。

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

- `g_nArrowLen` / `g_nArrowWidth`（`LoadConfig @0x1c0384e0` 运行期写入）→ 箭头头部尺寸。
- 文字渲染依赖的字体/样式/世界视口（`InitTextStyle`、布局旋转）。
- `TchGlobalConfig` 中尚未消费的字段（如 `ConfigFlags` 其它位）。

## 2. 写侧（写回）缺口

基线：`feat/tch-writeback`（`88fce15` 往返保真门禁①②、`60e0a23` 标本级覆盖门禁①、`8fd9816` 等长改写端到端 `AC1027 origin+点表 / AC1018 全明文字段`）。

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

1. `TCH_HANDRAIL`（30）——TDbHandRail 独立对象（与楼梯 temp rail 共用绘制语义）。
2. `TCH_CABLETRY`（30）——电气桥架。
3. `TCH_EFITTING`（19）——电气附件。
4. `TCH_PIPE`（15）+ `TCH_PIPEFITTING`（35）+ 管件小类（PIPEVALVE/FLANGE/DOUBLELINEPIPE = 10）——同一族管线族，可合并 2–3 个任务。
5. `TCH_EQUIPMENT`（202）——最大类，单任务。
6. `TCH_PATH_ARRAY`（12）+ `TCH_BLOCK_INSERT`（8）——块/阵列族。
7. 小类打包：`TCH_WATERTANK`(1) + `TCH_RECT`(1)。
8. 已点亮类残余：`TCH_RECTSTAIR` 侧梁 bit20/21 + `TCH_LINESTAIR` 侧梁（同源 `TDbStair::GetSideBeam`）。
9. 写回缺口：`KeepUnknownEntities` + 三段位长 → 重复句柄 `Material`；写回覆盖扩展。
10. 文件外依赖（`g_nArrowLen` 等）——配置化/披露收口。

每完成一个读类，同步：`TchSupportMatrix` 条目与 evidence、`TchOverlay` 字段与侧车、View 渲染、支持矩阵测试计数（24 → 逐类递增）、父 spec 行。
