using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// BF-T1：块几何指纹算法测试（spec §13.2）。
/// R1 API 定型：实体点属性为 CSMath.XYZ（与 BlockWalkerTests 同口径 new XYZ(x,y,0)）；
/// Arc.StartAngle/EndAngle 为弧度（DoorArcDetector 已对 ACadSharp 3.8.35 核实）。
/// </summary>
public class BlockFingerprintTests
{
    // 基准符号：横线 (0,0)-(10,0) + 圆 (5,3) r=2；bbox 10×5，Aspect=0.5。
    private static List<Entity> Symbol() => new()
    {
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        new Circle { Center = new XYZ(5, 3, 0), Radius = 2 },
    };

    [Fact]
    public void Extract_CloneAndScaledAndTranslated_SameHash()
    {
        var a = BlockFingerprint.Extract(Symbol())!;
        var scaled = Symbol();
        ((Line)scaled[0]).StartPoint = new XYZ(25, 25, 0);
        ((Line)scaled[0]).EndPoint = new XYZ(50, 25, 0);
        ((Circle)scaled[1]).Center = new XYZ(37.5, 32.5, 0);
        ((Circle)scaled[1]).Radius = 5;
        var b = BlockFingerprint.Extract(scaled)!;
        Assert.Equal(a.Hash, b.Hash); // 平移+均匀缩放不变
    }

    [Fact]
    public void Extract_TextDifference_SameHash()
    {
        var withText = Symbol();
        withText.Add(new TextEntity { InsertPoint = new XYZ(1, 1, 0), Height = 2, Value = "注记" });
        Assert.Equal(BlockFingerprint.Extract(Symbol())!.Hash, BlockFingerprint.Extract(withText)!.Hash);
    }

    [Fact]
    public void Extract_NoWhitelistGeometry_Null()
    {
        Assert.Null(BlockFingerprint.Extract(new List<Entity> { new TextEntity { Height = 1 } }));
        Assert.Null(BlockFingerprint.Extract(new List<Entity>()));
    }

