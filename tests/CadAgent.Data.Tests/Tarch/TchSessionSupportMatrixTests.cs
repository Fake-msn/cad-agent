using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// 会话级有效支持矩阵（终审 Critical #1）：静态 TchSupportMatrix 只判「解码器已点亮」，
/// TchSessionSupportMatrix 进一步要求本次会话 overlay 中该类确有解码产物——overlay 空全 false；
/// 墙 overlay 只点亮 TCH_WALL；量测 overlay 只点亮 TCH_DIMENSION2；未点亮类永不放行。
/// </summary>
public class TchSessionSupportMatrixTests
{
    private static TchOverlay WallOverlay() => new(
        new[]
        {
            new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
        },
        Array.Empty<TarchDecodedRecord>());

    private static TchOverlay DimOverlay()
    {
        var run = new TchDimensionRunView(0, 0, 0, 0, 50.0, null,
            new[] { 100.0 }, new[] { "100" }, null);
        var rec = new TarchDecodedRecord("D1", "TCH_DIMENSION2", TarchEntityKind.Dimension, "DIM", null,
            Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
            "none", 10, Array.Empty<string>(), run);
        return new TchOverlay(Array.Empty<TchGeomRecord>(), new[] { rec });
    }

    [Fact]
    public void For_EmptyOverlay_SupportsNothing()
    {
        ISupportMatrix matrix = TchSessionSupportMatrix.For(TchOverlay.Empty);

        // 遍历静态矩阵**全部**已点亮项（而非手写清单），避免将来新增点亮类时再次漏写。
        // 此前只断言 19/23，漏 TCH_SPACE / TCH_RUPTURE / TCH_SLAB / TCH_LINESTAIR →
        // 「overlay 为空却声称已点亮」的反 fail-closed 变异（IsSupported 绕过 produced.Contains）
        // 对那 4 类不会变红。
        IReadOnlyList<TchSupportEntry> lit = TchSupportMatrix.Instance.Supported;
        Assert.Equal(37, lit.Count);
        foreach (TchSupportEntry e in lit)
        {
            Assert.False(matrix.IsSupported(e.DxfClassName), e.DxfClassName);
        }

        // 显式点名本波补上的 4 类（判别力缺口 M1 的原始形态）+ Batch 24 点亮的 TCH_RECTSTAIR + Task 1 TCH_HANDRAIL
        // + Task 2 TCH_CABLETRY + Task 3 TCH_EFITTING + Task 4a TCH_PIPE / TCH_PIPEFITTING
        // + Task 4b TCH_PIPEVALVE / TCH_FLANGE / TCH_DOUBLELINEPIPE + Task 5 TCH_EQUIPMENT
        // + Task 6 TCH_PATH_ARRAY / TCH_BLOCK_INSERT + Task 7 TCH_WATERTANK / TCH_RECT。
        Assert.False(matrix.IsSupported("TCH_SPACE"));
        Assert.False(matrix.IsSupported("TCH_RUPTURE"));
        Assert.False(matrix.IsSupported("TCH_SLAB"));
        Assert.False(matrix.IsSupported("TCH_LINESTAIR"));
        Assert.False(matrix.IsSupported("TCH_RECTSTAIR"));
        Assert.False(matrix.IsSupported("TCH_HANDRAIL"));
        Assert.False(matrix.IsSupported("TCH_CABLETRY"));
        Assert.False(matrix.IsSupported("TCH_EFITTING"));
        Assert.False(matrix.IsSupported("TCH_PIPE"));
        Assert.False(matrix.IsSupported("TCH_PIPEFITTING"));
        Assert.False(matrix.IsSupported("TCH_PIPEVALVE"));
        Assert.False(matrix.IsSupported("TCH_FLANGE"));
        Assert.False(matrix.IsSupported("TCH_DOUBLELINEPIPE"));
        Assert.False(matrix.IsSupported("TCH_EQUIPMENT"));
        Assert.False(matrix.IsSupported("TCH_PATH_ARRAY"));
        Assert.False(matrix.IsSupported("TCH_BLOCK_INSERT"));
        Assert.False(matrix.IsSupported("TCH_WATERTANK"));
        Assert.False(matrix.IsSupported("TCH_RECT"));
        Assert.False(matrix.IsSupported(null!));
    }

