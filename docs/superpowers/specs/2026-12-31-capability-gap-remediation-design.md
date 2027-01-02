# 六项能力缺口与残差整改设计（2026-12-31）

> 状态：设计稿（只梳理与定案，不改代码）
> 定位：把 2026-12-31 六项能力盘点里的**缺口（未做）与残差（已披露未闭合）**逐项落到「影响评估 + 整改方案 + 验收口径」，作为后续切片/授权的母表。
> 依据（只引用、不改写）：`2026-12-26-tch-remaining-classes-design.md`、`2026-12-24-dim-audit-design.md`、`2026-12-30-tch-writeback-pipeline-design.md` §12–§15、`2026-12-26-view-support-matrix-lightup.md`（plan）、`2026-12-31-tch-*.md`（13 篇规格在 `feat/tch-rectstair` 未合 main）、`outputs/maiyulao-cad-v1170-MIT-取码清单.md`、`outputs/tch-writeback-acceptance/hazards/report.md`。

## 0 范围与口径

- **六项能力**：① 天正 TCH_ 二进制负载位级解码；② ScaleContext 尺度自适应容差体系；③ 写回保真门禁（writeback pipeline）；④ 假尺寸审计（dim_audit）；⑤ SHX 矢量字体解码（cad-shx）；⑥ 图框批量拆分 + 图签提取、符号算量、描边 OCR。
- **缺口** = 未实现；**残差** = 已实现但不完整/有边界，且已披露。
- **优先级**按「是否静默风险 / 是否阻断交付 / 触发面」排序，不按工作量。
- 本 spec 是**母表**：具体实施方案在各自独立 spec（见 §5 引用），此处只定影响与取舍建议。

## 1 逐项梳理（缺口 / 残差 / 影响 / 整改 / 验收）

### 1.1 天正 TCH_ 二进制负载位级解码

现状（main，tip `9825cfd`）：静态支持矩阵 **23 类**（`src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`；PR#73 合 `2be17d7`）。在途 `feat/tch-rectstair`（本地领先 main 27 提交，未推，PR#74 待授权）：矩阵 **37 类、未点亮类 0**，门禁 6008/0/47。

| 编号 | 缺口/残差 | 影响 | 整改方案（建议） | 验收口径 |
|---|---|---|---|---|
| G1-1 | `feat/tch-rectstair`（37 类）未合 main；13 篇 spec/plan 在该分支 | **中**：main 仍 23 类，用户仍见「未解析」警示；与写回合 main 并列 | 整支最终审查 → 用户授权后按既有流程 `--admin --squash` 合并 | main 矩阵 37 条；全量门禁 ≥6008/0/47；elec-01 支持/未解析按 LightUp 口径 |
| G1-2 | 1 点锚点类 View 不渲染（`PIPEFITTING`/`PIPEVALVE`/`FLANGE`/`EQUIPMENT`/`BLOCK_INSERT` 原生几何=点标记/块/焊缝） | **中**：视觉缺符号；锚点/文本已入场景，不误报 | 短期保持披露；中期与 G6-3 合并做符号化渲染（块/图例几何） | 若渲染，折线与 LightUp/SupportMatrix 计数同步 |
| G1-3 | 侧梁 bit20/21 无标本命中（仅合成+反编译覆盖） | **低**：有合成用例，无真实样本 | 得标本后补标本用例；否则维持披露 | 标本用例或 external-deps spec 披露 |
| G1-4 | 加密 `0x05` 墙 / `0x04` 洞口 fail-closed | **中**：旧版加密对象显示不完整；fail-closed 不误报 | 逆向成本高、ROI 低 → 维持 fail-closed + 显式披露 | 出现时如实报告（不静默） |
| G1-5 | 未列名 5 类（文档未列名）无解码器 | **低**：占比小 | 先做 census 确认类名，再决定是否立单 | census 输出类名清单 |
| G1-6 | Task9 写回缺口 → 写回切片承接；写回 P1 已合 main（`9825cfd`），但等长改写仅覆盖 `TCH_DIMENSION2` | **中**：可改写范围有限 | 写回 P2 起按类扩展（各自独立 spec，见写回 spec §4 不做项） | 按写回 spec §5 首期字段口径扩展并过门禁①②③ |

### 1.2 ScaleContext 尺度自适应容差体系

现状：已移植（MIT 源，`THIRD-PARTY-NOTICES.md`），`src/CadAgent.Core/Cad/ScaleContext.cs` 被 8 个源文件引用，接入 dim_audit 全链路 + SceneBuilder/BlockFingerprint/PolygonNormalizer；`RoundSig12` half-away 修正（`9bfed72`）。

| 编号 | 缺口/残差 | 影响 | 整改方案（建议） | 验收口径 |
|---|---|---|---|---|
| G2-1 | Core/Data/View 约 185 处绝对容差字面量（`1e-6/1e-9/1e-12`）——多数是位流结构比较/浮点并列裁决，**不应**替换；待审清单：`Affine`、`ManualRoomGeometry`、`SheetModel`、`NativeLive BboxTolerance` | **低–中**：在非 1 图纸单位的图纸上，几何/比例相关处可能错判；触面为缩放/单位异常图纸 | **已闭合（2026-12-31，P0 Task 5）**：四项逐一审结均判**不改**——`Affine.TryInvertLinear` 1e-12=无量纲矩阵秩判据；`ManualRoomGeometry` 1e-6=mm 契约（面积 `/1e6`、`PolygonNormalizer` 量化地板 1e-6）+用户 `tolerance` 参数主导；`SheetModel` 1e-12/1e-9=视高分母退化哨兵与弧度角；`NativeLive BboxTolerance` 1e-6=解析平移期望 vs 读回浮点残差比对（换尺度相对反放宽 fail-closed 守卫）。逐项性质/理由/锁定用例见 `2026-12-31-tolerance-audit-design.md` | 清单四项各有结论（改/不改+理由）；改处（0 项）等价性用例要求自动满足；不改代码/测试/golden → 全量门禁不变 |
| G2-2 | 未盘点区域：Cli/Vision 等模块未评估缩放依赖 | **低**（未证明有风险） | 以 grep 清单化 + 逐项标注判定，作为后续小切片 | 清单落盘 + 结论 |

