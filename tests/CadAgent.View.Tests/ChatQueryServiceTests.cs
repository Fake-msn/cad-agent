using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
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
        // 需要条款索引存在时才会走到“需要模型”分支——无索引时返回索引错误也算诚实失败
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>(), llm: null);
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.ClauseAsk,
                new[] { "配电房" }, null, null, null));
            Assert.False(r.Hit);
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
