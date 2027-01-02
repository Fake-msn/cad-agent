# 天正深读房间真机验收协议（切片 #2 T10）

> 状态：协议就绪，真机执行留控制器侧（须用户本人在场——NETLOAD 安全框与许可/HASP 不自动化）。
> 环境：AutoCAD 2014（R19.1）+ 天正电气 T20 V5.0（profile `TElec20V5` + `acad.rx`，spec §12）。
> 用例：`tests/CadAgent.Adapters.Acad.Tests/AcadDeepReadRoomLiveTests.cs`（`[Collection("AcadLive")]` +
> `[Trait("Category","RequiresAutoCAD")]`，两例均 `SkippableFact`，守卫链见下）。
> 标本 local-only（不入 git）：`outputs/specimens/elec-tdbe/`（原生天正 Yellow 件）、
> `outputs/perf-baseline/corpus/16#1116_t3_export.dwg`（T3 对照件）。
> 证据目录（gitignored）：`outputs/deepread-acceptance/`——逐图事实记录由用例自动追加。
> R6 裁定：标本文件名以 `outputs/specimens/elec-tdbe/` **实际目录清单**解析（用例优先
> `elec-tdbe-01*`，否则按名序取首）；任何 Skip 原因必须写出**实际路径**——缺失环境导致的
> Skip 是预期行为、不是失败；写死一个不存在的名字让用例永远 Skip 才是假绿。

## 1. 前置检查清单（逐条可勾，全过才开跑）

- [ ] `CADAGENT_RUNTIME=acad`——深读运行时闸（`DeepReadPolicy` runtime 判定生产口径），
      同时是测试真机授权门：**未设时真机用例在探针之前显式 Skip（不拉起 AutoCAD 实例）**。
- [ ] 桥可用：`src/CadAgent.TArchBridge/bin/{Debug|Release}/net45/CadAgent.TArchBridge.dll`
      已构建（或 `CADAGENT_BRIDGE_DLL` 指向桥 DLL **绝对路径**）；桥目录在 TRUSTEDPATHS 内。
      预检口径（R17）：`AcadRuntime.CheckBridgeAvailability` **纯只读零 COM**——DLL 解析 +
      空桩扫描 + TRUSTEDPATHS **读注册表**
      （`HKCU\Software\Autodesk\AutoCAD\R19.1\ACAD-*\Profiles\TElec20V5\Variables` 值
      `TRUSTEDPATHS`），**绝不为信任判定启动实例**（旧 COM 实读会 /p 拉起整实例并留孤儿）。
      守卫/CLI 不自动改注册表；配置步骤见 §2。
- [ ] 字体预检（**缺 SHX 时的人工决定项**）：图纸 TextStyle 的 Filename/BigFontFilename 在
      图纸目录 / Windows Fonts / 已装 AutoCAD 的 `<INSTALLDIR>\Fonts`（注册表 INSTALLDIR，
      R19.1 实测 `HKCU\…\ACAD-<id>\Install`）/ AutoCAD `<INSTALLDIR>\UserDataCache\Support` 与
      漫游 `%APPDATA%\Autodesk\AutoCAD <ver>\<release>[\<lang>]\Support`（G5-2 新增；**只收已存在
      目录**，R19.1 实测 `R19.1\chs\Support`）/ 天正 `<root>\<产品>\sys*`（G5-2 新增；默认根
      `C:\Tangent`，`CADAGENT_TANGENT_ROOTS`（分号分隔）**只追加**根、默认根不因该变量被移除）/
      `CADAGENT_FONT_PATHS`（分号分隔，恒在搜索顺序末尾）可得；
      搜索顺序（`DeepReadPreflight.FontSearchDirectories`）：图纸目录 → Windows Fonts →
      `<INSTALLDIR>\Fonts` → UserDataCache/漫游 Support → 天正 SYS → `CADAGENT_FONT_PATHS`；
      AutoCAD 样式字体名**不带扩展名**，探测按 `.shx/.SHX/.ttf` 变体补齐。
      缺失 → `deepRead.reason=font-missing`，**深读整体关停**——由人工决定
      「忽略缺失 SHX」或指定替换字体后重扫，**不代点**模态框。
      人工设 `CADAGENT_SKIP_FONT_PREFLIGHT=1` = 记录在案的「忽略」决定，缺失清单仍入证据
      （Ok=true 但 `MissingHint` 照常携带缺失清单，随 `deepRead` 下行披露，绝不静默）。
