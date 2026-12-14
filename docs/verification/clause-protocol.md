# 条款知识面真语料验收协议（切片 #7）

本协议用仓库现有 `standards-src/` 真语料复核条款索引与规则绑定的正确性；合成夹具是 CI 主闸口。

## 0. 前置
- 仓库根存在 `standards-src/`（`extraction-*.md` 已核验层 + `MinerU_*.json` 原始层）；说明书源（可选）放 `<project>/.cadagent/clauses-src/*.md`（人工锚点：`## <章节号> <标题>` + 正文开始前的 `<!-- page: N -->`）。
- 规则侧消费入口为 `check` / `run --skill` / `report`（共用 `LoadRuleSet`）；含 `clauseRef` 的规则须先建索引。

## 1. 命令清单
1. `cadagent clause index --project <project> [--standards <dir>]` —— 建索引（落 `<project>/.cadagent/clause-index.json`，先落盘后审计 `clause-index-built`；stdout 披露 entries/verified/raw/skipped/sources 与 `skip` 行）。
2. `cadagent clause search <query> --project <project> [--standard <key>] [--layer verified|raw|all] [--limit N] [--json]` —— 纯检索（`--limit 0` 表示不限；无命中 exit 2；索引未建/损坏/过期 exit 1 并提示重建）。
3. `cadagent clause show <clauseId> --project <project>` —— 单条详情（Text/Interpretation/Flags/页码/来源/核验态；歧义 Id 显式标注）。
4. `cadagent clause verify <clauseId> --project <project>` —— 机器核验（Id 自洽、Text 非空、已核验层 Text 须在源文件逐字出现）记 `clause-verified`。
5. `cadagent clause verify --rule <ruleId> --project <project> [--skill <dir>] [--allow-unverified]` —— 规则形态核验（绑定后 Source 实际值；legacy 规则核对手写摘录是否在已核验条款中逐字出现）。
6. 消费入口冒烟：`cadagent check --drawing <dwg> --project <project> --skill <pkg>`（含 clauseRef 的规则绑定成功即正常执行；仅原始层条款默认 exit 1 并指路 `--allow-unverified`）。

## 2. 真语料核对项（逐项记录）
| 项 | 期望 | 实测 |
|---|---|---|
| 已核验层条目数 | == extraction §3 规则条文清单表格行数（去重前） |  |
| 原始层条款数 | == MinerU JSON 中带条款号的 title 块数 |  |
| 抽查 5 条已核验 Text | 与 extraction 源文件逐字一致（`clause verify` 通过） |  |
| 标准身份 | 转换件无标准号时 `StandardVerification=external-corroborated/pending-original` 且 `IdentityPending` |  |
| 说明书样例 | 1 份人工锚点 md 可索引，页码正确 |  |
| 检索抽样 | 3 个查询的命中与排序（同分按 Id） |  |

## 3. 诚实边界（验收逐条核对）
- 原始层（Raw）**不可进引用链**；仅 `--allow-unverified` 放行时标 `pending-original` 并记 `clause-unverified-allowed`。
- `Interpretation`（机器可检解释）是解读，永不进 `Text`/`Excerpt`。
- 截断（…）标 `Truncated`、⚠ 标 `OcrSuspect`、表格/视觉依赖标 `TablePresent`（不可作几何依据）、同 Id 多条标 `Duplicate` 且引用拒载。
- 标准号身份阻塞：待原件确认的标准号不得当已核验。
- 已核验层覆盖窄（仅检查相关摘录）；说明书锚点依赖人工标注；BM25 对同义表述召回有限（嵌入留后续）。
- 无 ClauseRef 的 legacy 规则零成本：不需要索引，行为不变。

## 4. 留证
`clause index` stdout、`clause search --json` 原始输出、`clause verify` 报告、审计 `clause-*` 序列；报告不含绝对路径/机名/用户名。
