using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// G6-3（子集）：符号算量 = 不变模板匹配 + 竞争分配去重 + 计数/差异披露。
/// 三条判别力用例：①旋转/镜像/缩放实例计数一致；②竞争实例只归属一个模板且歧义进 Warnings；
/// ③takeoff 计数与图例声明数不等时 delta 非零且进 Warnings（不得静默取整）。
/// </summary>
public class SymbolTakeoffTests
{
    private static List<Entity> BaseShape() => new()
    {
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 6, 0) },
        new Circle { Center = new XYZ(4, 3, 0), Radius = 1.5 },
        new Arc { Center = new XYZ(8, 8, 0), Radius = 2, StartAngle = 0, EndAngle = Math.PI / 2 },
    };

    /// <summary>近似模板：第二条线端点 6 → 5.5（归一化偏移 0.05），与基准模板构成竞争。</summary>
    private static List<Entity> NearShape() => new()
    {
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 5.5, 0) },
        new Circle { Center = new XYZ(4, 3, 0), Radius = 1.5 },
        new Arc { Center = new XYZ(8, 8, 0), Radius = 2, StartAngle = 0, EndAngle = Math.PI / 2 },
    };

    private static List<Entity> Rotated(double theta) => Transformed(theta, 1, 0, 0);
    private static List<Entity> Scaled(double s) => Transformed(0, s, 0, 0);

    private static List<Entity> Transformed(double theta, double s, double dx, double dy)
    {
        double cos = Math.Cos(theta), sin = Math.Sin(theta);
        (double X, double Y) P(double x, double y)
            => (s * (x * cos - y * sin) + dx, s * (x * sin + y * cos) + dy);
        var a = P(0, 0); var b = P(10, 0);
        var c = P(0, 0); var d = P(0, 6);
        var e = P(4, 3); var f = P(8, 8);
        return new List<Entity>
        {
            new Line { StartPoint = new XYZ(a.X, a.Y, 0), EndPoint = new XYZ(b.X, b.Y, 0) },
            new Line { StartPoint = new XYZ(c.X, c.Y, 0), EndPoint = new XYZ(d.X, d.Y, 0) },
            new Circle { Center = new XYZ(e.X, e.Y, 0), Radius = 1.5 * s },
            new Arc
            {
                Center = new XYZ(f.X, f.Y, 0), Radius = 2 * s,
                StartAngle = 0 + theta, EndAngle = Math.PI / 2 + theta,
            },
        };
    }

    private static List<Entity> Mirrored() => new()
    {
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, -6, 0) },
        new Circle { Center = new XYZ(4, -3, 0), Radius = 1.5 },
        new Arc { Center = new XYZ(8, -8, 0), Radius = 2, StartAngle = -Math.PI / 2, EndAngle = 0 },
    };

    private static SymbolTemplate Tpl(string name, IEnumerable<Entity> ents, int? declared = null)
        => new(name, InvariantSymbolFingerprint.FromEntities(ents)!, declared);

    private static SymbolInstance Inst(string handle, IEnumerable<Entity> ents)
        => new(handle, InvariantSymbolFingerprint.FromEntities(ents)!);

    // ---- 判别力用例 ①：旋转/镜像/缩放实例计数一致 ----

    [Fact]
    public void RotatedMirroredScaledInstances_AllCountUnderSameTemplate()
    {
        var templates = new[] { Tpl("M1", BaseShape(), declared: 3) };
        var instances = new[]
        {
            Inst("h-base", BaseShape()),
            Inst("h-rot", Rotated(0.7)),
            Inst("h-rot90", Rotated(Math.PI / 2)),
            Inst("h-mirror", Mirrored()),
            Inst("h-scale", Scaled(2.5)),
            Inst("h-moved", Transformed(0, 1, 500, -300)),
        };
        var r = SymbolTakeoff.Run(templates, instances);

        var t = Assert.Single(r.Templates);
        Assert.Equal("M1", t.Name);
        Assert.Equal(6, t.Count); // 三种变换各一组 + 基准 + 平移，全部归同一模板
        Assert.Equal(6, t.Handles.Count);
        Assert.Equal(3, t.DeclaredCount);
        Assert.Equal(3, t.Delta); // 6 - 3，如实披露不取整
        Assert.All(r.Assignments, a => Assert.Equal("M1", a.TemplateName));
        Assert.Contains(r.Warnings, w => w.Contains("M1") && w.Contains("3"));
    }

    // ---- 判别力用例 ②：竞争分配唯一归属 + 歧义披露 ----

    [Fact]
    public void ContendedInstance_AssignedToExactlyOneTemplate_AmbiguityDisclosed()
    {
        var templates = new[]
        {
            Tpl("M1", BaseShape()),
            Tpl("M2", NearShape()),
        };
        var instances = new[] { Inst("h-1", BaseShape()) };
        var r = SymbolTakeoff.Run(templates, instances);

        var m1 = r.Templates.Single(t => t.Name == "M1");
        var m2 = r.Templates.Single(t => t.Name == "M2");
        Assert.Equal(1, m1.Count);
        Assert.Equal(0, m2.Count); // 同一实例不得被两个模板同时计入
        Assert.Equal(1, m1.Handles.Count + m2.Handles.Count); // 全局唯一归属
        var a = Assert.Single(r.Assignments);
        Assert.Equal("M1", a.TemplateName);
        Assert.Equal(2, a.ContenderCount);
        Assert.Contains(r.Warnings, w => w.Contains("h-1") && w.Contains("M1") && w.Contains("M2"));
    }

    [Fact]
    public void EveryInstance_AssignedAtMostOnce_AcrossAllTemplates()
    {
        var templates = new[]
        {
            Tpl("M1", BaseShape()),
            Tpl("M2", NearShape()),
            Tpl("M3", Scaled(2.5)),
        };
        var instances = new[]
        {
            Inst("h-1", BaseShape()),
            Inst("h-2", NearShape()),
            Inst("h-3", Rotated(1.1)),
        };
        var r = SymbolTakeoff.Run(templates, instances);
        var all = r.Templates.SelectMany(t => t.Handles).ToList();
        Assert.Equal(all.Count, all.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(3, all.Count);
    }

    // ---- 判别力用例 ③：差异如实披露 ----

    [Fact]
    public void CountDiffersFromDeclared_DeltaNonZeroAndWarned()
    {
        var templates = new[] { Tpl("M1", BaseShape(), declared: 6) };
        var instances = new[]
        {
            Inst("h-1", BaseShape()),
            Inst("h-2", Rotated(0.4)),
            Inst("h-3", Mirrored()),
        };
        var r = SymbolTakeoff.Run(templates, instances);
        var t = Assert.Single(r.Templates);
        Assert.Equal(3, t.Count);
        Assert.Equal(6, t.DeclaredCount);
        Assert.Equal(-3, t.Delta); // 3 - 6，不取整不静默
        Assert.Contains(r.Warnings, w => w.Contains("M1") && w.Contains("-3"));
    }

    [Fact]
    public void CountEqualsDeclared_DeltaZero_NoDeltaWarning()
    {
        var templates = new[] { Tpl("M1", BaseShape(), declared: 2) };
        var instances = new[] { Inst("h-1", BaseShape()), Inst("h-2", Mirrored()) };
        var r = SymbolTakeoff.Run(templates, instances);
        var t = Assert.Single(r.Templates);
        Assert.Equal(0, t.Delta);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("差异"));
    }

    [Fact]
    public void DeclaredCountNull_DeltaNull_NoDeltaWarning()
    {
        var templates = new[] { Tpl("M1", BaseShape()) };
        var r = SymbolTakeoff.Run(templates, new[] { Inst("h-1", BaseShape()) });
        var t = Assert.Single(r.Templates);
        Assert.Null(t.DeclaredCount);
        Assert.Null(t.Delta);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("差异"));
    }

    [Fact]
    public void TemplateWithoutInstances_CountZero_DeltaDisclosed()
    {
        var templates = new[] { Tpl("M1", BaseShape(), declared: 4) };
        var r = SymbolTakeoff.Run(templates, Array.Empty<SymbolInstance>());
        var t = Assert.Single(r.Templates);
        Assert.Equal(0, t.Count);
        Assert.Equal(-4, t.Delta);
        Assert.Contains(r.Warnings, w => w.Contains("M1"));
    }

    [Fact]
    public void UnmatchedInstance_UnassignedAndWarned()
    {
        var templates = new[] { Tpl("M1", BaseShape()) };
        var other = new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 5, 0) },
            new Line { StartPoint = new XYZ(1, 5, 0), EndPoint = new XYZ(3, 1, 0) },
            new Line { StartPoint = new XYZ(3, 1, 0), EndPoint = new XYZ(0, 0, 0) },
        };
        var r = SymbolTakeoff.Run(templates, new[] { Inst("h-x", other) });
        Assert.Equal(0, Assert.Single(r.Templates).Count);
        var a = Assert.Single(r.Assignments);
        Assert.Null(a.TemplateName);
        Assert.Equal(0, a.ContenderCount);
        Assert.Contains(r.Warnings, w => w.Contains("h-x"));
    }

    [Fact]
    public void DuplicateTemplateNames_SecondIgnoredWithWarning()
    {
        var templates = new[]
        {
            Tpl("M1", BaseShape(), declared: 1),
            Tpl("M1", NearShape(), declared: 9),
        };
        var r = SymbolTakeoff.Run(templates, new[] { Inst("h-1", BaseShape()) });
        var t = Assert.Single(r.Templates);
        Assert.Equal(1, t.DeclaredCount); // 取首个，后续重名不进统计
        Assert.Contains(r.Warnings, w => w.Contains("M1"));
    }

    [Fact]
    public void DuplicateInstanceHandle_CountedOnce_AndWarned()
    {
        var templates = new[] { Tpl("M1", BaseShape(), declared: 1) };
        var r = SymbolTakeoff.Run(templates, new[]
        {
            Inst("h-1", BaseShape()),
            Inst("h-1", BaseShape()),
        });
        var t = Assert.Single(r.Templates);
        Assert.Equal(1, t.Count); // 同一句柄不得双计
        Assert.Single(t.Handles);
        Assert.Single(r.Assignments);
        Assert.Contains(r.Warnings, w => w.Contains("h-1") && w.Contains("重复"));
    }

    [Fact]
    public void NoTemplates_AllInstancesUnassignedAndWarned_NoThrow()
    {
        var r = SymbolTakeoff.Run(Array.Empty<SymbolTemplate>(), new[] { Inst("h-1", BaseShape()) });
        Assert.Empty(r.Templates);
        var a = Assert.Single(r.Assignments);
        Assert.Null(a.TemplateName);
        Assert.Contains(r.Warnings, w => w.Contains("h-1"));
    }

    [Fact]
    public void Deterministic_TemplateOrderIndependent()
    {
        var a = SymbolTakeoff.Run(
            new[] { Tpl("M1", BaseShape(), 2), Tpl("M2", NearShape(), 1) },
            new[] { Inst("h-1", BaseShape()), Inst("h-2", NearShape()) });
        var b = SymbolTakeoff.Run(
            new[] { Tpl("M2", NearShape(), 1), Tpl("M1", BaseShape(), 2) },
            new[] { Inst("h-2", NearShape()), Inst("h-1", BaseShape()) });
        Assert.Equal(a.Templates.Select(t => (t.Name, t.Count, t.Delta)),
            b.Templates.Select(t => (t.Name, t.Count, t.Delta)));
        Assert.Equal(a.Assignments.Select(x => (x.Handle, x.TemplateName)),
            b.Assignments.Select(x => (x.Handle, x.TemplateName)));
    }

    // ---- 文档级接线（BlockSymbolMatcher 桥接）----

    [Fact]
    public void CollectSymbolInstances_FromDocument_SkipsExcludedAndCountsInserts()
    {
        var doc = new CadDocument();
        var sym = new BlockRecord("符号块");
        foreach (var e in BaseShape()) sym.Entities.Add(e);
        doc.BlockRecords.Add(sym);
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new AttributeDefinition { Tag = "图名" });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1189, 0, 0) });
        doc.BlockRecords.Add(frame);

        // 3 个符号实例：旋转/镜像/缩放各一（插入变换不进块定义 → 同一不变指纹）
        doc.Entities.Add(new Insert(sym) { InsertPoint = new XYZ(100, 100, 0) });
        doc.Entities.Add(new Insert(sym) { InsertPoint = new XYZ(300, 100, 0), Rotation = 0.7 });
        doc.Entities.Add(new Insert(sym) { InsertPoint = new XYZ(500, 100, 0), XScale = 2, YScale = -2 });
        doc.Entities.Add(new Insert(frame) { InsertPoint = new XYZ(0, 0, 0) }); // 排除块不得进算量

        var walked = BlockWalker.Walk(doc, Array.Empty<SheetRecord>()).ToList();
        var scan = BlockSymbolMatcher.CollectSymbolInstances(walked);
        Assert.Equal(3, scan.Instances.Count);
        Assert.DoesNotContain(scan.Instances, i => i.Handle.Length == 0);

        var tpl = Tpl("M1", BaseShape(), declared: 3);
        var r = SymbolTakeoff.Run(new[] { tpl }, scan.Instances);
        var t = Assert.Single(r.Templates);
        Assert.Equal(3, t.Count);
        Assert.Equal(0, t.Delta);
    }

    [Fact]
    public void CollectSymbolInstances_NoFingerprintBlock_DisclosedNotSilentlyDropped()
    {
        var doc = new CadDocument();
        var textOnly = new BlockRecord("仅文本块");
        textOnly.Entities.Add(new TextEntity { InsertPoint = new XYZ(1, 1, 0), Height = 2, Value = "注记" });
        doc.BlockRecords.Add(textOnly);
        doc.Entities.Add(new Insert(textOnly) { InsertPoint = new XYZ(0, 0, 0) });

        var walked = BlockWalker.Walk(doc, Array.Empty<SheetRecord>()).ToList();
        var scan = BlockSymbolMatcher.CollectSymbolInstances(walked);
        Assert.Empty(scan.Instances);
        Assert.Contains(scan.Warnings, w => w.Contains("仅文本块"));
    }

    // ---- I1：文档级不变性（模板由**变换后的世界几何**构造，实例走真实 CollectSymbolInstances 路径） ----

    /// <summary>
    /// I1：图例模板相对块定义被旋转/镜像/旋转+缩放+平移绘制（世界几何）时，
    /// 走真实产品路径扫出的插入实例仍必须匹配该模板——即「删掉不变性」会让本用例转红。
    /// （既有 <c>CollectSymbolInstances_FromDocument_*</c> 的模板与块定义同为恒等几何，
    /// 不变性被删也恒绿，故不能作为不变性的文档级回归保护。）
    /// </summary>
    [Fact]
    public void CollectSymbolInstances_LegendTemplateDrawnTransformed_StillMatchesInsertInstance()
    {
        var doc = new CadDocument();
        var sym = new BlockRecord("符号块");
        foreach (var e in BaseShape()) sym.Entities.Add(e);
        doc.BlockRecords.Add(sym);
        doc.Entities.Add(new Insert(sym) { InsertPoint = new XYZ(100, 100, 0) });

        var walked = BlockWalker.Walk(doc, Array.Empty<SheetRecord>()).ToList();
        var scan = BlockSymbolMatcher.CollectSymbolInstances(walked);
        Assert.Single(scan.Instances);

        // 模板 1：图例符号相对块定义被旋转 0.7 rad 并平移到别处（世界几何）
        var rot = SymbolTakeoff.Run(new[] { Tpl("M-rot", Transformed(0.7, 1, 500, -300), 1) }, scan.Instances);
        Assert.Equal(1, Assert.Single(rot.Templates).Count);
        Assert.All(rot.Assignments, a => Assert.Equal("M-rot", a.TemplateName));

        // 模板 2：图例符号相对块定义被镜像（世界几何）
        var mir = SymbolTakeoff.Run(new[] { Tpl("M-mir", Mirrored(), 1) }, scan.Instances);
        Assert.Equal(1, Assert.Single(mir.Templates).Count);
        Assert.All(mir.Assignments, a => Assert.Equal("M-mir", a.TemplateName));

        // 模板 3：旋转 + 均匀缩放 + 平移复合
        var all = SymbolTakeoff.Run(new[] { Tpl("M-all", Transformed(Math.PI / 2, 3, 40, -20), 1) }, scan.Instances);
        Assert.Equal(1, Assert.Single(all.Templates).Count);
        Assert.All(all.Assignments, a => Assert.Equal("M-all", a.TemplateName));
    }

    /// <summary>
    /// I1 已知边界（钉住，不静默）：实例指纹取**块定义几何**（恒等变换），**插入变换被刻意忽略** →
    /// 非均匀缩放插入（2×-x / 1×-y 畸变）同样算作该模板。母表 G6-3 行已如实披露该口径。
    /// </summary>
    [Fact]
    public void CollectSymbolInstances_NonUniformScaledInsert_StillCountsAsTemplate_KnownLimit()
    {
        var doc = new CadDocument();
        var sym = new BlockRecord("符号块");
        foreach (var e in BaseShape()) sym.Entities.Add(e);
        doc.BlockRecords.Add(sym);
        doc.Entities.Add(new Insert(sym)
        {
            InsertPoint = new XYZ(100, 100, 0), XScale = 2, YScale = 1, Rotation = 0.3,
        });

        var walked = BlockWalker.Walk(doc, Array.Empty<SheetRecord>()).ToList();
        var scan = BlockSymbolMatcher.CollectSymbolInstances(walked);
        var r = SymbolTakeoff.Run(new[] { Tpl("M1", BaseShape(), 1) }, scan.Instances);
        Assert.Equal(1, Assert.Single(r.Templates).Count);
    }

    // ---- I3：实例身份键不得只用裸句柄（句柄降级/重复时不得少计） ----

    /// <summary>
    /// I3：两个**不同**实例的裸句柄相同（ACadSharp 读侧重复句柄降级 Handle=0 后重分配，
    /// 本仓已取证该机制真实存在）但块名不同 → 必须按两个实例计，不得少计。
    /// </summary>
    [Fact]
    public void DistinctInstances_SameDegradedHandle_DifferentBlock_BothCounted()
    {
        var fp = InvariantSymbolFingerprint.FromEntities(BaseShape())!;
        var templates = new[] { new SymbolTemplate("M1", fp, 2) };
        var instances = new[]
        {
            new SymbolInstance("0", fp, "符号块A", 100, 100),
            new SymbolInstance("0", fp, "符号块B", 300, 100),
        };
        var r = SymbolTakeoff.Run(templates, instances);

        var t = Assert.Single(r.Templates);
        Assert.Equal(2, t.Count); // 不得因句柄相同而少计
        Assert.Equal(2, t.InstanceKeys.Count);
        Assert.Equal(0, t.Delta);
        Assert.Equal(2, r.Assignments.Count);
        Assert.Contains(r.Warnings, w => w.Contains("句柄") && w.Contains("0"));
        // 全局唯一归属按**身份键**钉住（裸句柄相同，Handles 上已无法区分）
        var allKeys = r.Templates.SelectMany(x => x.InstanceKeys).ToList();
        Assert.Equal(allKeys.Count, allKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, allKeys.Count);
    }

    /// <summary>I3：同句柄同块名但插入点不同 → 仍按两个实例计（身份键含插入点）。</summary>
    [Fact]
    public void DistinctInstances_SameHandleSameBlock_DifferentInsertPoint_BothCounted()
    {
        var fp = InvariantSymbolFingerprint.FromEntities(BaseShape())!;
        var templates = new[] { new SymbolTemplate("M1", fp, 2) };
        var instances = new[]
        {
            new SymbolInstance("0", fp, "符号块A", 100, 100),
            new SymbolInstance("0", fp, "符号块A", 300, 100),
        };
        var r = SymbolTakeoff.Run(templates, instances);

        var t = Assert.Single(r.Templates);
        Assert.Equal(2, t.Count);
        Assert.Equal(0, t.Delta);
        Assert.Equal(2, r.Assignments.Count);
        Assert.Contains(r.Warnings, w => w.Contains("句柄"));
    }

    /// <summary>I3（文档级）：模拟句柄降级——两个不同插入的 HandlePath 相同，仍不得少计。</summary>
    [Fact]
    public void CollectSymbolInstances_DegradedDuplicateHandlePath_DistinctInstances_NotUnderCounted()
    {
        var doc = new CadDocument();
        var symA = new BlockRecord("符号块A");
        foreach (var e in BaseShape()) symA.Entities.Add(e);
        doc.BlockRecords.Add(symA);
        var symB = new BlockRecord("符号块B");
        foreach (var e in BaseShape()) symB.Entities.Add(e);
        doc.BlockRecords.Add(symB);

        var insA = new Insert(symA) { InsertPoint = new XYZ(100, 100, 0) };
        var insB = new Insert(symB) { InsertPoint = new XYZ(300, 100, 0) };
        // 句柄降级：两个不同插入的 HandlePath 相同（"0"）
        var walked = new List<WalkedEntity>
        {
            new(insA, "0", "0", 100, 100, null, Array.Empty<(double, double)>()),
            new(insB, "0", "0", 300, 100, null, Array.Empty<(double, double)>()),
        };

        var scan = BlockSymbolMatcher.CollectSymbolInstances(walked);
        Assert.Equal(2, scan.Instances.Count);

        var r = SymbolTakeoff.Run(new[] { Tpl("M1", BaseShape(), 2) }, scan.Instances);
        var t = Assert.Single(r.Templates);
        Assert.Equal(2, t.Count);
        Assert.Equal(0, t.Delta);
        Assert.Contains(r.Warnings, w => w.Contains("句柄"));
    }

    // ---- MINSERT：阵列副本数不进算量（欠计必须可观察，不得静默） ----

    /// <summary>
    /// MINSERT（选项 b：披露欠计，不展开阵列）：阵列按 1 个实例计入，
    /// 欠计事实必须进 <c>Warnings</c>（<c>BlockWalker</c> 只把每个 Insert yield 一次，无行列展开）。
    /// </summary>
    [Fact]
    public void CollectSymbolInstances_MInsertArray_CountedAsOne_UnderCountDisclosedInWarnings()
    {
        var doc = new CadDocument();
        var sym = new BlockRecord("符号块");
        foreach (var e in BaseShape()) sym.Entities.Add(e);
        doc.BlockRecords.Add(sym);
        doc.Entities.Add(new Insert(sym)
        {
            InsertPoint = new XYZ(100, 100, 0),
            RowCount = 2, ColumnCount = 3, RowSpacing = 50, ColumnSpacing = 50,
        });

        var walked = BlockWalker.Walk(doc, Array.Empty<SheetRecord>()).ToList();
        var scan = BlockSymbolMatcher.CollectSymbolInstances(walked);
        Assert.Single(scan.Instances); // 阵列副本数不进算量（欠计）
        Assert.Contains(scan.Warnings,
            w => w.Contains("符号块") && w.Contains("2x3") && w.Contains("6") && w.Contains("MINSERT"));
    }
}
