# 底图化协议（对拍验收 + 披露）

实测日期：2026-12-17。样本根目录为 `@新都高堆公交场站-用于agent实验20261211`（脱敏：仅列文件名，不落绝对路径）。
产物与逐对 JSON 报告落 `outputs/base-acceptance/`（`host-*` 三对 prepare/verify 报告 + `host-parking-bound.*`，不入 git）。

## 1. 样本对拍（引用式，3 对）

| 对 | 建筑图层 | 覆盖条目 C1 | 保留层灰 C2 | 隐藏集合一致 C3 | 单 INSERT C4 | XREF 有效 C5 | 差异摘要 |
|---|---|---|---|---|---|---|---|
| 公交停车楼（`20241031-建筑-公交停车楼-平面图_t8.dwg` → `公交停车楼电气平面图20241216.dwg`） | 194 | 194/194 ✅ | 138/138 ✅ | 194/194 ✅ | 1 ✅ | ok ✅ | 0 条 |
| 低碳中心（`1114-建施-低碳中心+洗车房__t8_t8_t8.dwg` → `低碳中心电气平面图20241216.dwg`） | 168 | 168/168 ✅ | 84/84 ✅ | 157/168 ❌ | 1 ✅ | ok ✅ | 11 条（逐层见下） |
| 总平面（`20240927-建筑-总平面图_t8.dwg` → `电气总平面图20241216.dwg`） | 45 | 45/45 ✅ | 31/31 ✅ | 40/45 ❌ | 1 ✅ | ok ✅ | 5 条（逐层见下） |

三对 prepare 均 exit 0（`mode: ref`，XREF 名 `BASEARCH`，warnings 空）；verify 均 exit 0（差异只进报告，不设硬门禁）。
判据口径：C1＝覆盖条目齐（名字+隐藏形态与动作一致）；C2＝计划 gray 层在宿主灰显；C3＝隐藏集合与电气样本对齐（`$0$` 前缀剥离后比对）；C4＝恰 1 个 XREF INSERT；C5＝XREF 记录有效（flags/未解析/path/版本 AC1024|AC1027）。

### C3 差异逐层（类型：sample=hidden ours=gray / sample=gray ours=hidden）

低碳中心（11 条）——均为 16 个冲突层成员：内置默认表合并取「公交停车楼」对的值（合并优先级 公交停车楼 > 低碳中心 > 总平面），与本对样本在这些层上分叉：

| 层 | 类型 |
|---|---|
| `A-ANNO-LEAD` | sample=gray ours=hidden |
| `AXIS_TEXT` | sample=gray ours=hidden |
| `DIM_SYMB` | sample=gray ours=hidden |
| `A-HATCH` | sample=gray ours=hidden |
| `A-DOWN` | sample=gray ours=hidden |
| `A-RAIN` | sample=gray ours=hidden |
| `SPBLK_DL` | sample=gray ours=hidden |
| `A-Text` | sample=hidden ours=gray |
| `W-VPIPE-消防` | sample=hidden ours=gray |
| `W-EQUIP_消火栓` | sample=hidden ours=gray |
| `AX-JJ-XSM$0$PUB_DIM` | sample=hidden ours=gray |

总平面（5 条）——`AXIS`/`HT-A-Anno-Dims`/`s-签名` 3 层＝R6 裁定（规则表取低碳中心对的值）；`A-ANNO-LEAD`/`00-建筑` 2 层均落 16 冲突层（合并口径）（与 T4 冒烟实测 5 条一致）：

| 层 | 类型 |
|---|---|
| `A-ANNO-LEAD` | sample=gray ours=hidden |
| `s-签名` | sample=gray ours=hidden |
| `HT-A-Anno-Dims` | sample=hidden ours=gray |
| `00-建筑` | sample=hidden ours=gray |
| `AXIS` | sample=hidden ours=gray |

差异归因：样本是绑定式真删（层/对象真删），我们是引用式 hide/gray，且内置默认表为三对并集按「公交停车楼」优先合并——任一对与合并表在冲突层上的取值不同即出 C3 差异。属预期差异，如实记录，不设门禁。

