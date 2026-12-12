using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#2 T1：overlay 新增 RoomCandidates/Obstacles 两表——JSON 加性（旧文件无键 → 空表）、
/// Upsert 按 Id/Handle 幂等、Save→Load 往返保留确认状态。</summary>
public class SemanticOverlayRoomTablesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "overlay-rooms-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static RoomCandidate Cand(string id, bool confirmed = false) => new(
        id, "商铺", "S0", new[] { 0d, 0, 4000, 0, 4000, 3000, 0, 3000 },
        new InscribeRect(200, 200, 3600, 2600), 12.0, 0.75, Provenance.GeometryInference,
        new[] { "21E00" }, RoomCandidateFlags.None, PolygonNormalizer.Hash(new[] { 0d, 0, 4000, 0, 4000, 3000, 0, 3000 }),
        confirmed, confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null);

    [Fact]
    public void Load_LegacyJsonWithoutNewTables_YieldsEmptyLists()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        File.WriteAllText(p, "{\"Annotations\":[],\"Mappings\":[],\"Version\":7}");
        var o = SemanticOverlay.Load(p);
        Assert.NotNull(o.RoomCandidates);
        Assert.NotNull(o.Obstacles);
        Assert.Empty(o.RoomCandidates);
        Assert.Empty(o.Obstacles);
        Assert.Equal(7, o.Version);
    }

    [Fact]
    public void Load_ExplicitNullTables_NormalizesToEmpty()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        File.WriteAllText(p, "{\"RoomCandidates\":null,\"Obstacles\":null}");
        var o = SemanticOverlay.Load(p);
        Assert.Empty(o.RoomCandidates);
        Assert.Empty(o.Obstacles);
    }

    [Fact]
    public void UpsertRoomCandidate_SameId_ReplacesAndKeepsSingleRow()
    {
        var o = new SemanticOverlay();
        o.UpsertRoomCandidate(Cand("R1"));
        o.UpsertRoomCandidate(Cand("R1", confirmed: true));
        Assert.Single(o.RoomCandidates);
        Assert.True(o.RoomCandidates[0].Confirmed);
        Assert.Equal("Fake-msn", o.RoomCandidates[0].ConfirmedBy);
    }

    [Fact]
    public void UpsertObstacle_SameHandle_Replaces()
    {
        var o = new SemanticOverlay();
        var item = new ObstacleItem("3F1", SemanticClass.Column, "柱", new[] { 0d, 0, 600, 600 },
            null, ObstacleSource.Native, "S0", true);
        o.UpsertObstacle(item);
        o.UpsertObstacle(item with { GeometryAvailable = false, Bbox = null });
        Assert.Single(o.Obstacles);
        Assert.False(o.Obstacles[0].GeometryAvailable);
    }

    [Fact]
    public void Upsert_HandleAndId_CaseInsensitive_Dedupes()
    {
        // 句柄/Id 是 hex 或句柄拼接标识，COM 原生大写 vs 遍历路径小写必须视为同一行（M6 口径）。
        var o = new SemanticOverlay();
        o.UpsertObstacle(new ObstacleItem("3F1", SemanticClass.Column, "柱", null,
            null, ObstacleSource.Native, "S0", false));
        o.UpsertObstacle(new ObstacleItem("3f1", SemanticClass.Column, "柱", new[] { 0d, 0, 600, 600 },
            null, ObstacleSource.Native, "S0", true));
        Assert.Single(o.Obstacles);

        o.UpsertRoomCandidate(Cand("R1"));
        o.UpsertRoomCandidate(Cand("r1", confirmed: true));
        Assert.Single(o.RoomCandidates);
        Assert.True(o.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void SaveLoad_RoundTrip_PreservesCandidatesAndObstacles()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        var o = new SemanticOverlay();
        o.UpsertRoomCandidate(Cand("R1", confirmed: true));
        o.UpsertObstacle(new ObstacleItem("3F1", SemanticClass.Wall, "墙",
            new[] { 0d, 0, 4000, 240 }, null, ObstacleSource.Explode, "S0", true));
        int v = o.Version;
        o.Save(p);
        var back = SemanticOverlay.Load(p);
        Assert.Equal(v + 1, back.Version);
        Assert.Single(back.RoomCandidates);
        Assert.True(back.RoomCandidates[0].Confirmed);
        Assert.Equal("商铺", back.RoomCandidates[0].Name);
        Assert.Single(back.Obstacles);
        Assert.Equal(SemanticClass.Wall, back.Obstacles[0].Class);
    }
}