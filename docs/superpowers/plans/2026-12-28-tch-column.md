# TCH_COLUMN（Batch 15）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-28-tch-column-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。
- 不改 `TchGeomService.DecodeFile`（保持 TCH_WALL-only，不扰动 dim-audit golden/CLI arch-info）。

### Task 1: RE 规格与标本取证
- [x] 反编译 `TDbColumn::dwgInFields` @0x1c0f4710 / `TchExport2::ReadPoly2D` @0x1c4d76b0 / `TColumnData` getters（V10 `tch_kernal.arx`）。
- [x] 5 标本载荷探针：arch-s1 46（stream ver=10/ver18=0x11，own=8/own18=0x11）、arch-s3 214（legacy ver=5/own=6；9 模型+205 块内）、elec-01 18（legacy ver=6/own=6），arch-s2/elec-02 0；确认 flag=0、bulge=0、shape 仅 0/1、闭合恒 true。

### Task 2: Core 解码器
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchColumnDecoder.cs`（legacy own 4..6 + stream own 7..9；ReadPoly2D+buls 细分；fail-closed）。
- [x] 新增 `tests/CadAgent.Core.Tests/Tarch/TchColumnDecoderTests.cs`（28 例）。

### Task 3: Overlay / 矩阵 / 侧车 / 渲染
- [x] `TchOverlay` 增 `Columns`（init 默认空 + `IsEmpty`）；`TchOverlayDecoder` 增 `TCH_COLUMN` 分支 → 截面轮廓折线入 `Columns`。
- [x] `TchOverlayStore` 加性 `columns`（复用 `WallDto`；缺省/null 兼容；坏元素 fail-closed）。
- [x] `TchSupportMatrix` 增 `TCH_COLUMN` 登记（17→18）；`TchSessionSupportMatrix.For` 计入 `Columns`；`TchRenderItems.AddGeometry` 渲染 Walls+Openings+Columns。

### Task 4: Data / View 测试与夹具
- [x] `TchSyntheticPayloads.ColumnV5`；`TchOverlayDecoderTests` 3 例合成；`TchOverlayStoreTests` columns 往返/旧侧车/坏元素。
- [x] `TchColumnSpecimenTests`：arch-s1 46/46、arch-s3 214/214、elec-01 18/18、零分母 2 标本；3 标本样例行与轮廓断言。
- [x] `TchSessionSupportMatrixTests`（Column 独占点亮）；`TchOverlaySourceRebuildTests`（缺 columns 重建 18 条）。
- [x] `TchSupportMatrixTests` 18 条；`TchRenderItemsTests` column 渲染；`TchSupportMatrixLightUpTests` elec-01 194/11、折线 78、notes 含 `TCH_COLUMN 18`。

### Task 5: 文档与门禁
- [x] 新建本批 spec（字段序、轮廓语义、异常值披露、样本表）与本计划；父 spec §2.2 回填 Batch 15 状态。
- [x] 全量门禁 `dotnet test CadAgent.sln -v minimal` 绿（5054/0/47）后回填 closure；临时探针删除；提交。
