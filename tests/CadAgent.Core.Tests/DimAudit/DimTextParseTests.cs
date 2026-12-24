using CadAgent.Core.Cad.DimAudit;

namespace CadAgent.Core.Tests.DimAudit;

public class DimTextParseTests
{
    [Theory]
    [InlineData(3000.0, "3000")]
    [InlineData(125.5, "125.5")]
    [InlineData(24.5, "24.5")]
    [InlineData(-0.0, "0")]
    [InlineData(double.NaN, "")]
    [InlineData(0.00004, "0")]
    public void FormatDimensionNumber_MatchesUpstreamDigits(double v, string expected)
        => Assert.Equal(expected, DimTextParse.FormatDimensionNumber(v));

    [Theory]
    [InlineData("4x500=2000", 2000.0)]
    [InlineData("4×500=2000", 2000.0)]
    [InlineData("bldDEPTH=50'-0\"", 600.0)]
    [InlineData("12'-6 1/2\"", 150.5)]
    [InlineData("6\"", 6.0)]
    [InlineData("1200", 1200.0)]
    public void ParseDimPhysicalValue_PortVectors(string raw, double expected)
        => Assert.Equal(expected, DimTextParse.ParseDimPhysicalValue(raw)!.Value, 6);

    [Fact]
    public void ParseDimPhysicalValue_Garbage_ReturnsNull()
        => Assert.Null(DimTextParse.ParseDimPhysicalValue("abc"));

    [Theory]
    [InlineData("TYP", true)]
    [InlineData("EQ", true)]
    [InlineData("REF (TYP)", true)]
    [InlineData("均分", true)]
    [InlineData("1200", false)]
    [InlineData("", true)]
    public void IsStandardDimAnnotation_PortVectors(string s, bool expected)
        => Assert.Equal(expected, DimTextParse.IsStandardDimAnnotation(s));

    [Theory]
    [InlineData("10～15m", true)]
    [InlineData("100~200", true)]
    [InlineData("支护滞后掌子面10～15m进行", true)]
    [InlineData("1200", false)]
    public void IsDescriptiveOrRangeDim_PortVectors(string s, bool expected)
        => Assert.Equal(expected, DimTextParse.IsDescriptiveOrRangeDim(s));

    [Theory]
    [InlineData("", 3000.0, "3000")]
    [InlineData("L=<>mm", 125.0, "L=125mm")]
    [InlineData("<> (TYP)", 10.0, "10 (TYP)")]
    [InlineData("10500", 10000.0, "10500")]
    public void ResolveOverrideText_SubstitutesPlaceholder(string ov, double num, string expected)
        => Assert.Equal(expected, DimTextParse.ResolveOverrideText(ov, num));

    [Fact]
    public void ParseFirstNumber_FindsSignedLeadingNumber()
    {
        Assert.Equal(125.0, DimTextParse.ParseFirstNumber("L=125mm"));
        Assert.Null(DimTextParse.ParseFirstNumber("无数字"));
    }
}
