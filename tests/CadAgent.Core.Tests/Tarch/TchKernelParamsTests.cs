// TchKernelParams 单测：内核参数表只登记已从二进制核实的内核；未知内核 fail-closed（抛异常 / TryFor=false）。
// 依据：docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md §4.3（D4）+ SDD Ruling R-G0-f。
// 证据：outputs/tch-writeback-acceptance/kernel-diff/report.md（sys21x64 与 sys22x64 写侧三路径逐项对照）。
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchKernelParamsTests
{
    [Theory]
    [InlineData("sys21x64")]
    [InlineData("sys22x64")]
    public void For_RegisteredKernels_ReturnsVerifiedV10Params(string kernelId)
    {
        TchKernelParams p = TchKernelParams.For(kernelId);

        Assert.Equal(kernelId, p.KernelId);
        Assert.Equal(0x28, p.FieldOffsetShift);   // 相对 V5 基线整体 +0x28（origin 0x128→0x150 等）
        Assert.Equal(0x220, p.TextTableOffset);   // 量测文本表 this+0x220（V5 为 0x1F8）
        Assert.Equal(3, p.OwnVerGate);            // 读侧 own 层版本闸：ver2 < 3
        Assert.Equal(18, p.Ver18Set);             // 加密路第二版本字节：0x12
    }

    [Fact]
    public void For_Sys21AndSys22_AreEqual_BecauseWriteSideIsIdentical()
    {
        // Ruling R-G0-f（实测，非计划作者的「不同」假设）：
        // sys21x64（真机基准）与 sys22x64（对照）的写侧三路径
        // TDbDimension2::dwgOutFields / TEntityBase::DwgOutFields / TEntityFields::DwgOut
        // 反编译逐项一致（偏移、版本闸、分支常量均相同，仅绝对地址不同），故参数相等而非硬造差异。
        // 证据见 outputs/tch-writeback-acceptance/kernel-diff/report.md。
        TchKernelParams sys21 = TchKernelParams.For("sys21x64");
        TchKernelParams sys22 = TchKernelParams.For("sys22x64");

        Assert.NotEqual(sys21.KernelId, sys22.KernelId);
        Assert.Equal(0x28, sys21.FieldOffsetShift);
        Assert.Equal(sys21.FieldOffsetShift, sys22.FieldOffsetShift);
        Assert.Equal(sys21.TextTableOffset, sys22.TextTableOffset);
        Assert.Equal(sys21.OwnVerGate, sys22.OwnVerGate);
        Assert.Equal(sys21.Ver18Set, sys22.Ver18Set);
        Assert.Equal(sys21 with { KernelId = string.Empty }, sys22 with { KernelId = string.Empty });
    }

    [Theory]
    [InlineData("sys20x64")]
    [InlineData("sys23x64")]
    [InlineData("sys24x64")]
    [InlineData("unknown")]
    [InlineData("sys21")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SYS21X64")]
    [InlineData(" sys21x64 ")]
    public void For_UnregisteredOrUnknownKernel_FailsClosedWithArgumentException(string kernelId)
    {
        // 未核实项不写默认值：未登记（含大小写/空白不符）一律 fail-closed，不做猜测性归一化。
        Assert.Throws<ArgumentException>(() => TchKernelParams.For(kernelId));
    }

    [Fact]
    public void For_NullKernelId_ThrowsArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(() => TchKernelParams.For(null!));
    }

    [Fact]
    public void TryFor_RegisteredKernel_ReturnsTrueWithParams()
    {
        Assert.True(TchKernelParams.TryFor("sys21x64", out TchKernelParams? p));
        Assert.NotNull(p);
        Assert.Equal(0x220, p!.TextTableOffset);
        Assert.True(TchKernelParams.TryFor("sys22x64", out TchKernelParams? q));
        Assert.NotNull(q);
        Assert.Equal(p with { KernelId = string.Empty }, q! with { KernelId = string.Empty });
    }

    [Theory]
    [InlineData("sys20x64")]
    [InlineData("sys23x64")]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SYS21X64")]
    public void TryFor_UnregisteredOrUnknownKernel_ReturnsFalseWithNull(string kernelId)
    {
        Assert.False(TchKernelParams.TryFor(kernelId, out TchKernelParams? p));
        Assert.Null(p);
    }

    [Fact]
    public void TryFor_NullKernelId_ReturnsFalseWithoutThrowing()
    {
        Assert.False(TchKernelParams.TryFor(null!, out TchKernelParams? p));
        Assert.Null(p);
    }

    [Fact]
    public void TextTableOffset_IsV5BaselinePlusFieldOffsetShift()
    {
        // 交叉校验：V5 基线量测文本表 0x1F8 + 字段整体位移 0x28 = V10 的 0x220。
        foreach (string kernelId in new[] { "sys21x64", "sys22x64" })
        {
            TchKernelParams p = TchKernelParams.For(kernelId);
            Assert.Equal(0x1F8 + p.FieldOffsetShift, p.TextTableOffset);
        }
    }
}