### 1.3 写回保真门禁（writeback pipeline，自研非移植）

现状：已合 main（PR#75 → squash `9825cfd`，含 ISTQB 修复 `fc39470`；本地 main 同步 `a2efb91`）。能力：整文件重写、identity + 等长改写（`TCH_DIMENSION2`）、门禁① 载荷级、门禁② 文档级（实体直方图/句柄/文本/对象层/字段指纹/类号表）、写前闸（写侧丢弃闸 + 类号校验 + 双向载荷检查）、门禁③ 真机（含句柄抽样对账）、交付入口强制注入门禁③ + `allowRegisteredLoss` 显式确认、内容级只读护栏。真机 Verified 仅 s3 标本；全量 5461/0/49。

| 编号 | 缺口/残差 | 影响 | 整改方案（建议） | 验收口径 |
|---|---|---|---|---|
| G3-1 | 源类号 `<500` 或重复 → 写前闸 fail-closed（该类文件不可写回） | **低–中**：非法类表不写崩但写不了 | 维持 fail-closed + 披露；若遇真实文件再评估「最小重编号 + 载荷内嵌类号改写」（风险高，见写回 spec §14 方案 B） | 写前闸报错点名类号；不产出文件 |
| G3-2 | 读取后新增的 VisualStyle 无直通捕获 → 登记放行（进 `outcome.Dropped`，门禁② **按类型**豁免，混合场景可能掩盖其它 VisualStyle 丢失） | **低**：正常写回路径不会出现（读取即捕获） | **已闭合（2026-12-31，P0 Task 1）**：门禁② 豁免改为**句柄级**（仅豁免登记 drop 的 `Handle` + `CollateralHandles`，类型豁免恒空）；补混合场景测试（`TchRoundTripGateTests.EvaluateDocuments_HandleExemption_ExemptsOnlyDroppedHandle_NotWholeType`、`TchRoundTripGateObjectLayerTests.DocumentGateExemptions_HandleLevel_OnlyDroppedHandleAndCollateral_NotWholeType`） | 有捕获+无捕获混合时，捕获项丢失必被门禁② 抓到（用例已钉住） |
| G3-3 | 字段指纹只覆盖 `DimensionAssociation`；其余对象为「类型+句柄+名称」存在性对账 | **低**：其它类仍能写（写侧有实现），但字段级保真未验证 | 每启用一个写侧对象类型，附带指纹（复用 `fieldFingerprint` 扩展点） | 新启用类有指纹用例 + 门禁 strict 通过 |
| G3-4 | 门禁③ 句柄抽样上限 64（UnknownEntity 32 + 常规 32） | **低**：非全量逐句柄对账 | 按需上调上限或做分层抽样；成本换覆盖 | 抽样参数可调 + 对应单测 |
| G3-5 | 直通对象只补 `XDictionary` 入队；reactor 引用对象仍由各自 owner 写 | **低**：与本波前行为一致 | 维持；若出现 reactor 归属孤儿再补 | 无新增静默丢失（门禁② 兜底） |
| G3-6 | elec-tdbe-01/02 重复句柄 `Material` 写崩（写中 fail-closed） | **中**：2/4 标本不可写回 | **根因已定位（2026-12-31，P1 Task 1，零行为变更）**：两标本均归 **(b) 写侧多路径入队**——读侧**零**条 `Repeated handle found` 告警（文件本身无重复句柄定义），同一 `Material` 实例被**两个不同字典**同时作为条目引用（elec01 `0x166`：`writeDictionary(owner=0x15D)` + `writeDictionary(owner=0x118C5)`；elec02 `0x211A7`：`writeDictionary(owner=0xD)` + `writeDictionary(owner=0x70F56)`），写侧 `enqueueValidObject` 按条目入队且 5 处入队路径互不去重 → `registerObject` 的 `Map.Add` 抛重复键。诊断通道已落地：`TchWritebackService.diagnoseDuplicateHandle` 把读侧告警与写侧 `TCH-DUP-ENQUEUE`/`TCH-DUP-REGISTER` 通知折成 `outcome.Notes` 里可区分的「根因(a) 文件本身重复」/「根因(b) 写侧多路径入队」（各带十六进制句柄、类型全名、入队来源），两侧无证据时显式「根因未判定」。**复审修正（2026-12-31）**：(a) 判据收紧为「本次写崩句柄是读侧为被降级重复句柄对象重新分配的句柄」（读侧 `CadDocumentBuilder` 补丁在 `createMissingHandles` 里 notify `TCH-READ-DEGRADED duplicate=… new=… type=…`）——真实管线里被降级对象的句柄必被清零并重新分配，故「写崩句柄 == 告警句柄」不是可达的 (a) 判据；证据不足一律保留「根因未判定」第三态，同句柄读侧与写侧证据必须同时进 Notes（不得静默丢弃任一侧）；外层兜底 catch 只在「异常消息点名重复句柄 且 读/写侧确有重复证据」时才挂 Notes。写崩仍 fail-closed、Reason 逐字不变、不产出文件。**闭合（2026-12-31，P1 Task 2，条件性最小去重）**：写侧 `enqueueValidObject` 按句柄去重——**同一实例**经多条入队路径可达时只入队一次并 notify `TCH-DUP-ENQUEUE-SKIP`（可观察，成功路径也进 `outcome.Notes`，不静默丢对象）；**同句柄的不同实例不去重**（那是文件本身重复句柄在写侧的表现，继续由 `registerObject` 的 `Map.Add` fail-closed）；新增**读侧重复句柄闸** `TchWritebackService.RejectOnReadSideDuplicates`——读侧出现 `Repeated handle found` / `TCH-READ-DEGRADED` 即 fail-closed 且不产出文件（去重不得放行文件本身重复句柄）；去重后两标本 identity 往返均可写回：elec01 written 205/expected 205、elec02 342/342，门禁①②通过；`writeRawObjectData` 的既有重复守卫语义不变 | 两标本 identity 往返 `written == expected` 且过门禁①②（证据 `outputs/tch-writeback-acceptance/gate0/dup-handle-diagnosis-elec01.txt`、`-elec02.txt`）；去重事件进 Notes（点名句柄/类型/两次来源）；文件本身重复句柄仍 fail-closed 且不产出文件；s1/s3 identity 数字不变 |
| G3-7 | extra-notext（AC1018）含 `TableEntity=8` 被写侧丢 → 写前闸 HardReject（该类图不可写回） | **中**：AC1018 含 TableEntity 图不可写回（**未修**，维持 fail-closed） | **定案（2026-12-31，P1 Task 3）：选项 b——明确不支持 + fail-closed（不做选项 a）**。定案理由：写侧 pre-R2010 分支直接 `throw new NotImplementedException()`（`DwgObjectWriter.Entities.cs:2841`，分支范围 `:2753-2842`）；现有 `writeTableCell`（`:2535-2602`）是 R2010+ 单元格式，与读侧 AC1018 单元布局**不同构**；`HasLinkedData` 亦直接 throw（`:2553-2565`）；读侧 overrides 仍有 TODO（`DwgObjectReader.Entities.cs:1079`）；且 AC1018 文本保真本就未判定（写回 spec `:259`/`:281`）。**不做选项 a 的成本论证**：补写侧＝新增三段（表头/逐格/overrides）写实现 + 真实 AC1018 TableEntity 往返 + 门禁②直方图 + 真机门③，成本与保真风险远高于收益。**不需要 `KeepUnknownEntities`**（TableEntity 已物化为已知实体）。判定语义不变（`DwgWriteDropPolicy.cs:86-88`），只补写前闸文案透传（每项附带写侧丢弃判定的 reason，点名类型 + 句柄 + 版本门槛「需 AC1024+」） | b（已落地）：含该类图 `Ok=false`、报错点名 TableEntity + 句柄 + 版本门槛、**不产出文件**；纯函数版本边界正负成对（AC1018/AC1021 → `Unsupported`；AC1024/AC1027 → `None`）；负向已隔离分支（拒绝来自写侧丢弃闸，非读侧重复句柄闸/双向载荷闸/类号闸）。**含 TableEntity 的 AC1018 图仍不可写回（保留披露，不得写成已修）** |
| G3-8 | 表条目丢弃分支当前不可达 / notext `Layer −1` 根因未定位（现由门禁② 兜住） | **低** | 维持门禁② 兜底；若有真实触发再深挖 | 不出现无门禁兜底的静默丢失 |
| G3-9 | 对象枚举基于 `_cadObjects`（无注册表遗漏兜底） | **低** | 视需要补显式表枚举兜底（成本中） | 枚举与表对比无遗漏 |
| G3-10 | Shape 未在含 Shape 的真实标本验证（本语料 0 个） | **低** | 得标本后补测；否则披露 | 标本用例或披露 |
| G3-11 | 门禁③ 真机 Verified 仅 s3 标本有证据 | **中**：交付门证据只覆盖一个标本/一种版本（AC1018） | **已闭合（2027-01-01 12:58Z，T8 回填；harness 就绪 + 真机取证通过）**：新增 s1（AC1027）交付取证用例 `TchLiveVerifierRealAutoCadTests.Deliver_ArchS1_WriteForDelivery_LiveGate_ArchivesEvidence`——走交付入口 `WriteForDelivery(source, output, plans: null, liveVerify: TchLiveVerifier.Gate(deadline), allowRegisteredLoss: false)`（既有 s3 真机用例只跑 `WriteIdentity`，不覆盖交付入口），deadline 沿用既有 s3 口径（3 分钟），证据（报告 + 产物 dwg）落 `outputs/tch-writeback-acceptance/live-s1/`（`outputs/` gitignored）。**默认 Skip**：须同时给 `CADAGENT_RUNTIME=acad` 与本 harness 显式开关 `CADAGENT_LIVE_S1_DELIVERY=1`，两门都在任何 CAD 触碰（`AcadProbe`/`AcadRuntime`）之前判定（授权判定 `TchLiveS1DeliveryEvidence.IsAuthorized()` 已由 `TchLiveS1DeliveryEvidenceTests` 四组合钉住：未授权不创建证据目录、不产出/改写报告、不求值 `AcadProbe`）；harness 另含**既有 AutoCAD 实例前置拒绝**（只读进程枚举；检出即落「未取证」并 Skip）与**异常路径取证**（交付调用抛异常仍落异常原文报告并处置半截产物）；证据先落盘再断言，Blocked/未取证一律落原文，结论只由实际信号推出（`Ok` + `LiveGate=Verified` + 判定 `Verified && !Blocked` 三者同时成立才写「通过」，未验证不得写成通过）。非真机路径已钉住（零 COM）：s1 未注入 `liveVerify` → `LiveGate=Rejected` 且不产出文件；注入假会话（我方读侧取真实文件基线）→ s1 真能走到门禁③ 判定并放行（`written 2287 / expected 2287` 已由 `WriteForDelivery_ArchS1_FakeLiveSession_PinsDocumentedTchCounts` 钉住，0/0 回归不再漏检；`Dropped` 空、三判据各留观测证据），负向（假会话计数不符）由门禁③ 阻断且隔离分支成立（Reason 不含写前闸/读侧重复句柄闸/门禁①② 标记）。**真机取证已于 2027-01-01 12:58Z 通过**（HEAD `dd7142f`；三门 env `CADAGENT_LIVE_LANE=1` + `CADAGENT_RUNTIME=acad` + `CADAGENT_LIVE_S1_DELIVERY=1`；跑前/跑后 `acad=0 ZWCAD=0`；kill 门全程未设；此前的真机阻塞链＝文案把配置上界当已等时长→探针 Quit 忙拒绝无重试→等待返回后立即扫描的 ~0.5s 退出竞态，已由 `8d21c63`/`dd7142f` 修复叠代） | **已闭合（s1+s3 双标本）**：`取证结论：通过（门禁③ 三判据全过）`；`Ok=True`、`LiveGate=Verified`、`TchWritten/TchExpected=2287/2287`、`Dropped=0`；门禁③ `Verified=True`、`Blocked=False`、`EntityCount=6628`（文件基线 6628/未知图元 TCH 2177；修复框探针 有效观测 61/61 轮；真机计数 6628；句柄抽样对账 64/64）；产物 `outputs/tch-writeback-acceptance/live-s1/live-delivered-s1.dwg`（2,886,999 字节）；证据 `live-evidence/s1-fix4-20270101T125825Z-report.md`、`outputs/gate-p1-t10-s1-fix4.log`；**标本缺席按 Skip（M51）** |
| G3-12 | 写回 P2–P5 切片未做（flags 条件段 / CLI PlanPreview 接线 / 布局视口 / 可编辑字段范围） | **中**（范围外，各自独立 spec） | 按写回 spec §0 的边界，不在 P1 内做；按需立 spec | — |

