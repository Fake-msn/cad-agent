# TCH_SPACE 全局配置 / 句柄流 / 孔拓扑守卫 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 解码 TDbConfig 全局配置、对齐解析 TCH_SPACE 硬指针句柄流、增加孔拓扑守卫，并修正真实标本房间文本为原生纯面积 + `m²` 行为。

**Architecture:** Core 新增全局配置解码器与句柄流读取器，`TchSpaceDecoder` 注入二者并修正文本公式与流计数；ACadSharp 捕获非图元对象与修正 R2010+ 句柄起点；Data 注入配置并持久化/渲染 `HatchLayer`。

**Tech Stack:** C# .NET 8, xUnit, ACadSharp fork, TchBitReader/TchPayloadCodec, Avalonia View。

**Spec:** `docs/superpowers/specs/2026-12-29-tch-space-config-handles-holes-design.md`

## Global Constraints

- 所有工作仅在 worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`（分支 `feat/tch-opening`）进行。
- 标本与 `outputs/` 不入库；不改 golden 数字；不伪造几何/文本；无法确定时 fail-closed。
- 提交仅本地，不 push/PR/合并（需用户逐次授权）；提交使用 Fake-msn 环境变量身份。
- 临时探针测试提交前删除；变更的 `.cs/.md` 统一 LF，`git diff --check` 通过。
- 所有用户可见回复用中文，给可执行动作与实测证据。

---

### Task 1: TDbConfig 全局配置解码

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchConfigDecoder.cs`
- Create: `tests/CadAgent.Core.Tests/Tarch/TchConfigDecoderTests.cs`

**Interfaces:**
- Produces: `TchGlobalConfig(int Version, int RoomDisplayFlag, int AreaPrecision)`、`TchGlobalConfig.Default = (0,1,2)`、`TchConfigDecoder.Decode(byte[]? main, byte[]? textStream) : TchGlobalConfig?`。

- [x] **Step 1:** 按 RE 布局构建合成配置流测试（v11 内联/文本流、v8、v4、非法版本/精度/截断）。
- [x] **Step 2:** 实现 `TchConfigDecoder.Decode`（版本 4..11、v<7 默认精度 2、精度 ≤8、文本流 UTF-16 / 内联 ANSI）。
- [x] **Step 3:** 运行 `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~TchConfigDecoderTests"`，6 例全过。

### Task 2: ACadSharp 非图元对象捕获与句柄起点修正

**Files:**
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/TchRawPayloadCapture.cs`
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DwgReader.cs`
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamReaders/DwgObjectReader.cs`

**Interfaces:**
- Produces: `TchRawPayloadCapture.Objects`/`AddObject`、`DwgReader.TchObjects`；R2010+ 图元 `HandleBytes` 起点为公共实体句柄消费后的位置。

- [x] **Step 1:** 增加非图元 TCH/TDB 对象捕获（raw/class/text/handle）并暴露 `DwgReader.TchObjects`。
- [x] **Step 2:** 修正 R2010+ 图元捕获 `hStart = _handlesReader.PositionInBits()` 有效时优先于 `_handleSectionOffset`。
- [x] **Step 3:** 用标本探针核对三标本配置与空间句柄字节，确认配置对象可被解码且空间句柄长度 9/27 字节。

### Task 3: 句柄流读取器与空间解码接入

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchHandleReader.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSpaceDecoder.cs`

**Interfaces:**
- Consumes: `TchRawPayload.HandleBytes`、`TchGlobalConfig?`。
- Produces: `TchSpaceDecoder.Decode(main, textStream, config = null, handleStream = null)`；`TchSpaceGeom` 增 `TextStyleHandle/HatchLayerHandle/AreaTextStyleHandle/AreaLayerHandle`。

- [x] **Step 1:** 实现 DWG 句柄引用读取（form/code/counter、大端句柄、越界/非法 fail-closed）。
- [x] **Step 2:** 在 legacy/stream 解析中按原生顺序消费字段 208、样式、软指针、填充图层、面积样式句柄；stream `tbf` 计数偏移 bit1 `n+5`/bit2 `n+3`。
- [x] **Step 3:** 接入全局配置决定 `DisplayFlag` 与 `AreaPrecision`；纯面积分支 `dy=-AreaDistRatio×areaHeight`。
- [x] **Step 4:** 运行 Core 空间解码测试 44 例全过（含新增 11 例）。

### Task 4: 孔拓扑守卫

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSpaceDecoder.cs`

- [x] **Step 1:** 实现 `HolesTopologyValid`：孔顶点严格在外环内、孔边不与外环/他孔相交、孔不重叠/包含，容差 `1e-9×maxAbs`。
- [x] **Step 2:** 新增越界/相切/相交/重叠/嵌套拒绝与合法离散双孔通过测试。
- [x] **Step 3:** 确认既有合法孔测试仍通过。

### Task 5: Data/View 配置注入与 HatchLayer 传播

**Files:**
- Modify: `src/CadAgent.Data/DrawingSession.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchGeomRecord.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayStore.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchSpaceSpecimenTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayDecoderTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`
- Modify: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

- [x] **Step 1:** `DrawingSession` 解码 `TCH_DBCONFIG` 并注入 overlay 解码；`TchOverlayDecoder` 传句柄流、解析 `HatchLayer`/`AreaLayer` 图层名。
- [x] **Step 2:** `TchGeomRecord`/`WallDto` 加性 `HatchLayer`，存储往返与旧侧车兼容测试。
- [x] **Step 3:** `TchRenderItems` Hatch 优先 `HatchLayer`。
- [x] **Step 4:** 更新标本测试为真实配置行为（arch-s1 10 条 `5.75m²`、arch-s3 128 条 `143.68m²`、句柄断言、elec-tdbe-01 配置断言）；新增合成配置 19 测试。
- [x] **Step 5:** 运行 Data/View 相关测试全过。

### Task 6: 文档、全量门禁与本地提交

**Files:**
- Create: `docs/superpowers/specs/2026-12-29-tch-space-config-handles-holes-design.md`
- Create: `docs/superpowers/plans/2026-12-29-tch-space-config-handles-holes.md`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`
- Modify: `docs/superpowers/specs/2026-12-29-tch-space-fields-design.md`

- [x] **Step 1:** 编写 Batch 19 spec/plan，父 spec 增 Batch 19 行，Batch 18 spec 标注真实配置修正。
- [x] **Step 2:** 删除临时探针测试；规范 LF；运行全量 `dotnet test CadAgent.sln -v minimal` 并记录结果到 spec closure。
- [x] **Step 3:** 核对 `git status`/`git diff --check` 后使用 Fake-msn 环境变量身份本地提交。
