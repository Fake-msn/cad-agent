using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// DrawingSession 携带的已解 TCH 产物（点亮类）：TCH_WALL 几何 + TCH_DIMENSION2 量测记录
/// + TCH_TEXT / TCH_MTEXT / TCH_MULTILEADER / TCH_DRAWINGNAME / TCH_ELEVATION / TCH_ARROW / TCH_SYMB_SECTION / TCH_RADIUSDIM 文本标注记录
/// + TCH_OPENING 平面轮廓几何 + TCH_COLUMN 截面轮廓几何 + TCH_CURTAIN_WALL 中心线几何 + TCH_SPACE 房间边界几何
/// + TCH_RUPTURE 折断符号几何 + TCH_SLAB 平板边界几何 + TCH_LINESTAIR 直线楼梯几何 + TCH_RECTSTAIR 矩形楼梯几何
/// + TCH_HANDRAIL 独立栏杆几何 + TCH_CABLETRY 桥架几何 + TCH_EFITTING 电气附件几何
/// + TCH_PIPE 管线中心线几何 + TCH_PIPEFITTING 管件定位点几何
/// + TCH_PIPEVALVE 阀门插入定位点几何 + TCH_FLANGE 法兰定位点几何 + TCH_DOUBLELINEPIPE 双线管中心线/双线几何
/// + TCH_EQUIPMENT 设备插入定位点几何 + TCH_PATH_ARRAY 路径折线几何 + TCH_BLOCK_INSERT 块插入定位点几何
/// + TCH_WATERTANK 水箱平面矩形几何 + TCH_RECT 矩形轮廓几何。
/// 只含已点亮类；其余天正类不进 overlay（仍按 census 未解析披露）。不可变。
/// </summary>
public sealed record TchOverlay(
    IReadOnlyList<TchGeomRecord> Walls,
    IReadOnlyList<TarchDecodedRecord> DimRecords)
{
    /// <summary>TCH_TEXT / TCH_MTEXT / TCH_MULTILEADER / TCH_DRAWINGNAME / TCH_ELEVATION / TCH_ARROW 文本标注记录（init 默认空，位置构造兼容既有调用；Arrow text2 句柄带 #2 后缀）。</summary>
    public IReadOnlyList<TchTextRecord> Texts { get; init; } = Array.Empty<TchTextRecord>();

    /// <summary>TCH_OPENING 平面轮廓几何记录（init 默认空，位置构造兼容既有调用；句柄与 DxfClass="TCH_OPENING"）。</summary>
    public IReadOnlyList<TchGeomRecord> Openings { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_COLUMN 截面轮廓几何记录（init 默认空，位置构造兼容既有调用；句柄与 DxfClass="TCH_COLUMN"）。</summary>
    public IReadOnlyList<TchGeomRecord> Columns { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_CURTAIN_WALL 中心线几何记录（init 默认空，位置构造兼容既有调用；句柄与 DxfClass="TCH_CURTAIN_WALL"；bulge 弧已采样）。</summary>
    public IReadOnlyList<TchGeomRecord> CurtainWalls { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_SPACE 房间边界几何记录（init 默认空，位置构造兼容既有调用；句柄与 DxfClass="TCH_SPACE"；主边界+孔，bulge 弧已采样）。</summary>
    public IReadOnlyList<TchGeomRecord> Spaces { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_RUPTURE 折断符号几何记录（init 默认空；句柄与 DxfClass="TCH_RUPTURE"；每段 6 点锯齿或 2 点直线开放折线）。</summary>
    public IReadOnlyList<TchGeomRecord> Ruptures { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_SLAB 平板边界几何记录（init 默认空；句柄与 DxfClass="TCH_SLAB"；主边界+孔闭合折线）。</summary>
    public IReadOnlyList<TchGeomRecord> Slabs { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_LINESTAIR 直线楼梯几何记录（init 默认空；句柄与 DxfClass="TCH_LINESTAIR"；侧边+踏步线/折断符号开放折线）。</summary>
    public IReadOnlyList<TchGeomRecord> LineStairs { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>
    /// TDbConfig（TCH_DBCONFIG / TDbConfig）未解出或解码失败的披露标记（不参与 IsEmpty / 支持矩阵判定）。
    /// 为 true 时房间文本按默认口径产出（RoomDisplayFlag=1、AreaPrecision=2）：即「1 条面积 + m²」
    /// 静默变成「1 条房间名 + 1 条无单位面积」。调用方必须据此披露，不得当成与有 config 时等价。
    /// </summary>
    public bool ConfigMissing { get; init; }

    /// <summary>TCH_RECTSTAIR 矩形楼梯几何记录（init 默认空；句柄与 DxfClass="TCH_RECTSTAIR"；两跑楼梯开放折线 + 平台闭合折线）。</summary>
    public IReadOnlyList<TchGeomRecord> RectStairs { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_HANDRAIL 独立栏杆几何记录（init 默认空；句柄与 DxfClass="TCH_HANDRAIL"；两侧边开放折线 + 首尾连线）。</summary>
    public IReadOnlyList<TchGeomRecord> Handrails { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_CABLETRY 桥架几何记录（init 默认空；句柄与 DxfClass="TCH_CABLETRY"；矩形轮廓 4 条开放边折线）。</summary>
    public IReadOnlyList<TchGeomRecord> CableTrays { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_EFITTING 电气附件几何记录（init 默认空；句柄与 DxfClass="TCH_EFITTING"；弯头 7 段 / 三通 10 段轮廓开放边折线）。</summary>
    public IReadOnlyList<TchGeomRecord> EFittings { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_PIPE 管线中心线几何记录（init 默认空；句柄与 DxfClass="TCH_PIPE"；Start→End 2 点开放折线）。</summary>
    public IReadOnlyList<TchGeomRecord> Pipes { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_PIPEFITTING 管件定位点几何记录（init 默认空；句柄与 DxfClass="TCH_PIPEFITTING"；单位置点标记 1 点折线；模型空间渲染为定位标记（×），非真实符号几何）。</summary>
    public IReadOnlyList<TchGeomRecord> PipeFittings { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_PIPEVALVE 阀门插入定位点几何记录（init 默认空；DxfClass="TCH_PIPEVALVE"；1 点折线，块引用未重建；模型空间渲染为定位标记（×），非真实符号几何）。</summary>
    public IReadOnlyList<TchGeomRecord> PipeValves { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_FLANGE 法兰定位点几何记录（init 默认空；DxfClass="TCH_FLANGE"；1 点折线，terminal 焊缝/法兰线未重建；模型空间渲染为定位标记（×），非真实符号几何）。</summary>
    public IReadOnlyList<TchGeomRecord> Flanges { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_DOUBLELINEPIPE 双线管几何记录（init 默认空；DxfClass="TCH_DOUBLELINEPIPE"；中心线 + ±Width/2 双线，3 条 2 点开放折线）。</summary>
    public IReadOnlyList<TchGeomRecord> DoubleLinePipes { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_EQUIPMENT 设备插入定位点几何记录（init 默认空；DxfClass="TCH_EQUIPMENT"；1 点折线，块引用未重建；模型空间渲染为定位标记（×），非真实符号几何）。</summary>
    public IReadOnlyList<TchGeomRecord> Equipments { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_PATH_ARRAY 路径阵列路径折线几何记录（init 默认空；DxfClass="TCH_PATH_ARRAY"；TGGePoly2D 路径顶点 open 折线，块引用阵列未重建）。</summary>
    public IReadOnlyList<TchGeomRecord> PathArrays { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_BLOCK_INSERT 天正块插入定位点几何记录（init 默认空；DxfClass="TCH_BLOCK_INSERT"；1 点折线，块引用未重建；模型空间渲染为定位标记（×），非真实符号几何）。</summary>
    public IReadOnlyList<TchGeomRecord> BlockInserts { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_WATERTANK 水箱平面矩形几何记录（init 默认空；DxfClass="TCH_WATERTANK"；主矩形+孔矩形闭合折线；其余 DrawPlan 细节未重建）。</summary>
    public IReadOnlyList<TchGeomRecord> WaterTanks { get; init; } = Array.Empty<TchGeomRecord>();

    /// <summary>TCH_RECT 矩形轮廓几何记录（init 默认空；DxfClass="TCH_RECT"；闭合矩形轮廓折线 + RectFlag 对角线开放折线）。</summary>
    public IReadOnlyList<TchGeomRecord> Rects { get; init; } = Array.Empty<TchGeomRecord>();

    public static readonly TchOverlay Empty =
        new(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>());

    public bool IsEmpty => Walls.Count == 0 && DimRecords.Count == 0 && Texts.Count == 0
        && Openings.Count == 0 && Columns.Count == 0 && CurtainWalls.Count == 0 && Spaces.Count == 0
        && Ruptures.Count == 0 && Slabs.Count == 0 && LineStairs.Count == 0 && RectStairs.Count == 0
        && Handrails.Count == 0 && CableTrays.Count == 0 && EFittings.Count == 0
        && Pipes.Count == 0 && PipeFittings.Count == 0
        && PipeValves.Count == 0 && Flanges.Count == 0 && DoubleLinePipes.Count == 0
        && Equipments.Count == 0 && PathArrays.Count == 0 && BlockInserts.Count == 0
        && WaterTanks.Count == 0 && Rects.Count == 0;
}
