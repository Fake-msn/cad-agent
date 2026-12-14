# 验收/CI（切片 #3）设计

状态：已确认（§1 架构 / §2 错误处理与降级 / §3 测试与验收，2026-12-14 用户逐节拍板）。
范围：CI 链（PR 门禁 + 手动验收入口）+ CadAgent.Acceptance 回归复核与两新链扩展。真机协议批量执行另排。
上游：#2/#6/#1/#7 已合并 main（8684a67）。既有 `tools/CadAgent.Acceptance`（manifest create/verify、smoke/corpus/green、报告含 `includePaths=false` 脱敏、裁定器、TRX 汇总）。

## 0. 背景与目标

仓库无任何 `.github/workflows`（门禁全靠人工本地跑）；四切片合并后验收面未系统复核；#1 布灯与 #7 条款两条新链无验收用例。#3 目标：把「合并门禁」与「验收复核」变成可重复执行、可留证的流程，并让验收面覆盖四切片。现实约束：真实语料与图纸不在 git、部分测试仅 Windows、Zwcad live 需真机会话。

## 1. 已锁定决策

| 编号 | 决策 | 来源 |
|---|---|---|
| D3-1 | 范围＝CI 链 + 验收复核；**真机协议批量执行（#6/#1/#7 逐图表）另排**（需真实图纸在手） | 用户拍板 |
| D3-2 | CI 形态＝**PR/push 门禁 + `workflow_dispatch` 手动验收入口**；CI 只跑仓库内合成夹具口径（corpus/green 需真实语料，**不进 CI**） | 用户拍板 |
| D3-3 | 验收深度＝**回归 + 新功能扩展**：既有 smoke/corpus/green 三 profile 全跑，并给布灯链与条款链各补 smoke 级验收用例 | 用户拍板 |
| D3-4 | 语料/图纸**不上传、不入 git、不进 CI**；工作流 `permissions: contents: read`、无 secrets、无外呼 | 本切片纪律（沿既有约束） |

## 2. 不变量

1. **不放宽本机门禁迁就 CI**：CI filter 只允许排除已确认的环境性用例（Zwcad live 及实测确认的 COM live），每条排除在工作流注释写明理由；口径内失败必红。
2. **不伪造通过**：语料/manifest/真机会话缺失→如实非零退出或标注未执行，不造空 manifest、不伪造绿色。
3. **不改用例迁就通过**：失败用例如实入报告并走修复波；不删失败记录。
4. **脱敏**：报告与回填文档不含绝对路径/机名/用户名（`includePaths=false`）；报告落 `outputs/` 不入 git。
5. **零外泄**：CI 不上传语料/图纸/审计库；无 secrets；只读权限。
6. **不 kill 他方 CAD 会话**：green profile 未授权/无会话时跳过并记录（沿既有门禁纪律）。
7. **诚实未执行项**：真机协议批量执行不在本切片；corpus/green 以本机实跑为准（CI 无语料，不等价）。

## 3. 架构、组件与数据流

| 组件 | 位置 | 职责 |
|---|---|---|
| `ci.yml` | `.github/workflows/`（新建） | PR/push 门禁：`windows-latest`、.NET 8、`dotnet build` + `dotnet test --filter "FullyQualifiedName!~Zwcad"`（排 Zwcad live 环境性）；排除口径与理由写进注释；不跑 Acceptance、不上传产物 |
| `acceptance.yml` | 同上（新建） | `workflow_dispatch` 手动验收入口：同口径 build+test + `CadAgent.Acceptance run --profile smoke`；脱敏 `report.json/md` 上传为 workflow artifact；**不自动回填文档** |
| 口径校准 | 实测 + 协议文档 | 先在本机实跑 CI 拟定 filter 等价口径全绿；与全量门禁的数字差异如实记录；口径冻结进工作流注释 |
| 本机验收跑批 | `tools/CadAgent.Acceptance`（既有） | `manifest verify` + `run --profile smoke/corpus/green`；失败用例→如实记录+修复波 |
| 验收扩展用例 | `tools/CadAgent.Acceptance`（SmokeRunner/GreenRunner 现有注册面） | **布灯链**（propose→confirm→write，合成房间夹具；断言提案点数/写图 Insert 数/审计 kind）与**条款链**（clause index→verify，合成 extraction 夹具；断言条目数/逐字回指/核验态） |
| 报告回填 | `docs/verification/acceptance-3-protocol.md` | CI 等价口径实测、三 profile 数字、两新链结果、未执行项记录表 |

