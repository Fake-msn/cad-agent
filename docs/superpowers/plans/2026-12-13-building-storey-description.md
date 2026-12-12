# 楼层归属 + 房间清单 + 逐层文字描述（切片 #6）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把 #2 冻结的 `RoomCandidate` + `SheetRecord` 事实升级为「楼层归属 + 每层房间清单 + 可回指事实的 Markdown 描述」，解析不出层号绝不猜、LLM 永不自造事实。

**Architecture:** Core 加契约记录与 overlay 加性表（`Storeys` + `StoreySourceHash`）；Data/Semantic 三个纯函数（`StoreyParser` / `DesignNoteFloorScanner` / `BuildingFactsAssembler`）+ `BuildingDescriptionService`（事实模板 + LLM 校验降级，LLM 走既有 `ILlmClient`）；CLI 编排 scan 接线与四条命令；View 不动；`ProjectAggregate` 仅 schema 预留（读写器+往返测试，无跑批）。

**Tech Stack:** .NET 8 / C#、ACadSharp 3.8.35（pinned）、xUnit、既有 `CadAgent.Core.Llm`（`ILlmClient`/`ProviderProfile`/`DataPolicy`/`DpapiKeyProtector`/`LlmConfigStore`）、SQLite 审计链。

**Spec:** `docs/superpowers/specs/2026-12-13-building-storey-description-design.md`

## Global Constraints

- 不新建项目、不新增 NuGet；ACadSharp 保持 3.8.35。
- 加性：overlay JSON 字段、stdout 键、审计 kind 只增不改；`semantic scan` 旧 stdout 键与既有审计逐字不变。
- 楼层解析不猜：无层号或冲突 → 空集合；区间/列表（`1~3`/`1-4`/`2，4，6`）**永不自动归属**（置信 0.5 + `RequiresConfirmation=true`）。
- 描述层只读：不参与 census/gate 结论，不改准入等级。
- 事实是唯一真相：Markdown 每条陈述必须可回指 FactId；LLM 校验器不过即退回纯事实模板。
- 共享归属必须显式披露（`SharedAcross`/`SharedSheets`），不得让读者误以为每层都有独立平面图。
- `StoreySourceHash`（图名+标题栏属性内容哈希）与 #2 的 `RoomSourceHash` 各管各的失效。
- 对账只披露不拦截；`describe` 无权威层数或差额时仍 exit 0。
- 不新增 `SemanticClass`/`Provenance` 枚举成员：解析结果用 `Provenance.GeometryInference`，人工确认用 `Provenance.HumanConfirmed`。
- 真实语料、`building.json`、aggregate、Markdown 产物不入 git；报告不含绝对路径/机名/用户名。
- 不改 #2 冻结契约（`RoomCandidate`/`ObstacleItem`/`SheetRecord` 字段不动）。
- `dotnet test` 一次只传一个项目（多项目 MSB1008 不运行）；全 sln 门禁连续两轮 0 失败，超时 ≥30 min。
- 提交署名用环境变量，不改 git config：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`。
- push / 更新 PR / 合并分别等用户显式授权，本计划不含任何推送步骤。
- 退出码：0 成功 / 1 失败与用法错误 / 2 无事实可描述（沿用仓库既有口径，未启用 3）。

## File Structure

| 文件 | 职责 |
|---|---|
| `src/CadAgent.Core/StoreyModel.cs`（新） | `FloorKind`/`StoreyRecord`/`FloorEvidence`/`BuildingRecord`/`BuildingFacts`/`FloorFact`/`SheetFact`/`RoomFact`/`Reconciliation`/`DescriptionMode`/`ProjectAggregate`/`ProjectAggregateEntry` 记录 |
| `src/CadAgent.Core/SemanticOverlay.cs`（改） | 新增 `Storeys` 表 + `StoreySourceHash`（JSON 加性、Load 空归一、`UpsertStorey`） |
| `src/CadAgent.Data/Semantic/StoreyParser.cs`（新） | 图名/标题栏 → 楼层集合 + 类型 + 置信 + 证据（纯函数） |
| `src/CadAgent.Data/Semantic/DesignNoteFloorScanner.cs`（新） | 设计说明 TEXT → `FloorEvidence`（0.5，只披露） |
| `src/CadAgent.Data/Semantic/BuildingFactsAssembler.cs`（新） | Storeys + RoomCandidates + SheetRecords + BuildingRecord → `BuildingFacts`（归集/共享/未归属/对账/FactId） |
| `src/CadAgent.Data/BuildingDescriptionService.cs`（新） | 事实模板渲染 + LLM 散文 + 校验器 + 降级三态 |
| `src/CadAgent.Cli/CommandRouter.Storeys.cs`（新） | scan 接线 + `semantic storeys` / `confirm-storey` |
| `src/CadAgent.Cli/CommandRouter.Building.cs`（新） | `building confirm-floors` / `building describe`（含出境闸与 `building.json`） |
| `src/CadAgent.Cli/CommandRouter.cs`（改） | `semantic` 子命令分派 + scan 末尾接线；新增 `building` 顶层命令分派 |
| `docs/verification/storey-description-protocol.md`（新） | 标本验收协议、逐图记录模板、跨机比较字段 |

---

### Task 1: Core 契约记录与 overlay 加性表

**Files:**
- Create: `src/CadAgent.Core/StoreyModel.cs`
- Modify: `src/CadAgent.Core/SemanticOverlay.cs`
- Test: `tests/CadAgent.Core.Tests/StoreyModelTests.cs`
- Test: `tests/CadAgent.Core.Tests/SemanticOverlayStoreyTablesTests.cs`

**Interfaces:**
- Consumes: 既有 `Provenance`（`SemanticModel.cs`）、`SemanticOverlay`（`SemanticOverlay.cs`，含 #2 的 `RoomCandidates`/`RoomSourceHash`）。
- Produces（后续任务逐字依赖）:
  - `enum FloorKind { Ground, Basement, Upper, Roof, Equipment, Mezzanine, Refuge, Unknown }`
  - `record StoreyRecord(string SheetId, string? FloorLabel, IReadOnlyList<int> Floors, FloorKind Kind, string Evidence, double Confidence, Provenance Provenance, bool RequiresConfirmation, bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs)`
  - `record FloorEvidence(int? Above, int? Below, string Text, string Handle, double Confidence)`
  - `record BuildingRecord(int? Above, int? Below, string? ConfirmedBy, DateTimeOffset? ConfirmedTs)`
  - `enum DescriptionMode { Facts, Llm }`
  - `record BuildingFacts(IReadOnlyList<FloorFact> Floors, IReadOnlyList<SheetFact> UnassignedSheets, IReadOnlyList<RoomFact> UnassignedRooms, Reconciliation Reconciliation, IReadOnlyList<FloorEvidence> DesignNoteEvidence, bool RoomsStale)`
  - `record FloorFact(string FactId, int? Number, string Label, FloorKind Kind, IReadOnlyList<SheetFact> OwnSheets, IReadOnlyList<SheetFact> SharedSheets, IReadOnlyList<RoomFact> Rooms, IReadOnlyList<string> Evidence)`
  - `record SheetFact(string FactId, string SheetId, string Name, string? Number, string? Scale, string? Discipline, IReadOnlyList<int> PendingFloors)`
  - `record RoomFact(string FactId, string CandidateId, string Name, double AreaM2, string State, IReadOnlyList<int> SharedAcross)`
  - `record Reconciliation(int? AuthoritativeAbove, int? AuthoritativeBelow, IReadOnlyList<int> IndependentFloors, IReadOnlyList<int> SharedFloors, IReadOnlyList<int> Missing, IReadOnlyList<int> Extra)`
  - `record ProjectAggregate(IReadOnlyList<ProjectAggregateEntry> Drawings, DateTimeOffset BuiltAt)`
  - `record ProjectAggregateEntry(string DrawingPath, string SourceHash, IReadOnlyList<StoreyRecord> Storeys, IReadOnlyList<string> RoomCandidateIds, int ObstacleCount, string? StoreySourceHash)`
  - `SemanticOverlay.Storeys`（`List<StoreyRecord>`）/ `SemanticOverlay.StoreySourceHash`（`string?`）/ `UpsertStorey(StoreyRecord)`（键 = `SheetId`，`Ordinal`）

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/StoreyModelTests.cs`:

```csharp
using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#6 T1：契约记录可构造、值语义正确；ProjectAggregate 往返（schema 预留）。</summary>
public class StoreyModelTests
{
    private static StoreyRecord Storey(string sheet, int[] floors, FloorKind kind = FloorKind.Upper,
        double conf = 0.95, bool requires = false, bool confirmed = false) =>
        new(sheet, floors.Length == 1 ? floors[0].ToString() : null, floors, kind,
            "图名: 三层平面图", conf, confirmed ? Provenance.HumanConfirmed : Provenance.GeometryInference,
            requires, confirmed, confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null);

    [Fact]
    public void StoreyRecord_SingleFloor_HasLabelAndNoConfirmationRequired()
    {
        var s = Storey("S0", new[] { 3 });
        Assert.Equal("3", s.FloorLabel);
        Assert.Equal(new[] { 3 }, s.Floors);
        Assert.False(s.RequiresConfirmation);
        Assert.Equal(0.95, s.Confidence);
    }

    [Fact]
    public void StoreyRecord_RangeFloors_RequiresConfirmation()
    {
        var s = Storey("S1", new[] { 1, 2, 3 }, conf: 0.5, requires: true);
        Assert.Null(s.FloorLabel);
        Assert.Equal(new[] { 1, 2, 3 }, s.Floors);
        Assert.True(s.RequiresConfirmation);
    }

    [Fact]
    public void StoreyRecord_NoFloor_EmptyFloorsAndUnknownKind()
    {
        var s = Storey("S2", Array.Empty<int>(), FloorKind.Unknown, conf: 0, requires: true);
        Assert.Empty(s.Floors);
        Assert.Equal(FloorKind.Unknown, s.Kind);
    }

    [Fact]
    public void ProjectAggregate_RoundTrip_PreservesEntries()
    {
        var agg = new ProjectAggregate(new[]
        {
            new ProjectAggregateEntry("a.dwg", "hash-a", new[] { Storey("S0", new[] { 1 }) },
                new[] { "room-1" }, 12, "sh-a"),
        }, DateTimeOffset.UnixEpoch);
        string json = System.Text.Json.JsonSerializer.Serialize(agg);
        var back = System.Text.Json.JsonSerializer.Deserialize<ProjectAggregate>(json)!;
        Assert.Single(back.Drawings);
        Assert.Equal("a.dwg", back.Drawings[0].DrawingPath);
        Assert.Equal(new[] { 1 }, back.Drawings[0].Storeys[0].Floors);
        Assert.Equal(12, back.Drawings[0].ObstacleCount);
    }
}
```

`tests/CadAgent.Core.Tests/SemanticOverlayStoreyTablesTests.cs`:

