# 容差清单四项审结设计（G2-1，2026-12-31）

> 状态：已收口（审结，不改产品代码）
> 定位：对母表 `2026-12-31-capability-gap-remediation-design.md` §1.2 **G2-1** 列出的四项待审容差字面量逐一给出「改 `ScaleContext` / 不改 + 理由」的结论。
> 依据：母表 §1.2 G2-1；`src/CadAgent.Core/Cad/ScaleContext.cs`（v11.7.0 MIT 源）；现有 `ScaleContext` 接入面（`DimAudit`/`SceneBuilder`/`BlockFingerprint`/`PolygonNormalizer`）；对应测试类 `ScaleContextTests`、`AffineInverseTests`、`ManualRoomGeometryTests`、`LayoutViewportContextTests`、`ManualRoomServiceTests`、`AcadNativeLiveTests`。

## 0 判定原则

同一字面量出现在代码里不等于同一性质；按以下口径逐项定性：

1. **几何/比例相关（Class b）**：阈值作用于**图纸空间距离/面积/重合/吸附**，其合理量级随图幅跨度、文字高或坐标量级线性变化 → 具备换 `ScaleContext`（`GeomEps`/`CoincidentTol`/`CollinearTol`/`RelativeSpanEps`/`PointsSpan`…）的资格。
2. **结构性/数值性（Class a）**：阈值作用于**无量纲量**（矩阵行列式、角度弧度、比例系数）、**分母退化哨兵**（防除零/NaN）、**精确解析期望对读回的比较**（围绕浮点舍入噪声，与图幅无关）或**位流/结构比较** → 保留字面量并写明理由。
3. **领域契约已锁定为绝对毫米**：阈值所在子系统存在硬编码 mm 契约（如面积 `/ 1e6` 转 m²、写回噪声地板 `1e-6`、量化网格 `QuantumFloor = 1e-6` 且注明「量级 ≤1e6（毫米图纸全部常用坐标域）恒为 1e-6」），单项替换会造成同子系统两套单位口径 → 不改，写明契约来源。

判定目标：**只在证据表明存在单位依赖错判风险处动代码**；无证据的「为统一而统一」替换不做（会改哈希/行为，且与 `PolygonNormalizer` 既有零迁移口径冲突）。

## 1 四项结论总表

| # | 位置 | 当前字面量 | 性质 | 结论 | 理由摘要 |
|---|---|---|---|---|---|
| 1 | `src/CadAgent.Core/Cad/Affine.cs` L34 `TryInvertLinear` | `Math.Abs(det) < 1e-12` | 数值性（无量纲矩阵秩判据） | **不改** | 行列式是块缩放比（无量纲）；`ScaleContext` 派生的是图纸空间距离阈值，不适用；XML 注释已披露绝对值局限 |
| 2 | `src/CadAgent.Core/ManualRoomGeometry.cs` L25 `Eps = 1e-6`、L72 `IsAxisAligned eps = 1e-6` | `1e-6` | 几何（但领域契约锁 mm；链走容差由调用方参数 `tolerance` 主导） | **不改** | 人工设房子系统为 mm 契约（面积 `/ 1e6` 转 m²、归一量化地板 `1e-6`）；容差由用户参数（默认 10 mm）显式给定；纯几何 API 无 `ScaleContext` 可传；无单位错判证据 |
| 3 | `src/CadAgent.Core/SheetModel.cs` L52 `LayoutViewportContext.MinViewHeight = 1e-12`、L65 `CanMapModel` 中 `Math.Abs(TwistRadians) <= 1e-9` | `1e-12`、`1e-9` | 结构性（分母退化哨兵 / 角度弧度） | **不改** | `MinViewHeight` 是 `viewportHeight → paperHeight/viewHeight` 的除零守卫，非几何容差；`TwistRadians` 是弧度角，尺度不变；`ScaleContext` 无角度阈值，替换语义错误 |
| 4 | `src/CadAgent.Cli/CommandRouter.NativeLive.cs` L104 `BboxTolerance = 1e-6`（`CheckReadback` L807） | `1e-6` | 结构性（精确解析平移期望 vs 读回比对） | **不改** | 判据是 `b1[i] - b0[i] - delta` 的浮点舍入残差，不是几何判定；绝对 1e-6 的余量**随坐标量级递减**（按实测 ulp 口径，见 §2.4）：坐标量级≤1e6 时 ulp≈1.2e-10（余量≈3.9 个数量级）、1e8 时 ulp≈1.5e-8（约 1.8 个数量级）、1e9 时 ulp≈1.2e-7（b0/b1/delta 各带 ≤1 ulp 时最坏残差≈3.6e-7，余量仅≈2.8 倍、**不足 1 个数量级**）；常用 mm 制图纸坐标域（1e1–1e5）内余量 ≥4 个数量级；换成尺度相对会随图幅放宽守卫、削弱 fail-closed |

