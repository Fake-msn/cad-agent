# 楼层归属 + 房间清单 + 逐层文字描述——真机验收协议（storey-description）

本协议供持有真实图纸标本的验证者按步复核切片#6（楼层归属 / 房间清单 / 逐层文字描述，
`semantic scan|storeys|confirm-storey` + `building confirm-floors|describe` 全链路）。
合成夹具为 CI 主闸口（仓库不携带用户图纸）；真实标本测试为 skip-gated——缺标本显式 Skipped
不假装，**skip≠pass**。本切片命令链本身零 COM；真 LLM 描述留证不进门禁。

命令示例中的路径一律用占位符：`<dwg>`=图纸绝对路径、`<project>`=独立验收目录（`.cadagent/`
落其下）、`<sheet-id>`=幅面 id、`<N>`/`<M>`=层数。请勿把本机绝对路径/机名/用户名写回本文件。

## 0. 前置条件

- **运行环境**：.NET 8 SDK（构建/CLI）。楼层解析、事实组装、描述渲染全部确定性，不触 COM。
  `semantic scan` 默认**自动深读**（房间/障碍清单的来源）会做字体前置检查——检索图纸目录、
  Windows Fonts、已安装 AutoCAD 的 `<INSTALLDIR>\Fonts`（注册表只读扫描）、AutoCAD
  `<INSTALLDIR>\UserDataCache\Support` 与漫游 `%APPDATA%\Autodesk\AutoCAD <ver>\<release>[\<lang>]\Support`、
  天正 `<root>\<产品>\sys*`（默认根 `C:\Tangent`，`CADAGENT_TANGENT_ROOTS` 只追加根）与
  `CADAGENT_FONT_PATHS`（分号分隔，恒在末尾）。搜索顺序（与
  `docs/verification/tarch-deepread-protocol.md` 同口径，`DeepReadPreflight.FontSearchDirectories`）：
  图纸目录 → Windows Fonts → `<INSTALLDIR>\Fonts` → UserDataCache/漫游 Support → 天正 SYS →
  `CADAGENT_FONT_PATHS`；因此：
  - 有 AutoCAD 环境：深读前置检查可过（外来实例/字体判定见深读 skip reason），房间清单才有新数据；
  - 无 AutoCAD 环境或本步只验楼层/描述：`--no-deep` 关闭深读（房间清单沿用 overlay 既有数据，
    可能为空），楼层归属与描述链路照常验收；
  - 字体缺失：`CADAGENT_FONT_PATHS` 补救，或人工 `CADAGENT_SKIP_FONT_PREFLIGHT=1` 忽略
    （忽略照常披露 MissingHint，不静默）。
- **夹具/标本**：真机标本按 spec §11 口径——`16#1116_t3_export`（3 幅面 16-E01/E02/E03）验解析
  与描述；`elec-tdbe-01` 验无层号幅面。标本为用户本机文件（本仓库不携带），路径代入 `<dwg>`。
- **standards-src**：只影响全量门禁的 RulePackageDataTests（worktree 根须有该夹具，不入 git）；
  本协议的命令复核不依赖它。
- **`--drawing` 一律绝对路径**（`confirm-storey` 硬性要求，缺失即 usage error）。
- **overlay 前置**：`semantic storeys` / `confirm-storey` / `building describe` 都要求
  `semantic scan` 已跑且 `.cadagent/semantic.json` 存在；overlay 损坏 → `intake-rejected` + exit 1。
- **独立验收目录**：`--project` 指向临时/验收目录，避免污染既有 `.cadagent/`（审计库、
  `semantic.json`、`building.json`、`llm-profiles.json`、`keys/` 全在其下）。

## 1. 命令清单（全链路，按序执行）

1. `semantic scan --drawing <dwg> [--project <project>] [--no-deep]`
   —— 扫描落 overlay + 自动楼层解析（`StoreyParser`，确定性）。审计 `storey-parsed`（Save 成功后
   记账，save-before-audit）；人工确认在 `StoreySourceHash` 未变时保留，变化即失效（`storey-stale`）。