### 1.4 假尺寸审计（dim_audit）

现状：已完成并合入 main（#63 `cecff8f`；后续 #65/#66 golden 重生成）。golden：s1 1746 段/锚 0/链 128、s3 903/903/锚 0/链 0、elec01 25/25/锚 0/链 0、elec02 428/0/锚 1/链 30。

| 编号 | 缺口/残差 | 影响 | 整改方案（建议） | 验收口径 |
|---|---|---|---|---|
| G4-1 | main 上 `ff7cf14` 的「tarchDimension2 全 0」是另一窗口路线史存档，未按用户口径改写为「路线史 + 指向 #65 closure」 | **低**（文档一致性，不涉代码） | **已闭合（2026-12-31，P0 Task 3）**：docs-only 改写 `docs/superpowers/specs/2026-12-24-dim-audit-design.md` §3.3/§5.2/§6-T2/§7 与 `docs/superpowers/plans/2026-12-24-dim-audit.md` R-13/T8 的 T8 全 0 段为「路线史存档 + 指向 §3.3.1 `#65` closure」（历史数字原样保留、不删史）；不改代码/语义 | diff 仅文档；不改任何断言与 golden |

### 1.5 SHX 矢量字体解码（cad-shx）

现状：**未移植**。只有字体前置门（`DeepReadPreflight`/`DeepReadPolicy` 的 SHX 检查）+ AutoCAD 桥 + 字体替代映射（缺大字体→HZTXT、西文→simplex，8 项缺口已按此收口）。`shx_font.rs`（2333 行）未取，且 v12 已删档迁 AGPL，**v11.7.0 是唯一 MIT 版**。

