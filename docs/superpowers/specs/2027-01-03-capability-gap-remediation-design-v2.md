# 六项能力缺口与残差：复审与整改前影响标注（v2，2027-01-03）

> 状态：设计稿（复审 + 影响标注，不改代码）
> 关系：**取代** `2026-12-31-capability-gap-remediation-design.md` 的「现状 / 优先级 / 路线」部分；旧文保留为历史记录（其 §1–§5 是 2026-12-31 时点的母表，P0/P1 两批计划以它为依据）。
> 基线：`origin/main` = `ac8fc2e`（PR#79 收口；项目记忆记录全量门禁 6765/0/58）。本地 `main` 已并 #75–#77，尚未同步 #78/#79（两条与六项能力无交集：天正 profile 选择 + 安全弹框应答）。
> 定位：**整改前**把仍开放/部分闭合的缺口与残差的**影响**逐条标注清楚（现状行为、触发条件、用户可见后果、静默性、严重度、不做的后果），再给下一批整改建议；本 spec 不改代码。

## 0 复审结论摘要

1. **原 spec 合理**：作为「母表」被 `2026-12-31-capability-gap-p0-batch.md` / `-p1-batch.md` 两批计划直接引用，并驱动 G3-2 / G5-2 / G4-1 / G6-5(CLI) / G2-1 / G3-6 / G3-11 / G6-2 / G6-3 的落地与收口（均已在 main）。
2. **原 spec 已过时**：§1.1 仍写「main 23 类、`feat/tch-rectstair` 未合」——实际 PR#74 已合（`befbf91`），main 矩阵 **37 类**、13 篇 2026-12-31 spec 已在 main；原 §2 优先级表（P0 六项）已全部了结，不能再当待办用。
3. **必要性重判**：P0/P1 闭合后，**真正需要继续整改的只有 2 项**（G6-1 批量拆分导出 ① 出图版；G1-2 1 点锚点类符号渲染），其余为「按需 / 披露即可 / 定案不做」；原「缺口」G3-7 已定案不支持（b），不再整改。
4. **v2 新增要求**：状态五态区分（开放 / 部分闭合 / 披露即可 / 定案不做 / 已闭合），并给出每条的「不做的后果」，避免再出现「把披露项写成已修」。

## 1 对原 spec 的复审（合理性 / 必要性）

### 1.1 被实际进展证实的合理性

| 原条目 | 原判断 | 实际结果（至 2027-01-03） | 复审结论 |
|---|---|---|---|
| G1-1 | `feat/tch-rectstair` 未合、23 类 | PR#74 已合（`befbf91`），main 矩阵 **37**（`TchSupportMatrix` 37 条），13 篇 2026-12-31 spec 已在 main | 已闭合；原条目过时 |
| G2-1 | 四项容差待审 | 四项逐一审结均**不改**（`2026-12-31-tolerance-audit-design.md`） | 已闭合（不改代码） |
| G3-2 | 类型级豁免可掩盖丢失 | 改为**句柄级豁免**（只豁免登记 drop 的 Handle+CollateralHandles），补混合场景测试 | 已闭合 |
| G3-6 | 重复句柄 Material 写崩 | 根因定位（b）写侧多路径入队；最小去重 + 读侧重复句柄闸；elec01/02 identity 可写回（205/205、342/342） | 已闭合 |
| G3-7 | AC1018 TableEntity 不可写 | 定案选项 b：明确不支持 + fail-closed + 文案透传（写侧 pre-R2010 本就 `NotImplemented`，与读侧不同构） | 定案不做（保留披露） |
| G3-11 | 真机 Verified 仅 s3 | s1 真机交付取证通过（2027-01-01 12:58Z，门禁③ 三判据全过，实体 6628、抽样 64/64） | 已闭合（s1+s3） |
| G4-1 | 路线史文档未改写 | docs-only 改写为「路线史 + 指向 #65 closure」 | 已闭合 |
| G5-2 | 字体目录发现不全 | 天正 SYS + AutoCAD UserDataCache/漫游 Support 发现已补（`DeepReadPreflight`） | 已闭合 |
| G6-2 | 图签结构化字段 ✗ | `TitleBlockExtractor` 已实现（属性→TCH_DRAWINGNAME→邻接），带 5 条 fail-closed 边界与披露 | 已实现（带边界，见 §3.2） |
| G6-3 | 符号算量 ✗ | 自研子集：`InvariantSymbolFingerprint` + `SymbolTakeoff`（不变匹配+竞争分配），Pass1/Pass3 不做 | 部分闭合（带边界，见 §3.2） |
| G6-5（CLI 侧） | 侧车未加载 | `LoadWithCensus` 加载 `TchOverlayStore` 并传 `persistedTch`；损坏/失配回退 Empty | 已闭合（export 部分仍开放，见 §3.1） |