    [Fact]
    public void For_WallOverlay_OnlyDimensionFalse()
    {
        ISupportMatrix matrix = TchSessionSupportMatrix.For(WallOverlay());

        Assert.True(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_DIMENSION2"));
        Assert.False(matrix.IsSupported("TCH_OPENING"));
    }

    [Fact]
    public void For_DimOverlay_OnlyDimensionTrue()
    {
        ISupportMatrix matrix = TchSessionSupportMatrix.For(DimOverlay());

        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.True(matrix.IsSupported("TCH_DIMENSION2"));
        Assert.False(matrix.IsSupported("TCH_OPENING"));
    }

    [Fact]
    public void For_OverlayWithUnlitClass_StillNotSupported()
    {
        // 未点亮类即使出现在 overlay 载荷里也不得被有效矩阵放行（静态矩阵合取门禁）。
        // 37 类静态矩阵已全部点亮；改用占位类名 TCH_RECTCORNERSTAIR（仅夹具字符串，不主张语料/RE 存在）作未支持样本。
        var overlay = new TchOverlay(
            new[]
            {
                new TchGeomRecord("A1", "TCH_RECTCORNERSTAIR", "WALL", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
            },
            Array.Empty<TarchDecodedRecord>());

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.False(matrix.IsSupported("TCH_RECTCORNERSTAIR"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_OpeningOverlay_LightsOnlyOpening()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Openings = new[]
            {
                new TchGeomRecord("286", "TCH_OPENING", "WINDOW", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (102323.86, 290007.94), (102323.86, 290107.94),
                            (99623.86, 290107.94), (99623.86, 290007.94),
                        }, true),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_OPENING"));
        Assert.False(matrix.IsSupported("TCH_COLUMN"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_DIMENSION2"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
    }

    [Fact]
    public void For_ColumnOverlay_LightsOnlyColumn()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Columns = new[]
            {
                new TchGeomRecord("1169", "TCH_COLUMN", "COLUMN", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (-43131.69, 71307.94), (-42431.69, 71307.94),
                            (-42431.69, 72007.94), (-43131.69, 72007.94),
                        }, true),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_COLUMN"));
        Assert.False(matrix.IsSupported("TCH_OPENING"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_DIMENSION2"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
    }

    [Fact]
    public void For_WallAndDimOverlay_BothClassesSupported()
    {
        var overlay = new TchOverlay(WallOverlay().Walls, DimOverlay().DimRecords);

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_WALL"));
        Assert.True(matrix.IsSupported("TCH_DIMENSION2"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_MULTILEADER"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGNAME"));
        Assert.False(matrix.IsSupported("TCH_ELEVATION"));
        Assert.False(matrix.IsSupported("TCH_MTEXT"));
        Assert.False(matrix.IsSupported("TCH_ARROW"));
        Assert.False(matrix.IsSupported("TCH_SYMB_SECTION"));
        Assert.False(matrix.IsSupported("TCH_RADIUSDIM"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGINDEX"));
        Assert.False(matrix.IsSupported("TCH_INDEXPOINTER"));
        Assert.False(matrix.IsSupported("TCH_AXIS_LABEL"));
        Assert.False(matrix.IsSupported("TCH_COORD"));
        Assert.False(matrix.IsSupported("TCH_ERRORMSG"));
        Assert.False(matrix.IsSupported("TCH_NORTHTHUMB"));
        Assert.False(matrix.IsSupported("TCH_OPENING"));
    }

    [Fact]
    public void For_RadiusDimOverlay_LightsOnlyRadiusDim()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("1651", "TCH_RADIUSDIM", "A-ANNO-DIMS", null,
                    "R9000", 79962.41, 4010.59, 450.0, 5.4369),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_RADIUSDIM"));
        Assert.False(matrix.IsSupported("TCH_SYMB_SECTION"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_ErrorMsgOverlay_LightsOnlyErrorMsg()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("E1", "TCH_ERRORMSG", "ERR", "block:B1",
                    "重合的墙体", 0, 0, 525.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_ERRORMSG"));
        Assert.False(matrix.IsSupported("TCH_NORTHTHUMB"));
        Assert.False(matrix.IsSupported("TCH_COORD"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_NorthThumbOverlay_LightsOnlyNorthThumb()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("N1", "TCH_NORTHTHUMB", "SYMB", null,
                    "", 0, 0, 700.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_NORTHTHUMB"));
        Assert.False(matrix.IsSupported("TCH_ERRORMSG"));
        Assert.False(matrix.IsSupported("TCH_COORD"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_CoordOverlay_LightsOnlyCoord()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("A20", "TCH_COORD", "COORD", null,
                    "X=17065.629", 0, 0, 1050.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_COORD"));
        Assert.False(matrix.IsSupported("TCH_AXIS_LABEL"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_AxisLabelOverlay_LightsOnlyAxisLabel()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("A1", "TCH_AXIS_LABEL", "AXIS", null,
                    "1-A", 0, 0, 350.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_AXIS_LABEL"));
        Assert.False(matrix.IsSupported("TCH_INDEXPOINTER"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_IndexPointerOverlay_LightsOnlyIndexPointer()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("16B", "TCH_INDEXPOINTER", "DIM_SYMB", null,
                    "UpText", 0, 0, 175.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_INDEXPOINTER"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGINDEX"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_DrawingIndexOverlay_LightsOnlyDrawingIndex()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("DD8", "TCH_DRAWINGINDEX", "DIM_SYMB", null,
                    "1", 126889.17, 20938.17, 175.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_DRAWINGINDEX"));
        Assert.False(matrix.IsSupported("TCH_RADIUSDIM"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_SectionOverlay_LightsOnlySection()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("4D24", "TCH_SYMB_SECTION", "DIM_SYMB", null,
                    "1", -5762.09, 33524.69, 525.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_SYMB_SECTION"));
        Assert.False(matrix.IsSupported("TCH_ARROW"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_ArrowOverlay_LightsOnlyArrow()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("C62", "TCH_ARROW", "HT-A-Anno-Mark", null,
                    "0.38%", 17113975.0, 30288442.3, 1050.0, 6.254),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_ARROW"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_MULTILEADER"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGNAME"));
        Assert.False(matrix.IsSupported("TCH_ELEVATION"));
        Assert.False(matrix.IsSupported("TCH_MTEXT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_MTextOverlay_LightsOnlyMText()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("1020B34", "TCH_MTEXT", "A-Text", null,
                    "说明：\n多行", -309410.43, 242797.95, 646.66, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_MTEXT"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_MULTILEADER"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGNAME"));
        Assert.False(matrix.IsSupported("TCH_ELEVATION"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_ElevationOverlay_LightsOnlyElevation()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("10D1", "TCH_ELEVATION", "A-ANN0-ELEV", null,
                    "12.000", 53870.91, 575290.62, 700.0, 0.0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_ELEVATION"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_MULTILEADER"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGNAME"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_DrawingNameOverlay_LightsOnlyDrawingName()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("118F1", "TCH_DRAWINGNAME", "TEL_SYMB", null,
                    "图名", 1, 2, 700, 0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_DRAWINGNAME"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_MULTILEADER"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_MultiLeaderOverlay_LightsOnlyMultiLeader()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("11931", "TCH_MULTILEADER", "TEL_LEAD", null,
                    "L1\nL2", 1, 2, 350, 0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_MULTILEADER"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGNAME"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_TextOnlyOverlay_LightsOnlyText()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("E1", "TCH_TEXT", "TEL_TEXT", null, "液位显示仪", 1, 2, 175, 0),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_TEXT"));
        Assert.False(matrix.IsSupported("TCH_MULTILEADER"));
        Assert.False(matrix.IsSupported("TCH_DRAWINGNAME"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_DIMENSION2"));
        Assert.False(matrix.IsSupported("TCH_OPENING"));
    }

    [Fact]
    public void DxfSourceWithRealTchEntity_NoOverlay_SessionMatrixDoesNotLightWall()
    {
        string dxf = DxfFixture.CreateTempTchDxf(withClass: true);
        try
        {
            DrawingSession session = DrawingSession.Load(dxf);

            Assert.False(session.TchSupport.IsSupported("TCH_WALL"));
            Assert.Equal(GateLevel.Yellow, GateDetector.Inspect(session.Summarize(), session.TchSupport).Level);
        }
        finally { File.Delete(dxf); }
    }

    [Fact]
    public void For_CurtainWallOverlay_LightsOnlyCurtainWall()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            CurtainWalls = new[]
            {
                new TchGeomRecord("1299", "TCH_CURTAIN_WALL", "WALL", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (-49431.69, 62314.85), (-49400.0, 62280.0), (-49231.69, 62307.94),
                        }, false),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_CURTAIN_WALL"));
        Assert.False(matrix.IsSupported("TCH_COLUMN"));
        Assert.False(matrix.IsSupported("TCH_OPENING"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_DIMENSION2"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
    }

    [Fact]
    public void For_WallOrColumnOverlay_DoesNotLightCurtainWall()
    {
        Assert.False(TchSessionSupportMatrix.For(WallOverlay()).IsSupported("TCH_CURTAIN_WALL"));
        var columnOverlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Columns = new[]
            {
                new TchGeomRecord("1169", "TCH_COLUMN", "COLUMN", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0), (1.0, 1.0) }, true),
                    }),
            },
        };
        Assert.False(TchSessionSupportMatrix.For(columnOverlay).IsSupported("TCH_CURTAIN_WALL"));
    }

    [Fact]
    public void For_SpaceOverlay_LightsOnlySpace()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Spaces = new[]
            {
                new TchGeomRecord("51B", "TCH_SPACE", "SPACE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (107073.86, 171507.94), (107073.86, 106425.13),
                            (170848.18, 106425.13), (170848.18, 171507.94),
                        }, true),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_SPACE"));
        Assert.False(matrix.IsSupported("TCH_CURTAIN_WALL"));
        Assert.False(matrix.IsSupported("TCH_COLUMN"));
        Assert.False(matrix.IsSupported("TCH_OPENING"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
    }

    [Fact]
    public void For_LineStairOverlay_LightsOnlyLineStair()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            LineStairs = new[]
            {
                new TchGeomRecord("2D08", "TCH_LINESTAIR", "STAIR", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_LINESTAIR"));
        Assert.False(matrix.IsSupported("TCH_SLAB"));
        Assert.False(matrix.IsSupported("TCH_RUPTURE"));
        Assert.False(matrix.IsSupported("TCH_SPACE"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
    }

    [Fact]
    public void For_SlabOverlay_LightsOnlySlab()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Slabs = new[]
            {
                new TchGeomRecord("52BA", "TCH_SLAB", "SLAB", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (0.0, 0.0), (100.0, 0.0), (100.0, 100.0), (0.0, 100.0),
                        }, true),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_SLAB"));
        Assert.False(matrix.IsSupported("TCH_RUPTURE"));
        Assert.False(matrix.IsSupported("TCH_SPACE"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
    }

    [Fact]
    public void For_RuptureOverlay_LightsOnlyRupture()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Ruptures = new[]
            {
                new TchGeomRecord("1106", "TCH_RUPTURE", "RUPTURE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_RUPTURE"));
        Assert.False(matrix.IsSupported("TCH_SPACE"));
        Assert.False(matrix.IsSupported("TCH_CURTAIN_WALL"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
        Assert.False(matrix.IsSupported("TCH_TEXT"));
    }

    [Fact]
    public void For_WallOrCurtainOverlay_DoesNotLightSpace()
    {
        Assert.False(TchSessionSupportMatrix.For(WallOverlay()).IsSupported("TCH_SPACE"));
        var curtainOverlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            CurtainWalls = new[]
            {
                new TchGeomRecord("1299", "TCH_CURTAIN_WALL", "WALL", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
            },
        };
        Assert.False(TchSessionSupportMatrix.For(curtainOverlay).IsSupported("TCH_SPACE"));
    }

    [Fact]
    public void For_RectStairOverlay_LightsOnlyRectStair()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            RectStairs = new[]
            {
                new TchGeomRecord("5887", "TCH_RECTSTAIR", "STAIR", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_RECTSTAIR"));
        Assert.False(matrix.IsSupported("TCH_LINESTAIR"));
        Assert.False(matrix.IsSupported("TCH_SLAB"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_HandRailOverlay_LightsOnlyHandRail()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Handrails = new[]
            {
                new TchGeomRecord("5215", "TCH_HANDRAIL", "HANDRAIL", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false),
                        new TchGeomPolyline(new[] { (50.0, 0.0), (50.0, 100.0) }, false),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_HANDRAIL"));
        Assert.False(matrix.IsSupported("TCH_RECTSTAIR"));
        Assert.False(matrix.IsSupported("TCH_LINESTAIR"));
        Assert.False(matrix.IsSupported("TCH_SLAB"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_CableTrayOverlay_LightsOnlyCableTray()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            CableTrays = new[]
            {
                new TchGeomRecord("101B804", "TCH_CABLETRY", "CABLETRAY_WEAK", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (100.0, 0.0) }, false),
                        new TchGeomPolyline(new[] { (100.0, 0.0), (100.0, 100.0) }, false),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_CABLETRY"));
        Assert.False(matrix.IsSupported("TCH_HANDRAIL"));
        Assert.False(matrix.IsSupported("TCH_RECTSTAIR"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_EFittingOverlay_LightsOnlyEFitting()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            EFittings = new[]
            {
                new TchGeomRecord("101BBA2", "TCH_EFITTING", "CABLETRAY_WEAK", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (100.0, 0.0) }, false),
                        new TchGeomPolyline(new[] { (100.0, 0.0), (100.0, 100.0) }, false),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_EFITTING"));
        Assert.False(matrix.IsSupported("TCH_CABLETRY"));
        Assert.False(matrix.IsSupported("TCH_HANDRAIL"));
        Assert.False(matrix.IsSupported("TCH_RECTSTAIR"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_PipeOverlay_LightsOnlyPipe()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Pipes = new[]
            {
                new TchGeomRecord("1826", "TCH_PIPE", "PIPE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (-400.024, -499.984), (-270.024, -499.989) }, false),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_PIPE"));
        Assert.False(matrix.IsSupported("TCH_PIPEFITTING"));
        Assert.False(matrix.IsSupported("TCH_EFITTING"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_PipeFittingOverlay_LightsOnlyPipeFitting()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            PipeFittings = new[]
            {
                new TchGeomRecord("17D2", "TCH_PIPEFITTING", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_PIPEFITTING"));
        Assert.False(matrix.IsSupported("TCH_PIPE"));
        Assert.False(matrix.IsSupported("TCH_EFITTING"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_PipeValveOverlay_LightsOnlyPipeValve()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            PipeValves = new[]
            {
                new TchGeomRecord("24B3", "TCH_PIPEVALVE", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (26199.99, 543.78) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_PIPEVALVE"));
        Assert.False(matrix.IsSupported("TCH_PIPE"));
        Assert.False(matrix.IsSupported("TCH_FLANGE"));
        Assert.False(matrix.IsSupported("TCH_DOUBLELINEPIPE"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_FlangeOverlay_LightsOnlyFlange()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Flanges = new[]
            {
                new TchGeomRecord("5D39", "TCH_FLANGE", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (26199.69, -308526.97) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_FLANGE"));
        Assert.False(matrix.IsSupported("TCH_PIPEVALVE"));
        Assert.False(matrix.IsSupported("TCH_PIPE"));
        Assert.False(matrix.IsSupported("TCH_DOUBLELINEPIPE"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_DoubleLinePipeOverlay_LightsOnlyDoubleLinePipe()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            DoubleLinePipes = new[]
            {
                new TchGeomRecord("5D36", "TCH_DOUBLELINEPIPE", "PIPE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false),
                        new TchGeomPolyline(new[] { (-50.0, 0.0), (-50.0, 100.0) }, false),
                        new TchGeomPolyline(new[] { (50.0, 0.0), (50.0, 100.0) }, false),
                    }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_DOUBLELINEPIPE"));
        Assert.False(matrix.IsSupported("TCH_PIPE"));
        Assert.False(matrix.IsSupported("TCH_PIPEVALVE"));
        Assert.False(matrix.IsSupported("TCH_FLANGE"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_EquipmentOverlay_LightsOnlyEquipment()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Equipments = new[]
            {
                new TchGeomRecord("2C", "TCH_EQUIPMENT", "EQUIP", null,
                    new[] { new TchGeomPolyline(new[] { (106252.19, 69157.94) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_EQUIPMENT"));
        Assert.False(matrix.IsSupported("TCH_DOUBLELINEPIPE"));
        Assert.False(matrix.IsSupported("TCH_FLANGE"));
        Assert.False(matrix.IsSupported("TCH_PIPE"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_PathArrayOverlay_LightsOnlyPathArray()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            PathArrays = new[]
            {
                new TchGeomRecord("3507", "TCH_PATH_ARRAY", "ARRAY", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (100.0, 0.0) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_PATH_ARRAY"));
        Assert.False(matrix.IsSupported("TCH_BLOCK_INSERT"));
        Assert.False(matrix.IsSupported("TCH_EQUIPMENT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_BlockInsertOverlay_LightsOnlyBlockInsert()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            BlockInserts = new[]
            {
                new TchGeomRecord("1173", "TCH_BLOCK_INSERT", "INSERT", null,
                    new[] { new TchGeomPolyline(new[] { (-43036.55, 68651.23) }, false) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_BLOCK_INSERT"));
        Assert.False(matrix.IsSupported("TCH_PATH_ARRAY"));
        Assert.False(matrix.IsSupported("TCH_EQUIPMENT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_WaterTankOverlay_LightsOnlyWaterTank()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            WaterTanks = new[]
            {
                new TchGeomRecord("5C43", "TCH_WATERTANK", "TANK", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0), (0.0, 5.0) }, true) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_WATERTANK"));
        Assert.False(matrix.IsSupported("TCH_RECT"));
        Assert.False(matrix.IsSupported("TCH_BLOCK_INSERT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }

    [Fact]
    public void For_RectOverlay_LightsOnlyRect()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Rects = new[]
            {
                new TchGeomRecord("101C934", "TCH_RECT", "RECT", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0), (0.0, 5.0) }, true) }),
            },
        };

        ISupportMatrix matrix = TchSessionSupportMatrix.For(overlay);

        Assert.True(matrix.IsSupported("TCH_RECT"));
        Assert.False(matrix.IsSupported("TCH_WATERTANK"));
        Assert.False(matrix.IsSupported("TCH_BLOCK_INSERT"));
        Assert.False(matrix.IsSupported("TCH_WALL"));
    }
}