| 编号 | 缺口/残差 | 影响 | 整改方案（建议） | 验收口径 |
|---|---|---|---|---|
| G5-1 | 未移植 `shx_font.rs`（离线渲染/量字高不可用） | **中–高**（仅当脱离 AutoCAD 离线渲染/量字高时）；AutoCAD 桥在时低 | 有离线需求再立独立 spec：只从 v11.7.0 worktree 取码 + `THIRD-PARTY-NOTICES` 条目 | 字形对比 golden；内容抽取不受影响 |
| G5-2 | 字体目录发现不全（缺 `C:\Tangent\TElecT20V5\sys` 与 `…\AutoCAD 2014\UserDataCache\Support`；需 `CADAGENT_FONT_PATHS` 补） | **中**：字体门误报缺、深读被关停 | 补 `DeepReadPreflight` 的搜索路径（含天正 SYS 与 UserDataCache），并保留 `CADAGENT_FONT_PATHS` 覆盖（**已闭合**，2026-12-31） | 5 标本字体门缺报减少；深读不再因缺字体被关 |

**G5-2 收口口径（2026-12-31）**：`FontSearchDirectories` 在原有源（图纸目录 → Windows Fonts → `<INSTALLDIR>\Fonts`）之后、`CADAGENT_FONT_PATHS` 之前新增两类发现（存在才加、确定性顺序、大小写不敏感去重、任何异常不抛）：
- 天正 SYS：`<root>\*\sys*`（`DiscoverTangentSysDirs`，根 = `C:\Tangent` + `CADAGENT_TANGENT_ROOTS` 追加；如 `TElecT20V5\sys`、`TArchT20V10\sys24x64`）；
- AutoCAD UserDataCache/漫游 Support：注册表 `INSTALLDIR` 下 `<INSTALLDIR>\UserDataCache\Support` + `%APPDATA%\Autodesk\AutoCAD <ver>\<release>[\<lang>]\Support`（`DiscoverUserDataCacheSupportDirs`）。
既有 `InstalledFontDirs` seam 保留；新增测试 seam `TangentFontRoots` / `UserDataCacheFontDirs`。钉住在 `tests/CadAgent.Cli.Tests/DeepReadPreflightTests.cs`。缺字体提示文案同步列出新来源。
| G5-3 | 8 项字体缺口靠替代映射（内容零影响、字形替代） | **低**（已披露） | 维持替代 + 披露；新缺字体按同规则 | 披露在字体门输出 |

