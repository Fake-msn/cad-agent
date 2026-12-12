using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

public class DeepReadPreflightTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deepread-pre-" + Guid.NewGuid().ToString("N"));
    private readonly Func<IEnumerable<string>> _origProcs = DeepReadPreflight.ProcessNames;
    private readonly string? _origRuntime = Environment.GetEnvironmentVariable("CADAGENT_RUNTIME");
    private readonly string? _origFonts = Environment.GetEnvironmentVariable("CADAGENT_FONT_PATHS");

    public DeepReadPreflightTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        DeepReadPreflight.ProcessNames = _origProcs;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", _origRuntime);
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", _origFonts);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private DrawingSession DrawingWithFont(string shxName)
    {
        string path = Path.Combine(_dir, "font-" + Guid.NewGuid().ToString("N") + ".dxf");
        var doc = new ACadSharp.CadDocument();
        var style = new ACadSharp.Tables.TextStyle("T") { Filename = shxName };
        doc.TextStyles.Add(style);
        using (var fs = File.Create(path))
            new ACadSharp.IO.DxfWriter(fs, doc, false).Write();
        return DrawingSession.Load(path);
    }

    [Fact]
    public void CheckFonts_MissingShx_ReportsHint()
    {
        string fonts = Path.Combine(_dir, "fonts");
        Directory.CreateDirectory(fonts);
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", fonts);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("definitely-missing.shx"));
        Assert.False(r.Ok);
        Assert.Contains("definitely-missing.shx", r.MissingHint);
    }

    [Fact]
    public void CheckFonts_PresentInExtraPath_IsOk()
    {
        string fonts = Path.Combine(_dir, "fonts");
        Directory.CreateDirectory(fonts);
        File.WriteAllText(Path.Combine(fonts, "present.shx"), "x");
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", fonts);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("present.shx"));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void CollectInputs_MapsRuntimeCensusOptOutAndForeign()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "notepad" };
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        var i = DeepReadPreflight.CollectInputs(new[] { "semantic", "scan" },
            DrawingWithFont("whatever.shx"), tchClassCount: 3257);
        Assert.True(i.RuntimeIsAcad);
        Assert.Equal(3257, i.TchClassCount);
        Assert.False(i.UserOptedOut);
        Assert.False(i.ForeignInstanceRunning);
    }

    [Fact]
    public void CollectInputs_ForeignAcadDetected_AndOptOutFlag()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "Acad" };
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        var i = DeepReadPreflight.CollectInputs(new[] { "semantic", "scan", "--no-deep" },
            DrawingWithFont("whatever.shx"), 10);
        Assert.True(i.ForeignInstanceRunning);
        Assert.True(i.UserOptedOut);
    }

    [Fact]
    public void CollectInputs_NonAcadRuntime_IsNotAcad()
    {
        DeepReadPreflight.ProcessNames = () => Array.Empty<string>();
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");
        var i = DeepReadPreflight.CollectInputs(Array.Empty<string>(), DrawingWithFont("whatever.shx"), 1);
        Assert.False(i.RuntimeIsAcad);
    }
}
