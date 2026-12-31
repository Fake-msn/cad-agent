using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// TCH overlay 侧车（&lt;projectDir&gt;/.cadagent/tch-overlay.json）：working copy 丢失 TCH 载荷后
/// 二次加载仍可渲染已解类。约定镜像 <see cref="UnparsedCensusStore"/> / <see cref="TarchDecodeStore"/>：
/// SourcePath+SourceHash 失配/损坏一律 fail-closed 空；Save 尽力写 + 原子写；单文件多源互斥限制同前者。
/// </summary>
public static class TchOverlayStore
{
    private sealed record PointDto(double X, double Y);
    private sealed record PolylineDto(IReadOnlyList<PointDto> Points, bool Closed);
    private sealed record WallDto(string Handle, string DxfClass, string? Layer, string? Space,
        IReadOnlyList<PolylineDto> Polylines, bool? Hatch = null, bool? HatchFill = null,
        double? HatchScale = null, double? HatchAngleRad = null, uint? HatchTrueColor = null,
        string? HatchLayer = null);
    private sealed record Sidecar(string SourcePath, string SourceHash,
        IReadOnlyList<WallDto> Walls, IReadOnlyList<TarchDecodedRecord> DimRecords,
        string? Producer = null, IReadOnlyList<TchTextRecord>? Texts = null,
        IReadOnlyList<WallDto>? Openings = null, IReadOnlyList<WallDto>? Columns = null,
        IReadOnlyList<WallDto>? CurtainWalls = null, IReadOnlyList<WallDto>? Spaces = null,
        IReadOnlyList<WallDto>? Ruptures = null, IReadOnlyList<WallDto>? Slabs = null,
        IReadOnlyList<WallDto>? LineStairs = null, IReadOnlyList<WallDto>? RectStairs = null,
        IReadOnlyList<WallDto>? Handrails = null, IReadOnlyList<WallDto>? CableTrays = null,
        IReadOnlyList<WallDto>? EFittings = null,
        IReadOnlyList<WallDto>? Pipes = null, IReadOnlyList<WallDto>? PipeFittings = null,
        IReadOnlyList<WallDto>? PipeValves = null, IReadOnlyList<WallDto>? Flanges = null,
        IReadOnlyList<WallDto>? DoubleLinePipes = null,
        IReadOnlyList<WallDto>? Equipments = null,
        IReadOnlyList<WallDto>? PathArrays = null,
        IReadOnlyList<WallDto>? BlockInserts = null,
        IReadOnlyList<WallDto>? WaterTanks = null,
        IReadOnlyList<WallDto>? Rects = null,
        bool? ConfigMissing = null);

    /// <summary>写入侧车标（"CadAgent/&lt;版本&gt;"）：仅可观测；载入忽略，不参与信任判定。</summary>
    private static readonly string ProducerId =
        "CadAgent/" + (typeof(TchOverlayStore).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(TchOverlayStore).Assembly.GetName().Version?.ToString() ?? "unknown");

    private static string SidecarPath(string projectDir) =>
        Path.Combine(projectDir, ".cadagent", "tch-overlay.json");

