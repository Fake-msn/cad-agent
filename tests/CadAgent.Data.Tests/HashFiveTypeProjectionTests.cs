using System.Reflection;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using CSMath;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>
/// 切片 #4 Task 1：ComputeHash 五类实体专属字段投影。
/// 判别力（spec 不变量 3）：逐字段变异矩阵——五类每个投影字段按投影槽位逐分量至少一次变异
/// → 哈希必变 → 还原 → 哈希必还原（参照 HashProjectionMutationTests「每字段独立变异+恢复」风格）；
/// 往返：Load→SaveWorking→Reload 哈希自等；
/// 不可投影（DXF 往返不保真）：Spline.Flags1 / RasterImage.ClipMode 变异 → 哈希不变；
/// Leader.AssociatedAnnotation 经非公开 setter 设置 → 哈希不变（读回 null，禁投，L6）；
/// RasterImage.ClipType 只读无法变异，如实登记不钉（负向测试内断言无 setter）。
/// 钉不住字段如实说明：Dimension.TextMiddlePoint.Z 未入哈希投影（签名腿覆盖并在那边单钉）；
/// 派生只读（Ellipse.IsFullEllipse/MajorAxis/MinorAxis/Rotation、Leader.HasHookline 等）无 setter，
/// 不入矩阵（签名腿同类字段同样只注释登记）。
/// 循环字段（Spline ControlPoints/FitPoints/Knots/Weights、Leader.Vertices、
/// RasterImage.ClipBoundaryVertices）夹具 ≥2 元素并各钉 [0]/[1] 两元素变异；Spline.FitPoints
/// 夹具非空——本轮起 FP 循环在哈希/签名两腿真实执行并被变异钉住（此前零数据覆盖）。
/// </summary>
public class HashFiveTypeProjectionTests
{
    public static TheoryData<string> HashProjectedSlots
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (string slot in FiveTypeSlotMatrix.HashSlots) data.Add(slot);
            return data;
        }
    }

    private static string HashNow(DrawingSession session)
    {
        session.InvalidateHash(); // 绕过引擎直改 Doc 的契约：算前显式失效
        return session.ComputeHash();
    }

    [Theory]
    [MemberData(nameof(HashProjectedSlots))]
    public void ComputeHash_FiveTypeSlotMutation_ChangesHash_AndRestore_RestoresHash(string slot)
    {
        string path = DxfFixture.WriteTempDxf(FiveTypeSlotMatrix.PopulateFiveTypes());
        var session = DrawingSession.Load(path);
        try
        {
            string baseline = HashNow(session);
            (Action mutate, Action restore) = FiveTypeSlotMatrix.MutationFor(session, slot);
            mutate();
            Assert.NotEqual(baseline, HashNow(session)); // 逐槽位变异必改哈希
            restore();
            Assert.Equal(baseline, HashNow(session)); // 还原必回基线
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
        string path = DxfFixture.WriteTempDxf(FiveTypeSlotMatrix.PopulateFiveTypes());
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
        string path = DxfFixture.WriteTempDxf(FiveTypeSlotMatrix.PopulateFiveTypes());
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

            // 负向钉补（L6）：Leader.AssociatedAnnotation 读回 null（往返不保真）→ 禁投。
            // ACadSharp 3.8.35 setter 非公开，经 GetSetMethod(nonPublic:true) 设置后哈希必须不变
            //（同法先例：NullBlockInsertPlaceholderTests.SetBlockInternal 的 set_Block）。
            var leader = Assert.Single(session.Doc.Entities.OfType<Leader>());
            MethodInfo? assocSetter = typeof(Leader).GetProperty(nameof(Leader.AssociatedAnnotation))!
                .GetSetMethod(nonPublic: true);
            Assert.NotNull(assocSetter);
            assocSetter!.Invoke(leader, new object?[] { new TextEntity { Value = "ANN" } });
            Assert.Equal(baseline, HashNow(session));

            // RasterImage.ClipType 只读（无 setter）无法变异 → 无法负向直钉，如实登记不钉原因；
            // 禁投声明见 DrawingSession.ProjectEntity 注释（ClipMode 已在上方直钉）。
            Assert.Null(typeof(CadWipeoutBase).GetProperty(nameof(CadWipeoutBase.ClipType))!.SetMethod);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }
}

