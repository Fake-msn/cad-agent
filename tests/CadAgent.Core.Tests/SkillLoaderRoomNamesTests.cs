namespace CadAgent.Core.Tests;

/// <summary>切片#2 T2：可选 rooms.yaml —— 无文件→空；空串/重复名→InvalidSkillException（strict parity with aliases.yaml）。</summary>
public class SkillLoaderRoomNamesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "skill-rooms-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private void WriteSkill(string? roomsYaml)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "skill.yaml"),
            "name: test-skill\nversion: 1.0.0\ndiscipline: 电气\ndrawingType: 平面\ndescription: t\n");
        if (roomsYaml is not null) File.WriteAllText(Path.Combine(_dir, "rooms.yaml"), roomsYaml);
    }

    [Fact]
    public void LoadDirectory_NoRoomsFile_YieldsEmpty()
    {
        WriteSkill(null);
        Assert.Empty(SkillLoader.LoadDirectory(_dir).RoomNames);
    }

    [Fact]
    public void LoadDirectory_RoomNames_LoadedInFileOrder()
    {
        WriteSkill("names:\n  - 商铺\n  - 变配电站\n  - 电井\n");
        var pkg = SkillLoader.LoadDirectory(_dir);
        Assert.Equal(new[] { "商铺", "变配电站", "电井" }, pkg.RoomNames);
    }

    [Fact]
    public void LoadDirectory_EmptyOrNullName_Throws()
    {
        WriteSkill("names:\n  - 商铺\n  - \"\"\n");
        Assert.Throws<InvalidSkillException>(() => SkillLoader.LoadDirectory(_dir));
    }

    [Fact]
    public void LoadDirectory_DuplicateName_Throws()
    {
        WriteSkill("names:\n  - 商铺\n  - 商铺\n");
        Assert.Throws<InvalidSkillException>(() => SkillLoader.LoadDirectory(_dir));
    }

    [Fact]
    public void LoadDirectory_NamesNotAList_Throws()
    {
        WriteSkill("names: 商铺\n");
        Assert.Throws<InvalidSkillException>(() => SkillLoader.LoadDirectory(_dir));
    }
}
