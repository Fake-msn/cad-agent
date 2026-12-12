using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#6 T7：跨 DWG 聚合 schema 预留——读写器往返、缺文件返回空聚合、原子覆盖。</summary>
public class ProjectAggregateStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "agg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyAggregate()
    {
        var agg = ProjectAggregateStore.Load(Path.Combine(_dir, "project.json"));
        Assert.Empty(agg.Drawings);
    }

    [Fact]
    public void SaveLoad_RoundTrip_PreservesEntries()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "project.json");
        var entry = new ProjectAggregateEntry("a.dwg", "h1",
            new[] { new StoreyRecord("S0", "3", new[] { 3 }, FloorKind.Upper, "e", 0.95,
                Provenance.GeometryInference, false, false, null, null) },
            new[] { "room-a" }, 12, "sh1");
        ProjectAggregateStore.Save(p, new ProjectAggregate(new[] { entry }, DateTimeOffset.UnixEpoch));

        var back = ProjectAggregateStore.Load(p);
        Assert.Single(back.Drawings);
        Assert.Equal("a.dwg", back.Drawings[0].DrawingPath);
        Assert.Equal(new[] { 3 }, back.Drawings[0].Storeys[0].Floors);
        Assert.Equal("sh1", back.Drawings[0].StoreySourceHash);
    }

    [Fact]
    public void Save_OverwritesExistingAtomically()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "project.json");
        ProjectAggregateStore.Save(p, new ProjectAggregate(Array.Empty<ProjectAggregateEntry>(), DateTimeOffset.UnixEpoch));
        ProjectAggregateStore.Save(p, new ProjectAggregate(
            new[] { new ProjectAggregateEntry("b.dwg", "h2", Array.Empty<StoreyRecord>(), Array.Empty<string>(), 0, null) },
            DateTimeOffset.UnixEpoch));
        Assert.Equal("b.dwg", ProjectAggregateStore.Load(p).Drawings[0].DrawingPath);
        Assert.False(File.Exists(p + ".tmp"));   // 原子写不留残留
    }

    // —— 以下为用户关键要求的加性用例（brief 模板三例逐字保留）：损坏文件口径 + 确认字段序列化 ——

    [Fact]
    public void Load_CorruptFile_ReturnsEmptyAggregate()
    {
        // 与 building.json 同口径：损坏→不崩、视为未录入（空聚合）。
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "project.json");
        File.WriteAllText(p, "{ not valid json");
        var agg = ProjectAggregateStore.Load(p);
        Assert.Empty(agg.Drawings);
    }

    [Fact]
    public void SaveLoad_RoundTrip_PreservesConfirmationFields()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "project.json");
        var ts = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var entry = new ProjectAggregateEntry("c.dwg", "h3",
            new[] { new StoreyRecord("S1", "3", new[] { 3 }, FloorKind.Upper, "e", 1.0,
                Provenance.HumanConfirmed, false, true, "op-a", ts) },
            Array.Empty<string>(), 0, "sh3");
        ProjectAggregateStore.Save(p, new ProjectAggregate(new[] { entry }, DateTimeOffset.UnixEpoch));

        var back = ProjectAggregateStore.Load(p);
        var s = back.Drawings[0].Storeys[0];
        Assert.True(s.Confirmed);
        Assert.Equal("op-a", s.ConfirmedBy);
        Assert.Equal(ts, s.ConfirmedTs);
        Assert.Equal(1.0, s.Confidence);
        Assert.Equal(Provenance.HumanConfirmed, s.Provenance);
        Assert.Equal(new[] { 3 }, s.Floors);
    }
}
