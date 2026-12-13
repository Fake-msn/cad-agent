using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class LightingProposalStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-store-" + Guid.NewGuid().ToString("N"));

    public LightingProposalStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static LightingProposal Proposal(string roomId = "room-1", ProposalStatus status = ProposalStatus.Proposed) =>
        new(roomId, "S0", new GridSpec(1, 1, 3000, 1500, 1500),
            new[] { new LuminairePoint(1500, 1500, "LAMP", "0", false, false) },
            "grid-default", Array.Empty<ClearanceViolation>(), Array.Empty<NudgeAudit>(),
            status, "hash-1");

    [Fact]
    public void SaveThenLoad_RoundTripPreservesProposal()
    {
        string path = Path.Combine(_dir, "proposals.json");
        LightingProposalStore.Save(path, new[] { Proposal() });
        var back = LightingProposalStore.Load(path);
        Assert.Single(back);
        Assert.Equal("room-1", back[0].RoomId);
        Assert.Equal(1500, back[0].Points[0].X);
        Assert.Equal(ProposalStatus.Proposed, back[0].Status);
        Assert.Equal("hash-1", back[0].SourceHash);
    }

    [Fact]
    public void Save_LeavesNoTmpFileBehind()
    {
        string path = Path.Combine(_dir, "proposals.json");
        LightingProposalStore.Save(path, new[] { Proposal() });
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Save_OverwritesExistingFileWithNewContent()
    {
        string path = Path.Combine(_dir, "proposals.json");
        LightingProposalStore.Save(path, new[] { Proposal("room-1") });
        LightingProposalStore.Save(path, new[] { Proposal("room-2", ProposalStatus.Confirmed) });
        var back = LightingProposalStore.Load(path);
        Assert.Single(back);
        Assert.Equal("room-2", back[0].RoomId);
        Assert.Equal(ProposalStatus.Confirmed, back[0].Status);
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyList()
    {
        Assert.Empty(LightingProposalStore.Load(Path.Combine(_dir, "nope.json")));
    }

    [Fact]
    public void Load_CorruptJson_ThrowsInsteadOfSilentlyEmpty()
    {
        string path = Path.Combine(_dir, "proposals.json");
        File.WriteAllText(path, "{ this is not json");
        Assert.ThrowsAny<Exception>(() => LightingProposalStore.Load(path));
    }

    [Fact]
    public void ComputeSourceHash_SameInputs_StableAndOrderIndependent()
    {
        var room = new RoomCandidate("room-1", "商铺", "S0", new[] { 0d, 0, 1, 0, 1, 1, 0, 1 },
            new InscribeRect(0, 0, 1000, 1000), 1, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-hash", true, "Fake-msn", null);
        var a = new ObstacleItem("o1", SemanticClass.Wall, "any", new[] { 0d, 0, 0, 1, 1, 0 }, null,
            ObstacleSource.Native, "S0", true);
        var b = new ObstacleItem("o2", SemanticClass.Column, "any", new[] { 2d, 2, 0, 3, 3, 0 }, null,
            ObstacleSource.Native, "S0", true);
        string h1 = LightingProposalStore.ComputeSourceHash(room, new[] { a, b });
        string h2 = LightingProposalStore.ComputeSourceHash(room, new[] { b, a });
        Assert.Equal(h1, h2);
        Assert.Equal(64, h1.Length);
    }

    [Fact]
    public void ComputeSourceHash_ChangedObstacleBbox_ChangesHash()
    {
        var room = new RoomCandidate("room-1", "商铺", "S0", new[] { 0d, 0, 1, 0, 1, 1, 0, 1 },
            new InscribeRect(0, 0, 1000, 1000), 1, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-hash", true, "Fake-msn", null);
        var a = new ObstacleItem("o1", SemanticClass.Wall, "any", new[] { 0d, 0, 0, 1, 1, 0 }, null,
            ObstacleSource.Native, "S0", true);
        var a2 = new ObstacleItem("o1", SemanticClass.Wall, "any", new[] { 0d, 0, 0, 2, 2, 0 }, null,
            ObstacleSource.Native, "S0", true);
        Assert.NotEqual(
            LightingProposalStore.ComputeSourceHash(room, new[] { a }),
            LightingProposalStore.ComputeSourceHash(room, new[] { a2 }));
    }
}