```csharp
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
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~StoreyModelTests|FullyQualifiedName~SemanticOverlayStoreyTablesTests"`
Expected: 编译失败（`StoreyRecord`/`Storeys`/`UpsertStorey` 不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Core/StoreyModel.cs` 按 §Interfaces 逐字声明记录（无行为，XML doc 写明口径：Floors 空=未解析；多值=共享图纸；Confidence 0.95 单一层号 / 0.5 区间列表或低置信证据；Confirmed=人工确认）。**不新增 `Provenance` 成员**。

`src/CadAgent.Core/SemanticOverlay.cs`：在 `Obstacles` 之后追加

```csharp
    // 切片#6（spec §6）：楼层归属独立表 + 失效键（图名/标题栏属性内容哈希）。
    // JSON 加性：旧 overlay 无此字段 → null → Load 归一为空 List；与 #2 的 RoomSourceHash 各管各的失效。
    public List<StoreyRecord> Storeys { get; set; } = new();
    public string? StoreySourceHash { get; set; }
```

`Load` 内既有归一之后追加 `overlay.Storeys ??= new();`；并新增：

```csharp
    /// <summary>按 SheetId 幂等替换（人工确认/失效都走这里，保证单行）。</summary>
    public void UpsertStorey(StoreyRecord s)
    {
        int i = Storeys.FindIndex(x => string.Equals(x.SheetId, s.SheetId, StringComparison.Ordinal));
        if (i >= 0) Storeys[i] = s; else Storeys.Add(s);
    }
```

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj`
Expected: 全绿（新增 8 例），既有 Core 用例 0 失败。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/StoreyModel.cs src/CadAgent.Core/SemanticOverlay.cs tests/CadAgent.Core.Tests/StoreyModelTests.cs tests/CadAgent.Core.Tests/SemanticOverlayStoreyTablesTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(core): 楼层归属契约与 overlay 加性表"
```

### Task 2: `StoreyParser`（图名/标题栏 → 楼层集合 + 类型 + 置信）

**Files:**
- Create: `src/CadAgent.Data/Semantic/StoreyParser.cs`
- Test: `tests/CadAgent.Data.Tests/StoreyParserTests.cs`

**Interfaces:**
- Consumes: `SheetRecord`（`src/CadAgent.Core/SheetModel.cs:4`：SheetId/Name/Number/Scale/Discipline/Date/FrameBounds/LayoutName/TitleAttributes）；Task 1 的 `FloorKind`。
- Produces:
  - `sealed record StoreyParseResult(string? FloorLabel, IReadOnlyList<int> Floors, FloorKind Kind, string Evidence, double Confidence, bool RequiresConfirmation)`
  - `static class StoreyParser { const double ConfSingle = 0.95; const double ConfRange = 0.5; static StoreyParseResult Parse(SheetRecord sheet); internal static StoreyParseResult ParseText(string? text, string source); internal static IReadOnlyList<int> ParseFloorList(string token); internal static int? ParseChineseNumeral(string s); }`
  - 口径：单一层号 → `Floors=[n]`、0.95、`RequiresConfirmation=false`；区间/列表 → 集合、0.5、`RequiresConfirmation=true`；无层号但类型可判定（屋面/屋顶/机房层/设备层/夹层/避难层）→ `Floors=[]` + Kind + 0.95 + 不需确认；无层号且类型不可判定 → 空 + `Kind=Unknown` + 0 + 需确认；不同层号冲突 → 空 + 两处证据 + 0 + 需确认。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/StoreyParserTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#6 T2：楼层解析矩阵——单一层号自动（0.95）、区间/列表待确认（0.5）、
/// 无层号类型桶（屋面/设备层等）、无层号不可判定、冲突不猜、标题栏优先。</summary>
public class StoreyParserTests
{
    private static SheetRecord Sheet(string name, string? number = null,
        IReadOnlyDictionary<string, string>? attrs = null) =>
        new("S0", name, number, "1:100", "电气", null, (0, 0, 100, 100), null,
            attrs ?? new Dictionary<string, string>());

    [Theory]
    [InlineData("一层平面图", 1, FloorKind.Ground)]
    [InlineData("1F平面图", 1, FloorKind.Ground)]
    [InlineData("三层平面图", 3, FloorKind.Upper)]
    [InlineData("十层平面图", 10, FloorKind.Upper)]
    [InlineData("十一层平面图", 11, FloorKind.Upper)]
    [InlineData("二十三层平面图", 23, FloorKind.Upper)]
    [InlineData("负一层平面图", -1, FloorKind.Basement)]
    [InlineData("地下2层平面图", -2, FloorKind.Basement)]
    [InlineData("B1平面图", -1, FloorKind.Basement)]
    public void Parse_SingleFloor_AutoWithHighConfidence(string name, int floor, FloorKind kind)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Equal(new[] { floor }, r.Floors);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(0.95, r.Confidence);
        Assert.False(r.RequiresConfirmation);
    }

    [Theory]
    [InlineData("屋面平面图", FloorKind.Roof)]
    [InlineData("屋顶平面图", FloorKind.Roof)]
    [InlineData("机房层平面图", FloorKind.Equipment)]
    [InlineData("设备层平面图", FloorKind.Equipment)]
    [InlineData("夹层平面图", FloorKind.Mezzanine)]
    [InlineData("避难层平面图", FloorKind.Refuge)]
    public void Parse_NoNumberButKindKnown_TypedBucketWithoutConfirmation(string name, FloorKind kind)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Empty(r.Floors);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(0.95, r.Confidence);
        Assert.False(r.RequiresConfirmation);
    }

    [Theory]
    [InlineData("1~3层平面图", new[] { 1, 2, 3 })]
    [InlineData("1-4层平面图", new[] { 1, 2, 3, 4 })]
    [InlineData("2，4，6层平面图", new[] { 2, 4, 6 })]
    public void Parse_RangeOrList_RequiresConfirmation(string name, int[] floors)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Equal(floors, r.Floors);
        Assert.Equal(0.5, r.Confidence);
        Assert.True(r.RequiresConfirmation);   // 永不自动归属（spec §4 不变量 1）
        Assert.Null(r.FloorLabel);
    }

    [Fact]
    public void Parse_NoFloorAndNoKind_EmptyAndRequiresConfirmation()
    {
        var r = StoreyParser.Parse(Sheet("平面图"));
        Assert.Empty(r.Floors);
        Assert.Equal(FloorKind.Unknown, r.Kind);
        Assert.True(r.RequiresConfirmation);
        Assert.Equal(0, r.Confidence);
    }

    [Fact]
    public void Parse_ConflictingFloors_DoesNotGuess()
    {
        var r = StoreyParser.Parse(Sheet("三层平面图（1F）"));
        Assert.Empty(r.Floors);
        Assert.True(r.RequiresConfirmation);
        Assert.Contains("三层", r.Evidence);
        Assert.Contains("1F", r.Evidence);
    }

    [Fact]
    public void Parse_TitleAttributeTakesPriorityOverName()
    {
        var attrs = new Dictionary<string, string> { ["图名"] = "五层平面图" };
        var r = StoreyParser.Parse(Sheet("平面图", attrs: attrs));
        Assert.Equal(new[] { 5 }, r.Floors);
        Assert.Contains("图名", r.Evidence);
    }

    [Fact]
    public void Parse_AttributeMissing_FallsBackToNameWithSourceNoted()
    {
        var r = StoreyParser.Parse(Sheet("二层平面图", number: "E-02"));
        Assert.Equal(new[] { 2 }, r.Floors);
        Assert.Contains("Name", r.Evidence);
    }

    [Fact]
    public void ParseFloorList_AcceptsRangeTildeAndComma()
    {
        Assert.Equal(new[] { 1, 2, 3 }, StoreyParser.ParseFloorList("1-3"));
        Assert.Equal(new[] { 1, 2, 3 }, StoreyParser.ParseFloorList("1~3"));
        Assert.Equal(new[] { 2, 4, 6 }, StoreyParser.ParseFloorList("2,4,6"));
        Assert.Equal(new[] { 5 }, StoreyParser.ParseFloorList("5"));
    }

    [Fact]
    public void ParseChineseNumeral_HandlesUpToNinetyNine()
    {
        Assert.Equal(1, StoreyParser.ParseChineseNumeral("一"));
        Assert.Equal(10, StoreyParser.ParseChineseNumeral("十"));
        Assert.Equal(11, StoreyParser.ParseChineseNumeral("十一"));
        Assert.Equal(23, StoreyParser.ParseChineseNumeral("二十三"));
        Assert.Equal(99, StoreyParser.ParseChineseNumeral("九十九"));
        Assert.Null(StoreyParser.ParseChineseNumeral("甲"));
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~StoreyParserTests"`
Expected: 编译失败（`StoreyParser` 不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Data/Semantic/StoreyParser.cs`:

```csharp
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

public sealed record StoreyParseResult(string? FloorLabel, IReadOnlyList<int> Floors, FloorKind Kind,
    string Evidence, double Confidence, bool RequiresConfirmation);

/// <summary>
/// 楼层解析（切片#6 spec §7）。确定性规则，零 IO、零 COM：
/// 来源优先序 标题栏属性（图名/图号键）→ sheet.Name → sheet.Number，属性缺失/乱码降级并注明来源。
/// 口径：单一层号 0.95 自动；区间/列表 0.5 且 RequiresConfirmation（永不自动归属）；
/// 无层号但类型可判定（屋面/屋顶/机房层/设备层/夹层/避难层）→ Floors 空 + Kind + 0.95；
/// 无层号且类型不可判定 / 不同层号冲突 → Floors 空 + RequiresConfirmation，绝不猜。
/// </summary>
public static class StoreyParser
{
    public const double ConfSingle = 0.95;
    public const double ConfRange = 0.5;

    private static readonly (string Key, FloorKind Kind)[] KindBuckets =
    {
        ("屋面", FloorKind.Roof), ("屋顶", FloorKind.Roof),
        ("机房层", FloorKind.Equipment), ("设备层", FloorKind.Equipment),
        ("夹层", FloorKind.Mezzanine), ("避难层", FloorKind.Refuge),
    };

    private static readonly Regex BasementRx =
        new(@"(?:地下|负)\s*(?<n>\d+|[一二三四五六七八九十]+)\s*层|(?:^|[^A-Za-z])B\s*(?<n2>\d+)(?![0-9])",
            RegexOptions.Compiled);
    private static readonly Regex ListRx =
        new(@"(?<list>\d+\s*[~～\-—,，、]\s*\d+(?:\s*[~～\-—,，、]\s*\d+)*)\s*层", RegexOptions.Compiled);
    private static readonly Regex SingleRx =
        new(@"(?:第)?\s*(?<n>\d+|[一二三四五六七八九十]+)\s*层|(?<f>\d+)\s*F(?![A-Za-z0-9])",
            RegexOptions.Compiled);

