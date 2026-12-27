# TCH_DRAWINGINDEX（Batch 9）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-27-tch-drawingindex-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。

### Task 1: RE 规格与标本取证
- [x] 反编译 `TDbSymbDrawingIndex::dwgInFields` / `TDbSymbWithText::dwgInFields` / `GetText` / `ExplodeOrDraw2d` / 关键 getter（V10 `tch_kernal.arx`）。
- [x] 5 标本载荷探针：arch-s1 73（V8 加密流 ver=10/ownVer=3）、arch-s3 6（legacy ver=5/ownVer=2）、其余 0；确认 79/79 全字段解析与字段语义。

### Task 2: Core 解码器
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchDrawingIndexDecoder.cs`（legacy own≤2 + V8/V10 own=3；INDEX/DRAWING/SCALE 文本与简化锚点；非有限/越界/截断 fail-closed）。
- [x] 新增 `tests/CadAgent.Core.Tests/Tarch/TchDrawingIndexDecoderTests.cs`（14 例）。

### Task 3: Overlay / 矩阵 / 侧车 / 渲染
- [x] `TchOverlayDecoder` 新增 `TCH_DRAWINGINDEX` 分支（句柄角色后缀 `handle/#2/#3`）。
- [x] `TchSupportMatrix` 增 `TCH_DRAWINGINDEX` 登记项（10→11）；`TchSessionSupportMatrix` 自然覆盖。
- [x] 注释同步 `TchRenderItems`；View 复用文本通道。

### Task 4: Data / View 测试与夹具
- [x] `TchSyntheticPayloads.DrawingIndexV5`；`TchOverlayDecoderTests` 新用例；`TchOverlayStoreTests` 13 条文本往返。
- [x] `TchDrawingIndexSpecimenTests`：arch-s1 73/73（81 记录）、arch-s3 6/6（12 记录）、零分母 3 标本。
- [x] `TchSessionSupportMatrixTests`、`TchOverlaySourceRebuildTests`（arch-s1 缺失 DrawingIndex 源重建 81 条）。
- [x] `TchSupportMatrixTests` 11 条；`SupportMatrixNotesTests` 未点亮标注夹具改 `TCH_INDEXPOINTER`；`TchRenderItemsTests` DrawingIndex 图元。

### Task 5: 文档与门禁
- [x] 新建本批 spec（含 RE 字段序、简化披露、样本表）与本计划；父 spec §2.2 回填 Batch 9 状态。
- [x] 全量门禁 `dotnet test CadAgent.sln -v minimal` 绿（4864/0/47）；临时探针删除；提交。
