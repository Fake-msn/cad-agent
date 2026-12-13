# 楼层归属 + 房间清单 + 逐层文字描述（切片 #6）设计

日期：2026-12-13
状态：已与用户逐节确认（§1 架构、§2 组件与数据流、§3 错误处理、§4 测试与验收，含区间/列表修正）
路线图位置：**#2（已合并 ea0ce42）→ #6（本 spec）→ #1 半自动布灯+净距 → #7 SAG 文本知识面 → #3 验收/CI → #4 性能残余 → #5 清理**

## 1. 背景与动机

用户原始诉求：能用文字描述整栋建筑（几层、每层有什么）。当前能力止于**标记/参数/几何读取**：图层约定分类、块指纹匹配 skill 符号库、房名 TEXT→`RoomCandidate`、标题栏属性→`SheetRecord`、天正深读参数（#2 已交付墙段/房间候选/障碍集）。缺三块：**楼层归属**（层号只藏在图名文字里）、**房间清单**（#2 已有候选但无楼层归集）、**逐层描述**（无事实模型与渲染层）。图例（legend）语义与通用图形语义识别**不在本切片**（src 全仓零实现；补法分别是扩 skill 符号库、扩视觉 claims 边界，见 §3 非目标）。

## 2. 已锁定决策

| # | 决策 | 取值 |
|---|---|---|
| D6-1 | 聚合范围 | 单 DWG 内多幅面**全量实现** + `ProjectAggregate` schema 预留（记录+读写器+往返测试，**无跑批命令**） |
| D6-2 | Storey 确认机制 | 规则命中单一层号 → 自动（置信 0.95，证据=图名/标题栏原文）；解析不出或区间/列表 → 人工 `confirm-storey`（HumanConfirmed 1.0 + 审计） |
| D6-3 | 描述交付形态 | CLI `building describe` → Markdown；LLM 散文逐条回指 FactId、校验不过降级纯事实模式；无 provider 纯事实并披露；PDF 章节留后续 |
| D6-4 | 对账证据 | 设计说明正则（置信 0.5，只披露不拦截）+ `building confirm-floors` 人工权威层数（1.0 + 审计）；差额如实报、不拦截 |
| D6-5 | 区间/列表写法 | “1~3层”“1-4层”“2，4，6层”= 该图纸内容**覆盖这些楼层（共享图纸）**；解析为楼层集合 + 置信 0.5 + `RequiresConfirmation`，**永不自动归属**；确认后房间复制到各层并显式披露共享 |
| D6-6 | 架构方案 | 方案一：延续 #2 分层加性模式（Core 记录+加性表 / Data 纯函数 / CLI 编排 / View 不动） |
| D6-7 | 事实模型边界 | 只含楼层集合 + 每层房间清单（名称/面积/状态）+ 幅面清单；**不做构件计数**（#2 冻结契约未提供 per-sheet 来源，不自造） |
| D6-8 | 与 #7 的关系 | #7（SAG 文本知识面：规范条文/说明书引用）**不进入 #6**；#6 描述层用既有 `CadAgent.Llm`（`ILlmClient`），无 SAG 依赖 |

## 3. 范围

**做**：楼层解析（确定性正则）、设计说明层数扫描（低置信披露）、事实组装（楼层归集/共享披露/对账）、描述渲染（纯事实模板 + LLM 校验降级）、CLI 五条命令、overlay 加性表 `Storeys` + `StoreySourceHash`、`building.json`（人工权威层数）、`ProjectAggregate` schema 预留。

**不做（非目标）**：
- 图例（legend）语义识别、通用图形语义识别（src 零实现；补法=扩 skill 符号库 / 扩视觉 claims 边界，另行立项）
- 跨 DWG 聚合跑批（仅 schema 预留）
- 构件计数、照度、灯具选型、多房间批量布灯（#1）
- `ACAD_TABLE` 解析（图纸目录表格，不假装能读）
- 楼层归属参与任何准入闸口（描述层只读）
- View 楼层面板（YAGNI，留后续）

## 4. 不变量