### 1.2 原 spec 需要修正的点

1. **§1.1 现状整段过时**（仍写 23 类 / 分支未合）→ v2 以 §2 基线为准。
2. **§2 优先级表失效**：P0 六项已全闭合；P1 的 G3-6 闭合、G3-7 定案不做、G6-1 未动、G3-12 范围外。
3. **状态粒度不足**：原把「待做」与「已定案不做」都写在处置列 → v2 用五态（§0-4）。
4. **G1-5「未列名 5 类」需复核**：37 类点亮后矩阵未点亮=0；「未列名/无解码器类」是否仍存在需以 census 实测复核（原判断来自 2026-12-30 普查），v2 降级为「待复核·披露」。
5. **G3-2 严重度标注偏低**：原表标「低」却列 P0 → v2 统一口径为「低严重度 + 静默风险 → 已闭合」。

### 1.3 必要性重判（四类）

| 必要性 | 条目 | 说明 |
|---|---|---|
| 必须继续（有用户可见缺口） | **G6-1**（批量拆分导出）、**G1-2**（1 点锚点类不渲染） | 前者用户点名高缺口；后者视觉缺符号（中） |
| 按需 / 低成本可做 | G2-2、G3-3、G3-4、G3-9、G1-6、G3-12、G5-1 | 触发条件明确才做，或已披露 |
| 披露即可（不改） | G1-3、G1-4、G1-5（待复核）、G3-1、G3-5、G3-8、G3-10、G5-3、G6-4、G6-5（export 部分除外） | 均由门禁/ fail-closed 兜底 |
| 定案不做 | G3-7（选项 b）、G6-4（不补本地 OCR）、G1-4（加密不逆向） | 已论证，不得后续悄悄翻案 |
| 已闭合 | G1-1、G2-1、G3-2、G3-6、G3-11、G4-1、G5-2、G6-5(CLI)、G6-2、G6-3(子集) | 见 §1.1 凭据 |

## 2 当前基线（2027-01-03）

- `origin/main` `ac8fc2e`（PR#79 收口；全量门禁 **6765/0/58**，项目记忆记录）。本地 main 已并 #75–#77，缺 #78/#79。
- TCH 静态支持矩阵 **37 类**、未点亮类 0（`src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`）；13 篇 `2026-12-31-tch-*.md` 规格已在 main。
- 写回 P1 已合 main（`9825cfd` + ISTQB 修复 `fc39470`）：门禁①②③、对象层/字段指纹/类号表、VisualStyle 直通、DimensionAssociation 写出、交付入口；s1+s3 真机 Verified。
- 能力缺口整改 P0/P1 已合（PR#76 `8925196`）；P0/P1 之外另有 T9/T10 真机通道与 deferred minors 账本（`.superpowers/sdd/2026-12-31-capability-gap-p1-batch/progress.md`，停放不在此抄录）。

## 3 整改前的影响标注（仍开放 / 部分闭合 / 披露 / 已闭合）

格式：**现状行为**（代码事实）→ **触发条件** → **影响**（用户可见后果 · 受影响面）→ **静默** → **严重度** → **不做的后果** → **整改建议（若有）**。

### 3.1 开放 / 部分闭合项

