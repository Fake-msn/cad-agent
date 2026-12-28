using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// 终审 Important #3：working 分支 sidecar 缺失/升级窗口不得持久假称「已解析显示」——
/// persisted census 非空且 persistedTch 缺失/空、源存在时从源 DWG 重建 overlay；
/// 源不存在维持 persistedTch ?? Empty；persistedTch 非空时直接沿用（不重读源）。
/// </summary>
public class TchOverlaySourceRebuildTests
{
    [SkippableFact]
    public void WorkingBranch_PersistedCensus_NoOverlaySidecar_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);

            // 首载物化 working + 解码出 40 墙 / 6 量测。
            var first = DrawingSession.Load(dwgCopy);
            Assert.True(File.Exists(DrawingSession.WorkingPathFor(dwgCopy)));
            Assert.Equal(40, first.TchOverlay.Walls.Count);
            Assert.Equal(6, first.TchOverlay.DimRecords.Count);
            Assert.Equal(20, first.TchOverlay.Openings.Count);

            // 模拟侧车缺失/损坏（persistedTch=null）的二次打开：working 已存在 → 从源重建 overlay。
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, persistedTch: null);

            Assert.Equal(DrawingSession.WorkingPathFor(dwgCopy), reopened.SourcePath);
            Assert.Equal(40, reopened.TchOverlay.Walls.Count);
            Assert.Equal(6, reopened.TchOverlay.DimRecords.Count);
            Assert.Equal(20, reopened.TchOverlay.Openings.Count);
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_DIMENSION2"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_OPENING"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_OldSidecarWithoutTexts_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-text").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);

            // PR #67 旧侧车：仅墙/量测，无 texts；census 含 TCH_TEXT → 源重建补齐文本记录。
            var oldOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords);
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, oldOverlay);

            Assert.Equal(48, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_TEXT"));
            Assert.Equal(28, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_MULTILEADER"));
            Assert.Equal(33, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_DRAWINGNAME"));
            Assert.Equal(1, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_MTEXT"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_MTEXT"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_TEXT"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_MULTILEADER"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_DRAWINGNAME"));
            Assert.Equal(40, reopened.TchOverlay.Walls.Count);
            Assert.Equal(6, reopened.TchOverlay.DimRecords.Count);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutOpenings_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-opening").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(20, first.TchOverlay.Openings.Count);

            // Batch 13 旧侧车：walls/dims/texts 齐全，但缺 openings → 源重建补齐 20 门窗轮廓。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(20, reopened.TchOverlay.Openings.Count);
            Assert.Equal(40, reopened.TchOverlay.Walls.Count);
            Assert.Equal(6, reopened.TchOverlay.DimRecords.Count);
            Assert.True(reopened.TchSupport.IsSupported("TCH_OPENING"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutColumns_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-column").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(18, first.TchOverlay.Columns.Count);

            // Batch 14 旧侧车：walls/dims/texts/openings 齐全，但缺 columns → 源重建补齐 18 柱截面。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
                Openings = first.TchOverlay.Openings.ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(18, reopened.TchOverlay.Columns.Count);
            Assert.Equal(20, reopened.TchOverlay.Openings.Count);
            Assert.Equal(40, reopened.TchOverlay.Walls.Count);
            Assert.Equal(6, reopened.TchOverlay.DimRecords.Count);
            Assert.True(reopened.TchSupport.IsSupported("TCH_COLUMN"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_OPENING"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutMultiLeaderTexts_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-ml").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            // PR #68 旧侧车：含 walls/dims/TCH_TEXT，但无 TCH_MULTILEADER 记录 → 源重建补齐。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass == "TCH_TEXT").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(28, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_MULTILEADER"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_MULTILEADER"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_TEXT"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PersistedOverlayMissingWalls_RebuildsFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-walls").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            var noWalls = new TchOverlay(Array.Empty<TchGeomRecord>(), first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
            };
            Assert.False(noWalls.Texts.Count == 0);

            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, noWalls);

            Assert.Equal(40, reopened.TchOverlay.Walls.Count);
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_SourceUnreadableWhenRebuildNeeded_KeepsPersistedOverlay()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-corrupt").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            var noWalls = new TchOverlay(Array.Empty<TchGeomRecord>(), first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
            };
            File.WriteAllText(dwgCopy, "corrupted source"); // 源不可读 + working 已物化

            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, noWalls);

            Assert.Same(noWalls, reopened.TchOverlay);
            Assert.False(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutDrawingName_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-dn").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            // PR #69 旧侧车：walls/dims/TEXT/ML 齐全，但缺 TCH_DRAWINGNAME → 源重建补齐。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_DRAWINGNAME").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(33, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_DRAWINGNAME"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_DRAWINGNAME"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_MULTILEADER"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_TEXT"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutElevation_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS1();
        Skip.If(specimen is null, "arch-s1 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-elev").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s1.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(320, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_ELEVATION"));

            // 旧侧车（Batch 3 口径）：walls/dims/TEXT/ML/DN 齐全，但缺 TCH_ELEVATION → 源重建补齐。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_ELEVATION").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(320, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_ELEVATION"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_ELEVATION"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_DIMENSION2"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutMText_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-mtext").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(1, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_MTEXT"));

            // Batch 4 旧侧车：walls/dims/TEXT/ML/DN/Elevation 口径，但缺 TCH_MTEXT → 源重建补齐。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_MTEXT").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(1, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_MTEXT"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_MTEXT"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_TEXT"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_DRAWINGNAME"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutArrow_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS2();
        Skip.If(specimen is null, "arch-s2 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-arrow").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s2.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(26, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_ARROW"));

            // Batch 5 旧侧车：其余齐全但缺 TCH_ARROW → 源重建补齐（13 条 text1 + 13 条 text2#2）。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_ARROW").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(26, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_ARROW"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_ARROW"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_TEXT"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutSectionAndRadiusDim_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "arch-s3 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-sec").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s3.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(2, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_SYMB_SECTION"));
            Assert.Equal(85, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_RADIUSDIM"));

            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t =>
                    t.DxfClass != "TCH_SYMB_SECTION" && t.DxfClass != "TCH_RADIUSDIM").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(2, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_SYMB_SECTION"));
            Assert.Equal(85, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_RADIUSDIM"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_SYMB_SECTION"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_RADIUSDIM"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutDrawingIndex_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS1();
        Skip.If(specimen is null, "arch-s1 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-di").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s1.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(81, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_DRAWINGINDEX"));

            // 旧侧车口径：其余齐全但缺 TCH_DRAWINGINDEX → 源重建补齐（73 索引 + 8 比例 #3）。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_DRAWINGINDEX").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(81, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_DRAWINGINDEX"));
            Assert.Equal(8, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_DRAWINGINDEX" && t.Handle.EndsWith("#3")));
            Assert.True(reopened.TchSupport.IsSupported("TCH_DRAWINGINDEX"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_TEXT"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutIndexPointer_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "arch-s3 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-ip").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s3.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(126, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_INDEXPOINTER"));

            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_INDEXPOINTER").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(126, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_INDEXPOINTER"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_INDEXPOINTER"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_DRAWINGINDEX"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutAxisLabel_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "arch-s3 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-ax").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s3.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(21, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_AXIS_LABEL"));

            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_AXIS_LABEL").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(21, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_AXIS_LABEL"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_AXIS_LABEL"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_INDEXPOINTER"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutCoord_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS2();
        Skip.If(specimen is null, "arch-s2 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-co").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s2.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(30, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_COORD"));

            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t => t.DxfClass != "TCH_COORD").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(30, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_COORD"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_COORD"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_ARROW"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutErrorMsgAndNorthThumb_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "arch-s3 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-nv").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s3.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(1, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_ERRORMSG"));
            Assert.Equal(1, first.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_NORTHTHUMB"));

            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.Where(t =>
                    t.DxfClass != "TCH_ERRORMSG" && t.DxfClass != "TCH_NORTHTHUMB").ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(1, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_ERRORMSG"));
            Assert.Equal(1, reopened.TchOverlay.Texts.Count(t => t.DxfClass == "TCH_NORTHTHUMB"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_ERRORMSG"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_NORTHTHUMB"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void WorkingBranch_PersistedCensus_NoOverlaySidecar_SourceMissing_KeepsEmptyOverlay()
    {
        string dwg = DxfFixture.CreateTempDwg(DxfFixture.AddSampleLine);
        string working = DrawingSession.WorkingPathFor(dwg);
        try
        {
            DrawingSession.Load(dwg); // 物化 working
            File.Delete(dwg); // 源不存在
            var census = new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_WALL", 2) });

            var session = DrawingSession.Load(dwg, census, false, persistedTch: null);

            Assert.True(session.TchOverlay.IsEmpty);
            Assert.False(session.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            if (File.Exists(dwg)) File.Delete(dwg);
            if (File.Exists(working)) File.Delete(working);
        }
    }

    [Fact]
    public void WorkingBranch_PersistedCensus_WithPersistedOverlay_ReusesItWithoutReread()
    {
        string dwg = DxfFixture.CreateTempDwg(DxfFixture.AddSampleLine);
        string working = DrawingSession.WorkingPathFor(dwg);
        try
        {
            DrawingSession.Load(dwg); // 物化 working
            var persistedTch = new TchOverlay(
                new[]
                {
                    new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, false) }),
                },
                Array.Empty<TarchDecodedRecord>());
            var census = new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_WALL", 2) });

            var session = DrawingSession.Load(dwg, census, false, persistedTch);

            Assert.Same(persistedTch, session.TchOverlay);
            Assert.True(session.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            if (File.Exists(dwg)) File.Delete(dwg);
            if (File.Exists(working)) File.Delete(working);
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutCurtainWalls_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS1();
        Skip.If(specimen is null, "arch-s1.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-curtain").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s1.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(57, first.TchOverlay.CurtainWalls.Count);

            // Batch 15 旧侧车：walls/dims/texts/openings/columns 齐全，但缺 curtainWalls → 源重建补齐 57 条。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
                Openings = first.TchOverlay.Openings.ToList(),
                Columns = first.TchOverlay.Columns.ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(57, reopened.TchOverlay.CurtainWalls.Count);
            Assert.Empty(prevOverlay.CurtainWalls);
            Assert.True(reopened.TchSupport.IsSupported("TCH_CURTAIN_WALL"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_COLUMN"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutSpaces_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS1();
        Skip.If(specimen is null, "arch-s1.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-space").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s1.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(10, first.TchOverlay.Spaces.Count);

            // Batch 16 旧侧车：walls/dims/texts/openings/columns/curtainWalls 齐全，但缺 spaces → 源重建补齐 10 间。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
                Openings = first.TchOverlay.Openings.ToList(),
                Columns = first.TchOverlay.Columns.ToList(),
                CurtainWalls = first.TchOverlay.CurtainWalls.ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(10, reopened.TchOverlay.Spaces.Count);
            Assert.Empty(prevOverlay.Spaces);
            Assert.True(reopened.TchSupport.IsSupported("TCH_SPACE"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_CURTAIN_WALL"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutRuptures_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS1();
        Skip.If(specimen is null, "arch-s1.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-rupture").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s1.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(62, first.TchOverlay.Ruptures.Count);

            // Batch 19 旧侧车：walls/dims/texts/openings/columns/curtainWalls/spaces 齐全，但缺 ruptures → 源重建补齐 62 条。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
                Openings = first.TchOverlay.Openings.ToList(),
                Columns = first.TchOverlay.Columns.ToList(),
                CurtainWalls = first.TchOverlay.CurtainWalls.ToList(),
                Spaces = first.TchOverlay.Spaces.ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(62, reopened.TchOverlay.Ruptures.Count);
            Assert.Empty(prevOverlay.Ruptures);
            Assert.True(reopened.TchSupport.IsSupported("TCH_RUPTURE"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_SPACE"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutSlabs_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "arch-s3.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-slab").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s3.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(5, first.TchOverlay.Slabs.Count);

            // 旧侧车（缺 slabs）→ 源重建补齐 5 块平板。
            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
                Openings = first.TchOverlay.Openings.ToList(),
                Columns = first.TchOverlay.Columns.ToList(),
                CurtainWalls = first.TchOverlay.CurtainWalls.ToList(),
                Spaces = first.TchOverlay.Spaces.ToList(),
                Ruptures = first.TchOverlay.Ruptures.ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(5, reopened.TchOverlay.Slabs.Count);
            Assert.Empty(prevOverlay.Slabs);
            Assert.True(reopened.TchSupport.IsSupported("TCH_SLAB"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_SPACE"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_WALL"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [SkippableFact]
    public void WorkingBranch_PreviousSidecarWithoutLineStairs_RebuildsOverlayFromSource()
    {
        string? specimen = TarchSpecimens.ArchS1();
        Skip.If(specimen is null, "arch-s1.dwg 标本不在场");
        string dir = Directory.CreateTempSubdirectory("tch-rebuild-stair").FullName;
        try
        {
            string dwgCopy = Path.Combine(dir, "arch-s1.dwg");
            File.Copy(specimen!, dwgCopy);
            var first = DrawingSession.Load(dwgCopy);
            Assert.Equal(8, first.TchOverlay.LineStairs.Count);

            var prevOverlay = new TchOverlay(first.TchOverlay.Walls, first.TchOverlay.DimRecords)
            {
                Texts = first.TchOverlay.Texts.ToList(),
                Openings = first.TchOverlay.Openings.ToList(),
                Columns = first.TchOverlay.Columns.ToList(),
                CurtainWalls = first.TchOverlay.CurtainWalls.ToList(),
                Spaces = first.TchOverlay.Spaces.ToList(),
                Ruptures = first.TchOverlay.Ruptures.ToList(),
                Slabs = first.TchOverlay.Slabs.ToList(),
            };
            var reopened = DrawingSession.Load(dwgCopy, first.Unparsed, false, prevOverlay);

            Assert.Equal(8, reopened.TchOverlay.LineStairs.Count);
            Assert.Empty(prevOverlay.LineStairs);
            Assert.True(reopened.TchSupport.IsSupported("TCH_LINESTAIR"));
            Assert.True(reopened.TchSupport.IsSupported("TCH_SPACE"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