## 2. 真机 --bind（一次）

- 对象：公交停车楼建筑图（`20241031-建筑-公交停车楼-平面图_t8.dwg`），命令 `base prepare … --out host-parking-bound.dwg --bind --report host-parking-bound.prepare.json`。
- 结果：**Bound**（`mode: bind`，exit 0，产物自包含，无整体降级；`degradedFromBind` 为空）。
- 原图 SHA-256：**before == after** == `1596b4c1da62304238f8fd30550cec91e696d97f8b162cf46067a6eef2ee595d`（前后各测一次，一致；原图未被写回）。
- R8 语义实测：41 个 drop 层单层删不动（COM 原因均「对象被其他对象参照」）→ 逐层降级 hide，Warnings 41 条 `drop degraded to hide: <层> (<原因>)` 随报告带出；非 drop 层照常；整体未降级引用式。
- 不打印（PlotFlag）验证状态：**已验证**——T5 真机 live 用例钉住 `Plottable=false` 回读（Hide＝8+关+冻结+不打印）；COM 属性名实测为 `Plottable`（`Plot`/`PlotFlag` 不存在），属性名口径以此为准。

### 引用式产物真机抽验（AutoCAD COM，2026-12-17 补做）

- 对象：`outputs/base-acceptance/host-parking.dwg`（引用式产物）；`GetActiveObject` 无既有会话 → `New-Object -ComObject AutoCAD.Application` 自启（AutoCAD 19.1s），打开读取后 `Close(false)` 关闭不保存，自启实例自退。
- XREF 块 `BASEARCH`：`IsXRef=True`、`Count=4957`（块内实体数 4957 > 0＝XREF 已加载；`IsUnresolved` 该 COM 构建未暴露，回读为空）。
- 覆盖层实际属性值（Color / LayerOn / Freeze / Plottable，数值如实）：
  - `BASEARCH|A-WALL`：8 / 开 / 未冻 / 可打印——gray（灰 8）✅
  - `BASEARCH|A-ANNO-TEXT`：8 / 开 / 未冻 / 可打印——该层在合并默认表中为 gray（非冻结/关），与规则一致 ✅
  - `BASEARCH|BIAOTI`：8 / 关 / 冻结 / 不打印——hide（drop→hide 降级层）三项齐 ✅
- 探测原始输出落 `outputs/base-acceptance/com-probe-ref.txt`（不入 git）。收尾注记：自启实例 Quit 被 COM 接受但退出尾段挂起，最终以 `taskkill /PID` 终止**本方自启**实例收尾（非他方会话，未触碰他会话）。
- 41 条降级的分母语境（终审核对，`host-parking-bound.prepare.json`＋产物层表 ACadSharp 只读核对）：该对 drop 层共 **43**（parking 反推 `dropped=43`，与 ref 产物 degraded 集合逐名一致），真删成功 **2** 层（`W-0-提资-给建筑-`、`防火分区`，`host-parking-bound.dwg` 层表已无此二层），其余 **41** 层删不动（对象被其他对象参照）→ 逐层降级 hide 入 Warnings 41 条（43＝2＋41；产物层表 192 层＝194−2，41 个降级层均为 关+冻结+不打印）。

## 3. 规则表

- 内置默认来源：`base derive-rules` 由 3 对样本反推 + 并集合并（`rules/base-default.yaml`，326 条精确 pattern：gray 199 / drop 110 / hide 17；同层动作冲突 16 层，按「公交停车楼 > 低碳中心 > 总平面」取值，parking 未收的 `AXIS`/`HT-A-Anno-Dims`/`s-签名` 取低碳中心对＝R6 裁定）。
- 逐对反推计数（`outputs/base-rules-derive/*.json`）：

