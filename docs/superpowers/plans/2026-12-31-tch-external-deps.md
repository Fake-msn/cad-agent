# TCH 读写缺口闭环 · Task 10：文件外依赖披露收口 · 实施计划

**Goal:** 把 TCH 读侧「逆向也拿不到」的文件外依赖（运行期配置、文字渲染样式/视口、块表查询、运行期关联等）集中成披露表，并完成 `2026-12-31-tch-reverse-gap-inventory-design.md` 的收口更新。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-external-deps-design.md`

**约束**：仅文档；不改生产代码/测试；不写死任何数值；默认「不重建 = 披露」；`.md` 统一 LF；`git diff --check` 干净；提交身份 `Fake-msn`；不 push/PR/merge。

## Step 1: 盘点文件外依赖

- [x] 从既有 spec（rectstair-arrow / arrow / equipment / pipe-small-classes / pipe-pipefitting / patharray-blockinsert / handrail / linestair / space-config 等）汇总 E1–E11：`g_nArrowLen`/`g_nArrowWidth`（`LoadConfig @0x1c0384e0`）、文字渲染（`InitTextStyle`/世界视口/布局旋转）、`TchGlobalConfig` 未消费字段、运行期 `PScale`/`CustomPScaleFactor`、`TDbPsConfig`、全局开关、DWG 块表/块定义查询、运行期对象关联、图层/线型、3D。
- [x] 每项标注来源、影响类、当前处置（披露 / fail-closed / 1 点锚点）。

## Step 2: 写 external-deps spec

- [x] `docs/superpowers/specs/2026-12-31-tch-external-deps-design.md`：§2 披露表（E1–E11）；§3 可配置化设计选项（可空 `TchExternalContext` 插槽、默认 null = 披露、无写死数值、不伪造来源；明确无权威来源的项保持披露）；§5 披露检查表。

## Step 3: 更新父 spec（inventory closure）

- [x] §1.1：13 类标注已点亮 + Task/commit 映射（静态矩阵 24 → 37）。
- [x] §1.3：指向本 spec。
- [x] §4：任务 1–8 完成（含 commit），Task 9 延后（控制器裁决 R3，`feat/tch-writeback` 并行波未提交），Task 10 完成。
- [x] 新增 §5 closure：记录最终全量门禁数字（Task 8 修复后复跑）。

## Step 4: 全量门禁与收口

- [x] `dotnet test CadAgent.sln -v minimal`（长超时；worktree 已具备 `standards-src`、`outputs/specimens`、`outputs/spike-xindu` 夹具）；记录通过/失败/跳过写入两份 spec closure。
- [x] 校验：改动 `.md` 为 LF；`git diff --check` 干净。
- [x] 提交：`docs(tarch): external-dependency disclosures and reverse-gap inventory closure (Task 10)`（`GIT_AUTHOR_*`/`GIT_COMMITTER_*` 环境变量 `Fake-msn`，不改 git config）。
