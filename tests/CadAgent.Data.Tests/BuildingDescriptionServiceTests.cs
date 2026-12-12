using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#6 T4：事实模板每条陈述带 fact 引用；LLM 模式必须过校验器，否则降级纯事实。</summary>
public class BuildingDescriptionServiceTests
{
    private sealed class FakeClient : ILlmClient
    {
        public FakeClient(string? reply = null, bool throwOnCall = false) { _reply = reply; _throw = throwOnCall; }
        private readonly string? _reply; private readonly bool _throw;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            if (_throw) throw new LlmException("boom");
            return Task.FromResult(new ChatResponse(_reply ?? "", new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private static BuildingFacts Facts()
    {
        var room = new RoomFact("room:room-a", "room-a", "商铺", 24.0, "待确认", Array.Empty<int>());
        var sheet = new SheetFact("sheet:S0", "S0", "三层平面图", "E-01", "1:100", "电气", Array.Empty<int>());
        var floor = new FloorFact("floor:3", 3, "3", FloorKind.Upper, new[] { sheet }, Array.Empty<SheetFact>(),
            new[] { room }, new[] { "[Name] 三层平面图" });
        var recon = new Reconciliation(3, null, new[] { 3 }, Array.Empty<int>(), new[] { 1, 2 }, Array.Empty<int>());
        return new BuildingFacts(new[] { floor }, Array.Empty<SheetFact>(), Array.Empty<RoomFact>(),
            recon, Array.Empty<FloorEvidence>(), RoomsStale: false);
    }

    [Fact]
    public void RenderFacts_EveryStatementCarriesFactId()
    {
        string md = BuildingDescriptionService.RenderFacts(Facts(), "16#1116_t3_export.dwg");
        Assert.Contains("floor:3", md);
        Assert.Contains("room:room-a", md);
        Assert.Contains("sheet:S0", md);
        Assert.Contains("纯事实", md);
        // 每个 bullet 行都必须以 [fact:...] 结尾
        foreach (string line in md.Split('\n').Where(l => l.TrimStart().StartsWith("- ")))
            Assert.Matches(@"\[fact:[^\]]+\]\s*$", line);
    }

    [Fact]
    public void RenderFacts_DisclosesStaleAndReconciliation()
    {
        var facts = Facts() with { RoomsStale = true };
        string md = BuildingDescriptionService.RenderFacts(facts, "d.dwg");
        Assert.Contains("已过期", md);
        Assert.Contains("缺失", md);
    }

    [Fact]
    public void RenderWithLlm_CompliantReply_KeepsLlmMode()
    {
        string reply = "- 三层有一间商铺 24 m² [fact:room:room-a]\n";
        var r = BuildingDescriptionService.RenderWithLlm(Facts(), new FakeClient(reply), "d.dwg");
        Assert.Equal(DescriptionMode.Llm, r.Mode);
        Assert.Contains("商铺", r.Markdown);
        Assert.Contains("room:room-a", r.Markdown);
    }

    [Fact]
    public void RenderWithLlm_MissingCitation_DegradesToFacts()
    {
        var r = BuildingDescriptionService.RenderWithLlm(Facts(),
            new FakeClient("- 三层有一间商铺 24 m²\n"), "d.dwg");
        Assert.Equal(DescriptionMode.Facts, r.Mode);
        Assert.Equal("validation-failed", r.Reason);
        Assert.DoesNotContain("三层有一间商铺 24 m² [", r.Markdown);   // 失败输出不入交付物
        Assert.Contains("floor:3", r.Markdown);                        // 退回模板
    }

    [Fact]
    public void RenderWithLlm_NumberNotInCitedFacts_Degrades()
    {
        var r = BuildingDescriptionService.RenderWithLlm(Facts(),
            new FakeClient("- 三层有 999 间商铺 [fact:room:room-a]\n"), "d.dwg");
        Assert.Equal(DescriptionMode.Facts, r.Mode);
        Assert.Equal("validation-failed", r.Reason);
    }

    [Fact]
    public void RenderWithLlm_UnknownFactId_Degrades()
    {
        var r = BuildingDescriptionService.RenderWithLlm(Facts(),
            new FakeClient("- 三层有商铺 [fact:room:does-not-exist]\n"), "d.dwg");
        Assert.Equal(DescriptionMode.Facts, r.Mode);
        Assert.Equal("validation-failed", r.Reason);
    }

    [Fact]
    public void RenderWithLlm_ClientThrows_DegradesWithLlmError()
    {
        var r = BuildingDescriptionService.RenderWithLlm(Facts(), new FakeClient(throwOnCall: true), "d.dwg");
        Assert.Equal(DescriptionMode.Facts, r.Mode);
        Assert.Equal("llm-error", r.Reason);
    }

    [Fact]
    public void RenderWithLlm_EmptyReply_Degrades()
    {
        var r = BuildingDescriptionService.RenderWithLlm(Facts(), new FakeClient(""), "d.dwg");
        Assert.Equal(DescriptionMode.Facts, r.Mode);
        Assert.Equal("validation-failed", r.Reason);
    }

    [Fact]
    public void RenderWithLlm_DigitBearingFactIdCitation_KeepsLlmMode()
    {
        // R1 回归：sheet:S0 的 FactId 含数字 "0"，允许集只来自图号 E-01 → {"01"}；
        // 引用尾的数字不是陈述数字，不得误拒。
        string reply = "- 独立平面：三层平面图（图号 E-01）[fact:sheet:S0]\n";
        Assert.True(BuildingDescriptionService.Validate(reply, Facts(), out string reason), reason);
        var r = BuildingDescriptionService.RenderWithLlm(Facts(), new FakeClient(reply), "d.dwg");
        Assert.Equal(DescriptionMode.Llm, r.Mode);
        Assert.Null(r.Reason);
    }

    [Fact]
    public void RenderWithLlm_OutOfFactNumberDespiteDigitCitationTail_DegradesToFacts()
    {
        // R1 回归：引用尾带数字不救正文越界数字——999 不在 sheet:S0 允许集 {"01"}，仍须拒绝。
        string reply = "- 幅面有 999 张 [fact:sheet:S0]\n";
        Assert.False(BuildingDescriptionService.Validate(reply, Facts(), out string reason));
        Assert.StartsWith("number-not-in-fact", reason);
        var r = BuildingDescriptionService.RenderWithLlm(Facts(), new FakeClient(reply), "d.dwg");
        Assert.Equal(DescriptionMode.Facts, r.Mode);
        Assert.Equal("validation-failed", r.Reason);
    }
}