**结论：四项均判「不改」**——`ScaleContext` 接入面已覆盖全部具备单位依赖风险的几何/比例处（`DimAudit`/`SceneBuilder`/`BlockFingerprint`/`PolygonNormalizer`）；本清单四项分别为无量纲矩阵判据、mm 契约内用户容差主导的交互判定、分母/角度哨兵、读回舍入比对，均不满足「几何/比例相关且证据充分」的替换条件。改处（0 项）的前后等价性用例要求自动满足（详见 §4）。

## 2 逐项审结

### 2.1 Affine.TryInvertLinear（`src/CadAgent.Core/Cad/Affine.cs` L31–37）

```csharp
double det = A * D - B * C;
if (Math.Abs(det) < 1e-12) { inverse = default; return false; }
```

- **语义**：线性部 `[[A,B],[C,D]]` 的可逆性（秩 2）判定；`det = XScale·YScale`（旋转贡献为 1，镜像为负号），维度是与图纸单位无关的缩放比平方。
- **为何不用 `ScaleContext`**：`ScaleContext` 全部派生量（`GeomEps`/`CoincidentTol`/`CollinearTol`/`SnapTol`…）都是**图纸空间长度**阈值，输入是图幅跨度/文字高/`$INSUNITS`；矩阵元素是块定义→图纸空间的**无量纲比例**（同一图纸单位体系内 1:1，块缩放常见 0.01–1000）。把图幅阈值代入行列式判据量纲不符。
- **风险复核**：仅当块缩放比乘积 < 1e-12（如 XScale=YScale=1e-6，即块在图中亚微米级）才会误判不可逆；此类插入在 CAD 中本身为退化显示，且编辑器路径（`BlockEditMath`）对块缩放有界。`AffineInverseTests` 已钉住 `det=0` 与秩 1 必拒、常规/镜像/非均匀缩放必可逆（4 例）。XML 注释已披露「近奇异超大尺度矩阵（A~1e6）可能仍判为可逆」的绝对阈值局限——属已披露残差，不在本清单替换范围。
- **判定**：**不改**（数值性）；行为由 `AffineInverseTests` 锁定，本次无代码/测试改动。

### 2.2 ManualRoomGeometry（`src/CadAgent.Core/ManualRoomGeometry.cs`）

- **字面量**：
  - L25 `private const double Eps = 1e-6;` → 用于 `Validate` 零面积判据（`|SignedArea| < Eps`）与 `ProperlyIntersect` 叉积符号比较（`±Eps`）。
  - L72 `IsAxisAligned(..., double eps = 1e-6)` 默认值 → 边水平/竖直判定。
  - 链走容差在 L45/L55 是**显式参数 `tolerance`**（非字面量）：`ManualRoomService.Create(..., double tolerance = 10)` 传入，10 mm 为用户交互合同。
- **领域契约**：同子系统 `ManualRoomService` L63 `Math.Abs(SignedArea(...)) / 1e6` 固定把 mm² 换算成 m²；`PolygonNormalizer.QuantumFloor = 1e-6` 并注明「量级 ≤1e6（毫米图纸全部常用坐标域）恒为 1e-6」。人工设房是操作者在**当前模型空间**画封闭图形的交互入口，坐标系与 `ManualRoomService` 面积口径同域。
- **为何不改**：
  1. `Eps=1e-6` 只用于排除退化（零面积/相切交叉/对齐噪声），真实房间面积与边差比它大 6–10 个数量级；在 m 制图纸（房间坐标 3–30）或 km 制（0.003–0.03）下阈值仍远低于真实几何差异，无单位错判证据。
  2. 链走闭合判定由调用方 `tolerance`（默认 10 mm）主导——用户需求侧的容差语义就是 mm 绝对量；换成 `ScaleContext` 会把「容差」变成图幅函数，破坏现有 CLI/服务参数合同与既有用例（`ManualRoomGeometryTests` 钉 `tolerance: 10` 闭合、`5` 拒收）。
  3. 纯几何 API（无场景/`DrawingSession`/`ScaleContext` 入参），强行替换需穿透数据层新增上下文，收益无证据支撑。
  4. 与 `PolygonNormalizer` 的 mm 量化网格保持一致；仅本文件改相对阈值会在「设房间→归一→哈希」链内引入两套单位口径。
