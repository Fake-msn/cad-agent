using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Objects.Evaluations;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写侧丢弃闸（写前闸）测试：内容级丢失必拒（不产出目标文件），
/// 装饰/关联性有损登记放行且必须回传实际丢弃清单；动态块与 Shape 由写侧开关挽回。
/// </summary>
public class TchWriteSideDropGateTests
{
    private static string TempCopy(string src)
    {
        string dst = Path.Combine(Path.GetTempPath(), $"tch-drop-src-{Guid.NewGuid():N}.dwg");
        File.Copy(src, dst);
        return dst;
    }

    private static string TempOut() =>
        Path.Combine(Path.GetTempPath(), $"tch-drop-out-{Guid.NewGuid():N}.dwg");

    // —— 纯政策 ——

    [Theory]
    [InlineData("ACadSharp.Objects.VisualStyle")]
    [InlineData("ACadSharp.Objects.DimensionAssociation")]
    public void Classify_DecorativeOrAssociativeTypes_IsRegisterLoss(string typeFullName)
    {
        Assert.Equal(TchLossDisposition.RegisterLoss, TchWritebackLossPolicy.Classify(typeFullName));
    }

    [Theory]
    [InlineData("ACadSharp.Entities.TableEntity")]
    [InlineData("ACadSharp.Entities.Surface")]
    [InlineData("ACadSharp.Entities.AecEntities.Wall")]
    [InlineData("ACadSharp.Entities.Mechanical.MechanicalEntity")]
    [InlineData("ACadSharp.Entities.Shape")]
    [InlineData("ACadSharp.Objects.ProxyObject")]
    [InlineData("ACadSharp.Objects.UnknownNonGraphicalObject")]
    [InlineData("ACadSharp.Objects.AEC.AecWallStyle")]
    [InlineData("ACadSharp.Objects.AEC.AecCleanupGroup")]
    [InlineData("ACadSharp.Objects.AEC.AecBinRecord")]
    [InlineData("ACadSharp.Objects.Evaluations.EvaluationGraph")]
    [InlineData("ACadSharp.Objects.BlockRepresentationData")]
    [InlineData("ACadSharp.Objects.DynamicBlockPurgePreventer")]
    [InlineData("ACadSharp.Objects.XRecord")]
    [InlineData("ACadSharp.Tables.Layer")]
    [InlineData("Some.Future.UnknownType")]
    public void Classify_ContentLossTypes_IsHardReject(string typeFullName)
    {
        Assert.Equal(TchLossDisposition.HardReject, TchWritebackLossPolicy.Classify(typeFullName));
    }

    // —— 写侧配置 ——

    [Fact]
    public void CreateWriterConfiguration_EnablesDynamicBlockDataAndShapes()
    {
        DwgWriterConfiguration config = TchWritebackService.createWriterConfiguration();

        Assert.True(config.WriteDynamicBlockData);
        Assert.True(config.WriteShapes);
        Assert.True(config.WriteXRecords);
        Assert.True(config.WriteXData);
    }

    // —— 标本级 ——

    [SkippableFact]
    public void FindWriteSideDrops_S3_OnlyVisualStyleRegistered()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");
        using var reader = new DwgReader(src!);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();

        IReadOnlyList<TchDroppedItem> drops = TchWritebackService.findWriteSideDrops(
            doc, TchWritebackService.createWriterConfiguration());

