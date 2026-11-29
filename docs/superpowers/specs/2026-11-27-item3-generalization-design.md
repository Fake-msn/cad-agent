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

新增/扩展测试（语料缺失时**静默返回**，CI 仍绿但计为 Passed 而非 Skipped——见 §8「CI 可见性」）：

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

形态与入库文件逐键一致（下列数值即 `structure/15#_t3.dwg` 真实条目；其余 11 键同形）：

```json
{
  "schemaVersion": 1,
  "machineTag": "Microsoft Windows 10.0.26320|8cpu|headless-skia-1600x1000",
  "capturedAtUtc": "2026-11-29T06:37:04.357108Z",
  "framework": ".NET 8.0.34",
  "os": "Microsoft Windows 10.0.26320",
  "samples": 3,
  "drawings": {
    "structure/15#_t3.dwg": {
      "name": "15#_t3.dwg",
      "kind": "drawing",
      "sourceBytes": 19711645,
      "itemCount": 10502,
      "frameMs": 1.3827,
      "hitPerItemMs": 0.00064085,
      "refinedMs": 24.5574,
      "snapshotMs": 77.3705,
      "snapshotColdMs": 77.2656,
      "rebuildMs": 19.2308,
      "loadMs": 15733.8226,
      "buildMs": 166.5197,
      "indexMs": 1.7848,
      "hashMs": 736.0154,
      "memoryMb": 537,
      "sha256": "93C00C9F401F9CF1EE96E62327DF6EE0998670868AF2CC4DF4DC9A5587DAA13F"
    }
  }
}
```

字段口径（以实现为准，Task 1 裁定「实现胜出、示例随实现」）：

- 顶层键固定为 `schemaVersion/machineTag/capturedAtUtc/framework/os/samples/drawings`；
  `capturedAtUtc` 为 ISO-8601 UTC 时刻（非日期）、`machineTag` 含 OS·CPU·渲染口径。
- `drawings` 的键 = **正斜杠相对语料路径**（`structure/15#_t3.dwg`），与 `manifest.relativePath` 同口径。
- 条目内时间单位统一 **毫秒**（`frameMs/hitPerItemMs/refinedMs/snapshotMs/snapshotColdMs/rebuildMs/loadMs/buildMs/indexMs/hashMs`）；
  `memoryMb` 为整数 MB；`snapshotMs` = **暖值（重复 2 次取最小，判定用）**、`snapshotColdMs` = 冷值信息项。
- 除时间/内存外另有 `name`（文件名）、`kind`、`sourceBytes`、`itemCount`、`sha256`（大写十六进制）。

规则：基线只在明确“环境/口径未变”时刷新，刷新提交需附报告差异；跨机器比较只作观察，不作 REGRESS 依据（报告注明）。

---

## 8. 测试与门禁边界

- 单元测试：不变量（第 6 节）默认跑；语料依赖用例按 `CADAGENT_GENERALIZATION_CORPUS`（默认 `outputs/perf-baseline/corpus`）存在性**静默返回**。
- **CI 可见性（重要，勿误读）**：语料不在场时这些用例走 `if (drawings.Count == 0) return;` 直接返回，
  xUnit 把它们计为 **Passed，而不是 Skipped**——原因是本仓库统一使用 **xUnit 2.5.3**，该版本没有运行时
  `Assert.Skip`（v2 的跳过只有声明期 `[Fact(Skip = "…")]` 常量条件，无法按“磁盘上有没有语料目录”判定）。
  因此 **CI 全绿 ≠ 「真实图纸上不变量已验证」**：无语料时第 6 节六类用例一条也没跑。凡引用泛化结论
  （§13.1/§13.5）都必须注明其证据来自**本机语料在场**运行（`outputs/` 已 gitignore，见 §10 跨机阻断项），
  跨机验收前按 `outputs/perf-baseline/corpus/manifest.json`+逐图 SHA-256 重建同值语料后复跑。