2. `semantic storeys [--json]`
   —— 只读列表（见 §2 字段口径）。
3. `semantic confirm-storey --drawing <dwg> --sheet <id> (--floor <N> | --floors <写法见下>)`
   —— 人工指派楼层（唯一确认入口）。`--floors` 可用写法（修后全通）：`1~3` / `1-3` / `2,4,6` /
   `一~三` / 负区间 `-3~-1`（区间两端与列表各项阿拉伯/中文数字等价 → 对应集合）；
   多值=共享图纸，stdout JSON `shared:true` 显式披露。写 `HumanConfirmed` + `Confidence=1.0`
   + 审计 `storey-confirmed`；`StoreySourceHash` 不匹配 → 拒绝 + `storey-stale` + exit 1；
   未知 sheetId / 非法楼层 → exit 1；`--floor` 与 `--floors` 并给 → usage error。
4. `building confirm-floors --floors <N> [--below <M>]`
   —— 人工权威层数（`building.json` + 审计 `building-floors-confirmed`）。`<N>` 正整数、
   `<M>` 非负整数，非法 exit 1。`building.json` 损坏按未录入处理（审计 `building-facts-failed`
   + stderr，绝不猜层数）。
5. `building describe --drawing <dwg> [--out <md>] [--no-llm] [--confirm-egress] [--profile <name>]`
   —— 组装（`BuildingFactsAssembler` + `DesignNoteFloorScanner`）→ 对账 → 渲染（事实模板或 LLM
   改写，LLM 前置事实校验）。默认落盘 `outputs/building-describe/<name>-<ts>.md`（相对当前
   工作目录；`--out` 可指定）→ 审计 `building-described{mode,reason,floors,rooms,facts,outPath}`。
   组装异常 → 审计 `building-facts-failed` + exit 1；无事实（四桶全空）→ exit 2 + 指引
   “先 semantic scan”。

**退出码**：0 成功 / 1 失败与用法错误 / 2 无事实可描述。
**审计 kind（加性）**：`storey-parsed`、`storey-confirmed`、`storey-stale`、
`building-floors-confirmed`、`building-described`、`building-facts-failed`（+复用
`intake-rejected`、`egress-consent`）。`audit verify` 链须绿。

## 2. `semantic storeys --json` 字段口径（如实披露，勿按期望脑补）

每行字段：`sheetId` / `floorLabel` / `floors` / `kind` / `confidence` / `evidence` /
`requiresConfirmation` / `confirmed` / `confirmedBy`；顶层 `storeySourceHash`。已知口径：

- **无独立「图名」字段**——图名只内嵌在 `evidence` 文本（如 `[Name] 三层平面图`）里；
  要核图名请读 `evidence` 或非 JSON 文本形态的行尾，勿在 JSON 里找 name/title 键。
- **count 口径混两域**：审计 `storey-parsed` 的 `count`=overlay **全量**行数，而
  `parsed`/`pending`/`stale`/`unresolved` 是**本轮**增量（stale=本轮被哈希变化作废的确认数）。
  跨机比较请按此口径对齐，勿把 count 当本轮行数。
- 非 JSON 文本形态为 best-effort 展示（`sheetId\tfloors=[…]\tkind\tconf=…\t状态\t证据`），
  契约以 `--json` 为准。

## 3. 逐图记录模板（每幅图一张，验收时逐图填写）

