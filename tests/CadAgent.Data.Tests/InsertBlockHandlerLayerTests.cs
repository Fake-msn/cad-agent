using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Data.Handlers;

namespace CadAgent.Data.Tests;

public class InsertBlockHandlerLayerTests : IDisposable
{
    private readonly List<string> _paths = new();

    public void Dispose()
    {
        foreach (var p in _paths)
            try { File.Delete(p); } catch { }
    }

    private (CadAgent.Data.DrawingSession Session, string BlockName) NewSessionWithBlock()
    {
        string path = Path.Combine(Path.GetTempPath(), "insert-layer-" + Guid.NewGuid().ToString("N") + ".dxf");
        File.WriteAllText(path, "0\nSECTION\n2\nBLOCKS\n0\nBLOCK\n8\n0\n2\nLAMP\n70\n0\n10\n0\n20\n0\n30\n0\n3\nLAMP\n1\n\n0\nENDBLK\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n");
        _paths.Add(path);
        return (CadAgent.Data.DrawingSession.Load(path), "LAMP");
    }

    [Fact]
    public void Apply_WithLayerParam_SetsInsertLayer()
    {
        var (session, block) = NewSessionWithBlock();
        // 非默认层名才有判别力：layer 参数被忽略时 insert.Layer 会是默认 "0" → 本例必红。
        string json = JsonSerializer.Serialize(new { block, x = 100, y = 200, layer = "LIGHT" });
        var result = new InsertBlockHandler().Apply(session, JsonDocument.Parse(json).RootElement);
        Assert.True(result.Ok);
        var insert = session.Doc.Entities.OfType<Insert>().Single();
        Assert.Equal("LIGHT", insert.Layer.Name);
    }

    [Fact]
    public void Apply_WithoutLayerParam_KeepsDefaultLayer()
    {
        var (session, block) = NewSessionWithBlock();
        string json = JsonSerializer.Serialize(new { block, x = 100, y = 200 });
        var result = new InsertBlockHandler().Apply(session, JsonDocument.Parse(json).RootElement);
        Assert.True(result.Ok);
        var insert = session.Doc.Entities.OfType<Insert>().Single();
        Assert.Equal("0", insert.Layer.Name);     // ACadSharp 默认层 0
    }
}
