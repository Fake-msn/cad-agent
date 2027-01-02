using ACadSharp.IO;
using CadAgent.Core.Cad;
using CadAgent.Data;
using CadAgent.Data.Tests;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// 3c T2 真机集成测试（本机 ZWCAD 2025）。无 ZWCAD 环境：dotnet test --filter Category!=RequiresZwcad。
/// </summary>
[Trait("Category", "RequiresZwcad")]
[Collection("ZwcadLive")]
public class ZwcadRuntimeTests : IDisposable
{
    private readonly string _dxf;
    private readonly string _dwg = Path.Combine(Path.GetTempPath(), $"zwcad-{Guid.NewGuid():N}.dwg");
    public ZwcadRuntimeTests()
    {
        // T9 复审第四轮 New-4：真机类**显式**声明需要真实 COM 激活（装配级默认是 fail-loud 桩）。
        ZwcadRuntime.CreateComInstance = TestComActivationGuard.AllowRealComActivation();
        _dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
    }

    public void Dispose()
    {
        // T9 复审第四轮 New-4：还原 fail-loud 默认（不得把真实激活泄漏给后续单测）。
        TestComActivationGuard.RestoreFailLoudDefault();
        File.Delete(_dxf);
        if (File.Exists(_dwg)) File.Delete(_dwg);
    }

    [LiveLaneFact]
    public void GetInfo_Available_Version()
    {
        using var rt = new ZwcadRuntime();
        var info = rt.GetInfo();
        Assert.True(info.Available);
        Assert.Equal("ZWCAD", info.Vendor);
        Assert.False(string.IsNullOrEmpty(info.Version));
    }

    [LiveLaneFact]
    public void OpenSaveAs_RoundTrip_EntityCountPreserved()
    {
        using var rt = new ZwcadRuntime();
        rt.Open(_dxf);
        rt.SaveAs(_dwg);
        rt.Close(false);
        Assert.True(File.Exists(_dwg));
        var source = DrawingSession.Load(_dxf);
        using var reader = new DwgReader(_dwg);
        var exported = reader.Read();
        Assert.Equal(source.Summarize().Entities.Count, exported.Entities.Count());
    }
}