| 对 | 建筑层 | 匹配 | drop | hide | gray | kept-not-gray 警告 |
|---|---|---|---|---|---|---|
| 公交停车楼 | 194 | 151 | 43 | 13 | 138 | 22 |
| 低碳中心 | 168 | 98 | 70 | 11 | 87 | 16 |
| 总平面 | 45 | 33 | 12 | 3 | 30 | 28 |

- kept-not-gray 警告合计 **66 条**（22+16+28）：样本保留但非灰（color∉8/251-255）的层归 gray，逐层在 derive 报告 Warnings 列出，口径已披露。
- 已知偏差：样本保留但非灰的层归 gray（Warnings 已列）；样本绑定式真删 vs 引用式 hide 的语义差异已披露（§1 差异归因）。

## 4. 未执行/未验证项

- 不打印：已验证（§2，T5 真机 live 钉住 `Plottable=false`；`Plot`/`PlotFlag` 属性名实测不存在），不列入待验。
- ②建筑信息读出（楼层/房间/面积）：天正几何不进实体流，未开始。
- ③院电气规范入库（RAG）：CHM 解包工具缺口，未开始。
- 跨项目泛化未验证（样本仅 3 对，均属新都高堆公交场站项目）。
- `--bind` 真机仅实跑 1 对 1 次（公交停车楼）；低碳中心/总平面两对未做 bind 实跑（引用式 prepare+verify 已覆盖）。
- 样本中「底图直接在本文件」（非 XREF）形态未覆盖（产物统一走引用/绑定两种）。
- C3 对拍在低碳中心（11 条）/总平面（5 条）两对存在差异（§1 逐层列出），差异属合并规则表取值与真删/引用式语义差的预期结果，不设门禁。

## 5. 裁定脚注（协议自足性）

- **R6**：规则表跨对冲突取值裁定——同层动作跨样本对冲突时，内置默认表取「公交停车楼 > 低碳中心 > 总平面」优先合并；parking 未收的 `AXIS`/`HT-A-Anno-Dims`/`s-签名` 取低碳中心对的值。
- **R8**：`--bind` drop 真删语义——删模型/纸面空间对象＋删层；单层删不动（如被块定义/参照占用）→ 该层降级 hide 入 Warnings（`drop degraded to hide: <层> (<原因>)`），不得整体降级引用式。

## 6. 删除面扩展后复测（Task 8，2026-12-17）

背景：扩展前 43 drop 层仅 2 真删、41 降级；逐空间诊断定案＝应删层对象住在**块定义内**（匿名块 `A$C4DD95E1B` 等：THIN 35/BIAOZHU 154/CUXIAN 67/DIANHUA 27/BIAOTI 10；轴号块 `_AXISO`：AXIS_TEXT 1），非视口问题。产品拍板扩删除面（真删）。

语义（拍板钉死）：drop 层真删面＝①模型+纸面顶层对象②块定义内对象——**仅当该块被引用恰 1 次**（直接引用计数：模型/纸面/所有非布局块定义内 INSERT 按块名计数，嵌套 INSERT 也算）③共享块（>1）不动内容④0 引用块保守跳过（含标注匿名块 `*D…`——实为 Dimension 引用而非 INSERT，INSERT 计数为 0，保守侧防损坏标注）⑤删不动→该层降级 hide 入 Warnings（不整体降级）。

复测（公交停车楼，`host-parking-bound-v2.dwg`）：
- **43 drop ＝ 14 真删 + 29 降级**（扩展前 2/41）；
- 降级原因分布：0 引用块保守跳过 22（`unreferenced blocks kept: *D2xx…×0 / _AXISO×0` 等）、共享块跳过 6（`shared blocks kept: A-FHFQ-1F×3, A-FHFQ-3F×2, A-FHFQ-2F-3×3` 等）、其它 1；
- 原图 SHA-256 前后一致：`1596b4c1…2ee595d`。

边界（如实）：0 引用判定以 INSERT 计数为口径；Dimension/天正对象对匿名块的引用不计数（保守跳过）。更彻底的真删需识别 Dimension→块引用关系，留后续。共享块（图框类，多实例）内容不动是拍板口径内行为。

