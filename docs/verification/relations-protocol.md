# 构件关系面验收协议

> 状态：机器跑批已回填（2026-12-23）；§2 图面实况/一致列与 §3 两列人工核定留「待用户填」；§5 门禁数字见该节。
> 样本：三张电气平面图（低碳中心 / 公交停车楼 / 电气总平面，只读原件，SHA 前后核对，不入 git）；产物目录 gitignored：outputs/relations-acceptance-20261223/。
> 实测日期：2026-12-23。分支：feat/relations（worktree）。跑批为本机真跑（含 AutoCAD 深读链与 LLM 出境调用；key 仅 DPAPI/env 通道，不落盘、不入报告）。

## 1. 前置与全量提取计数（relate extract）

前置命令（每张图）：`semantic scan --drawing <图> --skill examples/skills/electrical --project <proj>` → `semantic rooms` / `semantic storeys`（按既有 CLI）→ `archinfo extract <图> --project <proj> --no-explode` → `relate extract <图> --project <proj>`。

深读链环境注记（仅为让 semantic scan 自动深读产出墙体/房间候选；`relate extract` 本身零 LLM 零网络）：`CADAGENT_RUNTIME=acad`；`CADAGENT_BRIDGE_DLL=<桥 DLL 绝对路径>`（TRUSTEDPATHS 已含桥目录，SECURELOAD=1）；`CADAGENT_FONT_PATHS=<天正 SYS 目录>;<AutoCAD UserDataCache\Support>;<字体暂存目录>;<图纸字体目录>`；`CADAGENT_SKIP_FONT_PREFLIGHT=1`（记录在案的「忽略缺失 SHX」人工决定；本轮缺失清单随扫描 stderr 披露：AAA.SHX、ht、hzdx.shx、ROMANS2.shx、HZDF2.shx、SUPEROS.SHX——内容抽取零影响）。跑批前清掉 1 个外来 AutoCAD 自动化实例（`/Automation -Embedding`、无窗口、仅默认 Drawing1 无存盘内容，Close(false)+Quit 优雅收掉；外来实例闸本身 fail-closed——真有他方会话在场时深读会拒跑不代杀）。

| 图 | components | systemEdges | roomEdges | floorEdges | ambiguities(system-ambiguous/room-overlap) | residuals(NoSystem/NoRoom/NoFloor) | warnings |
|---|---|---|---|---|---|---|---|
| 低碳中心 | 54 | 0 | 0 | 45 | 2 (2/0) | 54/54/9 | 1（幅面 1953 楼层未解析→NoFloor 9，指引 semantic storeys） |
| 公交停车楼 | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） |
| 电气总平面 | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） |

前置管线 scan 侧实测（三图全部真跑，产物落 `<proj>/.cadagent/`）：

| 图 | annotations | ambiguous | sheets | 深读(native/explode) | roomCandidates | storeys（幅面→楼层） |
|---|---|---|---|---|---|---|
| 低碳中心 | 3,921 | 184 | 3 | ok 82/82 | 9（8 楼梯间 + 1 消防控制室（room-3120:6273），0.00m² 退化环，Unassigned conf 0.40） | 3（1522→1、1920→2、1953→[] Roof 未解析） |
| 公交停车楼 | 29,187 | 159 | 5 | ok 503/503 | 0 | 5（383771→-1、87→1、2502→2、3274→3、3894→[] Roof 未解析） |
| 电气总平面 | 78 | 33 | 1 | census-zero（图纸无天正自定义类，无需深读） | 0 | 1（13375→[] Unknown，待确认） |

系统词表命中分布（三图合并，默认种子词表 lighting/power/fire/weak）：lighting 0、power 0、fire 0、weak 0——空系统如实列 0（词表命中机制与实测形态见 §6；`--vision` 补盲跑的命中分布见 §4）。

