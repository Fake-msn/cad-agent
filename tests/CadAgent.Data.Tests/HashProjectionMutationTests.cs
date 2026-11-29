using System.Reflection;
using ACadSharp;
using ACadSharp.Classes;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 §6.5：对 <see cref="DrawingSession.ProjectEntity"/> 当前输出的每个字段做
/// 独立变异——改哈希、撤销后恢复原哈希。每个 Theory 行只改一个字段，夹具全部在内存中。
/// Entity.Handle 在 ACadSharp 3.8.35 仅有非公开 setter（对象身份，绕过它不安全）；运行时 CLR
/// 类型也没有安全的实例级变更 API。Unknown.ObjectName 由公开 DxfClass.DxfName 驱动并纳入矩阵；
/// Proxy.ObjectName 是引擎固定只读标识（DxfName 也不驱动），由专测明确登记限制而非静默省略。
/// </summary>
public class HashProjectionMutationTests
{
    public static TheoryData<string> ProjectedFields => new()
    {
        "LayerTable.Name", "LayerTable.Color", "Entity.Layer", "Entity.Color",
        "Line.Start.X", "Line.Start.Y", "Line.Start.Z", "Line.End.X", "Line.End.Y", "Line.End.Z",
        "Text.Insert.X", "Text.Insert.Y", "Text.Insert.Z", "Text.Value", "Text.Height",
        "MText.Insert.X", "MText.Insert.Y", "MText.Value", "MText.Height",
        "LwPolyline.IsClosed",
        "LwPolyline.Vertex0.X", "LwPolyline.Vertex0.Y", "LwPolyline.Vertex1.X", "LwPolyline.Vertex1.Y",
        "Polyline2D.Vertex0.X", "Polyline2D.Vertex0.Y", "Polyline2D.Vertex0.Z",
        "Polyline2D.Vertex1.X", "Polyline2D.Vertex1.Y", "Polyline2D.Vertex1.Z",
        "Arc.Center.X", "Arc.Center.Y", "Arc.Radius", "Arc.StartAngle", "Arc.EndAngle",
        "Circle.Center.X", "Circle.Center.Y", "Circle.Radius",
        "Insert.BlockName", "Insert.Insert.X", "Insert.Insert.Y", "Insert.Insert.Z",
        "Insert.XScale", "Insert.YScale", "Insert.ZScale", "Insert.Rotation",
        "Attribute0.Tag", "Attribute0.Value", "Attribute0.Layer",
        "Attribute0.Insert.X", "Attribute0.Insert.Y", "Attribute0.Height",
        "Attribute1.Tag", "Attribute1.Value", "Attribute1.Layer",
        "Attribute1.Insert.X", "Attribute1.Insert.Y", "Attribute1.Height",
        "ADEF.Tag", "ADEF.Value", "ADEF.Height", "ADEF.Rotation", "ADEF.Insert.X", "ADEF.Insert.Y",
        "Hatch.IsSolid", "Hatch.Paths.Count",
        "Unknown.ObjectName", "Unknown.DxfClass", "Proxy.DxfClass",
    };

    [Theory]
    [MemberData(nameof(ProjectedFields))]
    public void Hash_OneProjectedFieldMutation_ChangesHash_AndRestore_RestoresHash(string field)
    {
        Fixture fixture = Create(field);
        string baseline = fixture.Session.ComputeHash();

        fixture.Mutate();
        fixture.Session.InvalidateHash();
        Assert.NotEqual(baseline, fixture.Session.ComputeHash());

        fixture.Restore();
        fixture.Session.InvalidateHash();
        Assert.Equal(baseline, fixture.Session.ComputeHash());
    }

    [Fact]
    public void ProjectedIdentityFields_HandleHasNoPublicSetter_AndRuntimeTypeCannotBeMutated()
    {
        // 明确审计未静默省略：Handle 只有非公开 setter（实体身份，绕过不安全）；GetType() 是 CLR 运行时类型。
        MethodInfo? setter = typeof(Entity).GetProperty(nameof(Entity.Handle))!
            .GetSetMethod(nonPublic: true);
        Assert.NotNull(setter);
        Assert.False(setter!.IsPublic); // 编译面只读；非公开身份 setter 不宜由测试绕过
        var line = new Line();
        Assert.Equal("Line", line.GetType().Name);
    }

