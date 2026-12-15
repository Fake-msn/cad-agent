# 性能与保真残余（切片 #4）协议

## 1. 性能分段根因（2026-12-15，12 图语料实跑）

- 环境：主检出本机 headless（headless Skia 1600×1000、8 CPU、.NET 8.0.34）；样本=12 图（含实测 95.8 万图元档 B户型 3.7.dwg）；**千万级未验证（如实留档）**。
- 判定口径：沿既有绝对目标（交互 <50ms / 命中 <2ms / Refined 暖帧 <150ms / 快照暖 <150ms）**仅标注不设门禁**；不承诺达标。
- 分段表（ms；`snapshotMs(暖)`/crop/draw/encode/build=暖调用，`refinedMs`=JSON **冷首帧**；数字取自基线 JSON `snapshotCropMs/snapshotDrawMs/snapshotEncodeMs` 与 `perf-4.md`，分段与 `snapshotMs(暖)` 同源取两次暖调用中总时最小的一次）：

| 图 | itemCount | buildMs | snapshotMs(暖) | cropMs | drawMs | encodeMs | refinedMs(冷首帧) |
|---|---|---|---|---|---|---|---|
| design/16#3.7.dwg | 46937 | 441.8 | 268.3 | 5.5 | 153.5 | 56.2 | 100.3 |
| design/17#3.7.dwg | 48166 | 315.4 | 179.5 | 4.2 | 78.7 | 58.2 | 82.1 |
| design/B户型 3.7.dwg | 958135 | 4965.7 | 1636.8 | 84.2 | 1493.2 | 57.6 | 1527.6 |
| design/图纸目录.dwg | 57252 | 942.9 | 336.0 | 1.8 | 115.4 | 59.8 | 131.0 |
| plumbing/水初-B户型（有签名）.dwg | 143785 | 1573.2 | 303.7 | 16.6 | 227.6 | 57.0 | 232.1 |
| plumbing/水初-地下室（退1700版）(给排水)（有签名）.dwg | 48170 | 225.7 | 149.5 | 5.3 | 81.0 | 59.6 | 83.8 |
| structure/14#_t3.dwg | 10361 | 146.5 | 76.6 | 1.3 | 19.6 | 55.1 | 21.6 |
| structure/15#_t3.dwg | 10502 | 150.3 | 78.0 | 3.8 | 19.6 | 54.0 | 22.7 |
| structure/16#_t3.dwg | 12130 | 143.9 | 73.3 | 1.7 | 20.6 | 50.0 | 22.5 |
| structure/17#_t3.dwg | 12464 | 125.0 | 76.3 | 1.3 | 18.5 | 55.7 | 21.9 |
| structure/18#_t3.dwg | 9889 | 111.3 | 71.5 | 1.0 | 15.6 | 54.3 | 21.0 |
| structure/19#_t3.dwg | 14844 | 242.0 | 83.1 | 2.9 | 23.6 | 55.8 | 26.0 |

- 根因结论（以上表为准）：
  1. **快照暖超时主因=Draw 全量逐项绘制**：B户型 3.7 draw=1493.2/暖 1636.8（约 91%）；水初-B户型 draw=227.6/303.7（约 75%）。逐项绘制随展开图元数线性放大，无瓦片/增量。
  2. **Crop 为全列表扫描**，随展开图元数近线性：84.2ms@958135 → 1.0–5.5ms@0.98–5.7 万档。
  3. **Encode 占比随像素定**：12 图同一 1600×1000 画布，encode 稳定在 50.0–59.8ms，与图元数无明显相关。
  4. 三段之和与暖总时存在残差（16#3.7 余 53.1ms、图纸目录 余 159.0ms 最大；B户型 仅余 1.8ms）——同调用内未分段开销（分段与 SnapshotWarmMs 同调用同源，残差非两次暖调用间方差），如实列出不作根因结论。
  5. 超标分布（仅标注）：Refined 超 150ms 仅 2 图（冷首帧口径 B户型 1527.6、水初-B户型 232.1；该 2 图暖实测 1482.7、226.1 亦超 150——冷/暖两种口径皆「仅 2 图」）；快照暖超 150ms 共 5 图（16#3.7 268.3、17#3.7 179.5、B户型 1636.8、图纸目录 336.0、水初-B户型 303.7），水初-地下室 149.5 擦线 PASS。buildMs 大档（B户型 4965.7、水初-B户型 1573.2）为一次性展平成本。
- 读数口径：`maxInsertDepth`=展开 RenderItem 的 Insert 链最大长度，受 `RenderModel` 深度守卫（上限 2）截断——**12 图读数全=2**，为守卫截断语义，不代表图内实际最大块嵌套深度。
- 本切片不做：瓦片/增量/异步快照、<150ms 承诺（D4-1）。

## 2. 分级阈值 tier

- 机制：`quality.tier.largeMinItems` + `quality.tier.large.{refined,interactive}`（JSON 可覆盖，Tier 节逐字段回落默认档）；**默认 `largeMinItems=0`＝永不切档（零变化）**，展开图元数 ≥ largeMinItems 才切 Large 档阈值。
- 建议值：由 `--calibrate` 产出（只建议不自动应用）；**Suggest 建议面仅 Refined 四项**（hatchMaxPoints/hatchMinAreaPx2/tinyExtentPx/simplifyStepPx），tier 阈值不在建议面（建议值未扩）。本切片默认值维持，逐档理由=默认零变化避免无依据放宽。
- 如实披露：当前超时图（B户型 3.7、水初-B户型等）未因 tier 默认值改变行为（默认不切档，与旧渲染路径逐项一致）。