- [ ] 无外来 CAD 实例：`tasklist` 无 `acad`。外来实例 → `foreign-instance` 拒绝启动
      （**不得 kill 他人会话**），且残留实例可能挂着启动期模态框，须人工关闭后重跑。
- [ ] 所有路径**绝对化**：`--drawing`、`--project`、`CADAGENT_BRIDGE_DLL`、`--skill`、
      桥 SaveAs 目标——相对路径依赖 CWD 且让 COM `SaveAs` 报 `E_FAIL`（陷阱 1）。
- [ ] 无并行 CAD 自动化会话（CUIX 竞态约束，spec §11）；xunit `AcadLive` collection 已串行
      （`xunit.runner.json` parallelizeTestCollections=false），不得改回并行。
- [ ] 看门狗预算确认：NETLOAD 看门狗 ≥3600 s（`AcadRuntime.NetLoadTimeout` 默认 1h；
      真机测试类内可临时下调，生产默认不动）。

## 2. 授权门禁

- **NETLOAD 安全确认框与许可/HASP 弹窗须用户本人在场**——不自动化、不代点（spec §12
  「测不了/不测」项）。无人值守流程卡在门禁时超时降级，**不假装成功**。
- 看门狗 ≥3600 s；超时 → `degraded=netload-timeout`，降级为只读继续（理解侧 exit 0）。
- 一次性指引（桥侧逐字）：「若 AutoCAD 弹出安全确认框，请点击【加载】；如需永久免弹窗，
  将桥目录加入 TRUSTEDPATHS」。一次性配置（**由用户执行**，回滚见末行；生效需重启 AutoCAD，
  `SECURELOAD` 保持默认 1）：
  1. 读取现值：`reg query "HKCU\Software\Autodesk\AutoCAD\R19.1\ACAD-<id>\Profiles\<profile>\Variables" /v TRUSTEDPATHS`；
  2. 追加桥目录（保留原值，引号分号分隔）：`... /v TRUSTEDPATHS /t REG_SZ /d "\"<原值>;<桥目录>\"" /f`；
  3. 回滚：`reg add ... /d "<原值>" /f`（或删除该值恢复默认）。
- **误拒排障**（fail-closed 的可解释出口，不静默放行）：
  - `bridge-unavailable`（untrusted）：指引给出**桥目录**与 **TRUSTEDPATHS 实读值**
    （「桥目录不在 TRUSTEDPATHS（桥目录：…；当前值：…）」）——把桥目录加入信任位置或改用
    `CADAGENT_BRIDGE_DLL` 绝对路径后重扫。
  - NETLOAD 误拒：给出**未信任路径**与**当前 `SECURELOAD` 值**（文档面系统变量，属 Document
    不属 Application——`Application.GetSystemVariable` 无此成员，真机已烧过一次）。
- **环境前置三陷阱（2026-12-10 实测踩过，必须有守卫而非靠人记，spec §11）**：
  1. COM `SaveAs` 相对路径 → `E_FAIL`：所有 live/深读输出路径强制绝对化并前置校验；
  2. 「缺少 SHX 文件」模态框阻塞自动化：深读/live 前字体预检，缺字体 → 一次性指引，
     由人决定忽略或指定替换，不代点；
  3. 退出残留「保存修改到 Drawing1.dwg」对话框：严格 `Close(false)` → `Quit` 顺序，
     收尾检测残留进程并如实报告，**不静默 kill**。

