# 性能与保真残余（切片 #4）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把 95.8 万图元图的快照超时变成可复测的分段数据与显式披露，并把往返语义签名/ComputeHash 扩到 Ellipse/Spline/Dimension/Leader/RasterImage 五类 + 整圆弧区分 + 有理样条文件级往返。

**Architecture:** 保真半边＝在生产 `DrawingSession.ProjectEntity` 与测试 `SemanticEntity` 两个既有 switch 各加五类分支与整圆弧标记，判别力由逐字段变异 + 文件级往返用例钉住；性能半边＝`RenderSnapshotProvider` 加分段时间 seam → `CadAgent.PerfBaseline` 采集并写入基线 JSON（可空新增字段，Compare 按 N/A 只记录）→ `RenderOptions` 加按展开图元数选档的 tier（默认零变化）→ 12 图语料重跑刷新基线 + 协议文档披露。

**Tech Stack:** C# / .NET 8、ACadSharp 3.8.35、xunit 2.5.3（Data.Tests 另用 Xunit.SkippableFact）、Avalonia headless（View.Tests）。

**Spec:** `docs/superpowers/specs/2026-12-15-perf-fidelity-residual-design.md`（权威）。

## Global Constraints

- D4-1 性能＝**只做可解释+披露**：不承诺 <150ms；不做瓦片/增量/异步快照；不得为过线调宽阈值而不披露。
- D4-2 保真＝核心扩面；属性级丢失 writer/reader 机制判定、DxfRecordName 真实背书**不做**。
- D4-3 有理样条样本＝语料优先+合成兜底；合成件必须标注 `SyntheticFile`，不冒充真实语料。
- D4-5 扩面改变哈希值＝接受并披露；**不做哈希版本化**。
- 判别力不假绿：五类逐字段变异必改签名/哈希；整圆弧 `end=0` 与 `end=2π` 签名必须不同。
- 默认零变化：tier 默认档与既有阈值逐值相等（`LargeMinItems=0` → 永不切档）；新指标缺省不改变既有判定。
- ACadSharp 3.8.35 事实（已核）：图像类是 `RasterImage`（无 `Image`）；`Dimension` 无 public ctor（`GetType().Name` 恒为子类名，switch 用 `case Dimension dim:` 兜子类）；顶层 `Spline` **无 `IsRational`**（用 `Flags.HasFlag(SplineFlags.Rational)` / `Weights.Count`）。
- 往返不保真字段**禁止投影**：`Spline.Flags1`、`RasterImage.ClipMode`/`ClipType`（只读）、`Leader.AssociatedAnnotation`。
- Arc 角度 DxfWriter 归一化实测：负角 `+2π`；`>2π` 减 2π 倍数；`[0,2π]`（含恰 2π）原样。合成整圆弧用例只用 `start=0,end=2π`。
- 语料/图纸/报告不入 git、不上传；交付物脱敏两查（任意盘符 `[A-Za-z]:[\\/]` + 机名）。
- 门禁：主检出基线 **3287 通过 / 0 失败 / 17 跳过**（`--filter "FullyQualifiedName!~Zwcad"`）；新用例只增不减。
- 提交署名用环境变量（`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`），不改 git config。
- worktree 内跑全量门禁前：从主检出复制 `standards-src/` 与 `outputs/perf-baseline/corpus/`（均不入 git）。

---

### Task 1: 保真·哈希五类扩面（ProjectEntity）

**Files:**
- Modify: `src/CadAgent.Data/DrawingSession.cs:380-453`（`ProjectEntity` switch）
- Test: `tests/CadAgent.Data.Tests/HashFiveTypeProjectionTests.cs`（新建）