- 全 sln 门禁基线（本切片起点）2334/0/2；项3b（T8/T9）后最终净门禁 **2465 通过 / 0 失败 / 15 跳过（总 2480）**——语料不变量 `DxfRoundTripCorpusTests` + `CensusCorpusTests` 已随 T8/T9 转绿，10 个测试工程全绿（Core 292 / View 684 / Data 717 / Cli 371+1跳 / Acad 167+14跳（真机环境不可用）/ Zwcad 16 / PerfBaseline 78 / Report 31 / Llm 33 / TArchBridge 76）。本切片新增测试不得引入真实计时器/固定 Delay。
- 性能验收与回归工具均为本地手动执行，不入 CI。
- 语料与报告在 `outputs/`（ignored）；spec/计划/工具/基线 JSON 入库。

---

## 9. 里程碑

| 里程碑 | 内容 | 验收 |
|---|---|---|
| M1 语料与基线 | 复制 12 图 + manifest/SHA；`--corpus` 跑 3 次中位；三专业报告 + summary.json | 12 图全部产出指标；硬目标逐图判定 |
| M2 不变量 | 索引↔线性扩展、LOD 语义、快照一致、DXF 往返、哈希变异、census 转换 | 语料存在时全绿；缺失时静默返回（Passed，非 Skipped——§8） |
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
  均为语料 gated（`CorpusTestLocator` 无语料时用例 `return` 静默返回；因 xUnit 2.5.3 无运行时 `Assert.Skip`，
  CI 里计为 **Passed 而非 Skipped**，见 §8），CI 看不到红——合并/验收前必须修复或
  显式披露为接受限制，且换机执行需按 `outputs/perf-baseline/corpus/manifest.json`+SHA 重建同值语料：
  - **A 类 · 1-ULP 位数漂移**：非零 Insert/Arc 的 rotation/angle 经 `SaveWorking`（文本 DXF）→
    `Reload` 后漂移 1 ULP，`ComputeHash` 往返不自等——`roundtrip-corpus.md` 哈希列 **12/12 FAIL**，其中
    纯 A 类（仅哈希红）**10/12**、另 2 图与 B 类叠加。影响：审计/churn 把纯往返误报
    为变更。检测：`dotnet test tests/CadAgent.Data.Tests --filter DxfRoundTripCorpusTests`（哈希列
    FAIL）；原钉测 `Hash_NonZeroRotation_Drifts_AcrossTextRoundTrip_AClassDefectPin` 已在 Task 9 翻为
    `Hash_NonZeroRotation_SurvivesTextRoundTrip_AfterF12Quantization`（跨往返 Equal + 漂移仍 ≤1e-9）。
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

---

## 13. 泛化验证结果

> 数据来源（全部为生成文件，非估算/占位）：12 图基线 `tools/CadAgent.PerfBaseline/baselines/headless-win11.json`
> （capturedAtUtc 2026-11-29，schemaVersion 1，camelCase/正斜杠键，`.NET 8.0.34` · Win10.0.26320 · 8cpu ·
> headless Skia 1600×1000，逐图 SHA-256 与 `outputs/perf-baseline/corpus/manifest.json` 一致）；跨运行
> 对比 `outputs/perf-baseline/generalization/{regression.md,selfcompare-new.json.md}`；M1 首轮
> `outputs/perf-baseline/generalization/summary.json`（2026-11-27）；校准 `calibration-report.md`/
> `suggested-render-options.json`；对抗 `adversarial.md`；不变量 `roundtrip-corpus.md`/`census-corpus.md`
> 与 `dotnet test`（Data 703/705、View 682/682、PerfBaseline 78/78，日志 `outputs/perf-baseline/t7-{data,view,tool}.log`）。
> 判定口径（spec §2.2）：交互帧 <50ms、命中 <2ms/次、Refined <150ms、快照 RenderPng **暖值** <150ms；
> 模拟重建/加载只记录不判定。snapshot 列按来源标 **暖(冷)**，新基线暖值即 `snapshotMs`（判定用）、
> 冷值为 `snapshotColdMs`（信息项）。

### 13.1 十二图逐图指标（项3b 现状 run，2026-11-29）