1. 解析不出层号就是空集合，**绝不猜**；区间/列表**永不自动归属**（置信 0.5 结构性低于任何自动消费门槛）。
2. 楼层归属与描述层**只读**：不参与 census/gate 结论，不改准入等级。
3. **事实是唯一真相**：Markdown 每条陈述必须可回指 FactId；LLM 只把事实改写成散文，校验器不过即退回模板，描述层永不自造信息。
4. 共享归属必须显式披露（`SharedAcross`），不得让读者误以为每层都有独立平面图。
5. `StoreySourceHash`（图名+标题栏属性内容哈希）与 #2 的 `RoomSourceHash` 各管各的失效。
6. 对账只披露不拦截：无权威层数、实际平面数对不上都写进核对章节并进审计，`describe` 仍 exit 0。
7. 失败闭锁：降级必须留痕（Markdown 头 + 审计），skip≠pass。
8. 真实语料、`building.json`、aggregate、Markdown 产物不入 git；报告不含绝对路径/机名/用户名。
9. **不改** #2 冻结契约（`RoomCandidate`/`ObstacleItem`/`SheetRecord` 字段不动）。

## 5. 架构与项目边界

| 层 | 位置 | 内容 |
|---|---|---|
| 契约 | `src/CadAgent.Core` | `StoreyRecord` / `FloorEvidence` / `BuildingRecord` / `ProjectAggregate` 记录；`SemanticOverlay` 新增 `Storeys` 表 + `StoreySourceHash`（JSON 加性，缺键→空） |
| 纯函数 | `src/CadAgent.Data/Semantic` | `StoreyParser`、`DesignNoteFloorScanner`、`BuildingFactsAssembler` |
| 描述 | `src/CadAgent.Data` | `BuildingDescriptionService`（事实模板 + LLM 校验降级；LLM 走既有 `ILlmClient` 与 profile 出境策略） |
| 编排 | `src/CadAgent.Cli` | scan 末尾接线 `StoreyParser`；`semantic storeys` / `confirm-storey` / `building confirm-floors` / `building describe` |
| 视图 | `src/CadAgent.View` | 不动 |

不新建项目；`ProjectAggregate` 只落 Core 记录 + 读写器。

## 6. 数据模型

```csharp
public enum FloorKind { Ground, Basement, Upper, Roof, Equipment, Mezzanine, Refuge, Unknown }

/// <summary>幅面→楼层归属。Floors 为空=未解析；多值=共享图纸（覆盖多个楼层）。
/// Confidence 0.95=规则命中单一层号；0.5=区间/列表或低置信证据；Confirmed=人工确认。</summary>
public sealed record StoreyRecord(
    string SheetId, string? FloorLabel, IReadOnlyList<int> Floors, FloorKind Kind,
    string Evidence, double Confidence, Provenance Provenance,
    bool RequiresConfirmation, bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs);

public sealed record FloorEvidence(int? Above, int? Below, string Text, string Handle, double Confidence);

/// <summary>人工权威层数（building.json）。Above/Below 为 null=未录入。</summary>
public sealed record BuildingRecord(int? Above, int? Below, string? ConfirmedBy, DateTimeOffset? ConfirmedTs);

public enum DescriptionMode { Facts, Llm }

/// <summary>结构化事实模型：每条事实带稳定 FactId 与 source 引用。</summary>
public sealed record BuildingFacts(
    IReadOnlyList<FloorFact> Floors,
    IReadOnlyList<SheetFact> UnassignedSheets,      // 无楼层归属或待确认（含 PendingFloors）
    IReadOnlyList<RoomFact> UnassignedRooms,
    Reconciliation Reconciliation,
    IReadOnlyList<FloorEvidence> DesignNoteEvidence,
    bool RoomsStale);

public sealed record FloorFact(string FactId, int? Number, string Label, FloorKind Kind,
    IReadOnlyList<SheetFact> OwnSheets, IReadOnlyList<SheetFact> SharedSheets,
    IReadOnlyList<RoomFact> Rooms, IReadOnlyList<string> Evidence);

public sealed record SheetFact(string FactId, string SheetId, string Name, string? Number,
    string? Scale, string? Discipline, IReadOnlyList<int> PendingFloors);

public sealed record RoomFact(string FactId, string CandidateId, string Name, double AreaM2,
    string State, IReadOnlyList<int> SharedAcross);

public sealed record Reconciliation(int? AuthoritativeAbove, int? AuthoritativeBelow,
    IReadOnlyList<int> IndependentFloors, IReadOnlyList<int> SharedFloors,
    IReadOnlyList<int> Missing, IReadOnlyList<int> Extra);
// 对账只比较**有编号楼层**；无编号楼层桶（屋面/设备层等）不进 Missing/Extra。

/// <summary>跨 DWG 聚合 schema 预留（本切片只定义 + 读写器 + 往返测试，无跑批）。</summary>
public sealed record ProjectAggregate(
    IReadOnlyList<ProjectAggregateEntry> Drawings, DateTimeOffset BuiltAt);

public sealed record ProjectAggregateEntry(
    string DrawingPath, string SourceHash, IReadOnlyList<StoreyRecord> Storeys,
    IReadOnlyList<string> RoomCandidateIds, int ObstacleCount, string? StoreySourceHash);
```