### 计数口径三边缘与工件习惯（2026-12-17 补录）

计数三边缘（口径钉死，单测 `tests/CadAgent.Adapters.Acad.Tests/BlockReferenceCountTests.cs` 6/6 覆盖前两条与计数健壮性；变异自证：去掉 MINSERT 受理、去掉空名守卫各 1 例必红）：

1. **嵌套传递共享不展开**：块定义内的 INSERT 按**直接引用**计 1。外层块被多次插入时，内层块的有效共享**不传递展开**——内层若直接计数 ==1 仍会删其目标层实体，共享影响未检出（已知口径，非缺陷隐瞒：删的是块定义内容，会影响外层所有实例）。**live 用例已钉**：`Bind_NestedInsert_CountsDirectlyWithoutTransitiveExpansion`（模型空间插 2 个 `BLK-OUT`、`BLK-OUT` 定义内 1 个 `BLK-IN` 的 INSERT；断言 `shared blocks kept: BLK-OUT×2`、内层目标层实体被删、外层保留）。说明：实现里没有"展开"代码可一行关掉，故无法用改坏证明判别力——该用例锁的是现状，将来若改成传递展开必红。
2. **MINSERT 计 1**：一个 MINSERT（行×列多实例）只计 1 次引用，不按实例数展开——单个 MINSERT 的块按「恰 1 次」处理，多实例共享影响同样未检出（已知口径）。
3. **非活动布局不计**：计数范围＝模型空间＋**活动**纸面＋非布局块定义；非活动布局内的 INSERT 不进计数（该块可能计 0 → 保守跳过、不删）。**live 用例两侧都钉**（`tests/CadAgent.Adapters.Acad.Tests/BaseBindLayoutScopeTests.cs`，整类 6/6 通过）：
   - 不多计：`Bind_BlockInsertedInEveryPaperLayout_CountsOnlyActiveOnce_DeletesBlockDefEntities`——每个纸面布局各 1 个 `BLK-X` 的 INSERT（绕开"哪个布局是活动的"），正确实现只计活动那 1 个 → 块内目标层实体被删、层可删；把非活动布局也计入 → 计数≥2 → 共享保留 → 层删不动降级 hide → 必红。
   - 计 0 保留：`Bind_BlockReferencedOnlyFromInactiveLayout_IsCountedZeroAndKept_WhileActiveOneIsDeleted`——两个布局各放**不同**块（`BLK-A`/`BLK-B`），断言恰一条 `unreferenced blocks kept: <块>×0`、无 shared、层降级 hide、且被保留的那块就是警告点名的块；变异两向都红：非活动布局也计入 → 无 unreferenced 警告（红）；活动纸面也不计 → 两条 unreferenced（红）。

工件习惯（复测留证）：每次真机复测须落 `outputs/base-acceptance/<产物名>.orig-before.sha256` 与 `<产物名>.orig-after.sha256` 两件，格式同 v1：`<64 位 hex> *<路径>` 单行；行内哈希不替代工件。

