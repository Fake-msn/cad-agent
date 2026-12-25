namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH 实体几何折线（世界坐标、已由解码器解出；闭合标记）。</summary>
public sealed record TchGeomPolyline(IReadOnlyList<(double X, double Y)> Points, bool Closed);

/// <summary>TCH 实体几何记录（按类解码产物；Space=null 模型空间，非 null 不注入模型场景）。</summary>
public sealed record TchGeomRecord(
    string Handle,
    string DxfClass,
    string? Layer,
    string? Space,
    IReadOnlyList<TchGeomPolyline> Polylines);
