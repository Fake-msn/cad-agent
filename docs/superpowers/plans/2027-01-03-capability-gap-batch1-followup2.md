# 第一批整改跟进 2（G1–G2）：修完全部 deferred minor（第一批 15 条 + 跟进 10 条）

> **Spec:** `docs/superpowers/specs/2027-01-03-capability-gap-remediation-design-v2.md`（G6-1/G1-2）
> 目的：把 `progress.md` 的 `minor (deferred)` 行与两轮 followup 复审 N1–N6 / I-1..I-4 中**可修项**全部关闭；少数属「接受/已闭合/重复」的条目在账本标注「接受」。

## Global Constraints
- 不引入新依赖；`.cs`/`.md` LF；`git diff --check`；提交身份环境变量 Fake-msn；测试前台同步跑；**不派子代理**。
- 不改已定契约：像素预算 `DefaultMaxPixels=64_000_000`、`RenderPng` 原样透传 rect、退出码 0/2/1（仅补齐缺值与转发细节）。

## G1（代码 + 测试，一个提交）

**Core `src/CadAgent.Core/SheetExportPlanner.cs`**
1. Windows 保留设备名净化：`stem` 大小写不敏感等于 `CON/PRN/AUX/NUL/COM1..9/LPT1..9` 时改为 `stem + "_"`（如 `CON` → `CON_.png`）。
2. 补测试（既有 9 → 补到覆盖）：退化幅面的 NaN / ±Inf / 负宽 / `h<=0` 行；`Name` 回退（`Number=null`、`Name="平面:图"` → `平面_图.png`）；`AwayFromZero` 半值（如 w=2,h=1,widthPx=5 → heightPx=3）与 `heightPx<1` 抬为 1（如 w=100,h=1,widthPx=1 → 高 1）；保留名 `CON`（`Number="CON"` → `CON_.png`）。

**View `src/CadAgent.View/SheetExportMode.cs`**
3. `--width` / `--max-pixels`：① 旗标在末尾无值（`Array.IndexOf` 找到旗标但 `GetOption` 为 null）→ 用法错误 return 1；② 空串 → 用法错误 1；③ 用 `NumberStyles.None` 解析（拒绝 `+100` / 负号）。
4. `ex.Message` 为空时 stderr 用 `ex.GetType().Name` 兜底（不再空串）。
5. 类注释与 `RunWithSheets` 注释补齐：跳过契约（skipped JSON/stderr/exit 2）、`--max-pixels`、零幅面契约（已有则核对其已写全）。
6. 测试：zero-sheets（`RunWithSheets` 空列表 → 0、`skipped:[]`）；`--width` 空串/尾随无值 → 1；`--max-pixels` `+100`/空串 → 1；stderr 断言改为真实断言（跳过的 stderr 含 reason 关键字，不是恒真）。
7. `tests/CadAgent.View.Tests/SheetExportModeRealTests.cs`：去掉 `Skip.If(...)` 双保险（保留 attribute Skip；避免命中时报「失败」误导），报告/注释同步；高度期望表达式改为 `(int)Math.Round(widthPx * (h / w), MidpointRounding.AwayFromZero)` 与 Planner 同式；`Dispose` 清理 `catch { /* best-effort */ }` 注释即可。

**CLI `src/CadAgent.Cli/CommandRouter.Sheet.cs`**
8. `--width`/`--max-pixels`：旗标存在但无值 → 向 View 传空串（由 View 报用法错误）；`GetOption` 改为 `is { } v` 语义（不再 `Length>0` 静默忽略）。
9. 成功路径（exit 0）若 View stderr 非空 → 转发到 CLI stderr；退出码 2（或其它非 0）时**同时**写 View stdout（若有）到 CLI stdout（结构化 `skipped` 可见）并转发 stderr，返回原码。
10. `Process.Start` 包成中文异常消息（参考 `CommandRouter.cs:591-592` 先例），失败时 stderr 报原因并 return 1。
11. 未知 `sheet` 子命令：stderr 追加 `未知子命令: {sub}` 再给出用法并 return 1。
12. 测试补：exit 2 时 CLI stdout 含 View JSON 且返回 2；成功路径转发 stderr；未知子命令提示；flag 无值传空串（runner 断言参数）。

## G2（文档，同批提交或单独提交）
13. 历史 spec 更新引用的改名用例（找新名以 `tests/CadAgent.View.Tests/TchRenderItemsTests.cs` 为准）：
    - `docs/superpowers/specs/2026-12-31-tch-equipment-design.md:86`
    - `docs/superpowers/specs/2026-12-31-tch-patharray-blockinsert-design.md:101`
    - `docs/superpowers/specs/2026-12-31-tch-pipe-pipefitting-design.md:98`
14. 在 `docs/superpowers/specs/2027-01-03-capability-gap-remediation-design-v2.md` §3.1 G6-1 行补一句：跳过契约里 CLI exit 2 现已回写 View stdout JSON（结构化 `skipped` 在 CLI 边界可见）。

## 账本标注（控制器做，不属实现者）
- 已闭合/接受项：`MaxWidthPx` 曾无消费者（Task2 已消费）；Task4 Hatch 顺序注释（终审 M2 已补）；§3.1 表标题（终审 I2 已改）；F4 I-4 夹具镜像重复（计划允许，接受）；N2/N3 数值硬化（按现实现披露，接受）。
