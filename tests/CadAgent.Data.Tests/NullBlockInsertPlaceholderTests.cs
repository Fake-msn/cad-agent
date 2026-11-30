using System.Reflection;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadAgent.Data.Semantic;
using CadAgent.Data.Sheets;
using CadAgent.Data.Vision;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3b Task 8：B 类悬空块引用 Insert（Block==null，DwgReader 产出形态）的**占位保留**钉测。
/// 语料证据（roundtrip-corpus.md 附录）：design/16#3.7.dwg E|607586/677511/712427/712428（layer 0）、
/// structure/15#_t3.dwg E|572214/793114（layer DIM）共 6 个 null-Block Insert 被 DxfWriter
/// 静默弃写（6/6 在写出件=no）——工作副本二开即少实体，且 15#_t3 census=0（Green）仍丢。
/// 用户裁定修复方向（spec §13.5）：写出**占位实体保留句柄**——把悬空 Insert 挂到空块记录
/// <see cref="DrawingSession.NullBlockPlaceholderName"/>，让 writer 有块可指、整条写出；
/// 拒写方案未选。探针先行钉可行性（句柄/图层/插入点/缩放/旋转跨写出读回逐字段等值）。
/// </summary>
[Collection("ACadSharp IO")]
public class NullBlockInsertPlaceholderTests
{
    /// <summary>
    /// Task8 Step1 探针（可行性，非修复依赖）：ACadSharp 3.8.35 的 Insert.Block 只有
    /// 非公共 setter（DxfWriterFidelityProbeTests 钉住「不可公开构造 null-Block Insert」）→
    /// 挂占位块记录必须经反射写 set_Block。若 set_Block 不存在，占位保留不可行（本方法抛，
    /// 探针红即 BLOCKED 证据）。
    /// </summary>
    internal static void SetBlockInternal(Insert insert, BlockRecord block)
    {
        MethodInfo? setter = typeof(Insert).GetProperty(nameof(Insert.Block))!
            .GetSetMethod(nonPublic: true);
        Assert.NotNull(setter); // BLOCKED 判据：无 setter → 占位保留不可行
        setter!.Invoke(insert, new object?[] { block });
    }

    /// <summary>
    /// 语料 B 类形态的内存等价构造：注册块→new Insert(block)→反射清 Block。
    /// （DXF 文本注入悬空 INSERT 的对照路径见 DanglingInsert_FromSyntheticDxf_BlockIsNull——
    /// 两条路径产出的 Insert 与 DwgReader 悬空引用同态：Block==null、其余字段正常。）
    /// </summary>
    internal static Insert MakeNullBlockInsert(string layer, XYZ point, double rotRadians,
        double xScale = 1, double yScale = 1, double zScale = 1)
    {
        var tmpBlock = new BlockRecord("CADAGENT$PROBE_TMP");
        var ins = new Insert(tmpBlock)
        {
            Layer = new Layer(layer),
            InsertPoint = point,
            Rotation = rotRadians,
            XScale = xScale,
            YScale = yScale,
            ZScale = zScale,
        };
        SetBlockInternal(ins, null!);
        Assert.Null(ins.Block);
        return ins;
    }

