namespace CadAgent.Core.Cad.Tarch;

/// <summary>已点亮类登记项（解析支持矩阵，spec §11）：DXF 类名 + 解码器 + 实测证据。</summary>
public sealed record TchSupportEntry(string DxfClassName, string Decoder, string Evidence);

/// <summary>
/// 解析支持矩阵（View 层点亮首个切片）：按 DXF 类名判定「已支持」。
/// 点亮口径（R-2）：解码器已入库且 5 标本实测解出率 100%、产物进入 View 渲染模型；
/// 其余天正类（TCH_SLAB/…）保持未点亮。
/// 纯静态登记表：零 I/O、零 ACadSharp 依赖。
/// </summary>
public sealed class TchSupportMatrix : ISupportMatrix
{
    // 静态字段初始化按源码顺序执行：Entries 必须先于 Instance（Instance 构造时读取 Entries）。
    private static readonly TchSupportEntry[] Entries =
    {
        new("TCH_WALL", "TchWallGeomDecoder",
            "arch-s1 305/305、arch-s3 696/696、elec-tdbe-01 40/40（#66 TchGeomServiceTests）"),
        new("TCH_DIMENSION2", "TchEncDim2Decoder/TchDim2V5Decoder",
            "arch-s1 668/668、arch-s3 136/136、elec-tdbe-01 6/6（#65 解码器单测+golden）"),
        new("TCH_TEXT", "TchTextDecoder",
            "5 标本 882/882（arch-s1 240、arch-s2 43、arch-s3 506、elec-tdbe-01 48、elec-tdbe-02 45）"),
        new("TCH_MULTILEADER", "TchMultiLeaderDecoder",
            "5 标本 741/741（arch-s1 166、arch-s2 17、arch-s3 340、elec-tdbe-01 28、elec-tdbe-02 190）"),
        new("TCH_DRAWINGNAME", "TchDrawingNameDecoder",
            "5 标本 81/81（arch-s1 32、arch-s2 1、arch-s3 14、elec-tdbe-01 33、elec-tdbe-02 1）"),
        new("TCH_ELEVATION", "TchElevationDecoder",
            "5 标本 601/601（arch-s1 320、arch-s2 23、arch-s3 258；elec-tdbe-01/02 0）"),
        new("TCH_MTEXT", "TchMTextDecoder",
            "5 标本 37/37（arch-s1 3、arch-s3 33、elec-tdbe-01 1；arch-s2/elec-tdbe-02 0）"),
        new("TCH_ARROW", "TchArrowDecoder",
            "3 有样标本 477/477（arch-s1 142、arch-s2 13（另 text2 13）、arch-s3 322；elec-tdbe-01/02 0）"),
        new("TCH_SYMB_SECTION", "TchSectionDecoder",
            "2 有样标本 4/4（arch-s1 3、arch-s3 1；其余 0；每条双端 2 记录）"),
        new("TCH_RADIUSDIM", "TchRadiusDimDecoder",
            "1 有样标本 arch-s3 85/85（其余 0；legacy own=1 flags=0 默认文本 R9000）"),
        new("TCH_DRAWINGINDEX", "TchDrawingIndexDecoder",
            "2 有样标本 79/79（arch-s1 73、arch-s3 6；其余 0；索引/图号/比例多记录）"),
        new("TCH_INDEXPOINTER", "TchIndexPointerDecoder",
            "2 有样标本 74/74（arch-s1 29、arch-s3 45；其余 0；Up/Down + 索引/图号 + 子索引对多记录）"),
        new("TCH_AXIS_LABEL", "TchAxisLabelDecoder",
            "2 有样标本 22/22（arch-s1 20、arch-s3 2；其余 0；轴号标签 53+21 条文本）"),
        new("TCH_COORD", "TchCoordDecoder",
            "1 有样标本 arch-s2 15/15（其余 0；X/Y 坐标文本 15×2 条）"),
        new("TCH_ERRORMSG", "TchPromptMarkDecoder",
            "2 有样标本 2/2（arch-s3 1、elec-tdbe-02 1；其余 0；文本 重合的墙体，均块内）"),
        new("TCH_NORTHTHUMB", "TchNorthThumbDecoder",
            "2 有样标本 2/2（arch-s1 1、arch-s3 1；其余 0；北向符号文本串空，空文本记录点亮）"),
        new("TCH_OPENING", "TchOpeningDecoder",
            "3 有样标本 348/348（arch-s1 63、arch-s3 265、elec-tdbe-01 20；其余 0；平面轮廓矩形）"),
        new("TCH_COLUMN", "TchColumnDecoder",
            "3 有样标本 278/278（arch-s1 46、arch-s3 214、elec-tdbe-01 18；其余 0；闭合截面轮廓折线）"),
        new("TCH_CURTAIN_WALL", "TchCurtainWallDecoder",
            "2 有样标本 200/200（arch-s1 57、arch-s3 143；其余 0；墙基类中心线折线）"),
        new("TCH_SPACE", "TchSpaceDecoder",
            "2 有样标本 138/138（arch-s1 10、arch-s3 128；其余 0；房间边界折线）"),
        new("TCH_RUPTURE", "TchRuptureDecoder",
            "2 有样标本 74/74（arch-s1 62、arch-s3 12；其余 0；折断符号分段折线）"),
        new("TCH_SLAB", "TchSlabDecoder",
            "1 有样标本 arch-s3 5/5（其余 0；平板主边界+孔闭合折线）"),
        new("TCH_LINESTAIR", "TchLineStairDecoder",
            "2 有样标本 53/53（arch-s1 8、arch-s3 45；其余 0）+ tch-extra 6 标本 73 条中 65/65 可读解出"
            + "（ver8 6、ver9 36、2DFlag2 7、2DFlag4 5；elec-notext 8 条无文本流 fail-closed）；直线楼梯侧边/踏步/折断符号"),
        new("TCH_RECTSTAIR", "TchRectStairDecoder",
            "2 有样标本 17/17（arch-s1 9、arch-s3 8；其余 0；两跑直线楼梯+平台轮廓）"),
        new("TCH_HANDRAIL", "TchHandRailDecoder",
            "2 有样标本 30/30（arch-s1 4、arch-s3 26；其余 0；两侧边折线+首尾连线）"),
        new("TCH_CABLETRY", "TchCableTrayDecoder",
            "2 有样标本 30/30（elec-tdbe-01 7、elec-tdbe-02 23；其余 0；矩形轮廓 4 条开放边折线）"),
        new("TCH_EFITTING", "TchEFittingDecoder",
            "2 有样标本 19/19（elec-tdbe-01 3、elec-tdbe-02 16；其余 0；弯头 7 段/三通 10 段轮廓开放边折线）"),
        new("TCH_PIPE", "TchPipeDecoder",
            "1 有样标本 arch-s3 15/15（其余 4 标本 0；水平直线中心线开放折线）"),
        new("TCH_PIPEFITTING", "TchPipeFittingDecoder",
            "1 有样标本 arch-s3 35/35（其余 4 标本 0；定位点标记 1 点折线）"),
        new("TCH_PIPEVALVE", "TchPipeValveDecoder",
            "1 有样标本 arch-s3 4/4（其余 4 标本 0；插入定位点 1 点折线；块引用未重建）"),
        new("TCH_FLANGE", "TchFlangeDecoder",
            "1 有样标本 arch-s3 4/4（其余 4 标本 0；定位点 1 点折线；terminal 焊缝/法兰线未重建）"),
        new("TCH_DOUBLELINEPIPE", "TchDoubleLinePipeDecoder",
            "1 有样标本 arch-s3 2/2（其余 4 标本 0；中心线 + ±Width/2 双线 3 条 2 点开放折线）"),
        new("TCH_EQUIPMENT", "TchEquipmentDecoder",
            "3 有样标本 202/202（arch-s1 15、arch-s3 121、elec-tdbe-02 66；其余 2 标本 0；插入定位点 1 点折线；块引用未重建）"),
        new("TCH_PATH_ARRAY", "TchPathArrayDecoder",
            "2 有样标本 12/12（arch-s1 3、arch-s2 9；其余 3 标本 0；路径折线开放折线；块引用阵列未重建）"),
        new("TCH_BLOCK_INSERT", "TchBlockInsertDecoder",
            "1 有样标本 arch-s1 8/8（其余 4 标本 0；插入定位点 1 点折线；块引用未重建）"),
        new("TCH_WATERTANK", "TchWaterTankDecoder",
            "1 有样标本 arch-s3 1/1（其余 4 标本 0；平面主矩形+孔矩形闭合折线）"),
        new("TCH_RECT", "TchRectDecoder",
            "1 有样标本 elec-tdbe-01 1/1（其余 4 标本 0；矩形轮廓闭合折线 + RectFlag 1/2/3 对角线开放折线；标本 RectFlag=0 仅轮廓，对角线为合成覆盖）"),
    };

    public static readonly TchSupportMatrix Instance = new();

    private readonly HashSet<string> _lit =
        new(Entries.Select(e => e.DxfClassName), StringComparer.OrdinalIgnoreCase);

    private TchSupportMatrix() { }

    /// <summary>已点亮类（确定性顺序 = 登记顺序）。</summary>
    public IReadOnlyList<TchSupportEntry> Supported => Entries;

    public bool IsSupported(string cppClassName) =>
        !string.IsNullOrWhiteSpace(cppClassName) && _lit.Contains(cppClassName.Trim());
}