- **判定**：**不改**（mm 契约 + 用户参数主导）；行为由 `ManualRoomGeometryTests` 与 `ManualRoomServiceTests` 锁定，本次无代码/测试改动。

### 2.3 SheetModel / LayoutViewportContext（`src/CadAgent.Core/SheetModel.cs` L42–65）

- **字面量**：
  - L52 `public const double MinViewHeight = 1e-12;` → `IsDegenerate` 与 `ViewportTransform.ScaleOf` 判定视口视高是否退化（返回 `Scale=1` 快路径，避免 `paperHeight / viewHeight` 除零产 ±Infinity/NaN）。
  - L65 `Math.Abs(TwistRadians) <= 1e-9` → `CanMapModel` 判定「视图扭转为零」。
- **为何不改**：
  - `MinViewHeight` 是**分母退化哨兵**：量纲虽是图纸单位，但用途不是「几何距离比较」而是「此比例是否可算」的数值守卫。它已有集中常量并由装配层复用（注释明确「勿再硬编码 1e-12」），换成图幅相对值反会让退化判定依赖图幅（如超大图幅把正常小视高误判退化）。
  - `TwistRadians` 是**弧度角**，旋转不变性不随坐标缩放；`ScaleContext` 不提供角度阈值，硬套 `CoincidentTol` 之类长度阈值属量纲错误。1e-9 rad ≈ 5.7e-8°，仅用于把存储噪声级旋转视为零。
  - 既有 `LayoutViewportContextTests` 已钉边界：`twist = ±1e-9` 可映射、`±1.0000001e-9` 拒（`Context_TwistBoundary`）；`ViewHeight = 0/NaN/1e-12` 退化（`Context_DegenerateViewHeight_IsObservable_ScaleOne_MapsToTarget` 等）。
- **判定**：**不改**（结构性：分母哨兵 + 角度）；本次无代码/测试改动。

### 2.4 NativeLive `BboxTolerance`（`src/CadAgent.Cli/CommandRouter.NativeLive.cs` L104、L807）

```csharp
private const double BboxTolerance = 1e-6;
...
if (!(Math.Abs(b1[i] - b0[i] - deltas[i]) <= BboxTolerance))
    return $"move {exp.Handle} bbox 位移不符（...）";
```

- **语义**：`CheckReadback` 的 move 读回验证——期望值 `b0 + (Dx, Dy, 0, Dx, Dy, 0)` 是**解析精确平移**，`b1` 是 CAD 读回 bbox；判据是二者之差的浮点残差，必须接近 0。非有限守卫（`!(... <= tol)`）保证 NaN/Inf 分量 fail-closed。
- **为何不改**：
  - 不是几何容差而是**读回正确性窗口**：它要抓的是「平移没生效/用错 dx/读回旧值」这类量级远超 1e-6 的错误；换成 `ScaleContext` 派生值（随图幅增大）只会把窗口放宽、降低对静默错位的敏感度，与 fail-closed 目标相反。
  - 绝对 1e-6 的余量**随坐标量级递减**（与 §1 表第 4 行同口径）：double 在 1e6 处 ulp≈1.2e-10（余量≈3.9 个数量级）、1e8 处≈1.5e-8（约 1.8 个数量级）、1e9 处≈1.2e-7（b0/b1/delta 各带 ≤1 ulp 时最坏残差≈3.6e-7，余量仅≈2.8 倍、**不足 1 个数量级**）；mm 制图纸平移量通常 1e1–1e5（余量 ≥4 个数量级）。无证据显示单位/量级导致错判。
  - 该守卫在 CLI 读回栈内，无场景图幅/文字高上下文可构造 `ScaleContext`；另 `AcadNativeLiveTests` L25 明确「镜像生产 `CommandRouter.NativeLive.CheckReadback` 的 `BboxTolerance=1e-6`」，字面量属生产↔测试共钉合同。
- **邻近说明（不在四项清单内）**：`src/CadAgent.TArchBridge/ExplodeReplaceCommand.cs` L50 另有同名 `BboxTolerance = 1e-3`，用于炸开前后 bbox 外扩检查（仅 X/Y，绝对 mm 松弛，只告警/披露）；同属绝对几何松弛而非比例判定，一并维持不改，待后续独立评估。
- **判定**：**不改**（结构性读回舍入比对）；行为由 NativeLive 相关用例与 `AcadNativeLiveTests` 锁定，本次无代码/测试改动。

