using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 交付入口与门禁③ 状态：交付必须注入真机验证门，未注入即阻断（不允许静默降级）；
/// 结果必须回传门禁③ 的实际状态，库级调用标记为 NotInjected，不得被误当成已验证。
/// </summary>
public class TchWritebackDeliveryGateTests
{
    private static readonly byte[] Sentinel = { 0x41, 0x43, 0x31, 0x30, 0x31, 0x38, 0x00, 0xFF, 0x42 };

    private static string TempPath(string tag) =>
        Path.Combine(Path.GetTempPath(), $"tch-delivery-{tag}-{Guid.NewGuid():N}.dwg");

    [Fact]
    public void WriteForDelivery_WithoutLiveVerify_FailsClosed_NoOutput()
    {
        string src = TempPath("src"), output = TempPath("out");
        File.WriteAllBytes(src, Sentinel);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteForDelivery(src, output, null, null);

            Assert.False(outcome.Ok);
            Assert.Contains("门禁③", outcome.Reason!, StringComparison.Ordinal);
            Assert.Equal(TchLiveGateState.Rejected, outcome.LiveGate);
            Assert.False(File.Exists(output));
            Assert.Equal(Sentinel, File.ReadAllBytes(src));
        }
        finally
        {
            File.Delete(src);
            File.Delete(output);
        }
    }

    [SkippableFact]
    public void WriteForDelivery_WithPassedVerdict_Succeeds_AndMarksVerified()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "标本不在场");
        string src = TempPath("src"), output = TempPath("out");
        File.Copy(specimen!, src);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteForDelivery(
                src, output, null, _ => TchLiveVerdict.Passed(22633), allowRegisteredLoss: true);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(TchLiveGateState.Verified, outcome.LiveGate);
            Assert.True(File.Exists(output));
        }
        finally
        {
            File.Delete(src);
            File.Delete(output);
        }
    }

    /// <summary>
    /// 交付闸（②-D）：存在登记放行的有损项而调用方未显式确认 → 阻断；已确认或清单为空 → 放行。
    /// （视觉样式走原始字节直通、尺寸关联已可写出后，标本级已无登记放行项，故在判定函数层验证该分支。）
    /// </summary>
    [Fact]
    public void DescribeUnacknowledgedRegisteredLoss_Empty_IsNull()
    {
        Assert.Null(TchWritebackService.describeUnacknowledgedRegisteredLoss(
            Array.Empty<TchDroppedItem>(), allowRegisteredLoss: false));
    }

    [Fact]
    public void DescribeUnacknowledgedRegisteredLoss_NonEmptyWithoutAck_NamesDrops()
    {
        var dropped = new[]
        {
            new TchDroppedItem("object", "ACadSharp.Objects.VisualStyle", 0x1A, "probe", TchLossDisposition.RegisterLoss),
        };

        string? message = TchWritebackService.describeUnacknowledgedRegisteredLoss(dropped, allowRegisteredLoss: false);

        Assert.NotNull(message);
        Assert.Contains("登记放行", message!, StringComparison.Ordinal);
        Assert.Contains("VisualStyle", message!, StringComparison.Ordinal);
        Assert.Contains("1A", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeUnacknowledgedRegisteredLoss_NonEmptyWithAck_IsNull()
    {
        var dropped = new[]
        {
            new TchDroppedItem("object", "ACadSharp.Objects.VisualStyle", 0x1A, "probe", TchLossDisposition.RegisterLoss),
        };

        Assert.Null(TchWritebackService.describeUnacknowledgedRegisteredLoss(dropped, allowRegisteredLoss: true));
    }

    [SkippableFact]
    public void WriteForDelivery_WithUnverifiedVerdict_FailsClosed_NoOutput()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "标本不在场");
        string src = TempPath("src"), output = TempPath("out");
        File.Copy(specimen!, src);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteForDelivery(
                src, output, null, _ => TchLiveVerdict.Unverified("真机不可用"), allowRegisteredLoss: true);

            Assert.False(outcome.Ok);
            Assert.Contains("门禁③", outcome.Reason!, StringComparison.Ordinal);
            Assert.Equal(TchLiveGateState.Rejected, outcome.LiveGate);
            Assert.False(File.Exists(output), "门禁③ 不过不得产出目标文件");
        }
        finally
        {
            File.Delete(src);
            File.Delete(output);
        }
    }

    [SkippableFact]
    public void WriteIdentity_WithoutLiveVerify_MarksNotInjected()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "标本不在场");
        string src = TempPath("src"), output = TempPath("out");
        File.Copy(specimen!, src);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(src, output);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(TchLiveGateState.NotInjected, outcome.LiveGate);
        }
        finally
        {
            File.Delete(src);
            File.Delete(output);
        }
    }
}