| 相对路径 | items | frame med | per-hit | refined | snapshot 暖(冷) | 模拟 rebuild med | frame/hit/refined/snapshot（50/2/150/150） |
|---|---|---|---|---|---|---|---|
| design/16#3.7.dwg | 46,937 | 2.85ms | 0.0037ms | 101.6ms | 230.8 (451.3)ms | 75.0ms | ✓/✓/✓/**snapshot MISS** |
| design/17#3.7.dwg | 48,166 | 3.32ms | 0.0033ms | 78.6ms | 189.5 (195.0)ms | 71.8ms | ✓/✓/✓/**snapshot MISS** |
| design/B户型 3.7.dwg | 958,135 | 1.89ms | 0.0105ms | 1359.0ms | 1504.2 (1508.8)ms | 1209.0ms | ✓/✓/**refined MISS**/**snapshot MISS** |
| design/图纸目录.dwg | 57,252 | 3.64ms | 0.0009ms | 114.6ms | 327.0 (380.9)ms | 83.0ms | ✓/✓/✓/**snapshot MISS** |
| plumbing/水初-B户型（有签名）.dwg | 143,785 | 2.51ms | 0.0019ms | 216.3ms | 289.0 (292.5)ms | 200.2ms | ✓/✓/**refined MISS**/**snapshot MISS** |
| plumbing/水初-地下室（退1700版）(给排水)（有签名）.dwg | 48,170 | 1.78ms | 0.0017ms | 83.4ms | 149.7 (153.3)ms | 80.9ms | ✓/✓/✓/✓（暖 149.7<150，冷 153.3>150） |
| structure/14#_t3.dwg | 10,361 | 1.59ms | 0.0006ms | 22.2ms | 76.7 (79.1)ms | 19.5ms | 全 ✓（verified-empty 信任路径） |
| structure/15#_t3.dwg | 10,502 | 1.38ms | 0.0006ms | 24.6ms | 77.4 (77.3)ms | 19.2ms | 全 ✓ |
| structure/16#_t3.dwg | 12,130 | 2.79ms | 0.0003ms | 25.8ms | 74.3 (80.7)ms | 22.1ms | 全 ✓ |
| structure/17#_t3.dwg | 12,464 | 1.73ms | 0.0010ms | 22.7ms | 75.2 (75.2)ms | 19.7ms | 全 ✓ |
| structure/18#_t3.dwg | 9,889 | 1.61ms | 0.0006ms | 18.8ms | 72.2 (72.2)ms | 17.5ms | 全 ✓ |
| structure/19#_t3.dwg | 14,844 | 2.21ms | 0.0010ms | 34.2ms | 92.2 (84.9)ms | 27.5ms | 全 ✓ |

- 达标面：**frame 12/12、hit 12/12** 全 PASS（blit 复用帧最慢 3.64ms、命中最慢 0.0105ms/次）；
  **refined 10/12**（B户型 1359.0ms、水初-B 216.3ms 越 150ms）；**snapshot（暖）7/12**（16#、17#、
  B户型、图纸目录、水初-B 越 150ms；水初-地下室暖 149.7ms 恰达标、冷 153.3ms 不达标——判定按暖值）。
- TARGET 合计 **7**（refined 2 + snapshot 暖 5），与新基线 selfcompare 的 `TARGET_MISS=7` 逐行一致
  （`selfcompare-new.json.md`）。structure 六图（含 14#_t3 verified-empty 真实首证）四指标全达标。

### 13.2 M1 → 回归 run 跨运行差异（非门禁，仅作观察）

- 工具汇总（`--baseline summary.json --compare-current headless-win11.json --tolerance 20`，rc=0）：
  **REGRESS=4 IMPROVE=9 TARGET_MISS=7**（`regression.md`/`regression.log`）。
- **口径变更须先剔除**：M1 `summary.json` 的 `snapshotMs` 存**冷值**，新基线存**暖值**——二者差即冷/暖差，
  非性能变化。故 **snapshotMs 不计入本次 REGRESS/IMPROVE 证据**；其中 16#(603→231)、B户型(2085→1504)、
  图纸目录(412→327) 三行是「IMPROVE+TARGET_MISS」，实为冷→暖口径产物，**不得读作真实改善**。
- **剔除 snapshot 后的跨运行口径**：REGRESS=4、IMPROVE=6、TARGET_MISS=2（仅 refined）。四条 REGRESS 全为
  毫秒级 blit 帧/命中噪声（16# frame 2.19→2.85、17# frame 2.22→3.32、17# hit 0.003→0.003、
  16#_t3 frame 2.13→2.79），幅度落在 §10 登记的 **±40% 单机方差**带内，**无信号级退化**；六条 IMPROVE 亦为
  blit 帧/命中抖动。refined/snapshot 的绝对目标判定两次运行结论一致：**B户型 refined（M1 1517→新 1359，
  均 MISS）、snapshot（均 MISS）一致；水初-B refined（216→216，均 MISS）、snapshot（均 MISS）一致**——
  冷全量绘制瓶颈跨运行可复现，非偶发。
