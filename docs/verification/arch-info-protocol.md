# ②建筑信息读出验收协议

> 状态：协议就绪；真图跑批结果见 §1，人工抽样见 §2（待填）。
> 标本 local-only（不入 git）；产物目录 gitignored：outputs/archinfo-acceptance/。
> 实测日期：2026-12-17。样本批与全量门禁由控制器跑批，本协议只回填与披露（脱敏：仅列图名/相对路径，不落绝对路径/机名/用户名）。

## 1. 三张样本对拍表（机器跑批，差异如实）

抽取命令口径：`archinfo extract`（真机炸开链，`CADAGENT_RUNTIME=acad`）；s1 采用重跑 s1b 的数（首跑插曲见 §3）。计数以 `outputs/archinfo-acceptance/*.stdout.json` 为准。

| 样本 | 幅面数 | TCH 前→后 | Coverage | 房间 | 轴线 | 围护/交通 | 图例对账（差异行） | 残留/未归属 |
|---|---|---|---|---|---|---|---|---|
| 低碳中心+洗车房（`1114-建施-低碳中心+洗车房__t8_t8_t8.dwg`，s1b） | 1 | 2287→110 | Exploded | 0（TCH_SPACE census 10，见 §3） | 106（首跑 93） | 59278（首跑 880） | 表行解析 0 → 对账 N/A（差异行无） | 残留 110（census 披露）/ 未归属 6 |
| 公交停车楼-平面（`20241031-建筑-公交停车楼-平面图_t8.dwg`，s3） | 1 | 3474→0 | Exploded | 0 | 0 | 717 | 表行解析 0 → 对账 N/A（差异行无） | 0 / 0 |
| 总平面（`20240927-建筑-总平面图_t8.dwg`，s2） | 1 | 121→0 | Exploded | 0 | 0 | 1 | 表行解析 0 → 对账 N/A（差异行无） | 0 / 0 |

### 对拍口径（三路，差异如实不调和）

- ①图纸自带表 vs 实例计数：三样本均「表行解析 0 → 对账 N/A」——图框区未见标准「编号 尺寸 计数」表行，不为凑数硬造（成因见 §3）。
- ②census vs 提取：残留逐行写 `residual/original`＝110/2287（s1b）、0/121（s2）、0/3474（s3）。s1 的 93 轴/880 围护来自普通实体流（炸开前已可读部分）——即首跑 `s1.stdout.json`（Degraded）读数 93 轴 / 880 围护 / 16 层（其 storeys 以实体 handle 为键共 16 条）；s1b 重跑全物化读数 106 轴 / 59278 围护 / 1 层（S0）。两组数如实并列、不调和。标高（elevations）三样本均 0。
- ③人工抽样：见 §2（留空模板，待用户填）。

s1b 残留 110 条分类账（census 披露，不重试）：TCH_DIMENSION2 32、TCH_TEXT 28、TCH_EQUIPMENT 15、TCH_ELEVATION 11、TCH_ARROW 9、TCH_INDEXPOINTER 8、TCH_MULTILEADER 4、TCH_WALL 2、TCH_AXIS_LABEL 1。s1b 未归属 6 条原文＝「防火分区」×2、「622.53m」×2、「2」×2（均非房名，入未归属清单不吞）。

## 2. 人工抽样核对（待用户填）

| 样本 | 项 | 人工读数 | 机器输出 | 一致？ |
|---|---|---|---|---|
| （三样本任选，各抽 N 条） | 房名 | 待用户填 | 待用户填 | 待用户填 |
| | 面积 | 待用户填 | 待用户填 | 待用户填 |
| | 轴距 | 待用户填 | 待用户填 | 待用户填 |
| | 每层图例实例数 | 待用户填 | 待用户填 | 待用户填 |

（房名/面积/轴距/每层图例实例数 各抽 N 条；机器输出列可引 `outputs/archinfo-acceptance/<样本>/.cadagent/archinfo/arch-info-report.md`。）

## 3. 已知坑与边界（如实披露，非缺陷即设计现状）

