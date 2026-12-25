// T8：CLI 级标本测——`archinfo dimaudit` 对 arch-s1（override 恒等炸开）与 golden 精确对拍。
// CLI 与 golden 生成同链（TarchDecodeService.DecodeFile + DimAuditService.Run），恒等覆盖下副本即爆炸图，
// 因此 dimensionCount/dimensionSources/anchorTotal/chainTotal 应与 arch-s1 golden 逐值一致。
using System.Text.Json;
using CadAgent.Adapters.Acad;
using CadAgent.Cli;
using CadAgent.Data.Tests.DimAudit;
using CadAgent.Data.Tests.Tarch;

namespace CadAgent.Cli.Tests;

public class DimAuditSpecimenCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dim-audit-specimen-cli").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [SkippableFact]
    public void Cli_DimAudit_ArchS1_MatchesGolden()
    {
        var s1 = TarchSpecimens.ArchS1();
        Skip.If(s1 is null, "arch-s1 标本不在场");
        var golden = DimAuditGolden.Load("arch-s1");

        var sw = new StringWriter();
        var ew = new StringWriter();
        CommandRouter.TryExplodeOverrideForTests = (workCopy, explodedPath) =>
        {
            File.Copy(workCopy, explodedPath, overwrite: true);
            return new ExplodeResult(true, true, Array.Empty<string>(), Array.Empty<string>(), 0.0, null);
        };
        try
        {
            var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", s1!, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);

            var json = sw.ToString();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            Assert.Equal("ok", root.GetProperty("status").GetString());
            Assert.Equal(golden.DimensionCount, root.GetProperty("dimensionCount").GetInt32());
            Assert.Equal(golden.AnchorTotal, root.GetProperty("anchorTotal").GetInt32());
            Assert.Equal(golden.AnchorTruncated, root.GetProperty("anchorTruncated").GetBoolean());
            Assert.Equal(golden.ChainTotal, root.GetProperty("chainTotal").GetInt32());
            Assert.Equal(golden.ChainTruncated, root.GetProperty("chainTruncated").GetBoolean());
            var sources = root.GetProperty("dimensionSources");
            Assert.Equal(golden.DimensionSources.Ordinary, sources.GetProperty("ordinary").GetInt32());
            // 实测：arch-s1 加密路解码出 668 条 TCH_DIMENSION2 → 逐段展开 2008 段（golden 同值，
            // 见 DimAuditGoldenTests 文件头）；CLI 与 golden 同链逐值对拍。
            Assert.Equal(golden.DimensionSources.TarchDimension2, sources.GetProperty("tarchDimension2").GetInt32());
            Assert.Equal(golden.DimensionSources.Deduped, sources.GetProperty("deduped").GetInt32());
            Assert.Equal(golden.DimensionSources.SkippedNonLinear, sources.GetProperty("skippedNonLinear").GetInt32());
            Assert.Equal(golden.DimensionSources.SkippedAnnotationText, sources.GetProperty("skippedAnnotationText").GetInt32());

            // 脱敏：stdout 无盘符路径
            Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", json);
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
        }
    }

    // TCH 几何注入的行为级钉：elec-tdbe-01（AC1018 + TCH_WALL 几何）注入前后 anchorTotal 1→0
    //（golden 已更新为 0）；删掉 DimAuditService.Run 第 8 参 tchGeometry 本测即红。
    [SkippableFact]
    public void Cli_DimAudit_ElecTdbe01_MatchesGolden()
    {
        var elec = TarchSpecimens.ElecTdbe01();
        Skip.If(elec is null, "elec-tdbe-01 标本不在场");
        var golden = DimAuditGolden.Load("elec-tdbe-01");

        var sw = new StringWriter();
        var ew = new StringWriter();
        CommandRouter.TryExplodeOverrideForTests = (workCopy, explodedPath) =>
        {
            File.Copy(workCopy, explodedPath, overwrite: true);
            return new ExplodeResult(true, true, Array.Empty<string>(), Array.Empty<string>(), 0.0, null);
        };
        try
        {
            var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", elec!, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);

            var json = sw.ToString();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            Assert.Equal("ok", root.GetProperty("status").GetString());
            Assert.Equal(golden.DimensionCount, root.GetProperty("dimensionCount").GetInt32());
            Assert.Equal(golden.AnchorTotal, root.GetProperty("anchorTotal").GetInt32());
            Assert.Equal(golden.AnchorTruncated, root.GetProperty("anchorTruncated").GetBoolean());
            Assert.Equal(golden.ChainTotal, root.GetProperty("chainTotal").GetInt32());
            Assert.Equal(golden.ChainTruncated, root.GetProperty("chainTruncated").GetBoolean());
            var sources = root.GetProperty("dimensionSources");
            Assert.Equal(golden.DimensionSources.Ordinary, sources.GetProperty("ordinary").GetInt32());
            Assert.Equal(golden.DimensionSources.TarchDimension2, sources.GetProperty("tarchDimension2").GetInt32());
            Assert.Equal(golden.DimensionSources.Deduped, sources.GetProperty("deduped").GetInt32());
            Assert.Equal(golden.DimensionSources.SkippedNonLinear, sources.GetProperty("skippedNonLinear").GetInt32());
            Assert.Equal(golden.DimensionSources.SkippedAnnotationText, sources.GetProperty("skippedAnnotationText").GetInt32());

            // 脱敏：stdout 无盘符路径
            Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", json);
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
        }
    }

    // extract 接线钉：archinfo extract 的 dimAudit 段必须接 TCH 几何（与 dimaudit 同链）；
    // 去掉 extract 处 tchGeometry 实参后 elec-tdbe-01 的 anchorTotal 回到 1、本测即红。
    [SkippableFact]
    public void Cli_Extract_ElecTdbe01_DimAuditIncludesTchGeometry()
    {
        var elec = TarchSpecimens.ElecTdbe01();
        Skip.If(elec is null, "elec-tdbe-01 标本不在场");
        var golden = DimAuditGolden.Load("elec-tdbe-01");

        var sw = new StringWriter();
        var ew = new StringWriter();
        CommandRouter.TryExplodeOverrideForTests = (workCopy, explodedPath) =>
        {
            File.Copy(workCopy, explodedPath, overwrite: true);
            return new ExplodeResult(true, true, Array.Empty<string>(), Array.Empty<string>(), 0.0, null);
        };
        try
        {
            var rc = CommandRouter.Run(new[] { "archinfo", "extract", elec!, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);

            var json = sw.ToString();
            using var doc = JsonDocument.Parse(json);
            var dimAudit = doc.RootElement.GetProperty("dimAudit");

            Assert.Equal("ok", dimAudit.GetProperty("status").GetString());
            Assert.Equal(golden.DimensionCount, dimAudit.GetProperty("dimensionCount").GetInt32());
            Assert.Equal(golden.AnchorTotal, dimAudit.GetProperty("anchorTotal").GetInt32());
            Assert.Equal(golden.ChainTotal, dimAudit.GetProperty("chainTotal").GetInt32());
            var sources = dimAudit.GetProperty("dimensionSources");
            Assert.Equal(golden.DimensionSources.TarchDimension2, sources.GetProperty("tarchDimension2").GetInt32());
            var warnings = dimAudit.GetProperty("warnings").EnumerateArray()
                .Select(w => w.GetString() ?? string.Empty).ToList();
            Assert.Contains(warnings, w => w.Contains("TCH 几何注入") && w.Contains("40"));

            Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", json);
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
        }
    }
}
