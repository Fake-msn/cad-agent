using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.Tarch;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// G6-2 图签结构化字段提取器（自研）。合成夹具：1000×700 图框块 + 右下角 0-0-BORD 图签簇
/// （x∈[880,1000]、y∈[0,60]）+ 可选图框属性 / TCH overlay 文本 / 标签-值文字。
/// 窗口口径见 <see cref="TitleBlockExtractor"/> 常量注释（右下角 50%×35% ∩ titleBlock 实体簇）。
/// </summary>
public class TitleBlockExtractorTests
{
    private const string BordLayer = "0-0-BORD";

    private static ArchRuleSet Rules() => ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "0-0-BORD", target: titleBlock }
""");

    /// <summary>图框 1000×700（原点插入）+ 右下角图签簇两条边线（0-0-BORD）。</summary>
    private static CadDocument FrameDoc()
    {
        var doc = new CadDocument();
        doc.Layers.Add(new Layer(BordLayer));
        var bord = doc.Layers.First(l => l.Name == BordLayer);
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        var ins = new Insert(frame) { InsertPoint = new XYZ(0, 0, 0) };
        doc.Entities.Add(ins);
        // 图签簇：仅落在右下角窗口内，簇 bbox = [880,1000]×[0,60]
        doc.Entities.Add(new Line { StartPoint = new XYZ(880, 0, 0), EndPoint = new XYZ(1000, 0, 0), Layer = bord });
        doc.Entities.Add(new Line { StartPoint = new XYZ(880, 60, 0), EndPoint = new XYZ(1000, 60, 0), Layer = bord });
        return doc;
    }

    private static Insert FrameInsert(CadDocument doc) => doc.Entities.OfType<Insert>().Single();

    private static void AddAttr(CadDocument doc, string tag, string value) =>
        FrameInsert(doc).Attributes.Add(new AttributeEntity { Tag = tag, Value = value });

    private static void AddText(CadDocument doc, string layer, double x, double y, string value, double height = 10)
    {
        if (doc.Layers.All(l => l.Name != layer)) doc.Layers.Add(new Layer(layer));
        doc.Entities.Add(new TextEntity
        {
            InsertPoint = new XYZ(x, y, 0),
            Value = value,
            Height = height,
            Layer = doc.Layers.First(l => l.Name == layer),
        });
    }

    private static TchOverlay OverlayOf(params TchTextRecord[] texts) =>
        new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>()) { Texts = texts };

    private static TchTextRecord DrawingName(string handle, string text, double x, double y) =>
        new(handle, "TCH_DRAWINGNAME", null, null, text, x, y, 10, 0.0);

    private static TitleBlockResult Extract(CadDocument doc, TchOverlay? overlay = null) =>
        TitleBlockExtractor.Extract(ArchInfoContext.Build(
            new DrawingSession("mem.dxf", doc, null, overlay), null, Rules()));

    // ===== Step 1 ①：只给图号/比例 → 其余字段空串 + 进 Missing =====

    [Fact]
    public void Extract_OnlyNumberAndScale_MissingFieldsAreEmptyAndListed()
    {
        var doc = FrameDoc();
        AddAttr(doc, "图号", "A20");
        AddAttr(doc, "比例", "1:50");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal("A20", f.DrawingNumber);
        Assert.Equal("1:50", f.Scale);
        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Equal(string.Empty, f.Date);
        Assert.Equal(string.Empty, f.Responsible);
        Assert.Equal(
            new[] { TitleBlockExtractor.FieldDrawingName, TitleBlockExtractor.FieldDate, TitleBlockExtractor.FieldResponsible },
            f.Missing);
        Assert.Equal(TitleBlockSource.FrameAttribute, f.Sources[TitleBlockExtractor.FieldDrawingNumber]);
        Assert.Equal(TitleBlockSource.FrameAttribute, f.Sources[TitleBlockExtractor.FieldScale]);
        Assert.Equal(TitleBlockSource.None, f.Sources[TitleBlockExtractor.FieldDrawingName]);
        Assert.Empty(f.Notes);
    }

    // ===== Tag 前缀归一（已知坑：图名_001..004）=====

    [Fact]
    public void Extract_SuffixedNameTags_ConcatenatedInSlotOrder()
    {
        var doc = FrameDoc();
        AddAttr(doc, "图名_002", "棚屋顶");
        AddAttr(doc, "图名_001", "一层平面图2#自助洗车");
        AddAttr(doc, "图号", "P05");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal("一层平面图2#自助洗车棚屋顶", f.DrawingName);
        Assert.Equal(TitleBlockSource.FrameAttribute, f.Sources[TitleBlockExtractor.FieldDrawingName]);
        Assert.DoesNotContain(TitleBlockExtractor.FieldDrawingName, f.Missing);
    }

    [Fact]
    public void Extract_SuffixedTagWithSuffixlessSibling_IsAmbiguous_NotGuessed()
    {
        // 同基名既有无后缀键又有带后缀键 → 歧义：不拼、不猜，空串 + 进 Missing + 披露
        var doc = FrameDoc();
        AddAttr(doc, "图名", "甲");
        AddAttr(doc, "图名_001", "乙");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Contains(f.Notes, n => n.Contains(TitleBlockExtractor.FieldDrawingName) && n.Contains("歧义"));
    }

    // ===== Step 1 ②：图名文字移出图签窗口 → 不得产出（隔离分支）=====

    [Fact]
    public void Extract_OverlayDrawingNameInsideTitleBlockRegion_ProducesName()
    {
        // 正向对照：同一夹具、同一文本，只改坐标 → 窗口内必产出（钉住负向用例不是被别的原因掩盖）
        var doc = FrameDoc();
        AddAttr(doc, "图号", "A20");
        var overlay = OverlayOf(DrawingName("H1", "DT-1 剖面图", 950, 30));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal("DT-1 剖面图", f.DrawingName);
        Assert.Equal(TitleBlockSource.OverlayText, f.Sources[TitleBlockExtractor.FieldDrawingName]);
    }

    [Fact]
    public void Extract_OverlayDrawingNameOutsideTitleBlockWindow_DoesNotProduceName()
    {
        // 负向：文本仍在图框内、仍是非空 TCH_DRAWINGNAME，但落在图签窗口外 → 不得产出。
        // 隔离分支：图号同源属性照常产出，证明不是「空集合提前返回」掩盖。
        var doc = FrameDoc();
        AddAttr(doc, "图号", "A20");
        var overlay = OverlayOf(DrawingName("H1", "DT-1 剖面图", 250, 400));

        var result = Extract(doc, overlay);
        var f = Assert.Single(result.Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Equal(TitleBlockSource.None, f.Sources[TitleBlockExtractor.FieldDrawingName]);
        // 隔离：提取器确实跑完并产出了别的字段
        Assert.Equal("A20", f.DrawingNumber);
        Assert.Equal(TitleBlockSource.FrameAttribute, f.Sources[TitleBlockExtractor.FieldDrawingNumber]);
    }

    [Fact]
    public void Extract_NoTitleBlockCluster_NoOverlayOrAdjacency()
    {
        // 无 titleBlock 实体簇 → 无区域证据 → overlay/邻接两路均 fail-closed（属性路不受影响）
        var doc = new CadDocument();
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        var ins = new Insert(frame) { InsertPoint = new XYZ(0, 0, 0) };
        ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "A20" });
        doc.Entities.Add(ins);
        var overlay = OverlayOf(DrawingName("H1", "DT-1 剖面图", 950, 30));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal("A20", f.DrawingNumber);
        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Contains(f.Notes, n => n.Contains("图签区域"));
    }

    // ===== Step 1 ③：判别力——图名/图号同类标签按标签区分，不互相顶替 =====

    [Fact]
    public void Extract_Adjacency_NameAndNumberLabels_NotInterchanged()
    {
        var doc = FrameDoc();
        AddText(doc, BordLayer, 900, 40, "图  名");
        AddText(doc, BordLayer, 960, 40, "一层平面图");
        AddText(doc, BordLayer, 900, 20, "图  号");
        AddText(doc, BordLayer, 960, 20, "A20");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal("一层平面图", f.DrawingName);
        Assert.Equal("A20", f.DrawingNumber);
        Assert.Equal(TitleBlockSource.LabelAdjacency, f.Sources[TitleBlockExtractor.FieldDrawingName]);
        Assert.Equal(TitleBlockSource.LabelAdjacency, f.Sources[TitleBlockExtractor.FieldDrawingNumber]);
    }

    [Fact]
    public void Extract_Adjacency_OnlyNumberLabel_NameStaysEmpty()
    {
        // 只有图号标签-值 → 图名不得被图号的值顶替
        var doc = FrameDoc();
        AddText(doc, BordLayer, 900, 40, "图  号");
        AddText(doc, BordLayer, 960, 40, "A20");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal("A20", f.DrawingNumber);
        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
    }

    [Fact]
    public void Extract_Adjacency_LabelOnlyWithoutValue_YieldsNothing()
    {
        var doc = FrameDoc();
        AddText(doc, BordLayer, 900, 40, "图  名");
        AddText(doc, BordLayer, 960, 40, "比  例"); // 右侧只有另一个标签 → 不得当值

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Equal(string.Empty, f.Scale);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Contains(TitleBlockExtractor.FieldScale, f.Missing);
    }

    // ===== 来源优先级 / 降级 / 歧义 / 占位符 =====

    [Fact]
    public void Extract_EmptyAttributeValue_FallsThroughToOverlay()
    {
        // 属性值为空串 = 该来源无值 → 落到 overlay（不是「有键就当有值」）
        var doc = FrameDoc();
        AddAttr(doc, "图名_001", "   ");
        var overlay = OverlayOf(DrawingName("H1", "总平面图", 950, 30));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal("总平面图", f.DrawingName);
        Assert.Equal(TitleBlockSource.OverlayText, f.Sources[TitleBlockExtractor.FieldDrawingName]);
    }

    [Fact]
    public void Extract_AttributeBeatsOverlay()
    {
        var doc = FrameDoc();
        AddAttr(doc, "图名", "属性图名");
        var overlay = OverlayOf(DrawingName("H1", "overlay 图名", 950, 30));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal("属性图名", f.DrawingName);
        Assert.Equal(TitleBlockSource.FrameAttribute, f.Sources[TitleBlockExtractor.FieldDrawingName]);
    }

    [Fact]
    public void Extract_MultipleDistinctOverlayNames_Ambiguous_EmptyWithNote()
    {
        var doc = FrameDoc();
        var overlay = OverlayOf(
            DrawingName("H1", "一层平面图", 950, 30),
            DrawingName("H2", "屋顶平面图", 940, 20));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Contains(f.Notes, n => n.Contains("歧义"));
    }

    [Fact]
    public void Extract_PlaceholderValue_Rejected()
    {
        var doc = FrameDoc();
        AddText(doc, BordLayer, 900, 40, "图  名");
        AddText(doc, BordLayer, 960, 40, "TBD");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
    }

    [Fact]
    public void Extract_SessionOverlayWiring_PassthroughWithoutExplicitParam()
    {
        // 接线：会话 overlay 文本须自动进 ArchInfoContext.TchOverlayTexts（无需调用方显式传参）
        var doc = FrameDoc();
        var session = new DrawingSession("mem.dxf", doc, null,
            OverlayOf(DrawingName("H1", "卫生间1-2大样图", 950, 30)));

        var ctx = ArchInfoContext.Build(session, null, Rules());
        Assert.Single(ctx.TchOverlayTexts);

        var f = Assert.Single(TitleBlockExtractor.Extract(ctx).Sheets);
        Assert.Equal("卫生间1-2大样图", f.DrawingName);
    }

    [Fact]
    public void Extract_LayoutSheetsSkipped_DisclosedInWarnings()
    {
        var doc = FrameDoc();
        AddAttr(doc, "图号", "A20");
        var layout = new Layout("布局1");
        doc.Layouts.Add(layout);
        layout.AddViewport(new Viewport
        {
            Center = new XYZ(500, 350, 0),
            Width = 1000,
            Height = 700,
            ViewTarget = new XYZ(0, 0, 0),
            ViewHeight = 200,
        });

        var result = Extract(doc);

        Assert.Single(result.Sheets);
        Assert.All(result.Sheets, s => Assert.Equal("A20", s.DrawingNumber));
        Assert.Contains(result.Warnings, w => w.Contains("布局"));
    }

    [Fact]
    public void Extract_NoFrameSingleSheet_AllFiveFieldsMissing()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 10, 0) });
        // 无图框 → S0 单幅面（仍属模型幅面），五字段全缺而非不产出幅面
        var result = Extract(doc);
        var f = Assert.Single(result.Sheets);
        Assert.Equal(5, f.Missing.Count);
        Assert.Equal(string.Empty, f.DrawingName);
    }

    // ===== I1/I2：邻近图框文本不得被吞（两图框夹具）=====

    /// <summary>
    /// 两图框夹具（I1/I2 负向用）。
    /// 幅面 A：1000×700 块、插入点 (0,100) → 世界 bounds [0,1000]×[100,800]；
    ///   图签簇两条 0-0-BORD 水平边线在 y=100 / y=250、x∈[880,1000] → 区域 R=[880,1000]×[100,250]。
    /// 幅面 B：块几何 x∈[0,60]、y∈[150,200]，插入点 (900,0) → 世界 bounds [900,960]×[150,200]。
    /// SheetRegistryBuilder 按 (InsertPoint.Y, X) 排序 → B(Y=0) 在 A(Y=100) 之前，
    /// 故 SheetIdForPoint 对同时落在两者 bounds 内的点返回 **B**（FirstOrDefault）。
    /// B 的 bounds 刻意不覆盖 A 的簇线（y=100 / y=250），保证 A 的簇仍归属 A。
    /// </summary>
    private static CadDocument TwoFrameDoc()
    {
        var doc = new CadDocument();
        doc.Layers.Add(new Layer(BordLayer));
        var bord = doc.Layers.First(l => l.Name == BordLayer);

        var frameA = new BlockRecord("院标准图框_A0");
        frameA.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frameA.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frameA.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frameA.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frameA);
        var insA = new Insert(frameA) { InsertPoint = new XYZ(0, 100, 0) };
        insA.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "A20" });
        doc.Entities.Add(insA);
        doc.Entities.Add(new Line { StartPoint = new XYZ(880, 100, 0), EndPoint = new XYZ(1000, 100, 0), Layer = bord });
        doc.Entities.Add(new Line { StartPoint = new XYZ(880, 250, 0), EndPoint = new XYZ(1000, 250, 0), Layer = bord });

        var frameB = new BlockRecord("院标准图框_B");
        frameB.Entities.Add(new Line { StartPoint = new XYZ(0, 150, 0), EndPoint = new XYZ(60, 150, 0) });
        frameB.Entities.Add(new Line { StartPoint = new XYZ(60, 150, 0), EndPoint = new XYZ(60, 200, 0) });
        frameB.Entities.Add(new Line { StartPoint = new XYZ(60, 200, 0), EndPoint = new XYZ(0, 200, 0) });
        frameB.Entities.Add(new Line { StartPoint = new XYZ(0, 200, 0), EndPoint = new XYZ(0, 150, 0) });
        doc.BlockRecords.Add(frameB);
        var insB = new Insert(frameB) { InsertPoint = new XYZ(900, 0, 0) };
        insB.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "B01" });
        doc.Entities.Add(insB);
        return doc;
    }

    private static TitleBlockFields SheetByNumber(TitleBlockResult r, string number) =>
        r.Sheets.Single(f => f.DrawingNumber == number);

    [Fact]
    public void Extract_TwoFrames_NeighbourValueInRegion_NotSwallowedByAdjacency()
    {
        // I1 负向：幅面 B 的值文字落在幅面 A 的图签区域 R 内（几何上「同行右侧」），
        // 但归属 B（SheetIdForPoint）→ A 的图名不得取它。
        // 隔离：A 的标签文字（890,180）归属 A、B 的值文字（950,180）归属 B；
        //      断言 A 的图号仍从属性产出，证明不是「空集合提前返回」掩盖。
        var doc = TwoFrameDoc();
        AddText(doc, BordLayer, 890, 180, "图  名");   // 归属 A（不在 B bounds 内）
        AddText(doc, BordLayer, 950, 180, "隔壁图名"); // 归属 B（在 B bounds [900,960]×[150,200] 内）

        var r = Extract(doc);
        Assert.Equal(2, r.Sheets.Count);
        var a = SheetByNumber(r, "A20");

        Assert.Equal(string.Empty, a.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, a.Missing);
        Assert.Equal(TitleBlockSource.None, a.Sources[TitleBlockExtractor.FieldDrawingName]);
        // 隔离：提取器确实跑完并产出了别的字段
        Assert.Equal(TitleBlockSource.FrameAttribute, a.Sources[TitleBlockExtractor.FieldDrawingNumber]);
    }

    [Fact]
    public void Extract_TwoFrames_ForeignOverlayInRegion_NotAttributed()
    {
        // I2 负向：别幅（B）的 TCH_DRAWINGNAME 落进 A 的图签区域 R → 不得归属 A。
        var doc = TwoFrameDoc();
        var overlay = OverlayOf(DrawingName("H1", "隔壁图名", 950, 180));

        var r = Extract(doc, overlay);
        Assert.Equal(2, r.Sheets.Count);
        var a = SheetByNumber(r, "A20");

        Assert.Equal(string.Empty, a.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, a.Missing);
        Assert.Equal(TitleBlockSource.None, a.Sources[TitleBlockExtractor.FieldDrawingName]);
        // 不静默：披露区域内存在未归属本幅的 overlay 文本
        Assert.Contains(a.Notes, n => n.Contains("overlay") && n.Contains("归属"));
        // 隔离
        Assert.Equal(TitleBlockSource.FrameAttribute, a.Sources[TitleBlockExtractor.FieldDrawingNumber]);
    }

    [Fact]
    public void Extract_TwoFrames_OwnOverlayInRegion_StillProduced()
    {
        // I1/I2 正向对照：同一两图框夹具，overlay 落点归属 A（不在 B bounds 内）→ 照常产出。
        var doc = TwoFrameDoc();
        var overlay = OverlayOf(DrawingName("H1", "一层平面图", 890, 180));

        var r = Extract(doc, overlay);
        var a = SheetByNumber(r, "A20");

        Assert.Equal("一层平面图", a.DrawingName);
        Assert.Equal(TitleBlockSource.OverlayText, a.Sources[TitleBlockExtractor.FieldDrawingName]);
    }

    // ===== I3：titleBlock 层同时承载整框边线 → 整框尺度实体排除出簇 C（真 fail-closed）=====

    /// <summary>
    /// 图框整框边线放在 titleBlock 路由层（0-0-BORD）的夹具；可选真实图签簇。
    /// 边线以**带中间顶点的闭合多段线**绘制（圆角/折线边框的常见画法）：顶点 (0,0)→(500,0)→(1000,0)
    /// →(1000,240)→(1000,700)→(0,700)。落在窗口 W（x∈[500,1000]、y∈[0, 0.35×700=245) 内的顶点为
    /// (500,0)/(1000,0)/(1000,240) → 若不排除整框尺度实体，簇 bbox 被撑到 [500,1000]×[0,240]
    /// （边界②的 fail-open 形态：窗口内任意正文文本都可能被当成图签）。
    /// </summary>
    private static CadDocument BorderOnTitleBlockLayerDoc(bool withCluster)
    {
        var doc = new CadDocument();
        doc.Layers.Add(new Layer(BordLayer));
        var bord = doc.Layers.First(l => l.Name == BordLayer);
        var frame = new BlockRecord("院标准图框_A0");
        var border = new LwPolyline { Layer = bord, IsClosed = true };
        foreach (var (x, y) in new[] { (0.0, 0.0), (500.0, 0.0), (1000.0, 0.0), (1000.0, 240.0), (1000.0, 700.0), (0.0, 700.0) })
            border.Vertices.Add(new LwPolyline.Vertex(x, y));
        frame.Entities.Add(border);
        doc.BlockRecords.Add(frame);
        var ins = new Insert(frame) { InsertPoint = new XYZ(0, 0, 0) };
        ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "A20" });
        doc.Entities.Add(ins);
        if (withCluster)
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(880, 0, 0), EndPoint = new XYZ(1000, 0, 0), Layer = bord });
            doc.Entities.Add(new Line { StartPoint = new XYZ(880, 60, 0), EndPoint = new XYZ(1000, 60, 0), Layer = bord });
        }
        return doc;
    }

    [Fact]
    public void Extract_FrameBorderOnTitleBlockLayer_NoGenuineCluster_FailClosed()
    {
        // 边界②：整框边线在 titleBlock 层且无真实图签簇 → 整框尺度实体被排除出簇 C → 无区域证据
        // → overlay/邻接两路整体不产出（不得退化成「窗口 W 内任意文本都算图签」）。
        // 隔离：落在窗口 W 内（x∈[500,1000]、y∈[0,245]）的 TCH_DRAWINGNAME 不得被采信；
        //      图号仍从属性产出，证明不是空集合提前返回。
        var doc = BorderOnTitleBlockLayerDoc(withCluster: false);
        var overlay = OverlayOf(DrawingName("H1", "正文里的图名", 600, 150));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Equal(TitleBlockSource.None, f.Sources[TitleBlockExtractor.FieldDrawingName]);
        Assert.Contains(f.Notes, n => n.Contains("图签区域"));
        Assert.Equal("A20", f.DrawingNumber);
    }

    [Fact]
    public void Extract_FrameBorderOnTitleBlockLayer_GenuineClusterTightensRegion()
    {
        // 边界②正向对照：整框边线在 titleBlock 层，但另有真实图签簇（x∈[880,1000]、y∈[0,60]）
        // → R 收紧到簇 bbox，落在簇外的窗口内文本不得被采信。
        var doc = BorderOnTitleBlockLayerDoc(withCluster: true);
        var overlay = OverlayOf(DrawingName("H1", "正文里的图名", 600, 150));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Equal("A20", f.DrawingNumber);
    }

    [Fact]
    public void Extract_FrameBorderOnTitleBlockLayer_InsideGenuineCluster_Produced()
    {
        // 边界②正向：落在真实簇内（950,30）的 overlay 照常产出（证明簇未被整框边线撑爆）。
        var doc = BorderOnTitleBlockLayerDoc(withCluster: true);
        var overlay = OverlayOf(DrawingName("H1", "DT-1 剖面图", 950, 30));

        var f = Assert.Single(Extract(doc, overlay).Sheets);

        Assert.Equal("DT-1 剖面图", f.DrawingName);
        Assert.Equal(TitleBlockSource.OverlayText, f.Sources[TitleBlockExtractor.FieldDrawingName]);
    }

    // ===== I4：拼接必须披露；裸数字序号兄弟键（不同人）不得合并 =====

    [Fact]
    public void Extract_BareDigitSiblingLabels_NotConcatenated_AmbiguousWithNote()
    {
        // 标本 arch-s1 真模式：项目负责人=柴铁峰 / 项目负责人2=程亚磊 / 项目负责人3=""
        // —— **不同的人，不是续行**。落到字段标签上（设计人 ∈ 责任者词典）：
        // 不得拼接成「柴铁峰程亚磊」，也不得静默丢掉一个 → 歧义 fail-closed + Note。
        var doc = FrameDoc();
        AddAttr(doc, "设计人", "柴铁峰");
        AddAttr(doc, "设计人2", "程亚磊");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal(string.Empty, f.Responsible);
        Assert.Contains(TitleBlockExtractor.FieldResponsible, f.Missing);
        Assert.Contains(f.Notes, n => n.Contains(TitleBlockExtractor.FieldResponsible) && n.Contains("歧义"));
    }

    [Fact]
    public void Extract_MultiSlotConcatenation_DisclosedInNotes()
    {
        // I4①：多槽位拼接的事实必须进 Notes（不得与「原始值」不可区分）。
        var doc = FrameDoc();
        AddAttr(doc, "图名_002", "棚屋顶");
        AddAttr(doc, "图名_001", "一层平面图2#自助洗车");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal("一层平面图2#自助洗车棚屋顶", f.DrawingName);
        Assert.Contains(f.Notes, n => n.Contains("由 2 个槽位拼成"));
    }

    [Fact]
    public void Extract_SingleSlotValue_NoConcatenationNote()
    {
        // 单槽位 → 不写拼接 Note（Note 只在真的拼了多个槽位时出现）。
        var doc = FrameDoc();
        AddAttr(doc, "图名_001", "一层平面图");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal("一层平面图", f.DrawingName);
        Assert.DoesNotContain(f.Notes, n => n.Contains("槽位拼成"));
    }

    // ===== I5：重复 Tag 属性必须可见（提取器直读 Insert.Attributes）→ 歧义 fail-closed =====

    [Fact]
    public void Extract_DuplicateSameTagAttributes_AmbiguousWithNote()
    {
        // I5：SheetRegistryBuilder:128 的 TitleAttributes 是同 Tag 后值覆盖（字典），
        // 提取器若只读它就永远看不到重复 Tag（静默丢一个值）。
        // 提取器必须直读 Insert.Attributes → 重复 Tag → 歧义 fail-closed + Note。
        var doc = FrameDoc();
        AddAttr(doc, "图名_001", "甲");
        AddAttr(doc, "图名_001", "乙");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Contains(f.Notes, n => n.Contains(TitleBlockExtractor.FieldDrawingName) && n.Contains("歧义"));
    }

    [Fact]
    public void Extract_DuplicateSuffixlessTagAttributes_AmbiguousWithNote()
    {
        // I5 同源：无后缀 Tag 重复也必须可见（不是后值覆盖静默丢值）。
        var doc = FrameDoc();
        AddAttr(doc, "图号", "A20");
        AddAttr(doc, "图号", "B01");

        var f = Assert.Single(Extract(doc).Sheets);

        Assert.Equal(string.Empty, f.DrawingNumber);
        Assert.Contains(TitleBlockExtractor.FieldDrawingNumber, f.Missing);
        Assert.Contains(f.Notes, n => n.Contains(TitleBlockExtractor.FieldDrawingNumber) && n.Contains("歧义"));
    }

    // ===== 标本对照（5 标本；缺席 Skip）=====

    private static TitleBlockResult SpecimenResult(string path)
    {
        using var reader = new ACadSharp.IO.DwgReader(path);
        var doc = reader.Read();
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return TitleBlockExtractor.Extract(ArchInfoContext.Build(
            new DrawingSession(path, doc, null, overlay), null, ArchRuleLoader.LoadDefault()));
    }

    [SkippableFact]
    public void ArchS1_Specimen_TitleBlockFieldsMatchLiteralValues()
    {
        string? path = Tarch.TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var r = SpecimenResult(path!);

        Assert.Equal(16, r.Sheets.Count);
        Assert.All(r.Sheets, f =>
        {
            Assert.Equal("2024.10", f.Date);
            Assert.Equal("孙天舒", f.Responsible);
            Assert.Equal(TitleBlockSource.FrameAttribute, f.Sources[TitleBlockExtractor.FieldResponsible]);
            // 标本属性 比例 恒为空串；TCH_DRAWINGINDEX 是索引符号（不在图签区）→ 不得臆造
            Assert.Equal(string.Empty, f.Scale);
            Assert.Contains(TitleBlockExtractor.FieldScale, f.Missing);
            Assert.NotEqual(string.Empty, f.DrawingNumber);
            Assert.NotEqual(string.Empty, f.DrawingName);
        });

        TitleBlockFields n01 = r.Sheets.Single(f => f.DrawingNumber == "N01");
        Assert.Equal("图纸目录", n01.DrawingName);
        TitleBlockFields l01 = r.Sheets.Single(f => f.DrawingNumber == "L01");
        Assert.Equal("楼电梯大样图一", l01.DrawingName);
        TitleBlockFields e03 = r.Sheets.Single(f => f.DrawingNumber == "E03");
        Assert.Equal(
            "2#自助洗车棚2-1轴~2-7轴立面图2#自助洗车棚2-7轴~2-1轴立面图"
            + "2#自助洗车棚2-A轴~2-B轴立面图2#自助洗车棚2-B轴~2-A轴立面图3-3剖面图",
            e03.DrawingName);
    }

    [SkippableFact]
    public void ArchS2_Specimen_TitleBlockFieldsMatchLiteralValues()
    {
        string? path = Tarch.TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var f = Assert.Single(SpecimenResult(path!).Sheets);

        Assert.Equal("P00", f.DrawingNumber);
        Assert.Equal("2024.09", f.Date);
        Assert.Equal("刘明明", f.Responsible);
        // 属性 图名/比例 均为空串；唯一 TCH_DRAWINGNAME 落在 fx=0.410/fy=0.283（图签窗口外）→ 不得产出
        Assert.Equal(string.Empty, f.DrawingName);
        Assert.Equal(string.Empty, f.Scale);
        Assert.Contains(TitleBlockExtractor.FieldDrawingName, f.Missing);
        Assert.Contains(TitleBlockExtractor.FieldScale, f.Missing);
    }

    [SkippableFact]
    public void ArchS3_Specimen_TitleBlockFieldsMatchLiteralValues()
    {
        string? path = Tarch.TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var r = SpecimenResult(path!);

        Assert.Equal(7, r.Sheets.Count);
        Assert.All(r.Sheets, f =>
        {
            Assert.Equal("2024.10", f.Date);
            Assert.Equal("刘明明", f.Responsible);
            Assert.Equal(string.Empty, f.DrawingNumber);   // 属性 图号 恒空
            Assert.Equal(string.Empty, f.DrawingName);     // 属性 图名 恒空
            Assert.Equal(string.Empty, f.Scale);
        });
    }

    [SkippableFact]
    public void ElecSpecimens_NoFrame_AllFieldsMissingNotFabricated()
    {
        var zero = new (string? Path, string Label)[]
        {
            (Tarch.TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (Tarch.TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "elec 标本不在场");
        foreach (var (path, label) in zero)
        {
            var r = SpecimenResult(path!);
            Assert.NotEmpty(r.Sheets);
            Assert.All(r.Sheets, f =>
            {
                Assert.Equal(5, f.Missing.Count);          // 无图框属性 → 五字段全缺
                Assert.Equal(string.Empty, f.DrawingName);
                Assert.Equal(string.Empty, f.DrawingNumber);
                Assert.Equal(string.Empty, f.Scale);
                Assert.Equal(string.Empty, f.Date);
                Assert.Equal(string.Empty, f.Responsible);
            });
        }
    }
}