    [Fact]
    public void Extract_DegenerateSingleAxis_Normalizes()
    {
        var fp = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(3, 7, 0), EndPoint = new XYZ(3, 17, 0) },
        })!;
        Assert.NotNull(fp); // 最长边归一，退化 bbox 安全
        Assert.Equal(0, fp.Geom.Aspect, 3);
    }

    [Fact]
    public void Extract_NonFiniteCoordinate_EntityDropped()
    {
        var ents = Symbol();
        ents.Add(new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(1, 1, 0) });
        var fp = BlockFingerprint.Extract(ents)!;
        Assert.Equal(BlockFingerprint.Extract(Symbol())!.Hash, fp.Hash);
    }

    [Fact]
    public void Distance_PerturbedEndpoint_SmallPositive()
    {
        var a = BlockFingerprint.Extract(Symbol())!;
        var perturbed = Symbol();
        ((Line)perturbed[0]).EndPoint = new XYZ(10.5, 0, 0); // 归一化后偏移 0.05
        var b = BlockFingerprint.Extract(perturbed)!;
        Assert.NotEqual(a.Hash, b.Hash);
        double d = BlockFingerprint.Distance(a, b);
        Assert.InRange(d, 0.001, BlockFingerprint.NearThreshold);
    }

    [Fact]
    public void Distance_HistogramMismatch_One()
    {
        var a = BlockFingerprint.Extract(Symbol())!;
        var extra = Symbol();
        extra.Add(new Circle { Center = new XYZ(1, 1, 0), Radius = 1 });
        var b = BlockFingerprint.Extract(extra)!;
        Assert.False(BlockFingerprint.Compatible(a, b));
        Assert.Equal(1.0, BlockFingerprint.Distance(a, b));
    }

    [Fact]
    public void Distance_Identical_Zero_AndConfidenceFormula()
    {
        // R3 机械守卫（fix wave）：阈值字面量钉住——静默改阈必须显式改此断言，禁止无声漂移。
        Assert.Equal(0.15, BlockFingerprint.NearThreshold);
        var a = BlockFingerprint.Extract(Symbol())!;
        Assert.Equal(0, BlockFingerprint.Distance(a, a), 9);
        Assert.Equal(0.9, BlockFingerprint.Confidence(0), 9);
        Assert.Equal(0.6, BlockFingerprint.Confidence(BlockFingerprint.NearThreshold), 9);
        Assert.True(BlockFingerprint.Confidence(BlockFingerprint.NearThreshold) < 0.8); // 闸下（d=0.15≥0.05 限定域）
    }

    [Fact]
    public void Distance_LineDirectionReversal_Invariant()
    {
        var a = BlockFingerprint.Extract(Symbol())!;
        var rev = Symbol();
        var l = (Line)rev[0];
        (l.StartPoint, l.EndPoint) = (l.EndPoint, l.StartPoint);
        Assert.Equal(0, BlockFingerprint.Distance(a, BlockFingerprint.Extract(rev)!), 9);
    }

    // BF-T2 顺带闭合 T1 遗留 minor：弧夹具覆盖 MatchArcs/AngDiff 绕回。
    // 弧角跨 0/2π：起角 2π-0.1（≈355°）vs 0.05（≈3°）——环形短弧差≈0.15 rad，
    // 而非朴素差≈6.13 rad；若无绕回处理距离会被钳到 1.0。
    [Fact]
    public void Distance_ArcAnglesAcrossZeroWrap_ShortCircularDiff()
    {
        var a = BlockFingerprint.Extract(new List<Entity>
        {
            new Arc { Center = new XYZ(0, 0, 0), Radius = 5, StartAngle = 2 * Math.PI - 0.1, EndAngle = 2 * Math.PI - 0.05 },
        })!;
        var b = BlockFingerprint.Extract(new List<Entity>
        {
            new Arc { Center = new XYZ(0, 0, 0), Radius = 5, StartAngle = 0.05, EndAngle = 0.1 },
        })!;
        Assert.NotEqual(a.Hash, b.Hash); // 角度原样入哈希——跨 0 表示不同串
        Assert.True(BlockFingerprint.Compatible(a, b));
        double d = BlockFingerprint.Distance(a, b);
        // 量化后角差各≈0.1502 → d = 0.5×(0.1502+0.1502)/2 ≈ 0.0751（绕回短弧）
        Assert.InRange(d, 0.07, 0.08);
        Assert.True(d < BlockFingerprint.NearThreshold);
    }

    // ---- PR#21 合并前 ISTQB 修复波 2（I2 + 择要 Minor，纯测试新增）----

    /// <summary>
    /// I2（核心不变量无条件守卫）：哈希实体顺序无关——Symbol() 反转 + 多实体混合
    /// 固定置换（2 线 2 圆 1 弧）→ 哈希逐位相等。不依赖真实标本，无条件运行。
    /// </summary>
    [Fact]
    public void Extract_EntityOrderPermuted_SameHash()
    {
        var baseline = BlockFingerprint.Extract(Symbol())!;
        var reversed = Symbol();
        reversed.Reverse();
        Assert.Equal(baseline.Hash, BlockFingerprint.Extract(reversed)!.Hash);
        // 多实体混合打乱：类内规范排序同样顺序无关（固定置换，非随机，确定性）
        static List<Entity> Multi() => new()
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
            new Circle { Center = new XYZ(5, 3, 0), Radius = 2 },
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 10, 0) },
            new Arc { Center = new XYZ(2, 2, 0), Radius = 1, StartAngle = 0, EndAngle = Math.PI / 2 },
            new Circle { Center = new XYZ(8, 8, 0), Radius = 1 },
        };
        var m = BlockFingerprint.Extract(Multi())!;
        var shuffled = Multi();
        shuffled.Reverse();
        (shuffled[0], shuffled[4]) = (shuffled[4], shuffled[0]);
        Assert.Equal(m.Hash, BlockFingerprint.Extract(shuffled)!.Hash);
    }

    /// <summary>M1（点状退化）：零长线 / 重合微半径圆 → bbox scale&lt;1e-9 → Extract null 钉住。</summary>
    [Fact]
    public void Extract_PointDegenerate_Null()
    {
        // 零长线：bbox 0×0 → scale=0&lt;1e-9 → null
        Assert.Null(BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(3, 7, 0), EndPoint = new XYZ(3, 7, 0) },
        }));
        // 重合微半径圆（ACadSharp 要求 Radius>0，零半径不可构造）：外接矩形 2e-12 → 同样退化 null
        Assert.Null(BlockFingerprint.Extract(new List<Entity>
        {
            new Circle { Center = new XYZ(1, 1, 0), Radius = 1e-12 },
            new Circle { Center = new XYZ(1, 1, 0), Radius = 1e-12 },
        }));
    }

    /// <summary>零长段容差随坐标量级放大（ScaleContext 派生）：GIS 量级（1e7）坐标下 5e-6 长度的
    /// 线段是坐标圆整噪声，必须按零长段剔除、不进哈希；旧绝对 1e-6 阈值会把它当真实图元收进指纹。</summary>
    [Fact]
    public void Extract_GisScale_RoundOffNoiseSegment_Dropped()
    {
        var clean = new List<Entity>
        {
            new Line { StartPoint = new XYZ(1e7, 1e7, 0), EndPoint = new XYZ(1e7 + 500, 1e7, 0) },
            new Circle { Center = new XYZ(1e7 + 250, 1e7 + 100, 0), Radius = 80 },
        };
        var noisy = new List<Entity>(clean)
        {
            new Line { StartPoint = new XYZ(1e7 + 250, 1e7 + 250, 0), EndPoint = new XYZ(1e7 + 250 + 5e-6, 1e7 + 250, 0) },
        };
        Assert.Equal(BlockFingerprint.Extract(clean)!.Hash, BlockFingerprint.Extract(noisy)!.Hash);
    }

    /// <summary>退化 bbox 判定随坐标量级放大：GIS 量级下 4e-6 尺度的"块"是圆整噪声（旧绝对 1e-6
    /// 阈值会放行并产出噪声指纹）→ 必须按退化判 null。</summary>
    [Fact]
    public void Extract_GisScale_MicroBbox_DegenerateNull()
    {
        Assert.Null(BlockFingerprint.Extract(new List<Entity>
        {
            new Circle { Center = new XYZ(1e7, 1e7, 0), Radius = 2e-6 },
            new Circle { Center = new XYZ(1e7, 1e7, 0), Radius = 2e-6 },
        }));
    }

    /// <summary>
    /// M5（边界择要）：Compatible |ΔAspect|=0.2 恰接受（&lt;= 口径）；恰超拒绝。
    /// 夹具纵横比 0.2（线 10×2，2.0/10.0 与字面量 0.2 同双精度）vs 0（横线）→ 差恰 0.2。
    /// </summary>
    [Fact]
    public void Compatible_AspectDeltaExactly02_Accepted_JustOverRejected()
    {
        var a = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 2, 0) },
        })!;
        var b = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        })!;
        Assert.Equal(0.2, a.Geom.Aspect, 9);
        Assert.Equal(0, b.Geom.Aspect, 9);
        Assert.True(BlockFingerprint.Compatible(a, b)); // |0.2-0|=0.2 恰接受
        var over = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 2.001, 0) },
        })!;
        Assert.False(BlockFingerprint.Compatible(b, over)); // 0.2001>0.2 恰超拒绝
    }

    /// <summary>
    /// M5（边界择要）：Distance 恰=NearThreshold(0.15) 值钉住（&lt;= 接受口径的算法侧）。
    /// 双圆夹具：外圆 C1(5,5)r5 固定 bbox 10×10；内圆 C2 平移 3（6→3）→ 归一化圆心差
    /// 0.3（0.6-0.3 双精度精确）→ 两圆平均 d=0.3/2=0.15 精确。恰超夹具（C2→2）d≈0.2&gt;阈值。
    /// </summary>
    [Fact]
    public void Distance_ExactlyAtNearThreshold_ValuePinned()
    {
        static List<Entity> BlockCircles(double innerX) => new()
        {
            new Circle { Center = new XYZ(5, 5, 0), Radius = 5 },
            new Circle { Center = new XYZ(innerX, 5, 0), Radius = 1 },
        };
        var a = BlockFingerprint.Extract(BlockCircles(6))!;
        var b = BlockFingerprint.Extract(BlockCircles(3))!;
        Assert.NotEqual(a.Hash, b.Hash); // 非精确 → 走 Distance
        Assert.True(BlockFingerprint.Compatible(a, b));
        double d = BlockFingerprint.Distance(a, b);
        Assert.Equal(BlockFingerprint.NearThreshold, d); // 精确双精度 0.15（<= 恰接受）
        var over = BlockFingerprint.Extract(BlockCircles(2))!;
        double dOver = BlockFingerprint.Distance(a, over);
        Assert.InRange(dOver, 0.19, 0.21);
        Assert.True(dOver > BlockFingerprint.NearThreshold); // 恰超阈值
    }

    /// <summary>
    /// M6（贪心多实体占用）：两线两圆交叉最近邻——used[] 占用合成钉住。
    /// 夹具：a 线 y=0/1、圆 x=3/4；b 线 y=0/3、圆 x=3/8（bbox 同宽 10，Aspect 0.1 vs 0.3 相容）。
    /// 有占用：L2→L2'(0.2)、C2→C2'(0.4) → d=(0.2+0.4)/4=0.15；
    /// 无占用（回归判别）：L2/C2 均复用最近 L1'/C1'(各 0.1) → d=0.05。断言 0.15 钉住占用语义。
    /// </summary>
    [Fact]
    public void Distance_GreedyMultiEntity_UsedOccupancyPinned()
    {
        var a = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
            new Line { StartPoint = new XYZ(0, 1, 0), EndPoint = new XYZ(10, 1, 0) },
            new Circle { Center = new XYZ(3, 0.2, 0), Radius = 0.2 },
            new Circle { Center = new XYZ(4, 0.2, 0), Radius = 0.2 },
        })!;
        var b = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
            new Line { StartPoint = new XYZ(0, 3, 0), EndPoint = new XYZ(10, 3, 0) },
            new Circle { Center = new XYZ(3, 0.2, 0), Radius = 0.2 },
            new Circle { Center = new XYZ(8, 0.2, 0), Radius = 0.2 },
        })!;
        Assert.True(BlockFingerprint.Compatible(a, b));
        double d = BlockFingerprint.Distance(a, b);
        Assert.InRange(d, 0.14, 0.16); // 有占用=0.15；无占用会落到 0.05 → 回红
        Assert.True(d > 0.1);
    }

    // ---- R9②③ 诊断披露补全（spec §13.4 NaN/∞ 剔除披露计数）----

    /// <summary>③ DroppedNonFinite：1 NaN 线 → 计 1（整条剔除口径，Finite 守卫命中即计 1）；
    /// 加性字段不破既有哈希（与无 NaN 基准逐位相等）。</summary>
    [Fact]
    public void Extract_NaNLine_DroppedNonFiniteOne()
    {
        var ents = Symbol();
        ents.Add(new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(1, 1, 0) });
        var fp = BlockFingerprint.Extract(ents)!;
        Assert.Equal(1, fp.DroppedNonFinite);
        Assert.Equal(BlockFingerprint.Extract(Symbol())!.Hash, fp.Hash); // 哈希口径不变
    }

    /// <summary>③ 全有限实体 → DroppedNonFinite=0（加性字段默认口径）。</summary>
    [Fact]
    public void Extract_AllFinite_DroppedNonFiniteZero()
    {
        Assert.Equal(0, BlockFingerprint.Extract(Symbol())!.DroppedNonFinite);
    }

    /// <summary>③ ∞ 半径圆 + NaN 圆心弧 → 各计 1 合计 2（NaN 与 ∞ 同守卫口径）。</summary>
    [Fact]
    public void Extract_InfinityCircleAndNaNArc_DroppedNonFiniteTwo()
    {
        var ents = Symbol();
        ents.Add(new Circle { Center = new XYZ(1, 1, 0), Radius = double.PositiveInfinity });
        ents.Add(new Arc { Center = new XYZ(double.NaN, 0, 0), Radius = 5, StartAngle = 0, EndAngle = 1 });
        var fp = BlockFingerprint.Extract(ents)!;
        Assert.Equal(2, fp.DroppedNonFinite);
    }

    /// <summary>③ out 重载：NaN-only 块 Extract→null 但剔除数不丢（代理块披露通道）；
    /// 非 null 路径 out 值与 record 字段一致。</summary>
    [Fact]
    public void Extract_OutOverload_NaNOnlyNullFp_DroppedStillCounted()
    {
        var fp = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(1, 1, 0) },
        }, out int dropped);
        Assert.Null(fp); // 零白名单几何（NaN 线整条剔除后为空）
        Assert.Equal(1, dropped);
        var ents = Symbol();
        ents.Add(new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(1, 1, 0) });
        var fp2 = BlockFingerprint.Extract(ents, out int dropped2)!;
        Assert.Equal(1, dropped2);
        Assert.Equal(fp2.DroppedNonFinite, dropped2);
    }

    /// <summary>③ out 重载第二 null 分支（退化 bbox）dropped 判别：零长 Line（2026-12-04 起按
    /// 无效图元剔除计 1）+ NaN Line（剔除计 1）→ fp null 且 dropped=2——
    /// 钉住退化 null 路径剔除数同样不丢（与零白名单 null 分支测试形成判别对）。</summary>
    [Fact]
    public void Extract_OutOverload_DegenerateBboxNullFp_DroppedStillCounted()
    {
        var fp = BlockFingerprint.Extract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(3, 7, 0), EndPoint = new XYZ(3, 7, 0) }, // 零长线：白名单存活，bbox 退化
            new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(1, 1, 0) }, // NaN 线：整条剔除计 1
        }, out int dropped);
        Assert.Null(fp); // 零长线/NaN 线均剔除后无有效几何
        Assert.Equal(2, dropped);
    }

    // ---- FP-EXT：多段线/填充/样条/椭圆/实体填充/嵌套块扩展（spec §13.2 加性口径）----

    /// <summary>旧 L/C/A 口径逐位不变：无多段线块的哈希钉住（扩展前实测值，禁止静默漂移）。</summary>
    [Fact]
    public void Extract_LegacyLineCircleArc_HashUnchanged()
    {
        Assert.Equal("2939D1FC1AC6B8973D01FA8DD286F4C79601BC565847254ACB9DD63F02F3F378",
            BlockFingerprint.Extract(Symbol())!.Hash);
        var mixed = Symbol();
        mixed.Add(new Arc { Center = new XYZ(2, 2, 0), Radius = 1, StartAngle = 0, EndAngle = Math.PI / 2 });
        Assert.Equal("27A57418F231D5DEF305741932BA9786995D4871334048802FFEB5FDCA366F46",
            BlockFingerprint.Extract(mixed)!.Hash);
    }

    private static List<Entity> SquareLines() => new()
    {
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        new Line { StartPoint = new XYZ(10, 0, 0), EndPoint = new XYZ(10, 10, 0) },
        new Line { StartPoint = new XYZ(10, 10, 0), EndPoint = new XYZ(0, 10, 0) },
        new Line { StartPoint = new XYZ(0, 10, 0), EndPoint = new XYZ(0, 0, 0) },
    };

    private static LwPolyline SquarePolyline(bool closed) => new(new[]
    {
        new LwPolyline.Vertex { Location = new XY(0, 0) },
        new LwPolyline.Vertex { Location = new XY(10, 0) },
        new LwPolyline.Vertex { Location = new XY(10, 10) },
        new LwPolyline.Vertex { Location = new XY(0, 10) },
    }) { IsClosed = closed };

    /// <summary>多段线方形 ≡ 4 条 Line 的哈希相等（closed 补闭合段）。</summary>
    [Fact]
    public void Extract_LwPolylineSquareClosed_EqualsFourLines()
    {
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { SquarePolyline(closed: true) })!.Hash);
    }

    /// <summary>bulge 圆弧采样确定性：同几何重复提取同哈希；平移+均匀缩放不变。</summary>
    [Fact]
    public void Extract_LwPolylineBulge_Deterministic_AndTransformInvariant()
    {
        static LwPolyline ArcPolyline(double dx, double dy, double scale) => new(new[]
        {
            new LwPolyline.Vertex { Location = new XY(dx, dy), Bulge = Math.Tan(Math.PI / 8) },
            new LwPolyline.Vertex { Location = new XY(10 * scale + dx, dy) },
        });
        var a = BlockFingerprint.Extract(new List<Entity> { ArcPolyline(0, 0, 1) })!;
        var again = BlockFingerprint.Extract(new List<Entity> { ArcPolyline(0, 0, 1) })!;
        var moved = BlockFingerprint.Extract(new List<Entity> { ArcPolyline(100, -50, 3) })!;
        Assert.Equal(a.Hash, again.Hash);
        Assert.Equal(a.Hash, moved.Hash);
        Assert.Equal(8, a.Geom.Lines.Count); // bulge 采样 8 段/段
        Assert.Empty(a.Geom.Circles);
        Assert.Empty(a.Geom.Arcs);
    }

    /// <summary>Hatch 边界 Line 参与指纹：方形边界 ≡ 4 条 Line。</summary>
    [Fact]
    public void Extract_HatchLineBoundary_EqualsFourLines()
    {
        var hatch = new Hatch();
        hatch.Paths.Add(new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[]
        {
            new Hatch.BoundaryPath.Line { Start = new XY(0, 0), End = new XY(10, 0) },
            new Hatch.BoundaryPath.Line { Start = new XY(10, 0), End = new XY(10, 10) },
            new Hatch.BoundaryPath.Line { Start = new XY(10, 10), End = new XY(0, 10) },
            new Hatch.BoundaryPath.Line { Start = new XY(0, 10), End = new XY(0, 0) },
        }));
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { hatch })!.Hash);
    }

    /// <summary>Spline 实体控制点折线 ≡ 2 条 Line；IsClosed 补闭合段。</summary>
    [Fact]
    public void Extract_SplineControlPoints_Polyline()
    {
        var spline = new Spline();
        spline.ControlPoints.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(5, 10, 0), new XYZ(10, 0, 0) });
        var expected = new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(5, 10, 0) },
            new Line { StartPoint = new XYZ(5, 10, 0), EndPoint = new XYZ(10, 0, 0) },
        };
        Assert.Equal(BlockFingerprint.Extract(expected)!.Hash,
            BlockFingerprint.Extract(new List<Entity> { spline })!.Hash);

        var closed = new Spline { IsClosed = true };
        closed.ControlPoints.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(5, 10, 0), new XYZ(10, 0, 0) });
        Assert.Equal(3, BlockFingerprint.Extract(new List<Entity> { closed })!.Geom.Lines.Count);
    }

    /// <summary>Ellipse 整椭圆按 0..2π 采样 32 段，首尾相接；平移+均匀缩放不变。</summary>
    [Fact]
    public void Extract_EllipseFull_SampledLoop32()
    {
        static Ellipse E(double dx, double dy, double s) => new()
        {
            Center = new XYZ(dx, dy, 0),
            MajorAxisEndPoint = new XYZ(5 * s, 0, 0),
            RadiusRatio = 0.5,
            StartParameter = 0,
            EndParameter = 2 * Math.PI,
        };
        var a = BlockFingerprint.Extract(new List<Entity> { E(0, 0, 1) })!;
        Assert.Equal(32, a.Geom.Lines.Count);
        // 采样闭合（未归一化原始几何）：首段起点与末段终点重合（闭合环）
        var raw = BlockFingerprint.CollectGeometry(new List<Entity> { E(0, 0, 1) }, out _)!;
        Assert.Equal(32, raw.Lines.Count);
        var first = raw.Lines[0];
        var last = raw.Lines[^1];
        Assert.True(Math.Abs(first.X1 - last.X2) < 1e-9 && Math.Abs(first.Y1 - last.Y2) < 1e-9); // 闭合（浮点容差）
        Assert.Equal(a.Hash, BlockFingerprint.Extract(new List<Entity> { E(100, 50, 2) })!.Hash);
    }

    /// <summary>Solid 四角成 4 段 ≡ 4 条 Line。</summary>
    [Fact]
    public void Extract_SolidFourCorners_EqualsFourLines()
    {
        var solid = new Solid
        {
            FirstCorner = new XYZ(0, 0, 0),
            SecondCorner = new XYZ(10, 0, 0),
            ThirdCorner = new XYZ(10, 10, 0),
            FourthCorner = new XYZ(0, 10, 0),
        };
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { solid })!.Hash);
    }

    /// <summary>Insert 平移/旋转/均匀缩放展开 ≡ 等效几何；圆保持为 C（角度随旋转调整）。</summary>
    [Fact]
    public void Extract_InsertSimilarity_EqualsFlattenedGeometry()
    {
        var block = new BlockRecord("inner");
        block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        block.Entities.Add(new Circle { Center = new XYZ(5, 3, 0), Radius = 2 });
        var insert = new Insert(block)
        {
            InsertPoint = new XYZ(100, 50, 0),
            Rotation = Math.PI / 2,
            XScale = 2,
            YScale = 2,
        };
        var expected = new List<Entity>
        {
            new Line { StartPoint = new XYZ(100, 50, 0), EndPoint = new XYZ(100, 70, 0) },
            new Circle { Center = new XYZ(94, 60, 0), Radius = 4 },
        };
        var a = BlockFingerprint.Extract(new List<Entity> { insert })!;
        var b = BlockFingerprint.Extract(expected)!;
        Assert.Equal(b.Hash, a.Hash);
        Assert.Single(a.Geom.Circles); // 均匀缩放保持 C
    }

    /// <summary>Insert 非均匀缩放：嵌套圆采样为段（不保留为 C）；镜像同样采样。</summary>
    [Fact]
    public void Extract_InsertNonUniformOrMirror_CircleSampledForSegments()
    {
        static Insert Make(BlockRecord br, double sx, double sy) => new(br)
        {
            InsertPoint = new XYZ(0, 0, 0), XScale = sx, YScale = sy,
        };
        var block = new BlockRecord("inner");
        block.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 5 });
        var nonUniform = BlockFingerprint.Extract(new List<Entity> { Make(block, 2, 1) })!;
        Assert.Empty(nonUniform.Geom.Circles);
        Assert.Equal(32, nonUniform.Geom.Lines.Count);
        var mirror = BlockFingerprint.Extract(new List<Entity> { Make(block, 1, -1) })!;
        Assert.Empty(mirror.Geom.Circles);
        Assert.Equal(32, mirror.Geom.Lines.Count);
    }

    /// <summary>自引用块（含自身 Insert）必须终止；环被跳过，几何有限且确定。</summary>
    [Fact]
    public void Extract_SelfReferencingBlock_Terminates()
    {
        var block = new BlockRecord("self");
        block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        block.Entities.Add(new Insert(block) { InsertPoint = new XYZ(0, 0, 0) });
        var fp = BlockFingerprint.Extract(block.Entities);
        Assert.NotNull(fp);
        // 顶层 Line + 自引用展开一次（更深的环被 visited 截断）→ 2 条线，重复提取确定
        Assert.Equal(2, fp!.Geom.Lines.Count);
        Assert.Equal(fp.Hash, BlockFingerprint.Extract(block.Entities)!.Hash);
    }

    /// <summary>非有限多段线整条剔除并计 1（与有限几何基线哈希一致）。</summary>
    [Fact]
    public void Extract_NonFinitePolyline_DroppedCounted()
    {
        var nan = SquarePolyline(closed: true);
        nan.Vertices[2].Location = new XY(double.NaN, 10);
        var ents = SquareLines();
        ents.Add(nan);
        var fp = BlockFingerprint.Extract(ents)!;
        Assert.Equal(1, fp.DroppedNonFinite);
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash, fp.Hash);
    }

    /// <summary>段数上限 fail-closed：超限返回 null（内部重载小阈值判别）。</summary>
    [Fact]
    public void Extract_SegmentLimitExceeded_Null()
    {
        var ents = new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) },
            new Line { StartPoint = new XYZ(0, 1, 0), EndPoint = new XYZ(1, 1, 0) },
            new Line { StartPoint = new XYZ(0, 2, 0), EndPoint = new XYZ(1, 2, 0) },
        };
        Assert.Null(BlockFingerprint.Extract(ents, out _, maxSegments: 2)); // 3 > 2 → null
        Assert.NotNull(BlockFingerprint.Extract(ents, out _, maxSegments: 3)); // 恰等 ≤ 上限
    }

    // -----------------------------------------------------------------------------------------
    // 修复轮 1：相似变换正交性 / Hatch 原子剔除 / 阵列 / 分支覆盖 / 预算
    // -----------------------------------------------------------------------------------------

    /// <summary>
    /// 审查①（Critical）：外层非均匀缩放 (2,1) + 内层旋转 45° 的复合矩阵两列范数相等但非正交
    /// （dot=1.5），旧 IsSimilarity 误判相似 → 圆被保留为 Circle（半径 sqrt2，实际椭圆轴 2/1）。
    /// 修复后必须降级为段采样，且与显式采样段几何哈希一致。
    /// </summary>
    [Fact]
    public void Extract_NestedNonUniformOuterThenRotated45_CircleSampled_MatchesExplicitSegments()
    {
        var inner = new BlockRecord("inner");
        inner.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 1 });
        var mid = new BlockRecord("mid");
        mid.Entities.Add(new Insert(inner) { Rotation = Math.PI / 4 });
        var top = new Insert(mid) { XScale = 2, YScale = 1 };

        var fp = BlockFingerprint.Extract(new List<Entity> { top })!;
        Assert.Empty(fp.Geom.Circles); // 旧实现会误留 1 个 C
        Assert.Equal(BlockFingerprint.CircleSegments, fp.Geom.Lines.Count);

        // 显式等效段：复合仿射 A=2cos, B=sin, C=-2sin, D=cos（S∘R45）
        double cos = Math.Cos(Math.PI / 4), sin = Math.Sin(Math.PI / 4);
        var expected = new List<Entity>();
        for (int i = 0; i < BlockFingerprint.CircleSegments; i++)
        {
            double t0 = 2 * Math.PI * i / BlockFingerprint.CircleSegments;
            double t1 = 2 * Math.PI * (i + 1) / BlockFingerprint.CircleSegments;
            (double X, double Y) P(double t)
            {
                double x = Math.Cos(t), y = Math.Sin(t);
                return (2 * cos * x - 2 * sin * y, sin * x + cos * y);
            }
            var p0 = P(t0); var p1 = P(t1);
            expected.Add(new Line { StartPoint = new XYZ(p0.X, p0.Y, 0), EndPoint = new XYZ(p1.X, p1.Y, 0) });
        }
        Assert.Equal(BlockFingerprint.Extract(expected)!.Hash, fp.Hash);
    }

    /// <summary>审查①：真正相似矩阵（旋转+均匀缩放）仍保留 Circle（不误降级）。</summary>
    [Fact]
    public void Extract_NestedSimilarity_KeepsCircle()
    {
        var inner = new BlockRecord("inner2");
        inner.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 1 });
        var top = new Insert(inner) { XScale = 3, YScale = 3, Rotation = Math.PI / 3 };
        var fp = BlockFingerprint.Extract(new List<Entity> { top })!;
        Assert.Single(fp.Geom.Circles);
        Assert.Empty(fp.Geom.Lines);
        // 归一化半径 = 3 / bbox 最长边（外接 6×6） = 0.5
        Assert.Equal(0.5, fp.Geom.Circles[0].R, 12);
    }

    /// <summary>审查②（Important）：Hatch 原子剔除——一个合法 path + 一个含 NaN 的 path，
    /// 整条 Hatch 丢弃（合法 path 段不得进入哈希），Dropped 计 1。</summary>
    [Fact]
    public void Extract_HatchPartiallyInvalid_WholeHatchDropped_NoPartialGeometry()
    {
        var hatch = new Hatch();
        hatch.Paths.Add(new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[]
        {
            new Hatch.BoundaryPath.Line { Start = new XY(100, 100), End = new XY(200, 100) },
            new Hatch.BoundaryPath.Line { Start = new XY(200, 100), End = new XY(200, 200) },
        }));
        hatch.Paths.Add(new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[]
        {
            new Hatch.BoundaryPath.Line { Start = new XY(double.NaN, 0), End = new XY(10, 0) },
        }));

        var ents = SquareLines();
        ents.Add(hatch);
        var fp = BlockFingerprint.Extract(ents)!;
        Assert.Equal(1, fp.DroppedNonFinite);
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash, fp.Hash); // 无部分几何
    }

    /// <summary>审查④（Important）：MINSERT 阵列展开 2x2 ≡ 手动 4 个平移插入。</summary>
    [Fact]
    public void Extract_InsertArray2x2_EqualsFourTranslatedInserts()
    {
        var block = new BlockRecord("cell");
        block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(4, 0, 0) });
        var arr = new Insert(block)
        {
            InsertPoint = new XYZ(10, 20, 0),
            ColumnCount = 2, RowCount = 2,
            ColumnSpacing = 7, RowSpacing = 11,
        };
        Assert.True(arr.IsMultiple); // 库派生属性（ColumnCount/RowCount > 1）
        var manual = new List<Entity>();
        for (int r = 0; r < 2; r++)
            for (int c = 0; c < 2; c++)
                manual.Add(new Insert(block) { InsertPoint = new XYZ(10 + c * 7, 20 + r * 11, 0) });
        Assert.Equal(BlockFingerprint.Extract(manual)!.Hash,
            BlockFingerprint.Extract(new List<Entity> { arr })!.Hash);
    }

    /// <summary>审查⑥：Hatch 边界 Arc/Ellipse/Polyline(bulge)/Spline 分支各一例（段数钉住）。</summary>
    [Fact]
    public void Extract_HatchBoundaryBranches_AllEmitSegments()
    {
        static Hatch With(Hatch.BoundaryPath.Edge edge)
        {
            var h = new Hatch();
            h.Paths.Add(new Hatch.BoundaryPath(new[] { edge }));
            return h;
        }
        Assert.Equal(BlockFingerprint.HatchArcSegments,
            BlockFingerprint.Extract(new List<Entity> { With(new Hatch.BoundaryPath.Arc
            { Center = new XY(0, 0), Radius = 5, StartAngle = 0, EndAngle = Math.PI / 2, CounterClockWise = true }) })!
                .Geom.Lines.Count);
        Assert.Equal(BlockFingerprint.HatchArcSegments,
            BlockFingerprint.Extract(new List<Entity> { With(new Hatch.BoundaryPath.Ellipse
            {
                Center = new XY(0, 0), MajorAxisEndPoint = new XY(5, 0), RadiusRatio = 0.5,
                StartAngle = 0, EndAngle = 2 * Math.PI, CounterClockWise = true,
            }) })!.Geom.Lines.Count);
        var polyLw = new LwPolyline(new[]
        {
            new LwPolyline.Vertex { Location = new XY(0, 0), Bulge = Math.Tan(Math.PI / 8) },
            new LwPolyline.Vertex { Location = new XY(10, 0) },
            new LwPolyline.Vertex { Location = new XY(10, 10) },
        });
        var poly = new Hatch.BoundaryPath.Polyline(polyLw); // IPolyline 拷贝（bulge 存顶点 Z）
        Assert.Equal(BlockFingerprint.BulgeSegments + 1,
            BlockFingerprint.Extract(new List<Entity> { With(poly) })!.Geom.Lines.Count); // 8 采样 + 1 直段
        var spline = new Hatch.BoundaryPath.Spline();
        spline.ControlPoints.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(5, 5, 0), new XYZ(10, 0, 0) });
        Assert.Equal(2, BlockFingerprint.Extract(new List<Entity> { With(spline) })!.Geom.Lines.Count);
    }

    /// <summary>DXF LWPOLYLINE 42/70：闭合多段线末顶点 bulge 管“末→首”段——
    /// 闭合段必须按弧采样（与等效 Arc 解析参数逐点对照，容差 1e-6 量级）。</summary>
    [Fact]
    public void Extract_LwPolylineClosed_LastVertexBulge_ClosingSegmentIsArc()
    {
        var raw = BlockFingerprint.CollectGeometry(new List<Entity> { ClosedSquareWithClosingArc() }, out _)!;
        AssertClosingEdgeIsArc(raw.Lines, straightCount: 3);
        // 闭合段为弧 → 与 4 条直段的方形哈希不同（钉住“末顶点 bulge 未被置 0”）
        Assert.NotEqual(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { ClosedSquareWithClosingArc() })!.Hash);
    }

    /// <summary>DXF HATCH 边界 Polyline 与 LWPOLYLINE 同口径（42/70 组码）：
    /// 闭合边使用末顶点 bulge 按弧采样，采样点落在等效圆弧上（容差 1e-6 量级）。</summary>
    [Fact]
    public void Extract_HatchClosedPolyline_ClosingEdgeUsesLastVertexBulge()
    {
        var poly = new Hatch.BoundaryPath.Polyline(ClosedSquareWithClosingArc()); // IsClosed/bulge 随源 LwPolyline
        var hatch = new Hatch();
        hatch.Paths.Add(new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[] { poly }));
        var raw = BlockFingerprint.CollectGeometry(new List<Entity> { hatch }, out _)!;
        AssertClosingEdgeIsArc(raw.Lines, straightCount: 3);
    }

    /// <summary>闭合方形 + 末顶点 bulge=0.5：(0,0)→(10,0)→(10,10)→(0,10)→(0,0)。</summary>
    private static LwPolyline ClosedSquareWithClosingArc() => new(new[]
    {
        new LwPolyline.Vertex { Location = new XY(0, 0) },
        new LwPolyline.Vertex { Location = new XY(10, 0) },
        new LwPolyline.Vertex { Location = new XY(10, 10) },
        new LwPolyline.Vertex { Location = new XY(0, 10), Bulge = 0.5 },
    }) { IsClosed = true };

    /// <summary>断言闭合段 8 段采样与等效圆弧（θ=4·atan(b)，R=弦/(2sin(θ/2))，圆心 (r·cos(θ/2),5)）
    /// 的解析采样逐点一致；同时所有采样点到圆心距离与 R 的偏差 &lt; 1e-6。</summary>
    private static void AssertClosingEdgeIsArc(
        IReadOnlyList<(double X1, double Y1, double X2, double Y2)> lines, int straightCount)
    {
        Assert.Equal(straightCount + BlockFingerprint.BulgeSegments, lines.Count);
        const double bulge = 0.5, chord = 10;
        double theta = 4 * Math.Atan(bulge);
        double r = chord / (2 * Math.Sin(theta / 2));
        // 弦 (0,10)→(0,0) 的外法线 (1,0)，圆心 = 中点 + 法线·r·cos(θ/2)
        double cy = 5, cx = r * Math.Cos(theta / 2);
        double a0 = Math.Atan2(10 - cy, 0 - cx);
        var closing = lines.Skip(straightCount).ToList();
        var actual = closing.Select(s => (s.X1, s.Y1)).ToList();
        actual.Add((closing[^1].X2, closing[^1].Y2));
        Assert.Equal(BlockFingerprint.BulgeSegments + 1, actual.Count);
        for (int i = 0; i <= BlockFingerprint.BulgeSegments; i++)
        {
            double a = a0 + theta * i / BlockFingerprint.BulgeSegments;
            Assert.Equal(cx + r * Math.Cos(a), actual[i].X1, 6);
            Assert.Equal(cy + r * Math.Sin(a), actual[i].Y1, 6);
            double dev = Math.Abs(Math.Sqrt((actual[i].X1 - cx) * (actual[i].X1 - cx)
                + (actual[i].Y1 - cy) * (actual[i].Y1 - cy)) - r);
            Assert.True(dev < 1e-6, $"采样点偏离等效圆弧 {dev:G3}");
        }
    }

    /// <summary>审查⑥：bulge 圆弧采样与解析圆弧数值对照——圆心/半径/端点/中点均在容差内。</summary>
    [Fact]
    public void Extract_BulgeSampling_MatchesAnalyticArc()
    {
        const double bulge = 0.41421356237309503; // tan(π/8) → 90°
        var poly = new LwPolyline(new[]
        {
            new LwPolyline.Vertex { Location = new XY(0, 0), Bulge = bulge },
            new LwPolyline.Vertex { Location = new XY(10, 0) },
        });
        var raw = BlockFingerprint.CollectGeometry(new List<Entity> { poly }, out _)!;
        Assert.Equal(8, raw.Lines.Count);
        // 弦 (0,0)-(10,0)，θ=90°：R=10/(2 sin45)=7.0711，圆心 (5,5)
        double r = 10 / (2 * Math.Sin(Math.PI / 4));
        var pts = raw.Lines.SelectMany(l => new[] { (l.X1, l.Y1), (l.X2, l.Y2) }).ToList();
        Assert.All(pts, p => Assert.Equal(r, Math.Sqrt((p.Item1 - 5) * (p.Item1 - 5) + (p.Item2 - 5) * (p.Item2 - 5)), 9));
        Assert.Contains(pts, p => Math.Abs(p.Item1) < 1e-9 && Math.Abs(p.Item2) < 1e-9);
        Assert.Contains(pts, p => Math.Abs(p.Item1 - 10) < 1e-9 && Math.Abs(p.Item2) < 1e-9);
        // 中点（参数 θ/2）在 (5, 5-R)
        Assert.Contains(pts, p => Math.Abs(p.Item1 - 5) < 1e-9 && Math.Abs(p.Item2 - (5 - r)) < 1e-9);
    }

    /// <summary>审查⑥：两层嵌套等价——B 内插入 C（平移+旋转+均匀缩放），顶层再插入 B。</summary>
    [Fact]
    public void Extract_TwoLevelNested_EqualsExplicitGeometry()
    {
        var c = new BlockRecord("c2");
        c.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        c.Entities.Add(new Circle { Center = new XYZ(5, 3, 0), Radius = 2 });
        var b = new BlockRecord("b2");
        b.Entities.Add(new Insert(c) { InsertPoint = new XYZ(5, 0, 0), Rotation = Math.PI / 2, XScale = 2, YScale = 2 });
        var top = new Insert(b) { InsertPoint = new XYZ(100, 100, 0) };

        // C 在 B 内：线 (0,0)-(10,0) → 旋转90°*2 + (5,0) = (5,0)-(5,20)；
        // 圆 (5,3) → (-1,10) r=4；顶层再平移 (100,100)。
        var expected = new List<Entity>
        {
            new Line { StartPoint = new XYZ(105, 100, 0), EndPoint = new XYZ(105, 120, 0) },
            new Circle { Center = new XYZ(99, 110, 0), Radius = 4 },
        };
        Assert.Equal(BlockFingerprint.Extract(expected)!.Hash,
            BlockFingerprint.Extract(new List<Entity> { top })!.Hash);
    }

    /// <summary>审查③：节点预算 fail-closed——5 级 10 叉 Insert 链（约 111k 节点/100k 段）
    /// 在节点预算 50k 时返回 null；段数上限放宽（证明是节点预算而非段数触发）。</summary>
    [Fact]
    public void Extract_NodeBudgetExceeded_FailClosedNull()
    {
        var level = new BlockRecord("lvl0");
        level.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        for (int d = 1; d <= 5; d++)
        {
            var next = new BlockRecord($"lvl{d}");
            for (int i = 0; i < 10; i++)
                next.Entities.Add(new Insert(level) { InsertPoint = new XYZ(i * 10, 0, 0) });
            level = next;
        }
        const int hugeSegments = 10_000_000;
        Assert.Null(BlockFingerprint.Extract(level.Entities, out _, hugeSegments, maxNodes: 50_000, memo: null));
        Assert.NotNull(BlockFingerprint.Extract(level.Entities, out _, hugeSegments, maxNodes: 500_000, memo: null));
    }

    /// <summary>审查③：阵列副本也计入节点预算（零几何块 2000×1000 阵列 → fail-closed null）。</summary>
    [Fact]
    public void Extract_HugeEmptyArray_ExceedsNodeBudget_Null()
    {
        var empty = new BlockRecord("emptyArr");
        var arr = new Insert(empty) { ColumnCount = 2000, RowCount = 1000 };
        Assert.Null(BlockFingerprint.Extract(new List<Entity> { arr }, out _, BlockFingerprint.MaxSegments));
    }

    /// <summary>审查③：记忆化叶块重放——相似与非相似父变换下均与无缓存提取哈希一致；
    /// 缓存命中后二次提取仍一致。</summary>
    [Fact]
    public void Extract_MemoizedLeaf_EqualsDirect_BothTransformKinds()
    {
        var leaf = new BlockRecord("memoLeaf");
        leaf.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        leaf.Entities.Add(new Circle { Center = new XYZ(5, 3, 0), Radius = 2 });
        var pa = new BlockRecord("memoPa");
        pa.Entities.Add(new Insert(leaf) { XScale = 2, YScale = 2, Rotation = 0.3, InsertPoint = new XYZ(5, 5, 0) });
        var pb = new BlockRecord("memoPb");
        pb.Entities.Add(new Insert(leaf) { XScale = 2, YScale = 1, Rotation = 0.7, InsertPoint = new XYZ(-5, 2, 0) });
        var ents = new List<Entity> { new Insert(pa), new Insert(pb) };

        var direct = BlockFingerprint.Extract(ents)!;
        var memo = new Dictionary<BlockRecord, BlockFingerprint.RawGeometry?>();
        var cached = BlockFingerprint.Extract(ents, out _, memo)!;
        Assert.Equal(direct.Hash, cached.Hash);
        Assert.True(memo.ContainsKey(leaf));
        Assert.Equal(direct.Hash, BlockFingerprint.Extract(ents, out _, memo)!.Hash);
    }

    /// <summary>审查③：记忆化带来的预算缓解——同一叶块(500 线)经 10 个父插入展开，
    /// 无缓存需 ~5k 节点（预算 3k → null），有缓存 ~520 节点（成功），且段数一致。</summary>
    [Fact]
    public void Extract_Memoization_RelievesNodeBudget()
    {
        var leaf = new BlockRecord("memoLeaf2");
        for (int i = 0; i < 500; i++)
            leaf.Entities.Add(new Line { StartPoint = new XYZ(i, 0, 0), EndPoint = new XYZ(i, 1, 0) });
        var parent = new BlockRecord("memoParent");
        parent.Entities.Add(new Insert(leaf));
        var root = new BlockRecord("memoRoot");
        for (int i = 0; i < 10; i++)
            root.Entities.Add(new Insert(parent) { InsertPoint = new XYZ(i * 2, 0, 0) });

        Assert.Null(BlockFingerprint.Extract(root.Entities, out _, BlockFingerprint.MaxSegments, 3_000, memo: null));
        var memo = new Dictionary<BlockRecord, BlockFingerprint.RawGeometry?>();
        var fp = BlockFingerprint.Extract(root.Entities, out _, BlockFingerprint.MaxSegments, 3_000, memo);
        Assert.NotNull(fp);
        Assert.Equal(5000, fp!.Geom.Lines.Count);
    }

    // -----------------------------------------------------------------------------------------
    // 修复轮 3：记忆化披露 / Hatch 复合边界回退 / Insert 深度 fail-closed
    // -----------------------------------------------------------------------------------------

    /// <summary>审查①（Important）：记忆化叶块内含 NaN 线段时，重放必须把叶块内剔除数并入
    /// 调用方 Collector——DroppedNonFinite 与直接展开逐实例一致，哈希不变。</summary>
    [Fact]
    public void Extract_InsertMemoizedLeafWithNaN_PreservesDropped()
    {
        var leaf = new BlockRecord("nanLeaf");
        leaf.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        leaf.Entities.Add(new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(10, 10, 0) });
        // 两个外层 Insert 实例：直接展开逐实例各剔除 1（共 2），记忆化重放必须同样并入。
        var ents = new List<Entity>
        {
            new Insert(leaf) { InsertPoint = new XYZ(3, 4, 0) },
            new Insert(leaf) { InsertPoint = new XYZ(50, 60, 0), Rotation = 0.25 },
        };

        var direct = BlockFingerprint.Extract(ents, out int directDropped)!;
        var memo = new Dictionary<BlockRecord, BlockFingerprint.RawGeometry?>();
        var cached = BlockFingerprint.Extract(ents, out int cachedDropped, memo)!;
        Assert.Equal(2, directDropped);
        Assert.Equal(directDropped, cachedDropped);
        Assert.Equal(direct.DroppedNonFinite, cached.DroppedNonFinite);
        Assert.Equal(direct.Hash, cached.Hash);
        Assert.True(memo.ContainsKey(leaf));
    }

    /// <summary>审查②（Important）：Hatch BoundaryPath 无 Edges 但有 Entities（复合边界）时，
    /// 回退转换这些实体参与哈希——4 条 Line 边界 ≡ 4 条 Line 实体。</summary>
    [Fact]
    public void Extract_HatchCompositeBoundaryEntities_FallsBack()
    {
        // 无 Edges 但有 Entities 的复合边界：ACadSharp 的 BoundaryPath(IEnumerable<Entity>)
        // 会把实体同步转成 Edges 并拒绝 Text，故此处按 DXF 读入形态直接填 Entities。
        var path = new Hatch.BoundaryPath();
        path.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        path.Entities.Add(new Line { StartPoint = new XYZ(10, 0, 0), EndPoint = new XYZ(10, 10, 0) });
        path.Entities.Add(new Line { StartPoint = new XYZ(10, 10, 0), EndPoint = new XYZ(0, 10, 0) });
        path.Entities.Add(new Line { StartPoint = new XYZ(0, 10, 0), EndPoint = new XYZ(0, 0, 0) });
        path.Entities.Add(new TextEntity { InsertPoint = new XYZ(2, 2, 0), Height = 1, Value = "注记" });
        var hatch = new Hatch();
        hatch.Paths.Add(path);
        Assert.Empty(hatch.Paths[0].Edges); // 确为 Entities 回退分支
        var fp = BlockFingerprint.Extract(new List<Entity> { hatch })!;
        Assert.Equal(0, fp.DroppedNonFinite);
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash, fp.Hash);
    }

    /// <summary>审查②（Important）：复合边界含无法换算的几何类实体（Face3D）时，
    /// 整条 Hatch 原子剔除计 1（合法 Line 不得静默入哈希），哈希与无 Hatch 基线一致。
    /// 注：Polyline2D/3D 自复审轮 4 起已支持，不再属于“无法换算”类。</summary>
    [Fact]
    public void Extract_HatchUnknownCompositeGeometry_InvalidatesWholeHatch()
    {
        var path = new Hatch.BoundaryPath();
        path.Entities.Add(new Line { StartPoint = new XYZ(100, 100, 0), EndPoint = new XYZ(200, 100, 0) });
        path.Entities.Add(new Face3D()); // 无法换算的几何类（非支持清单）
        var hatch = new Hatch();
        hatch.Paths.Add(path);
        var ents = SquareLines();
        ents.Add(hatch);
        var fp = BlockFingerprint.Extract(ents)!;
        Assert.Equal(1, fp.DroppedNonFinite);
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash, fp.Hash);
    }

    // -----------------------------------------------------------------------------------------
    // 修复轮 4：Hatch 复合边界实体原子性 / Polyline2D·3D 回退 / 失败原因区分
    // -----------------------------------------------------------------------------------------

    /// <summary>
    /// 复审轮 4①（Important）：复合边界的**实体自身坐标**非有限时，白名单分支只 Dropped++，
    /// 旧实现仍 MergeFrom 已收集段 → 部分几何入哈希。修复后每 path 独立临时 Collector：
    /// 任一实体整条剔除 → 整条 Hatch 作废且只计 1，哈希与无 Hatch 基线一致。
    /// </summary>
    [Fact]
    public void Extract_HatchCompositeEntityWithNaN_InvalidatesWholeHatch()
    {
        var path = new Hatch.BoundaryPath();
        path.Entities.Add(new Line { StartPoint = new XYZ(100, 100, 0), EndPoint = new XYZ(200, 100, 0) }); // 合法
        path.Entities.Add(new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(10, 10, 0) }); // NaN
        var hatch = new Hatch();
        hatch.Paths.Add(path);

        // 与基线同提：合法 Line 段不得进入哈希，只计 1 次剔除
        var ents = SquareLines();
        ents.Add(hatch);
        var fp = BlockFingerprint.Extract(ents)!;
        Assert.Equal(1, fp.DroppedNonFinite);
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash, fp.Hash);

        // Hatch 单独存在：全部几何作废 → fp null，剔除仍计 1（不因部分合法段产生指纹）
        Assert.Null(BlockFingerprint.Extract(new List<Entity> { hatch }, out int dropped));
        Assert.Equal(1, dropped);
    }

    /// <summary>
    /// 复审轮 4②（Important）：DXF 源边界可含 Polyline2D/Polyline3D（XML 支持集
    /// Arc/Circle/Ellipse/Line/Polyline2D/Polyline3D/Spline），旧回退白名单缺它们。
    /// 修复后按 Vertices（Vertex.Location）折算，闭合补段 → 方形闭合多段线 ≡ 4 条 Line。
    /// </summary>
    [Fact]
    public void Extract_HatchCompositePolyline2DEntities_FallsBack()
    {
        static Hatch With(Entity boundary)
        {
            var path = new Hatch.BoundaryPath();
            path.Entities.Add(boundary);
            path.Entities.Add(new TextEntity { InsertPoint = new XYZ(2, 2, 0), Height = 1, Value = "注记" });
            var hatch = new Hatch();
            hatch.Paths.Add(path);
            return hatch;
        }

        var p2 = new Polyline2D { IsClosed = true };
        p2.Vertices.Add(new Vertex2D { Location = new XYZ(0, 0, 0) });
        p2.Vertices.Add(new Vertex2D { Location = new XYZ(10, 0, 0) });
        p2.Vertices.Add(new Vertex2D { Location = new XYZ(10, 10, 0) });
        p2.Vertices.Add(new Vertex2D { Location = new XYZ(0, 10, 0) });
        var fp2 = BlockFingerprint.Extract(new List<Entity> { With(p2) })!;
        Assert.Equal(0, fp2.DroppedNonFinite);
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash, fp2.Hash);

        var p3 = new Polyline3D { IsClosed = true };
        p3.Vertices.Add(new Vertex3D { Location = new XYZ(0, 0, 0) });
        p3.Vertices.Add(new Vertex3D { Location = new XYZ(10, 0, 0) });
        p3.Vertices.Add(new Vertex3D { Location = new XYZ(10, 10, 0) });
        p3.Vertices.Add(new Vertex3D { Location = new XYZ(0, 10, 0) });
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { With(p3) })!.Hash);

        // 非有限顶点：整条 Hatch 作废计 1（不得部分入哈希）
        p2.Vertices[2].Location = new XYZ(double.NaN, 10, 0);
        Assert.Null(BlockFingerprint.Extract(new List<Entity> { With(p2) }, out int dropped));
        Assert.Equal(1, dropped);
    }

    /// <summary>
    /// 复审轮 4③（Minor）：失败原因可区分——深链=DepthExceeded、节点预算=BudgetExceeded、
    /// 仅文本=NoGeometry、全 NaN=NonFiniteOnly；成功路径 None。
    /// </summary>
    [Fact]
    public void TryExtract_FailureReasons_Distinguished()
    {
        // 仅文本 → NoGeometry
        Assert.Null(BlockFingerprint.TryExtract(
            new List<Entity> { new TextEntity { Height = 1 } }, out _, out var noGeom));
        Assert.Equal(BlockFingerprintFailure.NoGeometry, noGeom);

        // 仅 NaN 线 → NonFiniteOnly（剔除计数 1 不丢）
        Assert.Null(BlockFingerprint.TryExtract(new List<Entity>
        {
            new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(1, 1, 0) },
        }, out int nanDropped, out var nonFinite));
        Assert.Equal(1, nanDropped);
        Assert.Equal(BlockFingerprintFailure.NonFiniteOnly, nonFinite);

        // 9 层 Insert 链 → DepthExceeded
        var level = new BlockRecord("failDepth0");
        level.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        for (int d = 1; d <= 9; d++)
        {
            var next = new BlockRecord($"failDepth{d}");
            next.Entities.Add(new Line { StartPoint = new XYZ(d * 10, 0, 0), EndPoint = new XYZ(d * 10, 10, 0) });
            next.Entities.Add(new Insert(level) { InsertPoint = new XYZ(0, 0, 0) });
            level = next;
        }
        Assert.Null(BlockFingerprint.TryExtract(level.Entities.ToList(), out _, out var depth));
        Assert.Equal(BlockFingerprintFailure.DepthExceeded, depth);

        // 节点预算 → BudgetExceeded
        var budget = new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) },
            new Line { StartPoint = new XYZ(0, 1, 0), EndPoint = new XYZ(1, 1, 0) },
            new Line { StartPoint = new XYZ(0, 2, 0), EndPoint = new XYZ(1, 2, 0) },
        };
        Assert.Null(BlockFingerprint.TryExtract(budget, out _, out var seg, maxSegments: 2, maxNodes: 100));
        Assert.Equal(BlockFingerprintFailure.BudgetExceeded, seg);

        // 成功路径 → None
        Assert.NotNull(BlockFingerprint.TryExtract(Symbol(), out _, out var ok));
        Assert.Equal(BlockFingerprintFailure.None, ok);
    }

    /// <summary>审查③（Important）：Insert 递归深度超过 MaxInsertDepth=8 → 整个 Extract
    /// fail-closed 返回 null（不得静默截断产生“假精确”同哈希）；8 层边界仍可提取。</summary>
    [Fact]
    public void Extract_InsertDepthLimit_FailsClosed()
    {
        static List<Entity> Chain(int insCount)
        {
            // 每层都带独立几何：静默截断会产生“部分几何指纹”（非 null），
            // 从而保证 Assert.Null 只可能来自深度 fail-closed。
            var level = new BlockRecord("depth0");
            level.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            for (int d = 1; d <= insCount; d++)
            {
                var next = new BlockRecord($"depth{d}");
                next.Entities.Add(new Line
                {
                    StartPoint = new XYZ(d * 10, 0, 0),
                    EndPoint = new XYZ(d * 10, 10, 0),
                });
                next.Entities.Add(new Insert(level) { InsertPoint = new XYZ(0, 0, 0) });
                level = next;
            }
            return level.Entities.ToList();
        }

        Assert.Null(BlockFingerprint.Extract(Chain(9))); // 9 层：第 9 个 Insert 落在 depth=8 → null
        var eight = BlockFingerprint.Extract(Chain(8)); // 8 层：边界内，正常指纹
        Assert.NotNull(eight);
        Assert.Equal(9, eight!.Geom.Lines.Count);
    }

    /// <summary>审查③：A↔B 互环必须由祖先集合终止（不得依赖深度上限兜底）。</summary>
    [Fact]
    public void Extract_MutualInsertCycle_Terminates()
    {
        var a = new BlockRecord("cycA");
        var b = new BlockRecord("cycB");
        a.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        a.Entities.Add(new Insert(b) { InsertPoint = new XYZ(0, 0, 0) });
        b.Entities.Add(new Line { StartPoint = new XYZ(0, 5, 0), EndPoint = new XYZ(10, 5, 0) });
        b.Entities.Add(new Insert(a) { InsertPoint = new XYZ(0, 0, 0) });

        var fp = BlockFingerprint.Extract(new List<Entity> { new Insert(a) });
        Assert.NotNull(fp);
        Assert.Equal(2, fp!.Geom.Lines.Count); // A 线 + B 线；回到 A 时祖先集合截断
        Assert.Equal(fp.Hash, BlockFingerprint.Extract(new List<Entity> { new Insert(a) })!.Hash);
    }

    // -----------------------------------------------------------------------------------------
    // 块级 Polyline2D/Polyline3D（FP-EXT 加性；与 Hatch 复合边界回退同一换算口径）
    // 矩阵实测缺口：1#/10-11# 的 $TelecSys$00000011 块仅含 1 条 Polyline2D，
    // 旧实现块级 AddEntity/CollectGeometry 不识该类型 → fp=null（"无指纹几何"）。
    // -----------------------------------------------------------------------------------------

    private static Polyline2D SquarePolyline2D(bool closed, double bulgeLast = 0)
    {
        var p = new Polyline2D { IsClosed = closed };
        p.Vertices.Add(new Vertex2D { Location = new XYZ(0, 0, 0) });
        p.Vertices.Add(new Vertex2D { Location = new XYZ(10, 0, 0) });
        p.Vertices.Add(new Vertex2D { Location = new XYZ(10, 10, 0) });
        p.Vertices.Add(new Vertex2D { Location = new XYZ(0, 10, 0), Bulge = bulgeLast });
        return p;
    }

    /// <summary>块级 Polyline2D 闭合方形 ≡ 4 条 Line；CollectGeometry（符号导出用）同口径给 4 段原始线。</summary>
    [Fact]
    public void Extract_Polyline2DSquareClosed_EqualsFourLines()
    {
        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { SquarePolyline2D(closed: true) })!.Hash);

        var raw = BlockFingerprint.CollectGeometry(new List<Entity> { SquarePolyline2D(closed: true) }, out int dropped)!;
        Assert.Equal(4, raw.Lines.Count);
        Assert.Empty(raw.Circles);
        Assert.Empty(raw.Arcs);
        Assert.Equal(0, dropped);
    }

    /// <summary>IsClosed 补“末→首”段：同一顶点列开态 3 段、闭态 4 段。</summary>
    [Fact]
    public void Extract_Polyline2DOpenVersusClosed_ClosingSegmentDiffers()
    {
        var open = new Polyline2D { IsClosed = false };
        open.Vertices.Add(new Vertex2D { Location = new XYZ(0, 0, 0) });
        open.Vertices.Add(new Vertex2D { Location = new XYZ(10, 0, 0) });
        open.Vertices.Add(new Vertex2D { Location = new XYZ(10, 10, 0) });
        var openRaw = BlockFingerprint.CollectGeometry(new List<Entity> { open }, out _)!;
        Assert.Equal(2, openRaw.Lines.Count);
        Assert.DoesNotContain(openRaw.Lines, l => Near(l.X2, l.Y2, 0, 0) && Near(l.X1, l.Y1, 10, 10));

        open.IsClosed = true;
        var closedRaw = BlockFingerprint.CollectGeometry(new List<Entity> { open }, out _)!;
        Assert.Equal(3, closedRaw.Lines.Count);
        Assert.Contains(closedRaw.Lines, l => Near(l.X1, l.Y1, 10, 10) && Near(l.X2, l.Y2, 0, 0));

        static bool Near(double x, double y, double ex, double ey)
            => Math.Abs(x - ex) < 1e-9 && Math.Abs(y - ey) < 1e-9;
    }

    /// <summary>闭合段 bulge 按弧采样（42 组码语义）：闭合边 8 段落在等效圆弧上，哈希异于直边方形。</summary>
    [Fact]
    public void Extract_Polyline2DClosed_LastVertexBulge_ClosingSegmentIsArc()
    {
        var p = SquarePolyline2D(closed: true, bulgeLast: 0.5);
        var raw = BlockFingerprint.CollectGeometry(new List<Entity> { p }, out _)!;
        AssertClosingEdgeIsArc(raw.Lines, straightCount: 3);
        Assert.NotEqual(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { p })!.Hash);
    }

    /// <summary>Polyline3D 投影到 XY：Z 分量不入 2D 口径 → 同 XY 不同 Z 块同哈希。</summary>
    [Fact]
    public void Extract_Polyline3DSquareClosed_ProjectedToXY_EqualsFourLines()
    {
        static Polyline3D Square(double z)
        {
            var p = new Polyline3D { IsClosed = true };
            p.Vertices.Add(new Vertex3D { Location = new XYZ(0, 0, z) });
            p.Vertices.Add(new Vertex3D { Location = new XYZ(10, 0, z + 1) });
            p.Vertices.Add(new Vertex3D { Location = new XYZ(10, 10, z) });
            p.Vertices.Add(new Vertex3D { Location = new XYZ(0, 10, z + 2) });
            return p;
        }

        Assert.Equal(BlockFingerprint.Extract(SquareLines())!.Hash,
            BlockFingerprint.Extract(new List<Entity> { Square(0) })!.Hash);
        Assert.Equal(BlockFingerprint.Extract(new List<Entity> { Square(0) })!.Hash,
            BlockFingerprint.Extract(new List<Entity> { Square(7) })!.Hash);
        Assert.Equal(4, BlockFingerprint.CollectGeometry(new List<Entity> { Square(0) }, out _)!.Lines.Count);
    }

    /// <summary>非有限顶点（Polyline2D/3D）→ 整条实体剔除计 1（与 LwPolyline 口径一致）。</summary>
    [Fact]
    public void Extract_NonFinitePolyline2D_EntityDroppedCounted()
    {
        var p2 = SquarePolyline2D(closed: true);
        p2.Vertices[2].Location = new XYZ(double.NaN, 10, 0);
        Assert.Null(BlockFingerprint.Extract(new List<Entity> { p2 }, out int dropped2));
        Assert.Equal(1, dropped2);

        var p3 = new Polyline3D { IsClosed = true };
        p3.Vertices.Add(new Vertex3D { Location = new XYZ(0, 0, 0) });
        p3.Vertices.Add(new Vertex3D { Location = new XYZ(double.PositiveInfinity, 0, 0) });
        Assert.Null(BlockFingerprint.Extract(new List<Entity> { p3 }, out int dropped3));
        Assert.Equal(1, dropped3);
    }

    /// <summary>
    /// 无 Polyline2D/3D 的旧块哈希逐位不变（加性扩展的安全边界）：L/C/A 常量与
    /// LwPolyline/Hatch/Spline/Ellipse/Solid/嵌套 Insert 复合块常量均在加入块级
    /// Polyline2D/3D 分支**之前**产出，扩展后必须逐字相等。
    /// </summary>
    [Fact]
    public void Extract_LegacyCompositeHashesUnchanged_ByPolylineSupport()
    {
        Assert.Equal("2939D1FC1AC6B8973D01FA8DD286F4C79601BC565847254ACB9DD63F02F3F378",
            BlockFingerprint.Extract(Symbol())!.Hash);
        Assert.Equal("9D54B97B44DB817D7BCA49D426039B20044891586126044832F5B3AE3456EA97",
            BlockFingerprint.Extract(SquareLines())!.Hash); // 同时是 Polyline2D/3D 方形的期望哈希
        Assert.Equal("7B7503DF0B91D36299274486FA112444553E2DD7763DB476D6A738A332F1C97E",
            BlockFingerprint.Extract(LegacyCompositeBlock())!.Hash);
    }

    /// <summary>旧复合块（不含 Polyline2D/3D）：LwPolyline(bulge/闭合) + Hatch(线+弧边界)
    /// + Spline + Ellipse + Solid + 嵌套 Insert(均匀缩放+旋转 → 保留 C)。</summary>
    private static List<Entity> LegacyCompositeBlock()
    {
        var ents = new List<Entity>
        {
            new LwPolyline(new[]
            {
                new LwPolyline.Vertex { Location = new XY(0, 0), Bulge = Math.Tan(Math.PI / 16) },
                new LwPolyline.Vertex { Location = new XY(10, 0) },
                new LwPolyline.Vertex { Location = new XY(10, 10) },
                new LwPolyline.Vertex { Location = new XY(0, 10) },
            }) { IsClosed = true },
        };

        var hatch = new Hatch();
        hatch.Paths.Add(new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[]
        {
            new Hatch.BoundaryPath.Line { Start = new XY(2, 2), End = new XY(8, 2) },
            new Hatch.BoundaryPath.Arc
            {
                Center = new XY(5, 2), Radius = 3, StartAngle = 0, EndAngle = Math.PI, CounterClockWise = true,
            },
        }));
        ents.Add(hatch);

        var spline = new Spline();
        spline.ControlPoints.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(3, 7, 0), new XYZ(9, 4, 0) });
        ents.Add(spline);

        ents.Add(new Ellipse { Center = new XYZ(4, 4, 0), MajorAxisEndPoint = new XYZ(2, 0, 0), RadiusRatio = 0.5 });
        ents.Add(new Solid
        {
            FirstCorner = new XYZ(0, 0, 0),
            SecondCorner = new XYZ(2, 0, 0),
            ThirdCorner = new XYZ(1, 2, 0),
            FourthCorner = new XYZ(4, 3, 0),
        });

        var inner = new BlockRecord("legacyInner");
        inner.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        inner.Entities.Add(new Circle { Center = new XYZ(0, 1, 0), Radius = 0.5 });
        ents.Add(new Insert(inner)
        {
            InsertPoint = new XYZ(5, 5, 0), Rotation = Math.PI / 6, XScale = 2, YScale = 2,
        });
        return ents;
    }

    [Fact]
    public void Extract_ZeroLengthLine_IsDroppedAndDoesNotChangeHash()
    {
        var withZero = new Entity[]
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
            new Line { StartPoint = new XYZ(3, 3, 0), EndPoint = new XYZ(3, 3, 0) },
        };
        var withoutZero = new Entity[]
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        };

        var fpWith = BlockFingerprint.Extract(withZero, out int dropped);
        var fpWithout = BlockFingerprint.Extract(withoutZero, out int droppedClean);

        Assert.NotNull(fpWith);
        Assert.NotNull(fpWithout);
        Assert.Equal(fpWithout!.Hash, fpWith!.Hash);
        Assert.Equal(1, dropped);
        Assert.Equal(0, droppedClean);
    }


    [Fact]
    public void CollectGeometry_ZeroLengthSegment_IsDroppedAndCountsMatch()
    {
        var raw = BlockFingerprint.CollectGeometry(new Entity[]
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
            new Line { StartPoint = new XYZ(5, 5, 0), EndPoint = new XYZ(5, 5, 0) },
        }, out int dropped);

        Assert.NotNull(raw);
        Assert.Single(raw!.Lines);
        Assert.Equal(raw.Dropped, dropped);
        Assert.True(dropped >= 1);
    }
}