- 自反对照（同新基线自比 `--baseline new --compare-current new`）：REGRESS=0 IMPROVE=0 TARGET_MISS=7
  （`selfcompare-new.json.md`），证明差异全部来自跨运行方差而非判定逻辑漂移。

### 13.3 阈值校准结论（`--calibrate`，只建议）

- 实测 p10 三项**全部低于各自夹取区间下限** → 夹取，无一项落入带内：p10(Hatch 面积 px²)=0.001–0.196 < 0.5、
  p10(MinExtentPx)=0.006–0.047 < 0.25、p10(SegmentPx)=0.006–0.043 < 0.25（`calibration-report.md`，
  12 图 fit 档样本直算，非锚点外推）。建议值 0.5 / 0.25 / 0.25 仅说明语料左尾远比默认更细。
- p95(HatchPoints) 实测合并建议 **5301**（带内上中位、无插值）vs 默认 **2000**，差约 **2.65×**（放宽降级方向）。
- **决策：默认值维持（defaults RETAINED，`suggested-render-options.json` applied=false）**。理由：三条 p10 建议
  被下限钉死、信息量≈0；方向一致偏「保留更多图元」，会加重 13.1 定位的冷全量绘制瓶颈（B户型/水初-B 的
  refined·snapshot MISS 正靠这些降级保护）；§13.5 两例保真红已由 Task 8/9 关闭（往返 12/12 OK），四类
  正确性不变量全绿、无「现默认过度降级」的正确性证据。人工评审可用
  `--render-config` 注入 suggested 节做按专业试验。

### 13.4 对抗合成（`--adversarial`，1 样本口径）

> 引用口径 = **现行产物** `outputs/perf-baseline/generalization/adversarial.md`（生成 2026-11-28 01:48:03，
> 即 `RenderModelBuilder.Bounds` 非有限守卫修复 **之后**的重跑，`adversarial.log` 收尾
> `cases=10 pass=10 fail=0 (non-gating)`、口径 `samples=1 … hits=2000 probeGrid=16x16 tolPx=[0,2,5]`）。
> 下列每个数字逐字取自该表。

- **10/10 正确性 PASS**：索引↔线性 16×16×3 容差逐点全等、无异常逃逸（含 ±Inf/NaN、零长退化、1e9 离群
  `outlier probe: 4/4 hits #100000` 定向溢出表探针、10,000 项重叠簇）。
- 最差 refined 冷帧 **1424.5ms（million-lines，1,000,000 项，index build 316.3ms，记录不判定）**；
  次高 **many-layers 262.1ms（200,000 项）**；hit 最差 **0.246ms/次（dense-cluster，10,000 同 bbox 全扫
  37 命中，仍 <2ms）**。
- pan blit 实测区间 **1.5ms（non-finite）–2.2ms（many-layers）**（9 个有帧数据的场景逐值：million-lines
  2ms、text-storm 1.7ms、giant-hatch 1.7ms、many-layers 2.2ms、dense-cluster 1.8ms、outliers 1.8ms、
  non-finite 1.5ms、zero-length 1.8ms、dxf-only 1.9ms；deep-blocks 无帧），全部远优于 50ms 目标；
  12 图真实语料侧交互帧最慢 3.64ms（§13.1）同样全 PASS。
- memory 列（PeakWorkingSet64 增量）：million-lines **422MB**、many-layers **90.6MB** 为峰值头两名；
  text-storm 40.1MB、outliers 36.1MB、giant-hatch 5.8MB、dense-cluster 5.8MB、zero-length 4.2MB、
  non-finite/deep-blocks/dxf-only 0MB（`adversarial.md`）。
- deep-blocks 对帧/命中口径 **vacuous by design**：产物注记 `topEntities=10000 expandedItems=0 skipped=10000`
  → `empty item set (expansion guard?) - probes/frames vacuous`（`MaxInsertDepth=2` 把 5 层链截为空集，
  防指数展开属设计行为）。该行 PASS 只证明「展开有界、不崩、不误报」，**深度守卫本身由
  `tests/CadAgent.View.Tests/RenderModelTests.cs` 的
  `Build_TwoLevelNestingWithLeafGeometry_ExpandsToExactGeometryCount`（items=16/skipped=1）与
  `Build_FiveLevelChain_DepthGuardZeroItemsAllSkipped`（items=0/skipped=10000）两例钉全，
  不由 perf 数字承载**。