### 1.6 图框批量拆分 + 图签提取、符号算量、描边 OCR

现状：已有 `SheetRegistryBuilder`（图框登记）、`SheetTiler`（幅面瓦片：图签瓦+密度格网）、`VisionReader`/`VisionCrossChecker`/`VisionScanMode`（VLM 视觉读图）、`BlockSymbolMatcher`/`BlockFingerprint`（符号匹配）、`LegendAccountingExtractor`（图例对账，按图签区 bbox）、`ArchRules` 的 `TitleBlock` 路由层。

| 编号 | 缺口/残差 | 影响 | 整改方案（建议） | 验收口径 |
|---|---|---|---|---|
| G6-1 | **批量拆分导出 ✗**（`SheetTiler` 是读图瓦片，不是拆分导出；且导出源 working DXF 已丢 TCH 对象，export 不可直接接线） | **高**（用户点名缺口） | 分两步：① 先做「出图版」拆分（PDF/图片单页，复用渲染管线，低风险）；② DWG 级拆分待写回 P4（布局视口/实体重归属）后基于**源 DWG 读+写回**做 | ①：拆出 N 页与图框一一对应；②：TCH 对象守恒过写回门禁①②③ |
| G6-2 | **图签结构化字段提取（2026-12-31 已实现；2027-01-01 复审修复 I1–I5）**：`TitleBlockExtractor` 产出每模型幅面 `TitleBlockFields`（图名/图号/比例/日期/责任者，缺＝空串 + 进 `Missing`）+ 每字段来源标记 + 歧义/无区域证据/拼接披露 Notes | **中**（下游缺结构化图签字段） | 来源优先级写死：① 图框属性（**直读图框 `Insert.Attributes`**，保留重复 Tag；仅在找不到 Insert 时回退 `SheetRecord.TitleAttributes`——后者是同 Tag 后值覆盖字典，只看它会静默丢值且「槽位号重复」守卫永不可达）→ ② TCH overlay 文本（**只取 `TCH_DRAWINGNAME`** 且落点须经 `SheetIdForPoint` **归属本幅**；标本实测 `TCH_DRAWINGINDEX` 是索引符号、位置在图幅体内/图框外且 `DrawingLabel` 是**被索引图号**而非本图图号，故不消费，否则会造数）→ ③ 图签区域内「标签 → 同行右侧最近非标签值」邻接（候选文本须 `WalkedEntity.SheetId` 归属本幅）。**属性键后缀三分**：`_数字` 分隔槽位（`图名_001..004`，标本实测=同一图名的换行续行）→ 槽位号互异时按槽位号升序无分隔符拼接且**拼接事实必进 Notes（写明由 N 个槽位拼成）**；裸数字序号（`项目负责人2`/`专业负责人3`，标本 arch-s1 实测是**不同的人**）与无后缀键**绝不合并**——与分隔槽位混存或槽位号重复即**歧义 fail-closed**（写 Notes，不落下一来源）。**诚实边界**：分隔槽位拼接是**模板约定、无内容佐证**（`TitleAttributes` 无几何，无法核验「词中断开」），若模板把两个不同字符串放进 `_001`/`_002` 仍会误拼——该事实由 Notes 披露。**窗口启发式（自建）**：区域 R = 图框右下角窗口 W ∩ titleBlock 路由层实体簇 C 的 bbox，W = x∈[MaxX−0.5·框宽, MaxX]、y∈[MinY, MinY+0.35·框高]，C = 归属本幅面、路由到 `TitleBlock`、**非整框尺度**（世界 bbox 覆盖整框宽或整框高，闭区间覆盖、无魔法容差）、至少一个世界点落在 W 内的实体；标本 arch-s1 E03 实测图签簇 fx∈[0.893,1.000]、字段标签带 fy∈[0.022,0.312]。**边界（失效即 fail-closed，不猜）**：① 图框旋转/镜像时图签不在世界右下角（arch-s1 幅面 P04 实测在左下）→ R 落空/错位，overlay 与邻接两路不产出，只剩属性路；② titleBlock 层同时承载**整框边线**时整框尺度实体被排除出 C → R **不**退化为 W；排除后 C 空即无区域证据（真 fail-closed）；③ W 只覆盖框高下 35%，更高的图签表取不到；④ C 为空 → 无区域证据，overlay 与邻接整体不产出；⑤ 邻接只认同行右侧（|Δy| ≤ 1.0×max 字高，任一字高 ≤0 不判）；⑥ 布局视口幅面跳过并进 Warnings；⑦ overlay/邻接的落点归属别幅或归属不明（点在所有图框外）→ fail-closed，不归属本幅（写 Notes 披露）。标签词典/占位符排除口径借 maiyulao v11.7.0（MIT）`domains/titleblock.rs`，见 `THIRD-PARTY-NOTICES.md` | 合成判别力用例（缺字段空串+Missing / 图名移出窗口不产出（隔离分支）/ 图名-图号按标签区分不互顶）红→绿；复审补强：两图框夹具（邻近图框的邻接值/overlay 文本落进本幅区域不得被吞）、titleBlock 层承载整框边线（整框尺度实体排除后 fail-closed / 真实簇仍收紧区域 / 簇内仍产出）、裸数字序号兄弟键不合并（歧义 fail-closed + Note）、多槽位拼接披露 Note、重复 Tag 属性歧义 fail-closed + Note；5 标本字面值对照（arch-s1 16 幅面、arch-s2、arch-s3 7 幅面、elec-01/02 无图框五字段全缺）全绿；标本比例属性恒空且无图签区 overlay 证据 → 如实空串 + Missing（不臆造） |
| G6-3 | **符号算量子集（2026-12-31 已实现；自研，未取 v11.7.0 代码）**：新增 `src/CadAgent.Data/Semantic/InvariantSymbolFingerprint.cs`（旋转/镜像/均匀缩放不变指纹；**不改** `BlockFingerprint` 既有哈希与归一化）与 `src/CadAgent.Data/Semantic/SymbolTakeoff.cs`（模板匹配 + 竞争分配去重 + 计数/差异披露），`BlockSymbolMatcher.CollectSymbolInstances` 加性桥接（三级判定语义不变）。**只做 v11.7.0 `symbol_takeoff.rs`（1265 行）的 Pass2（不变匹配 + 竞争分配，源 `:762`）；Pass1（表结构图例提取 `:703`）与 Pass3（0 层聚类 `:864`）本批不做** | **中**（算量/审计业务价值高） | **子集闭合 + 不整移植理由**：整移植需连带 `symbol_match.rs`（1492 行，依赖 `rich_ir` + `render::load_cached_doc`）、`dimensions_scale`(GridTableItem)、`scene_ir`、`cad_plugin_api`(RulePack)、rstar RTree（`symbol_takeoff.rs:21-28`）——约 2757 行 + 4 个未移植依赖；而现有 `BlockFingerprint.RawGeometry` 已能给线/圆/弧输入。**不取 v12+（AGPL）任何代码。** 口径：不变距离＝**切比雪夫**（全部不变量分量的最大差：逐图元特征元组 + 关键点两两距离升序多重集），阈值复用 `BlockFingerprint.NearThreshold`=0.15（不另设魔法阈值）；竞争分配＝每实例**唯一**归属（距离升序 + 名称 Ordinal），候选 ≥2 一律进 Warnings（不静默归属）；`Delta = Count − DeclaredCount` 非零即进 Warnings（与 `LegendAccountingExtractor` 披露同口径，不取整）。已知边界（2027-01-01 复审修复 I1–I3 + MINSERT 披露后定稿）：**① 不变性的声明范围＝模板侧几何**——`CollectSymbolInstances` 的实例指纹取**块定义几何**（恒等变换），**插入变换（旋转/镜像/缩放）被刻意忽略**，不变性由模板侧几何与实例侧块定义几何之间的距离承担；**后果**：插入上的**非均匀缩放**（如 2×-x / 1×-y 畸变）同样算作该模板，本层不区分（已由文档级用例 `CollectSymbolInstances_NonUniformScaledInsert_StillCountsAsTemplate_KnownLimit` 钉住）。**② 图元种类计数不同判不相容（距离 1.0）的真实成因**＝`BlockFingerprint.CollectGeometry` 在**非相似嵌套变换**（镜像 / 非均匀缩放 Insert，`Affine.IsSimilarity` 判 false）下把圆/弧采样成线段（圆 32 段 / 弧 16 段），另一侧仍保留圆/弧；**顶层实体走 `Affine.Identity`（相似变换）故弧保留为弧，镜像弧实体本身进不变指纹的 Arc 分支**（由 `MirroredArcEntity_TopLevel_KeptAsArc_NotSampledToLines` / `ArcUnderMirroredInsert_SampledToLines_UniformScaledInsert_KeepsArc` / `ArcVsSampledArc_NonSimilarNestedTransform_Incompatible` 三例钉住）。**③ 关键点 >512 fail-closed**（不截断）。**④ MINSERT 阵列按 1 个实例计（欠计）**：`BlockWalker` 只把每个 `Insert` yield 一次、全文件无 `MInsert`/`RowCount`/`ColumnCount` 展开，故 rows×cols 副本不进算量；每个阵列插入的行列数与副本总数**一律进 `Warnings`**（不静默）。**⑤ 实例身份键＝句柄路径 + 块名 + 插入点世界坐标**（不得只用裸句柄：ACadSharp 读侧重复句柄降级 `Handle=0` 后重分配，本仓已取证该机制真实存在，裸句柄去重会把两个不同实例并成一个使 `Count`/`Delta` 静默少计）；同身份键重复只计一次并告警，裸句柄相同但身份键不同者**分别计入并告警** | 旋转/镜像/缩放实例计数一致；竞争实例只归属一个模板且歧义进 Warnings；计数与图例声明数不等时 delta 非零且进 Warnings；既有 `BlockSymbolMatcherTests`/`BlockFingerprintTests`/`LegendAccountingExtractorTests` 全绿。复审补强：文档级不变性（模板由旋转/镜像/旋转+缩放+平移后的**世界几何**构造仍匹配插入实例——删掉不变性即转红）；圆弧采样结论三例钉住；句柄相同/降级的两个不同实例**不少计**（合成夹具 + 文档级夹具）；MINSERT 欠计进 Warnings |
| G6-4 | **描边 OCR ✗**（全仓无 OCR；MinerU OCR 只用于规范 PDF，不用于图纸描边） | **低–中** | 不补本地 OCR；用既有 VLM 视觉管道（`VisionReader`/`VisionCrossChecker`）替代并披露 | 视觉扫描输出可追溯到 VLM 路径；不新增本地 OCR 依赖 |
| G6-5 | 侧车未加载 / export 不可接线（CLI `LoadWithCensus` 不加载 TCH overlay 侧车 → 每次从源重建 6–12s；export 会放行静默丢 TCH 对象） | **中** | **CLI 侧已闭合（2026-12-31，P0 Task 4）**：`LoadWithCensus` 读 `TchOverlayStore.Load(projectDir, drawingPath)` 并传 `DrawingSession.Load(..., persistedTch: …)`，源哈希失配/损坏侧车经 Store fail-closed Empty 安全回退；会话 overlay 非空时镜像 `MainViewModel` 回写侧车。**export 部分未做**：export 仍需先有写回/保留 TCH（依赖 G6-1 ②），本次不接线 | CLI 侧车命中且源重建次数下降（`TchOverlaySidecarCliTests` 钉住有效命中/损坏与失配回退）；export 仅 Green 放行且不丢对象（未交付，留待写回依赖） |