如实缺口与证据等级（2026-12-17 核，`base artifacts` 自检实跑）：v2 **缺 after 工件**（`host-parking-bound-v2.orig-after.sha256` 不存在）；v2 的 before 工件格式异常（行首多一个 `\`，路径为 `\\` 双反斜杠，与 v1 格式不一致）；v2 运行日志 `host-parking-bound-v2.stdout.log` 为 0 字节（未记录 after 哈希，无法转录）。**v2 证据原样保留、不覆盖、不补造**（缺的是测量值，补造即伪造）。因此 v2 的"原图未被写回"**只有行内文字声明，不能算留证**（before 读不出哈希字段、after 无文件）；v2 的降级原因分布（29 条）只能以 `prepare.json` 与协议转述为准、无日志可仲裁。v2 的结论已由 v3 复现（同为 29 降级），产物本身可用；缺口不影响代码行为、其他切片、门禁/CI。

工件↔结论对照表（自检口径：仅真机复测 `mode=bind` 查工件齐性；引用式 `mode=ref` 记 N/A）：

| 产物 | mode | 支撑的结论 | 工件状态（自检输出） |
|---|---|---|---|
| `host-parking-bound`（v1） | bind | 扩展前：41 降级 / 2 真删（§2） | OK（提示：缺 `.stdout.log`，v1 无此习惯） |
| `host-parking-bound-v2` | bind | 扩展后首测：29 降级 / 14 真删（§6） | **不合规**：`.stdout.log` 为空；`orig-before.sha256` 格式异常；缺 `orig-after.sha256` |
| `host-parking-bound-v3` | bind | 扩展后复测：29 降级 / 14 真删实测（§6 v3） | OK（5 件齐、哈希工件格式合规） |
| `host-lowcarbon` / `host-parking` / `host-siteplan` | ref | §1 三对样本对拍（引用式） | N/A（非真机复测，不适用工件齐性） |

自检命令（只读）：`cadagent base artifacts [<目录>] [--json] [--strict]`——缺省目录 `outputs/base-acceptance`；每个 `host-*` 按 `prepare.json` 的 `mode` 分流（bind 查工件、ref 记 N/A；`prepare.json` 无法解析、缺 `mode` 或 `mode` 未知一律记为问题，不按 N/A 放行）；默认只报告 exit 0，`--strict` 时任一 bind 产物不合规 exit 1（当前实跑：6 个 host-*，不合规 1 个＝v2）。**验收前置**：新的一次真机复测，缺 after、log 为 0 字节、哈希工件格式不符 → 该次复测不计入结论。

### v3 复测（2026-12-17 16:56，工件习惯合规实例）

- 对象与命令：公交停车楼建筑图（`20241031-建筑-公交停车楼-平面图_t8.dwg`），`base prepare <原图> --out host-parking-bound-v3.dwg --bind --report host-parking-bound-v3.prepare.json`。
- 结果：`mode=bind`、exit 0；`warnings` 29 条**全部**为 `drop degraded to hide`（含 `shared blocks kept: A-FHFQ-1F×3, A-FHFQ-3F×2, A-FHFQ-2F-3×3` 与 `unreferenced blocks kept: _AXISO×0`）。
- 真删数**实测**（2026-12-17，仓库外临时控制台用 ACadSharp 3.8.35 读两张 DWG 的 `Layers` 做差集，不启 CAD）：原图 **194 层 → 产物 180 层**，缺 **14 层**、产物无新增层；14＋29 降级＝43 drop，与 v2 口径一致。缺失层清单：`0-装配-砌体墙（非装配）（外）`、`0-装配-预制ALC墙板（外）`、`0-装配-预制混凝土墙板（外）`、`0-装配-预制飘窗（外）`、`4标注-水暖电留洞(穿梁)`、`AX-JJ-XSM$0$A-HOLE`、`AX-JJ-XSM$0$A-Text(建筑文字)`、`AX-JJ-XSM$0$SPSTK_Y_阳台雨落管`、`S-1-DETL`、`S-1-DETL-RBAR`、`S-1-DETL-TEXT`、`SPBLK_DL`、`W-0-提资-给建筑-`、`防火分区`。
- 原图 SHA-256：**before == after** == `1596b4c1…2ee595d`（两件均为 v1 格式单行 `<64 位 hex> *<路径>`；原图未被写回）。
- 工件（`outputs/base-acceptance/`，不入 git）：`host-parking-bound-v3.dwg`、`host-parking-bound-v3.prepare.json`、`host-parking-bound-v3.stdout.log`（5800 字节，非空）、`host-parking-bound-v3.orig-before.sha256`、`host-parking-bound-v3.orig-after.sha256`。
- 附带门禁证据（同轮）：适配器全套 `CadAgent.Adapters.Acad.Tests` **174 通过 / 0 失败 / 21 跳过**；测试自启的孤儿 AutoCAD（不可见、仅一个已保存的空白 `Drawing1.dwg`）核实归属后清理，无残留。