    private static string HashOf(string sourcePath)
    {
        using var fs = File.OpenRead(sourcePath);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>
    /// 载入（fail-closed）：SourcePath+SourceHash 全匹配且载荷元素全合法才返回 overlay；
    /// sidecar 缺失/损坏/源变化/元素非法（null 元素、必填字段缺失、列表字段 null）→ 一律 Empty。
    /// </summary>
    public static TchOverlay Load(string projectDir, string sourcePath)
    {
        string p = SidecarPath(projectDir);
        if (!File.Exists(p) || !File.Exists(sourcePath)) return TchOverlay.Empty;
        try
        {
            var sc = JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(p), TarchJson.Opts);
            if (sc == null || sc.SourcePath != Path.GetFullPath(sourcePath)
                || sc.SourceHash != HashOf(sourcePath)
                || sc.Walls == null || sc.DimRecords == null)
                return TchOverlay.Empty;
            var walls = sc.Walls.Select(ToGeomRecord).ToList();
            // 镜像 TarchDecodeStore.ValidateRecords：null 元素/必填缺失/列表字段 null → 判损坏降级 Empty，
            // 绝不把坏记录递给下游（T3/T4 消费 DimRecords 时会直接取字段）。
            foreach (TarchDecodedRecord r in sc.DimRecords)
                if (r is null || string.IsNullOrEmpty(r.Handle) || string.IsNullOrEmpty(r.DxfClass)
                    || r.TextItems is null || r.Properties is null || r.Warnings is null)
                    throw new InvalidOperationException("Invalid tch-overlay dim record");
            // 旧侧车缺 texts → 空数组兼容；出现元素则逐项校验（原文/坐标/字高/旋转必须合法）。
            var texts = new List<TchTextRecord>();
            if (sc.Texts is not null)
            {
                foreach (TchTextRecord t in sc.Texts)
                {
                    if (t is null || string.IsNullOrWhiteSpace(t.Handle) || string.IsNullOrWhiteSpace(t.DxfClass)
                        || t.Text is null
                        || !double.IsFinite(t.X) || !double.IsFinite(t.Y)
                        || !double.IsFinite(t.Height) || t.Height <= 0
                        || !double.IsFinite(t.RotationRad))
                        throw new InvalidOperationException("Invalid tch-overlay text record");
                    texts.Add(t);
                }
            }
            // 旧侧车缺 openings/columns/curtainWalls → 空数组兼容；出现元素则逐项校验（与墙几何同口径）。
            var openings = new List<TchGeomRecord>();
            if (sc.Openings is not null)
            {
                foreach (WallDto o in sc.Openings) openings.Add(ToGeomRecord(o));
            }
            var columns = new List<TchGeomRecord>();
            if (sc.Columns is not null)
            {
                foreach (WallDto c in sc.Columns) columns.Add(ToGeomRecord(c));
            }
            var curtainWalls = new List<TchGeomRecord>();
            if (sc.CurtainWalls is not null)
            {
                foreach (WallDto cw in sc.CurtainWalls) curtainWalls.Add(ToGeomRecord(cw));
            }
            var spaces = new List<TchGeomRecord>();
            if (sc.Spaces is not null)
            {
                foreach (WallDto sp in sc.Spaces) spaces.Add(ToGeomRecord(sp));
            }
            var ruptures = new List<TchGeomRecord>();
            if (sc.Ruptures is not null)
            {
                foreach (WallDto rp in sc.Ruptures) ruptures.Add(ToGeomRecord(rp));
            }
            var slabs = new List<TchGeomRecord>();
            if (sc.Slabs is not null)
            {
                foreach (WallDto sl in sc.Slabs) slabs.Add(ToGeomRecord(sl));
            }
            var lineStairs = new List<TchGeomRecord>();
            if (sc.LineStairs is not null)
            {
                foreach (WallDto ls in sc.LineStairs) lineStairs.Add(ToGeomRecord(ls));
            }
            var rectStairs = new List<TchGeomRecord>();
            if (sc.RectStairs is not null)
            {
                foreach (WallDto rs in sc.RectStairs) rectStairs.Add(ToGeomRecord(rs));
            }
            var handrails = new List<TchGeomRecord>();
            if (sc.Handrails is not null)
            {
                foreach (WallDto hr in sc.Handrails) handrails.Add(ToGeomRecord(hr));
            }
            var cableTrays = new List<TchGeomRecord>();
            if (sc.CableTrays is not null)
            {
                foreach (WallDto ct in sc.CableTrays) cableTrays.Add(ToGeomRecord(ct));
            }
            var efittings = new List<TchGeomRecord>();
            if (sc.EFittings is not null)
            {
                foreach (WallDto ef in sc.EFittings) efittings.Add(ToGeomRecord(ef));
            }
            var pipes = new List<TchGeomRecord>();
            if (sc.Pipes is not null)
            {
                foreach (WallDto pi in sc.Pipes) pipes.Add(ToGeomRecord(pi));
            }
            var pipeFittings = new List<TchGeomRecord>();
            if (sc.PipeFittings is not null)
            {
                foreach (WallDto pf in sc.PipeFittings) pipeFittings.Add(ToGeomRecord(pf));
            }
            var pipeValves = new List<TchGeomRecord>();
            if (sc.PipeValves is not null)
            {
                foreach (WallDto pv in sc.PipeValves) pipeValves.Add(ToGeomRecord(pv));
            }
            var flanges = new List<TchGeomRecord>();
            if (sc.Flanges is not null)
            {
                foreach (WallDto fl in sc.Flanges) flanges.Add(ToGeomRecord(fl));
            }
            var doubleLinePipes = new List<TchGeomRecord>();
            if (sc.DoubleLinePipes is not null)
            {
                foreach (WallDto dp in sc.DoubleLinePipes) doubleLinePipes.Add(ToGeomRecord(dp));
            }
            var equipments = new List<TchGeomRecord>();
            if (sc.Equipments is not null)
            {
                foreach (WallDto eq in sc.Equipments) equipments.Add(ToGeomRecord(eq));
            }
            var pathArrays = new List<TchGeomRecord>();
            if (sc.PathArrays is not null)
            {
                foreach (WallDto pa in sc.PathArrays) pathArrays.Add(ToGeomRecord(pa));
            }
            var blockInserts = new List<TchGeomRecord>();
            if (sc.BlockInserts is not null)
            {
                foreach (WallDto bi in sc.BlockInserts) blockInserts.Add(ToGeomRecord(bi));
            }
            var waterTanks = new List<TchGeomRecord>();
            if (sc.WaterTanks is not null)
            {
                foreach (WallDto wt in sc.WaterTanks) waterTanks.Add(ToGeomRecord(wt));
            }
            var rects = new List<TchGeomRecord>();
            if (sc.Rects is not null)
            {
                foreach (WallDto rc in sc.Rects) rects.Add(ToGeomRecord(rc));
            }
            return new TchOverlay(walls, sc.DimRecords)
            {
                Texts = texts, Openings = openings, Columns = columns, CurtainWalls = curtainWalls,
                Spaces = spaces, Ruptures = ruptures, Slabs = slabs, LineStairs = lineStairs, RectStairs = rectStairs,
                Handrails = handrails, CableTrays = cableTrays, EFittings = efittings,
                Pipes = pipes, PipeFittings = pipeFittings,
                PipeValves = pipeValves, Flanges = flanges, DoubleLinePipes = doubleLinePipes,
                Equipments = equipments, PathArrays = pathArrays, BlockInserts = blockInserts,
                WaterTanks = waterTanks, Rects = rects,
                ConfigMissing = sc.ConfigMissing ?? false,
            };
        }
        catch { return TchOverlay.Empty; }
    }