**Interfaces:**
- Consumes: `DrawingSession.ComputeHash()` / `InvalidateHash()`（现有）、`DxfFixture.CreateTempDxf(Action<CadDocument>)`（`tests/CadAgent.Data.Tests/DxfFixture.cs:9-25`）、`DrawingSession.Load/SaveWorking/Reload`
- Produces: 五类实体哈希投影字段集（Task 2 签名对齐同口径）；扩面后哈希与旧版不等（D4-5）

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using CSMath;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>
/// 切片 #4 Task 1：ComputeHash 五类实体专属字段投影。
/// 判别力：逐字段变异 → 哈希必变；往返：Load→SaveWorking→Reload 哈希自等；
/// 不可投影（DXF 往返不保真）：Spline.Flags1 / RasterImage.ClipMode 变异 → 哈希不变。
/// </summary>
public class HashFiveTypeProjectionTests
{
    private static CadDocument PopulateFiveTypes()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Ellipse
        {
            Center = new XYZ(10, 20, 0), MajorAxisEndPoint = new XYZ(5, 0, 0), RadiusRatio = 0.5,
            StartParameter = 0.25, EndParameter = 2.75,
        });
        var spline = new Spline { Degree = 3, Flags = SplineFlags.Rational };
        spline.ControlPoints.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0) });
        spline.Knots.AddRange(new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0 });
        spline.Weights.AddRange(new[] { 1.0, 0.75, 1.5, 1.0 });
        doc.Entities.Add(spline);
        doc.Entities.Add(new DimensionLinear
        {
            DefinitionPoint = new XYZ(10, 2, 0), InsertionPoint = new XYZ(5, 5, 0),
            Text = "%%c10", TextRotation = 0.5, TextMiddlePoint = new XYZ(5, 6, 0),
        });
        var leader = new Leader { ArrowHeadEnabled = true, PathType = LeaderPathType.StraightLineSegments, TextHeight = 2.5, TextWidth = 10 };
        leader.Vertices.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(10, 10, 0), new XYZ(20, 10, 0) });
        doc.Entities.Add(leader);
        var definition = new ImageDefinition("probe.png");
        doc.ImageDefinitions.Add(definition);
        doc.Entities.Add(new RasterImage(definition)
        {
            InsertPoint = new XYZ(1, 2, 0), UVector = new XYZ(3, 0, 0), VVector = new XYZ(0, 2, 0),
            Size = new XY(640, 480), Flags = ImageDisplayFlags.ShowImage,
        });
        return doc;
    }

    private static string HashNow(DrawingSession session)
    {
        session.InvalidateHash(); // 绕过引擎直改 Doc 的契约：算前显式失效
        return session.ComputeHash();
    }

    [Fact]
    public void ComputeHash_FiveTypeFields_AreProjected()
    {
        string path = DxfFixture.WriteTempDxf(PopulateFiveTypes());
        var session = DrawingSession.Load(path);
        try
        {
            string baseline = HashNow(session);
            var ellipse = Assert.Single(session.Doc.Entities.OfType<Ellipse>());
            ellipse.RadiusRatio = 0.25;
            Assert.NotEqual(baseline, HashNow(session));
            ellipse.RadiusRatio = 0.5;
            Assert.Equal(baseline, HashNow(session));

            var spline = Assert.Single(session.Doc.Entities.OfType<Spline>());
            spline.Weights[1] = 0.5;
            Assert.NotEqual(baseline, HashNow(session));
            spline.Weights[1] = 0.75;
            Assert.Equal(baseline, HashNow(session));

            var dimension = Assert.Single(session.Doc.Entities.OfType<Dimension>());
            dimension.DefinitionPoint = new XYZ(11, 2, 0);
            Assert.NotEqual(baseline, HashNow(session));
            dimension.DefinitionPoint = new XYZ(10, 2, 0);
            Assert.Equal(baseline, HashNow(session));

            var leader = Assert.Single(session.Doc.Entities.OfType<Leader>());
            leader.TextWidth = 12;
            Assert.NotEqual(baseline, HashNow(session));
            leader.TextWidth = 10;
            Assert.Equal(baseline, HashNow(session));

            var image = Assert.Single(session.Doc.Entities.OfType<RasterImage>());
            image.Brightness = 51;
            Assert.NotEqual(baseline, HashNow(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    [Fact]
    public void ComputeHash_FiveTypes_SurviveSaveWorkingReload()
    {
        string path = DxfFixture.WriteTempDxf(PopulateFiveTypes());
        var session = DrawingSession.Load(path);
        try
        {
            string before = HashNow(session);
            session.SaveWorking();
            session.Reload();
            Assert.Equal(before, HashNow(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    [Fact]
    public void ComputeHash_UnstableRoundTripFields_AreNotProjected()
    {
        string path = DxfFixture.WriteTempDxf(PopulateFiveTypes());
        var session = DrawingSession.Load(path);
        try
        {
            string baseline = HashNow(session);
            var spline = Assert.Single(session.Doc.Entities.OfType<Spline>());
            spline.Flags1 = SplineFlags1.MethodFitPoints; // 往返丢失 → 不投影
            Assert.Equal(baseline, HashNow(session));
            var image = Assert.Single(session.Doc.Entities.OfType<RasterImage>());
            image.ClipMode = ClipMode.Inside; // 往返漂移 → 不投影
            Assert.Equal(baseline, HashNow(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }
}
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~HashFiveTypeProjectionTests" -v q`
Expected: `ComputeHash_FiveTypeFields_AreProjected` FAIL（五类当前只投影公共字段，变异不改哈希）；往返用例当前即绿（公共字段往返稳定）。

- [ ] **Step 3: 实现五类投影**

在 `ProjectEntity` 的 `case Hatch hatch:` 之后、`case UnknownEntity unknown:` 之前插入（五类均直接 `: Entity`，与既有分支无继承顺序冲突）：

```csharp
            // 切片 #4：五类专属字段投影（替代「Other: base fields only」回退）。
            // 禁止投影往返不保真字段：Spline.Flags1（MethodFitPoints 丢失）、
            // RasterImage.ClipMode（Inside→Outside 漂移）/ClipType（只读）、Leader.AssociatedAnnotation（读回 null）。
            case Ellipse ellipse:
                sb.Append(FormattableString.Invariant(
                    $"|{ellipse.Center.X:F12}|{ellipse.Center.Y:F12}|{ellipse.Center.Z:F12}|{ellipse.MajorAxisEndPoint.X:F12}|{ellipse.MajorAxisEndPoint.Y:F12}|{ellipse.MajorAxisEndPoint.Z:F12}|{ellipse.RadiusRatio:F12}|{ellipse.StartParameter:F12}|{ellipse.EndParameter:F12}|{ellipse.Normal.X:F12}|{ellipse.Normal.Y:F12}|{ellipse.Normal.Z:F12}|{ellipse.Thickness:F12}"));
                break;
            case Spline spline:
                sb.Append(FormattableString.Invariant(
                    $"|{spline.Degree}|{(int)spline.Flags}|{spline.IsClosed}|{spline.IsPeriodic}"));
                foreach (var cp in spline.ControlPoints) sb.Append(FormattableString.Invariant($"|{cp.X:F12},{cp.Y:F12},{cp.Z:F12}"));
                foreach (var fp in spline.FitPoints) sb.Append(FormattableString.Invariant($"|{fp.X:F12},{fp.Y:F12},{fp.Z:F12}"));
                foreach (double knot in spline.Knots) sb.Append(FormattableString.Invariant($"|{knot:F12}"));
                foreach (double weight in spline.Weights) sb.Append(FormattableString.Invariant($"|{weight:F12}"));
                break;
            case Dimension dimension:
                sb.Append(FormattableString.Invariant(
                    $"|{dimension.DefinitionPoint.X:F12}|{dimension.DefinitionPoint.Y:F12}|{dimension.DefinitionPoint.Z:F12}|{dimension.InsertionPoint.X:F12}|{dimension.InsertionPoint.Y:F12}|{dimension.InsertionPoint.Z:F12}|{dimension.Text}|{dimension.TextMiddlePoint.X:F12}|{dimension.TextMiddlePoint.Y:F12}|{dimension.TextRotation:F12}|{dimension.Style?.Name}|{(int)dimension.Flags}|{dimension.Version}"));
                break;
            case Leader leader:
                sb.Append(FormattableString.Invariant(
                    $"|{leader.PathType}|{leader.CreationType}|{leader.ArrowHeadEnabled}|{leader.HookLineDirection}|{leader.TextHeight:F12}|{leader.TextWidth:F12}"));
                foreach (var v in leader.Vertices) sb.Append(FormattableString.Invariant($"|{v.X:F12},{v.Y:F12},{v.Z:F12}"));
                break;
            case RasterImage image:
                sb.Append(FormattableString.Invariant(
                    $"|{image.InsertPoint.X:F12}|{image.InsertPoint.Y:F12}|{image.InsertPoint.Z:F12}|{image.UVector.X:F12}|{image.UVector.Y:F12}|{image.UVector.Z:F12}|{image.VVector.X:F12}|{image.VVector.Y:F12}|{image.VVector.Z:F12}|{image.Size.X:F12}|{image.Size.Y:F12}|{(int)image.Flags}|{image.ShowImage}|{image.Brightness}|{image.Contrast}|{image.Fade}|{image.Definition?.FileName}"));
                foreach (var v in image.ClipBoundaryVertices) sb.Append(FormattableString.Invariant($"|{v.X:F12},{v.Y:F12}"));
                break;
```

规则：**若往返用例红（合成夹具暴露某字段漂移），剔除该字段并记录到协议，不得放宽断言**（R4 惯例：断言口径不动）。夹具 API 若与实况不符（如 `ImageDefinitions.Add` 形态），改夹具写法，不改断言。

- [ ] **Step 4: 运行确认绿 + 语料往返回归**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~HashFiveTypeProjectionTests|FullyQualifiedName~SaveWorking_Reload" -v q`
Expected: 全绿（含 12 图真实语料往返哈希自等——语料在图，新投影对真实图必须往返稳定；若红按 Step 3 规则剔字段并记录）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Data/DrawingSession.cs tests/CadAgent.Data.Tests/HashFiveTypeProjectionTests.cs
git commit -m "feat(data): ComputeHash 五类实体专属字段投影（Ellipse/Spline/Dimension/Leader/RasterImage）"
```

---

### Task 2: 保真·签名五类扩面（SemanticEntity，测试侧）

**Files:**
- Modify: `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs:463-564`（`SemanticEntity` switch）
- Test: 同文件新增用例（沿用 `DxfFixture.CreateTempDxf` + `SemanticSignature` + `Changed` 变异风格）

**Interfaces:**
- Consumes: `SemanticSignature(DrawingSession)`（:371-381）、G12 助手 `Field/Point/PointXY/Num/Angle`（:566-581）——**不改**；Task 1 的字段口径
- Produces: 五类签名 case（Task 3 在同 switch 的 Arc case 上加整圆标记；Task 4 复用）

- [ ] **Step 1: 写失败用例**

在 `DxfRoundTripCorpusTests` 类内、`SemanticSignature_TypeSpecificGeometryAndTextFields_AreNonVacuous`（:131-203）之后追加：

```csharp
    /// <summary>切片 #4 Task 2：五类实体（Ellipse/Spline/Dimension/Leader/RasterImage）签名专属字段非空判别。
    /// 与哈希投影同字段口径；不可投影字段（Flags1/ClipMode）不入签名。</summary>
    [Fact]
    public void SemanticSignature_FiveTypes_CoversTypeSpecificFields()
    {
        var ellipse = new ACadSharp.Entities.Ellipse
        {
            Center = new(10, 20, 0), MajorAxisEndPoint = new(5, 0, 0), RadiusRatio = 0.5,
            StartParameter = 0.25, EndParameter = 2.75,
        };
        var spline = new ACadSharp.Entities.Spline { Degree = 3, Flags = ACadSharp.Entities.SplineFlags.Rational };
        spline.ControlPoints.AddRange(new[] { new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(10, 0, 0), new CSMath.XYZ(10, 10, 0), new CSMath.XYZ(0, 10, 0) });
        spline.Knots.AddRange(new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0 });
        spline.Weights.AddRange(new[] { 1.0, 0.75, 1.5, 1.0 });
        var dimension = new ACadSharp.Entities.DimensionLinear
        {
            DefinitionPoint = new CSMath.XYZ(10, 2, 0), InsertionPoint = new CSMath.XYZ(5, 5, 0),
            Text = "%%c10", TextRotation = 0.5, TextMiddlePoint = new CSMath.XYZ(5, 6, 0),
        };
        var leader = new ACadSharp.Entities.Leader
        {
            ArrowHeadEnabled = true, PathType = ACadSharp.Entities.LeaderPathType.StraightLineSegments,
            TextHeight = 2.5, TextWidth = 10,
        };
        leader.Vertices.AddRange(new[] { new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(10, 10, 0), new CSMath.XYZ(20, 10, 0) });
        var definition = new ACadSharp.Objects.ImageDefinition("probe.png");
        var image = new ACadSharp.Entities.RasterImage(definition)
        {
            InsertPoint = new CSMath.XYZ(1, 2, 0), UVector = new CSMath.XYZ(3, 0, 0), VVector = new CSMath.XYZ(0, 2, 0),
            Size = new CSMath.XY(640, 480), Flags = ACadSharp.Entities.ImageDisplayFlags.ShowImage,
        };
        var doc = new ACadSharp.CadDocument();
        doc.ImageDefinitions.Add(definition);
        doc.Entities.Add(ellipse); doc.Entities.Add(spline); doc.Entities.Add(dimension);
        doc.Entities.Add(leader); doc.Entities.Add(image);
        var session = new DrawingSession("mem", doc);

        string baseline = SemanticSignature(session);
        void Changed(Action mutate, string field)
        {
            mutate();
            Assert.False(baseline == SemanticSignature(session), $"语义签名必须覆盖 {field}");
            baseline = SemanticSignature(session);
        }

        Changed(() => ellipse.RadiusRatio = 0.25, "Ellipse radiusRatio");
        Changed(() => spline.Weights[1] = 0.5, "Spline weight");
        Changed(() => dimension.Text = "%%c12", "Dimension text");
        Changed(() => leader.TextWidth = 12, "Leader textWidth");
        Changed(() => image.Brightness = 51, "RasterImage brightness");
    }
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~SemanticSignature_FiveTypes" -v q`
Expected: FAIL（五类当前只进公共头，变异不改签名）。

- [ ] **Step 3: 实现签名五类 case**

在 `SemanticEntity` 的 `case ACadSharp.Entities.Hatch hatch:` 之后、`case ACadSharp.Entities.UnknownEntity unknown:` 之前插入：

```csharp
            // 切片 #4：五类专属签名（G12 容差口径不变；不可投影字段不入签名）。
            case ACadSharp.Entities.Ellipse ellipse:
                sb.Append($";center={Point(ellipse.Center)};major={Point(ellipse.MajorAxisEndPoint)};radiusRatio={Num(ellipse.RadiusRatio)};" +
                    $"startParameter={Angle(ellipse.StartParameter)};endParameter={Angle(ellipse.EndParameter)};fullEllipse={ellipse.IsFullEllipse};" +
                    $"normal={Point(ellipse.Normal)};thickness={Num(ellipse.Thickness)}");
                break;
            case ACadSharp.Entities.Spline spline:
                sb.Append($";degree={spline.Degree};flags={(int)spline.Flags};closed={spline.IsClosed};periodic={spline.IsPeriodic}");
                foreach (var cp in spline.ControlPoints) sb.Append($";cp={Point(cp)}");
                foreach (var fp in spline.FitPoints) sb.Append($";fp={Point(fp)}");
                foreach (double knot in spline.Knots) sb.Append($";knot={Num(knot)}");
                foreach (double weight in spline.Weights) sb.Append($";weight={Num(weight)}");
                break;
            case ACadSharp.Entities.Dimension dimension:
                sb.Append($";definition={Point(dimension.DefinitionPoint)};insertion={Point(dimension.InsertionPoint)};" +
                    $"text={Field(dimension.Text)};textMiddle={Point(dimension.TextMiddlePoint)};textRotation={Angle(dimension.TextRotation)};" +
                    $"style={Field(dimension.Style?.Name)};flags={(int)dimension.Flags};version={dimension.Version}");
                break;
            case ACadSharp.Entities.Leader leader:
                sb.Append($";pathType={leader.PathType};creationType={leader.CreationType};arrowHead={leader.ArrowHeadEnabled};" +
                    $"hookDirection={leader.HookLineDirection};hasHookline={leader.HasHookline};" +
                    $"textHeight={Num(leader.TextHeight)};textWidth={Num(leader.TextWidth)}");
                foreach (var v in leader.Vertices) sb.Append($";vertex={Point(v)}");
                break;
            case ACadSharp.Entities.RasterImage image:
                sb.Append($";insert={Point(image.InsertPoint)};u={Point(image.UVector)};v={Point(image.VVector)};size={PointXY(image.Size)};" +
                    $"flags={(int)image.Flags};showImage={image.ShowImage};brightness={image.Brightness};" +
                    $"contrast={image.Contrast};fade={image.Fade};file={Field(image.Definition?.FileName)}");
                foreach (var v in image.ClipBoundaryVertices) sb.Append($";clip={PointXY(v)}");
                break;
```

- [ ] **Step 4: 运行确认绿 + 语料往返回归**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~DxfRoundTripCorpusTests" -v q`
Expected: 全绿（含 12 图语料往返签名自等；若红按 Task 1 Step 3 的剔字段规则处理并在协议记录）。

- [ ] **Step 5: Commit**

```bash
git add tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs
git commit -m "test(data): 语义签名五类实体专属字段扩面（Ellipse/Spline/Dimension/Leader/RasterImage）"
```

---

### Task 3: 整圆弧签名腿区分（fullCircle 标记）

**Files:**
- Modify: `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs`（`SemanticEntity` 的 Arc case + 新增 `ArcIsFullCircle` 助手）
- Test: 同文件新增两用例

**Interfaces:**
- Consumes: `SemanticSignature`、`DxfFixture.CreateTempDxf`、现有 `Angle()`（取模口径保留）
- Produces: `ArcIsFullCircle(Arc)` 语义（Task 4 无依赖；Task 7 协议引用）

- [ ] **Step 1: 写失败用例**

```csharp
    /// <summary>切片 #4 Task 3：整圆弧 end=0 与 end=2π 在签名腿必须不同（取模不再吞差异）。</summary>
    [Fact]
    public void SemanticSignature_FullCircleArc_DistinguishesEndZeroFromTwoPi()
    {
        string pathZero = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Arc { Center = new(0, 0, 0), Radius = 5, StartAngle = 0, EndAngle = 0 }));
        string pathFull = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Arc { Center = new(0, 0, 0), Radius = 5, StartAngle = 0, EndAngle = 2 * Math.PI }));
        try
        {
            string zeroSig = SemanticSignature(DrawingSession.Load(pathZero));
            string fullSig = SemanticSignature(DrawingSession.Load(pathFull));
            Assert.NotEqual(zeroSig, fullSig);
        }
        finally
        {
            foreach (string p in new[] { pathZero, pathFull })
            {
                File.Delete(p);
                File.Delete(p + ".working.dxf");
            }
        }
    }

    /// <summary>切片 #4 Task 3：整圆标记对 DXF 往返不变（13 组实测形态；写出器归一化口径）。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 2 * Math.PI)]
    [InlineData(0, 2 * Math.PI - 1e-9)]
    [InlineData(0, 2 * Math.PI + 0.1)]
    [InlineData(0, 4 * Math.PI)]
    [InlineData(Math.PI, 3 * Math.PI)]
    [InlineData(1.0, 1.0 + 2 * Math.PI)]
    [InlineData(-Math.PI, Math.PI)]
    [InlineData(-0.5, 0.5)]
    [InlineData(0.2, 1.3)]
    [InlineData(2 * Math.PI, 4 * Math.PI)]
    [InlineData(2 * Math.PI, 2 * Math.PI)]
    [InlineData(0, 6.5)]
    public void SemanticSignature_ArcAngleForms_AreRoundTripInvariant(double start, double end)
    {
        string path = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Arc { Center = new(3, 4, 0), Radius = 2, StartAngle = start, EndAngle = end }));
        try
        {
            var session = DrawingSession.Load(path);
            string before = SemanticSignature(session);
            session.SaveWorking();
            session.Reload();
            Assert.Equal(before, SemanticSignature(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~FullCircleArc|FullyQualifiedName~ArcAngleForms" -v q`
Expected: `DistinguishesEndZeroFromTwoPi` FAIL（现签名两形态相等）。

- [ ] **Step 3: 实现 fullCircle 标记**

`SemanticEntity` 的 Arc case 改为（其余 case 不动）：

```csharp
            case ACadSharp.Entities.Arc arc:
                sb.Append($";center={Point(arc.Center)};radius={Num(arc.Radius)};startAngle={Angle(arc.StartAngle)};endAngle={Angle(arc.EndAngle)};fullCircle={ArcIsFullCircle(arc)}");
                break;
```

在 `Angle()` 助手旁新增：

```csharp
    /// <summary>整圆弧判定（切片 #4）：按 DxfWriter 的角度归一口径先折算两端（负角 +2π；
    /// &gt;2π 减 2π 倍数；恰 2π 原样保留），再判 |end-start| ≈ 2π。该口径经 13 组形态实测
    /// 对 DXF 往返不变（0/2π 与 2π/0 判整圆；π/3π、1/1+2π、-π/π 判非整圆且往返后结论一致）。</summary>
    private static bool ArcIsFullCircle(ACadSharp.Entities.Arc arc)
    {
        const double Tau = 2 * Math.PI;
        double start = NormalizeLikeWriter(arc.StartAngle);
        double end = NormalizeLikeWriter(arc.EndAngle);
        return Math.Abs(Math.Abs(end - start) - Tau) < 1e-9;
    }

    private static double NormalizeLikeWriter(double angle)
    {
        const double Tau = 2 * Math.PI;
        if (angle < 0) angle += Tau;
        while (angle > Tau) angle -= Tau;
        return angle;
    }
```

规则：既有容差用例（WrappedAngles/NearZero/OneUlp）**不得改断言**——它们的扫描角形态（sweep=0）在新标记下签名仍自等；若红先查标记口径是否偏离实测表，再修实现。

- [ ] **Step 4: 运行确认绿 + 语料往返回归 + 全 Data.Tests**

Run: `dotnet test tests/CadAgent.Data.Tests -v q`
Expected: 全绿。

- [ ] **Step 5: Commit**

```bash
git add tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs
git commit -m "test(data): 整圆弧签名腿区分（fullCircle 写出器归一化口径，13 组往返不变）"
```

---

### Task 4: 有理样条文件级往返（语料优先/合成兜底）

**Files:**
- Test: `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs` 新增用例（`SyntheticFile` 证据等级标注）

**Interfaces:**
- Consumes: Task 2 的 Spline 签名分支、`DxfFixture.CreateTempDxf`、`DrawingSession.Load/SaveWorking/Reload`
- Produces: 有理样条 `Weights`/`Knots` 文件级往返证据（Task 7 协议记录证据等级）

- [ ] **Step 1: 写用例（先跑一次确认判别力）**

```csharp
    /// <summary>切片 #4 Task 4（D4-3 合成兜底，证据等级=SyntheticFile）：
    /// 顶层 Spline 有理权重（非全 1）经 DxfWriter 落盘 → DxfReader 读回后签名全等；
    /// 权重变异必改签名。语料若含有理样条，由 SaveWorking_Reload_* 语料用例覆盖真实往返。</summary>
    [Fact]
    public void SemanticSignature_RationalSpline_FileRoundTrip_PreservesWeights()
    {
        var spline = new ACadSharp.Entities.Spline { Degree = 3, Flags = ACadSharp.Entities.SplineFlags.Rational };
        spline.ControlPoints.AddRange(new[] { new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(10, 0, 0), new CSMath.XYZ(10, 10, 0), new CSMath.XYZ(0, 10, 0) });
        spline.Knots.AddRange(new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0 });
        spline.Weights.AddRange(new[] { 1.0, 0.75, 1.5, 1.0 });
        string path = DxfFixture.CreateTempDxf(doc => doc.Entities.Add(spline));
        try
        {
            var session = DrawingSession.Load(path);
            string before = SemanticSignature(session);
            session.SaveWorking();
            session.Reload();
            var reread = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Spline>());
            Assert.Equal(new[] { 1.0, 0.75, 1.5, 1.0 }, reread.Weights);
            Assert.Equal(before, SemanticSignature(session));

            string baseline = SemanticSignature(session);
            reread.Weights[1] = 0.5;
            Assert.NotEqual(baseline, SemanticSignature(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }
```

- [ ] **Step 2: 运行**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~RationalSpline_FileRoundTrip" -v q`
Expected: PASS（实测 ACadSharp 3.8.35 有理权重文件级保真；若 FAIL 先查夹具 Flags/Weights 是否被写出器补全，按实测修夹具，断言口径不动）。

- [ ] **Step 3: 记录语料五类覆盖（供 Task 7 回填）**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~SaveWorking_Reload" -v q`
随后从 `outputs/perf-baseline/generalization/roundtrip-corpus.md` 摘录 12 图类型覆盖（是否出现 Ellipse/Spline/Dimension/Leader/IMAGE 行），在报告中记录（真实语料证据等级），Task 7 写入协议。

- [ ] **Step 4: Commit**

```bash
git add tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs
git commit -m "test(data): 有理样条文件级往返（合成兜底 SyntheticFile 标注）"
```

---

### Task 5: 性能·快照分段计时指标 + 基线 N/A 语义（PerfBaseline）

**Files:**
- Modify: `src/CadAgent.View/Rendering/RenderSnapshotProvider.cs`（`RenderPng` :146-193 加分段时间 + `SnapshotTimings` 记录）
- Modify: `tools/CadAgent.PerfBaseline/MetricsModel.cs`（`Metrics` 新字段、`BaselineEntry` 尾部可空新增参数、`ToEntry` 映射）
- Modify: `tools/CadAgent.PerfBaseline/Program.cs:928-999`（`BenchSession` 采集分段与 `MaxInsertDepth`）
- Modify: `tools/CadAgent.PerfBaseline/Compare.cs`（`AllMetrics`/`MetricOf`/新增 4 行 Info；`InfoNullable` 助手）
- Test: `tests/CadAgent.PerfBaseline.Tests/SnapshotSegmentTests.cs`（新建）、`tests/CadAgent.View.Tests/RenderSnapshotProviderTests.cs`（追加一例）、`tests/CadAgent.PerfBaseline.Tests/CompareTests.cs`（改 11→15 与一条 New 断言）

**Interfaces:**
- Consumes: `RenderPng(sheetId, rect, w, h)`（现有 4 参调用点 `VisionScanMode.cs:238`、`MainWindow.cs:1868` 不动）、`BaselineJson.Options`、`Compare.CompareEntries`
- Produces: `RenderSnapshotProvider.SnapshotTimings(double CropMs, double DrawMs, double EncodeMs)`；基线 JSON 新增 `snapshotCropMs/snapshotDrawMs/snapshotEncodeMs/maxInsertDepth`（可空，旧基线缺字段=N/A）

- [ ] **Step 1: 写失败测试**

新建 `tests/CadAgent.PerfBaseline.Tests/SnapshotSegmentTests.cs`：

```csharp
using CadAgent.PerfBaseline;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>切片 #4 Task 5：分段指标 ToEntry 映射 / 旧基线缺字段=N/A / Compare 15 指标与可空语义。</summary>
public class SnapshotSegmentTests
{
    private const string Sha256 = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    [Fact]
    public void ToEntry_SegmentFields_MapWhenMeasured_AndStayNullWhenUnmeasured()
    {
        var measured = new Metrics { SnapshotCropMs = 12, SnapshotDrawMs = 900, SnapshotEncodeMs = 80, MaxInsertDepth = 2, Sha256 = Sha256 };
        var e = measured.ToEntry();
        Assert.Equal(12, e.SnapshotCropMs);
        Assert.Equal(900, e.SnapshotDrawMs);
        Assert.Equal(80, e.SnapshotEncodeMs);
        Assert.Equal(2, e.MaxInsertDepth);

        var unmeasured = new Metrics { Sha256 = Sha256 }.ToEntry(); // 默认 -1 哨兵
        Assert.Null(unmeasured.SnapshotCropMs);
        Assert.Null(unmeasured.SnapshotDrawMs);
        Assert.Null(unmeasured.SnapshotEncodeMs);
        Assert.Null(unmeasured.MaxInsertDepth);
    }

    [Fact]
    public void ReadSummary_LegacyEntryWithoutSegmentFields_LeavesThemNull()
    {
        const string legacy =
            """{"schemaVersion":1,"machineTag":"m","capturedAtUtc":"2026-12-15T00:00:00Z","framework":"net8","os":"win","samples":3,
                "drawings":{"a.dwg":{"name":"a","kind":"drawing","sourceBytes":1,"itemCount":1,"frameMs":1,"hitPerItemMs":1,
                "refinedMs":1,"snapshotMs":1,"snapshotColdMs":1,"rebuildMs":1,"loadMs":1,"buildMs":1,"indexMs":1,"hashMs":1,
                "memoryMb":1,"sha256":null}}}""";
        var file = BaselineJson.ReadSummary(legacy, "test");
        var entry = file.Drawings["a.dwg"];
        Assert.Null(entry.SnapshotCropMs);
        Assert.Null(entry.SnapshotDrawMs);
        Assert.Null(entry.SnapshotEncodeMs);
        Assert.Null(entry.MaxInsertDepth);
    }

    [Fact]
    public void CompareEntries_IncludesFifteenMetrics_AndNullSegmentsNeverJudge()
    {
        var current = new BaselineEntry("d", "drawing", 1, 1, 10, 1, 100, 100, 200, 50, 1, 1, 1, 1, 1, Sha256,
            SnapshotCropMs: 12, SnapshotDrawMs: 900, SnapshotEncodeMs: 80, MaxInsertDepth: 2);
        var legacy = current with { SnapshotCropMs = null, SnapshotDrawMs = null, SnapshotEncodeMs = null, MaxInsertDepth = null };

        var rows = Compare.CompareEntries(legacy, current, 20);
        Assert.Equal(15, rows.Count);
        var segment = rows.Where(r => r.Metric is "snapshotCropMs" or "snapshotDrawMs" or "snapshotEncodeMs" or "maxInsertDepth").ToList();
        Assert.Equal(4, segment.Count);
        Assert.All(segment, r => Assert.Equal(Verdict.Info, r.Verdict)); // 旧基线缺字段：只记录，不判 Regress/Improve
        Assert.DoesNotContain(rows, r => r.Verdict is Verdict.Regress or Verdict.Improve);
    }
}
```

在 `tests/CadAgent.View.Tests/RenderSnapshotProviderTests.cs` 追加：

```csharp
    [Fact]
    public void RenderPng_ReportsSegmentTimings_NonNegativeAndBoundByTotal()
    {
        // 切片 #4：分段计时非负且分段和 ≤ 总时×1.2（抖动容差 20%，spec §5）。
        var session = /* 沿用本文件既有合成 DrawingSession 夹具构造方式 */;
        var provider = new RenderSnapshotProvider(session);
        var sheet = session.Sheets[0];
        var total = System.Diagnostics.Stopwatch.StartNew();
        _ = provider.RenderPng(sheet.SheetId, sheet.FrameBounds, 400, 300, out var timings);
        total.Stop();
        Assert.True(timings.CropMs >= 0 && timings.DrawMs >= 0 && timings.EncodeMs >= 0);
        Assert.True(timings.CropMs + timings.DrawMs + timings.EncodeMs <= total.Elapsed.TotalMilliseconds * 1.2);
    }
```

（该文件既有的合成 session 夹具构造方式照抄同文件首个用例；夹具细节可调，断言口径不动。）

改 `tests/CadAgent.PerfBaseline.Tests/CompareTests.cs` 已有断言：`Assert.Equal(11, Compare.CompareEntries(null, current, 20).Count)` → `Assert.Equal(15, ...)`；`Assert.All(... c => Assert.Equal(Verdict.New, c.Verdict))` → 允许可空诊断字段为 `Verdict.Info`：

```csharp
        Assert.All(Compare.CompareEntries(null, current, 20),
            c => Assert.True(c.Verdict is Verdict.New or Verdict.Info, c.Metric));
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.PerfBaseline.Tests -v q`
Expected: 编译错/断言错（`SnapshotCropMs` 等字段不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.View/Rendering/RenderSnapshotProvider.cs`：加 `using System.Diagnostics;`；4 参 `RenderPng` 改为委托 5 参重载：

```csharp
    /// <summary>快照分段耗时（切片 #4 诊断口径，非门禁）：Crop=裁剪、Draw=布局+RTB分配+栅格化、Encode=PNG 编码。</summary>
    public sealed record SnapshotTimings(double CropMs, double DrawMs, double EncodeMs);

    public byte[] RenderPng(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h) =>
        RenderPng(sheetId, rect, w, h, out _);

    public byte[] RenderPng(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h, out SnapshotTimings timings)
```

body 内插桩（位置按 :146-193 原ctx）：`var cropSw = Stopwatch.StartNew();` 在 `IReadOnlyList<RenderItem> items = rect == sheet.FrameBounds` 之前，`cropSw.Stop();` 在三元式之后；`var drawSw = Stopwatch.StartNew();` 在 `var control = new SnapshotControl(...)` 之前，`drawSw.Stop();` 在 `rtb.Render(control);` 之后（**既有 5 行 LastSnapshot* 回写不动**）；`var encodeSw = Stopwatch.StartNew();` 在 `using var ms = new MemoryStream();` 之前，`rtb.Save(ms);` 后 `encodeSw.Stop();`，返回前 `timings = new SnapshotTimings(cropSw.Elapsed.TotalMilliseconds, drawSw.Elapsed.TotalMilliseconds, encodeSw.Elapsed.TotalMilliseconds);`。

`MetricsModel.cs`：

```csharp
    // 切片 #4：快照分段（诊断口径）与块展开深度；-1=未测哨兵（沿 LoadSourceMs 约定）。
    public double SnapshotCropMs = -1;
    public double SnapshotDrawMs = -1;
    public double SnapshotEncodeMs = -1;
    public int MaxInsertDepth = -1;
```

`BaselineEntry` 尾部追加可空参数（旧位置构造与旧 JSON 均兼容）：

```csharp
internal sealed record BaselineEntry(string Name, string Kind, long SourceBytes, int ItemCount,
    double FrameMs, double HitPerItemMs, double RefinedMs, double SnapshotMs, double SnapshotColdMs,
    double RebuildMs,
    double LoadMs, double BuildMs, double IndexMs, double HashMs, long MemoryMb, string? Sha256,
    double? SnapshotCropMs = null, double? SnapshotDrawMs = null, double? SnapshotEncodeMs = null,
    int? MaxInsertDepth = null);
```

`ToEntry()` 追加实参：

```csharp
        SnapshotCropMs < 0 ? null : SnapshotCropMs,
        SnapshotDrawMs < 0 ? null : SnapshotDrawMs,
        SnapshotEncodeMs < 0 ? null : SnapshotEncodeMs,
        MaxInsertDepth < 0 ? null : MaxInsertDepth);
```

`Program.cs` `BenchSession` 改快照段（替换 :960-966 四行）：

```csharp
        byte[] png = null!;
        m.SnapshotMs = Ms(() => png = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight, out _));
        m.SnapshotColdMs = m.SnapshotMs;
        m.SnapshotKb = png.Length / 1024;
        SnapshotTimings? t1 = null, t2 = null;
        double warm1 = Ms(() => _ = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight, out t1));
        double warm2 = Ms(() => _ = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight, out t2));
        m.SnapshotWarmMs = Math.Min(warm1, warm2);
        SnapshotTimings warm = warm1 <= warm2 ? t1! : t2!; // 分段取自总时最小的那次暖调用（与 SnapshotWarmMs 同源）
        m.SnapshotCropMs = warm.CropMs;
        m.SnapshotDrawMs = warm.DrawMs;
        m.SnapshotEncodeMs = warm.EncodeMs;
        // 展开图元数＝ItemCount（FlatItem 已展开 Insert/Dimension）；块展开最大深度取 Insert 链长。
        m.MaxInsertDepth = items.Count == 0 ? 0 : items.Max(i => i.ParentInsertChain?.Count ?? 0);
```

`Compare.cs`：`AllMetrics` 追加 4 项（共 15）；`MetricOf` 改返回 `double?` 并为 4 个新名加 case（`_ => null` 兜底）；`CompareEntries` 在 `Info("memoryMb", …)` 后追加：

```csharp
            InfoNullable("snapshotCropMs", before?.SnapshotCropMs, after.SnapshotCropMs),
            InfoNullable("snapshotDrawMs", before?.SnapshotDrawMs, after.SnapshotDrawMs),
            InfoNullable("snapshotEncodeMs", before?.SnapshotEncodeMs, after.SnapshotEncodeMs),
            InfoNullable("maxInsertDepth", before?.MaxInsertDepth, after.MaxInsertDepth),
```

```csharp
    /// <summary>新增诊断指标（可空）：任一侧缺失→只记录 Info（不进容差判定），旧基线缺字段因此
    /// 不产生假 REGRESS/IMPROVE；markdown 缺失侧显示 "-"（横向兼容，纵向新增如实）。</summary>
    private static MetricComparison InfoNullable(string name, double? before, double? after) =>
        new(name, before, after, Verdict.Info);
```

（`int?` 到 `double?` 的实参用隐式提升；`MetricOf` 为 Missing 行返回 `double?`，`CompareEntries` 的 Missing 分支签名随之适配。）

- [ ] **Step 4: 运行确认绿**

Run: `dotnet test tests/CadAgent.PerfBaseline.Tests tests/CadAgent.View.Tests --filter "FullyQualifiedName~SnapshotSegment|FullyQualifiedName~RenderPng_ReportsSegment|FullyQualifiedName~CompareTests" -v q`
Expected: 全绿；另跑 `dotnet run --project tools/CadAgent.PerfBaseline -- --synth 20k` 冒烟（stdout 出现分段字段的 markdown 明细或汇总正常，exit 0）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.View/Rendering/RenderSnapshotProvider.cs tools/CadAgent.PerfBaseline/MetricsModel.cs tools/CadAgent.PerfBaseline/Program.cs tools/CadAgent.PerfBaseline/Compare.cs tests/CadAgent.PerfBaseline.Tests/SnapshotSegmentTests.cs tests/CadAgent.PerfBaseline.Tests/CompareTests.cs tests/CadAgent.View.Tests/RenderSnapshotProviderTests.cs
git commit -m "feat(perf): 快照分段计时指标 + 基线可空新增字段（旧基线 N/A 不判）"
```

---

### Task 6: 分级阈值 tier（按展开图元数选档，默认零变化）

**Files:**
- Modify: `src/CadAgent.View/Rendering/RenderOptions.cs`（`QualityTier` 记录 + `QualityOptions.Tier/ForTier` + DTO + `Overlay` + `ValidateQuality`）
- Modify: `src/CadAgent.View/Rendering/RenderItemDrawer.cs`（`ResolveQuality` + `DrawItemCore/DrawPolyline/DrawText/DrawHatch` 透传 `QualityOptions`）
- Test: `tests/CadAgent.View.Tests/RenderOptionsTests.cs`（追加 3 例）、`tests/CadAgent.View.Tests/RenderItemDrawerTests.cs`（追加 1 例）、`tests/CadAgent.PerfBaseline.Tests/CalibrationTests.cs`（追加 `Suggest_PreservesTier`）

**Interfaces:**
- Consumes: 既有 `QualityOptions.For(RenderQuality)`、`OverlayThresholds`、`ValidateThresholds`、`Check`
- Produces: `QualityTier { int LargeMinItems = 0; QualityOptions Large { get; init; } = new(); }`；`QualityOptions.ForTier(int expandedItems)`

- [ ] **Step 1: 写失败测试**

`RenderOptionsTests.cs` 追加：

```csharp
    [Fact]
    public void QualityTier_Default_IsZeroChange()
    {
        var q = RenderOptions.Default.Quality;
        Assert.Equal(0, q.Tier.LargeMinItems);                 // 0=永不切档
        Assert.Same(q, q.ForTier(1_000_000));                  // 未启用 → 原对象
        Assert.Equal(q.Refined, q.ForTier(1_000_000).Refined);
    }

    [Fact]
    public void QualityTier_LoadOverridesTier_AndFailOpenOnInvalid()
    {
        string good = Path.Combine(Path.GetTempPath(), "render-tier-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(good, """{ "quality": { "tier": { "largeMinItems": 500000, "large": { "refined": { "tinyExtentPx": 0.9 } } } } }""");
        string bad = Path.Combine(Path.GetTempPath(), "render-tier-bad-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(bad, """{ "quality": { "tier": { "largeMinItems": -5 } } }""");
        try
        {
            var loaded = RenderOptions.Load(good);
            Assert.Empty(loaded.Warnings);
            Assert.Equal(500000, loaded.Options.Quality.Tier.LargeMinItems);
            Assert.Equal(0.9, loaded.Options.Quality.Tier.Large.Refined.TinyExtentPx);
            Assert.Equal(0.5, loaded.Options.Quality.Tier.Large.Refined.SimplifyStepPx); // 其余回落默认
            Assert.Equal(4, loaded.Options.Quality.Refined.HatchMinAreaPx2);              // 默认档不受影响

            var invalid = RenderOptions.Load(bad);
            Assert.NotEmpty(invalid.Warnings);                    // 越界回退并警告
            Assert.Equal(0, invalid.Options.Quality.Tier.LargeMinItems);
        }
        finally
        {
            File.Delete(good);
            File.Delete(bad);
        }
    }

    [Fact]
    public void QualityTier_SelectsLargeOnlyAtOrAboveThreshold()
    {
        var q = new QualityOptions
        {
            Tier = new QualityTier
            {
                LargeMinItems = 100,
                Large = new QualityOptions { Refined = new QualityThresholds { TinyExtentPx = 0.9, TextSkipBelowPx = 3, TextSimplifyBelowPx = 7 } },
            },
        };
        Assert.Equal(0.5, q.ForTier(99).Refined.TinyExtentPx);
        Assert.Equal(0.9, q.ForTier(100).Refined.TinyExtentPx);
    }
```

`RenderItemDrawerTests.cs` 追加：

```csharp
    [Fact]
    public void Draw_LargeTier_ChangesTinyAndTextDecisions()
    {
        // 切片 #4：同一图元在 large 档与默认档走不同判定（large.tinyExtent=0.9 → 0.6px 线退化微点）。
        var line = Line(0, 0, 0.03, 0); // 0.6px @ scale 20
        var options = new RenderOptions
        {
            Quality = new QualityOptions
            {
                Tier = new QualityTier
                {
                    LargeMinItems = 1,
                    Large = new QualityOptions { Refined = new QualityThresholds { TinyExtentPx = 0.9, TextSkipBelowPx = 2, TextSimplifyBelowPx = 6 } },
                },
            },
        };
        var drawer = new RenderItemDrawer(options);
        drawer.BeginFrame();
        RenderPixels(ctx => drawer.Draw(ctx, Projection(), new[] { line }, null, RenderQuality.Refined,
            new PenResolver(), null, null, null));
        Assert.Equal(1, drawer.LastSimplifiedCountForTests); // 若该 seam 名不符，用既有 Last*/Decisions seam 断言 Simplified
    }
```

（`LastSimplifiedCountForTests` 是示意——以文件内既有计数/决策 seam（`LastDrawnItemCount`/`CaptureDecisionsForTests`）为准；断言点＝该线在 large 档被判 `Simplified`、默认档判 `Full`，两断言缺一不可。）

`CalibrationTests.cs` 追加：

```csharp
    [Fact]
    public void Suggest_PreservesTierSection()
    {
        var current = RenderOptions.Default with
        {
            Quality = RenderOptions.Default.Quality with { Tier = new QualityTier { LargeMinItems = 123 } },
        };
        var suggested = Calibration.Suggest(Array.Empty<CalibrationStat>(), current);
        Assert.Equal(123, suggested.Quality.Tier.LargeMinItems); // 无统计 → 原样返回
        Assert.Same(current, suggested);
    }
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.View.Tests tests/CadAgent.PerfBaseline.Tests --filter "FullyQualifiedName~QualityTier|FullyQualifiedName~Draw_LargeTier|FullyQualifiedName~Suggest_PreservesTier" -v q`
Expected: 编译错（`QualityTier`/`ForTier` 不存在）。

- [ ] **Step 3: 实现**

`RenderOptions.cs`：

```csharp
/// <summary>分级阈值（切片 #4）：展开图元数 ≥ LargeMinItems 时切到 Large 档阈值；
/// 默认 0＝永不切档（默认零变化）；建议值由 PerfBaseline --calibrate 产出（只建议不自动应用）。</summary>
public sealed record QualityTier
{
    public int LargeMinItems { get; init; } = 0;
    public QualityOptions Large { get; init; } = new();
}
```

`QualityOptions` 追加：

```csharp
    public QualityTier Tier { get; init; } = new();

    /// <summary>按展开图元数取生效档：命中大图档 → 该档阈值；否则本对象（默认零变化）。</summary>
    public QualityOptions ForTier(int expandedItems) =>
        Tier.LargeMinItems > 0 && expandedItems >= Tier.LargeMinItems ? Tier.Large : this;
```

DTO/Overlay/Validate（沿既有可空 DTO 逐字段回落风格）：

```csharp
internal sealed record QualityOptionsDto
{
    public QualityThresholdsDto? Refined { get; init; }
    public QualityThresholdsDto? Interactive { get; init; }
    public QualityTierDto? Tier { get; init; }
}

internal sealed record QualityTierDto
{
    public int? LargeMinItems { get; init; }
    public QualityOptionsDto? Large { get; init; }
}
```

```csharp
            Quality = new QualityOptions
            {
                Refined = OverlayThresholds(dto.Quality?.Refined, d.Quality.Refined),
                Interactive = OverlayThresholds(dto.Quality?.Interactive, d.Quality.Interactive),
                Tier = OverlayTier(dto.Quality?.Tier, d.Quality.Tier),
            },
```

```csharp
    private static QualityTier OverlayTier(QualityTierDto? dto, QualityTier d) => new()
    {
        LargeMinItems = dto?.LargeMinItems ?? d.LargeMinItems,
        Large = dto?.Large is { } large
            ? new QualityOptions
            {
                Refined = OverlayThresholds(large.Refined, d.Large.Refined),
                Interactive = OverlayThresholds(large.Interactive, d.Large.Interactive),
            }
            : d.Large,
    };
```

`ValidateQuality` 追加 Tier 校验（`Check(name, value, 0, int.MaxValue, fallback, w)`；Large 两档走 `ValidateThresholds("quality.tier.large.refined"/".interactive", …)`）。

`RenderItemDrawer.cs`：

```csharp
    /// <summary>按批内展开图元数解析生效阈值组（tier 命中取档内阈值，否则默认档）。</summary>
    private QualityOptions ResolveQuality(IReadOnlyList<RenderItem> items) => _options.Quality.ForTier(items.Count);
```

`Draw` 内循环前解析一次 `QualityOptions tierQuality = ResolveQuality(items);` 并传给 `DrawItemCore(...)`；`DrawSelection` 同法；`DrawOne` 传 `_options.Quality`（单图元不参与档选，行为零变化）。`DrawItemCore`/`DrawPolyline`/`DrawText`/`DrawHatch` 各加末位参数 `QualityOptions qualityOptions`，把内部所有 `_options.Quality` 的**阈值取用**（:451/:466/:479/:509/:515/:580/:616）换成该参数（`_options.Text.WidthPerHeight` 等非阈值用法不动）。

- [ ] **Step 4: 运行确认绿 + 渲染面全量**

Run: `dotnet test tests/CadAgent.View.Tests tests/CadAgent.PerfBaseline.Tests -v q`
Expected: 全绿（既有 `Decide*` 边界 Theory 仍绿——默认档零变化）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.View/Rendering/RenderOptions.cs src/CadAgent.View/Rendering/RenderItemDrawer.cs tests/CadAgent.View.Tests/RenderOptionsTests.cs tests/CadAgent.View.Tests/RenderItemDrawerTests.cs tests/CadAgent.PerfBaseline.Tests/CalibrationTests.cs
git commit -m "feat(view): 渲染阈值按展开图元数分档（tier 默认零变化，JSON 可覆盖）"
```

---

### Task 7: 12 图语料重跑刷新基线 + 协议文档（根因/披露/证据等级）

**Files:**
- Modify: `tools/CadAgent.PerfBaseline/baselines/headless-win11.json`（重跑写出）
- Create: `docs/verification/perf-fidelity-4-protocol.md`
- Modify: `docs/superpowers/specs/2026-12-15-perf-fidelity-residual-design.md`（§7 回填实测）

**Interfaces:**
- Consumes: Task 5 指标、Task 6 tier、Task 1-4 的语料往返结果
- Produces: 刷新后的基线 JSON（含分段字段）+ 协议记录（Task 8/合并流程引用）

- [ ] **Step 1: 12 图重跑刷新基线**

Run:
```bash
dotnet run -c Release --project tools/CadAgent.PerfBaseline -- --corpus outputs/perf-baseline/corpus --out outputs/perf-baseline/generalization/perf-4.md --write-baseline tools/CadAgent.PerfBaseline/baselines/headless-win11.json
```
Expected: exit 0；基线 JSON 每个条目出现 `snapshotCropMs/snapshotDrawMs/snapshotEncodeMs/maxInsertDepth`；`design/B户型 3.7.dwg` 条目 itemCount≈958135、refinedMs/snapshotMs 大幅超 150（如实收录）。

- [ ] **Step 2: 写协议文档**

创建 `docs/verification/perf-fidelity-4-protocol.md`，逐格回填（数字取自 Step 1 的 JSON 与 `perf-4.md`，禁止编造）：

```markdown
# 性能与保真残余（切片 #4）协议

## 1. 性能分段根因（2026-12-15，12 图语料实跑）

- 环境：主检出本机 headless；样本=12 图（含实测 95.8 万图元档 B户型 3.7.dwg）；**千万级未验证（如实留档）**。
- 判定口径：沿既有绝对目标（交互 <50ms / 命中 <2ms / Refined 暖帧 <150ms / 快照暖 <150ms）**仅标注不设门禁**；不承诺达标。
- 分段表（暖调用，ms）：| 图 | itemCount | buildMs | snapshotMs(暖) | cropMs | drawMs | encodeMs | refinedMs |
  （逐图填 12 行；根因结论以该表为准：例如快照超时主因=Draw 全量逐项绘制，Crop 为全列表扫描，Encode 占比随像素定。）
- 本切片不做：瓦片/增量/异步快照、<150ms 承诺（D4-1）。

## 2. 分级阈值 tier

- 机制：`quality.tier.largeMinItems` + `quality.tier.large.{refined,interactive}`；**默认 `largeMinItems=0`＝永不切档（零变化）**。
- 建议值：由 `--calibrate` 产出（只建议不自动应用）；本切片默认值维持，逐档理由=默认零变化避免无依据放宽。
- 如实披露：当前超时图未因 tier 默认值改变行为。

## 3. 保真扩面结果

| 项 | 结果 | 证据 |
|---|---|---|
| Ellipse/Spline/Dimension/Leader/RasterImage 哈希投影 | 已扩（字段集见 DrawingSession.ProjectEntity 注释） | HashFiveTypeProjectionTests |
| 同五类签名扩面 | 已扩 | SemanticSignature_FiveTypes_CoversTypeSpecificFields |
| 整圆弧 end=0 vs 2π | 签名腿已区分（fullCircle，写出器归一化口径） | FullCircleArc_Distinguishes… + 13 组往返不变 Theory |
| 有理样条 Z/Weights | 文件级往返保真（证据等级=**SyntheticFile**；语料扫描结果：<按实测填：真实语料含/不含有理样条>） | RationalSpline_FileRoundTrip |
| 语料五类覆盖 | <按 outputs/perf-baseline/generalization/roundtrip-corpus.md 实测填：出现哪些类型行> | 12 图往返用例 |
| 哈希值变化 | 扩面后与旧版不等（旧 overlay「来源哈希不一致」属预期，D4-5） | 本节披露 |

## 4. 脱敏与未执行项

- 交付物两查（任意盘符 + 机名）：<实测填 paths-ok + hostname-ok>。
- 未执行：千万级图验证；属性级丢失 writer/reader 判定；DxfRecordName 真实背书；verified-empty 真实路径补强（均留档）。
```

- [ ] **Step 3: spec §7 回填**

把 spec §7「初始残余边界」各条替换为实测结论（分段数字出处、SyntheticFile 证据等级、哈希变化披露、tier 默认零变化）。

- [ ] **Step 4: 全量门禁 + 脱敏两查**

Run:
```bash
dotnet build CadAgent.sln --nologo -v q
dotnet test CadAgent.sln --no-build --nologo -v q --filter "FullyQualifiedName!~Zwcad"
grep -rnE '[A-Za-z]:[\\/]' docs/verification/perf-fidelity-4-protocol.md docs/superpowers/specs/2026-12-15-perf-fidelity-residual-design.md || echo paths-ok
grep -rn "$(hostname)" docs/verification/perf-fidelity-4-protocol.md docs/superpowers/specs/2026-12-15-perf-fidelity-residual-design.md || echo hostname-ok
```
Expected: 0 失败（通过数 ≥ 3287 + 新增用例数，只增不减）；两查全 pass。

- [ ] **Step 5: Commit**

```bash
git add tools/CadAgent.PerfBaseline/baselines/headless-win11.json docs/verification/perf-fidelity-4-protocol.md docs/superpowers/specs/2026-12-15-perf-fidelity-residual-design.md
git commit -m "docs(perf): 12 图基线刷新（分段指标）+ 性能/保真残余协议回填"
```

---

## 自审记录（计划完成时）

- Spec 覆盖：D4-1→Task 5/7；D4-2→Task 1-4（留档项见 Task 7 §4）；D4-3→Task 4（SyntheticFile 标注）；D4-5→Task 1 注释 + Task 7 §3；tier→Task 6；基线刷新→Task 7；判别力→各任务变异用例；脱敏→Task 7 Step 4。
- 类型一致性：`SnapshotTimings(double CropMs, DrawMs, EncodeMs)`（Task 5 定义与 BenchSession/测试一致）；`QualityTier.LargeMinItems/Large`（Task 6 内一致）；`BaselineEntry` 尾部 4 个可空参数在 MetricsModel/ToEntry/Compare/测试四处同名。
- 已知实施期变数（规则已给，非占位）：五类夹具 API 形状（以实测为准改夹具不改断言）；语料含五类/有理样条的覆盖数（Task 7 如实填）；`RenderItemDrawerTests` 的决策 seam 名（用文件既有 seam）；`RenderSnapshotProviderTests` 合成夹具沿用既有写法。