### 13.5 正确性不变量（语料在场，全 12 图）

- **索引↔线性**（10 随机种子×200 探针×容差{0.5,5,50}）、**LOD 语义**（Interactive≡Refined 命中/SelectedSource 全等）、
  **快照↔画布**（同 rect/1600×1000/Refined 帧计数 ±1、像素抽样差异率 <2%、降级集合两侧一致且语料确有≥1次真实降级）、
  **哈希投影变异**（11 类单字段变异必改哈希）——全部通过。
- **census 状态**（`census-corpus.md`）：12 图 Load/二开/只读目录与 sidecar Save 全 True、verified-empty
  六图二开成功；但**判定列 10/12 OK、2/12 FAIL**——design/16#3.7 二开 1263→1259、structure/15#_t3 440→438，
  即下条 B 类丢实体在 census 侧同样显红（15#_t3 `TotalCount=0`/verifiedEmpty=True 仍丢 → **Green≠保真**）。
  Data 曾为 703/705（两例红 = `DxfRoundTripCorpusTests` + `CensusCorpusTests`，与本条同源）；Task 8/9 后
  两套件转绿，往返计数+哈希 12/12 OK（`roundtrip-corpus.md`）。
- **DXF 往返 0/12 通过 → 两类真实缺陷（不弱化、套件红即此）**（`roundtrip-corpus.md`）：
  - **计数 OK / 哈希 FAIL 逐列读数**：`哈希` 列 **12/12 FAIL**、`计数` 列 **2/12 FAIL**；即「纯 A 类（计数 OK、
    仅哈希红）」**10/12**，另 2 图（design/16#3.7、structure/15#_t3）两类叠加（计数 FAIL + 哈希 FAIL，
    `值漂移行数` 列分别 54 / 1 行）。下文「A 类 10/12」即此纯 A 类口径。
  - **A 类 · 角度文本往返 1-ULP 漂移**：非零 Insert rotation / Arc start·endAngle 经 SaveWorking（文本 DXF）
    →Reload 后漂移 1 ULP（如 5.55735600025493→…931），`ComputeHash` 往返不自等——审计/churn 会把纯往返误报为变更。
    会话内哈希仍严格稳定（修订缓存）；**Task 9 已修复跨往返不等**：`ProjectEntity` 全部浮点改 F12（1e-12 量子），
    往返后哈希自等。钉测 `Hash_NonZeroRotation_SurvivesTextRoundTrip_AfterF12Quantization`
    （Task7 加固：新增「每角度分量 |Δ| ≤ 1e-9」量级断言，使 A 类量级由测试而非语料表承载）。
  - **B 类 · DxfWriter 静默丢弃 null 块 Insert = 静默数据丢失（2/12）**：design/16#3.7 丢 4 个、structure/15#_t3 丢 2 个
    模型空间 `Insert@E`（DwgReader 悬空块引用 `Block==null`），类型限定写出件判据 6/6 `在写出件=no(writer未写出)`
    ——DxfWriter 整条不写出、无异常无通知。**15#_t3 census=0（Green）仍丢 2 实体 → Green≠保真**，直接冲击
    sidecar 信任与工作副本可编辑性。检测：`dotnet test tests/CadAgent.Data.Tests --filter DxfRoundTripCorpusTests`。
  - **已选修复方向（用户裁定，同 PR 内闭合 项3b）**：B 类 → 写出**占位实体保留句柄**（保数据、reader 读回为可识别未解析
    引用；拒写方案未选）；A 类 → `ComputeHash` 投影浮点 **F12 量化**（12 位小数＝**绝对 1e-12 量子**，吸收观测到的 1-ULP 角度漂移）。
    **验收口径：DXF 往返 12/12 转绿**（计数列 + 哈希列全 OK），届时两套件红归零、`_AClassDefectPin` 由 NotEqual 翻 Equal。
  - **Task 8 已修复（B 类，占位保留）**：`DrawingSession.PrepareDanglingInserts()` 在 `SaveWorking`/`CaptureState`
    前把 `Block==null` 的 Insert 挂到空块记录 `CADAGENT$NULLBLOCK`（`Insert.Block` 非公共 setter → 反射赋值；setter
    缺失即抛、绝不静默退回丢弃），占位块不进 `B|` 投影、`E|` 块名段按占位名归一 null（保真不被读成内容变更）。
    实测：`design/16#3.7` **1263→1263**、`structure/15#_t3` **440→440**（丢失 0）；探针 `NullBlockInsertPlaceholderTests`
    证句柄字符串逐字保持（`9F5A1`）、图层/插入点/缩放/旋转等值。状态栏披露「悬空块引用 N 个已占位保留」（N=0 不显示）。
    **残余**：占位块无几何 → 渲染与修复前一致（保数据不保显示）。
  - **Task 9 已修复（A 类，F12 量化）**：`ProjectEntity` 40 处浮点格式由 `R` 改 `F12`（仅哈希投影，命中/编辑语义不变）；
    语料 12/12 往返计数+哈希全 OK，`CensusCorpusTests` 同步转绿，Data 套件红面归零。
    **口径披露**：所有图纸哈希值因此改变（F12 文本≠R 文本）；历史审计条目保持原值、不追溯重算；
    1e-12 以内的几何改动不再可区分（施工图毫米量级下远低于任何可见/可审计变更）；
    回归基线 `headless-win11.json` 已按新口径重刷。**代价（信息项、非判定指标）**：冷哈希耗时变化区间
    **−39%…+68%**（抽样 16#3.7 308→356ms、17#3.7 307→419ms、14#_t3 162→226ms、18#_t3 160→270ms；F12 文本化比 R 慢，
    部分图因旧基线噪声偏高反而下降），仍在亚秒级，且哈希缓存命中重复计算 O(1) 不受影响。
    **F12 适用边界（必须随代码一起读）**：量子是绝对的，`|v| ≥ 2^13(≈8192)` 时 1 ULP ≥ ~1.8e-12 已超过量子，
    大量级坐标若出现 1-ULP 漂移**仍会改变哈希**。当前安全依赖 ACadSharp 3.8.35 对非角度 double（坐标/半径/缩放/字高，
    含 1e5–3.5e6）往返逐位精确写出——探针实测 0 漂移，实际漂移只在 Insert.Rotation / Arc.StartAngle 的度↔弧度换算。
    升级 ACadSharp 或向投影加入 OCS 变换/派生几何字段时必须重验。
    **残余（披露）**：`DeepReadViewModel` 用 overlay 盖章的旧 R 口径哈希对比现哈希 → 旧 overlay 报
    `IsCurrentDrawing=false`，直到下轮 `--explode` 重刷；属一次性迁移成本，不影响审计链（链只校验 AuditEntry 自身哈希）。

