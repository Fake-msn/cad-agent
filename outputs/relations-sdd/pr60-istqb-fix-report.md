# PR#60 合并前 ISTQB 补强轮 — C1/C2/I1-I8 纯测试补强报告

- 工作树：`.worktrees/feat-relations`（branch `feat/relations`，基线 HEAD `429d1ee`）
- 范围：「Csharp测试」ISTQB 审查点名的 C1/C2 + I1-I8，共 **19 个新测试**；产品代码仅 1 处最小 internal 缝（I3 的 rc 缺失回退支，见下），无行为改动。
- 纪律：既有测试零改动（8 个测试文件 diff 纯新增，0 删除）；密钥/绝对路径不进报告；env 提交身份；rc 存变量打印。
- TDD 口径说明：实现已在 HEAD（本审查 FAIL 的是「测试零配对」而非功能缺失），19 测写完即绿；按纪律以**配对变异探针**证鉴别力——每个新测配一处行为破坏（19 处变异逐条映射），19/19 变异下红、还原后绿（红→绿证据见逐条）。变异为临时手段，跑完已全部还原（`git diff` 仅存缝+测试）。

## 逐条红→绿证据

批次绿数字（还原后）：VisionGraphicModeTests **5/5**、Relate*CliTests **28/28**、Data 关系三类 **41/41**；
全量门禁 `dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`：**3853 通过 / 0 失败 / 36 跳过，RC=0**
（36 跳过均为 outputs 真语料/corpus 门控用例，环境性；对照审查轮 3823/0/47：+19=本批新测，skip 47→36 为本机 outputs 夹具在场的环境波动）。

### C1（安全出境三态，View 链）— `tests/CadAgent.View.Tests/VisionGraphicModeTests.cs`

1. `Run_LocalOnly_HardBlocked_ExitOne_ZeroReads_EvenWithConfirm`
   口径：`<project>/.cadagent/local-only.txt` 存在 + 假 profile，**带 `--confirm-egress`** → exit 1、stderr 含「出境/local-only」、`client.Calls==0`（确认通道不得覆盖硬约束）。
   红：变异 VisionGraphicMode.cs:86 local-only 放行 → 该测红（Expected 1, Actual 0，且零读图配对仍须成立）；绿：5/5。
2. `Run_NeedsFirstCloudConsent_WithoutConfirm_ExitOne_ZeroReads`
   口径：CloudAllowed + 非 localhost + 无 cloud-consent.json，**无 `--confirm-egress`** → exit 1、stderr 含 `--confirm-egress`、`Calls==0`。
   红：变异 :89 无确认也放行 → 该测红（Expected 1, Actual 0）；绿：5/5。
   备注：走既有 `VisionGraphicMode.Run` 假 client/profile 注入装配（RelateExtractProbeForTests 同口径），生产真进程拉起路径仍在既有 deferred M4，不在本轮扩。

### C2（spec §7 错误契约）— `tests/CadAgent.Cli.Tests/RelateExtractCliTests.cs`

3. `Extract_RoomCandidatesEmpty_Exit1_GuidanceSemanticRooms_NoRelationsFile`
   口径：semantic.json 在但 RoomCandidates 空 → exit 1 + stderr 含 `semantic rooms` 指引 + `relations.json` 未落盘。
   红：变异 CommandRouter.Relate.cs:99 守卫短路 → 该测红（rc/未落盘断言破）；绿：28/28。
4. `Extract_StoreysEmpty_Exit1_GuidanceSemanticStoreys_NoRelationsFile`
   口径：RoomCandidates 在、Storeys 空 → exit 1 + stderr 含 `semantic storeys` 指引 + 未落盘。
   红：变异 :104 守卫短路 → 该测红；绿：28/28。

### I1（ask 三拒）— `tests/CadAgent.Cli.Tests/RelateAskCliTests.cs`

5. `Ask_NoChatProfile_ExitOne_ZeroLlmCalls`：删 llm-profiles.json（无活动 profile）→ exit 1 + 「未配置聊天 profile」+ 零 LLM。红：变异 :337 profile 守卫短路 → 红。
6. `Ask_NoKey_ExitOne_ZeroLlmCalls`：撤 `CADAGENT_LLM_API_KEY` 且无 DPAPI keys 目录 → exit 1 + 「未找到档案 chat 的密钥」+ 零 LLM。红：变异 :357 key 守卫短路 → 红（Calls 1≠0）。
7. `Ask_EmptyRecall_ExitOne_ZeroLlmCalls`：问题「量子隧穿效应」与 facts 零 token 交集 → exit 1 + 「召回为空，拒答」+ 零 LLM。
   红：变异 :360 CLI 召回守卫短路 → 红。**注**：该契约是 CLI+`RelationAskService` 双层守卫（服务层自身拒「召回为空」）——首版断言只钉「召回为空」时单破坏不红（服务兜底仍绿），已把断言收紧到 CLI 契约行「召回为空，拒答」（与服务层文案「拒答: 召回为空」串形不同）后单破坏即红；双层同破时 rc 3/Calls 1 亦红（非恒绿）。

### I2（查询过滤语义配对）— `tests/CadAgent.Cli.Tests/RelateQueryCliTests.cs`

8. `List_ByClass_IncludesMatchingClass_ExcludesOthers`：`--class Lighting` → 命中行 `comp:S0:H1` 在、排除行 `comp:S0:H2` 不在。红：变异 BuildRelateRows class 过滤恒真 → 红。
9. `List_ByFloor_IncludesMatchingFloor_ExcludesOthers`：双楼层夹具（H1=1F/H2=2F），`--floor 1` 命中 H1 排除 H2，`--floor 2` 反之。红：变异 floor 过滤恒真 → 红。
10. `List_FloorNotInteger_ExitOne`：`--floor abc` → exit 1 + 「--floor 不是整数」。红：变异解析失败不 return → 红（落 exit 2 无命中）。

