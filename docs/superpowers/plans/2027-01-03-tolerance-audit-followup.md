# 容差审计 spec 落地执行计划（W5 处置 + NEED-COMMENT 补注释 + W1–W4 补证据）

> **Spec:** `docs/superpowers/specs/2027-01-03-tolerance-literal-audit.md`（§4 处置列 / §6 安全改动协议 / §8 审查要求）
> **台账:** `docs/superpowers/audits/2027-01-03-tolerance-literals-ledger.md`（审计时点记录，不改）
> **原则（用户 2027-01-03）**：无依据断言/常量/静默跳过必查；证据到位前不动值；只做 spec 建议的处置。

## Global Constraints
- **不改任何容差值**（W1–W4 只补证据；NEED-COMMENT 只补注释）；不引入新依赖；`.cs`/`.md` LF；`git diff --check`。
- 提交身份用环境变量 Fake-msn；测试前台同步跑；**不派子代理**（实现/证据代理各司其职，由控制器派发）。
- 注释必须真实：不编造逆向地址/实测数字；确实无来源就直说「量级来自工程约定/估计」。

## Task T1：W5 处置（唯一真问题）

- 删除 `src/CadAgent.Core/Cad/ScaleContext.cs` 的 `PolygonBoundaryEps`（含 XML 注；全仓零调用、零测试＝死代码，且 `min(span×1e-5,1e-6)` 的「相对」分支在真实图纸 span>0.1 时永不生效、与注释契约不符）。
- 删除前核对：`PointsSpan`/`MinPositiveNormal` 仍被其它成员引用（不得连带删）；`grep -rn "PolygonBoundaryEps" src tests` 为空。
- 验证：`dotnet build src/CadAgent.Core/CadAgent.Core.csproj` + `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj` 全绿。
- 更新 `docs/superpowers/specs/2027-01-03-tolerance-literal-audit.md` §4 的 W5 行：处置后加「**已处置（2027-01-03）：删除死代码 `PolygonBoundaryEps`**；`RelationExtractor`/`RoomReconstructor` 仍各自用 `PointInPolygon`」。

## Task T2：NEED-COMMENT 8 行补依据注释（只改注释，不改行为/值）

逐处加一行依据注释（作用 / 量纲或单位 / 为何该量级；无上游来源如实写估计），保持该行字面量数值不变：
1. `src/CadAgent.Core/Cad/Tarch/TchLineStairDecoder.cs:652` `const double eps = 1e-7`
2. `src/CadAgent.Core/Cad/Tarch/TchSlabDecoder.cs:35` `NormalTolerance = 1e-9`
3. `src/CadAgent.Core/Cad/Tarch/TchWallGeomDecoder.cs:23` `BulgeEpsilon = 1e-12`
4. `src/CadAgent.Data/DimAudit/SceneBuilder.cs:33` `BulgeMinDeltaSq = 1e-18` 与 `:34` `ShallowChordSweepAbs = 1e-3`（两行各一行注）
5. `src/CadAgent.Data/Relations/RelationExtractor.cs:212` `const double eps = 1e-9`
6. `src/CadAgent.Core/Cad/DimAudit/DimAudit.cs:1190` `15.0` 与 `1e-3` 组合（`MmOrRelDiag(new PhysicalMm(15.0), 1e-3)`）
7. `src/CadAgent.Core/Cad/DimAudit/DimTextParse.cs:179` `total * 0.02 + 1e-6`
- 验证：受影响测试类（Core 全量即可，Data 定向 `SceneBuilder`/`RelationExtractor` 相关类名先查）绿。
- 更新 spec §4 NEED-COMMENT 行末尾加「**已补依据注释（2027-01-03）**」。

## Task T3：W1–W4 先补证据（只读量测/静态核查，不改值）

产出证据到 `outputs/tolerance-audit-evidence/report.md`（gitignored）；每项：方法、样本、数字、结论（是否支持改值/仍需什么）、残余不确定。探针若写成临时测试文件用完删除；脚本可留 `outputs/tolerance-audit-evidence/`。
- **W1**：绝对 1e-6（`TarchDerive:44`/`WallGeometryBuilder:32`/`ObstacleCollector:53`/`ManualRoomGeometry`）vs 派生 `max(1e-6, 量级×1e-12)`（`BlockFingerprint`/`PolygonNormalizer`）——先给**分叉条件**（坐标量级到多少派生>1e-6），再量测现有标本坐标量级（能便宜地读到即可：优先用已有产物/侧车/census/working dxf；不要把全量 DWG 解析搞成半天）判断现语料是否分叉。
- **W2**：`TchPointScan.cs:211,302`（1e-7）vs 同文件 `:326` 等 1e-6 同点判定——量测标本上「两阈值之间（1e-7 级通过但 1e-6 级判同）」的候选数/点对数差异（可得则给数；不可得给静态影响面+原因），结论「1e-7→1e-6 是否改变结果」。
- **W3**：`RoomReconstructor.cs:527` `Math.Round(x,6)`（节点代表点）——静态核查是否被跨模块与 `PolygonNormalizer`（ScaleContext 派生量子）比较/哈希；给出调用点证据与结论（现状有无跨模块比较）。
- **W4**：`DimAudit.cs:1148/1152/1156` 1e-6 整数倍推断——量测 decoded 测量值到 10/5/1 倍数的距离分布（样本可为 s1/s3；若解码耗时大，抽样并写明抽样口径与耗时）；结论：1e-6 是否稳健、改它是否必动 golden。
- **纪律**：证据不支持就不建议改值；本轮**零代码行为改动**（除 T1 删死代码、T2 注释）。

## Task T4：收口
- 用 T3 结论把 spec §4 的 W1–W4 行追加「证据（2027-01-03）：…结论…」；§7 更新边界（已处置项）。
- 全量门禁（控制器跑）：`dotnet test CadAgent.sln`（worktree 需带 specimens/spike-xindu 夹具）；记录数字。
- 提交：`fix(tolerance): W5 删除死代码 PolygonBoundaryEps + NEED-COMMENT 补依据注释 + W1–W4 证据` / `docs(spec): 容差审计跟进结论`。
