using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TchOverlayDecoderTests
{
    [Fact]
    public void Decode_SyntheticWallAndDim_ReturnsOverlay_IgnoresOtherClasses()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.Dim2V5(0xB2, null, 1, 2, new[] { 10.0 }),
            TchSyntheticPayloads.Dim2EncV10(0xC3, null, 3, 4, new[] { 5.0 }),
            new TchRawPayload(0xD4, "TCH_SPACE", new byte[] { 1 }, null),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchGeomRecord wall = Assert.Single(overlay.Walls);
        Assert.Equal("A1", wall.Handle);
        Assert.Equal(2, wall.Polylines.Single().Points.Count);
        Assert.Equal(new[] { "B2", "C3" }, overlay.DimRecords.Select(r => r.Handle));
        Assert.All(overlay.DimRecords, r => Assert.NotEmpty(r.DimensionRun!.Measurements));
    }

    [Fact]
    public void Decode_NoPayloads_ReturnsEmpty()
    {
        Assert.True(TchOverlayDecoder.Decode(Array.Empty<TchRawPayload>(), new CadDocument()).IsEmpty);
    }

    [Fact]
    public void Decode_DimWithEmptyMeasurements_ExcludedFromOverlay()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.Dim2V5(0xB2, null, 1, 2, Array.Empty<double>()),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Single(overlay.Walls);
        Assert.Empty(overlay.DimRecords); // 无段量测的 dim 记录不进 overlay（R-3 过滤）
    }

    [Fact]
    public void DrawingSession_InternalCtor_CarriesOverlay_AndDefaultIsEmpty()
    {
        var doc = new CadDocument();
        var overlay = new TchOverlay(
            new[] { new TchGeomRecord("A1", "TCH_WALL", null, null, new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, false) }) },
            Array.Empty<TarchDecodedRecord>());

        var withOverlay = new DrawingSession("x.dwg", doc, null, overlay);
        var without = new DrawingSession("x.dwg", doc);

        Assert.Same(overlay, withOverlay.TchOverlay);
        Assert.True(without.TchOverlay.IsEmpty);
    }

    [Fact]
    public void Load_DxfSource_WithPersistedTch_CarriesOverlay()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        try
        {
            var overlay = new TchOverlay(
                new[] { new TchGeomRecord("A1", "TCH_WALL", "WALL", null, new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, false) }) },
                Array.Empty<TarchDecodedRecord>());
            DrawingSession session = DrawingSession.Load(dxf, null, false, overlay);
            Assert.Same(overlay, session.TchOverlay);
        }
        finally { File.Delete(dxf); }
    }
}