### I3（RelationExtractor）— `tests/CadAgent.Data.Tests/Relations/RelationExtractorTests.cs`

11. `Extract_ArchInfoReconcile_AreaMismatchOver20Percent_Warns`：candidate=20 vs arch=9（55%>20%）→ 「面积不一致 candidate=20 arch=9」warning + RoomEdge 保留（只披露不调和）；配对负锚 20 vs 18（10%）不披露。红：变异 AreaMismatchTolerance 0.2→0.9 → 红。
12. `MatchArchRoom_RcMissing_FallsBackToNameOnlyMatch`：对账首配 Name+SheetId（跨层同名不互串，room:1/room:2 各配本层）+ **rc 缺失回退仅按名匹配正例** + 名不中 null 负锚。
    **唯一产品改动**：rc 缺失分支经 `Extract` 公开面不可达（RoomEdge 必派生自 overlay 候选，rc 查找恒命中），按「测试无法触及则最小 internal 缝」裁定把原内联三元提为 `RelationExtractor.MatchArchRoom`（internal，经既有 `InternalsVisibleTo("CadAgent.Data.Tests")` 直测；与原三元逐字同义，行为不变，diff 12+/5-）。
    红：变异回退支恒 null → 红。
13. `Extract_NonSeedClass_Wall_ProducesNoComponentFact`：Wall（非 componentClasses 三类）→ 零 ComponentFact/零边/零残差/零歧义。红：变异种子过滤恒真 → 红。

### I4（egress-consent 审计）— `RelateAskCliTests.cs`

14. `Ask_WithConfirm_Success_AuditHasEgressConsentEntry`：带引成功后审计含 `egress-consent` 条目（Source=relate、Target=chat、载荷 `{"profile":"chat","endpoint":"https://example.test/v1"}`）且 `relate-ask` 条目并存。红：变异 CommandRouter.Relate.cs:347-353 consent 审计 Append 短路 → 红（Single 找不到条目）。

### I5（relay 失败文案）— `RelateVisionCliTests.cs`

15. `Extract_Vision_RelayFailsNonZero_ExitOne_ReadFailureMessage`：假 relay rc=1 → exit 1 + stderr 含「视觉补盲读图失败」+ relations.json 未落盘。红：变异 :163 失败短路 → 红（rc 0≠1）。

### I6（报告渲染）— `tests/CadAgent.Data.Tests/Relations/RelationStoreTests.cs`

16. `Report_FloorNumbers_SortNumeric_NotStringOrder`：楼层 1/2/10/11 乱序输入 → 按楼层段行序 1,2,10,11；钉 `i2<i10`（字符串 Ordinal 序下恰好相反 1,10,11,2）。红：变异排序为字符串序 → 红。
17. `Report_MdEscapesPipe_InTableCells`：房间名/RoomId/系统码含 `|` → 渲染 `\|`（`A\|B 房 (R\|1)`、`pow\|er`），原文竖线不裸奔。红：变异 Md 去掉 `|`→`\|` → 红。

### I7（corrupt relations.json CLI 文案）— `RelateQueryCliTests.cs`

18. `List_CorruptRelationsJson_ExitOne_CleanMessage_NoStack`：坏 JSON → exit 1 + 「relations.json 损坏」+ InvalidDataException 前缀「relations.json 无法解析」（对照 `Load_CorruptFile`）+ 无堆栈（`"   at "` 不出现）。红：变异面出文案换掉 → 红。

### I8（Region 空拒绝）— `tests/CadAgent.Data.Tests/Relations/RelationVisionTests.cs`

19. `Gate_SymbolClass_EmptyRegion_Rejected_NotInEdges`：symbol-class Region 空/空白（`""`、`"   "`）→ 2 条 vision-rejected（回指 claim 文字）、零 ExtraAnnotations/LabelHints（不入边）。红：变异去掉 `!IsNullOrWhiteSpace(Region)` 合取 → 红（空 Region 认读被过信入边）。

## 变异探针汇总

19 处配对变异（VisionGraphicMode 2 / CommandRouter.Relate 8 / RelationExtractor 3 / RelationReport 2 / RelationVisionGate 1 / +I1-3 收紧断言后的复跑），
**19/19 对应新测红、还原后 19/19 绿**；同轮 3 个批次里既有旧测保持绿（如 VisionGraphicMode 旧 3 测、Data 旧 35 测在变异轮未红）——证明红点精确落在新断言上，不是编译/夹具性失败。

## 未覆盖项（如实列）

- I3-2 的 rc 缺失回退支只能经 internal 缝直测（公开面结构性不可达）——已按裁定加缝补上；若后续 RoomEdge 来源扩展（如从 relations.json 回灌再对账），建议再补一条公开面集成测。
- C1 生产真进程拉起（View dll spawn/进程树）不在本轮：沿既有 VisionGraphicModeTests 假注入装配直测 Run 入口；真进程端到端属 deferred 票（T8 I1+M4 两条 relay 统一收口）。
- ask/vision 链 egress-consent 审计不对称（View 进程内确认无条目）系 spec 层 deferred，本轮未扩。
- progress.md 已裁定 deferred 的 Minor（Score>0 近恒真、坏层忽略告警、Ask 空 hits、--vision-max-blocks 非法、InvariantCulture、usage 串、spec §7「+warning」口径）按裁定未顺手扩大。
