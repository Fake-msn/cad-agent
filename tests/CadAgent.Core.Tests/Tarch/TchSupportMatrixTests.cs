using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchSupportMatrixTests
{
    [Theory]
    [InlineData("TCH_WALL", true)]
    [InlineData("tch_wall", true)]
    [InlineData(" TCH_DIMENSION2 ", true)]
    [InlineData("TCH_OPENING", true)]
    [InlineData(" tch_opening ", true)]
    [InlineData("TCH_COLUMN", true)]
    [InlineData(" tch_column ", true)]
    [InlineData("TCH_CURTAIN_WALL", true)]
    [InlineData(" tch_curtain_wall ", true)]
    [InlineData("TCH_SPACE", true)]
    [InlineData(" tch_space ", true)]
    [InlineData("TCH_RUPTURE", true)]
    [InlineData(" tch_rupture ", true)]
    [InlineData("TCH_SLAB", true)]
    [InlineData(" tch_slab ", true)]
    [InlineData("TCH_LINESTAIR", true)]
    [InlineData(" tch_linestair ", true)]
    [InlineData("TCH_RECTSTAIR", true)]
    [InlineData(" tch_rectstair ", true)]
    [InlineData("TCH_HANDRAIL", true)]
    [InlineData(" tch_handrail ", true)]
    [InlineData("TCH_CABLETRY", true)]
    [InlineData(" tch_cabletry ", true)]
    [InlineData("TCH_EFITTING", true)]
    [InlineData(" tch_efitting ", true)]
    [InlineData("TCH_PIPE", true)]
    [InlineData(" tch_pipe ", true)]
    [InlineData("TCH_PIPEFITTING", true)]
    [InlineData(" tch_pipefitting ", true)]
    [InlineData("TCH_PIPEVALVE", true)]
    [InlineData(" tch_pipevalve ", true)]
    [InlineData("TCH_FLANGE", true)]
    [InlineData(" tch_flange ", true)]
    [InlineData("TCH_DOUBLELINEPIPE", true)]
    [InlineData(" tch_doublelinepipe ", true)]
    [InlineData("TCH_EQUIPMENT", true)]
    [InlineData(" tch_equipment ", true)]
    [InlineData("TCH_PATH_ARRAY", true)]
    [InlineData(" tch_path_array ", true)]
    [InlineData("TCH_BLOCK_INSERT", true)]
    [InlineData(" tch_block_insert ", true)]
    [InlineData("TCH_WATERTANK", true)]
    [InlineData(" tch_watertank ", true)]
    [InlineData("TCH_RECT", true)]
    [InlineData(" tch_rect ", true)]
    [InlineData("TCH_TEXT", true)]
    [InlineData("TCH_MULTILEADER", true)]
    [InlineData("TCH_DRAWINGNAME", true)]
    [InlineData("TCH_ELEVATION", true)]
    [InlineData("TCH_MTEXT", true)]
    [InlineData("TCH_ARROW", true)]
    [InlineData("TCH_SYMB_SECTION", true)]
    [InlineData("TCH_RADIUSDIM", true)]
    [InlineData("TCH_DRAWINGINDEX", true)]
    [InlineData("TCH_INDEXPOINTER", true)]
    [InlineData("TCH_AXIS_LABEL", true)]
    [InlineData("TCH_COORD", true)]
    [InlineData("TCH_ERRORMSG", true)]
    [InlineData("TCH_NORTHTHUMB", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("ACDBLINE", false)]
    public void IsSupported_MatchesLitClassesCaseInsensitive(string className, bool expected)
    {
        Assert.Equal(expected, TchSupportMatrix.Instance.IsSupported(className));
    }

    [Fact]
    public void IsSupported_Null_IsFalse()
    {
        Assert.False(TchSupportMatrix.Instance.IsSupported(null!));
    }

    [Fact]
    public void Instance_ImplementsISupportMatrix_WithThirtySevenLitEntriesAndEvidence()
    {
        Assert.IsAssignableFrom<ISupportMatrix>(TchSupportMatrix.Instance);
        IReadOnlyList<TchSupportEntry> lit = TchSupportMatrix.Instance.Supported;
        Assert.Equal(37, lit.Count);
        Assert.Contains(lit, e => e.DxfClassName == "TCH_WALL" && e.Decoder.Length > 0 && e.Evidence.Length > 0);
        Assert.Contains(lit, e => e.DxfClassName == "TCH_DIMENSION2" && e.Decoder.Length > 0 && e.Evidence.Length > 0);
        Assert.Contains(lit, e => e.DxfClassName == "TCH_TEXT" && e.Decoder == "TchTextDecoder" && e.Evidence.Contains("882/882"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_MULTILEADER" && e.Decoder == "TchMultiLeaderDecoder" && e.Evidence.Contains("741/741"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_DRAWINGNAME" && e.Decoder == "TchDrawingNameDecoder" && e.Evidence.Contains("81/81"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_ELEVATION" && e.Decoder == "TchElevationDecoder" && e.Evidence.Contains("601/601"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_MTEXT" && e.Decoder == "TchMTextDecoder" && e.Evidence.Contains("37/37"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_ARROW" && e.Decoder == "TchArrowDecoder" && e.Evidence.Contains("477/477"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_SYMB_SECTION" && e.Decoder == "TchSectionDecoder" && e.Evidence.Contains("4/4"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_RADIUSDIM" && e.Decoder == "TchRadiusDimDecoder" && e.Evidence.Contains("85/85"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_DRAWINGINDEX" && e.Decoder == "TchDrawingIndexDecoder" && e.Evidence.Contains("79/79"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_INDEXPOINTER" && e.Decoder == "TchIndexPointerDecoder" && e.Evidence.Contains("74/74"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_AXIS_LABEL" && e.Decoder == "TchAxisLabelDecoder" && e.Evidence.Contains("22/22"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_COORD" && e.Decoder == "TchCoordDecoder" && e.Evidence.Contains("15/15"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_ERRORMSG" && e.Decoder == "TchPromptMarkDecoder" && e.Evidence.Contains("2/2"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_NORTHTHUMB" && e.Decoder == "TchNorthThumbDecoder" && e.Evidence.Contains("2/2"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_OPENING" && e.Decoder == "TchOpeningDecoder" && e.Evidence.Contains("348/348"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_COLUMN" && e.Decoder == "TchColumnDecoder" && e.Evidence.Contains("278/278"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_CURTAIN_WALL" && e.Decoder == "TchCurtainWallDecoder" && e.Evidence.Contains("200/200"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_SPACE" && e.Decoder == "TchSpaceDecoder" && e.Evidence.Contains("138/138"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_RUPTURE" && e.Decoder == "TchRuptureDecoder" && e.Evidence.Contains("74/74"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_SLAB" && e.Decoder == "TchSlabDecoder" && e.Evidence.Contains("5/5"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_LINESTAIR" && e.Decoder == "TchLineStairDecoder"
            && e.Evidence.Contains("53/53") && e.Evidence.Contains("65/65")
            && e.Evidence.Contains("tch-extra"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_RECTSTAIR" && e.Decoder == "TchRectStairDecoder" && e.Evidence.Contains("17/17"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_HANDRAIL" && e.Decoder == "TchHandRailDecoder" && e.Evidence.Contains("30/30"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_CABLETRY" && e.Decoder == "TchCableTrayDecoder" && e.Evidence.Contains("30/30"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_EFITTING" && e.Decoder == "TchEFittingDecoder" && e.Evidence.Contains("19/19"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_PIPE" && e.Decoder == "TchPipeDecoder" && e.Evidence.Contains("15/15"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_PIPEFITTING" && e.Decoder == "TchPipeFittingDecoder" && e.Evidence.Contains("35/35"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_PIPEVALVE" && e.Decoder == "TchPipeValveDecoder" && e.Evidence.Contains("4/4"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_FLANGE" && e.Decoder == "TchFlangeDecoder" && e.Evidence.Contains("4/4"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_DOUBLELINEPIPE" && e.Decoder == "TchDoubleLinePipeDecoder" && e.Evidence.Contains("2/2"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_EQUIPMENT" && e.Decoder == "TchEquipmentDecoder"
            && e.Evidence.Contains("202/202") && e.Evidence.Contains("arch-s1 15") && e.Evidence.Contains("arch-s3 121")
            && e.Evidence.Contains("elec-tdbe-02 66") && e.Evidence.Contains("块引用未重建"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_PATH_ARRAY" && e.Decoder == "TchPathArrayDecoder"
            && e.Evidence.Contains("12/12") && e.Evidence.Contains("arch-s1 3") && e.Evidence.Contains("arch-s2 9")
            && e.Evidence.Contains("块引用阵列未重建"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_BLOCK_INSERT" && e.Decoder == "TchBlockInsertDecoder"
            && e.Evidence.Contains("8/8") && e.Evidence.Contains("arch-s1 8")
            && e.Evidence.Contains("块引用未重建"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_WATERTANK" && e.Decoder == "TchWaterTankDecoder"
            && e.Evidence.Contains("1/1") && e.Evidence.Contains("arch-s3 1")
            && e.Evidence.Contains("平面主矩形"));
        Assert.Contains(lit, e => e.DxfClassName == "TCH_RECT" && e.Decoder == "TchRectDecoder"
            && e.Evidence.Contains("1/1") && e.Evidence.Contains("elec-tdbe-01 1")
            && e.Evidence.Contains("矩形轮廓") && e.Evidence.Contains("RectFlag"));
    }
}
