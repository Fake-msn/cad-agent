using System.Text.Json;
using CadAgent.Cli;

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
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "archinfo", "report.md")));
    }

    [Fact]
    public void Extract_MissingDrawing_ExitsOneWithMessage()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "extract", Path.Combine(_dir, "nope.dwg"), "--project", _dir, "--no-explode" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("不存在", ew.ToString());
    }
}