/// <summary>
/// 五类投影槽位矩阵（哈希/签名两腿共用夹具与变异对）：槽位名单逐分量对齐
/// <see cref="DrawingSession.ComputeHash"/> 的 ProjectEntity 五类分支（哈希腿 65 槽位）；
/// 签名腿另有 Dimension.TextMiddlePoint.Z（签名 Point() 含 Z、哈希不含）。
/// 每槽位「独立变异+恢复」：变异值与还原值均取运行时原值（夹具值不进断言逻辑），
/// 循环字段各钉 [0]/[1] 两元素。派生只读字段（IsFullEllipse/HasHookline 等）无 setter，
/// 不列入矩阵（调用侧注释登记）。
/// </summary>
internal static class FiveTypeSlotMatrix
{
    /// <summary>哈希腿投影槽位（ProjectEntity 五类分支逐分量）。</summary>
    internal static readonly string[] HashSlots =
    {
        "Ellipse.Center.X", "Ellipse.Center.Y", "Ellipse.Center.Z",
        "Ellipse.MajorAxisEndPoint.X", "Ellipse.MajorAxisEndPoint.Y", "Ellipse.MajorAxisEndPoint.Z",
        "Ellipse.RadiusRatio", "Ellipse.StartParameter", "Ellipse.EndParameter",
        "Ellipse.Normal.X", "Ellipse.Normal.Y", "Ellipse.Normal.Z", "Ellipse.Thickness",
        "Spline.Degree", "Spline.Flags", "Spline.IsClosed", "Spline.IsPeriodic",
        "Spline.ControlPoints[0]", "Spline.ControlPoints[1]",
        "Spline.FitPoints[0]", "Spline.FitPoints[1]",
        "Spline.Knots[0]", "Spline.Knots[1]",
        "Spline.Weights[0]", "Spline.Weights[1]",
        "Dimension.DefinitionPoint.X", "Dimension.DefinitionPoint.Y", "Dimension.DefinitionPoint.Z",
        "Dimension.InsertionPoint.X", "Dimension.InsertionPoint.Y", "Dimension.InsertionPoint.Z",
        "Dimension.Text", "Dimension.TextMiddlePoint.X", "Dimension.TextMiddlePoint.Y",
        "Dimension.TextRotation", "Dimension.Style.Name", "Dimension.Flags", "Dimension.Version",
        "Leader.PathType", "Leader.CreationType", "Leader.ArrowHeadEnabled", "Leader.HookLineDirection",
        "Leader.TextHeight", "Leader.TextWidth", "Leader.Vertices[0]", "Leader.Vertices[1]",
        "RasterImage.InsertPoint.X", "RasterImage.InsertPoint.Y", "RasterImage.InsertPoint.Z",
        "RasterImage.UVector.X", "RasterImage.UVector.Y", "RasterImage.UVector.Z",
        "RasterImage.VVector.X", "RasterImage.VVector.Y", "RasterImage.VVector.Z",
        "RasterImage.Size.X", "RasterImage.Size.Y", "RasterImage.Flags", "RasterImage.ShowImage",
        "RasterImage.Brightness", "RasterImage.Contrast", "RasterImage.Fade", "RasterImage.Definition.FileName",
        "RasterImage.ClipBoundaryVertices[0]", "RasterImage.ClipBoundaryVertices[1]",
    };

    /// <summary>签名腿投影槽位 = 哈希腿 + Dimension.TextMiddlePoint.Z（签名含 Z、哈希不含）。</summary>
    internal static readonly string[] SignatureSlots = HashSlots
        .Concat(new[] { "Dimension.TextMiddlePoint.Z" }).ToArray();