| 编号 | 现状行为 | 触发条件 | 影响 | 静默 | 严重度 | 不做的后果 | 整改建议/前置 |
|---|---|---|---|---|---|---|---|
| **G6-1** | **部分闭合（2027-01-03 第一批 + 跟进波）**：①「出图版」拆分已落地（PNG 单页：Core `SheetExportPlanner` → View `SheetExportMode --sheet-export` → CLI `sheet export`）。**超高幅面定义（取代原 `MaxHeightPx=16000` 魔数）**：按**像素预算** `DefaultMaxPixels = 64_000_000`（W×H；RGBA 4 B/px ≈ 256 MiB 单份位图；`--max-pixels <正整数>` 可覆盖）；`pixels = widthPx × heightPx`（heightPx = AwayFromZero 取整）；`pixels == maxPixels` 允许、`> maxPixels` 跳过。**跳过必须报出（不再静默）**：被跳过幅面（退化或超预算）进 JSON `skipped:[{sheetId,name,reason}]`（原因带数字；该字段始终存在，空则 `[]`）、stderr 每幅面一行 + 汇总行；退出码 **0=全部导出 / 2=有跳过（部分成功）/ 1=致命**；CLI 透传 `--max-pixels` 与退出码（exit 2 时 CLI 同时回写 View stdout JSON（结构化 `skipped` 在 CLI 边界可见）并转发 stderr、原样返回 2；成功路径 View stderr 非空亦转发——2027-01-03 跟进 2 收口）。**跳过契约里 CLI exit 2 现已回写 View stdout JSON（结构化 `skipped` 在 CLI 边界可见）。****测试与验证（2027-01-03 跟进波）**：Core `SheetExportPlannerTests` 35、View `SheetExportModeTests` 25、CLI `SheetExportCliTests` 9、真端到端 `SheetExportModeRealTests` 2（双图框 DXF + 真标本 arch-s1，均真 `RenderSnapshotProvider`、无 fake，AvaloniaFact）；**全量门禁 6790 通过 / 0 失败 / 70 跳过**（worktree 带 specimens/spike-xindu 夹具、缺 tch-extra；前序波次测试计 5/10/5、门禁 6775 为跟进前数字，已被本节更新）；**CLI 真子进程 relay 端到端**：s1（16 幅面）`sheet export --width 240` → exit 0、16 张 PNG（头与 IHDR 尺寸逐张校验通过）、`skipped` 空（证据 `outputs/sheet-export/cli-e2e/`、`outputs/sheet-export/cli-e2e.log`，gitignored）；② DWG 级拆分仍开放（依赖写回 P4）。整改前现状：无批量拆分导出命令；`SheetTiler` 只是读图瓦片；`export` 导出源为 working DXF（已丢 TCH 对象）→ 直接接线会放行静默丢失 | 用户要按图框批量导出单图 | 产品缺口：不能一键拆图；DWG 级拆分还会丢 TCH | 否（缺功能，不误报） | **高**（用户点名） | 拆图仍需手工 | ① 已于 2027-01-03 落地「出图版」拆分（PNG 单页，复用渲染管线）；② DWG 级拆分待写回 P4（布局视口/实体重归属）后基于源 DWG 读+写回做。验收：拆出 N 页与图框一一对应；② TCH 守恒过门禁①②③ |
| **G1-2** | **部分闭合（2027-01-03 第一批）**：1 点锚点类改为渲染**定位标记**（×，半幅 `AnchorMarkerHalfSize = 100.0` 模型单位；非真实符号几何；不同单位/缩放图纸视觉大小不同——披露）；测试：`TchRenderItemsTests` 标记用例 4 改 + 2 新，金断言 `SupportMatrixNotesTests` / `TchSupportMatrixLightUpTests` / `UnparsedStateNoteHeadlessTests`；全量门禁 6775 通过 / 0 失败 / 70 跳过（worktree 带 specimens/spike-xindu 夹具、缺 tch-extra）；与 G6-3 的符号化仍开放。整改前现状：View 渲染对 `<2` 点折线跳过（`TchRenderItems` `poly.Points.Count < 2`）→ 1 点锚点类（PIPEFITTING/valve/flange/EQUIPMENT/BLOCK_INSERT）不显示符号 | 打开含这些类的图 | 视觉缺符号（锚点/文本已入场景，不误报） | 否 | **中** | 图纸显示不全，用户可能误以为未解析 | 定位标记已落地（非真实符号几何）；与 G6-3（符号模板/块几何）合并做符号化渲染仍开放；前置：符号几何来源确认 |
| **G1-6** | 等长写回仅覆盖 `TCH_DIMENSION2`（首期字段） | 用户要改其它类的字段 | 可改写范围有限 | 否（写前闸/计划校验会拒绝非 Dim2） | **中**（按需） | 只能改尺寸明文 | 写回 P2 起按类扩展（各自独立 spec） |
| **G2-2** | Cli/Vision 模块未做缩放依赖评估 | 非 1 图纸单位图纸走这些模块 | 未证明有风险 | 未知 | **低** | 可能有未发现的绝对容差误判 | grep 清单化 + 逐项标注判定（小切片） |
| **G3-3** | 对象层字段指纹仅 `DimensionAssociation` | 其它写侧对象类字段有损 | 其它类字段级保真未验证（存在性仍对账） | 部分（门禁只按名称/句柄） | **低** | 字段级损失只能靠人工发现 | 每次启用新对象类时复用 `fieldFingerprint` 扩展点 |
| **G3-4** | 门禁③ 句柄抽样上限 64（UnknownEntity≤32 + 常规≤32） | 大图 | 非全量逐句柄对账 | 否（抽样全命中才放行） | **低** | 极小概率漏检（在 64 之外） | 按需上调或分层抽样；成本换覆盖 |
| **G3-9** | 对象枚举基于 `_cadObjects`，无注册表遗漏兜底 | 读侧注册表漏项 | 极低 | 可能 | **低** | 罕见漏检 | 视需要补显式表枚举兜底 |
| **G6-5（export）** | CLI 侧车已加载（P0 闭合）；但 `export` 仍未接线，仍只 Green 放行 | 导出含 TCH 的图 | export 无法放行（与「不丢」承诺一致） | 否（阻止而非放行） | **中** | 导出需另路 | 依赖 G6-1 ②（写回/保留 TCH） |
| **G5-1** | 未移植 `shx_font.rs`（v11.7.0 唯一 MIT） | 脱离 AutoCAD 离线渲染/量字高 | 离线字形不可用 | 否 | **中–高**（仅离线场景） | 依赖 AutoCAD 桥 | 有离线需求再立独立 spec；取码仅 v11.7.0 + NOTICES |
| **G3-12** | 写回 P2–P5 未做（flags 条件段 / CLI PlanPreview / 布局视口 / 可编辑字段范围） | 需要超出 P1 的写回能力 | 范围外 | — | **中**（按需） | 写回能力停在 P1 | 各自独立 spec |
| **G1-5** | 「未列名/无解码器类」是否仍存在**待复核**（37 类后未点亮=0） | — | 极低 | 否（有 census 警示） | **低** | — | 先 census 实测复核，再决定是否立单 |