    public static StoreyParseResult Parse(SheetRecord sheet)
    {
        // 1) 标题栏属性（图名/图号键）
        if (sheet.TitleAttributes is { Count: > 0 })
        {
            foreach (var kv in sheet.TitleAttributes.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!kv.Key.Contains("图名") && !kv.Key.Contains("图号")) continue;
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                var r = ParseText(kv.Value, $"TitleAttributes[{kv.Key}]");
                if (r.Kind != FloorKind.Unknown || r.Floors.Count > 0) return r;
            }
        }
        // 2) Name
        var byName = ParseText(sheet.Name, "Name");
        if (byName.Kind != FloorKind.Unknown || byName.Floors.Count > 0) return byName;
        // 3) Number
        return ParseText(sheet.Number, "Number");
    }

    internal static StoreyParseResult ParseText(string? text, string source)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Empty(source, "(空)", FloorKind.Unknown, requires: true);

        // 地下室优先（“地下2层”含数字，避免被单层正则吞掉）
        var bm = BasementRx.Match(text);
        if (bm.Success)
        {
            string raw = bm.Groups["n"].Success ? bm.Groups["n"].Value : bm.Groups["n2"].Value;
            int? n = ParseNum(raw);
            if (n is not null) return Single(-n.Value, FloorKind.Basement, source, text);
        }

        // 区间/列表（必须先于单层正则）
        var lm = ListRx.Match(text);
        if (lm.Success)
        {
            var floors = ParseFloorList(lm.Groups["list"].Value);
            if (floors.Count > 1)
                return new StoreyParseResult(null, floors, KindOf(floors[0]), $"[{source}] {text}", ConfRange, true);
        }

        // 单层（可能有多个匹配 → 冲突）
        var singles = SingleRx.Matches(text)
            .Select(m => m.Groups["n"].Success ? m.Groups["n"].Value : m.Groups["f"].Value)
            .Select(ParseNum).Where(v => v is not null).Select(v => v!.Value).Distinct().ToList();
        if (singles.Count == 1) return Single(singles[0], KindOf(singles[0]), source, text);
        if (singles.Count > 1)
            return new StoreyParseResult(null, Array.Empty<int>(), FloorKind.Unknown,
                $"[{source}] {text}（冲突层号: {string.Join("/", singles)}）", 0, true);

        // 类型桶（无层号但类型可判定）
        foreach (var (key, kind) in KindBuckets)
            if (text.Contains(key, StringComparison.Ordinal))
                return new StoreyParseResult(null, Array.Empty<int>(), kind, $"[{source}] {text}", ConfSingle, false);

        return Empty(source, text, FloorKind.Unknown, requires: true);
    }

    internal static IReadOnlyList<int> ParseFloorList(string token)
    {
        var parts = token.Split(new[] { '~', '～', '-', '—', ',', '，', '、' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var nums = parts.Select(p => int.TryParse(p, out int v) ? (int?)v : null).ToList();
        if (nums.Any(n => n is null) || nums.Count == 0) return Array.Empty<int>();
        if (nums.Count == 2 && token.IndexOfAny(new[] { '~', '～', '-', '—' }) >= 0
            && nums[0]!.Value <= nums[1]!.Value)
            return Enumerable.Range(nums[0]!.Value, nums[1]!.Value - nums[0]!.Value + 1).ToList();
        return nums.Select(n => n!.Value).Distinct().OrderBy(v => v).ToList();
    }

    internal static int? ParseChineseNumeral(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (int.TryParse(s, out int direct)) return direct;
        const string digits = "零一二三四五六七八九";
        int total = 0, current = 0; bool sawDigit = false;
        foreach (char c in s)
        {
            int idx = digits.IndexOf(c);
            if (idx >= 0) { current = idx == 0 ? current : idx; sawDigit = true; }
            else if (c == '十') { total += (current == 0 ? 1 : current) * 10; current = 0; sawDigit = true; }
            else return null;
        }
        return sawDigit ? total + current : null;
    }

    private static int? ParseNum(string raw) => ParseChineseNumeral(raw.Trim());

    private static FloorKind KindOf(int floor) =>
        floor < 0 ? FloorKind.Basement : floor == 1 ? FloorKind.Ground : FloorKind.Upper;

    private static StoreyParseResult Single(int floor, FloorKind kind, string source, string text) =>
        new(floor.ToString(), new[] { floor }, kind, $"[{source}] {text}", ConfSingle, false);

    private static StoreyParseResult Empty(string source, string text, FloorKind kind, bool requires) =>
        new(null, Array.Empty<int>(), kind, $"[{source}] {text}", 0, requires);
}
```

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~StoreyParserTests"`
Expected: PASS（矩阵全绿）。若 `Parse_ConflictingFloors_DoesNotGuess` 失败，确认单层正则对“三层”与“1F”各产出一个匹配且 `Distinct` 后为 2。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/StoreyParser.cs tests/CadAgent.Data.Tests/StoreyParserTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(semantic): 楼层解析（单一层号自动/区间列表待确认/类型桶）"
```

### Task 3: 设计说明层数扫描 + `BuildingFactsAssembler`

**Files:**
- Create: `src/CadAgent.Data/Semantic/DesignNoteFloorScanner.cs`
- Create: `src/CadAgent.Data/Semantic/BuildingFactsAssembler.cs`
- Test: `tests/CadAgent.Data.Tests/DesignNoteFloorScannerTests.cs`
- Test: `tests/CadAgent.Data.Tests/BuildingFactsAssemblerTests.cs`

**Interfaces:**
- Consumes: Task 1 全部记录；`WalkedEntity`（`BlockWalker.cs:17`）；`SemanticOverlay.Storeys`/`RoomCandidates`/`RoomSourceHash`；`SheetRecord`。
- Produces:
  - `static class DesignNoteFloorScanner { const double Confidence = 0.5; static IReadOnlyList<FloorEvidence> Scan(IReadOnlyList<WalkedEntity> walked); }`
  - `static class BuildingFactsAssembler { static BuildingFacts Assemble(SemanticOverlay overlay, IReadOnlyList<SheetRecord> sheets, BuildingRecord? building, string? currentDrawingHash); }`
  - FactId 口径：`floor:<number>`（有编号）/ `floor:<kind>`（类型桶，如 `floor:roof`）/ `room:<candidateId>` / `sheet:<sheetId>` / `building:floors`。
  - 消费规则：`RequiresConfirmation=false` 的 Storey 才可归属（单一层号→own sheet；`Floors.Count>1`→共享复制到各层）；`RequiresConfirmation=true` → `UnassignedSheets`（带 `PendingFloors`）；`Rejected` 候选不进清单；`RoomSourceHash != currentDrawingHash` → `RoomsStale=true`。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/DesignNoteFloorScannerTests.cs`:

```csharp
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>切片#6 T3：设计说明层数扫描——只作 0.5 证据披露，不拦截。</summary>
public class DesignNoteFloorScannerTests
{
    private static WalkedEntity Text(string handle, string value) =>
        new(new TextEntity { Value = value, Height = 250, InsertPoint = (XYZ)new XY(0, 0) },
            handle, "0dt", 0, 0, "S0", new[] { (0d, 0d) });

    [Fact]
    public void Scan_AboveAndBelow_ExtractsBothWithLowConfidence()
    {
        var r = DesignNoteFloorScanner.Scan(new[]
        {
            Text("t1", "本工程地上18层，地下2层"),
        });
        var e = Assert.Single(r);
        Assert.Equal(18, e.Above);
        Assert.Equal(2, e.Below);
        Assert.Equal("t1", e.Handle);
        Assert.Equal(0.5, e.Confidence);
        Assert.Contains("地上18层", e.Text);
    }

    [Fact]
    public void Scan_NoMatch_ReturnsEmpty()
    {
        Assert.Empty(DesignNoteFloorScanner.Scan(new[] { Text("t2", "详见大样图") }));
    }

    [Fact]
    public void Scan_OnlyAbove_ReturnsBelowNull()
    {
        var e = Assert.Single(DesignNoteFloorScanner.Scan(new[] { Text("t3", "共6层住宅") }));
        Assert.Equal(6, e.Above);
        Assert.Null(e.Below);
    }
}
```

`tests/CadAgent.Data.Tests/BuildingFactsAssemblerTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#6 T3：事实组装——自动归属/共享复制/待确认未归属/驳回排除/stale 标注/对账差额。</summary>
public class BuildingFactsAssemblerTests
{
    private static SheetRecord Sheet(string id, string name) =>
        new(id, name, "E-01", "1:100", "电气", null, (0, 0, 100, 100), null, new Dictionary<string, string>());

    private static StoreyRecord Storey(string sheet, int[] floors, bool requires = false,
        bool confirmed = false, FloorKind kind = FloorKind.Upper, double conf = 0.95) =>
        new(sheet, floors.Length == 1 ? floors[0].ToString() : null, floors, kind,
            "图名", conf, confirmed ? Provenance.HumanConfirmed : Provenance.GeometryInference,
            requires, confirmed, confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null);

    private static RoomCandidate Room(string id, string sheet, string name, double area,
        RoomCandidateFlags flags = RoomCandidateFlags.None, bool rejected = false, bool confirmed = false) =>
        new(id, name, sheet, new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
            new InscribeRect(0, 0, 6000, 4000), area, 0.75, Provenance.NativeParameter,
            new[] { "w1" }, flags, "ph-" + id, confirmed, confirmed ? "Fake-msn" : null,
            confirmed ? DateTimeOffset.UnixEpoch : null, rejected);

    private static SemanticOverlay Overlay(string? roomHash = "rh-1", params object[] items)
    {
        var o = new SemanticOverlay { RoomSourceHash = roomHash };
        foreach (var it in items)
        {
            if (it is StoreyRecord s) o.UpsertStorey(s);
            else if (it is RoomCandidate c) o.UpsertRoomCandidate(c);
        }
        return o;
    }

    [Fact]
    public void Assemble_SingleFloorAuto_GroupsRoomsUnderFloor()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S0", new[] { 3 }),
            Room("room-a", "S0", "商铺", 24),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "三层平面图") }, null, "rh-1");

        var floor = Assert.Single(f.Floors);
        Assert.Equal("floor:3", floor.FactId);
        Assert.Equal(3, floor.Number);
        Assert.Single(floor.OwnSheets);
        Assert.Single(floor.Rooms);
        Assert.Equal("room:room-a", floor.Rooms[0].FactId);
        Assert.Empty(floor.SharedSheets);
        Assert.False(f.RoomsStale);
    }

    [Fact]
    public void Assemble_ConfirmedSharedSheet_ReplicatesRoomsWithSharedAcross()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S1", new[] { 1, 2, 3 }, requires: false, confirmed: true, conf: 1.0),
            Room("room-b", "S1", "商铺", 30),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S1", "1~3层平面图") }, null, "rh-1");

        Assert.Equal(3, f.Floors.Count);
        Assert.All(f.Floors, fl =>
        {
            Assert.Single(fl.SharedSheets);
            Assert.Empty(fl.OwnSheets);
            Assert.Equal(new[] { 1, 2, 3 }, fl.Rooms[0].SharedAcross);   // 共享披露
        });
    }

    [Fact]
    public void Assemble_UnconfirmedRange_GoesToUnassignedWithPendingFloors()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S2", new[] { 1, 2, 3 }, requires: true, conf: 0.5),
            Room("room-c", "S2", "商铺", 20),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S2", "1~3层平面图") }, null, "rh-1");

        Assert.Empty(f.Floors);
        var s = Assert.Single(f.UnassignedSheets);
        Assert.Equal(new[] { 1, 2, 3 }, s.PendingFloors);
        Assert.Single(f.UnassignedRooms);           // 房间不进任何楼层
    }

    [Fact]
    public void Assemble_RejectedCandidate_ExcludedFromLists()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S0", new[] { 1 }),
            Room("room-d", "S0", "杂物间", 5, rejected: true),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "一层平面图") }, null, "rh-1");
        Assert.Empty(Assert.Single(f.Floors).Rooms);
    }

    [Fact]
    public void Assemble_RoomsStale_WhenHashMismatch()
    {
        var o = Overlay(roomHash: "old", items: new object[] { Storey("S0", new[] { 1 }) });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "一层平面图") }, null, "new");
        Assert.True(f.RoomsStale);
    }

    [Fact]
    public void Assemble_Reconciliation_ReportsMissingAndExtra()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S0", new[] { 1 }),
            Storey("S3", new[] { 4 }),
        });
        var building = new BuildingRecord(3, 1, "Fake-msn", DateTimeOffset.UnixEpoch);  // 地上3层 地下1层
        var f = BuildingFactsAssembler.Assemble(o,
            new[] { Sheet("S0", "一层平面图"), Sheet("S3", "四层平面图") }, building, "rh-1");

        Assert.Equal(3, f.Reconciliation.AuthoritativeAbove);
        Assert.Equal(new[] { 1, 4 }, f.Reconciliation.IndependentFloors);
        Assert.Contains(2, f.Reconciliation.Missing);      // 2 层平面缺失
        Assert.Contains(-1, f.Reconciliation.Missing);     // 地下 1 层缺失
        Assert.Contains(4, f.Reconciliation.Extra);        // 4 层超出权威地上 3 层
    }

    [Fact]
    public void Assemble_NoAuthoritativeFloors_ReconciliationOnlyDisclosesFound()
    {
        var o = Overlay(items: new object[] { Storey("S0", new[] { 2 }) });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "二层平面图") }, null, "rh-1");
        Assert.Null(f.Reconciliation.AuthoritativeAbove);
        Assert.Empty(f.Reconciliation.Missing);
        Assert.Equal(new[] { 2 }, f.Reconciliation.IndependentFloors);
    }

    [Fact]
    public void Assemble_TypedBucketFloor_UsesKindFactId()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S9", Array.Empty<int>(), kind: FloorKind.Roof),
            Room("room-e", "S9", "屋面机房", 8),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S9", "屋面平面图") }, null, "rh-1");
        var floor = Assert.Single(f.Floors);
        Assert.Equal("floor:roof", floor.FactId);
        Assert.Null(floor.Number);
        Assert.Single(floor.Rooms);
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~DesignNoteFloorScannerTests|FullyQualifiedName~BuildingFactsAssemblerTests"`
Expected: 编译失败（两个类不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Data/Semantic/DesignNoteFloorScanner.cs`:

```csharp
using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>设计说明层数扫描（切片#6 spec §7）：只作 0.5 证据披露，不拦截、不进闸口。</summary>
public static class DesignNoteFloorScanner
{
    public const double Confidence = 0.5;
    private static readonly Regex AboveRx = new(@"(?:地上|共)\s*(?<n>\d+)\s*层", RegexOptions.Compiled);
    private static readonly Regex BelowRx = new(@"(?:地下)\s*(?<n>\d+)\s*层", RegexOptions.Compiled);

    public static IReadOnlyList<FloorEvidence> Scan(IReadOnlyList<WalkedEntity> walked)
    {
        var result = new List<FloorEvidence>();
        foreach (var w in walked)
        {
            if (w.Entity is not TextEntity t) continue;
            string text = (t.Value ?? "").Trim();
            if (text.Length == 0) continue;
            var a = AboveRx.Match(text); var b = BelowRx.Match(text);
            if (!a.Success && !b.Success) continue;
            result.Add(new FloorEvidence(
                a.Success ? int.Parse(a.Groups["n"].Value) : null,
                b.Success ? int.Parse(b.Groups["n"].Value) : null,
                text, w.HandlePath, Confidence));
        }
        return result.OrderBy(e => e.Handle, StringComparer.Ordinal).ToList();
    }
}
```

`src/CadAgent.Data/Semantic/BuildingFactsAssembler.cs`（要点逐条实现，FactId 口径与消费规则照 §Interfaces）:

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 事实组装（切片#6 spec §7）。每条事实带稳定 FactId 与 source；共享归属必须披露。
/// 消费规则：仅 RequiresConfirmation=false 的 Storey 可归属；区间/列表（多楼层）复制房间到各层并标 SharedAcross。
/// </summary>
public static class BuildingFactsAssembler
{
    public static BuildingFacts Assemble(SemanticOverlay overlay, IReadOnlyList<SheetRecord> sheets,
        BuildingRecord? building, string? currentDrawingHash)
    {
        bool stale = !string.Equals(overlay.RoomSourceHash ?? "", currentDrawingHash ?? "", StringComparison.Ordinal);
        var sheetById = sheets.ToDictionary(s => s.SheetId, StringComparer.Ordinal);
        var storeyById = overlay.Storeys.ToDictionary(s => s.SheetId, StringComparer.Ordinal);
        var roomsBySheet = overlay.RoomCandidates
            .Where(c => !c.Rejected)
            .GroupBy(c => c.SheetId ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        var floors = new Dictionary<string, FloorBuilder>(StringComparer.Ordinal);
        var unassignedSheets = new List<SheetFact>();
        var unassignedRooms = new List<RoomFact>();
        var independent = new SortedSet<int>();
        var shared = new SortedSet<int>();

        foreach (var sheet in sheets.OrderBy(s => s.SheetId, StringComparer.Ordinal))
        {
            var sf = new SheetFact($"sheet:{sheet.SheetId}", sheet.SheetId, sheet.Name, sheet.Number,
                sheet.Scale, sheet.Discipline, Array.Empty<int>());
            storeyById.TryGetValue(sheet.SheetId, out var st);
            var rooms = roomsBySheet.GetValueOrDefault(sheet.SheetId) ?? new List<RoomCandidate>();

            if (st is null || st.RequiresConfirmation)
            {
                unassignedSheets.Add(sf with { PendingFloors = st?.Floors ?? Array.Empty<int>() });
                unassignedRooms.AddRange(rooms.Select(c => RoomFactOf(c, Array.Empty<int>())));
                continue;
            }

            if (st.Floors.Count == 0)                       // 类型桶
            {
                var fb = Get(floors, $"floor:{st.Kind.ToString().ToLowerInvariant()}", null, st.Kind);
                fb.OwnSheets.Add(sf);
                fb.Rooms.AddRange(rooms.Select(c => RoomFactOf(c, Array.Empty<int>())));
                fb.Evidence.Add(st.Evidence);
                continue;
            }

            if (st.Floors.Count == 1)
            {
                var fb = Get(floors, $"floor:{st.Floors[0]}", st.Floors[0], st.Kind);
                fb.OwnSheets.Add(sf);
                fb.Rooms.AddRange(rooms.Select(c => RoomFactOf(c, Array.Empty<int>())));
                fb.Evidence.Add(st.Evidence);
                independent.Add(st.Floors[0]);
                continue;
            }

            // 共享图纸：复制房间到每个楼层并披露 SharedAcross
            foreach (int n in st.Floors)
            {
                var fb = Get(floors, $"floor:{n}", n, n < 0 ? FloorKind.Basement : n == 1 ? FloorKind.Ground : FloorKind.Upper);
                fb.SharedSheets.Add(sf with { PendingFloors = st.Floors });
                fb.Rooms.AddRange(rooms.Select(c => RoomFactOf(c, st.Floors)));
                fb.Evidence.Add(st.Evidence);
                if (!independent.Contains(n)) shared.Add(n);
            }
        }

        var expected = new SortedSet<int>();
        if (building?.Above is > 0) for (int i = 1; i <= building.Above; i++) expected.Add(i);
        if (building?.Below is > 0) for (int i = 1; i <= building.Below; i++) expected.Add(-i);
        var covered = new SortedSet<int>(independent); covered.UnionWith(shared);
        var missing = expected.Where(n => !covered.Contains(n)).ToList();
        var extra = covered.Where(n => expected.Count > 0 && !expected.Contains(n)).ToList();

        var recon = new Reconciliation(building?.Above, building?.Below,
            independent.ToList(), shared.Except(independent).ToList(), missing, extra);

        return new BuildingFacts(
            floors.Values.OrderBy(f => f.Number ?? int.MaxValue).ThenBy(f => f.FactId, StringComparer.Ordinal)
                .Select(f => f.Build()).ToList(),
            unassignedSheets, unassignedRooms, recon,
            DesignNoteFloorScanner.Scan(Array.Empty<WalkedEntity>()),   // 由 CLI 传入覆盖（见 Task 7）
            stale);
    }

    private static FloorBuilder Get(Dictionary<string, FloorBuilder> map, string factId, int? number, FloorKind kind)
    {
        if (!map.TryGetValue(factId, out var fb)) map[factId] = fb = new FloorBuilder(factId, number, kind);
        return fb;
    }

    private static RoomFact RoomFactOf(RoomCandidate c, IReadOnlyList<int> sharedAcross)
    {
        string state = c.Confirmed ? "已确认"
            : c.Flags.HasFlag(RoomCandidateFlags.Assumed) ? "假定区域（禁自动布灯）"
            : c.Flags.HasFlag(RoomCandidateFlags.Rotated) ? "旋转房间（禁自动布灯）"
            : c.Flags.HasFlag(RoomCandidateFlags.Unassigned) ? "未归属"
            : "待确认";
        return new RoomFact($"room:{c.Id}", c.Id, c.Name ?? "(无名)", c.AreaM2, state, sharedAcross);
    }

    private sealed class FloorBuilder
    {
        public FloorBuilder(string factId, int? number, FloorKind kind) { FactId = factId; Number = number; Kind = kind; }
        public string FactId { get; } public int? Number { get; } public FloorKind Kind { get; }
        public List<SheetFact> OwnSheets { get; } = new();
        public List<SheetFact> SharedSheets { get; } = new();
        public List<RoomFact> Rooms { get; } = new();
        public List<string> Evidence { get; } = new();
        public FloorFact Build() => new(FactId, Number, Number?.ToString() ?? Kind.ToString(), Kind,
            OwnSheets, SharedSheets, Rooms, Evidence);
    }
}
```

> 说明：扫描结果 `DesignNoteEvidence` 在本任务以空列表占位，CLI（Task 7）用 `with` 覆盖为真实扫描结果——保持纯函数签名稳定。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~DesignNoteFloorScannerTests|FullyQualifiedName~BuildingFactsAssemblerTests"`
Expected: PASS（12 例）。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/DesignNoteFloorScanner.cs src/CadAgent.Data/Semantic/BuildingFactsAssembler.cs tests/CadAgent.Data.Tests/DesignNoteFloorScannerTests.cs tests/CadAgent.Data.Tests/BuildingFactsAssemblerTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(semantic): 设计说明层数扫描与楼层事实组装"
```

### Task 4: `BuildingDescriptionService`（事实模板 + LLM 校验降级）

**Files:**
- Create: `src/CadAgent.Data/BuildingDescriptionService.cs`
- Test: `tests/CadAgent.Data.Tests/BuildingDescriptionServiceTests.cs`

**Interfaces:**
- Consumes: Task 1 记录；Task 3 `BuildingFactsAssembler` 产出的 `BuildingFacts`；既有 `ILlmClient`（`Core/Llm/ILlmClient.cs:18`：`ChatAsync(ChatRequest(IReadOnlyList<ChatMessage>, int MaxTokens, double Temperature=0.2, string? ImageUrl=null), ct) → ChatResponse(Content, Usage, Model)`）。
- Produces:
  - `sealed record DescriptionResult(string Markdown, DescriptionMode Mode, string? Reason)`
  - `static class BuildingDescriptionService { static string RenderFacts(BuildingFacts facts, string drawingName); static DescriptionResult RenderWithLlm(BuildingFacts facts, ILlmClient client, string drawingName); internal static bool Validate(string body, BuildingFacts facts, out string reason); }`
  - **校验器口径**：每条非空 bullet 必须以 `[fact:<id>]` 结尾且 id 存在于事实集；bullet 中每个数字 token（`\d+(\.\d+)?`）必须出现在**被引事实**的数值集合中。任一违反 → `validation-failed`，LLM 输出不入 Markdown。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/BuildingDescriptionServiceTests.cs`:

```csharp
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
        var floor = new FloorFact("floor:3", 3, "3", FloorKind.Upper, new[] { sheet }, Array.Empty<RoomFact>(),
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
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~BuildingDescriptionServiceTests"`
Expected: 编译失败（`BuildingDescriptionService`/`DescriptionResult` 不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Data/BuildingDescriptionService.cs`:

```csharp
using System.Text;
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data;

public sealed record DescriptionResult(string Markdown, DescriptionMode Mode, string? Reason);

/// <summary>
/// 逐层描述渲染（切片#6 spec §7/§10）。事实模板是唯一真相源；LLM 模式只做散文改写，
/// 校验器不过即退回模板（失败输出不入交付物）。降级三态留痕：validation-failed / llm-error / no-provider（后者由 CLI 判定）。
/// </summary>
public static class BuildingDescriptionService
{
    private static readonly Regex CitationRx = new(@"\[fact:(?<id>[^\]]+)\]\s*$", RegexOptions.Compiled);
    private static readonly Regex NumberRx = new(@"\d+(?:\.\d+)?", RegexOptions.Compiled);

    public static string RenderFacts(BuildingFacts facts, string drawingName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {drawingName} 逐层描述");
        sb.AppendLine();
        sb.AppendLine("> 模式: 纯事实（每条陈述可回指 `[fact:…]`）");
        if (facts.RoomsStale) sb.AppendLine("> **房间事实已过期**（RoomSourceHash 与当前图纸不符），请重扫后再描述");
        sb.AppendLine();

        sb.AppendLine("## 楼层");
        if (facts.Floors.Count == 0) sb.AppendLine("- （无可归属楼层）");
        foreach (var f in facts.Floors)
        {
            sb.AppendLine($"### {(f.Number is null ? f.Label : $"{f.Label} 层")} [fact:{f.FactId}]");
            foreach (var s in f.OwnSheets)
                sb.AppendLine($"- 独立平面：{s.Name}（图号 {s.Number ?? "-"}）[fact:{s.FactId}]");
            foreach (var s in f.SharedSheets)
                sb.AppendLine($"- 共享平面：{s.Name}（覆盖 {string.Join("/", s.PendingFloors)} 层）[fact:{s.FactId}]");
            foreach (var r in f.Rooms)
                sb.AppendLine($"- 房间：{r.Name} {r.AreaM2:F2} m²（{r.State}"
                    + (r.SharedAcross.Count > 0 ? $"，共享自 {string.Join("/", r.SharedAcross)} 层图纸" : "")
                    + $"）[fact:{r.FactId}]");
            sb.AppendLine();
        }

        sb.AppendLine("## 待确认归属");
        if (facts.UnassignedSheets.Count == 0) sb.AppendLine("- （无）");
        foreach (var s in facts.UnassignedSheets)
            sb.AppendLine($"- 幅面 {s.Name}（候选楼层 {(s.PendingFloors.Count > 0 ? string.Join("/", s.PendingFloors) : "无")}）"
                + $"，需 `semantic confirm-storey --sheet {s.SheetId} --floors <…>` [fact:{s.FactId}]");

        sb.AppendLine();
        sb.AppendLine("## 未归属房间");
        if (facts.UnassignedRooms.Count == 0) sb.AppendLine("- （无）");
        foreach (var r in facts.UnassignedRooms)
            sb.AppendLine($"- {r.Name} {r.AreaM2:F2} m²（{r.State}）[fact:{r.FactId}]");

        sb.AppendLine();
        sb.AppendLine("## 核对");
        var rc = facts.Reconciliation;
        sb.AppendLine($"- 权威层数：{(rc.AuthoritativeAbove is null && rc.AuthoritativeBelow is null ? "未提供" : $"地上 {rc.AuthoritativeAbove?.ToString() ?? "未提供"} / 地下 {rc.AuthoritativeBelow?.ToString() ?? "未提供"}")} [fact:building:floors]");
        sb.AppendLine($"- 独立平面覆盖：{(rc.IndependentFloors.Count == 0 ? "无" : string.Join(",", rc.IndependentFloors))} [fact:building:floors]");
        sb.AppendLine($"- 共享平面覆盖：{(rc.SharedFloors.Count == 0 ? "无" : string.Join(",", rc.SharedFloors))} [fact:building:floors]");
        sb.AppendLine($"- 缺失：{(rc.Missing.Count == 0 ? "无" : string.Join(",", rc.Missing))} [fact:building:floors]");
        sb.AppendLine($"- 超出：{(rc.Extra.Count == 0 ? "无" : string.Join(",", rc.Extra))} [fact:building:floors]");
        return sb.ToString();
    }

    public static DescriptionResult RenderWithLlm(BuildingFacts facts, ILlmClient client, string drawingName)
    {
        string factsMd = RenderFacts(facts, drawingName);
        string prompt =
            "你是施工图描述助手。下面是结构化事实 Markdown，每条陈述都以 [fact:ID] 结尾。\n" +
            "请只把这些事实改写成中文散文式的逐层描述，要求：\n" +
            "1) 每条陈述必须以 [fact:ID] 结尾，ID 只能来自原文；\n" +
            "2) 不得引入原文没有的数字、名称或楼层；\n" +
            "3) 不要输出标题行与代码块。\n\n" + factsMd;
        string reply;
        try
        {
            var resp = client.ChatAsync(new ChatRequest(new[]
            {
                new ChatMessage("system", "只做事实改写，不得新增事实。"),
                new ChatMessage("user", prompt),
            }, MaxTokens: 2000)).GetAwaiter().GetResult();
            reply = resp.Content ?? "";
        }
        catch (Exception ex) when (ex is LlmException or HttpRequestException or TaskCanceledException)
        {
            return new DescriptionResult(factsMd, DescriptionMode.Facts, "llm-error");
        }

        if (!Validate(reply, facts, out string reason))
            return new DescriptionResult(factsMd, DescriptionMode.Facts, "validation-failed");
        return new DescriptionResult($"# {drawingName} 逐层描述\n\n> 模式: LLM 改写（已通过事实校验器）\n\n{reply.Trim()}\n",
            DescriptionMode.Llm, null);
    }

    internal static bool Validate(string body, BuildingFacts facts, out string reason)
    {
        reason = "";
        var ids = new HashSet<string>(StringComparer.Ordinal) { "building:floors" };
        var numbersById = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var f in facts.Floors)
        {
            ids.Add(f.FactId);
            numbersById[f.FactId] = Numbers(f.Number?.ToString(), f.Label);
            foreach (var s in f.OwnSheets.Concat(f.SharedSheets))
            {
                ids.Add(s.FactId); numbersById[s.FactId] = Numbers(s.Name, s.Number);
            }
            foreach (var r in f.Rooms)
            {
                ids.Add(r.FactId);
                numbersById[r.FactId] = Numbers(r.Name, r.AreaM2.ToString("F2"), r.AreaM2.ToString("0.##"));
            }
        }
        foreach (var s in facts.UnassignedSheets) { ids.Add(s.FactId); numbersById[s.FactId] = Numbers(s.Name, s.Number); }
        foreach (var r in facts.UnassignedRooms)
        {
            ids.Add(r.FactId);
            numbersById[r.FactId] = Numbers(r.Name, r.AreaM2.ToString("F2"), r.AreaM2.ToString("0.##"));
        }

        var bullets = body.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("- ") || l.StartsWith("* ")).ToList();
        if (bullets.Count == 0) { reason = "no-bullets"; return false; }

        foreach (string line in bullets)
        {
            var m = CitationRx.Match(line);
            if (!m.Success) { reason = "missing-citation"; return false; }
            string id = m.Groups["id"].Value;
            if (!ids.Contains(id)) { reason = $"unknown-fact:{id}"; return false; }

            var allowed = numbersById.TryGetValue(id, out var set) ? set : new HashSet<string>();
            if (id == "building:floors")
                allowed = new HashSet<string>(facts.Reconciliation.IndependentFloors
                    .Concat(facts.Reconciliation.SharedFloors).Concat(facts.Reconciliation.Missing)
                    .Concat(facts.Reconciliation.Extra)
                    .Concat(new[] { facts.Reconciliation.AuthoritativeAbove?.ToString() ?? "", facts.Reconciliation.AuthoritativeBelow?.ToString() ?? "" })
                    .Where(s => s.Length > 0).SelectMany(s => NumberRx.Matches(s).Select(x => x.Value)), StringComparer.Ordinal);

            foreach (Match num in NumberRx.Matches(line))
                if (!allowed.Contains(num.Value)) { reason = $"number-not-in-fact:{id}:{num.Value}"; return false; }
        }
        return true;
    }

    private static HashSet<string> Numbers(params string?[] texts)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in texts.Where(t => !string.IsNullOrEmpty(t)))
            foreach (Match m in NumberRx.Matches(t!)) set.Add(m.Value);
        return set;
    }
}
```

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~BuildingDescriptionServiceTests"`
Expected: PASS 8/8。若 `RenderFacts_EveryStatementCarriesFactId` 因标题行 `### … [fact:…]` 不是 bullet 而误判，检查断言只扫 `- ` 开头的行（已按此写）。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/BuildingDescriptionService.cs tests/CadAgent.Data.Tests/BuildingDescriptionServiceTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(data): 逐层描述渲染与 LLM 事实校验降级"
```

### Task 5: scan 接线 + `semantic storeys` / `confirm-storey`

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.Storeys.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（`SemanticScan` 末尾接线；`semantic` 分派加 `storeys` / `confirm-storey`）
- Test: `tests/CadAgent.Cli.Tests/StoreyScanAndConfirmTests.cs`

**Interfaces:**
- Consumes: Task 1 记录与 `SemanticOverlay.Storeys`/`StoreySourceHash`；Task 2 `StoreyParser`；既有 `DrawingSession.Sheets`、`BlockWalker`、`OpenAudit`、`RequireOption`、`GetOption`、`LoadOrReject`、`SemanticOverlayPath`。
- Produces:
  - `internal static string ComputeStoreySourceHash(IReadOnlyList<SheetRecord> sheets)`（SHA-256 over 排序后的 `SheetId|Name|Number|TitleAttributes(k=v)` 串）
  - `internal static StoreyRecord ToRecord(string sheetId, StoreyParseResult r)`
  - `internal static void ApplyStoreys(SemanticOverlay overlay, IReadOnlyList<SheetRecord> sheets, string hash, SqliteAuditStore audit, OperatorIdentity op, string session, string drawingPath, TextWriter stderr)`（保留未变哈希下的人工确认；哈希变化 → 失效并记 `storey-stale`）
  - CLI：`semantic storeys [--json]`、`semantic confirm-storey --drawing <绝对路径> --sheet <id> (--floor <label> | --floors <1-3|1~3|1,2,3>)`
  - 审计：`storey-parsed{count,parsed,pending,stale}`、`storey-confirmed{floors}`、`storey-stale`

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/StoreyScanAndConfirmTests.cs`:

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>切片#6 T5：scan 自动解析楼层（零 COM）、人工确认跨重扫保留、图名变化即失效、
/// storeys 列表与 confirm-storey（单值/区间/列表）语义。</summary>
public class StoreyScanAndConfirmTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "storey-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _dwg;

    public StoreyScanAndConfirmTests()
    {
        Directory.CreateDirectory(_dir);
        _dwg = Path.Combine(_dir, "plan.dxf");
        // 两个幅面：S0=三层平面图，S1=1~3层平面图（区间→待确认）
        File.WriteAllText(_dwg, """
0
SECTION
2
ENTITIES
0
TEXT
8
0
10
0
20
0
40
250
1
三层平面图
0
ENDSEC
0
EOF
""");
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private SemanticOverlay Overlay() =>
        SemanticOverlay.Load(Path.Combine(_dir, ".cadagent", "semantic.json"));

    [Fact]
    public void Scan_ParsesStoreysWithoutComAndAudits()
    {
        var (code, stdout, _) = Run("semantic", "scan", "--drawing", _dwg);
        Assert.Equal(0, code);
        var o = Overlay();
        Assert.NotEmpty(o.Storeys);
        Assert.False(string.IsNullOrEmpty(o.StoreySourceHash));
        Assert.Contains(o.Storeys, s => s.Floors.Count == 1 && !s.RequiresConfirmation);
        var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "storey-parsed");
        // 加性：旧键仍在
        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.TryGetProperty("version", out _));
    }

    [Fact]
    public void ConfirmStorey_SingleFloor_WritesHumanConfirmedAndAudit()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var sheetId = Overlay().Storeys[0].SheetId;

        var (code, _, _) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", sheetId, "--floor", "3");

        Assert.Equal(0, code);
        var st = Overlay().Storeys.First(s => s.SheetId == sheetId);
        Assert.True(st.Confirmed);
        Assert.Equal(Provenance.HumanConfirmed, st.Provenance);
        Assert.Equal(new[] { 3 }, st.Floors);
        var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "storey-confirmed");
    }

    [Fact]
    public void ConfirmStorey_RangeFloors_AcceptsListSyntax()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var sheetId = Overlay().Storeys[0].SheetId;
        var (code, _, _) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", sheetId, "--floors", "1-3");
        Assert.Equal(0, code);
        Assert.Equal(new[] { 1, 2, 3 }, Overlay().Storeys.First(s => s.SheetId == sheetId).Floors);
    }

    [Fact]
    public void Rescan_SameSheets_KeepsHumanConfirmation()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var sheetId = Overlay().Storeys[0].SheetId;
        Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", sheetId, "--floor", "3");

        Run("semantic", "scan", "--drawing", _dwg);   // 同图重扫

        Assert.True(Overlay().Storeys.First(s => s.SheetId == sheetId).Confirmed);
    }

    [Fact]
    public void ConfirmStorey_UnknownSheet_ExitsOne()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var (code, _, err) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S99", "--floor", "1");
        Assert.Equal(1, code);
        Assert.Contains("S99", err);
    }

    [Fact]
    public void Storeys_Json_ListsPendingAndConfirmed()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var (code, stdout, _) = Run("semantic", "storeys", "--json");
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        var arr = doc.RootElement.GetProperty("storeys");
        Assert.True(arr.GetArrayLength() >= 1);
        Assert.True(arr[0].TryGetProperty("requiresConfirmation", out _));
        Assert.True(arr[0].TryGetProperty("confirmed", out _));
        Assert.True(arr[0].TryGetProperty("floors", out _));
    }

    [Fact]
    public void ConfirmStorey_MissingDrawing_ExitsOne()
    {
        var (code, _, err) = Run("semantic", "confirm-storey", "--sheet", "S0", "--floor", "1");
        Assert.Equal(1, code);
        Assert.Contains("--drawing", err);
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~StoreyScanAndConfirmTests"`
Expected: 编译失败（`ApplyStoreys`/`ToRecord`/`storeys` 子命令不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Cli/CommandRouter.Storeys.cs`:

```csharp
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#6：楼层归属编排（spec §8/§9）。解析是确定性规则，零 IO/COM；
/// 人工确认在 StoreySourceHash 未变时跨重扫保留，变化即失效并记 storey-stale。
/// </summary>
public static partial class CommandRouter
{
    internal static string ComputeStoreySourceHash(IReadOnlyList<SheetRecord> sheets)
    {
        var sb = new StringBuilder();
        foreach (var s in sheets.OrderBy(s => s.SheetId, StringComparer.Ordinal))
        {
            sb.Append(s.SheetId).Append('|').Append(s.Name).Append('|').Append(s.Number ?? "").Append('|');
            if (s.TitleAttributes is { Count: > 0 })
                foreach (var kv in s.TitleAttributes.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append(';');
            sb.Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    internal static StoreyRecord ToRecord(string sheetId, StoreyParseResult r) =>
        new(sheetId, r.FloorLabel, r.Floors, r.Kind, r.Evidence, r.Confidence,
            Provenance.GeometryInference, r.RequiresConfirmation, false, null, null);

    internal static void ApplyStoreys(SemanticOverlay overlay, IReadOnlyList<SheetRecord> sheets, string hash,
        SqliteAuditStore audit, OperatorIdentity op, string session, string drawingPath, TextWriter stderr)
    {
        bool hashSame = string.Equals(overlay.StoreySourceHash ?? "", hash, StringComparison.Ordinal);
        int parsed = 0, pending = 0, stale = 0;
        foreach (var sheet in sheets.OrderBy(s => s.SheetId, StringComparer.Ordinal))
        {
            var existing = overlay.Storeys.FirstOrDefault(s => s.SheetId == sheet.SheetId);
            if (existing is { Confirmed: true } && hashSame) { parsed++; continue; }   // 保留人工确认
            if (existing is { Confirmed: true } && !hashSame)
            {
                stale++;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "semantic", "storey-stale", sheet.SheetId,
                    JsonSerializer.Serialize(new { reason = "图名/标题栏属性变化", oldHash = overlay.StoreySourceHash, newHash = hash }),
                    "", "", "", ""));
                stderr.WriteLine($"楼层归属已失效（图名/标题栏变化）：{sheet.SheetId}，请重新 confirm-storey");
            }
            var rec = ToRecord(sheet.SheetId, StoreyParser.Parse(sheet));
            overlay.UpsertStorey(rec);
            if (rec.RequiresConfirmation) pending++; else parsed++;
        }
        overlay.StoreySourceHash = hash;
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "semantic", "storey-parsed", drawingPath,
            JsonSerializer.Serialize(new { count = overlay.Storeys.Count, parsed, pending, stale }),
            "", "", "", ""));
    }

    private static int SemanticStoreys(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string overlayPath = SemanticOverlayPath(agentDir);
        SemanticOverlay? overlay;
        try { overlay = SemanticOverlay.Load(overlayPath); }
        catch (Exception ex)
        {
            using (var audit = OpenAudit(agentDir))
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, Identity(agentDir).Current.Account, "绘制", session,
                    "semantic", "intake-rejected", overlayPath,
                    JsonSerializer.Serialize(new { Error = ex.Message, File = overlayPath }), "", "", "", ""));
            stderr.WriteLine(ex.Message);
            return 1;
        }

        var rows = overlay.Storeys.OrderBy(s => s.SheetId, StringComparer.Ordinal).ToList();
        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                storeys = rows.Select(s => new
                {
                    sheetId = s.SheetId, floorLabel = s.FloorLabel, floors = s.Floors, kind = s.Kind.ToString(),
                    confidence = s.Confidence, evidence = s.Evidence,
                    requiresConfirmation = s.RequiresConfirmation, confirmed = s.Confirmed,
                    confirmedBy = s.ConfirmedBy,
                }),
                storeySourceHash = overlay.StoreySourceHash ?? "",
            }, JsonOpts));
            return 0;
        }
        if (rows.Count == 0) { stdout.WriteLine("无楼层归属（需先 semantic scan）"); return 0; }
        foreach (var s in rows)
            stdout.WriteLine($"{s.SheetId}\tfloors=[{string.Join(",", s.Floors)}]\t{s.Kind}\tconf={s.Confidence:F2}\t"
                + $"{(s.Confirmed ? "已确认" : s.RequiresConfirmation ? "待确认" : "自动")}\t{s.Evidence}");
        return 0;
    }

    private static int SemanticConfirmStorey(string[] args, string drawingPath, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string sheetId = RequireOption(args, "--sheet");
        string? floor = GetOption(args, "--floor");
        string? floorsOpt = GetOption(args, "--floors");
        if (floor is null && floorsOpt is null)
        { stderr.WriteLine("用法: confirm-storey 需 --floor <label> 或 --floors <1-3|1~3|1,2,3>"); return 1; }

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        DrawingSession drawing;
        try { drawing = DrawingSession.Load(drawingPath); }
        catch (Exception ex) { stderr.WriteLine($"图纸加载失败: {ex.Message}"); return 1; }
        string hash = ComputeStoreySourceHash(drawing.Sheets);

        if (!string.Equals(overlay.StoreySourceHash ?? "", hash, StringComparison.Ordinal))
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "semantic", "storey-stale", sheetId,
                JsonSerializer.Serialize(new { reason = "StoreySourceHash 不匹配", overlayHash = overlay.StoreySourceHash, currentHash = hash }),
                "", "", "", ""));
            stderr.WriteLine("楼层归属已过期（图名/标题栏已变化），请先 semantic scan 后重新确认");
            return 1;
        }

        int idx = overlay.Storeys.FindIndex(s => string.Equals(s.SheetId, sheetId, StringComparison.Ordinal));
        if (idx < 0) { stderr.WriteLine($"幅面不存在: {sheetId}"); return 1; }

        IReadOnlyList<int> floors = floor is not null
            ? new[] { int.Parse(floor) }
            : StoreyParser.ParseFloorList(floorsOpt!);
        if (floors.Count == 0) { stderr.WriteLine($"无法解析楼层列表: {floorsOpt}"); return 1; }

        var cur = overlay.Storeys[idx];
        var updated = cur with
        {
            Floors = floors, FloorLabel = floors.Count == 1 ? floors[0].ToString() : null,
            Kind = floors.Count == 1 ? (floors[0] < 0 ? FloorKind.Basement : floors[0] == 1 ? FloorKind.Ground : FloorKind.Upper) : cur.Kind,
            RequiresConfirmation = false, Confirmed = true, ConfirmedBy = op.Account,
            ConfirmedTs = DateTimeOffset.UtcNow, Provenance = Provenance.HumanConfirmed,
        };
        overlay.Storeys[idx] = updated;
        overlay.Save(overlayPath);                                   // 先落盘后审计（#2 R22 口径）
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "semantic", "storey-confirmed", sheetId,
            JsonSerializer.Serialize(new { floors, sheetId }), "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new { sheetId, floors, confirmed = true }, JsonOpts));
        return 0;
    }
}
```

`src/CadAgent.Cli/CommandRouter.cs`：
1. `SemanticScan` 内——在自动深读产物块之后、stdout 组装之前插入：
   ```csharp
   // 切片#6：楼层归属（确定性解析，零 COM）；人工确认在 StoreySourceHash 未变时保留
   ApplyStoreys(result.Overlay, drawing.Sheets, ComputeStoreySourceHash(drawing.Sheets),
       audit, op, session, drawingPath, stderr);
   result.Overlay.Save(overlayPath);
   ```
2. `semantic` 分派 switch（`CommandRouter.cs:604-613` 附近）追加：
   ```csharp
   "storeys" => SemanticStoreys(args, agentDir, session, stdout, stderr),
   "confirm-storey" => SemanticConfirmStorey(args, RequireOption(args, "--drawing"), agentDir, session, stdout, stderr),
   ```
   `confirm-storey` 缺 `--drawing` 时 `RequireOption` 抛出的用法错误走仓库既有 catch → exit 1 且 stderr 含 `--drawing`（测试 `ConfirmStorey_MissingDrawing_ExitsOne` 依赖此文案，请确认 `RequireOption` 的消息包含选项名；若不含则显式前置检查并输出 `用法: confirm-storey 需 --drawing <绝对路径>`）。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~StoreyScanAndConfirmTests"`
