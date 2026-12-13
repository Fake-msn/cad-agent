using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#6 T1：overlay 加性——缺键/显式 null 归一为空表、Upsert 按 SheetId 幂等、确认状态往返保留。</summary>
public class SemanticOverlayStoreyTablesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "overlay-storey-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static StoreyRecord S(string sheet, bool confirmed = false) =>
        new(sheet, "3", new[] { 3 }, FloorKind.Upper, "图名", 0.95,
            confirmed ? Provenance.HumanConfirmed : Provenance.GeometryInference,
            false, confirmed, confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null);

    [Fact]
    public void Load_LegacyJsonWithoutStoreys_YieldsEmptyAndNullHash()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        File.WriteAllText(p, "{\"Annotations\":[],\"Mappings\":[],\"Version\":3}");
        var o = SemanticOverlay.Load(p);
        Assert.NotNull(o.Storeys);
        Assert.Empty(o.Storeys);
        Assert.Null(o.StoreySourceHash);
    }

    [Fact]
    public void Load_ExplicitNullStoreys_NormalizesToEmpty()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        File.WriteAllText(p, "{\"Storeys\":null,\"StoreySourceHash\":null}");
        var o = SemanticOverlay.Load(p);
        Assert.Empty(o.Storeys);
        Assert.Null(o.StoreySourceHash);
    }

    [Fact]
    public void UpsertStorey_SameSheet_ReplacesKeepingSingleRow()
    {
        var o = new SemanticOverlay();
        o.UpsertStorey(S("S0"));
        o.UpsertStorey(S("S0", confirmed: true));
        Assert.Single(o.Storeys);
        Assert.True(o.Storeys[0].Confirmed);
        Assert.Equal("Fake-msn", o.Storeys[0].ConfirmedBy);
    }

    [Fact]
    public void SaveLoad_RoundTrip_PreservesStoreysAndHash()
    {
        Directory.CreateDirectory(_dir);
        string p = Path.Combine(_dir, "semantic.json");
        var o = new SemanticOverlay { StoreySourceHash = "sh-1" };
        o.UpsertStorey(S("S0", confirmed: true));
        o.Save(p);
        var back = SemanticOverlay.Load(p);
        Assert.Equal("sh-1", back.StoreySourceHash);
        Assert.True(back.Storeys[0].Confirmed);
    }
}
