# TCH_OPENING（Batch 14）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-28-tch-opening-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。
- 不改 `TchGeomService.DecodeFile`（保持 TCH_WALL-only，不扰动 dim-audit golden/CLI arch-info）。

### Task 1: RE 规格与标本取证
- [x] 反编译 `TDbOpening::dwgInFields` / `TOpeningData::GetOutlinePoly`（V10 `tch_kernal.arx` @0x1c2d94e0）。
- [x] 5 标本载荷探针：arch-s1 63（V8 ver=10/ver18=0x11）、arch-s3 265（legacy ver=5/own=4）、elec-01 20（legacy ver=6/own=5 内联 XDataMap），arch-s2/elec-02 0；确认 flag bit1=0、segCount=0、kind 仅 0/1/2；空间 344 模型 + 4 块内（arch-s3）。

### Task 2: Core 解码器
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchOpeningDecoder.cs`（legacy V5/V6 + V8/V10 加密流；轮廓 4 点闭合矩形；kind4/segCount!=0/未知字段/截断/非有限 fail-closed）。
- [x] 新增 `tests/CadAgent.Core.Tests/Tarch/TchOpeningDecoderTests.cs`（29 例）。

### Task 3: Overlay / 矩阵 / 侧车 / 渲染
- [x] `TchOverlay` 增 `Openings`（init 默认空 + `IsEmpty`）；`TchOverlayDecoder` 增 `TCH_OPENING` 分支 → 闭合折线入 `Openings`。
- [x] `TchOverlayStore` 加性 `openings`（复用 `WallDto`；缺省/null 兼容；坏元素 fail-closed；Handle/DxfClass 校验收紧 `IsNullOrWhiteSpace`）。
- [x] `TchSupportMatrix` 增 `TCH_OPENING` 登记（16→17）；`TchSessionSupportMatrix.For` 计入 `Openings`；`TchRenderItems` 抽 `AddGeometry` 渲染 `Walls`+`Openings`。

### Task 4: Data / View 测试与夹具
- [x] `TchSyntheticPayloads.OpeningV5`；`TchOverlayDecoderTests` 4 例合成；`TchOverlayStoreTests` openings 往返/旧侧车/坏元素。
- [x] `TchOpeningSpecimenTests`：arch-s1 63/63、arch-s3 265/265、elec-01 20/20、零分母 2 标本；3 标本样例行与轮廓断言。
- [x] `TchSessionSupportMatrixTests`（Opening 独占点亮；未点亮夹具 `TCH_EQUIPMENT`）；`TchOverlaySourceRebuildTests`（缺 openings 重建 20 条）。
- [x] `TchSupportMatrixTests` 17 条；`GateDetectorTests`/`UnparsedCensusTests`/`SupportMatrixNotesTests` 夹具迁至 `TCH_EQUIPMENT`；`TchRenderItemsTests` opening 渲染；`TchSupportMatrixLightUpTests` elec-01 176/29、折线 60、notes 含 `TCH_OPENING 20`。
- [x] 口径订正（Batch 21 起）：本 plan 早期记录写的是「未点亮夹具 `TCH_SLAB`」，但 slab 批次点亮后三处代码实际全部迁到 `TCH_EQUIPMENT`（`GateDetectorTests.cs:174,177`、`UnparsedCensusTests.cs:112,120`、`SupportMatrixNotesTests.cs:37`）。**Batch 21 起未点亮夹具统一为 `TCH_EQUIPMENT`。**

### Task 5: 文档与门禁
- [x] 新建本批 spec（字段序、轮廓公式、简化披露、样本表）与本计划；父 spec §2.2 回填 Batch 14 状态。
- [x] 全量门禁 `dotnet test CadAgent.sln -v minimal` 绿（5011/0/47）后回填 closure；临时探针删除；提交。