    private static TchGeomRecord ToGeomRecord(WallDto w)
    {
        if (w is null || string.IsNullOrWhiteSpace(w.Handle) || string.IsNullOrWhiteSpace(w.DxfClass)
            || w.Polylines is null)
            throw new InvalidOperationException("Invalid tch-overlay wall entry");
        var polylines = w.Polylines.Select(pl =>
        {
            if (pl is null || pl.Points is null)
                throw new InvalidOperationException("Invalid tch-overlay polyline entry");
            return new TchGeomPolyline(pl.Points.Select(pt =>
                pt is null ? throw new InvalidOperationException("Invalid tch-overlay point")
                : (pt.X, pt.Y)).ToList(), pl.Closed);
        }).ToList();
        if (w.HatchScale is double hs && !double.IsFinite(hs)) throw new InvalidOperationException("Invalid hatch scale");
        if (w.HatchAngleRad is double ha && !double.IsFinite(ha)) throw new InvalidOperationException("Invalid hatch angle");
        return new TchGeomRecord(w.Handle, w.DxfClass, w.Layer, w.Space, polylines)
        {
            Hatch = w.Hatch ?? false,
            HatchFill = w.HatchFill ?? false,
            HatchScale = w.HatchScale ?? 0,
            HatchAngleRad = w.HatchAngleRad ?? 0,
            HatchTrueColor = w.HatchTrueColor ?? 0,
            HatchLayer = w.HatchLayer,
        };
    }

    private static WallDto ToWallDto(TchGeomRecord w) => new(
        w.Handle, w.DxfClass, w.Layer, w.Space,
        w.Polylines.Select(pl => new PolylineDto(
            pl.Points.Select(pt => new PointDto(pt.X, pt.Y)).ToList(), pl.Closed)).ToList(),
        w.Hatch ? true : null, w.HatchFill ? true : null,
        w.Hatch ? w.HatchScale : null, w.Hatch ? w.HatchAngleRad : null,
        w.Hatch ? w.HatchTrueColor : null, w.Hatch ? w.HatchLayer : null);

    /// <summary>
    /// 写 sidecar（幂等复写）：camelCase + 枚举字符串 + WhenWritingNull（同 <see cref="TarchJson.Opts"/>）。
    /// 尽力写：只读项目/占用/路径不支持 → false 不抛；原子写（tmp + Move overwrite）不损既有 sidecar。
    /// </summary>
    /// <returns>true=已落盘；false=尽力写失败（权限/占用/不支持），sidecar 保持原状。</returns>
    public static bool Save(string projectDir, string sourcePath, TchOverlay overlay)
    {
        try
        {
            string p = SidecarPath(projectDir);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            var sc = new Sidecar(
                Path.GetFullPath(sourcePath),
                HashOf(sourcePath),
                overlay.Walls.Select(ToWallDto).ToList(),
                overlay.DimRecords.ToList(),
                ProducerId,
                overlay.Texts.ToList(),
                overlay.Openings.Select(ToWallDto).ToList(),
                overlay.Columns.Select(ToWallDto).ToList(),
                overlay.CurtainWalls.Select(ToWallDto).ToList(),
                overlay.Spaces.Select(ToWallDto).ToList(),
                overlay.Ruptures.Select(ToWallDto).ToList(),
                overlay.Slabs.Select(ToWallDto).ToList(),
                overlay.LineStairs.Select(ToWallDto).ToList(),
                overlay.RectStairs.Select(ToWallDto).ToList(),
                overlay.Handrails.Select(ToWallDto).ToList(),
                overlay.CableTrays.Select(ToWallDto).ToList(),
                overlay.EFittings.Select(ToWallDto).ToList(),
                overlay.Pipes.Select(ToWallDto).ToList(),
                overlay.PipeFittings.Select(ToWallDto).ToList(),
                overlay.PipeValves.Select(ToWallDto).ToList(),
                overlay.Flanges.Select(ToWallDto).ToList(),
                overlay.DoubleLinePipes.Select(ToWallDto).ToList(),
                overlay.Equipments.Select(ToWallDto).ToList(),
                overlay.PathArrays.Select(ToWallDto).ToList(),
                overlay.BlockInserts.Select(ToWallDto).ToList(),
                overlay.WaterTanks.Select(ToWallDto).ToList(),
                overlay.Rects.Select(ToWallDto).ToList(),
                overlay.ConfigMissing ? true : null);
            string tmp = p + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(sc, TarchJson.Opts));
            File.Move(tmp, p, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