    /// <summary>
    /// 五类合成夹具（两腿共用）：循环字段 ≥2 元素（Spline 4 控制点/2 拟合点/8 结点/4 权重、
    /// Leader 3 顶点、RasterImage 2 裁剪角点）。RasterImage.IsValid 要求 ①ClipBoundaryVertices ≥ 2
    /// ②DefinitionReactor 非空——后者 setter 为 internal，公开接线入口是 CadDocument.UpdateImageReactors()
    ///（实体入文档后调用）。ACadSharp 3.8.35 实测：DxfWriter 对 IsValid=false 的实体整条弃写
    ///（"Invalid entity ... RasterImage"），故夹具按实况补这两项（断言口径不动）。
    /// </summary>
    internal static CadDocument PopulateFiveTypes()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Ellipse
        {
            Center = new XYZ(10, 20, 0), MajorAxisEndPoint = new XYZ(5, 0, 0), RadiusRatio = 0.5,
            StartParameter = 0.25, EndParameter = 2.75,
        });
        var spline = new Spline { Degree = 3, Flags = SplineFlags.Rational };
        spline.ControlPoints.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0) });
        spline.FitPoints.AddRange(new[] { new XYZ(2, 3, 0), new XYZ(7, 8, 0) }); // FP 循环非空（≥2，两腿真实执行）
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
        var image = new RasterImage(definition)
        {
            InsertPoint = new XYZ(1, 2, 0), UVector = new XYZ(3, 0, 0), VVector = new XYZ(0, 2, 0),
            Size = new XY(640, 480), Flags = ImageDisplayFlags.ShowImage,
        };
        image.ClipBoundaryVertices.AddRange(new[] { new XY(-0.5, -0.5), new XY(639.5, 479.5) });
        doc.Entities.Add(image);
        doc.UpdateImageReactors();
        return doc;
    }

    /// <summary>槽位 →（变异，还原）：变异值均构造为与运行时原值不同的值，还原回原值。</summary>
    internal static (Action Mutate, Action Restore) MutationFor(DrawingSession session, string slot)
    {
        var ellipse = Assert.Single(session.Doc.Entities.OfType<Ellipse>());
        var spline = Assert.Single(session.Doc.Entities.OfType<Spline>());
        var dimension = Assert.Single(session.Doc.Entities.OfType<Dimension>());
        var leader = Assert.Single(session.Doc.Entities.OfType<Leader>());
        var image = Assert.Single(session.Doc.Entities.OfType<RasterImage>());

        (Action, Action) Shift(Func<XYZ> get, Action<XYZ> set, int axis)
        {
            XYZ o = get();
            XYZ m = axis == 0 ? new XYZ(o.X + 1, o.Y, o.Z)
                : axis == 1 ? new XYZ(o.X, o.Y + 1, o.Z) : new XYZ(o.X, o.Y, o.Z + 1);
            return (() => set(m), () => set(o));
        }
        (Action, Action) Xy(Func<XY> get, Action<XY> set)
        {
            XY o = get();
            return (() => set(new XY(o.X + 1, o.Y)), () => set(o));
        }
        (Action, Action) Num(Func<double> get, Action<double> set)
        {
            double o = get();
            return (() => set(o + 1), () => set(o));
        }
        (Action, Action) Byte(Func<byte> get, Action<byte> set)
        {
            // ACadSharp 3.8.35：Brightness/Contrast/Fade setter 校验 0-100（越界抛 ArgumentException），变异限值内。
            byte o = get();
            return (() => set(o == 100 ? (byte)99 : (byte)(o + 1)), () => set(o));
        }
        (Action, Action) Toggle(Func<bool> get, Action<bool> set)
        {
            bool o = get();
            return (() => set(!o), () => set(o));
        }
        (Action, Action) Text(Func<string> get, Action<string> set)
        {
            string o = get();
            return (() => set(o == "MUT" ? "MUT2" : "MUT"), () => set(o));
        }
        (Action, Action) EnumSlot<T>(Func<T> get, Action<T> set, T alternative, T other) where T : struct
        {
            T o = get();
            return (() => set(o.Equals(alternative) ? other : alternative), () => set(o));
        }

        switch (slot)
        {
            case "Ellipse.Center.X": return Shift(() => ellipse.Center, p => ellipse.Center = p, 0);
            case "Ellipse.Center.Y": return Shift(() => ellipse.Center, p => ellipse.Center = p, 1);
            case "Ellipse.Center.Z": return Shift(() => ellipse.Center, p => ellipse.Center = p, 2);
            case "Ellipse.MajorAxisEndPoint.X": return Shift(() => ellipse.MajorAxisEndPoint, p => ellipse.MajorAxisEndPoint = p, 0);
            case "Ellipse.MajorAxisEndPoint.Y": return Shift(() => ellipse.MajorAxisEndPoint, p => ellipse.MajorAxisEndPoint = p, 1);
            case "Ellipse.MajorAxisEndPoint.Z": return Shift(() => ellipse.MajorAxisEndPoint, p => ellipse.MajorAxisEndPoint = p, 2);
            case "Ellipse.RadiusRatio":
            {
                // ACadSharp 3.8.35：setter 校验 (0,1]（越界抛 ArgumentOutOfRangeException），变异取半/翻倍。
                double o = ellipse.RadiusRatio;
                return (() => ellipse.RadiusRatio = o <= 0.5 ? o * 2 : o * 0.5, () => ellipse.RadiusRatio = o);
            }
            case "Ellipse.StartParameter": return Num(() => ellipse.StartParameter, v => ellipse.StartParameter = v);
            case "Ellipse.EndParameter": return Num(() => ellipse.EndParameter, v => ellipse.EndParameter = v);
            case "Ellipse.Normal.X": return Shift(() => ellipse.Normal, p => ellipse.Normal = p, 0);
            case "Ellipse.Normal.Y": return Shift(() => ellipse.Normal, p => ellipse.Normal = p, 1);
            case "Ellipse.Normal.Z": return Shift(() => ellipse.Normal, p => ellipse.Normal = p, 2);
            case "Ellipse.Thickness": return Num(() => ellipse.Thickness, v => ellipse.Thickness = v);

            case "Spline.Degree": return Num(() => spline.Degree, v => spline.Degree = (int)v);
            case "Spline.Flags":
                return EnumSlot(() => spline.Flags, v => spline.Flags = v, SplineFlags.Planar, SplineFlags.Rational);
            case "Spline.IsClosed": return Toggle(() => spline.IsClosed, v => spline.IsClosed = v);
            case "Spline.IsPeriodic": return Toggle(() => spline.IsPeriodic, v => spline.IsPeriodic = v);
            case "Spline.ControlPoints[0]": return Shift(() => spline.ControlPoints[0], p => spline.ControlPoints[0] = p, 0);
            case "Spline.ControlPoints[1]": return Shift(() => spline.ControlPoints[1], p => spline.ControlPoints[1] = p, 0);
            case "Spline.FitPoints[0]": return Shift(() => spline.FitPoints[0], p => spline.FitPoints[0] = p, 0);
            case "Spline.FitPoints[1]": return Shift(() => spline.FitPoints[1], p => spline.FitPoints[1] = p, 0);
            case "Spline.Knots[0]": return Num(() => spline.Knots[0], v => spline.Knots[0] = v);
            case "Spline.Knots[1]": return Num(() => spline.Knots[1], v => spline.Knots[1] = v);
            case "Spline.Weights[0]": return Num(() => spline.Weights[0], v => spline.Weights[0] = v);
            case "Spline.Weights[1]": return Num(() => spline.Weights[1], v => spline.Weights[1] = v);

            case "Dimension.DefinitionPoint.X": return Shift(() => dimension.DefinitionPoint, p => dimension.DefinitionPoint = p, 0);
            case "Dimension.DefinitionPoint.Y": return Shift(() => dimension.DefinitionPoint, p => dimension.DefinitionPoint = p, 1);
            case "Dimension.DefinitionPoint.Z": return Shift(() => dimension.DefinitionPoint, p => dimension.DefinitionPoint = p, 2);
            case "Dimension.InsertionPoint.X": return Shift(() => dimension.InsertionPoint, p => dimension.InsertionPoint = p, 0);
            case "Dimension.InsertionPoint.Y": return Shift(() => dimension.InsertionPoint, p => dimension.InsertionPoint = p, 1);
            case "Dimension.InsertionPoint.Z": return Shift(() => dimension.InsertionPoint, p => dimension.InsertionPoint = p, 2);
            case "Dimension.Text": return Text(() => dimension.Text, v => dimension.Text = v);
            case "Dimension.TextMiddlePoint.X": return Shift(() => dimension.TextMiddlePoint, p => dimension.TextMiddlePoint = p, 0);
            case "Dimension.TextMiddlePoint.Y": return Shift(() => dimension.TextMiddlePoint, p => dimension.TextMiddlePoint = p, 1);
            case "Dimension.TextMiddlePoint.Z": return Shift(() => dimension.TextMiddlePoint, p => dimension.TextMiddlePoint = p, 2);
            case "Dimension.TextRotation": return Num(() => dimension.TextRotation, v => dimension.TextRotation = v);
            case "Dimension.Style.Name":
            {
                // ACadSharp 3.8.35：默认表项禁改名（set_Name 抛 "The name Standard belongs to a default entry"），
                // 以换 Style 引用实现该槽位变异（投影落点是 Style?.Name）；还原换回原引用。
                var o = dimension.Style!;
                var m = new ACadSharp.Tables.DimensionStyle("MUT_STYLE");
                return (() => dimension.Style = m, () => dimension.Style = o);
            }
            case "Dimension.Flags":
            {
                // ACadSharp 3.8.35：Dimension.Flags 仅非公开 setter（同 AssociatedAnnotation 口径，
                // 先例 NullBlockInsertPlaceholderTests.set_Block），矩阵以反射变异钉投影判别力。
                MethodInfo setter = typeof(Dimension).GetProperty(nameof(Dimension.Flags))!
                    .GetSetMethod(nonPublic: true)!;
                Assert.NotNull(setter);
                DimensionType o = dimension.Flags;
                DimensionType m = o == DimensionType.TextUserDefinedLocation
                    ? DimensionType.Linear : DimensionType.TextUserDefinedLocation;
                return (
                    () => setter.Invoke(dimension, new object[] { m }),
                    () => setter.Invoke(dimension, new object[] { o }));
            }
            case "Dimension.Version":
            {
                byte o = dimension.Version;
                return (() => dimension.Version = o == 200 ? (byte)201 : (byte)200, () => dimension.Version = o);
            }

            case "Leader.PathType":
                return EnumSlot(() => leader.PathType, v => leader.PathType = v,
                    LeaderPathType.Spline, LeaderPathType.StraightLineSegments);
            case "Leader.CreationType":
                return EnumSlot(() => leader.CreationType, v => leader.CreationType = v,
                    LeaderCreationType.CreatedWithoutAnnotation, LeaderCreationType.CreatedWithTextAnnotation);
            case "Leader.ArrowHeadEnabled": return Toggle(() => leader.ArrowHeadEnabled, v => leader.ArrowHeadEnabled = v);
            case "Leader.HookLineDirection":
                return EnumSlot(() => leader.HookLineDirection, v => leader.HookLineDirection = v,
                    HookLineDirection.Same, HookLineDirection.Opposite);
            case "Leader.TextHeight": return Num(() => leader.TextHeight, v => leader.TextHeight = v);
            case "Leader.TextWidth": return Num(() => leader.TextWidth, v => leader.TextWidth = v);
            case "Leader.Vertices[0]": return Shift(() => leader.Vertices[0], p => leader.Vertices[0] = p, 0);
            case "Leader.Vertices[1]": return Shift(() => leader.Vertices[1], p => leader.Vertices[1] = p, 0);

            case "RasterImage.InsertPoint.X": return Shift(() => image.InsertPoint, p => image.InsertPoint = p, 0);
            case "RasterImage.InsertPoint.Y": return Shift(() => image.InsertPoint, p => image.InsertPoint = p, 1);
            case "RasterImage.InsertPoint.Z": return Shift(() => image.InsertPoint, p => image.InsertPoint = p, 2);
            case "RasterImage.UVector.X": return Shift(() => image.UVector, p => image.UVector = p, 0);
            case "RasterImage.UVector.Y": return Shift(() => image.UVector, p => image.UVector = p, 1);
            case "RasterImage.UVector.Z": return Shift(() => image.UVector, p => image.UVector = p, 2);
            case "RasterImage.VVector.X": return Shift(() => image.VVector, p => image.VVector = p, 0);
            case "RasterImage.VVector.Y": return Shift(() => image.VVector, p => image.VVector = p, 1);
            case "RasterImage.VVector.Z": return Shift(() => image.VVector, p => image.VVector = p, 2);
            case "RasterImage.Size.X": return Xy(() => image.Size, p => image.Size = p);
            case "RasterImage.Size.Y":
            {
                XY o = image.Size;
                return (() => image.Size = new XY(o.X, o.Y + 1), () => image.Size = o);
            }
            case "RasterImage.Flags":
                return EnumSlot(() => image.Flags, v => image.Flags = v,
                    ImageDisplayFlags.None, ImageDisplayFlags.ShowImage);
            case "RasterImage.ShowImage": return Toggle(() => image.ShowImage, v => image.ShowImage = v);
            case "RasterImage.Brightness": return Byte(() => image.Brightness, v => image.Brightness = v);
            case "RasterImage.Contrast": return Byte(() => image.Contrast, v => image.Contrast = v);
            case "RasterImage.Fade": return Byte(() => image.Fade, v => image.Fade = v);
            case "RasterImage.Definition.FileName":
                return Text(() => image.Definition!.FileName, v => image.Definition!.FileName = v);
            case "RasterImage.ClipBoundaryVertices[0]": return Xy(() => image.ClipBoundaryVertices[0], p => image.ClipBoundaryVertices[0] = p);
            case "RasterImage.ClipBoundaryVertices[1]": return Xy(() => image.ClipBoundaryVertices[1], p => image.ClipBoundaryVertices[1] = p);

            default: throw new ArgumentOutOfRangeException(nameof(slot), slot, null);
        }
    }
}