## 2 影响评估汇总（按优先级）

| 优先级 | 编号 | 事项 | 严重度 | 静默风险 | 阻断点 |
|---|---|---|---|---|---|
| P0 | G3-2 | VisualStyle 类型级豁免 → 改句柄级（**已闭合**，2026-12-31） | 低 | 无（改句柄级后混合场景不再掩盖） | 无（域很窄） |
| P0 | G5-2 | 字体目录发现不全（**已闭合**，2026-12-31） | 中 | 无（已补天正 SYS 与 UserDataCache/漫游 Support 发现） | 无 |
| P0 | G3-11 | 真机 Verified 只 s3（**已闭合**：2027-01-01 12:58Z s1 通过，Verified 6628/2287/61/64、产物 2,886,999 B、跑前后 `acad=0`） | 中 | 无（门禁阻断） | 无（s1+s3 双标本） |
| P0 | G4-1 | 路线史文档改写（**已闭合**，2026-12-31） | 低 | 无 | 无 |
| P0 | G2-1 | 四项容差清单审（**已闭合**，2026-12-31） | 低–中 | 有（单位异常图错判） | 几何/比例 |
| P0 | G6-5 | CLI 侧车未加载（**CLI 侧已闭合**，2026-12-31；export 接线留待 G6-1 ②） | 中 | 无（性能/多次源重建） | 性能 |
| P1 | G1-1 | PR#74（37 类）合并（**已闭合**：main `befbf91`，本地同步 `7a0cb46`） | 中 | 无 | 无 |
| P1 | G3-6 | 重复句柄 Material（**已闭合**，P1 Task 1/2：写侧按句柄去重，elec01 205/205、elec02 342/342 可写回） | 中 | 无（fail-closed） | 无（两标本可写回） |
| P1 | G3-7 | AC1018 TableEntity 写侧缺失（**已定案选项 b：明确不支持 + fail-closed**，2026-12-31） | 中 | 无（写前闸 HardReject，报错点名类型/句柄/版本门槛） | 该类图写回（**仍阻断**，未修） |
| P1 | G6-2 | 图签结构化字段（**已闭合**，P1 Task 4 + 复审修复 I1–I5） | 中 | 无 | 无 |
| P1 | G6-3 | 符号算量模板匹配（**子集闭合**，P1 Task 5 + 复审修复 I1–I3；Pass1/Pass3 未做，已披露） | 中 | 无 | 无（子集） |
| P2 | G6-1 | DWG 级批量拆分导出 | 高 | 无（需先写回 P4） | 产品缺口 |
| P2 | G5-1 | SHX 移植 | 中–高 | 无 | 离线渲染 |
| P2 | G1-4 | 加密 0x05/0x04 | 中 | 无（fail-closed） | 旧版加密对象 |
| P2 | G3-12 | 写回 P2–P5 | 中 | — | 范围外 |