**数据流**：push/PR → `ci.yml`（build+测试口径）→ 红绿判 PR；手动触发 `acceptance.yml` → smoke → 脱敏 artifact；本机 → 三 profile 全跑 → `outputs/acceptance-3/`（不入 git）→ 人工核对 → 回填协议文档。

## 4. 错误处理与降级

| 情形 | 行为 |
|---|---|
| build 失败 | CI fail-fast（不跑测试），PR 红 |
| 口径内测试失败 | CI 红；不得用 filter 掩盖 |
| windows-latest 无 AutoCAD 致 COM live 用例非 skip 失败 | 口径校准实测判定；确属环境性则追加最小排除（`!~Live` 或按类）并注释，同时协议文档记录与本机门禁的差异 |
| Zwcad live | 环境性口径，CI 不跑不标红 |
| smoke 失败（acceptance.yml） | workflow 红 + 保留脱敏报告 artifact；人工核对后回填 |
| 报告脱敏 | 强制 `includePaths=false`；协议文档把「无绝对路径/机名/用户名」列为验收项，违反即不通过 |
| 本机语料/manifest 缺失 | 非零退出并明示缺失；不造空 manifest |
| green 需真机会话 | 未授权/无会话→跳过并如实记录；不 kill 他方会话 |
| CI 平台不可用 | 协议文档给出本地等价门禁命令序列（build + 同 filter 测试 + smoke）兜底，口径一致 |
| 工作流权限 | `permissions: contents: read`；无 secrets、无外呼、不上传语料；runner 路径属平台日志，不进报告 |

## 5. 测试与验收

本切片测试面＝资产判别力 + 口径实测：
- 两新链验收用例判别力用变异心算钉住（去掉规则唯一匹配/去掉 verify 回指→对应用例必红）。
- 工作流 YAML 语法校验（本机可用解析器/`actionlint`；未装则最小解析自检），防门禁文件本身写错。
- 口径校准：本机跑拟定 filter 等价口径必须全绿；差异如实记录。

验收：
- 本机三 profile 跑批完成，报告落 `outputs/acceptance-3/`（不入 git），失败用例如实入报告+修复波；
- 两新链用例在 smoke 报告中可见且通过；
- 报告与回填文档脱敏校验通过；
- `ci.yml` 在首个 PR 上真实触发并跑绿（合并流程中实测，记录结论）；`acceptance.yml` 手动触发跑绿且 artifact 可下载；
- 协议文档记录表回填（CI 等价口径实测、三 profile 数字、两新链结果、未执行项）。

诚实边界：真机协议批量执行不在本切片；corpus/green 以本机实跑为准（CI 无语料不等价）；Zwcad live 保持环境性；CI 首次实跑若暴露环境差异→如实记录并按 §4 调口径（不放宽本机门禁）。

## 6. 非目标（留后续）

- 真机协议批量执行（#6/#1/#7 逐图记录表回填，需真实图纸）。
- 语料/图纸上传或 CI 挂载真实语料（违反 D3-4）。
- 定时 nightly 工作流（本次未选）。
- 验收 CLI 的大规模重构（只加两条链用例，沿现有注册面）。
- 发布/打包流水线（无 secrets、无外呼前提下不做）。

## 7. 初始残余边界（实施后如实回填）

- CI 与本机门禁的覆盖差（被排除的环境性用例清单）以口径校准实测为准。
- corpus/green 结果不可在 CI 复现，属预期。
- 两新链为 smoke 级（合成夹具），不等价真机验收。

## 10. 实施回填（2026-12-14 实测）

- 提交链：T1 3dcc6e4+8d57ac2、T2 41aa95b、T3 a982a36+0b46bfe、T4 164dd88 + 本回填提交。
- CI 口径：冻结 filter 与排除清单见 docs/verification/acceptance-3-protocol.md §1（无语料态实跑 3263 通过/0 失败；有语料态复跑 3263 通过/0 失败）。
- 三 profile：见协议 §2（未执行项如实）。
- 两新链：见协议 §3（含变异自证）。
- 残余边界（与 §7 合并核对）：CI 与本机覆盖差仅为实测环境性项；corpus/green 不可在 CI 复现；两新链为 smoke 级合成夹具；RulePackageDataTests 类内 4 方法照常入 CI（裁定见协议 §1）；LastJson 共享 helper 重复（nit）；真机协议批量执行未做。
- 未执行项：真机协议批量执行；acceptance.yml 手动触发（workflow_dispatch 需工作流在默认分支，合并进 main 后执行 `gh workflow run acceptance.yml` 并回填协议 §4）。CI 首次实跑已完成：2026-12-14 PR#48 首跑 pass（run 49373399163）。