```markdown
### <图名/文件名>（<dwg>）
- drawings: 幅面数=<N>，sheetId 清单=[…]（图名逐一对照 CAD 目视图框名）
- Storeys:
  | sheetId | 图名 | Floors | Kind | 置信 | 状态(自动/待确认/已确认) | 证据 |
  |---|---|---|---|---|---|---|
  | <id> | <evidence 内嵌图名> | [3] / [] | Upper/… | 0.95/0.5/1.0 | … | … |
- Floors（describe 产物，每层一行）:
  | 层 | label | OwnSheets | SharedSheets(SharedAcross) | Rooms | FactId |
  |---|---|---|---|---|---|
  | 3 | 3 | [E02] | [E03](3,4) | <房间名/面积清单> | floor:… |
- Rooms: 每层归属数=<N>、未归属=<N>（含 Rejected 不进清单）、stale 披露=<是/否>；
  共享幅面房间是否复制到各层并带 SharedAcross=<是/否>
- Reconciliation: 权威层数 above=<N|未提供> below=<M|未提供>；独立层=[…]；共享层=[…]；
  Missing=[…]；Extra=[…]（无编号楼层桶——屋面/设备层等——不进 Missing/Extra；差额只披露不拦截）
- describe 摘要: mode=<facts|llm> reason=<见 §5 五值/no-llm/空> outPath=<相对路径>
  （Markdown 是否含逐层小节、每条 bullet 是否带 [fact:…] 引用）
- 退出码 / 审计核对: exit=<0|1|2>，`audit verify`=<绿/红>，kind 与 §1 清单逐字一致
```

## 4. 跨机比较字段（两台机器同标本对账，比这些，不比其余）

| 字段 | 来源 | 口径 |
|---|---|---|
| git commit | `git rev-parse HEAD` | 同一提交号（本切片验收以任务报告所载 commit 为准） |
| 图纸 SHA | `drawing.ComputeHash()`（intake/scan 哈希同源） | 图纸字节级一致才可比；工作副本 `.working.dxf` 不算源 |
| `StoreySourceHash` | overlay / `storeys --json` 顶层 | SHA-256(`SheetId\|Name\|Number\|TitleAttributes…`) 排序行串小写 hex |
| `RoomSourceHash` | overlay `semantic.json` | 房间清单失效键；同图重扫不变 |
| `FactId` 集合 | describe Markdown 的 `[fact:…]` 引用 / 审计 facts 计数 | 重扫稳定（同输入同 Id）；集合逐元素比对 |
| 候选 `PolygonHash` 集合 | overlay `RoomCandidates[].PolygonHash` | 候选几何指纹；集合逐元素比对 |

比对前提：同 commit、同图纸字节、同确认状态（人工确认跨机不可迁移——确认记录在本机
overlay，换机后需重新 `confirm-storey`/`confirm-floors`，属预期而非回归）。

## 5. 诚实边界（不承诺什么，验收时按此预期）

**LLM 降级 reason 五值表**（R13：brief 四值 + 修复轮新增 `egress-blocked`；按五值验收）：

| reason | 触发 | 行为 |
|---|---|---|
| `no-provider` | 无 active profile / profile 不存在 / 无密钥 | 纯事实模板 |
| `egress-not-confirmed` | CloudAllowed 首次出境未给 `--confirm-egress` | 纯事实，**不发送** |
| `egress-blocked` | `local-only.txt` 或 LocalOnly+非 localhost（EgressPolicy 硬约束） | 纯事实，**不建 client 不发送**；`--confirm-egress` 亦不可绕开 |
| `llm-error` | 调用异常/超时 | 纯事实模板 |
| `validation-failed` | 事实校验不过（未引用 / 引用不存在 / 数字越界） | 纯事实模板，失败输出**不入** Markdown |

另有非降级标记：`--no-llm` → reason=`no-llm`（主动纯事实，不算降级）；LLM 改写成功 reason 为空、
mode=llm。**任何降级都是 facts 模式交付，不吞错、不假 llm。**

其余边界（逐条披露，均属设计现状非缺陷）：

- **无图例/图形语义识别**：不识别图例块、不做图形语义推断；楼层归属只来自图名/标题栏文本解析
  与人工确认。
