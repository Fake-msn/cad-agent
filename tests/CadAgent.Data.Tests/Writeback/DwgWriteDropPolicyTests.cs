using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Objects.AEC;
using ACadSharp.Objects.Evaluations;
using ACadSharp.Tables;
using CadAgent.Data.Tests.Tarch;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写侧丢弃判定（<see cref="DwgWriteDropPolicy"/>）特征测试：钉住 DwgObjectWriter 当前的丢弃/保留行为，
/// 使写前闸与写侧共用同一判定（零漂移）。口径：
/// 实体层 Invalid / Unsupported 会被写侧丢弃；对象层 Invalid 照写不丢，FlagGated / Unsupported 会被跳过；
/// 表条目层 Invalid / Unsupported 会被丢弃。
/// </summary>
public class DwgWriteDropPolicyTests
{
    private static CadDocument NewDoc(ACadVersion version) => new CadDocument(version);

    // —— 实体层 ——

    [Fact]
    public void GetEntityDrop_PlainLine_IsNone()
    {
        var doc = NewDoc(ACadVersion.AC1027);
        var line = new Line { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(10, 0, 0) };
        doc.ModelSpace.Entities.Add(line);

        var kind = DwgWriteDropPolicy.GetEntityDrop(line, ACadVersion.AC1027, writeShapes: false, out string reason);

        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.None, kind);
        Assert.True(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void GetEntityDrop_EllipseWithZeroNormal_IsInvalid()
    {
        var doc = NewDoc(ACadVersion.AC1027);
        var ellipse = new Ellipse
        {
            Center = new CSMath.XYZ(0, 0, 0),
            Normal = CSMath.XYZ.Zero, // IOrientable 法线为零 → IsValid 失败
            MajorAxisEndPoint = new CSMath.XYZ(1, 0, 0),
        };
        doc.ModelSpace.Entities.Add(ellipse);

        var kind = DwgWriteDropPolicy.GetEntityDrop(ellipse, ACadVersion.AC1027, writeShapes: false, out string reason);

        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.Invalid, kind);
        Assert.Contains("Invalid entity", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void GetEntityDrop_TableEntityOnAc1018_IsUnsupported()
    {
        var doc = NewDoc(ACadVersion.AC1018);
        var table = new TableEntity(doc.ModelSpace);
        doc.ModelSpace.Entities.Add(table);

        var kind = DwgWriteDropPolicy.GetEntityDrop(table, ACadVersion.AC1018, writeShapes: false, out string reason);

        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.Unsupported, kind);
        Assert.Contains("TableEntity", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void GetEntityDrop_TableEntityOnAc1024_IsNone()
    {
        var doc = NewDoc(ACadVersion.AC1024);
        var table = new TableEntity(doc.ModelSpace);
        doc.ModelSpace.Entities.Add(table);

        var kind = DwgWriteDropPolicy.GetEntityDrop(table, ACadVersion.AC1024, writeShapes: false, out string reason);

        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.None, kind);
        Assert.True(string.IsNullOrEmpty(reason));
    }

    /// <summary>
    /// G3-7 定案（选项 b：明确不支持 + fail-closed）的版本边界负向：AC1024 以下（含紧邻的 AC1021）
    /// 一律判 <c>Unsupported</c>，且 reason 必须点名类型、句柄与版本门槛——写前闸文案靠这条 reason 透传。
    /// </summary>
    [Theory]
    [InlineData(ACadVersion.AC1018)]
    [InlineData(ACadVersion.AC1021)]
    public void GetEntityDrop_TableEntityBelowAc1024_IsUnsupported_NamingTypeHandleAndVersionThreshold(ACadVersion version)
    {
        var doc = NewDoc(version);
        var table = new TableEntity(doc.ModelSpace);
        doc.ModelSpace.Entities.Add(table);

        var kind = DwgWriteDropPolicy.GetEntityDrop(table, version, writeShapes: false, out string reason);

        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.Unsupported, kind);
        Assert.Contains("ACadSharp.Entities.TableEntity", reason, StringComparison.Ordinal);
        Assert.Contains($"with handle {table.Handle}", reason, StringComparison.Ordinal);
        Assert.Contains("需 AC1024+", reason, StringComparison.Ordinal);
        Assert.Contains(version.ToString(), reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// G3-7 版本边界正向对照：AC1024 及以上不判丢弃（证明上例是版本门槛而非无条件拒）。
    /// </summary>
    [Theory]
    [InlineData(ACadVersion.AC1024)]
    [InlineData(ACadVersion.AC1027)]
    public void GetEntityDrop_TableEntityAtOrAboveAc1024_IsNone(ACadVersion version)
    {
        var doc = NewDoc(version);
        var table = new TableEntity(doc.ModelSpace);
        doc.ModelSpace.Entities.Add(table);

        var kind = DwgWriteDropPolicy.GetEntityDrop(table, version, writeShapes: false, out string reason);

        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.None, kind);
        Assert.True(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void GetEntityDrop_Shape_RespectsWriteShapesFlag()
    {
        var doc = NewDoc(ACadVersion.AC1027);
        var style = new TextStyle("probe.shx") { Flags = StyleFlags.IsShape };
        doc.TextStyles.Add(style);
        var shape = new Shape(style);
        doc.ModelSpace.Entities.Add(shape);

        var off = DwgWriteDropPolicy.GetEntityDrop(shape, ACadVersion.AC1027, writeShapes: false, out string reasonOff);
        var on = DwgWriteDropPolicy.GetEntityDrop(shape, ACadVersion.AC1027, writeShapes: true, out string reasonOn);

        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.Unsupported, off);
        Assert.Contains("Shape", reasonOff, StringComparison.Ordinal);
        Assert.Equal(DwgWriteDropPolicy.EntityDropKind.None, on);
        Assert.True(string.IsNullOrEmpty(reasonOn));
    }

    [Fact]
    public void GetEntityDrop_WallAndSurface_AreUnsupportedOnAnyVersion()
    {
        var doc = NewDoc(ACadVersion.AC1032);
        var wall = new ACadSharp.Entities.AecEntities.Wall();
        var surface = new Surface();
        doc.ModelSpace.Entities.Add(wall);
        doc.ModelSpace.Entities.Add(surface);

        Assert.Equal(
            DwgWriteDropPolicy.EntityDropKind.Unsupported,
            DwgWriteDropPolicy.GetEntityDrop(wall, ACadVersion.AC1032, writeShapes: true, out _));
        Assert.Equal(
            DwgWriteDropPolicy.EntityDropKind.Unsupported,
            DwgWriteDropPolicy.GetEntityDrop(surface, ACadVersion.AC1032, writeShapes: true, out _));
    }

    // —— 对象层 ——

    [Fact]
    public void GetObjectDrop_VisualStyle_IsUnsupported()
    {
        var kind = DwgWriteDropPolicy.GetObjectDrop(
            new VisualStyle(), ACadVersion.AC1027, writeXRecords: true, writeDynamicParameters: true, out string reason);

        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.Unsupported, kind);
        Assert.Contains("VisualStyle", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void GetObjectDrop_VisualStyle_WithRawPassthrough_IsNone()
    {
        var kind = DwgWriteDropPolicy.GetObjectDrop(
            new VisualStyle(), ACadVersion.AC1027, writeXRecords: true, writeDynamicParameters: true,
            out string reason, rawPassthroughAvailable: true);

        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.None, kind);
        Assert.True(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void IsRawPassthroughClass_VisualStyleOnly()
    {
        Assert.True(DwgWriteDropPolicy.IsRawPassthroughClass("VISUALSTYLE"));
        Assert.True(DwgWriteDropPolicy.IsRawPassthroughClass("visualstyle"));
        Assert.False(DwgWriteDropPolicy.IsRawPassthroughClass("TCH_WALL"));
        Assert.False(DwgWriteDropPolicy.IsRawPassthroughClass(null));
    }

    [Fact]
    public void GetObjectDrop_DimensionAssociation_IsNone_WriterImplementsIt()
    {
        // 写侧已有 writeDimensionAssociation 且在 writeObject 分派（与读侧 readDimensionAssociation 对称），
        // 故不再按「写侧不支持」跳过；字段级保真由门禁② 对象层指纹兜底。
        var kind = DwgWriteDropPolicy.GetObjectDrop(
            new DimensionAssociation(), ACadVersion.AC1018, writeXRecords: true, writeDynamicParameters: true, out string reason);

        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.None, kind);
        Assert.True(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void GetObjectDrop_ProxyObject_IsUnsupported()
    {
        var kind = DwgWriteDropPolicy.GetObjectDrop(
            new ProxyObject(), ACadVersion.AC1027, writeXRecords: true, writeDynamicParameters: true, out _);

        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.Unsupported, kind);
    }

    [Fact]
    public void GetObjectDrop_AecObjects_AreUnsupported()
    {
        Assert.Equal(
            DwgWriteDropPolicy.ObjectDropKind.Unsupported,
            DwgWriteDropPolicy.GetObjectDrop(new AecWallStyle(), ACadVersion.AC1027, true, true, out _));
        Assert.Equal(
            DwgWriteDropPolicy.ObjectDropKind.Unsupported,
            DwgWriteDropPolicy.GetObjectDrop(new AecCleanupGroup(), ACadVersion.AC1027, true, true, out _));
        Assert.Equal(
            DwgWriteDropPolicy.ObjectDropKind.Unsupported,
            DwgWriteDropPolicy.GetObjectDrop(new AecBinRecord(), ACadVersion.AC1027, true, true, out _));
    }

    [Fact]
    public void GetObjectDrop_EvaluationGraph_RespectsDynamicFlag()
    {
        var graph = new EvaluationGraph();

        var off = DwgWriteDropPolicy.GetObjectDrop(graph, ACadVersion.AC1027, writeXRecords: true, writeDynamicParameters: false, out string reasonOff);
        var on = DwgWriteDropPolicy.GetObjectDrop(graph, ACadVersion.AC1027, writeXRecords: true, writeDynamicParameters: true, out string reasonOn);

        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.FlagGated, off);
        Assert.Contains("EvaluationGraph", reasonOff, StringComparison.Ordinal);
        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.None, on);
        Assert.True(string.IsNullOrEmpty(reasonOn));
    }

    [Fact]
    public void GetObjectDrop_XRecord_RespectsXRecordsFlag()
    {
        var record = new XRecord();

        var off = DwgWriteDropPolicy.GetObjectDrop(record, ACadVersion.AC1027, writeXRecords: false, writeDynamicParameters: true, out _);
        var on = DwgWriteDropPolicy.GetObjectDrop(record, ACadVersion.AC1027, writeXRecords: true, writeDynamicParameters: true, out _);

        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.FlagGated, off);
        Assert.Equal(DwgWriteDropPolicy.ObjectDropKind.None, on);
    }

    // —— 表条目层 ——

    [Fact]
    public void GetTableEntryDrop_DefaultLayer_IsNone()
    {
        var doc = NewDoc(ACadVersion.AC1027);
        Layer layer = doc.Layers[Layer.DefaultName];

        var kind = DwgWriteDropPolicy.GetTableEntryDrop(layer, ACadVersion.AC1027, out string reason);

        Assert.Equal(DwgWriteDropPolicy.TableEntryDropKind.None, kind);
        Assert.True(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void GetTableEntryDrop_UnsupportedEntryType_IsUnsupported()
    {
        // 写侧 writeEntries 只实现 9 类（AppId/BlockRecord/Layer/LineType/TextStyle/UCS/View/DimensionStyle/VPort），
        // 其余表条目类型落入 default 分支 → 不写出（丢弃）。用探针子类覆盖该分支。
        var entry = new ProbeTableEntry();

        var kind = DwgWriteDropPolicy.GetTableEntryDrop(entry, ACadVersion.AC1027, out string reason);

        Assert.Equal(DwgWriteDropPolicy.TableEntryDropKind.Unsupported, kind);
        Assert.Contains("not implemented", reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>非写侧支持类型的表条目探针（ACadSharp 现无此类真实类型，故用子类覆盖 default 分支）。</summary>
    private sealed class ProbeTableEntry : TableEntry
    {
        public ProbeTableEntry() : base("probe-entry") { }

        public override ObjectType ObjectType => ObjectType.UNLISTED;
    }

    // —— 对象枚举 ——

    [Fact]
    public void AllObjects_DefaultDocument_ContainsTableEntriesAndDictionaries()
    {
        var doc = NewDoc(ACadVersion.AC1027);

        IReadOnlyList<CadObject> all = DwgWriteDropPolicy.AllObjects(doc);

        Assert.NotEmpty(all);
        Assert.Contains(all, o => o is Layer);
        Assert.Contains(all, o => o is CadDictionary);
    }

    [SkippableFact]
    public void AllObjects_Specimen_IncludesVisualStyleAndDynamicBlockObjects()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        using var reader = new DwgReader(src!);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();

        IReadOnlyList<CadObject> all = DwgWriteDropPolicy.AllObjects(doc);

        Assert.Contains(all, o => o is VisualStyle);
        Assert.Contains(all, o => o is EvaluationGraph);
        Assert.Contains(all, o => o is BlockRepresentationData);
    }
}