### 3.2 部分闭合 / 已实现但带已知边界（影响标注保留）

| 编号 | 已实现 | 已知边界（必须随结果披露） | 影响 / 严重度 | 建议 |
|---|---|---|---|---|
| **G6-2** | `TitleBlockExtractor`：属性→`TCH_DRAWINGNAME`→邻接三路；缺字段空串+`Missing`；歧义 fail-closed | 图框旋转/镜像时图签不在世界右下角（只剩属性路）；titleBlock 层整框边线→排除后无区域证据；窗口只覆盖框高下 35%；邻接只认同行右侧；布局视口幅面跳过；`_数字` 槽位拼接是模板约定无内容佐证（进 Notes 披露）；`TCH_DRAWINGINDEX` 不消费（索引符号，非本图图号） | 中（字段可缺但不臆造） | 维持；每条边界有测试与 Notes；新模板/新标本补字面值对照 |
| **G6-3** | `InvariantSymbolFingerprint` + `SymbolTakeoff`（Pass2：不变匹配+竞争分配）；`BlockSymbolMatcher` 桥接 | 插入非均匀缩放被当作该模板；圆弧在非相似嵌套变换下被采样成线段（判不相容）；关键点 >512 fail-closed；**MINSERT 欠计**（按 1 实例计，行列数进 Warnings）；实例身份键=句柄路径+块名+插入点（非裸句柄）；Pass1/Pass3（图例提取/0 层聚类）未做 | 中（算量按子集，欠计有告警） | 维持；如需 Pass1/Pass3 另立 spec（只取 v11.7.0） |

### 3.3 披露即可 / 定案不做

| 编号 | 状态 | 影响与兜底 | 结论 |
|---|---|---|---|
| G1-3 | 披露 | 侧梁 bit20/21 无标本命中；有合成/反编译用例 | 不改 |
| G1-4 | 披露 | 加密 0x05 墙 / 0x04 洞口 fail-closed，不误报 | 定案不做（逆向成本高） |
| G1-2 之外的 View 限制 | 披露 | 见 §3.1 | — |
| G3-1 | 披露 | 源类号 <500/重复 → 写前闸 fail-closed，不写崩 | 不改 |
| G3-5 | 披露 | 直通只补 XDictionary 入队；reactor 归各自 owner | 不改 |
| G3-7 | **定案不做（b）** | AC1018 TableEntity：写前闸 HardReject，报错点名类型/句柄/「需 AC1024+」，不产出文件 | 定案不做（不得写成已修） |
| G3-8 | 披露 | 表条目丢弃分支不可达 / notext Layer −1 根因未定位（门禁② 兜底） | 不改 |
| G3-10 | 披露 | Shape 无真实标本验证（语料 0 个） | 得标本再补 |
| G5-3 | 披露 | 8 项字体缺口替代映射（内容零影响，字形替代） | 不改 |
| G6-4 | **定案不做** | 全仓无 OCR；用 VLM 视觉管线（VisionReader/VisionCrossChecker）替代并披露 | 定案不做 |

### 3.4 已闭合（仅登记凭据，不再评估影响）

