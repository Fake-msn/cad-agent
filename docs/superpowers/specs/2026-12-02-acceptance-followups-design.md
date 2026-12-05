# 验收可信度后续补强设计（2026-12-02）

关联：`2026-11-30-cad-agent-acceptance-credibility-design.md`（已合并 PR#38 / main d484450）。

## 1. 目标

在不改变已合并验收契约的前提下，闭合三类遗留：

1. 真实标本与跨机复跑的可信度缺口；
2. 审查登记的生产/工具 Minor（安全优先）；
3. 环境排除项（真实 AutoCAD、云端视觉 E2E）的可复跑化。

非目标：块指纹再次改变算法口径；3D 模型图纸识别（本切片只针对 2D 建筑施工图/电气图）。

## 2. 现状事实

- 真实 Green：仅 `16#1116_t3_export.dwg`（2D 电气施工图）通过，`liveGreenExecuted=true`；`realCorpusExecuted=false`。
- 全 sln 双门禁 2835/0/1 ×2，排除 `Category=RequiresAutoCAD` 与 `RealVisionScanE2ETests`。
- 真实视觉 E2E 本机已真实通过（1m12s，云端 DashScope，需标本/profile/DPAPI 密钥）。
- 真实 AutoCAD 套件在本机自动化下可能卡在交互（NETLOAD/安全框）；`TRUSTEDPATHS` 已持久包含桥目录与 `C:\CadAgent\trusted-lisp`。

## 3. 设计决策

### 3.1 真实标本矩阵（由用户导出 T3）

选择原则：2D 电气施工图、图层体系覆盖照明/动力/弱电/消防、规模与版本有梯度；每份先从原生件“文件布图→图形导出→天正3文件”导出，不覆盖已有文件。

| 类别 | 建议 | 目的 |
|---|---|---|
| 基线 | 已通过的 16#1116_t3_export | 回归锚点 |
| 标准层照明平面 | 住宅标准层（中图幅） | 层规则/符号跨图复用 |
| 动力/插座平面 | 与基线不同楼层 | EQUIP/箱柜类覆盖 |
| 弱电/消防平面 | TEL/FAS 图层 | TEL_*/EQUIP-通讯/消防 |
| 大面积地下室电气 | 实体数与嵌套块最多的图 | 性能与代理块压力 |
| 旧版 T20 导出 | 同图旧版本导出件 | 版本兼容/指纹稳定性 |
| 负例（可选） | 配电系统图/非电气图 | 验证 fail-closed（预期 Green 闸不通过） |

验收判据：每份记录 intake 等级/census、块歧义数、Green 状态；`Pass` 与 `Fail` 都必须带原因；导出件不回写源目录。

### 3.2 环境排除项收口

- 云端视觉 E2E：本机已通过；门禁命令可去掉该排除，但 CI 仅限具备密钥/标本的 self-hosted。
- 真实 AutoCAD：仅在“交互式桌面 + 已信任桥路径”的机器纳入；若仍出现安全框，视为该机器不可自动化，保留人工执行入口并在报告中披露。
- CI 形态：hosted 仅跑 `dotnet test`（排除 RequiresAutoCAD）与 `smoke`；self-hosted 跑 corpus/green/vision；不上传任何 DWG/overlay/audit.db/报告。

### 3.3 Minor 修复分级

- P0（数据完整性/崩溃）：GreenRunner 决策 case 崩溃、裁定器阶段二审计异常部分写入、`acceptance-auto:` 前缀冒充。
- P1（诊断/契约）：指纹失败原因词表统一（TransformOverflow/预算）、AutoSeed evidence/class 校验、TRX 失败分支测试、Green 干净树正例与 cleanup 失败、MARKDOWN 渲染去重。
- P2（覆盖/性能）：深嵌套披露、Polyline3D/Dimension/3DFace 块级策略、逐符号哈希清单落盘、真实块 reason 词表同步。

## 4. 测试策略

- 每个修复遵循 TDD；P0 必须有“失败前可复现”的 RED。
- 新增真实标本以 skip-gated 用例 + CLI 手工证据双轨记录，不得把绝对路径写入仓库。
- 环境套件通过后，门禁命令才允许去掉对应排除；去掉前后各跑一次作为证据。

## 5. 风险

- 真实图纸多样性与导出质量不可控；负例必须保留，避免为了“全绿”放宽口径。
- 前缀冒充修复若改为结构化字段，会触及 `LayerMapping` 签名，需要兼容旧 overlay。
- 3D 相关图元只做投影级处理，不承诺 3D 模型语义。

## 追加更正（2026-12-05，PR #41 审查）

1. **零长度线兼容边界**：`BlockFingerprint` 将零长度线按无效图元剔除后，**含零长度线的块哈希会变化**，旧 `GeometryInference` 种子可能失效；无零长度线的块哈希逐位不变。此项为有意口径变更，不是静默漂移。
2. **Dropped 语义**：`DroppedNonFinite` / `NonFiniteOnly` 名称沿用历史，实际包含“非有限坐标 + 零长度线”；对外披露与审计文案按“剔除数/剔除后无剩余几何”理解。
3. **门禁口径统一**：以 `docs/verification/acceptance-credibility-protocol.md` §7 为准——本地门禁可去掉 `RealVisionScanE2ETests` 排除；`RequiresAutoCAD` 仅在已信任桥的本机/self-hosted 纳入；设计文档早期命令中的排除项仅为历史记录。
4. **非目标样本清单**：`地下室强电系统图_t3_export.dwg`、`地下室迅施系统图_t3_export.dwg` 仅保留 intake Green/census=0 证据，不要求 Green。
