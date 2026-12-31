using ACadSharp;
using ACadSharp.Classes;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 类号不变量（①-C 写前闸 / ①-A 保留源类号）：
/// 写侧 <c>CadWriterBase.Write()</c> 会调 <c>CadDocument.UpdateDxfClasses</c> 并把类号按插入顺序重排为 500..N；
/// TCH 原始载荷按字节原样写回（内嵌源类号），一旦类号被重排 → 读回时对象被映射到别的类
/// （已知类型解析失败被丢弃 / 未列类类名被改）。故：
/// - 写前闸校验源类号合法（唯一且 ≥500），并在未启用保留时对「重排会改类号」fail-closed；
/// - 写回路径启用保留源类号，门禁② 类号表强等兜底。
/// </summary>
public class TchClassNumberGateTests
{
    private static CadDocument DocWithClasses(params (string Name, short Number)[] classes)
    {
        var doc = new CadDocument(ACadVersion.AC1027);
        foreach ((string name, short number) in classes)
        {
            doc.Classes.Add(new DxfClass { DxfName = name, ClassNumber = number, CppClassName = name, ApplicationName = "Test" });
        }
        return doc;
    }

    private static DwgWriterConfiguration Config(bool preserve) => new DwgWriterConfiguration
    {
        PreserveClassNumbers = preserve,
    };

    private static TchDocumentSnapshot Empty(ACadVersion version) => new TchDocumentSnapshot(
        version,
        new Dictionary<string, int>(),
        Array.Empty<ulong>(),
        Array.Empty<string>());

    // —— 写前闸：类号校验 ——

    [Fact]
    public void ValidateClassNumbers_UniqueAndAtLeast500_IsNull()
    {
        CadDocument doc = DocWithClasses(("TCH_A", 500), ("TCH_B", 501));

        Assert.Null(TchWritebackService.validateClassNumbers(doc, Config(preserve: true)));
    }

    [Fact]
    public void ValidateClassNumbers_DuplicateNumbers_Reports()
    {
        CadDocument doc = DocWithClasses(("TCH_A", 501), ("TCH_B", 501));

        string? error = TchWritebackService.validateClassNumbers(doc, Config(preserve: true));

        Assert.NotNull(error);
        Assert.Contains("重复", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateClassNumbers_NumberBelow500_Reports()
    {
        CadDocument doc = DocWithClasses(("TCH_A", 499));

        string? error = TchWritebackService.validateClassNumbers(doc, Config(preserve: true));

        Assert.NotNull(error);
        Assert.Contains("500", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateClassNumbers_RenumberWouldChangeClassNumbers_WithoutPreserve_Reports()
    {
        // 类号有空洞（500、502）：ResetClassNumbers 会把 502 改写成 501 → 与载荷内嵌类号失配
        CadDocument doc = DocWithClasses(("TCH_A", 500), ("TCH_B", 502));

        string? error = TchWritebackService.validateClassNumbers(doc, Config(preserve: false));

        Assert.NotNull(error);
        Assert.Contains("重排", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateClassNumbers_RenumberWouldChangeClassNumbers_WithPreserve_IsNull()
    {
        CadDocument doc = DocWithClasses(("TCH_A", 500), ("TCH_B", 502));

        Assert.Null(TchWritebackService.validateClassNumbers(doc, Config(preserve: true)));
    }

    [Fact]
    public void CreateWriterConfiguration_PreservesClassNumbers()
    {
        DwgWriterConfiguration config = TchWritebackService.createWriterConfiguration();

        Assert.True(config.PreserveClassNumbers);
    }

    // —— 门禁② 类号表对账 ——

    [Fact]
    public void EvaluateDocuments_ClassNumbersDiffer_FailsWithCode()
    {
        var before = Empty(ACadVersion.AC1027) with
        {
            ClassNumbers = new[] { "TCH_A=534", "TCH_B=535" },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            ClassNumbers = new[] { "TCH_A=533", "TCH_B=534" },
        };

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("doc-class-numbers-differ", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluateDocuments_ClassNumbersEqual_Passes()
    {
        var before = Empty(ACadVersion.AC1027) with
        {
            ClassNumbers = new[] { "TCH_A=534", "TCH_B=535" },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            ClassNumbers = new[] { "TCH_B=535", "TCH_A=534" },
        };

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.True(result.Passed, string.Join("; ", result.Failures));
    }

    [Fact]
    public void Snapshot_ClassNumbers_ContainsDocumentClasses()
    {
        CadDocument doc = DocWithClasses(("TCH_A", 534), ("TCH_B", 535));

        TchDocumentSnapshot snapshot = TchRoundTripGate.Snapshot(doc);

        Assert.Contains("TCH_A=534", snapshot.ClassNumbers);
        Assert.Contains("TCH_B=535", snapshot.ClassNumbers);
    }

    /// <summary>
    /// arch-1p-0928 反向标本（源类号有空洞，靠前标本 s1/s3 类号与插入顺序一致故暴露不出）：
    /// 保留源类号后 identity 必须成功且类号表写前写后强等（回归「498 项门禁① 失败」根因）。
    /// </summary>
    [SkippableFact]
    public void WriteIdentity_Arch1p_Succeeds_AndPreservesClassNumbers()
    {
        string? src = TarchSpecimens.TchExtraArch1p0928();
        Skip.If(src is null, "标本不在场");
        string tmpSrc = Path.Combine(Path.GetTempPath(), $"tch-cls-src-{Guid.NewGuid():N}.dwg");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"tch-cls-out-{Guid.NewGuid():N}.dwg");
        File.Copy(src!, tmpSrc);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(outcome.TchExpected, outcome.TchWritten);
            Assert.True(outcome.TchWritten > 0);

            using var srcReader = new DwgReader(tmpSrc);
            srcReader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            CadDocument source = srcReader.Read();
            using var outReader = new DwgReader(tmpOut);
            outReader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            CadDocument output = outReader.Read();

            TchDocumentSnapshot srcSnap = TchRoundTripGate.Snapshot(source);
            TchDocumentSnapshot outSnap = TchRoundTripGate.Snapshot(output);
            Assert.Equal(srcSnap.ClassNumbers, outSnap.ClassNumbers);
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }
}