## 3 为何本清单不含「改」项（反例对照）

`ScaleContext` 已被正确接入的地方与本清单四项的性质对照：

| 已接入处 | 为何需要 `ScaleContext` | 本清单四项为何不同 |
|---|---|---|
| `SceneBuilder`（零长段过滤） | 图纸空间段长判定，1e-9 在量化噪声下失效（已证事故） | #1 行列式无量纲；#4 是读回期望差 |
| `BlockFingerprint`（退化判定/阈值） | 坐标量级跨度 1e-4–1e8，绝对地板会误滤/误留 | #2 领域契约为 mm 且用户参数主导；#3 是角度/分母哨兵 |
| `PolygonNormalizer`（量化步长） | 随坐标量级×1e-12 派生并吸附档位，mm 域恒 1e-6 零迁移 | #2 与其共用 mm 域，保留字面量才与其一致 |
| `DimAudit`（锚点/链距离） | 图幅跨度与文字高差异大，阈值须同变 | — |

即：G2-1 的验收语义是「逐项定性」，不是「把字面量全部替换」。

## 4 等价性/锁定用例与门禁

- 变更项：**0 项**（四项均不改）→ 「改处前后等价性用例」无新增；为保证结论不漂移，本审结依赖既有覆盖用例（定向跑，记录于任务报告）：
  - `AffineInverseTests`（4 例）：常规/镜像/非均匀缩放可逆恢复、零/秩 1 拒收、Identity 逆平移清零。
  - `ManualRoomGeometryTests` + `ManualRoomServiceTests`：闭合/圆/四边链走、容差 10 vs 5 边界、自交/零面积/非四边形拒收、`IsAxisAligned` 对齐/旋转。
  - `LayoutViewportContextTests`：`twist ±1e-9` 边界、视高退化、`CanMapModel`/`Scale`/互相逆。
  - `AcadNativeLiveTests`（真机/标本门控）：读回 bbox 位移容差镜像 `1e-6`。
- 未改任何代码/测试/golden/断言 → 全量门禁行为不变（具体计数由本任务定向测试与控制器全量门禁记录；本任务不跑全量）。
- **门禁数字来源口径**：本审计文档**不记录任何全量门禁计数**；任何全量门禁数字（通过/失败/跳过）均由 **runner（控制器全量门禁）提供**，并在对应任务报告中标注来源；本文档不得把 runner 提供的数字写死成审计结论。

## 5 残差与披露

- 四项「不改」均为**有理由的维持**，不是「保持披露」冒充已修：每项写明性质、判据与锁定用例。
- `Affine.TryInvertLinear` 的近奇异大尺度局限（A~1e6 可能仍判可逆）保持原披露；如未来出现真实超大缩放块编辑问题，再按「相对矩阵范数」判据单独立改（非 `ScaleContext`）。
- `ManualRoomGeometry` 在非 mm 单位体系图纸（如纯 m 制小房间、km 制）下阈值数值上仍可用（余量 6+ 数量级），但面积换算 `/1e6` 等子系统契约不在本审计范围；若需多单位人工设房，应连同 `ManualRoomService` 一并立 spec。
- 本审计为 docs-only：不改产品代码/测试/golden；不改 `ScaleContext.cs` 及其既有接入面。

## 6 参考索引

- 母表：`docs/superpowers/specs/2026-12-31-capability-gap-remediation-design.md` §1.2 G2-1、§2 汇总表
- `ScaleContext`：`src/CadAgent.Core/Cad/ScaleContext.cs`、`tests/CadAgent.Core.Tests/ScaleContextTests.cs`、`THIRD-PARTY-NOTICES.md`
- 审结对象：`src/CadAgent.Core/Cad/Affine.cs`、`src/CadAgent.Core/ManualRoomGeometry.cs`、`src/CadAgent.Core/SheetModel.cs`、`src/CadAgent.Cli/CommandRouter.NativeLive.cs`
- 锁定用例：`tests/CadAgent.Core.Tests/AffineInverseTests.cs`、`tests/CadAgent.Core.Tests/ManualRoomGeometryTests.cs`、`tests/CadAgent.Core.Tests/LayoutViewportContextTests.cs`、`tests/CadAgent.Adapters.Acad.Tests/AcadNativeLiveTests.cs`、`tests/CadAgent.Data.Tests`（`ManualRoomServiceTests`）
