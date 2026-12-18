using System.Text.Json;
using CadAgent.Adapters.Acad;
using CadAgent.Cli;
using CadAgent.Data.Tests;

namespace CadAgent.Cli.Tests;

public class ArchInfoCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("archinfo-cli").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string MakeDxf()
    {
        var doc = new ACadSharp.CadDocument();
        var wall = new ACadSharp.Tables.Layer("A-WALL");
        var space = new ACadSharp.Tables.Layer("A-SPACE");
        var area = new ACadSharp.Tables.Layer("面积计算");
        doc.Layers.Add(wall); doc.Layers.Add(space); doc.Layers.Add(area);
        doc.Entities.Add(new ACadSharp.Entities.Line
        {
            StartPoint = (CSMath.XYZ)new CSMath.XY(0, 0),
            EndPoint = (CSMath.XYZ)new CSMath.XY(6000, 0),
            Layer = wall,
        });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity
        {
            InsertPoint = (CSMath.XYZ)new CSMath.XY(1000, 1000), Value = "变配电室", Height = 300, Layer = space,
        });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity
        {
            InsertPoint = (CSMath.XYZ)new CSMath.XY(1600, 1000), Value = "12.50", Height = 300, Layer = area,
        });
        var path = Path.Combine(Path.GetTempPath(), $"archinfo-cli-{Guid.NewGuid():N}.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        return path;
    }

    [Fact]
    public void Extract_NoExplode_YieldsDegradedJsonAndReport_WithoutAbsolutePaths()
    {
        var path = MakeDxf();
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "extract", path, "--project", _dir, "--no-explode" }, sw, ew);
        Assert.Equal(0, rc);

        using var doc = JsonDocument.Parse(sw.ToString());
        Assert.Equal("Degraded", doc.RootElement.GetProperty("coverage").GetString());
        Assert.True(doc.RootElement.GetProperty("rooms").GetArrayLength() >= 1);

        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", sw.ToString());
        Assert.DoesNotContain(Environment.MachineName, sw.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "archinfo", "arch-info-report.md")));
    }

    [Fact]
    public void Extract_MissingDrawing_ExitsOneWithMessage()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "extract", Path.Combine(_dir, "nope.dwg"), "--project", _dir, "--no-explode" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("不存在", ew.ToString());
    }

    [Fact]
    public void Extract_MissingExplicitRules_WarningSurfacesInStdoutJson()
    {
        var path = MakeDxf();
        var sw = new StringWriter(); var ew = new StringWriter();
        var missing = Path.Combine(Path.GetTempPath(), $"definitely-missing-{Guid.NewGuid():N}.yaml");
        var rc = CommandRouter.Run(new[] { "archinfo", "extract", path, "--project", _dir, "--no-explode", "--rules", missing }, sw, ew);
        Assert.Equal(0, rc);
        // 警告须进 stdout JSON 的 warnings（literal 断言会被默认 JSON 编码器的 \uXXXX 转义挡掉，故解析后断言语义不变）
        using var doc = JsonDocument.Parse(sw.ToString());
        Assert.Contains(
            doc.RootElement.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()),
            w => w!.Contains("--rules 文件不存在"));
    }

    /// <summary>合成 .dwg 源（DwgWriter 3.8.35），按房名对数物化房间（1 对=房名+面积 2 个文本）。</summary>
    private static void WriteRoomDwg(string path, params string[] roomNames)
    {
        var doc = new ACadSharp.CadDocument();
        var space = new ACadSharp.Tables.Layer("A-SPACE");
        var area = new ACadSharp.Tables.Layer("面积计算");
        doc.Layers.Add(space); doc.Layers.Add(area);
        for (int i = 0; i < roomNames.Length; i++)
        {
            doc.Entities.Add(new ACadSharp.Entities.TextEntity
            {
                InsertPoint = (CSMath.XYZ)new CSMath.XY(i * 3000, 0), Value = roomNames[i], Height = 300, Layer = space,
            });
            doc.Entities.Add(new ACadSharp.Entities.TextEntity
            {
                InsertPoint = (CSMath.XYZ)new CSMath.XY(i * 3000 + 600, 0), Value = "61.64", Height = 300, Layer = area,
            });
        }
        using (var fs = File.Create(path))
        using (var w = new ACadSharp.IO.DwgWriter(fs, doc))
            w.Write();
    }

    [Fact]
    public void Extract_SourceDirectory_StaysFreeOfWorkingSidecar_Invariant1()
    {
        // C-1（不变量 1）：真机炸开成功分支也不得在原件目录落 <源>.working.dxf——
        // original 从字节等价的 workCopy 载入。炸开经测试缝模拟（复制 workCopy 为 exploded 产物）。
        var srcDir = Directory.CreateTempSubdirectory("archinfo-src").FullName;
        try
        {
            var src = Path.Combine(srcDir, "specimen.dwg");
            WriteRoomDwg(src, "商铺");
            CommandRouter.TryExplodeOverrideForTests = (workCopy, explodedPath) =>
            {
                File.Copy(workCopy, explodedPath, overwrite: true);
                return new ExplodeResult(true, true, Array.Empty<string>(), Array.Empty<string>(), 0.0, null);
            };
            try
            {
                var sw = new StringWriter(); var ew = new StringWriter();
                var rc = CommandRouter.Run(new[] { "archinfo", "extract", src, "--project", _dir }, sw, ew);
                Assert.Equal(0, rc);
                Assert.Equal(new[] { "specimen.dwg" }, Directory.GetFiles(srcDir).Select(Path.GetFileName).OrderBy(n => n).ToArray());
            }
            finally { CommandRouter.TryExplodeOverrideForTests = null; }
        }
        finally { Directory.Delete(srcDir, recursive: true); }
    }

    [Fact]
    public void Extract_Twice_SourceContentChangedBetweenRuns_SecondRunFollowsNewSource_NotStaleSidecar()
    {
        // C-2：同 --project 二跑，两次之间源内容变化（夹具新写文本）——第二次输出计数须跟新源。
        // .dwg 源的 workCopy 首跑会物化 <work>.working.dxf sidecar；不清理则二跑把陈旧 sidecar
        // 当持久态优先载入（rc=0 无警告出旧数）。
        var srcDir = Directory.CreateTempSubdirectory("archinfo-src").FullName;
        try
        {
            var src = Path.Combine(srcDir, "specimen.dwg");
            WriteRoomDwg(src, "商铺");
            var sw1 = new StringWriter(); var ew1 = new StringWriter();
            Assert.Equal(0, CommandRouter.Run(new[] { "archinfo", "extract", src, "--project", _dir, "--no-explode" }, sw1, ew1));
            using (var doc1 = JsonDocument.Parse(sw1.ToString()))
                Assert.Equal(1, doc1.RootElement.GetProperty("rooms").GetArrayLength());

            WriteRoomDwg(src, "商铺", "办公");   // 源内容变化：新写一个房名+面积文本对
            var sw2 = new StringWriter(); var ew2 = new StringWriter();
            Assert.Equal(0, CommandRouter.Run(new[] { "archinfo", "extract", src, "--project", _dir, "--no-explode" }, sw2, ew2));
            using (var doc2 = JsonDocument.Parse(sw2.ToString()))
                Assert.Equal(2, doc2.RootElement.GetProperty("rooms").GetArrayLength());   // 新数，不是陈旧 sidecar 的旧数
        }
        finally { Directory.Delete(srcDir, recursive: true); }
    }

    [Fact]
    public void Extract_ExplodeUnknownDialog_EvidenceSurfacesInStdoutJsonWarnings()
    {
        // I-1（不变量 6）：炸开弹框窗口文本留证上浮进 warnings，不得只留 FailureReason token 蒸发。
        var path = MakeDxf();
        CommandRouter.TryExplodeOverrideForTests = (_, _) => new ExplodeResult(
            true, false, Array.Empty<string>(),
            new[] { "title=AutoCAD text=是否删除图层" }, 0.0, "unknown-dialog");
        try
        {
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "extract", path, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);   // 降级不失败
            using var doc = JsonDocument.Parse(sw.ToString());
            var warnings = doc.RootElement.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains(warnings, w => w!.Contains("title=AutoCAD text=是否删除图层"));
            Assert.Contains(warnings, w => w!.Contains("炸开未完成（unknown-dialog）"));
        }
        finally { CommandRouter.TryExplodeOverrideForTests = null; }
    }

    [Fact]
    public void ExplodeDeadline_MeetsSpecWatchdogAtLeast3600Seconds()
    {
        // I-7：看门狗对齐 spec §3「≥3600s」——30 分钟口径 < 3600s 变异必须在此红。
        Assert.True(CommandRouter.ExplodeDeadlineMinutes * 60 >= 3600,
            $"看门狗须 ≥3600s（spec §3），实际 {CommandRouter.ExplodeDeadlineMinutes * 60}s");
    }

    [Fact]
    public void Run_ArchInfoWithoutExtract_PrintsUsage_ExitsOne()
    {
        // usage 守卫：`archinfo` 裸命令（无 extract 子命令/图纸路径）不得裸抛——rc=1 + 用法指引。
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("用法:", ew.ToString());
    }
}
