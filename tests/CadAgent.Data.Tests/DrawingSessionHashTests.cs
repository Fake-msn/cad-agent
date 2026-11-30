using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// Task 5 (项2 承重): ComputeHash 投影必须覆盖纸面空间、块定义、插入属性值——
/// 否则纸面/块编辑后哈希不变，audit 会显示 "no change"。
/// </summary>
[Collection("ACadSharp IO")]
public class DrawingSessionHashTests : IDisposable
{
    private readonly List<string> _tempFiles = new();

    public void Dispose()
    {
        foreach (string f in _tempFiles)
        {
            try { File.Delete(f); } catch (IOException) { } // 临时夹具清理：失败不掩盖测试结果
        }
    }

    private DrawingSession NewSession(Action<CadDocument> populate)
    {
        var doc = new CadDocument();
        populate(doc);
        string path = Path.Combine(Path.GetTempPath(), "hash-" + Guid.NewGuid().ToString("N") + ".dxf");
        _tempFiles.Add(path);
        return new DrawingSession(path, doc);
    }

    [Fact]
    public void Hash_Changes_WhenPaperSpaceEntityMoves()
    {
        var s = NewSession(doc =>
        {
            var layout = new Layout("布局1");
            doc.Layouts.Add(layout);
            layout.AssociatedBlock.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        });
        string before = s.ComputeHash();
        var line = s.Doc.Layouts.First(l => l.Name == "布局1").AssociatedBlock.Entities.OfType<Line>().First();
        line.StartPoint = new XYZ(5, 0, 0);
        s.InvalidateHash(); // 直接改 Doc：须显式失效（项3 §5）
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenBlockDefinitionEntityMoves()
    {
        var s = NewSession(doc =>
        {
            var b = new BlockRecord("图框");
            b.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            doc.BlockRecords.Add(b);
        });
        string before = s.ComputeHash();
        s.Doc.BlockRecords.First(b => b.Name == "图框").Entities.OfType<Line>().First()
            .StartPoint = new XYZ(1, 1, 0);
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenInsertAttributeValueChanges()
    {
        var s = NewSession(doc =>
        {
            var b = new BlockRecord("图框");
            doc.BlockRecords.Add(b);
            var ins = new Insert(b) { InsertPoint = new XYZ(0, 0, 0) };
            ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "A" });
            doc.Entities.Add(ins);
        });
        string before = s.ComputeHash();
        s.Doc.Entities.OfType<Insert>().First().Attributes.First().Value = "B";
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenInsertAttributeMoves()
    {
        var s = NewSession(doc =>
        {
            var b = new BlockRecord("图框");
            doc.BlockRecords.Add(b);
            var ins = new Insert(b) { InsertPoint = new XYZ(0, 0, 0) };
            ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "A" });
            doc.Entities.Add(ins);
        });
        string before = s.ComputeHash();
        s.Doc.Entities.OfType<Insert>().First().Attributes.First().InsertPoint = new XYZ(5, 5, 0);
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenPaperSpaceInsertAttributeValueChanges()
    {
        var s = NewSession(doc =>
        {
            var b = new BlockRecord("图框");
            doc.BlockRecords.Add(b);
            var layout = new Layout("布局1");
            doc.Layouts.Add(layout);
            var ins = new Insert(b) { InsertPoint = new XYZ(0, 0, 0) };
            ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "A" });
            layout.AssociatedBlock.Entities.Add(ins);
        });
        string before = s.ComputeHash();
        s.Doc.Layouts.First(l => l.Name == "布局1").AssociatedBlock.Entities
            .OfType<Insert>().First().Attributes.First().Value = "B";
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    /// <summary>
    /// 块内 AttributeDefinition（属性默认值/字高）是块定义内容：值改动必须可观测，
    /// 且钉住「ADEF 分支先于 TextEntity」这一继承链不变量（否则默认值被泛型文本行吞掉）。
    /// </summary>
    [Fact]
    public void Hash_Changes_WhenBlockAttributeDefinitionChanges()
    {
        var s = NewSession(doc =>
        {
            var b = new BlockRecord("图框");
            b.Entities.Add(new AttributeDefinition { Tag = "图名", Value = "默认" });
            doc.BlockRecords.Add(b);
        });
        string before = s.ComputeHash();
        var adef = s.Doc.BlockRecords.First(b => b.Name == "图框").Entities.OfType<AttributeDefinition>().First();
        adef.Value = "新默认";
        s.InvalidateHash();
        string afterValue = s.ComputeHash();
        Assert.NotEqual(before, afterValue);
        adef.Height = 3.5;
        s.InvalidateHash();
        Assert.NotEqual(afterValue, s.ComputeHash());
    }

    /// <summary>块定义内嵌套 Insert 的属性同样是块内容（B| 行内的 A| 子行）。</summary>
    [Fact]
    public void Hash_Changes_WhenAttributeOnInsertInsideBlockDefinitionChanges()
    {
        var s = NewSession(doc =>
        {
            var inner = new BlockRecord("子块");
            doc.BlockRecords.Add(inner);
            var frame = new BlockRecord("图框");
            var ins = new Insert(inner) { InsertPoint = new XYZ(0, 0, 0) };
            ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "A" });
            frame.Entities.Add(ins);
            doc.BlockRecords.Add(frame);
        });
        string before = s.ComputeHash();
        s.Doc.BlockRecords.First(b => b.Name == "图框").Entities
            .OfType<Insert>().First().Attributes.First().Value = "B";
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    /// <summary>
    /// 逐类型投影：每种实体的可见几何都必须进哈希，否则该类实体编辑后 audit 显示假
    /// "no change"。MText 覆盖值+插入点，多段线覆盖顶点，Arc/Circle 覆盖半径与圆心，Hatch 覆盖实心/环路数。
    /// </summary>
    [Fact]
    public void Hash_Changes_WhenModelSpaceMTextValueOrInsertPointChanges()
    {
        var s = NewSession(doc => doc.Entities.Add(
            new MText { Value = "甲", InsertPoint = new XYZ(1, 2, 0), Height = 3 }));
        string before = s.ComputeHash();

        var mt = s.Doc.Entities.OfType<MText>().First();
        mt.Value = "乙";
        s.InvalidateHash();
        string afterValue = s.ComputeHash();
        Assert.NotEqual(before, afterValue);

        mt.InsertPoint = new XYZ(5, 2, 0);
        s.InvalidateHash();
        Assert.NotEqual(afterValue, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenPaperSpaceMTextMoves()
    {
        var s = NewSession(doc =>
        {
            var layout = new Layout("布局1");
            doc.Layouts.Add(layout);
            layout.AssociatedBlock.Entities.Add(new MText { Value = "说明", InsertPoint = new XYZ(0, 0, 0) });
        });
        string before = s.ComputeHash();

        s.Doc.Layouts.First(l => l.Name == "布局1").AssociatedBlock.Entities
            .OfType<MText>().First().InsertPoint = new XYZ(20, 0, 0);
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenLwPolylineVertexMoves()
    {
        var s = NewSession(doc =>
        {
            var lw = new LwPolyline();
            lw.Vertices.Add(new LwPolyline.Vertex { Location = new XY(0, 0) });
            lw.Vertices.Add(new LwPolyline.Vertex { Location = new XY(10, 0) });
            doc.Entities.Add(lw);
        });
        string before = s.ComputeHash();

        s.Doc.Entities.OfType<LwPolyline>().First().Vertices[1].Location = new XY(10, 5);
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenPolyline2DVertexMoves()
    {
        var s = NewSession(doc =>
        {
            var p2 = new Polyline2D();
            p2.Vertices.Add(new Vertex2D { Location = new XYZ(0, 0, 0) });
            p2.Vertices.Add(new Vertex2D { Location = new XYZ(10, 0, 0) });
            doc.Entities.Add(p2);
        });
        string before = s.ComputeHash();

        s.Doc.Entities.OfType<Polyline2D>().First().Vertices[0].Location = new XYZ(0, 7, 0);
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenArcCenterOrRadiusChanges()
    {
        var s = NewSession(doc => doc.Entities.Add(
            new Arc { Center = new XYZ(0, 0, 0), Radius = 5, StartAngle = 0, EndAngle = Math.PI }));
        string before = s.ComputeHash();

        var arc = s.Doc.Entities.OfType<Arc>().First();
        arc.Center = new XYZ(3, 0, 0);
        s.InvalidateHash();
        string afterCenter = s.ComputeHash();
        Assert.NotEqual(before, afterCenter);

        arc.Radius = 6;
        s.InvalidateHash();
        Assert.NotEqual(afterCenter, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenCircleRadiusChanges()
    {
        var s = NewSession(doc => doc.Entities.Add(
            new Circle { Center = new XYZ(0, 0, 0), Radius = 5 }));
        string before = s.ComputeHash();

        s.Doc.Entities.OfType<Circle>().First().Radius = 8;
        s.InvalidateHash();
        Assert.NotEqual(before, s.ComputeHash());
    }

    [Fact]
    public void Hash_Changes_WhenHatchSolidityOrPathCountChanges()
    {
        var s = NewSession(doc => doc.Entities.Add(new Hatch { IsSolid = true }));
        string before = s.ComputeHash();

        var hatch = s.Doc.Entities.OfType<Hatch>().First();
        hatch.IsSolid = false;
        s.InvalidateHash();
        string afterSolid = s.ComputeHash();
        Assert.NotEqual(before, afterSolid);

        hatch.Paths.Add(new Hatch.BoundaryPath());
        s.InvalidateHash();
        Assert.NotEqual(afterSolid, s.ComputeHash());
    }

    [Fact]
    public void Hash_IsStable_AcrossSaveWorkingReload_AndCaptureRestore_ZeroAngleFixture()
    {
        // 口径注记（Task6 复审）：本夹具 rotation/angle 全为 0，是文本 DXF 往返「逐位保真」的
        // 平凡情形——0.0 经 度↔弧度 换算与 `:G` 文本化后仍精确为 0。语料实测 10/12 图的
        // **非零** rotation/angle 在往返后漂移 1 ULP（A 类，spec §10），因此本测试只钉住：
        // 零角度图 + B|/P| 空间归属（BlockRecord.Layout）跨往返保持，不代表一般往返保真。
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            var layout = new Layout("布局1");
            doc.Layouts.Add(layout);
            layout.AddViewport(new Viewport { Center = new XYZ(500, 350, 0), Width = 1000, Height = 700, ViewHeight = 200 });
            layout.AssociatedBlock.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            var block = new BlockRecord("图框");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            doc.BlockRecords.Add(block);
            var ins = new Insert(block) { InsertPoint = new XYZ(0, 0, 0) };
            ins.Attributes.Add(new AttributeEntity { Tag = "T", Value = "V" });
            doc.Entities.Add(ins);
        });
        _tempFiles.Add(path); // .dxf 源：working 即自身
        var session = DrawingSession.Load(path);
        string h0 = session.ComputeHash();
        session.SaveWorking();
        session.Reload();
        Assert.Equal(h0, session.ComputeHash()); // B|/P| 排除依赖 BlockRecord.Layout 跨 DXF 往返保持
        byte[] state = session.CaptureState();
        session.RestoreState(state);
        Assert.Equal(h0, session.ComputeHash()); // undo 快照同口径
    }

    [Fact]
    public void Hash_NonZeroRotation_SurvivesTextRoundTrip_AfterF12Quantization()
    {
        // 项3b Task 9（A 类修复）：非零 Insert rotation / Arc 角度经 SaveWorking（文本 DXF 写出）→ Reload
        // 仍会 1-ULP 漂移（ACadSharp 度↔弧度换算的文本精度损失），但 ComputeHash 以 F12（绝对 1e-12 量子）
        // 投影，往返哈希必须自等——审计/churn 不得把纯往返误报为变更。
        // 起点必须是**内存态**（等价 DwgReader 产出的原始弧度 double）：若先经文本 DXF 读入再往返，
        // 值已是换算不动点，测不出漂移（首轮实证 Equal 的根因）。
        string path = Path.Combine(Path.GetTempPath(), "hash-" + Guid.NewGuid().ToString("N") + ".dxf");
        _tempFiles.Add(path);
        var doc = new CadDocument();
        var block = new BlockRecord("图框R");
        block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        doc.BlockRecords.Add(block);
        // 语料实测漂移值：design/17# E|12386 rotation 5.55735600025493 → …931；
        //              图纸目录 E|888669 Arc startAngle 5.647159789857652 → …653
        doc.Entities.Add(new Insert(block)
        {
            InsertPoint = new XYZ(100, 200, 0),
            Rotation = 5.55735600025493,
        });
        doc.Entities.Add(new Arc
        {
            Center = new XYZ(0, 0, 0), Radius = 10,
            StartAngle = 5.647159789857652, EndAngle = 5.9080175503434065,
        });
        var session = new DrawingSession(path, doc);
        string h0 = session.ComputeHash();
        Assert.Equal(h0, session.ComputeHash()); // 会话内（修订缓存）必须稳定
        session.SaveWorking();
        session.Reload();
        Assert.Equal(h0, session.ComputeHash()); // F12 量化后跨往返自等

        // 前提：原始 double 确实发生了漂移（否则本测会“空转通过”——上游若修好漂移，此处先红，
        // 提醒把该用例降级为回归观测而不是继续声称覆盖 A 类）。
        Insert after = session.Doc.Entities.OfType<Insert>().Single();
        Arc afterArc = session.Doc.Entities.OfType<Arc>().Single();
        Assert.NotEqual(5.55735600025493, after.Rotation);
        Assert.NotEqual(5.647159789857652, afterArc.StartAngle);

        // 漂移必须是 ULP 级（证明 F12 吸收的是噪声而不是真实变化）：每角度分量 |Δ| ≤ 1e-9。
        Assert.True(Math.Abs(after.Rotation - 5.55735600025493) <= 1e-9,
            FormattableString.Invariant($"A 类量级：Insert rotation 漂移后 {after.Rotation} 偏离原值 >1e-9（应为 1-ULP 微漂）"));
        Assert.True(Math.Abs(afterArc.StartAngle - 5.647159789857652) <= 1e-9,
            FormattableString.Invariant($"A 类量级：Arc startAngle 漂移后 {afterArc.StartAngle} 偏离原值 >1e-9（应为 1-ULP 微漂）"));
        Assert.True(Math.Abs(afterArc.EndAngle - 5.9080175503434065) <= 1e-9,
            FormattableString.Invariant($"A 类量级：Arc endAngle 漂移后 {afterArc.EndAngle} 偏离原值 >1e-9（应为 1-ULP 微漂）"));
    }
}
