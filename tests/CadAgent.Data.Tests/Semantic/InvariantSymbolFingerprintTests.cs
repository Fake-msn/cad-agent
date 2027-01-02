using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// G6-3（子集）：旋转/镜像/缩放不变符号指纹。
/// 判别力用例：同一符号的旋转实例、镜像实例、缩放实例必须落在同一模板（不变距离≈0）；
/// 不同符号必须可区分（不变距离 > NearThreshold 或不兼容）。
/// </summary>
public class InvariantSymbolFingerprintTests
{
    /// <summary>基准符号（非对称，含线/圆/弧三类图元）。</summary>
    private static List<Entity> BaseShape() => new()
    {
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
        new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 6, 0) },
        new Circle { Center = new XYZ(4, 3, 0), Radius = 1.5 },
        new Arc { Center = new XYZ(8, 8, 0), Radius = 2, StartAngle = 0, EndAngle = Math.PI / 2 },
    };

    /// <summary>整体相似变换（旋转 θ + 均匀缩放 s + 平移）：圆/弧保持原类型、角度随旋转平移。</summary>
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

    /// <summary>镜像（y → -y）：弧反向（起止角取负并交换），保持逆时针扫掠角大小。</summary>
    private static List<Entity> MirroredY()
    {
        return new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, -6, 0) },
            new Circle { Center = new XYZ(4, -3, 0), Radius = 1.5 },
            new Arc
            {
                Center = new XYZ(8, -8, 0), Radius = 2,
                StartAngle = -Math.PI / 2, EndAngle = 0,
            },
        };
    }

    private static InvariantFingerprint Fp(IEnumerable<Entity> ents)
        => InvariantSymbolFingerprint.FromEntities(ents)!;

    [Fact]
    public void Rotation_MatchesBase_InvariantDistanceZero()
    {
        var baseFp = Fp(BaseShape());
        var rot = Fp(Transformed(0.7, 1, 0, 0));
        Assert.True(InvariantSymbolFingerprint.Compatible(baseFp, rot));
        Assert.True(InvariantSymbolFingerprint.Distance(baseFp, rot) < 1e-9,
            $"旋转实例不变距离应≈0，实际 {InvariantSymbolFingerprint.Distance(baseFp, rot)}");
    }

    [Fact]
    public void Mirror_MatchesBase_InvariantDistanceZero()
    {
        var baseFp = Fp(BaseShape());
        var mir = Fp(MirroredY());
        Assert.True(InvariantSymbolFingerprint.Compatible(baseFp, mir));
        Assert.True(InvariantSymbolFingerprint.Distance(baseFp, mir) < 1e-9,
            $"镜像实例不变距离应≈0，实际 {InvariantSymbolFingerprint.Distance(baseFp, mir)}");
    }

    [Fact]
    public void UniformScale_MatchesBase_InvariantDistanceZero()
    {
        var baseFp = Fp(BaseShape());
        var scaled = Fp(Transformed(0, 2.5, 0, 0));
        Assert.True(InvariantSymbolFingerprint.Compatible(baseFp, scaled));
        Assert.True(InvariantSymbolFingerprint.Distance(baseFp, scaled) < 1e-9,
            $"缩放实例不变距离应≈0，实际 {InvariantSymbolFingerprint.Distance(baseFp, scaled)}");
    }

    [Fact]
    public void Translation_MatchesBase_InvariantDistanceZero()
    {
        var baseFp = Fp(BaseShape());
        var moved = Fp(Transformed(0, 1, 1234.5, -678.25));
        Assert.True(InvariantSymbolFingerprint.Distance(baseFp, moved) < 1e-9);
    }

    [Fact]
    public void CombinedRotateMirrorScaleTranslate_MatchesBase()
    {
        var baseFp = Fp(BaseShape());
        // 旋转 90°（精确）+ 缩放 3 + 平移：与镜像叠加（y 取负后再整体旋转 90°）
        var rot = Transformed(Math.PI / 2, 3, 40, -20);
        foreach (var e in rot)
        {
            switch (e)
            {
                case Line l:
                    l.StartPoint = new XYZ(l.StartPoint.X, -l.StartPoint.Y, 0);
                    l.EndPoint = new XYZ(l.EndPoint.X, -l.EndPoint.Y, 0);
                    break;
                case Arc a:
                    a.Center = new XYZ(a.Center.X, -a.Center.Y, 0);
                    (a.StartAngle, a.EndAngle) = (-a.EndAngle, -a.StartAngle);
                    break;
                case Circle c:
                    c.Center = new XYZ(c.Center.X, -c.Center.Y, 0);
                    break;
            }
        }
        Assert.True(InvariantSymbolFingerprint.Distance(baseFp, Fp(rot)) < 1e-9);
    }

    [Fact]
    public void DifferentShape_NotInvariantMatch()
    {
        var baseFp = Fp(BaseShape());
        // 同样 2 线 1 圆 1 弧（图元计数相容），但排布完全不同：第二条线接在另一端、圆/弧换位。
        var other = new List<Entity>
        {
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) },
            new Line { StartPoint = new XYZ(10, 0, 0), EndPoint = new XYZ(10, 6, 0) },
            new Circle { Center = new XYZ(0, 6, 0), Radius = 1.5 },
            new Arc { Center = new XYZ(2, 2, 0), Radius = 2, StartAngle = Math.PI, EndAngle = 3 * Math.PI / 2 },
        };
        var otherFp = Fp(other);
        Assert.True(InvariantSymbolFingerprint.Compatible(baseFp, otherFp)); // 计数相容 → 距离必须真有判别力
        Assert.True(InvariantSymbolFingerprint.Distance(baseFp, otherFp) > BlockFingerprint.NearThreshold,
            $"不同符号不得被判为近配，实际 d={InvariantSymbolFingerprint.Distance(baseFp, otherFp)}");
    }

    [Fact]
    public void PrimitiveCountMismatch_Incompatible_DistanceOne()
    {
        var baseFp = Fp(BaseShape());
        var extra = BaseShape();
        extra.Add(new Circle { Center = new XYZ(1, 1, 0), Radius = 0.5 });
        var extraFp = Fp(extra);
        Assert.False(InvariantSymbolFingerprint.Compatible(baseFp, extraFp));
        Assert.Equal(1.0, InvariantSymbolFingerprint.Distance(baseFp, extraFp));
    }

    [Fact]
    public void EntityOrderPermuted_SameHash()
    {
        var baseFp = Fp(BaseShape());
        var reversed = BaseShape();
        reversed.Reverse();
        Assert.Equal(baseFp.Hash, Fp(reversed).Hash);
    }

    [Fact]
    public void Identical_DistanceZero_AndHashStable()
    {
        var a = Fp(BaseShape());
        var b = Fp(BaseShape());
        Assert.Equal(a.Hash, b.Hash);
        Assert.Equal(0, InvariantSymbolFingerprint.Distance(a, b), 12);
    }

    [Fact]
    public void NoGeometry_Null()
    {
        Assert.Null(InvariantSymbolFingerprint.FromEntities(new List<Entity>
        {
            new TextEntity { InsertPoint = new XYZ(1, 1, 0), Height = 2, Value = "注记" },
        }));
        Assert.Null(InvariantSymbolFingerprint.FromEntities(Array.Empty<Entity>()));
    }

    [Fact]
    public void KeyPointBudgetExceeded_FailClosedNull()
    {
        // 单图元关键点数 = 线 2；MaxKeyPoints 超限必须 fail-closed（不得静默截断）
        var many = new List<Entity>();
        for (int i = 0; i < InvariantSymbolFingerprint.MaxKeyPoints; i++)
            many.Add(new Line { StartPoint = new XYZ(i, 0, 0), EndPoint = new XYZ(i, 1, 0) });
        Assert.Null(InvariantSymbolFingerprint.FromEntities(many));
    }

    // ---- I2 核实（钉住，防文案与实现漂移）：BlockFingerprint.CollectGeometry 对圆弧的真实处理 ----

    private static Arc SampleArc() => new()
    {
        Center = new XYZ(8, 8, 0), Radius = 2, StartAngle = 0, EndAngle = Math.PI / 2,
    };

    /// <summary>
    /// I2 核实结论（正面）：顶层弧实体在 <c>CollectGeometry</c> 里走 <c>Affine.Identity</c>，
    /// 而恒等变换是**相似变换**（det&gt;0、两列等长且正交）→ 走 <c>AddArc</c> **保留为弧**，
    /// 不采样成线段。镜像弧实体本身进入 <see cref="InvariantSymbolFingerprint"/> 的 Arc 分支。
    /// </summary>
    [Fact]
    public void MirroredArcEntity_TopLevel_KeptAsArc_NotSampledToLines()
    {
        var fp = InvariantSymbolFingerprint.FromEntities(new List<Entity>
        {
            new Arc { Center = new XYZ(8, -8, 0), Radius = 2, StartAngle = -Math.PI / 2, EndAngle = 0 },
        })!;
        Assert.Equal(1, fp.ArcCount);
        Assert.Equal(0, fp.LineCount);
        Assert.Contains(fp.Features, f => f.Kind == InvariantPrimitiveKind.Arc);
    }

    /// <summary>
    /// I2 核实结论（反面）：弧位于**非相似嵌套变换**（镜像 Insert，det&lt;0）之下时，
    /// <c>CollectGeometry</c> 走 <c>SampleLocalArc</c> 采样成 <see cref="BlockFingerprint.ArcSegments"/>
    /// 段线段；同一弧在均匀缩放 Insert（相似变换）之下仍保留为弧。
    /// </summary>
    [Fact]
    public void ArcUnderMirroredInsert_SampledToLines_UniformScaledInsert_KeepsArc()
    {
        var inner = new BlockRecord("含弧块");
        inner.Entities.Add(SampleArc());

        var mirrored = InvariantSymbolFingerprint.FromEntities(new List<Entity>
        {
            new Insert(inner) { InsertPoint = new XYZ(0, 0, 0), XScale = -1, YScale = 1 },
        })!;
        Assert.Equal(0, mirrored.ArcCount);
        Assert.Equal(BlockFingerprint.ArcSegments, mirrored.LineCount);

        var scaled = InvariantSymbolFingerprint.FromEntities(new List<Entity>
        {
            new Insert(inner) { InsertPoint = new XYZ(0, 0, 0), XScale = 2, YScale = 2 },
        })!;
        Assert.Equal(1, scaled.ArcCount);
        Assert.Equal(0, scaled.LineCount);
    }

    /// <summary>
    /// I2：「图元种类计数不同判不相容」的真实成因＝**非相似嵌套变换**（镜像/非均匀缩放 Insert）
    /// 下的圆/弧被 <see cref="BlockFingerprint"/> 采样成线段，另一侧仍保留圆/弧。
    /// </summary>
    [Fact]
    public void ArcVsSampledArc_NonSimilarNestedTransform_Incompatible()
    {
        var inner = new BlockRecord("含弧块");
        inner.Entities.Add(SampleArc());
        var top = InvariantSymbolFingerprint.FromEntities(new List<Entity> { SampleArc() })!;
        var nested = InvariantSymbolFingerprint.FromEntities(new List<Entity>
        {
            new Insert(inner) { InsertPoint = new XYZ(0, 0, 0), XScale = -1, YScale = 1 },
        })!;
        Assert.False(InvariantSymbolFingerprint.Compatible(top, nested));
        Assert.Equal(1.0, InvariantSymbolFingerprint.Distance(top, nested));
    }

    [Fact]
    public void ExistingBlockFingerprintUntouched_InvariantIsSeparateType()
    {
        // 既有精确指纹哈希口径不受影响：不变指纹是独立类型，不改 BlockFingerprint。
        var ents = BaseShape();
        Assert.Equal(
            BlockFingerprint.Extract(ents)!.Hash,
            BlockFingerprint.Extract(BaseShape())!.Hash);
        Assert.NotNull(InvariantSymbolFingerprint.FromEntities(ents));
    }
}