G1-1（PR#74 → main 37 类）、G2-1（`2026-12-31-tolerance-audit-design.md` 四项均不改）、G3-2（句柄级豁免）、G3-6（去重+读侧重复闸，elec01/02 可写回）、G3-11（s1+s3 真机 Verified）、G4-1（路线史改写）、G5-2（字体目录）、G6-5（CLI 侧车）、G6-2/G6-3（已实现，边界见 §3.2）。

## 4 下一版整改批次建议（按必要性）

| 批次 | 条目 | 理由 | 前置 / 风险 |
|---|---|---|---|
| **第一批（建议现在做）** — 已落地（2027-01-03，部分闭合：见 §3.1）；**2027-01-03 跟进波：像素预算+跳过报出+真端到端已验证** | G6-1 ①「出图版」拆分导出（图片单页（PNG）） | 用户点名的高缺口；只复用现有渲染/瓦片，不碰 DWG 写回 | 低风险；验收=拆出 N 页与图框一一对应；需 CLI/入口设计 |
| **第一批** — 已落地（2027-01-03，部分闭合：见 §3.1） | G1-2 1 点锚点类符号渲染（与 G6-3 模板/块几何结合） | 视觉缺符号（中），且已有符号指纹/块几何基础 | 需确认符号几何来源（块定义 / 图例模板）；渲染计数同步测试 |
| **第二批（按需）** | G2-2 容差盘点；G3-3 指纹扩展；G3-4 抽样上限；G3-9 枚举兜底 | 低成本/低风险；触发条件明确时再做 | 小切片，各自加测试 |
| **第三批（依赖 / 授权）** | G6-1 ② DWG 级拆分导出（依赖写回 P4）；G1-6 + G3-12 写回扩展；G5-1 SHX | 大/高风险或需新的真机验证 | 各自独立 spec；SHX 取码红线=v11.7.0 |
| **不做 / 停止** | G3-7、G6-4、G1-4、G2-1 | 已定案不做或已审结不改 | 不得后续悄悄翻案；需要翻案则先改本表 |

## 5 维护约定

- 状态五态：**开放 → 部分闭合 → 已闭合 / 披露即可 / 定案不做**；每次整改收口时更新对应行，不得把「披露即可」写成「已修」。
- 每条收口必须有：实施/测试/证据三件套（spec 或 plan、测试名、门禁或真机日志），否则不算闭合。
- P0/P1 批次的 deferred minors 以账本 `.superpowers/sdd/2026-12-31-capability-gap-p1-batch/progress.md` 为准，本表不重复抄录。
- 本 spec 与旧 spec 冲突时以 v2 为准；旧 spec 只作 2026-12-31 时点历史。

## 6 参考索引

- 旧版母表：`docs/superpowers/specs/2026-12-31-capability-gap-remediation-design.md`（其 §1.2–§1.6 已标 P0/P1 闭合；§1.1 现状以 v2 §2 为准）
- P0/P1 实施计划：`docs/superpowers/plans/2026-12-31-capability-gap-p0-batch.md`、`docs/superpowers/plans/2026-12-31-capability-gap-p1-batch.md`
- TCH 类：`src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`（37 条）、`docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`、`docs/superpowers/specs/2026-12-31-tch-external-deps-design.md`
- ScaleContext：`docs/superpowers/specs/2026-12-31-tolerance-audit-design.md`、`src/CadAgent.Core/Cad/ScaleContext.cs`
- 写回：`docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md` §12–§15；`outputs/tch-writeback-acceptance/` 与 `outputs/tch-writeback-acceptance/live-s1/`
- dim_audit：`docs/superpowers/specs/2026-12-24-dim-audit-design.md`
- 字体：`src/CadAgent.Cli/DeepReadPreflight.cs`、`outputs/maiyulao-cad-v1170-MIT-取码清单.md`
- 图框/图签/符号/OCR：`src/CadAgent.Data/Vision/SheetTiler.cs`、`src/CadAgent.Data/Sheets/SheetRegistryBuilder.cs`、`src/CadAgent.Data/ArchInfo/LegendAccountingExtractor.cs`、`src/CadAgent.Data/Semantic/BlockSymbolMatcher.cs`、`src/CadAgent.Data/Semantic/SymbolTakeoff.cs`、`src/CadAgent.Data/ArchInfo/TitleBlockExtractor.cs`
- 出图版拆分（G6-1①，2027-01-03 第一批）：`src/CadAgent.Core/SheetExportPlanner.cs`、`src/CadAgent.View/SheetExportMode.cs`、`src/CadAgent.Cli/CommandRouter.Sheet.cs`
- 门禁/PR：#74 `befbf91`、#75 `9825cfd`、#76 `8925196`、#77 `ec2bca4`、#78 `4300288`、#79 `ac8fc2e`（origin/main）
