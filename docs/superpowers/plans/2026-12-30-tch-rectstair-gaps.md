# TCH_RECTSTAIR 缺口补齐 Implementation Plan

**Goal:** 补齐内部栏杆、ascent/alignment/非等长平台/第二跑剖切与 flags 允许位。

**Spec:** `docs/superpowers/specs/2026-12-30-tch-rectstair-gaps-design.md`

## Constraints
- worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`；标本/`outputs` 不入库；临时探针删除；`.cs/.md` LF；本地提交 Fake-msn 身份。

### Task 1: Core 缺口语义补齐
- [x] 扩展解析字段（d170/d218/d220/d1b0）并传入 Build。
- [x] 通用化 n1/n2、GetSlabSize 公式、GetSectStairPos/CalSectPos、child2DFlag/break、slab 6 节点轮廓。
- [x] 实现 BuildHandrail（local_418 路径 + Offset ±30 Miter + ClipPolylineAtLine + 连接线）。
### Task 2: 测试与接线
- [x] Core 新增加固测试（ascent/alignment/slab1!=slab2/handrail）；调整 fail-closed 用例。
- [x] Data 标本测试补 handrail 断言；overlay decoder 追加栏杆折线。
### Task 3: 全量门禁与本地提交
- [x] 全量门禁 5241 通过 / 0 失败 / 47 跳过；回填 closure；更新父 spec；`git diff --check` 后 Fake-msn 本地提交。