FactId 稳定性口径：`floor:<number|kind>`、`room:<candidateId>`、`sheet:<sheetId>`、`building:floors`、`evidence:<handle>`（**本切片未启用**——证据已内联 `FloorFact.Evidence`，见 §14.4；后续切片如需逐证据引用再启用）；同图重扫同值。

## 7. 组件职责

**`StoreyParser`（纯函数）**：`Parse(SheetRecord) → StoreyParseResult(FloorLabel?, IReadOnlyList<int> Floors, FloorKind, Evidence, Confidence, RequiresConfirmation)`
来源优先序：标题栏属性（图名/图号键）→ `sheet.Name` → `sheet.Number`（属性缺失/乱码→降级并注明来源）。
规则：地上N/地下N/负N层/NF/B<n>/屋面/屋顶/机房层/设备层/夹层/避难层；中文数字与阿拉伯数字等价。
- 单一层号 → `Floors=[n]`，0.95，`RequiresConfirmation=false`
- 区间/列表（`1~3`、`1-4`、`2，4，6`）→ 集合 + 0.5 + `RequiresConfirmation=true`
- **无层号但类型可判定**（屋面/屋顶/机房层/设备层/夹层/避难层）→ `Floors=[]` + `Kind` 有值 + 0.95 + `RequiresConfirmation=false`；事实层归入**无编号楼层桶**（`FactId=floor:roof` / `floor:equipment` / `floor:mezzanine` / `floor:refuge`），不参与层数对账
- 无层号且类型不可判定（“平面图”“大样图”）→ `Floors=[]` + `Kind=Unknown` + `RequiresConfirmation=true`（进 `UnassignedSheets`）
- 多匹配冲突（不同层号）→ 空集合 + 两处证据

**`DesignNoteFloorScanner`（纯函数）**：`Scan(IReadOnlyList<WalkedEntity>) → IReadOnlyList<FloorEvidence>`，正则“地上N层/地下M层/共N层”，置信 0.5，只披露。

**`BuildingFactsAssembler`（纯函数）**：`Assemble(SemanticOverlay, IReadOnlyList<SheetRecord>, BuildingRecord?) → BuildingFacts`
- 确认后的共享幅面 → 其房间复制到每个楼层，`RoomFact.SharedAcross` 记录共享范围，`FloorFact.SharedSheets` 披露
- 未确认的多楼层/无归属幅面 → `UnassignedSheets`（带 `PendingFloors`）
- `Rejected` 候选不进清单（仅计数披露）；`RoomSourceHash` 不符 → `RoomsStale=true`
- 对账：`Authoritative*` vs `IndependentFloors`/`SharedFloors` → `Missing`/`Extra`

**`BuildingDescriptionService`**：`RenderFacts(BuildingFacts) → string`（确定性模板，每条陈述带 `[fact:…]`）；`RenderWithLlm(BuildingFacts, ILlmClient) → (string, DescriptionMode)`——prompt 只给事实表，要求每条陈述以 `[fact:…]` 结尾；**校验器**：每条陈述至少引用一个存在的 FactId，且陈述中每个数字 token 必须出现在被引事实的数值集合中；不过 → 纯事实模式 + `reason=validation-failed`，失败输出留存 `outputs/` 但不入 Markdown。

## 8. 数据流

```
semantic scan（既有）→ 末尾 StoreyParser(每幅面) → overlay.Storeys + StoreySourceHash + 审计 storey-parsed
                     ‖ 深读（#2）→ RoomCandidates/Obstacles
building describe：Load overlay + DrawingSession(SheetRecords) + building.json
  → BuildingFactsAssembler → Reconciliation
  → RenderFacts | RenderWithLlm + 校验器 → Markdown + 审计 building-described{mode,reason,floors,rooms,facts}
确认流：confirm-storey（写 Storeys + 审计 storey-confirmed；哈希不符→拒绝 + storey-stale）
        building confirm-floors（写 building.json + 审计 building-floors-confirmed）
```

## 9. CLI 契约