Expected: PASS 7/7。
Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj`
Expected: 全绿（既有 scan/stdout 断言 0 失败）。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Storeys.cs src/CadAgent.Cli/CommandRouter.cs tests/CadAgent.Cli.Tests/StoreyScanAndConfirmTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(cli): scan 自动楼层解析与 storeys/confirm-storey"
```

### Task 6: `building confirm-floors` / `building describe`

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.Building.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（顶层分派加 `building`）
- Test: `tests/CadAgent.Cli.Tests/BuildingDescribeCliTests.cs`

**Interfaces:**
- Consumes: Task 1–5 全部产出；既有 LLM 基建（`LlmConfigStore.Load`、`DpapiKeyProtector.ResolveKey`、`LlmClientFactory` seam、`OpenAiClient`、`IsLocalhostEndpoint`、profile `DataPolicy`）。
- Produces:
  - `building.json`（agentDir 内）：`BuildingRecord` 序列化；损坏 → 审计 + 视为未录入（不猜）
  - `building confirm-floors --floors <N> [--below <M>]` → 写 HumanConfirmed 1.0 + 审计 `building-floors-confirmed`
  - `building describe --drawing <绝对路径> [--out <md>] [--no-llm] [--confirm-egress]` → 事实组装 → 对账 → 渲染 → Markdown；审计 `building-described{mode,reason,floors,rooms,facts}`；异常 → `building-facts-failed`；无事实 → exit 2
  - 降级 reason 集合：`no-provider` / `egress-not-confirmed` / `llm-error` / `validation-failed`

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/BuildingDescribeCliTests.cs`:

```csharp
using CadAgent.Core;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>切片#6 T6：building describe 三态降级与退出码；confirm-floors 人工权威层数。</summary>
public class BuildingDescribeCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "building-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _dwg;
    private readonly Func<ProviderProfile, string, ILlmClient>? _origFactory = CommandRouter.LlmClientFactory;

    public BuildingDescribeCliTests()
    {
        Directory.CreateDirectory(_dir);
        _dwg = Path.Combine(_dir, "plan.dxf");
        File.WriteAllText(_dwg, "0\nSECTION\n2\nENTITIES\n0\nTEXT\n8\n0\n10\n0\n20\n0\n40\n250\n1\n三层平面图\n0\nENDSEC\n0\nEOF\n");
    }

    public void Dispose()
    {
        CommandRouter.LlmClientFactory = _origFactory;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    [Fact]
    public void Describe_NoLlmFlag_FactsModeAndWritesMarkdown()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        string outMd = Path.Combine(_dir, "desc.md");
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--no-llm");

        Assert.Equal(0, code);
        Assert.True(File.Exists(outMd));
        string md = File.ReadAllText(outMd);
        Assert.Contains("纯事实", md);
        Assert.Contains("floor:3", md);
        Assert.Contains("building:floors", md);
        Assert.Contains("mode=facts", stdout);
    }

    [Fact]
    public void Describe_NoProviderConfigured_DegradesWithNoProvider()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg);
        Assert.Equal(0, code);
        Assert.Contains("no-provider", stdout);
    }

    [Fact]
    public void Describe_CloudProfileWithoutEgressConfirm_DegradesWithEgressReason()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        // 写入一个 CloudAllowed 的活动 profile（无 key 也能判定出境闸）
        WriteProfile(name: "cloud", endpoint: "https://api.example.com/v1", policy: DataPolicy.CloudAllowed);
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg);
        Assert.Equal(0, code);
        Assert.Contains("egress-not-confirmed", stdout);
    }

    [Fact]
    public void Describe_NoFacts_ExitsTwoWithGuidance()
    {
        var (code, _, err) = Run("building", "describe", "--drawing", _dwg, "--no-llm");
        Assert.Equal(2, code);
        Assert.Contains("semantic scan", err);
    }

    [Fact]
    public void Describe_CorruptOverlay_ExitsOneWithIntakeRejected()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "semantic.json"), "{ broken");
        var (code, _, _) = Run("building", "describe", "--drawing", _dwg, "--no-llm");
        Assert.Equal(1, code);
        var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "intake-rejected");
    }

    [Fact]
    public void ConfirmFloors_WritesBuildingJsonAndAudit()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var (code, _, _) = Run("building", "confirm-floors", "--floors", "3", "--below", "1");
        Assert.Equal(0, code);

        string path = Path.Combine(_dir, ".cadagent", "building.json");
        Assert.True(File.Exists(path));
        Assert.Contains("\"Above\":3", File.ReadAllText(path));
        var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "building-floors-confirmed");
    }

    [Fact]
    public void Describe_WithAuthoritativeFloors_DisclosesMissing()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        Run("building", "confirm-floors", "--floors", "3");           // 权威地上 3 层，实图只有 3 层
        string outMd = Path.Combine(_dir, "recon.md");
        var (code, _, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--no-llm");
        Assert.Equal(0, code);
        string md = File.ReadAllText(outMd);
        Assert.Contains("权威层数", md);
        Assert.Contains("缺失", md);
        Assert.Contains("1,2", md);                                   // 1、2 层平面缺失
    }

    private void WriteProfile(string name, string endpoint, DataPolicy policy)
    {
        // 沿用 LlmConfigStore 的落盘格式（CommandRouter.Llm.cs:20-30 同源）；测试只要求活动 profile 可解析
        string configPath = Path.Combine(_dir, ".cadagent", "llm.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        File.WriteAllText(configPath,
            "{\"active\":\"" + name + "\",\"profiles\":[{\"Name\":\"" + name + "\",\"Endpoint\":\"" + endpoint +
            "\",\"Model\":\"m\",\"VisionCapable\":false,\"DataPolicy\":\"" + policy +
            "\",\"Limits\":{\"TimeoutSeconds\":60}}]}");
    }
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~BuildingDescribeCliTests"`
Expected: 编译失败（`building` 命令不存在）。

