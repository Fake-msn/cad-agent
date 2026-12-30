using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_LINESTAIR 标本断言（Batch 22 分母）：2 有样标本 53/53 实例解出
/// （arch-s1 8、arch-s3 45；arch-s2/elec-tdbe-01/02 0），楼梯侧边/踏步/折断符号线段进入 overlay.LineStairs。
/// </summary>
public class TchLineStairSpecimenTests
{
    // 与生产 DrawingSession.LoadDwg 同口径：先从 TchObjects 解 TDbConfig，再把真实 cfg 传给
    // TchLineStairDecoder / TchOverlayDecoder（否则 TchLineStairDecoder 的 SingleSectionControl
    // fail-closed 守卫被整条跳过，标本测试与生产行为不等价）。
    private static TchGlobalConfig? ReadConfig(DwgReader reader)
    {
        TchGlobalConfig? config = null;
        foreach (var o in reader.TchObjects)
        {
            if (!o.DxfClassName.Equals("TCH_DBCONFIG", StringComparison.OrdinalIgnoreCase)
                && !o.DxfClassName.Equals("TDbConfig", StringComparison.OrdinalIgnoreCase)) continue;
            config = TchConfigDecoder.Decode(o.ClassBytes, o.TextBytes);
            if (config is not null) break;
        }
        return config;
    }