- R1：intake 直接对源图跑会在源目录留 `.working.dxf`；②以 copy-first 规避（全局落点未改）。首轮批跑曾落 sidecar、已归档清理（`outputs/archinfo-acceptance/sidecar-cleanup/`）。
- 字体门目录发现漏天正 SYS 与 AutoCAD UserDataCache（侦察 §4.5）。
- COM/PS 中文路径勿走 argv（用环境变量或 `$PSScriptRoot`）。
- 炸不动的残留 TCH（110 级）只 census 披露，不重试（分类账见 §1）。
- **TCH_SPACE 房名不物化（机制调查，2026-12-17）**：TCH_SPACE 房间对象的显示图形**不含房名/面积文字**——原生 T8 的房名/面积住在天正空间对象语义里，`_EXPLODE` 也不物化；文字型房名配对只在 T3 导出件（16#1116 先例）成立。证据（相对名）：`outputs/text-layers-s3.txt`（s3 爆炸产物 1391 文字实体落层分布：`0-0-BORD` 504 条图签、`A-SLline` 185、`标注线` 160……无 A-SPACE 房名层文字）；`outputs/room-text-hunt-s3.txt` / `outputs/room-text-where-s3.txt`（房名字符串几乎不存在；「配电/卫生」命中全在 MTEXT 说明文本非房名标注）。→ 房间深化在原生 T8 上实测为 **census 计数级**（TCH_SPACE 计数披露：s1 首跑 census 全分类账 TCH_SPACE=10；s2/s3 炸开后残留 0、前态分类账仅总数 121/3474 未单列 TCH_SPACE 计数，如实记 N/A 不造数），文字配对通道在原生 T8 上空转。
- 图例定义行为 0：三样本图框区未见标准「编号 尺寸 计数」表行（门窗表可能不在这三张上/格式不符）——如实记「定义行解析 0、实例对账 N/A」，不造数。
- **elevations=0 / 层高为空的机制（与房间同源，2026-12-17）**：标高数值住在 TCH_ELEVATION 语义对象里（s1b 残留分类账 TCH_ELEVATION 11 条为证），`_EXPLODE` 不物化标高文字——与 TCH_SPACE 房名不物化同一机制。因此标高提取读不到文字标高（三样本 elevations 均 0），层高推断（storeyHeights）同样为空；如实记 0/空，不造数。
- s1 首跑环境插曲：首次批跑 s1 报「炸开未完成（deadline）」降级（warning 原文见 `outputs/warnings-dump.txt`），Coverage=Degraded；同图重跑 3m08s 全通（Exploded 110/2287）。归因＝环境残留（此前探针孤儿/图形修复恢复态干扰启动窗），**非产品缺陷**；炸开链本身在三样本全部走通。
- 规则表层名缺口：三样本未路由层 Top10 逐图在 warnings 列出（`outputs/archinfo-acceptance/*.stdout.json`，汇总 `outputs/warnings-dump.txt`），代表层名如 `A-DOWN`（35520 实体，s3）、`J-HATCH`（8961，s1b）、`0`（19645，s1b）、`G-HATCH`、`HT-A-Tree`、`A-DETL-PATT` 等——默认路由表系样本僵尸层分布反推，真实文字落层更广；项目级 `arch-rules.yaml` 可补，属配置不属缺陷。

## 4. 门禁数字

回填（`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`，退出码取真值不接管道）：

```
DOTNET-TEST-RC=0
3563 通过 / 0 失败 / 36 跳过
```

- 跳过 36＝live/corpus 环境门（无 CAD 会话预期内）。基线 3531/0/4，不劣化判定＝0 失败 + 通过数不降 → **通过**。
- 逐装配（通过/失败/跳过）：TArchBridge 76/0/0、Report 31/0/0、Llm 33/0/0、PerfBaseline 98/0/0、Core 387/0/0、Acceptance 194/0/0、Data 1308/0/6、Cli 510/0/14、View 735/0/3、Acad 191/0/13。

备注（脱敏两查，提交前执行）：

```
grep -rlE '[A-Za-z]:[\\/]' docs/verification/arch-info-protocol.md   # 无命中
grep -rl "$(hostname)" docs/verification/arch-info-protocol.md       # 无命中
```

两查均无命中（结果如实记录于此）；协议正文只写图名/相对路径（如 `outputs/archinfo-acceptance/…`），不含盘符绝对路径/机名/用户名。
