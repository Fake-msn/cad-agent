using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

public static class ArchFactsAssembler
{
    public static ArchFacts Assemble(ArchInfoContext ctx, ElevationResult elevation, RoomDetailResult room,
        AxisGridResult axis, EnvelopeResult envelope, LegendResult legend)
    {
        var storeys = ctx.Sheets.Select(sheet =>
        {
            var parsed = StoreyParser.Parse(sheet);
            return new StoreyRecord(sheet.SheetId, parsed.FloorLabel, parsed.Floors, parsed.Kind,
                parsed.Evidence, parsed.Confidence, Provenance.LayerInference,
                parsed.RequiresConfirmation, Confirmed: false, ConfirmedBy: null, ConfirmedTs: null);
        }).ToList();

        var warnings = ctx.Warnings
            .Concat(elevation.Warnings).Concat(room.Warnings).Concat(axis.Warnings)
            .Concat(envelope.Warnings).Concat(legend.Warnings)
            .ToList();

        // spec §5.1：与设计说明层数证据对账（#6 DesignNoteFloorScanner 复用）
        var designNote = DesignNoteFloorScanner.Scan(ctx.Walked);

        return new ArchFacts(storeys, designNote, elevation.Elevations, elevation.Heights, room.Rooms,
            axis.Axes, envelope.Items, legend.Defs, legend.Instances,
            room.UnassignedTexts, axis.AmbiguousLabels, ctx.Residuals, ctx.Coverage, warnings);
    }
}