        Assert.DoesNotContain(drops, d => d.Disposition == TchLossDisposition.HardReject);
        Assert.Contains(drops, d => d.TypeFullName == "ACadSharp.Objects.VisualStyle");
        Assert.DoesNotContain(drops, d => d.TypeFullName == "ACadSharp.Objects.DimensionAssociation");
        Assert.All(drops, d => Assert.Equal(TchLossDisposition.RegisterLoss, d.Disposition));
    }

    [SkippableFact]
    public void FindWriteSideDrops_S1_DynamicBlockObjectsAreNotDropped()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        using var reader = new DwgReader(src!);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();

        IReadOnlyList<TchDroppedItem> drops = TchWritebackService.findWriteSideDrops(
            doc, TchWritebackService.createWriterConfiguration());

        Assert.DoesNotContain(drops, d => d.TypeFullName.Contains("EvaluationGraph", StringComparison.Ordinal));
        Assert.DoesNotContain(drops, d => d.TypeFullName.Contains("BlockRepresentationData", StringComparison.Ordinal));
        Assert.DoesNotContain(drops, d => d.TypeFullName.Contains("DynamicBlockPurgePreventer", StringComparison.Ordinal));
    }

    [SkippableFact]
    public void FindWriteSideDrops_Notext_ReportsTableEntityAsHardReject()
    {
        string? src = TarchSpecimens.ElecNotext();
        Skip.If(src is null, "标本不在场");
        using var reader = new DwgReader(src!);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();

        IReadOnlyList<TchDroppedItem> drops = TchWritebackService.findWriteSideDrops(
            doc, TchWritebackService.createWriterConfiguration());

        Assert.Contains(drops, d =>
            d.Layer == "entity"
            && d.TypeFullName == "ACadSharp.Entities.TableEntity"
            && d.Disposition == TchLossDisposition.HardReject);
    }

    /// <summary>
    /// G3-7 负向隔离：标本的硬拒项**只有** TableEntity（没有其它丢类抢先成为拒绝原因），每条 reason 都点名版本门槛；
    /// 且前置的类号闸必须通过（返回 null）——证明写前闸的拒绝确实来自 AC1018 的 TableEntity。
    /// </summary>
    [SkippableFact]
    public void FindWriteSideDrops_Notext_HardRejectsAreOnlyTableEntities_AndClassNumberGatePasses()
    {
        string? src = TarchSpecimens.ElecNotext();
        Skip.If(src is null, "标本不在场");
        using var reader = new DwgReader(src!);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();

        // 版本前提：AC1018（低于 AC1024 门槛），否则本用例的负向判据失去意义
        Assert.Equal(ACadVersion.AC1018, doc.Header.Version);

        DwgWriterConfiguration config = TchWritebackService.createWriterConfiguration();
        IReadOnlyList<TchDroppedItem> drops = TchWritebackService.findWriteSideDrops(doc, config);

        List<TchDroppedItem> hardDrops = drops
            .Where(d => d.Disposition == TchLossDisposition.HardReject).ToList();
        Assert.NotEmpty(hardDrops);
        Assert.All(hardDrops, d =>
        {
            Assert.Equal("entity", d.Layer);
            Assert.Equal("ACadSharp.Entities.TableEntity", d.TypeFullName);
            Assert.Contains("需 AC1024+", d.Reason, StringComparison.Ordinal);
        });

        // 前置闸不是拒绝原因：类号闸通过
        Assert.Null(TchWritebackService.validateClassNumbers(doc, config));
    }

    [SkippableFact]
    public void FindWriteSideDrops_S3_CollateralCoversObjectLayerLossOfPlainWrite()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");

        CadDocument source;
        using (var reader = new DwgReader(src!))
        {
            reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            source = reader.Read();
        }

        IReadOnlyList<TchDroppedItem> drops = TchWritebackService.findWriteSideDrops(
            source, TchWritebackService.createWriterConfiguration());

        string plain = Path.Combine(Path.GetTempPath(), $"tch-collateral-{Guid.NewGuid():N}.dwg");
        try
        {
            using (var fs = File.Create(plain))
            {
                new DwgWriter(fs, source) { Configuration = TchWritebackService.createWriterConfiguration() }.Write();
            }

            using var verify = new DwgReader(plain);
            verify.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            CadDocument output = verify.Read();

            var sourceHandles = DwgWriteDropPolicy.AllObjects(source)
                .Where(o => o is not ACadSharp.Entities.Entity).Select(o => o.Handle).ToHashSet();
            var outputHandles = DwgWriteDropPolicy.AllObjects(output)
                .Where(o => o is not ACadSharp.Entities.Entity).Select(o => o.Handle).ToHashSet();
            List<ulong> missing = sourceHandles.Except(outputHandles).OrderBy(h => h).ToList();

            Assert.NotEmpty(missing);
            var allowed = drops.Select(d => d.Handle)
                .Concat(drops.SelectMany(d => d.CollateralHandles))
                .ToHashSet();
            Assert.All(missing, h => Assert.Contains(h, allowed));
        }
        finally
        {
            File.Delete(plain);
        }
    }

    // —— 服务级 ——

    /// <summary>
    /// G3-7 标本负向：含 TableEntity 的 AC1018 图不可写回——报错必须点名类型 + 句柄 + 版本门槛，
    /// 且不产出目标文件。隔离分支：Reason 必须来自「写侧丢弃闸」，不得是更早的闸口
    /// （读侧重复句柄闸 / 双向载荷闸 / 类号闸）。
    /// </summary>
    [SkippableFact]
    public void WriteIdentity_Notext_FailsAtPreWriteGate_NamingTableEntity()
    {
        string? src = TarchSpecimens.ElecNotext();
        Skip.If(src is null, "标本不在场");
        string tmpSrc = TempCopy(src!), tmpOut = TempOut();
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);

            Assert.False(outcome.Ok);
            Assert.Contains("写前闸", outcome.Reason!, StringComparison.Ordinal);
            Assert.Contains("TableEntity", outcome.Reason!, StringComparison.Ordinal);
            // 拒绝来自写侧丢弃闸（该前缀只在这一道闸产生）
            Assert.Contains("写前闸失败：写侧会丢弃", outcome.Reason!, StringComparison.Ordinal);
            // 点名句柄与版本门槛（版本门槛由写侧丢弃判定的 reason 透传）
            Assert.Matches(@"ACadSharp\.Entities\.TableEntity#[0-9A-F]+", outcome.Reason!);
            Assert.Contains("需 AC1024+", outcome.Reason!, StringComparison.Ordinal);
            // 隔离：更早的闸口都不是拒绝原因
            Assert.DoesNotContain("读侧重复句柄闸", outcome.Reason!, StringComparison.Ordinal);
            Assert.DoesNotContain("无对应 UnknownEntity", outcome.Reason!, StringComparison.Ordinal);
            Assert.DoesNotContain("无载荷未知图元", outcome.Reason!, StringComparison.Ordinal);
            Assert.DoesNotContain("类号", outcome.Reason!, StringComparison.Ordinal);
            Assert.False(File.Exists(tmpOut), "写前闸 fail-closed 不得产出目标文件");
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }

    [SkippableFact]
    public void WriteIdentity_S3_Succeeds_WithNoRegisteredLoss_AndKeepsAssociationAndVisualStyle()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");
        string tmpSrc = TempCopy(src!), tmpOut = TempOut();
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);

            // 视觉样式走原始字节直通、尺寸关联走写侧写出 → 无登记放行项
            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Empty(outcome.Dropped);

            // 尺寸关联必须真的写回去，且对象层条目带字段指纹（门禁② 已按指纹比对通过）
            using var reader = new DwgReader(tmpOut);
            reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            CadDocument output = reader.Read();
            TchDocumentSnapshot snapshot = TchRoundTripGate.Snapshot(output);

            Assert.Contains(snapshot.Objects, o =>
                o.StartsWith("ACadSharp.Objects.DimensionAssociation|", StringComparison.Ordinal)
                && o.Contains("|fp=", StringComparison.Ordinal));
            Assert.Contains(snapshot.Objects, o =>
                o.StartsWith("ACadSharp.Objects.VisualStyle|", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }

    [SkippableFact]
    public void WriteIdentity_S1_KeepsDynamicBlockObjectsInOutput()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        string tmpSrc = TempCopy(src!), tmpOut = TempOut();
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
            Assert.True(outcome.Ok, outcome.Reason);

            using var reader = new DwgReader(tmpOut);
            reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            CadDocument output = reader.Read();
            IReadOnlyList<CadObject> objects = DwgWriteDropPolicy.AllObjects(output);

            Assert.Contains(objects, o => o is EvaluationGraph);
            Assert.Contains(objects, o => o is BlockRepresentationData);
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }
}