- [ ] **Step 3: 实现**

`src/CadAgent.Cli/CommandRouter.Building.cs`（要点，逐字实现签名与降级 reason）:

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>切片#6：building confirm-floors / describe（spec §8/§9/§10）。描述层只读，不参与闸口。</summary>
public static partial class CommandRouter
{
    private static string BuildingRecordPath(string agentDir) => Path.Combine(agentDir, "building.json");

    private static BuildingRecord? LoadBuildingRecord(string agentDir, SqliteAuditStore audit,
        OperatorIdentity op, string session, TextWriter stderr)
    {
        string p = BuildingRecordPath(agentDir);
        if (!File.Exists(p)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<BuildingRecord>(File.ReadAllText(p));
            return r;
        }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "building", "building-facts-failed", p,
                JsonSerializer.Serialize(new { reason = "building.json 损坏", error = ex.Message }), "", "", "", ""));
            stderr.WriteLine($"building.json 损坏，按未录入处理: {ex.Message}");
            return null;                                   // 视为未录入，绝不猜层数
        }
    }

    private static int BuildingConfirmFloors(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string floors = RequireOption(args, "--floors");
        if (!int.TryParse(floors, out int above) || above <= 0)
        { stderr.WriteLine($"用法: --floors 须为正整数（收到 {floors}）"); return 1; }
        int? below = null;
        string? belowRaw = GetOption(args, "--below");
        if (belowRaw is not null && (!int.TryParse(belowRaw, out int b) || b < 0))
        { stderr.WriteLine($"用法: --below 须为非负整数（收到 {belowRaw}）"); return 1; }
        else if (belowRaw is not null) below = int.Parse(belowRaw);

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        var rec = new BuildingRecord(above, below, op.Account, DateTimeOffset.UtcNow);
        string p = BuildingRecordPath(agentDir);
        Directory.CreateDirectory(agentDir);
        string tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(rec, JsonOpts));
        File.Move(tmp, p, overwrite: true);
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "building", "building-floors-confirmed", p,
            JsonSerializer.Serialize(new { above, below }), "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new { above, below, confirmedBy = op.Account }, JsonOpts));
        return 0;
    }

    private static int BuildingDescribe(string[] args, string drawingPath, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        BuildingFacts facts;
        try
        {
            var drawing = DrawingSession.Load(drawingPath);
            var walked = BlockWalker.Walk(drawing.Doc, drawing.Sheets).ToList();
            var building = LoadBuildingRecord(agentDir, audit, op, session, stderr);
            facts = BuildingFactsAssembler.Assemble(overlay, drawing.Sheets, building, drawing.ComputeHash())
                with { DesignNoteEvidence = DesignNoteFloorScanner.Scan(walked) };
        }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "building", "building-facts-failed", drawingPath,
                JsonSerializer.Serialize(new { error = ex.Message }), "", "", "", ""));
            stderr.WriteLine($"事实组装失败: {ex.Message}");
            return 1;
        }

        if (facts.Floors.Count == 0 && facts.UnassignedSheets.Count == 0 && facts.UnassignedRooms.Count == 0)
        { stderr.WriteLine("无事实可描述：请先 semantic scan（含自动深读）后重试"); return 2; }

        string drawingName = Path.GetFileName(drawingPath);
        DescriptionResult result;
        if (args.Contains("--no-llm"))
            result = new DescriptionResult(BuildingDescriptionService.RenderFacts(facts, drawingName), DescriptionMode.Facts, "no-llm");
        else
            result = TryRenderWithLlm(args, facts, drawingName, agentDir, audit, op, session, stderr);

        string outPath = GetOption(args, "--out")
            ?? Path.Combine("outputs", "building-describe", $"{Path.GetFileNameWithoutExtension(drawingPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.md");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllText(outPath, result.Markdown);

        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "building", "building-described", drawingPath,
            JsonSerializer.Serialize(new
            {
                mode = result.Mode == DescriptionMode.Llm ? "llm" : "facts",
                reason = result.Reason, floors = facts.Floors.Count,
                rooms = facts.Floors.Sum(f => f.Rooms.Count) + facts.UnassignedRooms.Count,
                facts = facts.Floors.Sum(f => f.Rooms.Count) + facts.UnassignedRooms.Count + facts.UnassignedSheets.Count + 1,
                outPath,
            }), "", "", "", ""));

        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            mode = result.Mode == DescriptionMode.Llm ? "llm" : "facts", reason = result.Reason,
            floors = facts.Floors.Count, outPath,
        }, JsonOpts));
        return 0;
    }

    private static DescriptionResult TryRenderWithLlm(string[] args, BuildingFacts facts, string drawingName,
        string agentDir, SqliteAuditStore audit, OperatorIdentity op, string session, TextWriter stderr)
    {
        string factsMd = BuildingDescriptionService.RenderFacts(facts, drawingName);
        // profile/key 解析：照抄 CommandRouter.Llm.cs:20-30 的 configPath/keysDir 推导
        string configPath = Path.Combine(agentDir, "llm.json");
        string keysDir = Path.Combine(agentDir, "keys");
        var store = LlmConfigStore.Load(configPath);
        string? name = GetOption(args, "--profile") ?? store.ActiveProfileName;
        if (name is null) return new DescriptionResult(factsMd, DescriptionMode.Facts, "no-provider");
        var profile = store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return new DescriptionResult(factsMd, DescriptionMode.Facts, "no-provider");

        // 出境闸：LocalOnly 只许 localhost；CloudAllowed 须显式 --confirm-egress
        bool egressOk = profile.DataPolicy == DataPolicy.LocalOnly
            ? IsLocalhostEndpoint(profile.Endpoint)
            : args.Contains("--confirm-egress");
        if (!egressOk)
        {
            stderr.WriteLine($"LLM 出境未确认（profile={profile.Name}, policy={profile.DataPolicy}）：降级纯事实模式");
            return new DescriptionResult(factsMd, DescriptionMode.Facts, "egress-not-confirmed");
        }

        var protector = new DpapiKeyProtector(keysDir);
        string? key = DpapiKeyProtector.ResolveKey(protector, profile.Name);
        if (string.IsNullOrEmpty(key)) return new DescriptionResult(factsMd, DescriptionMode.Facts, "no-provider");

        ILlmClient client = LlmClientFactory?.Invoke(profile, key) ?? new OpenAiClient(profile, key);
        return BuildingDescriptionService.RenderWithLlm(facts, client, drawingName);
    }
}
```

`src/CadAgent.Cli/CommandRouter.cs` 顶层分派（`case "semantic":` 附近）追加：

```csharp
                case "building": return positional.Length > 1 && positional[1] == "confirm-floors"
                    ? BuildingConfirmFloors(args, agentDir, session, stdout, stderr)
                    : positional.Length > 1 && positional[1] == "describe"
                        ? BuildingDescribe(args, RequireOption(args, "--drawing"), agentDir, session, stdout, stderr)
                        : UnknownBuildingSubcommand(positional.Length > 1 ? positional[1] : "", stderr);