    [Fact]
    public void Probe_SyntheticDanglingInsert_ReadBack_HasNullBlock()
    {
        // 合成 DXF 文本注入引用不存在块名的 INSERT → DxfReader 读回即语料同态（Block==null）。
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        string path = WriteTempDxfWithDanglingInsert(doc, handleHex: "9F5A1", layer: "DIM",
            x: 123.5, y: -45.25, degrees: 12.5, sx: 2, sy: 3, sz: 1);
        try
        {
            using var reader = new DxfReader(path);
            var back = reader.Read();
            Insert ins = Assert.Single(back.Entities.OfType<Insert>());
            Assert.Null(ins.Block); // B 类形态复现（语料判据 insert.Block?.Name 空）
            Assert.Equal("DIM", ins.Layer?.Name);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Probe_NullBlockInsert_WriterDrops_WithoutPlaceholder()
    {
        // B 类机制在合成件上的孤立钉：null-Block Insert 经 DxfWriter 整条不写出（无异常）。
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        var ins = MakeNullBlockInsert("DIM", new XYZ(123.5, -45.25, 0), 0.218);
        doc.Entities.Add(ins);
        string handleHex = ((long)ins.Handle).ToString("X");
        string written = WriteDxfText(doc);
        Assert.False(RecordInDxf(written, handleHex, "INSERT"));
    }

    [Fact]
    public void Probe_PlaceholderAttached_WriterKeepsEntity_HandleAndFieldsPreserved()
    {
        // Step1 可行性探针核心：挂 CADAGENT$NULLBLOCK 占位块记录 → DxfWriter 写出 →
        // DxfReader 读回：实体存活、**句柄字符串逐字保持**、图层/插入点/缩放/旋转等值、块名=占位名。
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        var ins = MakeNullBlockInsert("DIM", new XYZ(123.5, -45.25, 0),
            12.5 * Math.PI / 180.0, xScale: 2, yScale: 3);
        doc.Entities.Add(ins);
        string handleBefore = ins.Handle.ToString(); // ACadSharp Handle.ToString()=十进制

        var placeholder = new BlockRecord(DrawingSession.NullBlockPlaceholderName);
        doc.BlockRecords.Add(placeholder);
        SetBlockInternal(ins, placeholder);

        string written = WriteDxfText(doc);
        Assert.True(RecordInDxf(written, ((long)ins.Handle).ToString("X"), "INSERT"),
            "挂占位后 INSERT 必须被写出（B 类丢弃已闭合）");

        using var rs = new MemoryStream(Encoding.UTF8.GetBytes(written));
        using var reader = new DxfReader(rs);
        var back = reader.Read();
        Insert reread = Assert.Single(back.Entities.OfType<Insert>());
        Assert.Equal(handleBefore, reread.Handle.ToString()); // 句柄保持（占位不触发重编号）
        Assert.Equal("DIM", reread.Layer?.Name);
        Assert.Equal(123.5, reread.InsertPoint.X, 9);
        Assert.Equal(-45.25, reread.InsertPoint.Y, 9);
        Assert.Equal(2, reread.XScale, 9);
        Assert.Equal(3, reread.YScale, 9);
        Assert.Equal(1, reread.ZScale, 9);
        Assert.Equal(12.5 * Math.PI / 180.0, reread.Rotation, 9); // 度↔弧往返仅文本精度差，远小于语料 A 类量级
        Assert.Equal(DrawingSession.NullBlockPlaceholderName, reread.Block?.Name);
    }

    // ---------- Step 2 RED：会话往返保真（修复前必红） ----------

    [Fact]
    public void Session_NullBlockInsert_SurvivesSaveWorkingReload()
    {
        // 语料 B 类钉测（16#3.7/15#_t3 的内存等价最小形）：含悬空 Insert 的会话
        // SaveWorking→Reload 后实体不丢、句柄不变、块名转为占位名、计数披露正确。
        string path = DanglingDxfPath();
        try
        {
            var session = DrawingSession.Load(path);
            int before = session.Doc.Entities.Count; // Line + Line + 悬空 Insert = 3
            Assert.Equal(2, before);
            Assert.Equal("9F5A1", ((long)session.Doc.Entities.OfType<Insert>().Single().Handle)
                .ToString("X", System.Globalization.CultureInfo.InvariantCulture));

            session.SaveWorking();
            session.Reload();

            Assert.Equal(before, session.Doc.Entities.Count); // RED 修复前：2→1（writer 弃写）
            Insert reread = Assert.Single(session.Doc.Entities.OfType<Insert>());
            Assert.Equal("9F5A1", ((long)reread.Handle).ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal("DIM", reread.Layer?.Name);
            Assert.Equal(123.5, reread.InsertPoint.X, 9);
            Assert.Equal(1, reread.XScale, 9);
            Assert.Equal(0, reread.Rotation, 9); // 旋转 0：避开 A 类 1-ULP 漂移域（Task 9 管）
            Assert.Equal(DrawingSession.NullBlockPlaceholderName, reread.Block?.Name);
            Assert.Equal(1, session.DanglingInsertCount); // 二开（working 已含占位引用）仍披露
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Session_NullBlockInsert_CaptureRestoreRoundTrip_KeepsEntity()
    {
        // 步级 undo（CaptureState/RestoreState，内存 DXF 通道）同样不得丢悬空 Insert。
        string path = DanglingDxfPath();
        try
        {
            var session = DrawingSession.Load(path);
            byte[] state = session.CaptureState();
            session.Reload(); // 先制造差异（修复前丢实体），再走 undo 恢复
            session.RestoreState(state);
            Assert.Equal(2, session.Doc.Entities.Count);
            Assert.NotNull(session.Doc.Entities.OfType<Insert>().SingleOrDefault());
            Assert.Equal(1, session.DanglingInsertCount);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Session_NullBlockPlaceholder_PreservesHashAcrossSaveReload()
    {
        // 占位保留不得被读成内容变更：悬空→占位是保真动作，同图 SaveWorking→Reload
        // 前后 ComputeHash 必须相等（E| 块名段占位归一 + B| 按名排除钉死）。
        string path = DanglingDxfPath();
        try
        {
            var session = DrawingSession.Load(path);
            string before = session.ComputeHash();
            session.SaveWorking();
            session.Reload();
            Assert.Equal(before, session.ComputeHash());
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Session_NoDanglingInsert_CountZero_StatusDisclosureHidden()
    {
        // 干净文档：计数 0（披露隐藏）且 SaveWorking 不注入占位块记录（行为零变化）。
        string path = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) }));
        try
        {
            var session = DrawingSession.Load(path);
            Assert.Equal(0, session.DanglingInsertCount);
            session.SaveWorking();
            Assert.Equal(0, session.DanglingInsertCount);
            Assert.DoesNotContain(session.Doc.BlockRecords,
                b => b.Name == DrawingSession.NullBlockPlaceholderName);
            session.Reload();
            Assert.Equal(0, session.DanglingInsertCount);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Session_ModelPaperAndUserBlockDanglingInserts_PlaceholderRoundTripIsHashNeutral()
    {
        // E| 之外再钉 P|/B|：三空间悬空 Insert 都转为占位引用，但保存前后全空间哈希必须不变。
        var doc = new CadDocument();
        doc.Entities.Add(MakeNullBlockInsert("DIM", new XYZ(1, 2, 0), 0));
        var userBlock = new BlockRecord("HOSTBLK");
        doc.BlockRecords.Add(userBlock);
        userBlock.Entities.Add(MakeNullBlockInsert("0", new XYZ(3, 4, 0), 0));
        var layout = new Layout("布局1");
        doc.Layouts.Add(layout);
        layout.AssociatedBlock.Entities.Add(MakeNullBlockInsert("0", new XYZ(5, 6, 0), 0));
        string path = DxfFixture.WriteTempDxf(doc);
        try
        {
            var session = new DrawingSession(path, doc);
            Assert.Equal(3, session.Doc.Entities.OfType<Insert>().Count(i => i.Block is null)
                + userBlock.Entities.OfType<Insert>().Count(i => i.Block is null)
                + layout.AssociatedBlock.Entities.OfType<Insert>().Count(i => i.Block is null));
            string before = session.ComputeHash();

            session.SaveWorking();
            session.Reload();

            Assert.Equal(before, session.ComputeHash());
            Assert.Equal(3, session.DanglingInsertCount);
            Assert.Equal(3, session.Doc.Entities.OfType<Insert>().Count() + userBlockReferences(session));
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Session_PaperAndBlockDanglingInserts_AllProtected()
    {
        // 三空间全覆盖：模型 E / 纸面 P（布局关联块）/ 非布局用户块 B 内的悬空 Insert
        // 都要挂占位（扫描面与哈希口径同源）。
        var doc = new CadDocument();
        doc.Entities.Add(MakeNullBlockInsert("DIM", new XYZ(1, 2, 0), 0));
        var userBlock = new BlockRecord("HOSTBLK");
        doc.BlockRecords.Add(userBlock);
        userBlock.Entities.Add(MakeNullBlockInsert("0", new XYZ(3, 4, 0), 0));
        var layout = new Layout("布局1");
        doc.Layouts.Add(layout);
        layout.AssociatedBlock.Entities.Add(MakeNullBlockInsert("0", new XYZ(5, 6, 0), 0));
        string path = DxfFixture.WriteTempDxf(doc); // 基线文件（writer 丢悬空无妨，SaveWorking 覆写）
        try
        {
            var session = new DrawingSession(path, doc); // 内部构造：不经 Load 物化
            session.SaveWorking(); // 修复前：3 个悬空全被 writer 弃写
            session.Reload();
            int dangling = session.Doc.Entities.OfType<Insert>().Count()
                + userBlockReferences(session);
            Assert.Equal(3, dangling); // 模型 1 + 纸面 1 + 用户块 1 全部存活
            Assert.Equal(3, session.DanglingInsertCount);
        }
        finally { TryDelete(path); }
    }

    /// <summary>Reload 后纸面布局关联块 + 非布局块记录中的 Insert 计数（模型层除外）。</summary>
    private static int userBlockReferences(DrawingSession s)
    {
        int n = 0;
        foreach (var layout in s.Doc.Layouts)
            if (layout.IsPaperSpace && layout.AssociatedBlock is not null)
                n += layout.AssociatedBlock.Entities.OfType<Insert>().Count();
        n += s.Doc.BlockRecords.Where(b => b.Layout is null)
            .Sum(b => b.Entities.OfType<Insert>().Count());
        return n;
    }

    [Fact]
    public void ConsumerPipeline_PlaceholderInsertAttribute_EvidenceAndVisionGroundTruthUseQuestionMark()
    {
        var doc = new CadDocument();
        var frame = new BlockRecord("FRAME");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        var frameInsert = new Insert(frame);
        frameInsert.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "E-01" });
        doc.Entities.Add(frameInsert);
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(500, 650, 0), Value = "一层照明平面图", Height = 30 });
        var dangling = MakeNullBlockInsert("EQUIP-照明", new XYZ(100, 100, 0), 0);
        dangling.Attributes.Add(new AttributeEntity { Tag = "A", Value = "深照型灯" });
        doc.Entities.Add(dangling);
        string path = DxfFixture.WriteTempDxf(doc); // writer 会丢悬空项；会话从原始 doc 起步，SaveWorking 必须占位保留
        try
        {
            var session = new DrawingSession(path, doc);
            Assert.Null(session.Doc.Entities.OfType<Insert>().Single(i => i.Layer?.Name == "EQUIP-照明").Block);
            AssertConsumerEvidence(session.Doc);
            session.SaveWorking();
            session.Reload();
            AssertConsumerEvidence(session.Doc);
        }
        finally { TryDelete(path); }
    }

    private static void AssertConsumerEvidence(CadDocument doc)
    {
        var sheets = SheetRegistryBuilder.Build(doc);
        var overlay = new CadAgent.Core.SemanticOverlay();
        BlockAttributeSeeder.Seed(doc, overlay, sheets);
        var annotation = Assert.Single(overlay.Annotations);
        Assert.Contains("(块 ?)", annotation.Evidence);
        Assert.DoesNotContain(DrawingSession.NullBlockPlaceholderName, annotation.Evidence, StringComparison.Ordinal);

        var walked = BlockWalker.Walk(doc, sheets).ToList();
        var vision = new CadAgent.Data.Vision.VisionReadResult(new[]
        {
            new CadAgent.Data.Vision.VisionClaim("深照型灯", "tile-1", 0.8),
        });
        var checkedResult = CadAgent.Data.Vision.VisionCrossChecker.Check(vision, overlay, walked, sheets[0].SheetId);
        var seeded = Assert.Single(checkedResult.Seeded);
        Assert.Contains("(块 ?)", seeded.Evidence);
        Assert.DoesNotContain(DrawingSession.NullBlockPlaceholderName, seeded.Evidence, StringComparison.Ordinal);
    }

    // ---------- helpers ----------

    /// <summary>含 1 Line + 1 悬空 INSERT（句柄 9F5A1，layer DIM，点 123.5/-45.25，旋转 0）的 DXF 路径。</summary>
    private static string DanglingDxfPath()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        return WriteTempDxfWithDanglingInsert(doc, handleHex: "9F5A1", layer: "DIM",
            x: 123.5, y: -45.25, degrees: 0, sx: 1, sy: 1, sz: 1);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
        try { File.Delete(path + ".working.dxf"); } catch (IOException) { }
    }

    /// <summary>写出 doc 后在 ENTITIES 段头注入悬空 INSERT（引用不存在的块名）。</summary>
    public static string WriteTempDxfWithDanglingInsert(CadDocument doc, string handleHex,
        string layer, double x, double y, double degrees, double sx, double sy, double sz)
    {
        string path = Path.Combine(Path.GetTempPath(),
            $"cadagent-t8-{Guid.NewGuid():N}.dxf");
        using (var fs = File.Create(path)) DxfWriter.Write(fs, doc);
        var lines = File.ReadAllLines(path).ToList();
        int entIdx = lines.FindIndex(l => l.Trim() == "ENTITIES");
        Assert.True(entIdx >= 0);
        lines.InsertRange(entIdx + 1, new[]
        {
            "  0", "INSERT", "  5", handleHex,
            "100", "AcDbEntity", "  8", layer,
            "100", "AcDbBlockReference",
            "  2", "CADAGENT$GHOST_MISSING",
            " 10", x.ToString(System.Globalization.CultureInfo.InvariantCulture),
            " 20", y.ToString(System.Globalization.CultureInfo.InvariantCulture),
            " 30", "0",
            " 41", sx.ToString(System.Globalization.CultureInfo.InvariantCulture),
            " 42", sy.ToString(System.Globalization.CultureInfo.InvariantCulture),
            " 43", sz.ToString(System.Globalization.CultureInfo.InvariantCulture),
            " 50", degrees.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        File.WriteAllLines(path, lines);
        return path;
    }

    private static string WriteDxfText(CadDocument doc)
    {
        using var ms = new MemoryStream();
        DxfWriter.Write(ms, doc);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>类型限定 group-0/group-5 记录配对探测（同 DxfRoundTripCorpusTests 判据，code/value 锚定）。</summary>
    private static bool RecordInDxf(string dxfText, string handleHex, string type)
    {
        string[] lines = dxfText.Split('\n');
        string currentType = "";
        int anchor = 0;
        while (anchor < lines.Length && lines[anchor].Trim().Length == 0) anchor++;
        for (int i = anchor; i + 1 < lines.Length; i += 2)
        {
            string code = lines[i].Trim();
            string value = lines[i + 1].Trim();
            if (code == "0") currentType = value;
            else if (code == "5" && currentType.Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                string h = value.TrimStart('0');
                if (h.Length == 0) h = "0";
                if (h.Equals(handleHex, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    // ---------- T8 复审：幂等 / 占位名不外泄 / 幅面判定中性 ----------

    [Fact]
    public void Session_SaveWorkingTwice_IsIdempotent_NoDuplicatePlaceholder()
    {
        string path = DanglingDxfPath();
        try
        {
            var session = DrawingSession.Load(path);
            session.SaveWorking();
            int blocksAfterFirst = session.Doc.BlockRecords.Count;
            int danglingAfterFirst = session.DanglingInsertCount;
            Assert.Equal(1, session.Doc.BlockRecords.Count(DrawingSession.IsPlaceholderBlock));

            session.SaveWorking(); // 悬空已解析为占位 → 第二次零增量

            Assert.Equal(blocksAfterFirst, session.Doc.BlockRecords.Count);
            Assert.Equal(danglingAfterFirst, session.DanglingInsertCount);
            Assert.Equal(1, session.Doc.BlockRecords.Count(DrawingSession.IsPlaceholderBlock));
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void IsPlaceholderBlock_RequiresReservedNameEmptyEntitiesAndNoLayout()
    {
        var empty = new BlockRecord(DrawingSession.NullBlockPlaceholderName);
        Assert.True(DrawingSession.IsPlaceholderBlock(empty));

        var nonEmpty = new BlockRecord(DrawingSession.NullBlockPlaceholderName);
        nonEmpty.Entities.Add(new Line { StartPoint = XYZ.Zero, EndPoint = new XYZ(1, 0, 0) });
        Assert.False(DrawingSession.IsPlaceholderBlock(nonEmpty));

        var layout = new Layout("COLLISION", DrawingSession.NullBlockPlaceholderName);
        Assert.NotNull(layout.AssociatedBlock);
        Assert.False(DrawingSession.IsPlaceholderBlock(layout.AssociatedBlock));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Session_ReservedBlockNameCollision_FailsClosedWithoutHijacking(bool layoutBound)
    {
        var doc = new CadDocument();
        var dangling = MakeNullBlockInsert("DIM", new XYZ(1, 2, 0), 0);
        doc.Entities.Add(dangling);
        if (layoutBound)
        {
            doc.Layouts.Add(new Layout("COLLISION", DrawingSession.NullBlockPlaceholderName));
        }
        else
        {
            var realBlock = new BlockRecord(DrawingSession.NullBlockPlaceholderName);
            realBlock.Entities.Add(new Line { StartPoint = XYZ.Zero, EndPoint = new XYZ(10, 0, 0) });
            doc.BlockRecords.Add(realBlock);
        }
        string path = DxfFixture.WriteTempDxf(doc);
        try
        {
            var session = new DrawingSession(path, doc);
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => session.SaveWorking());
            Assert.Contains(DrawingSession.NullBlockPlaceholderName, ex.Message, StringComparison.Ordinal);
            Assert.Null(dangling.Block); // 失败前不得把真实块劫持为占位引用
            Assert.Single(doc.BlockRecords.Where(b => b.Name == DrawingSession.NullBlockPlaceholderName));
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Session_ExistingEmptyReservedBlock_IsReusedAndSaveRemainsIdempotent()
    {
        var doc = new CadDocument();
        var dangling = MakeNullBlockInsert("DIM", new XYZ(1, 2, 0), 0);
        doc.Entities.Add(dangling);
        var placeholder = new BlockRecord(DrawingSession.NullBlockPlaceholderName);
        doc.BlockRecords.Add(placeholder);
        string path = DxfFixture.WriteTempDxf(doc);
        try
        {
            var session = new DrawingSession(path, doc);
            string before = session.ComputeHash();
            session.SaveWorking();
            session.SaveWorking();

            Assert.Same(placeholder, dangling.Block);
            Assert.Single(doc.BlockRecords.Where(b => b.Name == DrawingSession.NullBlockPlaceholderName));
            Assert.Equal(1, session.DanglingInsertCount);
            Assert.Equal(before, session.ComputeHash());
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Summarize_DoesNotLeakPlaceholderBlockName()
    {
        string path = DanglingDxfPath();
        try
        {
            var session = DrawingSession.Load(path);
            session.SaveWorking(); // 触发挂占位
            string text = DrawingSummarizer.Summarize(session, null);
            Assert.DoesNotContain(DrawingSession.NullBlockPlaceholderName, text, StringComparison.Ordinal);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void SheetRegistry_PlaceholderInsertWithSheetNoAttribute_IsNotFrame()
    {
        // 挂占位后 Block!=null，若幅面判定不识别占位会误计为图框（假幅面/指纹漂移）。
        var placeholder = new BlockRecord(DrawingSession.NullBlockPlaceholderName);
        var ins = new Insert(placeholder) { InsertPoint = new XYZ(0, 0, 0) };
        ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "1" });
        Assert.False(SheetRegistryBuilder.IsFrameInsert(ins));
    }

    [Fact]
    public void BlockNameOrUnresolved_MapsPlaceholderAndNullToQuestionMark()
    {
        var placeholder = new BlockRecord(DrawingSession.NullBlockPlaceholderName);
        Assert.Equal("?", DrawingSession.BlockNameOrUnresolved(new Insert(placeholder)));
        Assert.Equal("?", DrawingSession.BlockNameOrUnresolved(MakeNullBlockInsert("0", XYZ.Zero, 0)));

        var normal = new BlockRecord("图框A1");
        Assert.Equal("图框A1", DrawingSession.BlockNameOrUnresolved(new Insert(normal)));
    }
}
