# TCH_RECTSTAIR 弧形平台补齐 Implementation Plan

**Spec:** `docs/superpowers/specs/2026-12-30-tch-rectstair-arcplatform-design.md`
## Constraints
- worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`；标本/`outputs` 不入库；本地提交 Fake-msn 身份；LF。

### Task 1: arcPlatform bulge 细分
- [x] 反汇编确认 arcPlatform Up 节点 bulge=π；allowedFlags 放开 bit3。
- [x] Build 平台轮廓 arc 时用 TchPointScan.TessellateOutline 细分并按面积定向；非 arc 保持原 4/6 节点。
- [x] Core 新增 arcPlatform 测试并保持既有 6 例通过。
### Task 2: 门禁与提交
- [x] 全量门禁 5243 通过 / 0 失败 / 47 跳过；回填 closure；更新父 spec；`git diff --check` 后 Fake-msn 本地提交。