## 3. 保真扩面结果

| 项 | 结果 | 证据 |
|---|---|---|
| Ellipse/Spline/Dimension/Leader/RasterImage 哈希投影 | 已扩（字段集见 DrawingSession.ProjectEntity 注释） | HashFiveTypeProjectionTests |
| 同五类签名扩面 | 已扩 | SemanticSignature_FiveTypes_CoversTypeSpecificFields |
| 整圆弧 end=0 vs 2π | 签名腿已区分（fullCircle，写出器归一化口径：负角 +2π、>2π 减 2π 倍数、恰 2π 原样保留后判 \|end-start\|≈2π）（证据等级=**SyntheticFile**；语料扫描结果：整圆弧 end=0 vs end=2π 区分腿在 12 图真实语料**无直接命中形态**，判别力证据=合成 Fact + 13 组往返不变 Theory） | 合成 Fact（SemanticSignature_FullCircleArc_DistinguishesEndZeroFromTwoPi）+ 13 组往返不变 Theory（SemanticSignature_ArcAngleForms_AreRoundTripInvariant，SyntheticFile 级、非真实语料） |
| 有理样条 Z/Weights | 文件级往返保真（证据等级=**SyntheticFile**；语料扫描结果：**真实语料 12 图不含有理样条**——顶层/全空间/Hatch 样条有理标志全 0、权重全 1） | SemanticSignature_RationalSpline_FileRoundTrip_PreservesWeights（合成文件级）；task4-coverage-probe.txt |
| 语料五类覆盖 | **Ellipse 12/12、Spline 8/12（plumbing 2 + structure 6）、Dimension 8/12、Leader 0、RasterImage 0**（顶层/全空间权重全 1，含 Hatch；task4-coverage-probe.txt 实测） | 12 图往返用例（roundtrip-corpus.md：实体数/投影哈希/语义签名 12/12 OK） |
| Dimension.Text 空串≡null 归一 | 签名腿剔字段（写盘丢空组 1→读回 null 往返不保真），与哈希腿插值口径对齐；Task 2 实测必要修正，语料 8/12 图暴露 | DxfRoundTripCorpusTests 签名构造（切片 #4 语料实测注释）；非空文本仍全覆盖（钉测不放宽） |
| 哈希值变化 | 扩面后与旧版不等（旧 overlay「来源哈希不一致」属预期，D4-5 接受并披露） | 本节披露 |

已知风险/边界披露（Task 1–6 留档事实，如实收录）：

- `Leader.HasHookline` **入签名未入哈希**：语料 0 覆盖（Leader 12 图全无），若将来出现 Leader 往返不保真会假红（签名变哈希不变）——留观。
- `ArcIsFullCircle` **三处 1-ULP 刀口**：本机实测处于安全侧，留观（升级 ACadSharp 或改动角度投影时复核）。
- `MaxInsertDepth` 受深度守卫截断语义（读数口径，见 §1）。
- tier 建议值未扩（Suggest 建议面仅 Refined 四项；机制已就位、默认 `largeMinItems=0` 零变化）。
- 扩面后哈希值与旧版不等（D4-5）。

## 4. 脱敏与未执行项

- 交付物两查（任意盘符 + 机名）：`paths-ok` + `hostname-ok`（grep 无命中；对最终提交版协议与 spec 复查，命令与输出见 task-7 报告）。
- 门禁口径差异（如实记录）：本 worktree 门禁 **3301 通过/0 失败/32 跳过**，主检出基线 3287/0/17——+15 跳过（Cli 13、Data 2）经审查逐个定性为**环境门控**（非失败、**非本切片覆盖回退**）：worktree 仅复制 standards-src 与 corpus，`outputs/tarch-t3|tarch-elec|tarch-native*|api-probe|view-closure` 等真实标本只在主检出，缺件时 SkippableFact 显式 Skip。15 个=RealT3SpecimenTests 2、RealElecT3SpecimenTests 3、UnparsedGateCliTests 7（含 4 行 Theory）、RealVisionScanE2ETests 1、SheetTilerTests 1、RealBlockFingerprintTests 1（逐名清单见 task-7-report.md 修复轮附录）；15 个所在测试文件零改动，算术闭合 3304+29=3333（3304=主检出 3287 通过+17 跳过全量；+29 新用例=3333=worktree 3301 通过+32 跳过全量）。合并结果门禁以主检出为准（实测核对完成：**3451 通过 / 0 失败 / 17 跳过**，2026-12-15，PR#49 squash 9a99d06 合并后主检出全量实跑；= 3287 基线 + 164 新用例〔含合并前 ISTQB 补强的逐字段变异矩阵等〕，跳过 17 恰回基线——worktree 的 15 个环境门控跳过在主检出真实标本在位时全部执行通过，环境门控定性获实证）。
- 未执行（均留档）：
  - **千万级图验证**：未执行（样本止于 95.8 万图元档）。
  - **属性级丢失 writer/reader 判定**：未执行（现口径为句柄/实体级定型：「丢失」=before 有 after 无，写出件类型限定配对判 writer/reader；属性粒度未判）。
  - **DxfRecordName 真实背书**：未执行（现为 .NET 类型→DXF group-0 关键字映射 Theory，非真实文件记录名背书）。
  - **verified-empty 真实路径补强**：未执行；本次 12 图实跑中 structure 6 图 census 态为 `verified-empty (trusted, no source reread)`（实测留档，补强不在本切片范围）。