### 13.6 结论与边界

- 本切片结论限定为「**同项目 3 专业 12 图**（design 4 / structure 6 / plumbing 2）已验证」：**交互与命中 12/12 达标**、
  structure 六图四指标全达标（含 verified-empty 真实首证），泛化缺口集中于**冷全量绘制路径**（超密 958k 项 B户型
  refined 1359ms、snapshot 1504ms 与中量 144k 项水初-B refined 216ms）。
  **禁止外推为「任意大图可泛化」**——语料仅一个项目的 12 图，未覆盖异形结构、非天正源、超 GPU/真实窗口口径。
- **CI 盲区（勿把绿色读成已验证）**：语料与往返/census 红均在 gitignore 的 `outputs/` 下，CI 不可见——
  `CorpusTestLocator` 无语料时用例 `return` 静默返回，而 **xUnit 2.5.3 没有运行时 `Assert.Skip`**，
  这些用例在 CI 里报的是 **Passed，不是 Skipped**：绿只说明「没有代码级回归」，**不代表六类不变量在真实图纸上成立**。
  跨机验收前须按 `outputs/perf-baseline/corpus/manifest.json`+逐图 SHA-256 重建同值语料后复跑
  （spec §10 跨机阻断项、§8「CI 可见性」）。
- **基线口径**：`headless-win11.json` 为单机 headless 软件光栅、DPI 隐含、±40% 方差；跨机器比较只作观察，
  不作 REGRESS 依据。快照判定取暖值、冷值仅记录，两列均入库以免混读。