## 3. 命令清单

| 命令 | 说明 |
|---|---|
| `semantic scan --drawing <绝对路径> --project <项目目录>` | 默认即自动深读（`--auto-deep` 为可读性别名，恒等默认）；判定 → 前置检查 → COM 读参 → 桥 NETLOAD → 墙段/房间候选/障碍集 → overlay 落盘 |
| `semantic scan … --no-deep` | 完全跳过深读（`deepRead.reason=opted-out`；旧行为逐字不变）。**不是字体门的绕过开关**——它是整体关闭深读，不是跳过字体检查继续深读 |
| `semantic rooms [--sheet <id>] [--json] [--drawing <绝对路径>]` | 只读候选列表；`--drawing` 给定时顺带算 stale（单一判据 `RoomConfirmationService.IsStale`：图纸哈希 ≠ overlay.RoomSourceHash），只披露不拒绝 |
| `semantic confirm-room --drawing <绝对路径> --id <id> [--reject] [--note <text>]` | 确认（默认）或驳回（`--reject`）；幂等；**必须 --drawing**（当前图纸哈希是 stale 判定依据）；写审计 `room-confirmed` / `room-rejected` / `room-stale` |
| 真机用例 | `CADAGENT_RUNTIME=acad dotnet test tests/CadAgent.Adapters.Acad.Tests/CadAgent.Adapters.Acad.Tests.csproj --filter "FullyQualifiedName~AcadDeepReadRoomLiveTests"` |

- 退出码（spec §9）：理解侧降级 = **0**（照常出扫描结果）；确认/写入失败 = 1；未执行 = 2；非法输入 = 3。
- stdout 加性键：`roomCandidates`、`obstacles`、`deepRead{ native, explode, degraded, reason, guidance }`
  （无深读时恒 0/空，旧键逐字不变）。
- 降级原因**唯一口径是 `DeepReadPolicy` 优先序（R21）**：`opted-out → census-zero →
  runtime-not-acad → foreign-instance → font-missing → bridge-unavailable`——CLI 只消费判定
  结果，不得按别的顺序二次判定；故 census 0 时无论运行时是 acad 还是 zwcad，理由都是 `census-zero`。
- R17（fail-closed）：census/前置检查任何**异常**都不得落成 `census-zero`（后者意味着
  「本题无需深读」的确定事实，失败只是「不知道」）→ 一律 `census-failed` 且两条通道都不跑。
- 审计 kind（全部加性）：`deep-read-attempted`、`deep-read-degraded`、`room-candidates`、
  `room-confirmed`、`room-rejected`、`room-stale`、`obstacles-collected`
  （另有失败留痕 `room-confirm-failed` / `room-rejected-failed` / `native-read-failed` /
  `explode-read-failed` / `room-artifacts-failed`）。
- 确认语义：候选置信度上限 0.75 < 闸口 0.8 → **必须人工确认**才能被写入型 handler 消费；
  `--reject` 驳回的候选不得被后续自动流程复活；重扫/重深读后 `PolygonHash` 或图纸哈希变化 →
  确认失效为 stale（`room-stale`），布灯闸口拒绝并提示重新确认；确认跨幅面无效（SheetId 须匹配）。

## 4. 逐图记录模板

每图一行事实（不外推；真机用例自动追加到 `outputs/deepread-acceptance/specimen-<名>.txt`，
人工验收按本模板补齐括号内人工项）：