    private static (int Total, int Ok, int Fail, List<TchLineStairGeom> Geoms, TchOverlay Overlay, TchGlobalConfig? Config) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        TchGlobalConfig? cfg = ReadConfig(reader);
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchLineStairGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_LINESTAIR", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchLineStairGeom? g = TchLineStairDecoder.Decode(p.ClassBytes, p.TextBytes, cfg);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc, cfg);
        return (total, ok, fail, geoms, overlay, cfg);
    }

    [SkippableFact]
    public void ArchS1_LineStairCensus_8Of8_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay, cfg) = Scan(path!);
        Assert.NotNull(cfg);
        // 实测 TDbConfig（arch-s1）：ver=11 / RoomDisplayFlag=19 / AreaPrecision=2 / ConfigFlags=0x0。
        // ConfigFlags bit5=0 → SingleSectionControl=false → 3 条 TwoDFlag==3 不被生产守卫拒绝，53/53 分母成立。
        Assert.Equal(11, cfg!.Version);
        Assert.Equal(0u, cfg.ConfigFlags);
        Assert.False(cfg.SingleSectionControl);

        Assert.Equal(8, total);
        Assert.Equal(8, ok);
        Assert.Equal(0, fail);
        Assert.Equal(8, overlay.LineStairs.Count);
        Assert.All(overlay.LineStairs, r => Assert.Equal("TCH_LINESTAIR", r.DxfClass));
        Assert.All(overlay.LineStairs, r => Assert.Null(r.Space));
        Assert.Equal(5, geoms.Count(g => g.TwoDFlag == 1));
        Assert.Equal(3, geoms.Count(g => g.TwoDFlag == 3));
        Assert.All(geoms, g =>
        {
            Assert.Equal(10, g.Version);
            Assert.Equal(4, g.StairOwn);
            Assert.Equal(3, g.LineOwn);
            Assert.True(g.StepNum is 9 or 10);
            Assert.Equal(5u, g.Flags190);
            Assert.False(g.IsAscent);
            Assert.True(g.HasSlant);
            Assert.Equal(260.0, g.StepWidth);
            Assert.True(g.StairWidth > 0);
            Assert.True(g.Segments.Count >= 11);
            Assert.All(g.Segments, s =>
            {
                Assert.Equal(2, s.Count);
                Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
            });
        });

        TchLineStairGeom s2D08 = geoms[0];
        Assert.Equal(65974.2825051881, s2D08.OriginX, 6);
        Assert.Equal(168631.15673008517, s2D08.OriginY, 6);
        Assert.Equal(1500.03, s2D08.OriginZ, 6);
        Assert.Equal(0.0, s2D08.Rotation);
        Assert.Equal(9, s2D08.StepNum);
        Assert.Equal(11, s2D08.Segments.Count);
        Assert.Equal(67374.2825051876, s2D08.Segments[1][0].X, 6); // origin.x + stairWidth
        Assert.Equal(170711.15673008517, s2D08.Segments[0][1].Y, 6); // origin.y + 260*8

        TchLineStairGeom s2D63 = geoms.Single(g => g.TwoDFlag == 3 && Math.Abs(g.OriginX - 59786.5014367519) < 1e-6);
        Assert.Equal(3.141592653589793, s2D63.Rotation, 9);
        Assert.Equal(23, s2D63.Segments.Count);
    }

    [SkippableFact]
    public void ArchS3_LineStairCensus_45Of45_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay, cfg) = Scan(path!);
        Assert.NotNull(cfg);
        // 实测 TDbConfig（arch-s3）：ver=8 / RoomDisplayFlag=19 / AreaPrecision=2 / ConfigFlags=0x0。
        Assert.Equal(8, cfg!.Version);
        Assert.Equal(0u, cfg.ConfigFlags);
        Assert.False(cfg.SingleSectionControl);

        Assert.Equal(45, total);
        Assert.Equal(45, ok);
        Assert.Equal(0, fail);
        Assert.Equal(45, overlay.LineStairs.Count);
        Assert.All(overlay.LineStairs, r => Assert.Equal("TCH_LINESTAIR", r.DxfClass));
        Assert.All(overlay.LineStairs, r => Assert.Null(r.Space));
        Assert.Equal(31, geoms.Count(g => g.TwoDFlag == 1));
        Assert.Equal(14, geoms.Count(g => g.TwoDFlag == 3));
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(3, g.StairOwn);
            Assert.Equal(2, g.LineOwn);
            Assert.Equal(5u, g.Flags190);
            Assert.False(g.IsAscent);
            Assert.True(g.StepNum >= 6);
            Assert.Equal(260.0, g.StepWidth);
            Assert.True(g.Segments.Count >= 8);
            Assert.All(g.Segments, s => Assert.Equal(2, s.Count));
        });

        TchLineStairGeom sample = geoms[0];
        Assert.Equal(18799.9658398959, sample.OriginX, 6);
        Assert.Equal(997339.6865133371, sample.OriginY, 6);
        Assert.Equal(3.1415926535899756, sample.Rotation, 9);
        Assert.Equal(10, sample.StepNum);
        Assert.Equal(12, sample.Segments.Count);
        Assert.Equal(18799.9658398959, sample.Segments[0][0].X, 3);
        Assert.Equal(997339.6865133371, sample.Segments[0][0].Y, 3);
        // rotation=π：perp=(0,-1)，side0 end=(x, y-2340)
        Assert.Equal(18799.9658398959, sample.Segments[0][1].X, 3);
        Assert.Equal(994999.6865133371, sample.Segments[0][1].Y, 3);

        TchLineStairGeom breakStair = geoms.Single(g => g.TwoDFlag == 3
            && Math.Abs(g.OriginX - 18799.965839895893) < 1e-6
            && Math.Abs(g.OriginY - 397339.3730266752) < 1e-6);
        Assert.Equal(0.3427090612784673, breakStair.BreakStart, 9);
        Assert.Equal(0.6572909387215327, breakStair.BreakEnd, 9);
        Assert.Equal(23, breakStair.Segments.Count);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoLineStairPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
        {
            using var reader = new DwgReader(path!);
            var doc = reader.Read();
            TchGlobalConfig? cfg = ReadConfig(reader);
            int payloads = reader.TchPayloads.Items.Count(p =>
                string.Equals(p.DxfClassName, "TCH_LINESTAIR", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc, cfg);
            // 零分母：payload 数与 overlay 记录数都必须为 0（label 保留在循环变量里供失败定位）。
            Assert.Equal(0, payloads);
            Assert.Empty(overlay.LineStairs);
        }
    }

    // —— Batch 23 四个新分支的真实数据覆盖（legacy ver8 内联扩展 / ver9 mode0x10 / 2DFlag 2 / 2DFlag 4）——

    [SkippableFact]
    public void TchExtra_LineStairCensus_65Of65_Ver8Ver9And2DFlag2And4()
    {
        var files = new (string? Path, string Label, int Total, int Ok, int Ver5, int Ver8, int Ver9, int F1, int F2, int F3, int F4)[]
        {
            (TarchSpecimens.TchExtraArch1p0928(), "arch-1p-0928", 6, 6, 0, 6, 0, 6, 0, 0, 0),
            (TarchSpecimens.TchExtraArchB1718(), "arch-b17-18", 6, 6, 6, 0, 0, 5, 0, 1, 0),
            (TarchSpecimens.TchExtraArchB1737(), "arch-b17-37", 6, 6, 6, 0, 0, 5, 1, 0, 0),
            (TarchSpecimens.TchExtraArchJt19(), "arch-jt-19", 11, 11, 11, 0, 0, 10, 1, 0, 0),
            (TarchSpecimens.TchExtraStruct2pStair(), "struct-2p-stair", 36, 36, 0, 0, 36, 11, 5, 15, 5),
            (TarchSpecimens.ElecNotext(), "elec-notext", 8, 0, 0, 0, 0, 0, 0, 0, 0),
        };
        Skip.If(files.Any(f => f.Path is null), "tch-extra 标本不在场");

        int total = 0, ok = 0, fail = 0, overlayCount = 0;
        var geoms = new List<TchLineStairGeom>();
        foreach (var (path, label, expectTotal, expectOk, expectVer5, expectVer8, expectVer9, expectF1, expectF2, expectF3, expectF4) in files)
        {
            var (t, o, f, gs, overlay, cfg) = Scan(path!);
            Assert.Equal(expectTotal, t);
            Assert.Equal(expectOk, o);
            Assert.Equal(expectTotal - expectOk, f);
            Assert.Equal(expectOk, overlay.LineStairs.Count);
            // 每张 tch-extra 图纸的 TDbConfig 都实测 ConfigFlags=0x0（bit5=0 → 不触发单剖切 fail-closed）。
            Assert.NotNull(cfg);
            Assert.Equal(0u, cfg!.ConfigFlags);
            Assert.False(cfg.SingleSectionControl);
            // 逐文件分布（不只合计）：跨文件补偿性误分类会在此处变红。
            Assert.Equal(expectVer5, gs.Count(g => g.Version == 5));
            Assert.Equal(expectVer8, gs.Count(g => g.Version == 8));
            Assert.Equal(expectVer9, gs.Count(g => g.Version == 9));
            Assert.Equal(expectF1, gs.Count(g => g.TwoDFlag == 1));
            Assert.Equal(expectF2, gs.Count(g => g.TwoDFlag == 2));
            Assert.Equal(expectF3, gs.Count(g => g.TwoDFlag == 3));
            Assert.Equal(expectF4, gs.Count(g => g.TwoDFlag == 4));
            total += t; ok += o; fail += f; overlayCount += overlay.LineStairs.Count;
            geoms.AddRange(gs);
        }

        // 分母由本测试实测得出（非照抄 plan 自述）：73 条中 65 条可读解出、8 条 fail-closed。
        Assert.Equal(73, total);
        Assert.Equal(65, ok);
        Assert.Equal(8, fail);
        Assert.Equal(65, overlayCount);

        // 四个 Batch 23 新分支必须被真实数据命中（不只是合成覆盖）。
        Assert.Equal(6, geoms.Count(g => g.Version == 8));   // legacy ver8 内联扩展（arch-1p-0928）
        Assert.Equal(36, geoms.Count(g => g.Version == 9));  // ver9 mode0x10 文本流（struct-2p-stair）
        Assert.Equal(7, geoms.Count(g => g.TwoDFlag == 2));  // b17-37 1 + jt-19 1 + struct-2p-stair 5
        Assert.Equal(5, geoms.Count(g => g.TwoDFlag == 4));  // struct-2p-stair 5
        Assert.True(geoms.Count(g => g.TwoDFlag is 2 or 4) > 0);

        Assert.All(geoms, g => Assert.All(g.Segments, s =>
            Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)))));
    }

    [SkippableFact]
    public void TchExtra_ElecNotext_StreamPayloadsWithoutTextStream_AllFailClosed()
    {
        string? path = TarchSpecimens.ElecNotext();
        Skip.If(path is null, "elec-notext 标本不在场");
        using var reader = new DwgReader(path);
        reader.Read();
        TchGlobalConfig? cfg = ReadConfig(reader);
        var stairs = reader.TchPayloads.Items
            .Where(p => string.Equals(p.DxfClassName, "TCH_LINESTAIR", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(8, stairs.Count);
        // 8 条均为 ver=10 stream 容器且无文本流 → DecodeStream 要求 textStream 非空 → fail-closed。
        Assert.All(stairs, p =>
        {
            Assert.Equal(10, p.ClassBytes[0]);
            Assert.True(p.TextBytes is null || p.TextBytes.Length == 0);
            Assert.Null(TchLineStairDecoder.Decode(p.ClassBytes, p.TextBytes, cfg));
        });
    }
}