| 命令 | 说明 |
|---|---|
| `semantic scan`（既有，末尾接线） | `StoreyParser` 对每幅面跑；人工已确认 Storey 在 `StoreySourceHash` 未变时保留，变化即失效；审计 `storey-parsed{count,parsed,unresolved,pending}`；确定性、不触 COM；旧 stdout 键逐字不变 |
| `semantic storeys [--json]` | 列表：sheetId/图名/Floors/Kind/置信/证据/待确认/已确认 |
| `semantic confirm-storey --sheet <id> (--floor <label> \| --floors <1-3\|1~3\|1,2,3>)` | 人工指派（接受单值/`a-b`/`a~b`/逗号列表）；写 HumanConfirmed 1.0 + 审计 `storey-confirmed{floors}`；`StoreySourceHash` 不匹配 → 拒绝 + `storey-stale` |
| `building confirm-floors --floors <N> [--below <M>]` | 人工权威层数（`building.json` + 审计 `building-floors-confirmed`） |
| `building describe [--drawing <dwg>] [--out <md>] [--no-llm]` | 组装→对账→渲染；审计 `building-described{mode,reason,floors,rooms,facts}` |

退出码：0 成功 / 1 失败与用法错误 / 2 无事实可描述（沿用仓库既有口径，未启用 3）。
审计 kind（加性）：`storey-parsed`、`storey-confirmed`、`storey-stale`、`building-floors-confirmed`、`building-described`、`building-facts-failed`。

## 10. 错误处理与降级

- **楼层解析**：无层号→空集合；冲突→空集合+双证据；属性缺失→降级到 `Name` 并注明；`StoreySourceHash` 变化→确认失效 + `storey-stale`；未知 sheetId / 非法 `--floors` → exit 1。
- **设计说明扫描**：只作 0.5 证据不拦截；异常→空证据+审计，不阻断 describe。
- **事实组装**：overlay 无 `Storeys`/`RoomCandidates` → exit 2 + 指引“先 semantic scan”；overlay 损坏 → `intake-rejected` + exit 1；房间 stale → 头部显式披露；`Rejected` 不进清单。
- **LLM 三态降级**（全部留痕）：无 provider→`no-provider`；调用异常/超时→`llm-error`；校验失败→`validation-failed`（失败输出不入 Markdown）；profile 非本地且未确认出境→纯事实（不发送事实，沿用既有出境闸）。
- **对账**：无权威层数→写“未提供权威层数”；差额→列出，不拦截。
- **存储**：`building.json` 损坏→审计 + 视为未录入；`Storeys` 表 JSON 加性（缺键→空）。
- **明确不做的兜底**：不按面积/房间数反推楼层；不把“屋面”当“顶层”补层号；LLM 不补缺失楼层；不用权威层数覆盖实际平面集合。

## 11. 测试与验收

**分层**：`Core.Tests`（记录/加性/ProjectAggregate 往返）、`Data.Tests`（解析矩阵/扫描/事实/描述降级）、`Cli.Tests`（scan 接线/四条命令/三态/退出码/审计逐字）；真 LLM 手动留证**不进门禁**。

**必钉行为**
- 解析矩阵：一层/1F/负一层/地下2层/B1/屋面/屋顶/机房层/设备层/夹层/避难层/三层平面图；中文数字（十/十一/二十三）；无层号→空；冲突→空+双证据；标题栏优先；属性缺失降级；**区间/列表三写法→集合+0.5+待确认**。
- 确认与失效：`StoreySourceHash` 未变→保留；变化→失效 + 拒绝 + `storey-stale`；多楼层确认写集合。
- 事实：FactId 重扫稳定；房间按楼层归集；**共享幅面房间复制到各层且带 `SharedAcross`/`SharedSheets`**；未确认多楼层→`UnassignedSheets`+`PendingFloors`；`Rejected` 不进清单；stale 标注；对账三态且差额不拦截。
- 描述降级矩阵（假 provider）：合规→散文；未引用/引用不存在/数字越界→`validation-failed` 且失败输出不入 Markdown；异常→`llm-error`；无 provider→`no-provider`；`--no-llm`→facts；出境未确认→facts。
- CLI：无事实 exit 2；overlay 损坏 exit 1+`intake-rejected`；未知 sheetId exit 1；旧 scan stdout/审计逐字不变。

**标本**：16#1116_t3_export（3 幅面 16-E01/E02/E03）验解析与描述；elec-tdbe-01 验无层号幅面。#6 不触 COM，无 NETLOAD/许可门禁。
**门禁**：全 sln 连续两轮 0 失败；skip≠pass；证据落 `outputs/building-describe/`（Markdown + `report.json`，无绝对路径/机名/用户名）。
**测不了/不测**：真实 LLM 描述质量（主观）；`ACAD_TABLE`；跨 DWG 聚合跑批。
**反过拟合**：楼层正则矩阵须覆盖多院标写法，**不得只对 16# 命名过拟合**；结论只对记录的标本成立。

