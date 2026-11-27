# 项3 补充：大图性能泛化验证与阈值校准设计

日期：2026-11-27
状态：设计已认可，待用户审阅 spec
关联：`2026-11-26-item3-large-drawing-performance-design.md`（机制与既有边界）
分支：`feat/cad-agent-generalization`（自 `a1d2a48` 堆叠，PR#37 冻结不并入本设计）

---

## 1. 目标与非目标

### 1.1 目标

1. 用**同项目、不同专业**的 12 张真实图纸验证项3性能机制是否同档适用，而不是只对两张地下室强电图成立。
2. 将渲染/LOD/缓存/选中预算的**硬编码阈值**收敛为可注入配置，并提供**基于语料分布**的校准工具（只建议，不自动应用）。
3. 用**对抗合成**与**正确性不变量**证明：性能提升不是"跳过内容/降低正确性"换来的。
4. 提供**非门禁**的性能回归工具，支持与入库基线 JSON 对比并输出 PASS/REGRESS/IMPROVED。

### 1.2 非目标

- 不做运行时按图自动自适应阈值（配置只来自默认值/JSON/测试 seam）。
- 不扩大实体覆盖（Ellipse/Spline/Point/SOLID/Leader/MLine/Image 等仍不绘制）。
- 不改 GPU/DPI=2/真实窗口口径；所有数字仍为单机 headless 软件光栅。
- 不自动合并 PR#37；本设计的产出一个独立 PR（堆叠在 PR#37 之上）。
- 不把性能阈值做成 CI 门禁（CI 只跑正确性）。

---

## 2. 语料与验收口径

### 2.1 语料

源文件（只读）位于法院归档目录，复制到 `outputs/perf-baseline/corpus/`（`outputs/` 已 gitignore，不入库）：

| 组 | 文件 | 字节 |
|---|---|---|
| design | 设初/图纸目录.dwg | 8,232,838 |
| design | 设初/地上/商业/16#3.7.dwg | 11,433,384 |
| design | 设初/地上/商业/17#3.7.dwg | 13,592,951 |
| design | 设初/地上/地上B户型/B户型 3.7.dwg | 12,608,594 |
| structure | 结初/14#_t3.dwg | 16,349,727 |
| structure | 结初/15#_t3.dwg | 19,711,645 |
| structure | 结初/16#_t3.dwg | 14,577,334 |
| structure | 结初/17#_t3.dwg | 14,572,526 |
| structure | 结初/18#_t3.dwg | 14,441,459 |
| structure | 结初/19#_t3.dwg | 14,469,400 |
| plumbing | 水初/水初-B户型（有签名）.dwg | 4,552,173 |
| plumbing | 水初/水初-地下室（退1700版）(给排水)（有签名）.dwg | 4,120,451 |

复制规则：

- 目标路径 `corpus/{design|structure|plumbing}/<原文件名>`；保留原名（含中文/空格）。
- 生成 `corpus/manifest.json`：相对路径、字节数、SHA-256、mtime、复制时间。复制后逐项校验 SHA。
- 源目录零写入；工具运行仍把 `.dwg` 先复制到 `%TEMP%` 再 Load（现状），语料目录不产生 `.working.dxf`。
- `%TEMP%` 工作副本按图顺序清理；失败也清理（finally）。

### 2.2 验收指标与判定

每图运行 3 次取中位（`hit/次 = 2000 次总耗时 / 2000`）：

| 指标 | 目标 | 判定 |
|---|---|---|
| 交互缓存帧（暖缓存 + `PanBy(32,0)` blit） | <50ms | 硬目标，超即标 MISS |
| 命中 | <2ms/次 | 硬目标 |
| Refined 冷/暖首帧（纯渲染） | <150ms | 硬目标 |
| 快照 RenderPng（暖） | <150ms | 硬目标 |
| 交互档失效重建（模拟） | 无门槛 | 只记录 |
| load / build / index / hash(冷/重复) / 内存 | 无门槛 | 只记录 |
| 二次打开不重读源 | `sourceUntouched && noSourceReread` | 硬目标 |

- “同档”定义：上表硬目标逐图判定；重建与加载只报告不判定。
- 任一硬目标 MISS：记录在报告中，不阻断后续里程碑；汇总表按图纸列出 PASS/MISS。
- 结果落 `outputs/perf-baseline/generalization/{design,structure,plumbing,summary}.md` 与 `summary.json`（供回归工具复用）。

---

## 3. 阈值抽象（RenderOptions）

### 3.1 结构

新增 `src/CadAgent.View/Rendering/RenderOptions.cs`（纯记录，无 Avalonia 依赖；View 已引用 Core，无需反向依赖）：