（其余残差 G1-2/G1-3/G1-5/G1-6/G2-2/G3-1/G3-3/G3-4/G3-5/G3-8/G3-9/G3-10/G5-3/G6-4 保持披露或按需，见 §1 各行处置列。）

## 3 整改路线（建议）

1. **第一批（低风险、不改变架构）**：G3-2（句柄级豁免）、G5-2（字体目录）、G4-1（文档改写）、G3-11（s1 真机取证）、G2-1（四项清单审）、G6-5（CLI 侧车）。
2. **第二批（需授权/中等）**：G1-1（PR#74 合并授权）、G3-6（Material 根因）、G3-7（TableEntity 写侧选项）、G6-2（图签字段）、G6-3（符号算量）。
3. **第三批（大/高风险，各自独立立 spec）**：G6-1（DWG 级拆分导出，依赖写回 P4）、G5-1（SHX 移植）、G1-4（加密解码）、G3-12（写回 P2–P5）。
4. 每批完成以「定向测试 + 全量门禁 + 证据归档」收口；涉及产品的改动遵守既有门禁与真机取证口径（见 `2026-12-30-tch-writeback-pipeline-design.md` §9/§15）。
5. **执行状态回填（2027-01-01，T8）**：第一批 6 项全部闭合（G3-2/G5-2/G4-1/G2-1/G6-5 CLI 侧/G3-11 s1）；第二批 5 项全部落地（G1-1 已合 main `befbf91`；G3-6/G6-2/G6-3 已实现并过复审；G3-7 定案选项 b，含 TableEntity 的 AC1018 仍阻断）；第三批未做（范围外，各自独立 spec）。