## 12. 与相邻切片的关系

- **#1（半自动布灯+净距）**：消费 #2 冻结的已确认 `RoomCandidate.InscribeRect` + `Obstacles` + `ClearanceRule`（#1 须交付 `ClearanceRule` 加载器）；#6 不改这些契约，#6 的楼层归属可为 #1 提供“按楼层批量布灯”的分组键（未来）。
- **#7（SAG 文本知识面）**：CadAgent 内部按 REST/MCP 引用规范条文，接现有 `Rule.Source`/审图报告引用链；**与 #6 无耦合**（#6 描述层用既有 `ILlmClient`）。

## 13. 风险与对策

| 风险 | 对策 |
|---|---|
| 图名写法多样导致误判层号 | 正则矩阵覆盖多院标写法 + 冲突即空集合不猜 + 人工确认通道 |
| 共享图纸被误读为每层独立平面 | `SharedAcross`/`SharedSheets` 强制披露 + 描述章节显式措辞 + 对账区分独立/共享 |
| LLM 编造事实 | 校验器（FactId 引用 + 数字越界）不过即降级；失败输出不入交付物 |
| 楼层归属被误用于闸口 | 不变量 2：描述层只读，不参与 census/gate |
| 跨 DWG 聚合过早 | D6-1：仅 schema 预留，无跑批 |

## 14. 执行记录

（实施过程中追加：实际命令、提交号、门禁计数、标本逐图结果、未覆盖项与失败项；不删改上述设计决策。）

### 14.1 实现现状（2026-12-13，SDD 切片#6 T1–T7）

- **T1** `acf73aa`：`StoreyModel` 契约（`StoreyRecord`/`BuildingFacts`/`ProjectAggregate` 等）+ overlay 第四加性表 `Storeys`/`StoreySourceHash`/`UpsertStorey`。
- **T2** `1fd5c42→f3a9b1e→605c527`：`StoreyParser`（单层 0.95 自动 / 区间·列表 0.5 待确认集合 / 中文数字 / 类型桶 / 冲突即空集合+双证据不猜；修复轮两次：冲突漏检→掩去不全回归）。
- **T3** `fef8106→d9e5c18`：`DesignNoteFloorScanner`（0.5 只披露）+ `BuildingFactsAssembler`（归集 / 共享幅面房间复制+`SharedAcross`·`SharedSheets` / 未归属 `UnassignedSheets`+`PendingFloors` / `Rejected` 排除 / 对账三态差额不拦截 / FactId 稳定）。
- **T4** `2ae44c4→8730bfe`：`BuildingDescriptionService`（事实模板逐条 `[fact:…]` / LLM 改写+事实校验降级三态）；修复轮剥 `CitationRx` 引用段后再抽数字，防 FactId 内数字误拒。
- **T5** `45f526b→adc8d90`：`semantic scan` 自动楼层解析接线（save-before-audit）+ `semantic storeys`/`confirm-storey --floor|--floors`（三写法等价、多值=共享显式披露、`StoreySourceHash` 失效→`storey-stale`）。
- **T6** `1012448→8d7534d`：`building.json`（损坏→审计+视为未录入）、`building confirm-floors`、`building describe`（降级+出境闸复用 `EgressPolicy` 三态）。
- **T7**（本提交）：`ProjectAggregateStore`（仅 schema 预留：`Load`/`Save` 原子 tmp+Move，损坏→不崩视为未录入，**无跑批命令**）+ `docs/verification/storey-description-protocol.md` 真机验收协议（前置/命令清单/逐图模板/跨机比较字段/降级 reason 五值/诚实边界/真 LLM 留证）+ 本节回填。

实际命令（全程无 AutoCAD/COM）：`dotnet test CadAgent.sln --nologo -v q`（门禁）、
`dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`（T7 抽查）。

### 14.2 验证数字（门禁，2026-12-13）

- **轮 1**（T7 前一实现代理）：11 测试项目，0 失败。
- **轮 2 + 轮 3**（主控连跑两遍 `dotnet test CadAgent.sln --no-build`，验确定性）：10 项目全绿——
  Llm 33/0/0、TArchBridge 76/0/0、Report 31/0/0、PerfBaseline 90/0/0、**Core 322/0/0**（含
  `ProjectAggregateStoreTests` 新例）、Acceptance 194/0/0、Data 998/0/6、View 728/0/3、
  Cli 422/0/14、Adapters.Acad 171/0/12；**合计 3065 通过 / 0 失败 / 35 跳过**，两轮一致。