```csharp
public sealed record RenderOptions
{
    public IndexOptions Index { get; init; } = new();
    public LodOptions Lod { get; init; } = new();
    public SelectionOptions Selection { get; init; } = new();
    public CacheOptions Cache { get; init; } = new();
    public InteractionOptions Interaction { get; init; } = new();
    public TextOptions Text { get; init; } = new();

    public static RenderOptions Default { get; } = new();
    public static RenderOptions FromJson(string json, out IReadOnlyList<string> warnings);
}

public sealed record IndexOptions(
    int MinCellsPerAxis = 32, int MaxCellsPerAxis = 512, int MaxCellsPerItem = 64);

public sealed record LodOptions
{
    public QualityThresholds Refined { get; init; } = new(4, 2000, 0.5, 0.5, 2, 6);
    public QualityThresholds Interactive { get; init; } = new(16, 500, 1.0, 1.0, 4, 10);
}

// HatchMinAreaPx2, HatchMaxPoints, TinyExtentPx, SimplifyStepPx,
// TextSkipBelowPx, TextSimplifyBelowPx
public sealed record QualityThresholds(
    double HatchMinAreaPx2, int HatchMaxPoints, double TinyExtentPx, double SimplifyStepPx,
    double TextSkipBelowPx, double TextSimplifyBelowPx);

public sealed record SelectionOptions(int MaxPoints = 2000, double MaxViewportFraction = 0.25);

public sealed record CacheOptions(double MarginPx = 128, int IdleRefineMs = 150);

public sealed record InteractionOptions(double WheelZoomBase = 1.2, double PickTolerancePx = 5);

public sealed record TextOptions(double WidthPerHeight = 0.6);
```

- 默认值必须与现状**逐值相等**（上表即现状），行为零变化。
- 消费方：`RenderItemIndex`（格参数）、`RenderItemDrawer`（LOD/预算/文本宽）、`DrawingCanvas`（缓存边距/精绘延时/文本边距）、`RenderSnapshotProvider`、`CanvasProjection` 无关。
- 兼容：既有 internal 构造/测试 seam 保留；新增可选 `RenderOptions` 参数，默认 `Default`。

### 3.2 载入与优先级

1. 内置默认（`RenderOptions.Default`）。
2. JSON 文件：
   - 工具：`--render-config <path>`。
   - View：环境变量 `CADAGENT_RENDER_CONFIG` 指向文件；未设则默认值。
   - JSON 采用 **camelCase、部分覆盖**（缺省字段取默认）。
3. 测试 seam 直接注入 options（优先级最高，仅测试/工具）。

错误策略：文件不存在 → 默认 + 警告；JSON 非法/越界 → 默认 + 警告（fail-open，不阻断打开图纸）。警告经状态栏/工具 stderr 暴露；不静默。

越界约束（加载时校验）：格数 1–4096、每项格数 1–1024、点数/面积/占比 >0、占比 ≤1、边距 ≥0、精绘延时 ≥0、文本宽高比 0.1–2。越界字段回退默认并警告。

---

## 4. 分布校准（只建议）

工具新增：

```text
CadAgent.PerfBaseline --calibrate --corpus <dir> [--out <dir>]
```

统计（每图、每专业聚合）：

- 图元级：每 kind 的屏幕投影面积、点数、文本长度×字高，在 fit / 2× / 8× 三个缩放下的 p50/p90/p99。
- 视口级：fit 视口内可见图元数、Hatch 点数总和、文本图元数、选中候选（点击命中 bbox）的点数/面积分布。
- 缓存级：128px 外扩命中率（平移步长 32/64/128px）、越界重建频率的模拟估计。

输出：

- 默认输出目录 `outputs/perf-baseline/generalization/`（`--out` 可覆盖）。

`suggested-render-options.json`：按启发式（如“Refined 保留 p95 可见图元数 ≤ N”反推面积/点阈值）给出建议值，附 `rationale` 字段。
- `calibration-report.md`：分布表、当前默认值在分布中的分位、“维持默认/建议调整”的结论。

硬规则：**不自动修改默认值**；建议值必须人工评审、解释并在 spec/PR 记录后才可入库。校准失败/语料缺失 → 报错退出，不产出半成品。

---

## 5. 对抗合成

工具新增 `--adversarial [--only <name>]`，场景与断言：

| 名称 | 内容 | 断言 |
|---|---|---|
| million-lines | 1,000,000 微线段（亚像素） | 不崩；交互帧/命中记录；索引↔线性一致 |
| text-storm | 50,000 文字（短+长混合） | 文本预算生效；不崩 |
| giant-hatch | 单 Hatch 100,000 点 | Bbox/Simplified 降级；不崩 |
| many-layers | 1,000 图层各 200 图元 | 隐藏层切换正确；帧记录 |
| deep-blocks | 5 层嵌套块 × 10,000 实例 | 展开计数与命中一致 |
| outliers | 内容 + 1e9 远点 | 索引格不退化到失效（命中仍有界） |
| dense-cluster | 10,000 重叠图元 | 命中预算触发 bbox；不崩 |
| non-finite | NaN/Inf 混入 | 跳过非有限点；无异常 |
| zero-length | 零长线/零半径弧 | 不崩；命中不误报 |
| dxf-only | 纯 DXF 输入 | 与 DWG 路径同指标口径 |

