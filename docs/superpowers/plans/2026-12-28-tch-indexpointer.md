# TCH_INDEXPOINTER（Batch 10）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-28-tch-indexpointer-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。

### Task 1: RE 规格与标本取证
- [x] 反编译 `TDbSymbIndexPointer::dwgInFields` / `GetText` / `GetTextBasePoint` / `GetIndexCenter` / 关键 getter（V10 `tch_kernal.arx`）。
- [x] 5 标本载荷探针：arch-s1 29（V8 ver=10/own=5）、arch-s3 45（legacy ver=5/own=3），其余 0；确认 TEntityFields 实测 2 项（type2 + type208）。

### Task 2: Core 解码器
- [x] `TchPayloadCodec.ReadEntityFields` 支持 type 208（`AcDbHardPointerId`，句柄流不占主/文本位）。
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchIndexPointerDecoder.cs`（legacy own≤4 + V8/V10 own=5；Up/Down + INDEX/DRAWING + 子索引对 + Text3；非有限/越界/截断 fail-closed）。
- [x] 新增 `tests/CadAgent.Core.Tests/Tarch/TchIndexPointerDecoderTests.cs`（13 例）。

### Task 3: Overlay / 矩阵 / 侧车 / 渲染
- [x] `TchOverlayDecoder` 新增 `TCH_INDEXPOINTER` 分支（顺序句柄 `handle/#2/...`）。
- [x] `TchSupportMatrix` 增登记项（11→12）；`TchSessionSupportMatrix` 自然覆盖；注释同步 `TchRenderItems`。

### Task 4: Data / View 测试与夹具
- [x] `TchSyntheticPayloads.IndexPointerV5`；`TchOverlayDecoderTests` 6 记录合成用例；`TchOverlayStoreTests` 15 条文本往返。
- [x] `TchIndexPointerSpecimenTests`：arch-s1 29/29（82 记录）、arch-s3 45/45（126 记录）；零分母 3 标本。
- [x] `TchSessionSupportMatrixTests`、`TchOverlaySourceRebuildTests`（arch-s3 缺失重建 126 条）。
- [x] `TchSupportMatrixTests` 12 条；`SupportMatrixNotesTests` 未点亮标注夹具改 `TCH_AXIS_LABEL`；`TchRenderItemsTests` IndexPointer 图元。

### Task 5: 文档与门禁
- [x] 新建本批 spec（字段序、简化披露、样本表）与本计划；父 spec §2.2 回填 Batch 10 状态。
- [x] 全量门禁 `dotnet test CadAgent.sln -v minimal` 绿（4885/0/47）；临时探针删除；提交。
