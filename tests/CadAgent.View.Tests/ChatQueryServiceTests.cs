using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
using CadAgent.Data.Clauses;
using CadAgent.Data.Tests;
using CadAgent.View.Services;
using CSMath;

namespace CadAgent.View.Tests;

public class ChatQueryServiceTests
{
    private static (string ProjectDir, DrawingSession Session, string DxfPath) Fixture()
    {
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatq-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectDir, ".cadagent"));
        string dxf = DxfFixture.CreateTempDxf(doc =>
        {
            var wall = new Layer("WALL");
            doc.Layers.Add(wall);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = wall });
        });
        return (projectDir, DrawingSession.Load(dxf), dxf);
    }

    private static void Cleanup(string projectDir, string dxf)
    {
        if (File.Exists(dxf)) File.Delete(dxf);
        if (Directory.Exists(projectDir)) Directory.Delete(projectDir, true);
    }

    [Fact]
    public async Task Rooms_FromOverlay_TermsFilter_AndZeroHit()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var overlay = new SemanticOverlay();
            overlay.RoomCandidates.Add(new RoomCandidate("r1", "商铺1", "S1", Array.Empty<double>(), null,
                45.0, 0.6, Provenance.GeometryInference, Array.Empty<string>(), RoomCandidateFlags.None,
                "h1", false, null, null));
            overlay.Save(Path.Combine(projectDir, ".cadagent", "semantic.json"));
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());

            var hit = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.Rooms,
                new[] { "商铺" }, null, null, null));
            Assert.True(hit.Hit);
            Assert.Contains("商铺1", hit.Text);

            var miss = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.Rooms,
                new[] { "车库" }, null, null, null));
            Assert.False(miss.Hit);
            Assert.Contains("没找到", miss.Text);
            Assert.Contains("车库", miss.Text);   // 0 命中兜底必须报出检索词
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task Storeys_NoOverlayData_ZeroHit()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.Storeys,
                Array.Empty<string>(), null, null, null));
            Assert.False(r.Hit);
            Assert.Contains("没找到", r.Text);
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task ClauseSearch_NoIndex_ReportsIndexError()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.ClauseSearch,
                new[] { "配电房" }, null, null, null));
            Assert.False(r.Hit);
            Assert.Contains("条款", r.Text);
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task ClauseAsk_NoLlm_ReportsNeedModel()
    {
        // T5 改实（终审修复波）：造真条款索引夹具（临时 standards-src + ClauseIndexStore.Save）
        // 走到「需要聊天模型」分支——此前无索引停在索引错误即返回，断言仅 Hit=false 名不副实
        // （零判别力）。现钉住：检索命中后 llm==null 必须报模型缺失文案。
        var (projectDir, session, dxf) = Fixture();
        try
        {
            // 条文源：standards-src/extraction-test.md（HashSources 只认 extraction-*.md / MinerU_*.json）。
            string standards = Path.Combine(projectDir, "standards-src");
            Directory.CreateDirectory(standards);
            File.WriteAllText(Path.Combine(standards, "extraction-test.md"),
                "| 编号 | 条款 | 用词 | 条文 | 解释 | 形态 |\n|---|---|---|---|---|---|\n| A1 | 3.1.1 | 应 | \"配电房应设置火灾自动报警系统。\" | 解释 | TEXT |\n");
            string agentDir = Path.Combine(projectDir, ".cadagent");
            var hashes = ClauseIndexBuilder.HashSources(standards, Path.Combine(agentDir, "clauses-src"));
            ClauseRecord entry = new("GB#3.1.1", "GB", null, "pending-original", "3.1.1", "配电房",
                "配电房应设置火灾自动报警系统。", null, null, ClauseLayer.Verified, "source-text", 7, 4,
                "standards-src/extraction-test.md", ClauseFlags.None);
            ClauseIndexStore.Save(ClauseIndexStore.PathFor(agentDir),
                new ClauseIndex(new[] { entry }, hashes, Array.Empty<string>()));

            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>(), llm: null);
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.ClauseAsk,
                new[] { "配电房" }, null, null, null));
            Assert.False(r.Hit);
            Assert.Contains("需要聊天模型", r.Text); // 判别式：真走了「需要模型」分支，不是索引错误
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task UnknownCapability_ReportsError()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, "nope",
                Array.Empty<string>(), null, null, null));
            Assert.False(r.Hit);
            Assert.Contains("未知", r.Text);
        }
        finally { Cleanup(projectDir, dxf); }
    }
}