**N1（未执行原因）**：`relate extract` 在 overlay 无 RoomCandidates 时 fail-closed exit 1（「无 RoomCandidates：请先运行 semantic rooms（房间候选）」——T4 错误契约「缺 semantic/Room/Storey exit 1」按设计工作，非崩溃）。公交停车楼：深读成功（TDb 类 503 个）但 TDbWall 仅 1 个（无闭合墙环）且无词表房名锚点（房名词表＝内置 13 词＋skill 增补：商铺/楼梯/楼梯间/变配电站/配电间/电井/走道/走廊/消防控制室/电梯厅等），房间重建 0 候选；电气总平面：census-zero 总平面图，无墙环/锚点。属图纸数据事实（电气专业图元 TDbECabletry/TDbSymbMultiLeader/TDbEFitting 为主，墙/房名在建筑底图），非环境缺失、不造数。

## 2. 人工抽样核对（低碳中心 5 条；余两图整图抽样未执行）

抽样口径：`relate list --json` 全量（低碳中心 54 行）随机抽 5 条（随机种子 20261223，可复现），对照图面人工核定；机器输出列由 `relate show <factId>` 取（逐字采自 outputs/relations-acceptance-20261223/低碳中心/sample-show.txt）。

| 图 | FactId | 关系 | 机器结论 | 图面实况（人工） | 一致？ |
|---|---|---|---|---|---|
| 低碳中心 | comp:1953:70141 | 构件→楼层 | Equipment 交流电动机（块属性 A=交流电动机，$TEXT$=M）；Sheet 1953；无系统边/房间边；无楼层边（幅面 1953 楼层未解析→NoFloor） | 待用户填 | 待用户填 |
| 低碳中心 | comp:1522:52381 | 构件→楼层 | Equipment 交流电动机；楼层 1 Ground（证据 [Name] 低碳中心一层电气平面图）；无系统边/房间边 | 待用户填 | 待用户填 |
| 低碳中心 | comp:1522:31253 | 构件→楼层 | Device 单相二、三级电源插座（块属性 A=单相二、三级电源插座）；楼层 1 Ground；无系统边/房间边 | 待用户填 | 待用户填 |
| 低碳中心 | comp:1522:10827 | 构件→楼层 | Equipment 交流电动机；楼层 1 Ground；无系统边/房间边 | 待用户填 | 待用户填 |
| 低碳中心 | comp:1953:7338 | 构件→楼层 | Equipment 交流电动机；Sheet 1953；无系统边/房间边；无楼层边（同上 NoFloor） | 待用户填 | 待用户填 |
| 公交停车楼 | - | - | 未执行（N1）：抽样 5 条未执行（relate extract 未产出） | 待用户填 | 待用户填 |
| 电气总平面 | - | - | 未执行（N1）：抽样 5 条未执行（relate extract 未产出） | 待用户填 | 待用户填 |

注：brief 口径 15 行；实际可抽样仅低碳中心 5 行，余两图整图未产出（N1），以「未执行」行如实占位、不造行。

## 3. relate ask 抽检（5 问，带引率）

命令：`relate ask <问题> --confirm-egress --project <proj>`（低碳中心项目；profile＝DashScope OpenAI 兼容端点 compatible-mode/v1＋qwen3-vl-plus；key 仅 DPAPI store 通道）。召回＝BM25 top-16（默认）＋`[fact:ID]` 引用链 fail-closed（集外引/自造引一律拒答）。原始输出：outputs/relations-acceptance-20261223/低碳中心/ask-{1..5}.stdout.txt。

| # | 问题 | 是否带引 | 引用 ID | 引用是否对题 | 是否支撑答案 |
|---|---|---|---|---|---|
| 1 | 照明系统有哪些设备？ | 是（rc=0） | comp:1920:68401、comp:1920:8118（均为「动力照明配电箱」） | 待用户填 | 待用户填 |
| 2 | 配电箱在哪些房间？ | 是（rc=0；答案如实「无法确定」——事实表无房间信息） | comp:1920:68401、comp:1920:8118 | 待用户填 | 待用户填 |
| 3 | 变配电室有哪些构件？ | 是（rc=0） | comp:1920:68401、comp:1920:8118、comp:1920:7908、comp:1522:7891:45 | 待用户填 | 待用户填 |
| 4 | 本层照明构件有哪些？ | 否（拒答，rc=3） | —（fail-closed：「答案引用了不在召回集合的事实: 1, 2, 3, 4, 5, 16」——模型自造序号） | —（拒答） | 待用户填 |
| 5 | 消防系统有哪些构件？ | 是（rc=0） | comp:1920:7908、comp:1522:7891:45、comp:1522:10811~10863 等共 16 个（详单见 ask-5.stdout.txt） | 待用户填 | 待用户填 |