## 4 非目标与披露

- 本 spec 不改任何产品代码/测试/golden；只定影响与取舍。
- **不**把「保持披露」的残差冒充已修；G1-2/G1-3/G1-4/G1-5/G2-2/G3-1/G3-3/G3-4/G3-5/G3-8/G3-9/G3-10/G5-3/G6-4 在各自行处置列已写明。
- **不**从 maiyulao v12+（AGPL）取任何代码；v11.7.0 是唯一 MIT 源（G5-1 / G6-3）。
- **R8 披露**：`TitleBlockExtractor`（G6-2）与 `SymbolTakeoff`（G6-3）为库级能力，**尚未接线到 CLI/View 消费方**（extractors/takeoff 未接线）。
- **T9 两条启动路径形态相反（按版本区分）**：COM 激活路径（`AcadProbe`/`AcadRuntime.EnsureApp`→`Activator.CreateInstance`；`VendorProfiles.Acad.ProgId="AutoCAD.Application.21"`、`ExpectedLocalServerMarker="AutoCAD 2017"`、兜底 `AutoCAD.Application`）→ **AutoCAD 2017**，命令行 `/Automation -Embedding`、父 `svchost`、无顶层窗口；`ProcessLauncher` 路径（`EnsureAppTArch("TElec20V5")`→`acad.exe /p "TElec20V5"`）→ **AutoCAD 2014**、带可见主窗口。
- **T9 归属与免确认口径**：实例归属分 `Own` / `UserSession` / `Unknown`；破坏性确认门＝env + 精确 PID 点名（不弹框）；免确认仅限**本进程自己创建**的实例（COM 激活期证明或 `LaunchedByProcess`）；未证实（Unproven）残留走独立 opt-in `CADAGENT_ALLOW_KILL_UNPROVEN_INSTANCE=<精确 PID>`（仅设 `1` 无效），`Own` 走 `CADAGENT_ALLOW_KILL_OWN_INSTANCE=1`；两者均有二次校验。
- **T10 真机授权闸**：`CADAGENT_LIVE_LANE=1`（默认关；仅去空白后逐字 `1`）同时约束真机用例与 `AcadProbe` 自拉起；未授权时任何真机用例落「未取证」并 Skip（不触碰 CAD 进程）。默认全量门禁 **6687/0/58**（closeout2 态）；授权门禁最后一次实测 **6692/0/39**（`1a721f4`，其后 fix3/fix4/closeout 新增 14 条用例未重跑授权门禁——待补）。
- **deferred Minors 处置（2027-01-01，T8 汇总）**：**全量明细（逐条编号/状态/触发条件/风险方向）以账本 `.superpowers/sdd/2026-12-31-capability-gap-p1-batch/progress.md` 为唯一权威记录**（按任务行：Task 1 两条 parked 见 R6；Task 2 M3–M7 + M8–M11＝11 条；Task 3 M12–M19＝8 条；Task 4 M20–M27 + M28–M33 + 4 out-of-scope＝15 条；Task 5 8+6+3 条；Task 6 M41…＝6 条；Task 7 M57/M58 等；T9 M①–M⑨ 与第五轮 N1–N6；T10 多轮 N-*）。处置结论：除已在各任务/修轮/复审中修掉者外，余者**维持停放（defer）**，触发条件与风险方向逐条见账本（本处不重复抄录，避免与账本失同步；亦**未把停放项写成已闭合**）。

## 5 参考文档索引

- TCH 类解码：`docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`、`docs/superpowers/specs/2026-12-31-tch-*.md`（13 篇在 `feat/tch-rectstair`）、`src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`、`docs/superpowers/plans/2026-12-26-view-support-matrix-lightup.md`
- ScaleContext：`src/CadAgent.Core/Cad/ScaleContext.cs`、`tests/CadAgent.Core.Tests/ScaleContextTests.cs`、`THIRD-PARTY-NOTICES.md`
- 写回：`docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md` §12–§15、`docs/superpowers/plans/2026-12-30-tch-writeback-pipeline.md`、`outputs/tch-writeback-acceptance/hazards/report.md`（§9 残差收口波、§10 ISTQB 审查）
- dim_audit：`docs/superpowers/specs/2026-12-24-dim-audit-design.md`、`docs/superpowers/plans/2026-12-24-dim-audit.md`、`outputs/dim-audit-acceptance/`
- SHX / 字体：`outputs/maiyulao-cad-v1170-MIT-取码清单.md`、记忆 `reference-cad-fonts-deepread-env`、`maiyulao-mit-adoption`
- 图框/图签/符号/OCR：`src/CadAgent.Data/Vision/SheetTiler.cs`、`src/CadAgent.Data/Sheets/SheetRegistryBuilder.cs`、`src/CadAgent.Data/Semantic/BlockSymbolMatcher.cs`、`src/CadAgent.Data/ArchInfo/LegendAccountingExtractor.cs`、记忆 `reference-mineru-pipeline`
