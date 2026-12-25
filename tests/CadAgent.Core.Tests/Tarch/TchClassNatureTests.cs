using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchClassNatureTests
{
    [Theory]
    [InlineData("TCH_TEXT", true)]
    [InlineData("tch_multileader", true)]
    [InlineData(" TCH_DRAWINGNAME ", true)]
    [InlineData("TCH_DIMENSION2", true)]
    [InlineData("TCH_ELEVATION", true)]
    [InlineData("TCH_OPENING", false)]
    [InlineData("TCH_COLUMN", false)]
    [InlineData("TCH_WALL", false)]
    [InlineData("TCH_SPACE", false)]
    [InlineData("TCH_RECT", false)]
    [InlineData("TCH_UNKNOWN_FUTURE", false)]
    [InlineData("ACDBLINE", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void IsAnnotationOnly_WhiteListAndFailSafeDefault(string className, bool expected)
    {
        Assert.Equal(expected, TchClassNature.IsAnnotationOnly(className));
        Assert.Equal(!expected, TchClassNature.IsGeometryOccupying(className));
    }

    [Fact]
    public void IsAnnotationOnly_Null_IsFalse_AndGeometryOccupying_IsTrue()
    {
        Assert.False(TchClassNature.IsAnnotationOnly(null));
        Assert.True(TchClassNature.IsGeometryOccupying(null));
    }
}