输出：每场景一行（items/build/index/frame/hit/内存/断言 PASS|FAIL）。断言失败只报告，不中断其余场景。

---

## 6. 正确性不变量

新增/扩展测试（语料缺失时 `Skip`，CI 仍绿）：

1. **索引↔线性命中等价**（扩展现有 property 语料）：语料每图抽 2,000 图元 + 合成对抗语料；10 随机种子 × 200 探针 × 容差 {0.5, 5, 50}px；索引结果与独立线性参考全等。
2. **LOD 语义不变**：同一点击/选中在 Interactive 与 Refined 下命中索引与 SelectedSource 相同。
3. **快照↔画布一致**：同 bounds/视口（1600×1000）Refined 结构一致（图元数、降级集合、bbox）；像素抽样对拍 ≤ 阈值（沿用现有像素 helper）。
4. **DXF 往返保真**：语料副本 `Load → SaveWorking → Reload` 后：顶层实体数、全空间 ComputeHash 不变；不一致 → 测试失败并输出首个差异句柄（暴露 Proxy/未知对象往返风险）。
5. **哈希投影变异**：对每个投影字段/实体类型（L/E/P/B/A/ADEF/Insert/Hatch/Unknown/Proxy）做单字段变异，必须改变哈希；取消变异恢复原哈希。
6. **census 信任转换**：Green→源内容变更→Yellow（重建/覆盖 sidecar）；只读目录可打开；损坏/伪造 sidecar fail-closed（已有，纳入语料级 E2E）。

不变量测试只验证正确性；性能数字不进单元测试断言（避免 flake），由工具与报告承载。

---

## 7. 非门禁性能回归工具

### 7.1 命令

```text
CadAgent.PerfBaseline --corpus <dir> [--recursive]
                     [--baseline <json>] [--compare]
                     [--tolerance <percent>] [--out <file.md>]
```

- `--corpus`：递归发现 `.dwg`/`.dxf`，跳过 `*.working.dxf`；按相对路径排序。
- `--baseline`：入库基线 JSON；`--compare` 时逐图/逐指标判定。
- `--tolerance`：允许退化百分比（默认 20）；时间指标用；正确性/加载失败一律 REGRESS。
- 退出码：工具错误/参数错误非 0；**性能判定不影响退出码**（非门禁）。

### 7.2 判定

| 条件 | 标记 |
|---|---|
| 指标恶化 > tolerance | REGRESS |
| 改善 > tolerance | IMPROVED |
| 其余 | PASS |
| 基线有、本次缺失 | MISSING |
| 本次新增 | NEW |
| 硬目标（<50/<2/<150）未达 | TARGET_MISS（不覆盖上述判定） |

重建仅记录，不参与判定。

### 7.3 基线 JSON

路径：`tools/CadAgent.PerfBaseline/baselines/headless-win11.json`（入库；无图、无绝对路径，仅相对语料键与 SHA-256）。

```json
{
  "schemaVersion": 1,
  "machineTag": "win11-headless-skia-1600x1000",
  "capturedAt": "2026-11-27",
  "dotnet": "net8.0（记录实际运行时版本）",
  "samples": 3,
  "drawings": {
    "structure/15#_t3.dwg": {
      "sha256": "…",
      "frameMs": 2.3, "hitPerItemMs": 0.007, "refinedMs": 118.0,
      "snapshotMs": 205.0, "rebuildMs": 121.0,
      "loadMs": 4100, "buildMs": 900, "indexMs": 25, "hashMs": 210,
      "memoryMB": 380
    }
  }
}
```

规则：基线只在明确“环境/口径未变”时刷新，刷新提交需附报告差异；跨机器比较只作观察，不作 REGRESS 依据（报告注明）。

---

## 8. 测试与门禁边界

- 单元测试：不变量（第 6 节）默认跑；语料依赖用例按 `CADAGENT_GENERALIZATION_CORPUS`（默认 `outputs/perf-baseline/corpus`）存在性 `Skip`。
- 全 sln 门禁保持绿（当前 2334/0/2）；本切片新增测试不得引入真实计时器/固定 Delay。
- 性能验收与回归工具均为本地手动执行，不入 CI。
- 语料与报告在 `outputs/`（ignored）；spec/计划/工具/基线 JSON 入库。

---

## 9. 里程碑

