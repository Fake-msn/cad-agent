# TCH_RECTSTAIR 分体栏杆补齐 Implementation Plan

**Spec:** `docs/superpowers/specs/2026-12-30-tch-rectstair-split-rail-design.md`
## Constraints
- worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`；标本/`outputs` 不入库；本地提交 Fake-msn 身份；LF。

### Task 1: connectRail=0 路径与输出
- [x] BuildHandrail 跟踪 path/path1/path2 三列表（按 ExplodeTo Append 归属）。
- [x] 拆分 EmitRail/EmitClipRail：connectRail=1 原行为；connectRail=0 分别裁剪输出 rail1/rail2，rail2 按 `kind!=0||sectPos>0` 条件。
- [x] flags bit17 可选；Core 新增 `Decode_ConnectRailDisabled_EmitsSeparateRails` 并更新 fail-closed（改用 double eva bit22）。
### Task 2: 门禁与提交
- [x] 全量门禁 5242 通过 / 0 失败 / 47 跳过；回填 closure；更新父 spec；`git diff --check` 后 Fake-msn 本地提交。