    [Fact]
    public void ProxyObjectName_IsReadOnlyInAcadSharp3_8_35_SoClassMutationCoversProjection()
    {
        // ProxyEntity.ObjectName 是引擎固定标识，DxfName/CppClassName 均不驱动它；无公开 setter，
        // 不能安全伪造。矩阵保留 Proxy.DxfClass（CppClassName）覆盖可变类字段，并在此显式登记限制。
        var proxy = new ProxyEntity
        {
            DxfClass = new DxfClass { DxfName = "TCH_PROXY", CppClassName = "TCH_PROXY" },
        };
        Assert.Null(typeof(ProxyEntity).GetProperty(nameof(ProxyEntity.ObjectName))!.SetMethod);
        string objectName = proxy.ObjectName;
        proxy.DxfClass.DxfName = "TCH_PROXY_V2";
        Assert.Equal(objectName, proxy.ObjectName);
    }

    private static Fixture Create(string field)
    {
        if (field.StartsWith("LayerTable.", StringComparison.Ordinal)
            || field.StartsWith("Entity.", StringComparison.Ordinal)
            || field.StartsWith("Line.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var layer = new Layer("WALLS") { Color = new Color(1) };
            var dim = new Layer("DIM");
            var orphan = new Layer("ORPHAN");
            doc.Layers.Add(layer);
            doc.Layers.Add(dim);
            doc.Layers.Add(orphan);
            var line = new Line(new XYZ(1, 2, 3), new XYZ(4, 5, 6)) { Layer = layer, Color = new Color(2) };
            doc.Entities.Add(line);
            return field switch
            {
                "LayerTable.Name" => new(new("mem", doc), () => orphan.Name = "ORPHAN_V2", () => orphan.Name = "ORPHAN"),
                "LayerTable.Color" => new(new("mem", doc), () => layer.Color = new Color(3), () => layer.Color = new Color(1)),
                "Entity.Layer" => new(new("mem", doc), () => line.Layer = dim, () => line.Layer = layer),
                "Entity.Color" => new(new("mem", doc), () => line.Color = new Color(4), () => line.Color = new Color(2)),
                "Line.Start.X" => Axis(line, doc, start: true, x: true),
                "Line.Start.Y" => Axis(line, doc, start: true, x: false),
                "Line.Start.Z" => Axis(line, doc, start: true, x: false, z: true),
                "Line.End.X" => Axis(line, doc, start: false, x: true),
                "Line.End.Y" => Axis(line, doc, start: false, x: false),
                "Line.End.Z" => Axis(line, doc, start: false, x: false, z: true),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
            };
        }

        if (field.StartsWith("Text.", StringComparison.Ordinal) || field.StartsWith("MText.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var text = new TextEntity { InsertPoint = new XYZ(1, 2, 3), Value = "AAA", Height = 2.5 };
            doc.Entities.Add(text);
            if (field.StartsWith("Text.", StringComparison.Ordinal))
                return field switch
                {
                    "Text.Insert.X" => PointField(doc, () => text.InsertPoint, p => text.InsertPoint = p, axis: 0),
                    "Text.Insert.Y" => PointField(doc, () => text.InsertPoint, p => text.InsertPoint = p, axis: 1),
                    "Text.Insert.Z" => PointField(doc, () => text.InsertPoint, p => text.InsertPoint = p, axis: 2),
                    "Text.Value" => new(new("mem", doc), () => text.Value = "BBB", () => text.Value = "AAA"),
                    "Text.Height" => new(new("mem", doc), () => text.Height = 3.5, () => text.Height = 2.5),
                    _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
                };
            doc.Entities.Remove(text);
            var mt = new MText { InsertPoint = new XYZ(1, 2, 3), Value = "AAA", Height = 2.5 };
            doc.Entities.Add(mt);
            return field switch
            {
                "MText.Insert.X" => PointField(doc, () => mt.InsertPoint, p => mt.InsertPoint = p, axis: 0),
                "MText.Insert.Y" => PointField(doc, () => mt.InsertPoint, p => mt.InsertPoint = p, axis: 1),
                "MText.Value" => new(new("mem", doc), () => mt.Value = "BBB", () => mt.Value = "AAA"),
                "MText.Height" => new(new("mem", doc), () => mt.Height = 3.5, () => mt.Height = 2.5),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
            };
        }

        if (field.StartsWith("LwPolyline.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var lw = new LwPolyline();
            lw.Vertices.Add(new LwPolyline.Vertex(new XY(1, 2)));
            lw.Vertices.Add(new LwPolyline.Vertex(new XY(3, 4)));
            doc.Entities.Add(lw);
            if (field == "LwPolyline.IsClosed")
                return new(new("mem", doc), () => lw.IsClosed = true, () => lw.IsClosed = false);
            string[] parts = field.Split('.');
            int vertex = int.Parse(parts[1][6..]);
            bool x = parts[2] == "X";
            return new(new("mem", doc),
                () => lw.Vertices[vertex].Location = x ? new XY(11, lw.Vertices[vertex].Location.Y) : new XY(lw.Vertices[vertex].Location.X, 12),
                () => lw.Vertices[vertex].Location = vertex == 0 ? new XY(1, 2) : new XY(3, 4));
        }

        if (field.StartsWith("Polyline2D.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var p2 = new Polyline2D();
            p2.Vertices.Add(new Vertex2D { Location = new XYZ(1, 2, 3) });
            p2.Vertices.Add(new Vertex2D { Location = new XYZ(4, 5, 6) });
            doc.Entities.Add(p2);
            string[] parts = field.Split('.');
            int vertex = int.Parse(parts[1][6..]);
            int axis = parts[2] switch { "X" => 0, "Y" => 1, _ => 2 };
            return PointField(doc, () => p2.Vertices[vertex].Location, p => p2.Vertices[vertex].Location = p, axis);
        }

        if (field.StartsWith("Arc.", StringComparison.Ordinal) || field.StartsWith("Circle.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var arc = new Arc { Center = new XYZ(1, 2, 3), Radius = 4, StartAngle = 0.2, EndAngle = 0.8 };
            doc.Entities.Add(arc);
            if (field.StartsWith("Arc.", StringComparison.Ordinal))
                return field switch
                {
                    "Arc.Center.X" => PointField(doc, () => arc.Center, p => arc.Center = p, 0),
                    "Arc.Center.Y" => PointField(doc, () => arc.Center, p => arc.Center = p, 1),
                    "Arc.Radius" => new(new("mem", doc), () => arc.Radius = 5, () => arc.Radius = 4),
                    "Arc.StartAngle" => new(new("mem", doc), () => arc.StartAngle = 0.3, () => arc.StartAngle = 0.2),
                    "Arc.EndAngle" => new(new("mem", doc), () => arc.EndAngle = 0.9, () => arc.EndAngle = 0.8),
                    _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
                };
            doc.Entities.Remove(arc);
            var circle = new Circle { Center = new XYZ(1, 2, 3), Radius = 4 };
            doc.Entities.Add(circle);
            return field switch
            {
                "Circle.Center.X" => PointField(doc, () => circle.Center, p => circle.Center = p, 0),
                "Circle.Center.Y" => PointField(doc, () => circle.Center, p => circle.Center = p, 1),
                "Circle.Radius" => new(new("mem", doc), () => circle.Radius = 5, () => circle.Radius = 4),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
            };
        }

        if (field.StartsWith("Insert.", StringComparison.Ordinal) || field.StartsWith("Attribute", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var block = new BlockRecord("SYM");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 1, 0)));
            doc.BlockRecords.Add(block);
            var insert = new Insert(block) { InsertPoint = new XYZ(10, 20, 30), XScale = 1, YScale = 2, ZScale = 3, Rotation = 0.1 };
            var layer0 = new Layer("A0");
            var layer1 = new Layer("A1");
            var attrLayer = new Layer("ATTR_NEW");
            doc.Layers.Add(attrLayer); // setter 会登记图层；预置以免单字段变异附带 L| 表变化
            var a0 = new AttributeEntity { Tag = "NO", Value = "A-01", Layer = layer0, InsertPoint = new XYZ(1, 2, 3), Height = 2.5 };
            var a1 = new AttributeEntity { Tag = "DATE", Value = "2026-01-01", Layer = layer1, InsertPoint = new XYZ(4, 5, 6), Height = 3.5 };
            insert.Attributes.Add(a0);
            insert.Attributes.Add(a1);
            doc.Entities.Add(insert);
            // ACadSharp 在挂载属性时可能重设宿主默认层；以挂载后的真实字段值为 restore 基准。
            var originalLayer0 = a0.Layer;
            var originalLayer1 = a1.Layer;
            if (field.StartsWith("Insert.", StringComparison.Ordinal))
                return field switch
                {
                    "Insert.BlockName" => new(new("mem", doc), () => block.Name = "SYM_V2", () => block.Name = "SYM"),
                    "Insert.Insert.X" => PointField(doc, () => insert.InsertPoint, p => insert.InsertPoint = p, 0),
                    "Insert.Insert.Y" => PointField(doc, () => insert.InsertPoint, p => insert.InsertPoint = p, 1),
                    "Insert.Insert.Z" => PointField(doc, () => insert.InsertPoint, p => insert.InsertPoint = p, 2),
                    "Insert.XScale" => new(new("mem", doc), () => insert.XScale = 2, () => insert.XScale = 1),
                    "Insert.YScale" => new(new("mem", doc), () => insert.YScale = 3, () => insert.YScale = 2),
                    "Insert.ZScale" => new(new("mem", doc), () => insert.ZScale = 4, () => insert.ZScale = 3),
                    "Insert.Rotation" => new(new("mem", doc), () => insert.Rotation = 0.2, () => insert.Rotation = 0.1),
                    _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
                };
            string[] parts = field.Split('.');
            AttributeEntity attr = parts[0] == "Attribute0" ? a0 : a1;
            return parts[1] switch
            {
                "Tag" => new(new("mem", doc), () => attr.Tag += "_V2", () => attr.Tag = attr.Tag[..^3]),
                "Value" => new(new("mem", doc), () => attr.Value += "_V2", () => attr.Value = attr.Value[..^3]),
                "Layer" => new(new("mem", doc), () => attr.Layer = attrLayer, () => attr.Layer = parts[0] == "Attribute0" ? originalLayer0 : originalLayer1),
                "Insert" => PointField(doc, () => attr.InsertPoint, p => attr.InsertPoint = p, parts[2] == "X" ? 0 : 1),
                "Height" => new(new("mem", doc), () => attr.Height += 1, () => attr.Height -= 1),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
            };
        }

        if (field.StartsWith("ADEF.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var block = new BlockRecord("TITLE");
            var adef = new AttributeDefinition { Tag = "SCALE", Value = "1:100", Height = 2.5, Rotation = 0.1, InsertPoint = new XYZ(1, 2, 3) };
            block.Entities.Add(adef);
            doc.BlockRecords.Add(block);
            return field switch
            {
                "ADEF.Tag" => new(new("mem", doc), () => adef.Tag = "DATE", () => adef.Tag = "SCALE"),
                "ADEF.Value" => new(new("mem", doc), () => adef.Value = "1:200", () => adef.Value = "1:100"),
                "ADEF.Height" => new(new("mem", doc), () => adef.Height = 3.5, () => adef.Height = 2.5),
                "ADEF.Rotation" => new(new("mem", doc), () => adef.Rotation = 0.2, () => adef.Rotation = 0.1),
                "ADEF.Insert.X" => PointField(doc, () => adef.InsertPoint, p => adef.InsertPoint = p, 0),
                "ADEF.Insert.Y" => PointField(doc, () => adef.InsertPoint, p => adef.InsertPoint = p, 1),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
            };
        }

        if (field.StartsWith("Hatch.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var hatch = new Hatch { IsSolid = false };
            doc.Entities.Add(hatch);
            if (field == "Hatch.IsSolid")
                return new(new("mem", doc), () => hatch.IsSolid = true, () => hatch.IsSolid = false);
            var path = new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[]
            {
                new Hatch.BoundaryPath.Line(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0))),
                new Hatch.BoundaryPath.Line(new Line(new XYZ(1, 0, 0), new XYZ(1, 1, 0))),
                new Hatch.BoundaryPath.Line(new Line(new XYZ(1, 1, 0), new XYZ(0, 1, 0))),
                new Hatch.BoundaryPath.Line(new Line(new XYZ(0, 1, 0), new XYZ(0, 0, 0))),
            });
            return new(new("mem", doc), () => hatch.Paths.Add(path), () => hatch.Paths.Remove(path));
        }

        if (field.StartsWith("Unknown.", StringComparison.Ordinal) || field.StartsWith("Proxy.", StringComparison.Ordinal))
        {
            var doc = new CadDocument();
            var dxfClass = new DxfClass
            {
                DxfName = field.StartsWith("Unknown.", StringComparison.Ordinal) ? "TCH_UNK" : "TCH_PROXY",
                CppClassName = field.StartsWith("Unknown.", StringComparison.Ordinal) ? "TCH_UNK" : "TCH_PROXY",
                ApplicationName = "Tangent", ClassNumber = 502, IsAnEntity = true, DwgVersion = ACadVersion.AC1027,
            };
            Entity entity;
            if (field.StartsWith("Unknown.", StringComparison.Ordinal))
            {
                var ctor = typeof(UnknownEntity).GetConstructor(
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                    null, new[] { typeof(DxfClass) }, null);
                Assert.NotNull(ctor);
                entity = (UnknownEntity)ctor!.Invoke(new object[] { dxfClass });
            }
            else entity = new ProxyEntity { DxfClass = dxfClass };
            doc.Entities.Add(entity);
            Assert.False(string.IsNullOrEmpty(entity.ObjectName));
            return field.EndsWith("ObjectName", StringComparison.Ordinal)
                ? new(new("mem", doc), () => dxfClass.DxfName += "_V2", () => dxfClass.DxfName = dxfClass.DxfName[..^3])
                : new(new("mem", doc), () => dxfClass.CppClassName += "_V2", () => dxfClass.CppClassName = dxfClass.CppClassName[..^3]);
        }

        throw new ArgumentOutOfRangeException(nameof(field), field, null);
    }

    private static Fixture Axis(Line line, CadDocument doc, bool start, bool x, bool z = false)
    {
        XYZ original = start ? line.StartPoint : line.EndPoint;
        XYZ Shift(XYZ p) => z ? new XYZ(p.X, p.Y, p.Z + 1)
            : x ? new XYZ(p.X + 1, p.Y, p.Z) : new XYZ(p.X, p.Y + 1, p.Z);
        return new(new("mem", doc), () => Assign(line, start, Shift(original)), () => Assign(line, start, original));
    }

    private static void Assign(Line line, bool start, XYZ point)
    {
        if (start) line.StartPoint = point; else line.EndPoint = point;
    }

    private static Fixture PointField(CadDocument doc, Func<XYZ> get, Action<XYZ> set, int axis)
    {
        XYZ original = get();
        XYZ mutated = axis switch
        {
            0 => new XYZ(original.X + 1, original.Y, original.Z),
            1 => new XYZ(original.X, original.Y + 1, original.Z),
            _ => new XYZ(original.X, original.Y, original.Z + 1),
        };
        return new(new("mem", doc), () => set(mutated), () => set(original));
    }

    private sealed record Fixture(DrawingSession Session, Action Mutate, Action Restore);

    [Fact]
    public void Hash_Changes_WhenPaperLayoutNameChanges_AndRestores()
    {
        var doc = new CadDocument();
        var layout = new Layout("L1");
        doc.Layouts.Add(layout);
        layout.AssociatedBlock.Entities.Add(new Line
        {
            StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0),
        });
        var session = new DrawingSession("mem", doc);
        string before = session.ComputeHash();

        layout.Name = "L2"; // P| 前缀里的 layout.Name 必须进入哈希
        session.InvalidateHash();
        Assert.NotEqual(before, session.ComputeHash());

        layout.Name = "L1";
        session.InvalidateHash();
        Assert.Equal(before, session.ComputeHash());
    }
}
