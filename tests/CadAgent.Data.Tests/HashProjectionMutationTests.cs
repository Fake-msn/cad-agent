using ACadSharp;
using ACadSharp.Classes;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.5：哈希投影变异——对每个投影字段/实体类型
/// （L 层表、E 模型实体 Line/Text、P 纸面实体、B 块定义、A 插入属性、ADEF 属性定义、
/// Insert 变换、Hatch、Unknown、Proxy）做单字段变异：
/// 变异必须改哈希、撤变异必须恢复原哈希（双向钉：既防漏投影，也防把易变字段算进去）。
/// 全部内存文档（不经磁盘往返），与 <see cref="DrawingSessionHashTests"/> 的单向面互补。
/// Unknown/Proxy 经 ACadSharp 对象图直构（CadDocument 无 IDisposable，brief 的 using 写法不可用）。
/// </summary>
public class HashProjectionMutationTests
{
    // ---- E 族基线（brief 原文）：Line 端点 ----

    [Fact]
    public void Hash_Changes_ForEveryProjectedField_Line()
    {
        var doc = new CadDocument();
        var line = new Line(new XYZ(0, 0, 0), new XYZ(1, 1, 0));
        doc.Entities.Add(line);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        line.StartPoint = new XYZ(2, 2, 0);
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        line.StartPoint = new XYZ(0, 0, 0);
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- L 族：图层表颜色（ComputeHash 投影含 L|name|color） ----

    [Fact]
    public void Hash_Mutation_Restore_LayerColor()
    {
        var doc = new CadDocument();
        var layer = new Layer("WALLS") { Color = new Color(1) };
        doc.Layers.Add(layer);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(5, 5, 0), Layer = layer });
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        layer.Color = new Color(3);
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        layer.Color = new Color(1);
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- E 族：TextEntity 值（文本内容是投影字段） ----

    [Fact]
    public void Hash_Mutation_Restore_TextValue()
    {
        var doc = new CadDocument();
        var text = new TextEntity { InsertPoint = new XYZ(1, 1, 0), Value = "AAA", Height = 2.5 };
        doc.Entities.Add(text);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        text.Value = "BBB";
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        text.Value = "AAA";
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- P 族：纸面布局实体移动 ----

    [Fact]
    public void Hash_Mutation_Restore_PaperSpaceLine()
    {
        var doc = new CadDocument();
        var layout = new Layout("布局1");
        doc.Layouts.Add(layout);
        var paperLine = new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) };
        layout.AssociatedBlock.Entities.Add(paperLine);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        paperLine.StartPoint = new XYZ(3, 4, 0);
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        paperLine.StartPoint = new XYZ(0, 0, 0);
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- B 族：块定义实体移动（不改任何 Insert） ----