带引率：4/5；fail-closed 拒答 1/5（引用链守卫按设计工作——模型引召回集外自造序号即拒）。Q5 答案内容对题性存疑（模型自注「事实未明确标注消防系统」仍按块类型广列）——按约定两列留待用户核定，机器侧只记形态。

## 4. --vision 视觉补盲真机（低碳中心真跑；余两图未执行）

命令：`relate extract <图> --vision --confirm-egress --vision-max-blocks 20 --project <proj>`（走出境闸；首轮 `--confirm-egress` 确认云端出境并入审计；渲染本地、读图出网）。

| 图 | 候选块数 | 读图瓦片 | 过信注解 | vision-rejected | 备注 |
|---|---|---|---|---|---|
| 低碳中心 | 20（候选多于上限，`--vision-max-blocks 20` 截断） | 20 | 11 候选过信 → 18 个视觉补盲构件（LabelHint 归一挂名覆盖同块名全部实例） | 9（4 symbol-class 不过信：置信 0.3/0.6 低于 0.8 过信线；5 无视觉 claims） | 视觉版计数：构件 72 / 系统边 13 / 房间边 0 / 楼层边 63 / 歧义 13；对照纯规则版 54/0/0/45/2——补盲注解（Lighting/Equipment）与挂名（如「动力照明配电箱」）使系统边 0→13（lighting 12、power 1，另 4 条 system-ambiguous lighting,power 并列，不猜不吞）；成本＝qwen3-vl-plus 读图 20 瓦＋后续 ask 5 问，usage/账单未回读、无账单实数（先例③同口径，不造估算数） |
| 公交停车楼 | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | `--vision` 在 relate extract 流程后段，前置 RoomCandidates 闸 fail-closed 未达 |
| 电气总平面 | 未执行（N1） | 未执行（N1） | 未执行（N1） | 未执行（N1） | 同上 |

## 5. 门禁数字

回填（`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`，退出码取真值不接管道；全量日志 outputs/relations-acceptance-20261223/gate.log）：

```
DOTNET-TEST-RC=0
3832 通过 / 0 失败 / 36 跳过
```

基线 3821/0/47（T8 后全量门禁口径）：不劣化判定＝0 失败 + 通过数不降 → **通过**（3832≥3821、0 失败）。
逐装配（通过/失败/跳过）：TArchBridge 76/0/0、Llm 40/0/0、Report 31/0/0、Core 415/0/0、Data 1475/0/6、PerfBaseline 98/0/0、View 737/0/3、Cli 554/0/14、Acceptance 194/0/0、Acad 212/0/13。
跳过构成披露：36 项全部 live/真机/corpus 门控（Acad 13/Cli 14/Data 6/View 3——真机标本/泛化语料 local-only 不入 git，worktree 检出无之即跳；与③ 同口径 36 构成一致）。跳过 −11（基线 47→36）＝同代码（测试总量 3868 两轮恒等）下 11 项动态跳过本轮转为通过；按计数构成判读为 Acad live/BaseBind 系真机门控测试在基线跑批时被在场的外来 AutoCAD 自动化实例（14:31 起的孤儿，见 §1/§6）动态跳过、本轮清场后转绿（本轮 Acad 212 通过/13 跳过与该判读吻合）——未逐项 TRX 对账，如实并列不调和。

## 6. 已知边界与披露（如实，不调和）

