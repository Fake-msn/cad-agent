using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;
using CadAgent.Data.Tests;

namespace CadAgent.Cli.Tests;

/// <summary>
/// G6-5 CLI 侧车加载（LoadWithCensus）：TCH overlay 侧车（.cadagent/tch-overlay.json）
/// 有效 → 传 persistedTch 给 DrawingSession.Load（不再每次从源重建 6–12s）；
/// 损坏/源哈希失配 → TchOverlayStore.Load fail-closed Empty → 安全回退既有行为（不抛、不假 Green）。
/// 可观测面：DrawingSession.TchOverlay / TchSupport（工作副本 DXF 丢失 TCH，overlay 只能来自侧车或源重建）。
/// </summary>
public class TchOverlaySidecarCliTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), $"tch-overlay-sidecar-{Guid.NewGuid():N}");
    private readonly string _agentDir;

    public TchOverlaySidecarCliTests()
    {
        Directory.CreateDirectory(_project);
        _agentDir = Path.Combine(_project, ".cadagent");
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_project, true);
    }

    private const string WallHandle = "29E";

    private static TchOverlay WallOverlay() => new(
        new[]
        {
            new TchGeomRecord(WallHandle, "TCH_WALL", "WALL", null,
                new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
        },
        Array.Empty<TarchDecodedRecord>());

    /// <summary>在项目内落一份合成 .dwg 源（plain 原生 Line，无 TCH）。</summary>
    private string CreateProjectDwg(string name)
    {
        string tmp = DxfFixture.CreateTempDwg(DxfFixture.AddSampleLine);
        string dwg = Path.Combine(_project, name);
        File.Move(tmp, dwg);
        return dwg;
    }

    /// <summary>写一份无 TCH 对象的 working DXF（working 分支只读它，TCH overlay 只能来自侧车/源重建）。</summary>
    private static void WriteWorking(string workingPath)
    {
        var doc = new CadDocument();
        DxfFixture.AddSampleLine(doc);
        using var fs = File.Create(workingPath);
        DxfWriter.Write(fs, doc);
    }

    private static void SaveCensus(string project, string dwg) =>
        UnparsedCensusStore.Save(project, dwg,
            new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_WALL", 1) }));

    [Fact]
    public void LoadWithCensus_ValidTchSidecar_UsesPersistedOverlayWithoutSourceRebuild()
    {
        string dwg = CreateProjectDwg("valid-sidecar.dwg");
        WriteWorking(DrawingSession.WorkingPathFor(dwg));
        // 源字节在落侧车之前即损坏（侧车源哈希对应当前字节）：任何源重建 LoadDwg 都会抛，
        // 只有 persistedTch 有效路径能产出非空 overlay（源重建次数=0 的可观测代理）。
        File.WriteAllBytes(dwg, new byte[] { 0x00, 0x01, 0x02, 0x03 });
        SaveCensus(_project, dwg);
        Assert.True(TchOverlayStore.Save(_project, dwg, WallOverlay()));
        Assert.False(TchOverlayStore.Load(_project, dwg).IsEmpty); // 侧车有效前提（源哈希匹配）

        DrawingSession session = CommandRouter.LoadWithCensus(dwg, _agentDir);

        TchGeomRecord wall = Assert.Single(session.TchOverlay.Walls);
        Assert.Equal(WallHandle, wall.Handle);
        Assert.Equal("TCH_WALL", wall.DxfClass);
        Assert.True(session.TchSupport.IsSupported("TCH_WALL")); // 会话级有效矩阵点亮
        Assert.Equal(1, session.Unparsed.TotalCount); // census 侧车照常命中
        Assert.Single(session.Summarize().Entities); // working 副本正常载入
    }

    [Fact]
    public void LoadWithCensus_CorruptTchSidecar_FallsBackSafely()
    {
        string dwg = CreateProjectDwg("corrupt-sidecar.dwg");
        WriteWorking(DrawingSession.WorkingPathFor(dwg));
        SaveCensus(_project, dwg);
        Directory.CreateDirectory(_agentDir);
        File.WriteAllText(Path.Combine(_agentDir, "tch-overlay.json"), "{not-json");
        Assert.True(TchOverlayStore.Load(_project, dwg).IsEmpty); // fail-closed 前提

        DrawingSession session = CommandRouter.LoadWithCensus(dwg, _agentDir);

        Assert.True(session.TchOverlay.IsEmpty); // 降级 Empty（不点亮、不假称已解析）
        Assert.False(session.TchSupport.IsSupported("TCH_WALL"));
        Assert.Equal(1, session.Unparsed.TotalCount);
        Assert.Single(session.Summarize().Entities); // 加载成功、working 完好
    }

    [Fact]
    public void LoadWithCensus_TchSidecarSourceHashMismatch_FallsBackSafely()
    {
        string dwg = CreateProjectDwg("mismatch-sidecar.dwg");
        WriteWorking(DrawingSession.WorkingPathFor(dwg));
        Assert.True(TchOverlayStore.Save(_project, dwg, WallOverlay()));
        // 源换字节（模拟换图/损坏）后 census 侧车按新源重落（源信任成立），
        // 但 TCH overlay 侧车仍是旧源哈希 → TchOverlayStore.Load 失配 Empty → 安全回退。
        File.WriteAllBytes(dwg, new byte[] { 0x09, 0x08, 0x07 });
        SaveCensus(_project, dwg);
        Assert.True(TchOverlayStore.Load(_project, dwg).IsEmpty); // 失配前提

        DrawingSession session = CommandRouter.LoadWithCensus(dwg, _agentDir);

        Assert.True(session.TchOverlay.IsEmpty);
        Assert.False(session.TchSupport.IsSupported("TCH_WALL"));
        Assert.Equal(1, session.Unparsed.TotalCount);
        Assert.Single(session.Summarize().Entities);
    }
}