    [Fact]
    public void Hash_Mutation_Restore_BlockDefinitionLine()
    {
        var doc = new CadDocument();
        var block = new BlockRecord("SYM");
        var inner = new Line { StartPoint = new XYZ(-1, -1, 0), EndPoint = new XYZ(1, 1, 0) };
        block.Entities.Add(inner);
        doc.BlockRecords.Add(block);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        inner.EndPoint = new XYZ(2, 2, 0);
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        inner.EndPoint = new XYZ(1, 1, 0);
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- Insert 族：插入变换（旋转） ----

    [Fact]
    public void Hash_Mutation_Restore_InsertRotation()
    {
        var doc = new CadDocument();
        var block = new BlockRecord("SYM");
        block.Entities.Add(new Line { StartPoint = new XYZ(-1, -1, 0), EndPoint = new XYZ(1, 1, 0) });
        doc.BlockRecords.Add(block);
        var insert = new Insert(block) { InsertPoint = new XYZ(50, 50, 0), XScale = 1, YScale = 1, ZScale = 1 };
        doc.Entities.Add(insert);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        insert.Rotation = Math.PI / 6;
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        insert.Rotation = 0;
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- A 族：插入属性值（ATTRIB 值改动必须可观测） ----

    [Fact]
    public void Hash_Mutation_Restore_InsertAttributeValue()
    {
        var doc = new CadDocument();
        var block = new BlockRecord("TITLE");
        block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        doc.BlockRecords.Add(block);
        var insert = new Insert(block) { InsertPoint = XYZ.Zero, XScale = 1, YScale = 1, ZScale = 1 };
        var attr = new AttributeEntity { Tag = "NO", Value = "A-01", InsertPoint = new XYZ(1, 1, 0), Height = 2.5 };
        insert.Attributes.Add(attr);
        doc.Entities.Add(insert);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        attr.Value = "A-02";
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        attr.Value = "A-01";
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- ADEF 族：块属性定义（Tag 是投影字段） ----

    [Fact]
    public void Hash_Mutation_Restore_AttributeDefinitionTag()
    {
        var doc = new CadDocument();
        var block = new BlockRecord("TITLE2");
        var adef = new AttributeDefinition
        {
            Tag = "SCALE",
            Value = "1:100",
            InsertPoint = new XYZ(0, 0, 0),
            Height = 2.5,
        };
        block.Entities.Add(adef);
        doc.BlockRecords.Add(block);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        adef.Tag = "DATE";
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        adef.Tag = "SCALE";
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- Hatch 族：实心标志（IsSolid 是投影字段） ----

    [Fact]
    public void Hash_Mutation_Restore_HatchSolidFlag()
    {
        var doc = new CadDocument();
        var hatch = new Hatch { IsSolid = false };
        hatch.Paths.Add(new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[]
        {
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) }),
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(10, 0, 0), EndPoint = new XYZ(10, 10, 0) }),
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(10, 10, 0), EndPoint = new XYZ(0, 10, 0) }),
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(0, 10, 0), EndPoint = new XYZ(0, 0, 0) }),
        }));
        doc.Entities.Add(hatch);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        hatch.IsSolid = true;
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        hatch.IsSolid = false;
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- Unknown 族：UnknownEntity（3.8.35 探针核定：无公开 ctor，ObjectName/DxfClass 只读——
    // 经非公开 ctor(DxfClass) 反射直构，投影读 ObjectName+DxfClass.CppClassName，
    // 变异走共享 DxfClass 实例的可写字段） ----

    [Fact]
    public void Hash_Mutation_Restore_UnknownEntityClass()
    {
        var dxfClass = new DxfClass
        {
            DxfName = "TCH_UNK",
            CppClassName = "TCH_UNK",
            ApplicationName = "Tangent",
            ClassNumber = 502,
            IsAnEntity = true,
            DwgVersion = ACadVersion.AC1027,
        };
        var ctor = typeof(UnknownEntity).GetConstructor(
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
            null, new[] { typeof(DxfClass) }, null);
        Assert.NotNull(ctor); // 引擎私有 ctor（探针核定），签名变更须同步本夹具
        var unknown = (UnknownEntity)ctor!.Invoke(new object[] { dxfClass });

        var doc = new CadDocument();
        doc.Entities.Add(unknown);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();
        Assert.NotEqual(0, unknown.ObjectName.Length); // 投影字段非空占位（ObjectName 由类注册派生）

        dxfClass.CppClassName = "TCH_UNK_V2";
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        dxfClass.CppClassName = "TCH_UNK";
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }

    // ---- Proxy 族：ProxyEntity（EditViewModelTests 同款公开 ctor + DxfClass 可设） ----

    [Fact]
    public void Hash_Mutation_Restore_ProxyEntity()
    {
        var doc = new CadDocument();
        var proxy = new ProxyEntity
        {
            DxfClass = new DxfClass
            {
                DxfName = "TCH_PROXY",
                CppClassName = "TCH_PROXY",
                ApplicationName = "Tangent",
                ClassNumber = 501,
                IsAnEntity = true,
                DwgVersion = ACadVersion.AC1027,
            },
        };
        doc.Entities.Add(proxy);
        var session = new DrawingSession("mem", doc);
        string baseline = session.ComputeHash();

        proxy.DxfClass.CppClassName = "TCH_PROXY_V2"; // 投影读 DxfClass?.CppClassName：类名换→哈希换
        session.InvalidateHash();
        Assert.NotEqual(baseline, session.ComputeHash());

        proxy.DxfClass.CppClassName = "TCH_PROXY";
        session.InvalidateHash();
        Assert.Equal(baseline, session.ComputeHash());
    }
}