| 里程碑 | 内容 | 验收 |
|---|---|---|
| M1 语料与基线 | 复制 12 图 + manifest/SHA；`--corpus` 跑 3 次中位；三专业报告 + summary.json | 12 图全部产出指标；硬目标逐图判定 |
| M2 不变量 | 索引↔线性扩展、LOD 语义、快照一致、DXF 往返、哈希变异、census 转换 | 语料存在时全绿；缺失时 Skip |
| M3 阈值配置与校准 | RenderOptions + JSON 载入/校验/警告；消费方改造；`--calibrate` 报告 | 默认值逐值等同；注入 JSON 生效；校准输出建议值 |
| M4 回归工具与文档 | `--corpus/--compare`、基线 JSON、spec 注记、执行记录 | 对比输出正确；全 sln 绿；非门禁确认 |

---

## 10. 风险与限制

- **往返保真**：`SaveWorking`/`Reload` 对 Proxy/未知对象可能丢结构；M2 测试若失败，按“记录+披露或修复”处理，不得静默跳过。**（Task 6 已定型：丢失面不是 Proxy——是 null 块引用 Insert 被 writer 丢弃 + 非零角度 1-ULP 漂移，见下「跨机阻断项」。）**
- **语料偏差**：12 图仍来自同一项目；结论表述为“同项目多专业”，不外推为“任意大图”。
- **阈值建议的可信度**：启发式校准只能支撑人工决策；不自动应用，避免用性能换正确性。
- **资源**：12 图约 151MB，运行 20–40 分钟；`%TEMP%` 工作副本可能数 GB，必须清理。
- **机器口径**：headless 软件光栅、±40% 方差；基线 JSON 的跨机器比较仅观察。
- **既有 MISS**：快照 <150ms、交互档重建 <50ms 在电气两图仍未达；本切片验证“是否同档”，不承诺修复。
- **跨机阻断项（Task 6 复审登账；语料 gitignore → CI 不可见，仅本机可复现）**：DXF 往返保真两缺陷
  均为语料 gated（`CorpusTestLocator` 无语料时等价 Skip），CI 看不到红——合并/验收前必须修复或
  显式披露为接受限制，且换机执行需按 `outputs/perf-baseline/corpus/manifest.json`+SHA 重建同值语料：
  - **A 类 · 1-ULP 位数漂移**：非零 Insert/Arc 的 rotation/angle 经 `SaveWorking`（文本 DXF）→
    `Reload` 后漂移 1 ULP，`ComputeHash` 往返不自等——实测 10/12 图。影响：审计/churn 把纯往返误报
    为变更。检测：`dotnet test tests/CadAgent.Data.Tests --filter DxfRoundTripCorpusTests`（哈希列
    FAIL）；钉测 `DrawingSessionHashTests.Hash_NonZeroRotation_Drifts_AcrossTextRoundTrip_AClassDefectPin`。
  - **B 类 · null 块引用 Insert 静默丢失**：DwgReader 读入的块引用未解析 Insert（`Block==null`）
    被 **DxfWriter 整条不写出**（无异常无通知，`roundtrip-corpus.md` 附录句柄集合差判据
    `在写出件=no(writer未写出)`；类型直方图 `Insert@E -4/-2`）——design/16#3.7 丢 4 个、
    structure/15#_t3 丢 2 个。影响：工作副本二开即少实体、15#_t3 census=0 仍丢 → Green≠保真。
    检测：同上 filter（计数列 FAIL + 本产物附录）；机制探针 `DxfWriterFidelityProbeTests`。
  - 两类修复面都在 ACadSharp（写出精度/角度换算；null-block Insert 写出丢弃），不在本仓库可改点，
    是否升版/打补丁/换写出路径留 M4/Task 7 裁定。

---

## 11. 证据与命令

```bash
# M1
CadAgent.PerfBaseline --corpus outputs/perf-baseline/corpus --out outputs/perf-baseline/generalization/run.md
# M3
CadAgent.PerfBaseline --calibrate --corpus outputs/perf-baseline/corpus --out outputs/perf-baseline/generalization/
# M4
CadAgent.PerfBaseline --corpus outputs/perf-baseline/corpus \
  --baseline tools/CadAgent.PerfBaseline/baselines/headless-win11.json \
  --compare --tolerance 20 --out outputs/perf-baseline/generalization/regression.md
```

---

## 12. 交付判定

本切片完成需同时满足：

1. 12 图全部有指标；硬目标 PASS/MISS 逐图列明，无“忽略”。
2. 不变量测试在语料存在时全绿；DXF 往返结论明确。
3. 默认 RenderOptions 与旧行为逐值等同；JSON 覆盖可用且失败有警告。
4. 回归工具能对基线给出 PASS/REGRESS/IMPROVED，非门禁。
5. spec/计划/基线与执行记录入库；全 sln 门禁绿。

最终合并仍需用户显式批准。
