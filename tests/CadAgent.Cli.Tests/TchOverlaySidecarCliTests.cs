using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;
using CadAgent.Data.Tests;
using CadAgent.Data.Tests.Tarch;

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

    [SkippableFact]
    public void LoadWithCensus_ValidTchSidecar_SidecarWinsOverRebuildableSource()
    {
        // I1 判别：源是真实 TCH 标本，源重建「会成功」且产出与侧车不同的 overlay（40 墙，真实句柄）；
        // 侧车是单墙合成 overlay（句柄 29E）。任何源重建都会用源校验结果覆盖 persistedTch →
        // 断言只剩侧车这一条 29E 墙，证明 LoadWithCensus 命中侧车且未尝试/未采用源重建。
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dwg = Path.Combine(_project, "valid-sidecar.dwg");
        File.Copy(specimen!, dwg);
        WriteWorking(DrawingSession.WorkingPathFor(dwg));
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
    public void LoadWithCensus_ValidTchSidecar_UnreadableSource_StillHonoursSidecar()
    {
        string dwg = CreateProjectDwg("valid-sidecar-bad-source.dwg");
        WriteWorking(DrawingSession.WorkingPathFor(dwg));
        // 源字节在落侧车之前即损坏（侧车源哈希对应当前字节）：源重建会抛，
        // 侧车有效路径仍能产出 overlay（catch 回退 persistedTch，不中断 working 载入）。
        File.WriteAllBytes(dwg, new byte[] { 0x00, 0x01, 0x02, 0x03 });
        SaveCensus(_project, dwg);
        Assert.True(TchOverlayStore.Save(_project, dwg, WallOverlay()));
        Assert.False(TchOverlayStore.Load(_project, dwg).IsEmpty); // 侧车有效前提（源哈希匹配）

        DrawingSession session = CommandRouter.LoadWithCensus(dwg, _agentDir);

        TchGeomRecord wall = Assert.Single(session.TchOverlay.Walls);
        Assert.Equal(WallHandle, wall.Handle);
        Assert.Equal("TCH_WALL", wall.DxfClass);
        Assert.True(session.TchSupport.IsSupported("TCH_WALL"));
        Assert.Equal(1, session.Unparsed.TotalCount);
        Assert.Single(session.Summarize().Entities);
    }

    [SkippableFact]
    public void LoadWithCensus_RealSpecimen_MultiClassCensus_SidecarHonouredWithoutRebuild()
    {
        // I2：真实标本多类 census（TCH_WALL/TCH_DIMENSION2/TCH_OPENING/TCH_TEXT… 全部静态支持类），
        // 侧车覆盖所有静态支持类且墙改为合成单墙 29E（与源 40 墙可区分）。
        // 若缺失覆盖（missingSupported）或实现忽略 persistedTch → DrawingSession.Load 会源重建 →
        // 返回源 40 墙；断言侧车单墙 + 其余类计数保持 = 多类样本下侧车被完整采纳、无静默源重建。
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dwg = Path.Combine(_project, "real-multiclass.dwg");
        File.Copy(specimen!, dwg);
        DrawingSession first = DrawingSession.Load(dwg); // 物化 working + 真实 census/overlay
        Assert.True(first.TchOverlay.Walls.Count >= 2); // 源重建产出的 overlay 与侧车可区分

        UnparsedCensusStore.Save(_project, dwg, first.Unparsed);
        var sidecarOverlay = first.TchOverlay with { Walls = WallOverlay().Walls };
        Assert.True(TchOverlayStore.Save(_project, dwg, sidecarOverlay));

        TchOverlay loadedSidecar = TchOverlayStore.Load(_project, dwg);
        Assert.False(loadedSidecar.IsEmpty);
        TchSessionSupportMatrix sidecarMatrix = TchSessionSupportMatrix.For(loadedSidecar);
        var supportedCensus = first.Unparsed.Classes
            .Where(c => TchSupportMatrix.Instance.IsSupported(c.CppClassName)).ToList();
        Assert.True(supportedCensus.Count >= 3); // 多类 census 前提
        Assert.All(supportedCensus, c => Assert.True(
            sidecarMatrix.IsSupported(c.CppClassName),
            $"侧车未覆盖静态支持 census 类 {c.CppClassName} → 会触发 missingSupported 源重建"));

        DrawingSession session = CommandRouter.LoadWithCensus(dwg, _agentDir);

        TchGeomRecord wall = Assert.Single(session.TchOverlay.Walls); // 侧车胜出（源 40 墙会在此失败）
        Assert.Equal(WallHandle, wall.Handle);
        Assert.Equal(first.TchOverlay.DimRecords.Count, session.TchOverlay.DimRecords.Count);
        Assert.Equal(first.TchOverlay.Openings.Count, session.TchOverlay.Openings.Count);
        Assert.Equal(first.TchOverlay.Texts.Count, session.TchOverlay.Texts.Count);
        Assert.True(session.TchSupport.IsSupported("TCH_WALL"));
        Assert.True(session.TchSupport.IsSupported("TCH_DIMENSION2"));
        Assert.True(session.TchSupport.IsSupported("TCH_OPENING"));
        Assert.True(session.TchSupport.IsSupported("TCH_TEXT"));
        Assert.Equal(first.Unparsed.TotalCount, session.Unparsed.TotalCount);
    }

    /// <summary>
    /// 合成对照（ledger `:28` 残留：不重建判别力标本门控）：标本缺席时仍成立的**合成**对照——
    /// 源是**可成功重建**的合成 plain DWG（无 TCH、读得动、不抛），census 侧车声明 TCH_WALL，
    /// TCH 侧车有效且覆盖该类 → 会话 overlay 必须正是侧车那一条 <c>29E</c> 墙。
    /// <para/>
    /// 判别力（标本缺席时成立）：若 <c>LoadWithCensus</c> 不再把 <c>persistedTch</c> 传给
    /// <c>DrawingSession.Load</c>（或后者丢弃它），源重建只会得到 Empty → 本用例立刻红。
    /// 既有合成用例用的是**损坏源**（走 catch 回退分支），本用例走的是「源可重建且成功」分支。
    /// <para/>
    /// 判别力边界（如实披露，不得夸大）：本用例**不能**区分「未尝试源重建」与「尝试源重建后回落到侧车」——
    /// 无 TCH 的合成源重建结果恒为 Empty，服务按
    /// <c>sourceOverlay.IsEmpty ? persistedTch : sourceOverlay</c> 回落到侧车，两种实现**观测等价**；
    /// 该区分只能由标本门控的两条用例（源重建产出**不同** overlay）承担，标本缺席时仍会 Skip。
    /// </summary>
    [Fact]
    public void LoadWithCensus_RebuildableSyntheticSource_SidecarStillHonoured()
    {
        string dwg = CreateProjectDwg("synthetic-rebuildable.dwg");
        WriteWorking(DrawingSession.WorkingPathFor(dwg));
        SaveCensus(_project, dwg);
        Assert.True(TchOverlayStore.Save(_project, dwg, WallOverlay()));
        Assert.False(TchOverlayStore.Load(_project, dwg).IsEmpty); // 侧车有效前提（源哈希匹配）

        DrawingSession session = CommandRouter.LoadWithCensus(dwg, _agentDir);

        TchGeomRecord wall = Assert.Single(session.TchOverlay.Walls);
        Assert.Equal(WallHandle, wall.Handle);
        Assert.Equal("TCH_WALL", wall.DxfClass);
        Assert.True(session.TchSupport.IsSupported("TCH_WALL"));
        Assert.Equal(1, session.Unparsed.TotalCount);
        Assert.Single(session.Summarize().Entities);
    }

    /// <summary>
    /// 回退覆盖补齐（ledger `:27` ④「fallback tests don't cover CLI-source-rebuild-with-TCH」）：
    /// 侧车失效（损坏 → <see cref="TchOverlayStore.Load"/> fail-closed Empty）且**源重建确实含 TCH** 时，
    /// 会话 overlay 必须来自源重建（不得停在 Empty、不得假称已解析）。
    /// 既有回退用例都用无 TCH 的合成源（overlay 只能为 Empty），本用例钉住「回退分支里源重建真的产出 overlay」。
    /// </summary>
    [SkippableFact]
    public void LoadWithCensus_CorruptTchSidecar_SourceRebuildWithTch_RebuildFillsOverlay()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string dwg = Path.Combine(_project, "rebuild-with-tch.dwg");
        File.Copy(specimen!, dwg);
        DrawingSession first = DrawingSession.Load(dwg); // 物化 working + 真实 census/overlay
        Assert.False(first.TchOverlay.IsEmpty, "标本源必须真含 TCH（否则本用例不构成「源重建含 TCH」）");
        Assert.NotEmpty(first.TchOverlay.Walls);

        UnparsedCensusStore.Save(_project, dwg, first.Unparsed);
        Directory.CreateDirectory(_agentDir);
        File.WriteAllText(Path.Combine(_agentDir, "tch-overlay.json"), "{not-json");
        Assert.True(TchOverlayStore.Load(_project, dwg).IsEmpty); // 侧车损坏前提（fail-closed Empty）

        DrawingSession session = CommandRouter.LoadWithCensus(dwg, _agentDir);

        // 侧车失效 → persistedTch 为 Empty → 源存在 → 从源 DWG 重建 overlay（不得停在 Empty）。
        Assert.False(session.TchOverlay.IsEmpty);
        Assert.Equal(first.TchOverlay.Walls.Count, session.TchOverlay.Walls.Count);
        Assert.True(session.TchSupport.IsSupported("TCH_WALL"));
        Assert.Equal(first.Unparsed.TotalCount, session.Unparsed.TotalCount);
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
