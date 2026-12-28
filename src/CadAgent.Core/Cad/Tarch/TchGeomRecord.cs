namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH 实体几何折线（世界坐标、已由解码器解出；闭合标记）。</summary>
public sealed record TchGeomPolyline(IReadOnlyList<(double X, double Y)> Points, bool Closed);

/// <summary>TCH 实体几何记录（按类解码产物；Space=null 模型空间，非 null 不注入模型场景）。</summary>
public sealed record TchGeomRecord(
    string Handle,
    string DxfClass,
    string? Layer,
    string? Space,
    IReadOnlyList<TchGeomPolyline> Polylines)
{
    /// <summary>TCH_SPACE 填充标志（HasHatch：+0x2a8 bit7）；false 时其余 Hatch* 无意义。</summary>
    public bool Hatch { get; init; }
    public bool HatchFill { get; init; }
    public double HatchScale { get; init; }
    public double HatchAngleRad { get; init; }
    public uint HatchTrueColor { get; init; }
    public string? HatchLayer { get; init; }
}
