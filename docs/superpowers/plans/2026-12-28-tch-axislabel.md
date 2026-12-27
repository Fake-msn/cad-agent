# TCH_AXIS_LABEL（Batch 11）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-28-tch-axislabel-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。

### Task 1: RE 规格与标本取证
- [x] 反编译 `TDbAxisLabelSet::dwgInFields` / `GetText` / `GetLabel` / `GetLabelCenter` / `GetAxis` / `GetLeaderLen`（V10 `tch_kernal.arx`）。
- [x] 5 标本载荷探针：arch-s1 20（V8 ver=10/own=7，53 标签）、arch-s3 2（legacy ver=5/own=4，21 标签），其余 0；确认字段表 1 项 type0 bool。

### Task 2: Core 解码器
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchAxisLabelDecoder.cs`（legacy own≤6 + V8/V10 own=7；标签项 flags/d0/可选 d1..d4 全解；轴段端点 + 全局字段；非有限/越界/截断 fail-closed）。
- [x] 新增 `tests/CadAgent.Core.Tests/Tarch/TchAxisLabelDecoderTests.cs`（13 例）。

### Task 3: Overlay / 矩阵 / 侧车 / 渲染
- [x] `TchOverlayDecoder` 新增 `TCH_AXIS_LABEL` 分支（顺序句柄 `handle/#2/...`）。
- [x] `TchSupportMatrix` 增登记项（12→13）；`TchSessionSupportMatrix` 自然覆盖；注释同步 `TchRenderItems`。

### Task 4: Data / View 测试与夹具
- [x] `TchSyntheticPayloads.AxisLabelV5`；`TchOverlayDecoderTests` 2 记录合成用例；`TchOverlayStoreTests` 17 条文本往返。
- [x] `TchAxisLabelSpecimenTests`：arch-s1 20/20（53 记录）、arch-s3 2/2（21 记录）；零分母 3 标本。
- [x] `TchSessionSupportMatrixTests`、`TchOverlaySourceRebuildTests`（arch-s3 缺失重建 21 条）。
- [x] `TchSupportMatrixTests` 13 条；`SupportMatrixNotesTests` 未点亮标注夹具改 `TCH_COORD`；`TchRenderItemsTests` AxisLabel 图元。

### Task 5: 文档与门禁
- [x] 新建本批 spec（字段序、简化披露、样本表）与本计划；父 spec §2.2 回填 Batch 11 状态。
- [x] 全量门禁 `dotnet test CadAgent.sln -v minimal` 绿（4906/0/47）；临时探针删除；提交。