```text
图=<drawing 文件名> sha=<图纸内容 SHA256> commit=<git commit>
census=<TCH 类计数>（census=0 → deepRead.reason=census-zero，无需深读）
native=<COM 读参计数> nativeClassified=<已分类且读成功> explode=<桥取证计数>
  explodeFully=<全炸开> explodePartial=<部分产物> explodeFailed=<零产物>
walls=<墙段数>（弧墙不进墙段，arcWallsExcluded=<弧墙排除数>——R14 披露口径；
  多源冲突取优先级并披露 SourceConflict）
rooms=<候选数> assumed=<有房名无环> rotated=<非轴对齐，InscribeRect=null>
  unassigned=<房名在环外> areaMismatch=<面积偏差>20%> confirmed=<已确认数> rejected=<已驳回数>
obstacles=<障碍数> unavailable=<GeometryAvailable=false 不可测数>
  ——不可测障碍**按障碍处理，不得当作无障碍**（反假绿关键口径）
degraded=<deepRead.reason：ok / opted-out / census-zero / runtime-not-acad /
  foreign-instance / font-missing / bridge-unavailable / census-failed / explicit-flag> guidance=<降级指引原文>
（人工项：字体决定=<忽略/替换>；门禁交互=<NETLOAD 加载 / HASP>；备注=<观察与异常>）
```

机器可复核的最小行（用例自动写）：`native=… explode=… rooms=… obstacles=… unavailable=…`
+ `specimen=<路径> sha256=<标本 SHA> deepReason=<降级原因>`。

## 5. 跨机比较字段

跨机结果是否一致，**只比较下列字段**（不比较绝对路径/机名/用户名——报告不含这些，spec §12）：

| 字段 | 来源 | 说明 |
|---|---|---|
| git commit | 提交号 | 两侧代码版本锚点 |
| 标本 SHA256 | `<标本>.dwg.sha256` 旁注 / 用例证据行 | 标本逐字一致才可比 |
| skill 版本 | `skill.yaml` version / 审计 `rulePackVersion`（`SkillSet.RulePackVersion`） | 房名词表/规则包溯源 |
| overlay `RoomSourceHash` | `.cadagent/semantic.json` | 候选来自哪一版图纸（图纸内容哈希） |
| 候选 `PolygonHash` 集合 | `semantic rooms --json` 的 `polygonHash` | 顶点序归一（确定性），跨机应一致；比较**集合**而非逐个 Id（Id 由句柄/图面标签拼出，随标本版本可变） |
| 逐图记录 | §4 模板行 | native/explode/rooms/obstacles 计数与降级原因 |

哈希抖动对策（spec §14）：`PolygonHash` 经顶点序归一（字典序起点（X 再 Y）+ 顺时针）并有可复现单测钉住；
若两侧集合不一致，先核对标本 SHA 与 skill 版本，再以逐图记录定位差异来源，**不得**靠重跑刷同。

## 6. 诚实边界

- **本切片不产出楼层归属与跨图聚合**（#6 接口冻结：只交付 `RoomCandidate`（含 `SheetId`、
  `Name`、`AreaM2`、`Flags`）+ `SheetRecord` 事实层；`Storey` 归属与跨图对账由 #6 新增）。
- **不产出净距判定与布灯**（#1 接口冻结：只交付已确认 `RoomCandidate.InscribeRect` +
  `Obstacles` + skill `ClearanceRule`；`ClearanceChecker`/`preview-lighting`/`layout-lighting` 由 #1 新增）。
- **深读成功不升准入等级**：Green/Yellow 准入判定与深读解耦——深读是理解侧加宽，不修正
  gate 结论，不因部分深读成功升 Green。
- **结论只对记录的标本成立**：候选数/墙段数/障碍数不外推为通用识别能力；每个数字必须能
  回到 `outputs/deepread-acceptance/` 的逐图记录与审计条目。
- 候选置信度上限 0.75：自动候选永远需要人工确认（反假绿关口）；`GeometryAvailable=false`
  的障碍是「存在但不可测」，消费方必须按障碍处理。
- R6 口径重申：环境缺失（无 AutoCAD / 桥不可用 / 标本缺失 / 非授权会话）导致的 **Skip 显式
  带原因**，skip 不计作 pass；不伪造绿。
- 未覆盖项（如实记录，不在本切片内）：照度计算、灯具选型、多房间批量、楼层归属与跨图对账
  （#6）、净距判定与布灯（#1）、`ACAD_TABLE` 解析。