- **无构件计数**：不数灯具/设备等构件（那是相邻切片语义面）；`ObstacleCount` 只是障碍几何计数。
- **无标题栏/无层号文本的幅面**：解析不出层号 → Floors 空 + `RequiresConfirmation`，进
  `UnassignedSheets`，**绝不猜**；`elec-tdbe-01` 即此口径标本。纯 DXF 夹具 TEXT 不进图名、
  幅面名恒 `(单幅面)` 同理。
- **`--floor` 形态限制**：只收**数值**（`--floor 3`）；`B1`/`屋面` 等非数值 label 不收（spec 文字
  写 `<label>`，实现按数值裁定，见任务报告）。地下室用负数：`--floor -1`；多层负区间用
  `--floors -3~-1`（负号保留，修后可用；可用写法全集见 §1 第 3 条）。
- **哈希分隔符歧义**（R10①）：`StoreySourceHash` 公式以 `|` 分隔，图名/属性值含 `|` 有碰撞歧义；
  仅用于失效检测、非安全用途，已知限制不修。
- **消失幅面残留行**（R10②）：重扫时若图纸删掉某幅面，其旧 StoreyRecord 不自动清理；不进事实
  （组装按当前 sheets 联查），但 `storeys` 列表可能残留幽灵行。
- **跨 DWG 聚合仅 schema**：`ProjectAggregate`/`ProjectAggregateStore` 只有记录+读写器
  （原子 tmp+Move），**无跑批命令**、无跨图汇总产物。
- **设计说明层数证据**：进 facts（`DesignNoteEvidence`）但当前**不渲染**进 Markdown 正文
  （只作 0.5 证据披露于 facts 层）。
- **默认 outPath 相对 CWD**：不带 `--out` 时落 `outputs/building-describe/`（相对路径，随运行
  目录漂移）；验收留证请显式 `--out`。
- **skip≠pass**：门禁中 Skipped 的真机/语料用例须逐条有原因，不得将 Skipped 报告为通过。

## 6. 真 LLM 留证（一次手动跑，不进门禁）

1. 配置 profile（`llm add` 落 `llm-profiles.json`）+ 密钥（`keys/` DPAPI 保护）。
2. 出境闸（复用 `EgressPolicy`，与 Agent/Repl/VisionScan 同源）：
   - LocalOnly profile 只许 localhost 端点；`.cadagent/local-only.txt` 存在 = 硬约束一切，
     即使 `--confirm-egress` 也被 `egress-blocked` 挡下（回归锁已钉）；
   - CloudAllowed profile **首次**出境必须显式 `--confirm-egress`（flag 即确认通道：持久化
     `cloud-consent.json` + 审计 `egress-consent{profile,endpoint}`）；未确认 →
     `egress-not-confirmed` 纯事实。
3. 手动跑一次（不带 `--no-llm`）：
   `building describe --drawing <dwg> --out <project>/outputs/building-describe/<name>.md
   --confirm-egress --profile <name>`。
4. 留证物（存 `outputs/building-describe/`）：Markdown 全文 + 审计 `building-described` 行
   （mode=llm、reason 空）+ `audit verify` 绿。核对 Markdown 逐层小节与 §3 模板同构、
   每条 bullet 带 `[fact:…]` 引用、数字不越界（校验器口径）。
5. 顺手验降级：同一命令去掉 `--confirm-egress`（或断网）→ 摘要行 `mode=facts reason=…` 按 §5
   五值对号入座；校验失败注入（假 client 测试口径）不在此手动范围。
6. **真 LLM 输出质量（主观）不进验收判据**；只验模式切换、降级留痕与校验闸。

## 7. 门禁（本协议的自动化部分）

- 全 sln `dotnet build` 0 错误 + 各测试项目 `dotnet test` 全绿，**连续两轮**数字一致
  （第二轮验确定性）；结果数字记入任务报告与 spec §14。
- 跳过用例逐条核原因（真机标本缺 → Skipped 如实报，不假装）。
- 真 LLM 不进门禁（§6 手动留证独立归档）。
