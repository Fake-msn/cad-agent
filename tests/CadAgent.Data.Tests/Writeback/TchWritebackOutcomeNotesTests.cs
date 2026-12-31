using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 结果回传契约：门禁的「非判定观察项」（如 AC1018 文本值差异）与登记放行的丢弃清单
/// 必须随成功结果回到调用方——否则「只记录不判失败」在服务边界等于「只丢弃」。
/// </summary>
public class TchWritebackOutcomeNotesTests
{
    private static TchGateResult GateWithNotes(params string[] notes) =>
        new TchGateResult(true, Array.Empty<string>()) { Notes = notes };

    [Fact]
    public void CollectGateNotes_ConcatenatesBothGatesInOrder()
    {
        var payload = GateWithNotes("payload-note-1", "payload-note-2");
        var document = GateWithNotes("doc-text-differs（AC1018 仅记录不判失败）：样例");

        IReadOnlyList<string> notes = TchWritebackService.collectGateNotes(payload, document);

        Assert.Equal(
            new[] { "payload-note-1", "payload-note-2", "doc-text-differs（AC1018 仅记录不判失败）：样例" },
            notes);
    }

    [Fact]
    public void CollectGateNotes_NullGatesAndEmptyNotes_YieldEmpty()
    {
        Assert.Empty(TchWritebackService.collectGateNotes(null, null));
        Assert.Empty(TchWritebackService.collectGateNotes(
            new TchGateResult(true, Array.Empty<string>()),
            new TchGateResult(true, Array.Empty<string>())));
    }

    [Fact]
    public void ComposeSuccess_CarriesNotesAndDroppedItems()
    {
        var dropped = new[]
        {
            new TchDroppedItem("object", "ACadSharp.Objects.VisualStyle", 0x69, "reason", TchLossDisposition.RegisterLoss),
        };
        var document = GateWithNotes("doc-text-differs（AC1018 仅记录不判失败）：样例");

        TchWritebackOutcome outcome = TchWritebackService.ComposeSuccess(7, 9, dropped, null, document);

        Assert.True(outcome.Ok);
        Assert.Null(outcome.Reason);
        Assert.Equal(7, outcome.TchWritten);
        Assert.Equal(9, outcome.TchExpected);
        Assert.Equal(dropped, outcome.Dropped);
        Assert.Equal(new[] { "doc-text-differs（AC1018 仅记录不判失败）：样例" }, outcome.Notes);
    }

    [Fact]
    public void ComposeSuccess_NullDropped_YieldsEmptyDroppedNotNull()
    {
        TchWritebackOutcome outcome = TchWritebackService.ComposeSuccess(0, 0, null!, null, null);

        Assert.NotNull(outcome.Dropped);
        Assert.Empty(outcome.Dropped);
        Assert.NotNull(outcome.Notes);
        Assert.Empty(outcome.Notes);
    }

    [Fact]
    public void RejectOnGateFailure_CarriesNotesOfBothGates()
    {
        var payloadFail = new TchGateResult(false, new[] { "missing: handle 1A" })
        {
            Notes = new[] { "payload-note" },
        };
        var documentFail = new TchGateResult(false, new[] { "doc-handle-set-differs: …" })
        {
            Notes = new[] { "doc-text-differs（AC1018 仅记录不判失败）：样例" },
        };

        TchWritebackOutcome? outcome = TchWritebackService.RejectOnGateFailure(payloadFail, documentFail, 42);

        Assert.NotNull(outcome);
        Assert.False(outcome!.Ok);
        Assert.Contains("missing", outcome.Reason!, StringComparison.Ordinal);
        Assert.Equal(
            new[] { "payload-note", "doc-text-differs（AC1018 仅记录不判失败）：样例" },
            outcome.Notes);
    }
}
