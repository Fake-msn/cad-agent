namespace CadAgent.Data.Tests.Tarch;

public class TarchGoldenTests
{
    [Fact]
    public void Elec01_Golden_Has_Counts_And_Sample_118F1()
    {
        var g = TarchGolden.Load("elec-tdbe-01");
        Assert.Equal(205, g.MatchedTotal);
        Assert.False(g.Truncated);
        var s = g.Samples.Single(x => x.Handle == "118F1");
        Assert.Equal("TCH_DRAWINGNAME", s.DxfClass);
        Assert.Equal(225, s.RawBytesLen);
        Assert.Contains("1:100", s.TextItems);
    }

    [Fact]
    public void Arch_Golden_Truncation_Flags_Recorded()
    {
        Assert.True(TarchGolden.Load("arch-s1").Truncated);
        Assert.False(TarchGolden.Load("arch-s2").Truncated);
        Assert.Equal(121, TarchGolden.Load("arch-s2").MatchedTotal);
    }
}