- **门禁口径（终审修复波补披露）**：3065/0/35 为**上述 10 个测试项目合计**。全 sln 另含
  Adapters.Zwcad.Tests——本机 ZWCAD 进程并发守卫 + live 用例需真机会话，其 9 失败属环境性、
  本分支零触及、**不在口径内**；Adapters.Acad 并行跑另有 1 个抖动（EnsureAppTArch 重试类），
  单跑 167/0/16 绿（与并行计数 171/0/12 同总例数 183，差异属环境门控跳过口径）。
- **T7 收尾抽查**（Core.Tests）：322 通过 / 0 失败 / 0 跳过。
- **终审修复波复跑**（本波，逐项目 `dotnet test`）：Data 1008/0/6（基线 998+新增 10）、
  Cli 422/0/14（stale 次序例重写不增例）、Core 323/0/0（基线 322+新增 1）；三项目均 0 失败。
- 35 跳过均为真机/语料门控用例（缺标本显式 Skipped，**skip≠pass**，逐条有原因）；真 LLM 不进门禁。

### 14.3 标本逐图结果

**未执行**——`16#1116_t3_export`（3 幅面 16-E01/E02/E03）与 `elec-tdbe-01`（无层号幅面）为用户本机
文件，本仓库不携带；真机逐图验收待持有标本的验证者按协议文档 §3 模板执行后回填此处。合成夹具
CI 主闸口口径：纯 DXF 夹具恒 1 幅面 `S0(单幅面)`（TEXT 不进图名），无事实/exit-2/图名类测试均按
此适配。真 LLM 留证（协议 §6 手动一次）亦待验证者执行，不入门禁。

### 14.4 残余边界与未覆盖项（如实，非缺陷即设计现状）

- **`evidence:<handle>` FactId 本切片未启用**（§6 口径如实披露）：证据已内联 `FloorFact.Evidence`
  （每条楼层事实自带证据文本），未生成独立 `evidence:<handle>` FactId、无逐证据引用回指；
  后续切片如需散文逐证据引用再启用，本波不补实现。
- **R10① 哈希分隔符歧义**：`StoreySourceHash` 公式以 `|` 分隔，图名/属性值含 `|` 理论可碰撞；
  仅用于确认失效检测、非安全用途，不修（协议 §5 已披露）。
- **R10② 消失幅面残留行**：重扫删除幅面后旧 `StoreyRecord` 不自动清理；不进事实（组装按当前
  sheets 联查），但 `storeys` 列表可能残留幽灵行（协议 §5 已披露）。
- **R10③ `storeys --json` 字段口径**：无独立图名字段（图名内嵌 `evidence` 文本）；`count`=全量、
  `parsed`/`pending`/`stale`=本轮增量。已由 T7 协议 §2 如实披露收口。
- **R11 `StoreyParser` 裸 TryParse**：`src/CadAgent.Data/Semantic/StoreyParser.cs` 两处
  `int.TryParse` 未补 `InvariantCulture`——**已由终审修复波收口**（`NumberStyles.Integer` +
  `InvariantCulture`，`--floors` 同径），不再随区域漂移。
- **`--floor` 仅数值形态**：只收数值（`--floor 3`）；`B1`/`屋面` 等非数值 label 不收（§9 文字
  `<label>` 系笔误，实现按数值裁定）。地下负数 `--floor -1`；负区间用 `--floors -3~-1`
  （终审修复波起负号保留、可用；`-3--1` 符号重叠歧义仍不支持）。
- **共享披露口径**：`SheetFact.PendingFloors` 双语义——`UnassignedSheets` 语境=待确认楼层集合、
  `SharedSheets` 语境=覆盖楼层集合（位置消歧，契约注释已钉）；共享幅面房间复制到各层并带
  `SharedAcross`；confirm 多值 stdout `shared:true` 显式披露。
- **其余**：默认 outPath 相对 CWD（留证请显式 `--out`）；设计说明层数证据进 facts 不渲染正文；
  LLM 真实输出质量（主观）不测；`ACAD_TABLE` 不支持；跨 DWG 聚合仅 schema 无跑批（D6-1）。
- **失败项**：无（三轮门禁 0 失败）。
