using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>切片#6 T3：设计说明层数扫描——只作 0.5 证据披露，不拦截。</summary>
public class DesignNoteFloorScannerTests
{
    private static WalkedEntity Text(string handle, string value) =>
        new(new TextEntity { Value = value, Height = 250, InsertPoint = (XYZ)new XY(0, 0) },
            handle, "0dt", 0, 0, "S0", new[] { (0d, 0d) });

    [Fact]
    public void Scan_AboveAndBelow_ExtractsBothWithLowConfidence()
    {
        var r = DesignNoteFloorScanner.Scan(new[]
        {
            Text("t1", "本工程地上18层，地下2层"),
        });
        var e = Assert.Single(r);
        Assert.Equal(18, e.Above);
        Assert.Equal(2, e.Below);
        Assert.Equal("t1", e.Handle);
        Assert.Equal(0.5, e.Confidence);
        Assert.Contains("地上18层", e.Text);
    }

    [Fact]
    public void Scan_NoMatch_ReturnsEmpty()
    {
        Assert.Empty(DesignNoteFloorScanner.Scan(new[] { Text("t2", "详见大样图") }));
    }

    [Fact]
    public void Scan_OnlyAbove_ReturnsBelowNull()
    {
        var e = Assert.Single(DesignNoteFloorScanner.Scan(new[] { Text("t3", "共6层住宅") }));
        Assert.Equal(6, e.Above);
        Assert.Null(e.Below);
    }
}
