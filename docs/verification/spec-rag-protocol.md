# ③规范入 RAG 验收协议

> 状态：待回填（跑批后更新）。
> 数据来源：院《2024版电气专业标准规范大全(9月4日更新).chm》（只读样本，不入 git）；产物目录 gitignored：outputs/spec-rag-acceptance/。
> 实测日期：<回填>。分支：<回填>。

## 1. 全量入库计数（clause chm-ingest）

命令：`clause chm-ingest <chm> --unpack-dir C:/ProgramData/CadAgent/chm-unpack --project outputs/spec-rag-acceptance/proj --standards <standards-src>`；随后看 `outputs/spec-rag-acceptance/ingest.stdout.json`。

| 项 | 实测值 |
|---|---|
| 标准目录总数 | <回填> |
| 入库条款数（entries） | <回填> |
| 其中 Verified / Raw | <回填> |
| Skipped 总数 | <回填> |
| Skipped 分类（纯图/低文本/条文说明/无锚点/其他） | <回填：逐类计数 + 代表样例> |
| 含条文说明子目录标准数 | <回填> |
| 解包文件数（logs 的 unpack ok 行） | <回填> |
| 耗时 | <回填> |

## 2. 逐字抽样对拍（20 条 vs CHM HTML 源码）

方法：分层抽样 10 条 A 族 + 10 条 B 族（`clause show <id>` 取 Text；解包树内按 SourceFile 找到 HTML，GB18030 解码，独立脚本把 HTML 剥标签+解实体+去空白后检查 `去空白(Text)` 是否逐字是其子串）。脚本 throwaway：outputs/spec-rag-acceptance/verbatim-check.py（口径见下）。差异如实列出不调和。

| # | ClauseId | 族 | 一致？ | 差异说明 |
|---|---|---|---|---|
| <回填 20 行> | | A/B | 是/否 | |

一致数：<回填>/20。

对拍脚本口径（独立于 ChmHtmlSegmenter 的 Python 实现）：
```python
import re, html, sys
raw = open(sys.argv[1], 'rb').read().decode('gb18030', errors='replace')
plain = html.unescape(re.sub(r'<[^>]+>', '', raw)).replace('\u00a0', ' ')
plain = re.sub(r'\s+', '', plain)
text = re.sub(r'\s+', '', open(sys.argv[2], encoding='utf-8').read())
print('OK' if text and text in plain else 'MISMATCH')
```

## 3. 检索评测（18 条院电气常见问题 × bm25/semantic/hybrid）

口径：每问跑 `clause search <q> --limit 5 --json --mode {bm25|semantic|hybrid}`，对 top-5 逐条人工判定「是否与问题相关的条款」（是/否），命中 = top-5 至少 1 条相关。差异如实报告，不设硬门禁。

评测问题集（18 条）：
1. 低压配电系统的接地形式有哪些
2. 变压器低压侧中性点接地要求
3. 电缆桥架接地要求
4. 配电箱内导线颜色标识
5. 剩余电流动作保护器的设置要求
6. 消防用电设备配电线路的敷设
7. 应急照明配电线路要求
8. 建筑物防雷分类
9. 等电位联结要求
10. 电气竖井内电缆敷设
11. 插座回路漏电保护
12. 电动机保护电器选择
13. 电容器组投切装置
14. 电流互感器二次回路接地
15. 谐波治理与滤波器设置
16. 直流操作电源要求
17. 室外照明接地
18. 电梯供电配电要求

| # | 问题 | bm25 | semantic | hybrid | 备注 |
|---|---|---|---|---|---|
| <回填 18 行> | | 中/不中 | 中/不中 | 中/不中 | |

命中率：bm25 <回填>/18；semantic <回填>/18；hybrid <回填>/18。

## 4. 问答抽检（10 问，人工核定）

命令：`clause ask <问题> --top-k 8 --confirm-egress`（聊天 profile 与模型：<回填>：或「未执行：无可用聊天 profile」）。人工核定两列：引用是否对题、引用是否支撑答案（填 是/否/部分 + 一句话依据）。

| # | 问题 | 是否带引 | 引用是否对题 | 是否支撑答案 | 备注 |
|---|---|---|---|---|---|
| 1 | 低压配电系统的接地形式有哪些？ | | | | |
| 2 | 配电箱内导线颜色有什么规定？ | | | | |
| 3 | 防雷接地电阻限值是多少？ | | | | |
| 4 | 等电位联结如何设置？ | | | | |
| 5 | 应急照明配电线路有何要求？ | | | | |
| 6 | 电缆桥架如何接地？ | | | | |
| 7 | 剩余电流保护器应在哪些场所设置？ | | | | |
| 8 | 电流互感器二次侧能否开路、是否需接地？ | | | | |
| 9 | 消防设备供电线路如何敷设？ | | | | |
| 10 | 电气竖井布线有何要求？ | | | | |

## 5. 嵌入成本与耗时（clause embed 全量）

| 项 | 实测值 |
|---|---|
| 向量数（块数） | <回填> |
| 批次数（BatchSize=20） | <回填> |
| 嵌入总字符数（按 clause-vectors 的 TextHash 对应块字符统计或由脚本汇总） | <回填> |
| 耗时 | <回填> |
| 失败/重试（logs 统计 embed-batch failed 数） | <回填> |
| 模型/维度 | <回填> |
| 成本（口径：平台标价 0.0005 元/千 token；按中文字符≈token 上界估算＝总字符 ÷ 1000 × 0.0005 元；若平台账单可见以账单为准） | <回填> |

## 6. 门禁数字

回填（`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`，退出码取真值不接管道）：

```
DOTNET-TEST-RC=<回填>
<回填> 通过 / <回填> 失败 / <回填> 跳过
```

基线 3634/0/5：不劣化判定＝0 失败 + 通过数不降 → <回填 通过/不通过>。

## 7. 已知边界与披露（如实，不调和）

- 27 本纯图 + 8 本低文本标准无条款入库（Skipped，不做 OCR，另案）。
- 5/256 标准含「条文说明/」子目录：不入条文索引，Skipped 披露。
- B 族部分正文成图（文字承载于图片）不在文本条款内；表格/公式碎块按 `TablePresent` 旗标保留原文不还原。
- 其余跑批中发现的问题：<回填；无则写「无」>。

## 8. 脱敏两查（提交前执行）

```
grep -rlE '[A-Za-z]:[\\/]' docs/verification/spec-rag-protocol.md   # 无命中
grep -rl "$(hostname)" docs/verification/spec-rag-protocol.md       # 无命中
```
结果：无命中（脱敏判读：无用户盘符路径/机名/用户名/API key 泄露；机名查无命中）。机械注记：盘符正则唯一匹配为 §1 命令中简报逐字规定的固定解包目录常量（纯 ASCII 工具路径、不含用户信息，按逐字要求保留）。
