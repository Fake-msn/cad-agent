# TCH_CURTAIN_WALL（Batch 16）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-28-tch-curtain-wall-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。
- 不改 `TchGeomService.DecodeFile`（保持 TCH_WALL-only，不扰动 dim-audit golden/CLI arch-info）。

### Task 1: RE 规格与标本取证
- [x] 反编译 `TDbCurtainWall::dwgInFields` @0x1c25ef30 / `TDbWall::dwgInFields` @0x1c1d6ce0（V10 `tch_kernal.arx`）。
- [x] 5 标本载荷探针：arch-s1 57（stream ver=10/ver18=0x11，壁 own=12/own18=0x11，幕墙 cOwn=3/cOwn18=0x11）、arch-s3 143（legacy ver=5/own=7/cOwn=2；141 模型+2 块 mode0），arch-s2/elec-01/elec-02 0；确认 flags/colV/colNum/bulge 分布与样本值。

### Task 2: Core 解码器
- [x] `TchWallGeomDecoder` 抽共享 `BuildCenterline`（墙输出不变）。
- [x] 新增 `src/CadAgent.Core/Cad/Tarch/TchCurtainWallDecoder.cs`（legacy own7..11 blob + stream own12；Curown 0..3；条件行列数组；centerline；fail-closed）。
- [x] 新增 `tests/CadAgent.Core.Tests/Tarch/TchCurtainWallDecoderTests.cs`（29 例）。

### Task 3: Overlay / 矩阵 / 侧车 / 渲染
- [x] `TchOverlay` 增 `CurtainWalls`（init 默认空 + `IsEmpty`）；`TchOverlayDecoder` 增 `TCH_CURTAIN_WALL` 分支 → 中心线开口折线入 `CurtainWalls`。
- [x] `TchOverlayStore` 加性 `curtainWalls`（复用 `WallDto`；缺省/null 兼容；坏元素 fail-closed）。
- [x] `TchSupportMatrix` 增 `TCH_CURTAIN_WALL` 登记（18→19）；`TchSessionSupportMatrix.For` 计入 `CurtainWalls`；`TchRenderItems.AddGeometry` 渲染 Walls+Openings+Columns+CurtainWalls。

### Task 4: Data / View 测试与夹具
- [x] `TchSyntheticPayloads.CurtainWallV5`；`TchOverlayDecoderTests` 4 例合成；`TchOverlayStoreTests` curtainWalls 往返/旧侧车/坏元素。
- [x] `TchCurtainWallSpecimenTests`：arch-s1 57/57、arch-s3 143/143、零分母 3 标本；样本行/分布断言。
- [x] `TchSessionSupportMatrixTests`（CurtainWall 独占点亮 + 墙/柱不放行）；`TchOverlaySourceRebuildTests`（arch-s1 缺 curtainWalls 重建 57 条）。
- [x] `TchSupportMatrixTests` 19 条；`TchRenderItemsTests` curtain wall 渲染；`TchSupportMatrixLightUpTests` elec-01 不变通过。

### Task 5: 文档与门禁
- [x] 新建本批 spec 与本计划；父 spec §2.2 回填 Batch 16 状态。
- [x] 全量门禁 `dotnet test CadAgent.sln -v minimal` 绿（5100/0/47）后回填 closure；临时探针删除；提交。
