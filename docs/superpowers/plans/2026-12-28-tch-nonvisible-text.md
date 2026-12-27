# 非可见文本类 TCH_ERRORMSG + TCH_NORTHTHUMB（Batch 13）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-28-tch-nonvisible-text-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。

### Task 1: RE 规格与标本取证
- [x] 反编译 `TDbPromptMark::dwgInFields`（0x1c304380）与 `TDbSymbNorthThumb::dwgInFields`（0x1c379d50）。
- [x] 5 标本探针：ERRORMSG arch-s3 V5 own3 + elec-02 V6 流 own3（均文本 重合的墙体、块内）；NORTHTHUMB arch-s1 V8 流 own3 + arch-s3 legacy own1（文本串空）。

### Task 2: Core 解码器
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchPromptMarkDecoder.cs`（legacy own 2..3；V5 内联 / V6 流；fail-closed）。
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchNorthThumbDecoder.cs`（legacy own 1..2 + V8/V10 own=3）。
- [x] 新增 `tests/CadAgent.Core.Tests/Tarch/TchPromptMarkDecoderTests.cs` 与 `TchNorthThumbDecoderTests.cs`。

### Task 3: Overlay / 矩阵 / 渲染
- [x] `TchOverlayDecoder` 新分支：ERRORMSG 文本记录；NORTHTHUMB 空文本元数据记录（渲染跳过）。
- [x] `TchSupportMatrix` 增两项登记（14→16，全部纯标注白名单类点亮）；`TchSessionSupportMatrix` 自然覆盖；注释同步。

### Task 4: Data / View 测试与夹具
- [x] `TchSyntheticPayloads.PromptMarkV5` / `NorthThumbV5`；overlay 合成用例；store 21 文本往返（含空文本）。
- [x] `TchPromptMarkSpecimenTests`、`TchNorthThumbSpecimenTests`（含零分母标本）。
- [x] `TchSessionSupportMatrixTests`、`TchOverlaySourceRebuildTests`（arch-s3 缺失两类重建）；`TchSupportMatrixTests` 16 条。
- [x] `SupportMatrixNotesTests` 告警路径改用 `EmptySupportMatrix` / 仅 WALL 测试桩；`TchRenderItemsTests` ERRORMSG 渲染 + NORTHTHUMB 空文本跳过。

### Task 5: 文档与门禁
- [x] 新建 spec（字段序、披露、样本表）与本计划；父 spec §2.2 回填 Batch 13 状态。
- [x] 全量门禁 `dotnet test CadAgent.sln -v minimal` 绿（4966/0/47，含 PR #72 审查补强）；临时探针删除；提交。