```

并新增 `UnknownBuildingSubcommand`（stderr 提示 `building 未知子命令: X（confirm-floors|describe）`，返回 1）。

- [ ] **Step 4: 运行确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~BuildingDescribeCliTests"`
Expected: PASS 7/7。若 `Describe_CloudProfileWithoutEgressConfirm_DegradesWithEgressReason` 因 `LlmConfigStore.Load` 对测试手写 JSON 的字段名敏感而失败，按真实 store 的 DTO 字段名（照 `src/CadAgent.Core/Llm` 的配置 DTO）改写测试夹具，**不要**改生产代码迁就测试。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Building.cs src/CadAgent.Cli/CommandRouter.cs tests/CadAgent.Cli.Tests/BuildingDescribeCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(cli): building confirm-floors 与 describe（降级三态+出境闸）"
```

---

### Task 7: `ProjectAggregate` schema 预留 + 验收协议 + 门禁

**Files:**
- Create: `src/CadAgent.Core/ProjectAggregateStore.cs`
- Test: `tests/CadAgent.Core.Tests/ProjectAggregateStoreTests.cs`
- Create: `docs/verification/storey-description-protocol.md`
- Modify: `docs/superpowers/specs/2026-12-13-building-storey-description-design.md`（§14 执行记录）

**Interfaces:**
- Consumes: Task 1 `ProjectAggregate`/`ProjectAggregateEntry`。
- Produces: `static class ProjectAggregateStore { static ProjectAggregate Load(string path); static void Save(string path, ProjectAggregate agg); }`（原子 tmp+Move，镜像 `SemanticOverlay.Save`；**无跑批命令**）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/ProjectAggregateStoreTests.cs`:

```csharp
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
}
```

- [ ] **Step 2: 运行确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ProjectAggregateStoreTests"`
Expected: 编译失败。

- [ ] **Step 3: 实现**

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CadAgent.Core;

/// <summary>跨 DWG 聚合 schema 预留（切片#6 D6-1）：仅记录 + 读写器，**无跑批命令**。</summary>
public static class ProjectAggregateStore
{
    private static readonly JsonSerializerOptions Opts = new()
    { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static ProjectAggregate Load(string path) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<ProjectAggregate>(File.ReadAllText(path), Opts)
              ?? new ProjectAggregate(Array.Empty<ProjectAggregateEntry>(), DateTimeOffset.UtcNow)
            : new ProjectAggregate(Array.Empty<ProjectAggregateEntry>(), DateTimeOffset.UtcNow);

    public static void Save(string path, ProjectAggregate agg)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(agg, Opts));
        File.Move(tmp, path, overwrite: true);
    }
}
```

- [ ] **Step 4: 写验收协议文档**

`docs/verification/storey-description-protocol.md` 必须包含：
1. 前置条件（无需 AutoCAD/COM；`semantic scan` 已跑且 overlay 存在；`--drawing` 用绝对路径）。
2. 命令清单：`semantic scan`、`semantic storeys [--json]`、`semantic confirm-storey --drawing <abs> --sheet <id> (--floor|--floors)`、`building confirm-floors --floors N [--below M]`、`building describe --drawing <abs> [--out] [--no-llm] [--confirm-egress] [--profile]`。
3. 逐图记录模板（drawings/Storeys/Floors/Rooms/Reconciliation/mode/reason）。
4. 跨机比较字段：git commit、图纸 SHA、overlay `RoomSourceHash`/`StoreySourceHash`、`FactId` 集合、候选 `PolygonHash` 集合。
5. 诚实边界：无图例/图形语义识别；无构件计数；跨 DWG 聚合仅 schema；LLM 降级三态；skip≠pass。
6. 真 LLM 留证方式（手动跑一次，`outputs/building-describe/`）。

- [ ] **Step 5: 全量门禁两轮**

Run: `dotnet test CadAgent.sln --nologo -v q`（超时 ≥30 min，连续两轮）
Expected: 两轮均 0 失败；跳过的真机/语料用例逐条有原因；真 LLM 不进门禁。

- [ ] **Step 6: 追加 spec §14 执行记录并提交**

在 spec §14 追加：实际命令、提交号、两轮门禁计数、标本逐图结果、未覆盖项与失败项（不删改设计决策）。

```bash
git add src/CadAgent.Core/ProjectAggregateStore.cs tests/CadAgent.Core.Tests/ProjectAggregateStoreTests.cs docs/verification/storey-description-protocol.md docs/superpowers/specs/2026-12-13-building-storey-description-design.md
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "test(storey): 聚合 schema 预留、验收协议与门禁记录"
```

---

## Self-Review

**Spec 覆盖对照**

| spec 章节 | 任务 |
|---|---|
| §5 架构与项目边界 | T1（Core 记录+加性表）、T2–T4（Data）、T5–T6（Cli）、View 不动 |
| §6 数据模型（`StoreyRecord` 集合/`BuildingFacts`/`ProjectAggregate`） | T1；`ProjectAggregateStore` T7 |
| §7 `StoreyParser`（单一 0.95 / 区间 0.5 待确认 / 类型桶 / 冲突不猜） | T2 |
| §7 `DesignNoteFloorScanner`（0.5 只披露） | T3 |
| §7 `BuildingFactsAssembler`（归集/共享复制/未归属/对账/FactId） | T3 |
| §7 `BuildingDescriptionService`（模板 + LLM 校验降级） | T4 |
| §8 数据流（scan 接线 + describe 链） | T5、T6 |
| §9 CLI 契约（五条命令 + 退出码 + 审计 kind） | T5、T6 |
| §10 错误处理（解析/组装/LLM 三态/对账/存储） | T2、T4、T5、T6 |
| §11 测试与验收（分层/必钉/标本/门禁/反过拟合） | 各任务测试步骤 + T7 |
| §12 与 #1/#7 边界 | 全程不改 #2 冻结契约；无 SAG 依赖 |
| §13 风险与对策 | T2（正则矩阵）、T3（共享披露）、T4（校验器）、T5（哈希失效） |

**类型一致性核对**：`StoreyRecord`/`FloorEvidence`/`BuildingRecord`/`BuildingFacts`/`FloorFact`/`SheetFact`/`RoomFact`/`Reconciliation`/`DescriptionMode`/`ProjectAggregate`/`ProjectAggregateEntry` 定义在 T1，消费在 T2–T7 逐字一致；`StoreyParseResult` 定义在 T2、消费在 T5；`DescriptionResult` 定义在 T4、消费在 T6；`ApplyStoreys`/`ComputeStoreySourceHash`/`ToRecord` 定义在 T5、消费在 T5（scan 接线）。

**占位符扫描**：无 TBD/TODO；`FloorEvidence` 在 T3 以空列表占位并注明由 T6 用 `with` 覆盖（显式设计而非遗漏）；CLI LLM profile 解析指向 `CommandRouter.Llm.cs:20-30` 与 `LlmConfigStore` 实际 DTO，并明确「不要改生产代码迁就测试」。