- 关系证据来源＝文字/符号规则优先；系统图/回路拓扑未读（spec §1 不做）。
- 系统词表默认是 project-local 种子（非规范条文，rules/relations-default.yaml：lighting/power/fire/weak 4 系统×类档/名称关键词/编号前缀三档匹配），命中率取决于编号/名称与词表是否对得上——空系统如实列为 0，不造数。本批实测：三图合并 4 系统全 0（「交流电动机/单相二、三级电源插座/屏、台、箱、柜」均不命中种子；「动力照明配电箱」同时命中动力+照明关键词→system-ambiguous 并列不硬塞）；`--vision` 补盲挂名后才有 lighting/power 命中（§4）——词表命中率本身即如实披露点，扩词表属后续（`<agentDir>/relations.yaml` ← `--rules` 覆写通道已具备）。
- 房间边三图全 0：低碳中心 9 候选为 8 楼梯间 + 1 消防控制室（room-3120:6273）0.00m² 退化环（Unassigned conf 0.40），54 个构件均不在多边形内（含边界口径）；余两图 0 候选（N1）。房间重建以「闭合墙环＋词表房名锚点」为前提——本批电气平面图以电气专业图元为主（TDbECabletry/TDbSymbMultiLeader/TDbEFitting/TDbText），墙体/房名多在建筑底图（本轮未炸背景块；弧墙剔除 0）。
- 楼层边 NoFloor 9＝幅面 1953「屋面层电气平面图」StoreyParser 未解析出层号（floors=[] Roof）——指引 semantic storeys/confirm-storey，不硬猜（同理电气总平面幅面 floors=[] Unknown）。
- `relate extract` 对 0 RoomCandidates fail-closed exit 1 的契约在本批真数据上被触发 2/3（N1）——错误契约按设计工作，但「无闭合墙环的电气图出不了关系事实」的可用性边界如实记录；放宽房间前提属后续产品口径决策，不在本轮验收门禁内。
- 视觉补盲 fail-closed 观测：无 claims（读图未出）与低置信（0.3/0.6<0.8）一律 vision-rejected 不入边（9/20）；LabelHint 归一命中后挂 Name/Code 会覆盖同块名全部构件（如 *X18 组多实例同挂「动力照明配电箱」）——同块名同名属既定口径，块内个体差异不区分（残余边界）。
- ask 抽检 5 问 1 拒答（引用链 fail-closed：模型自造「1, 2, 3…」序号不在召回集）；拒答形态是守卫按设计工作；Q5 内容对题性存疑点已在 §3 备注披露，两列人工核定待用户填。
- 深读链环境依赖如实披露：本机 AutoCAD 2014 + 天正电气 TElec20V5 profile（桥 NETLOAD 走 TRUSTEDPATHS 信任目录）；字体门 6 个 SHX 缺失经记录在案的「忽略缺失 SHX」人工决定跳过（缺失清单照常披露、内容抽取零影响）；跑批前清掉 1 个外来 `/Automation -Embedding` 无窗口孤儿实例（仅默认 Drawing1 无存盘内容，Close(false)+Quit，不动他方真实会话）。
- 深读链（semantic scan 深读路径）副作用：在图纸目录留下 3 个 `<图>.dwg.working.dxf` sidecar（各约 15/20/27MB）；原件 mtime/SHA 未动、relate 关系产物均落 project 目录；relate/archinfo 路径按代码约定清理自己的工作副本。
- 成本口径：`--vision` 读图 20 瓦调用＋ask 5 问（qwen3-vl-plus / DashScope）；token/usage 未从响应回读，无账单实数——不造估算数（先例③同口径）。
- 其余跑批中发现的问题：无。

## 7. 脱敏两查（提交前执行）

```
grep -rlE '[A-Za-z]:[\\/]' docs/verification/relations-protocol.md   # 预期无命中（产品固定常量除外，需要时如实注记）
grep -rl "$(hostname)" docs/verification/relations-protocol.md       # 无命中
```
结果：两查均无命中（另加查用户名字串无命中；判读：无盘符路径/机名/用户名/API key/端点 URL 泄露——命令行以 `<图>`/`<proj>` 占位、环境变量以目录类别名指称；图纸真实标本内容（构件名/房间名/幅面名）按项目证据口径保留）。
