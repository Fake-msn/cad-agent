# 天正位流解码切片·设计 spec

**日期**：2026-12-23　**状态**：设计定稿待批准　**前置**：探针收口（`outputs/tarch-spike/探针报告-天正位流解码.md`）

## 0. 目标与范围

把 maiyulao-cad v11.7.0（MIT）的天正 TCH_* 位流解码能力按取码清单移植进本产品，使「②建筑信息读出」从 census 计数级升到属性级：**墙/门/窗/柱/轴网五类建筑对象 + 房间/标高**的字符串、属性值、坐标从 DWG 原生负载直接解出，不再依赖 T3 导出件或炸开物化。

**范围内**：DWG 提取层（vendor ACadSharp 负载捕获）、解码层（tarch_binary 移植）、组装层（tarch.rs 分类/label 拼装核心）、②五项信息属性级升级、golden 夹具验收。
**范围外**：TCH_ELEC*/TDbE* 电气类语义映射（留扩展钩子）、图例表行提取、DXF 路径全量支持（仅最小）、几何注入替代炸开链、黑盒二进制入 CI。

**已定分叉**（用户裁定）：建筑五类全量；提取层=vendor 源码改造；含②升级一步到位；验收基线=夹具固化（黑盒一次性产 golden，CI 离线）。

## 1. 架构（三层单向）

```
DWG/DXF 文件
   │
   ▼
[提取层] vendor ACadSharp（src/third-party/ACadSharp，锁 3.8.35）
   │  TchRawPayloadCapture: {Handle, DxfClass, RawBytes, HandleStreamBitOffset}
   ▼
[解码层] CadAgent.Core/Cad/Tarch/（纯函数，零 I/O，零 ACadSharp 依赖）
   │  TchBinaryPayload: {Stream, Properties, TextItems, PointTriples, Generation}
   ▼
[组装层] TarchAssembler（分类+label 拼装+防误报）
   │  TarchDecodedRecord[]（挂 DrawingSession 侧车，UnparsedCensus 同款持久化）
   ▼
[消费层] ArchInfoContext.Build(exploded, original, rules) 增路输入 original 的解码结果
        → ArchFacts 五项信息属性级（解不出项保持 census 级+降级披露）
```

依赖方向单向：提取→解码→组装→消费；解码层不引用 ACadSharp/DrawingSession。

## 2. 提取层（vendor ACadSharp + 负载捕获）

### 2.1 vendor 策略
- ACadSharp 3.8.35 源码整树入 `src/third-party/ACadSharp/`，删 tests/examples 瘦身；`CadAgent.Data.csproj` 的 PackageReference 换 ProjectReference。
- patch 面最小化：只加负载捕获，不改既有读取语义；上游升级时重打成本可控。
- THIRD-PARTY-NOTICES.md 追加 ACadSharp 条目（MIT 全文+版权）。

### 2.2 DWG 捕获点（已核实上游源码）
- 对象边界：`getEntityType(offset)` 中 `ReadModularShort` 读对象大小 `_size`，数据起点=`_objectInitialPos`，负载=`[数据起点, 数据起点+大小)` 整段字节。
- patch 点：`readUnknownEntity`/`readUnlistedType` 分支（未列类=天正 TCH_*），复制负载字节进收集器；每条记录带 Handle、DxfClass、**handle 段位偏移**（`_handleSectionOffset - _objectInitialPos`，2007+ 代际字符串流定位需要）。
- 收集器接口挂 reader 构造注入，不进 ACadSharp 公共 API 面。

### 2.3 DXF 路径（最小支持）
- `DxfSectionReaderBase` 未列实体创建处截留组码对序列+310 二进制组。
- 本切片 DXF 解不出时诚实降级披露（`tarchDecode: unavailable`），不假绿、不阻塞。

## 3. 解码层（tarch_binary.rs 逐 API 移植 → `src/CadAgent.Core/Cad/Tarch/`）

源基线：`outputs/maiyulao-cad-v1170`（tag v11.7.0 / e0c34b0）。**红线：只取 v11.7.0 树；main/v12 树是 AGPL 区，一行不取。**

| C# 落点 | 移植源（tarch_binary.rs） | 职责 |
|---|---|---|
| `TchBitReader.cs` | `TchBitReader`/`peek_bits` | 位级读取：BitShort/BitDouble/ModularShort/u16/UTF-16 串 |
| `TchStringStream.cs` | `find_string_stream`/`read_string_stream` | 尾部流定位（回扫 4096bit+size 哨兵+`fills_stream` 验证） |
| `TchInlineScan.cs` | `scan_byte_string_hits`/`scan_byte_strings` | 内联代际扫描：BitShort 长度+单字节、重叠择长、≥5 字节否决权、MAX_INLINE_STRING_LEN=64 |
| `TchTextCodec.cs` | `is_ciphertext`/`decode_cipher`/`decode_byte_string` | 成对密文 ⊕0x0A/0x09（仅数字认密文；GBK 形似密文不误判）、GB18030 解码 |
| `TchPointScan.cs` | `scan_point_triples*`/`points_from_triples` | 压缩 BitDouble 三元组（0=原值/1=1.0/2=0.0）、字高探针（0.5~50 合理域） |
| `TchDimension2.cs` | `extract_dimension2_run_inline`/`_stream` | TCH_DIMENSION2 专项（内联/流两族） |
| `TchBinaryDecoder.cs` | `decode_binary_payload` | 两代际判别（TrailingStreamGeneration=TDBXDATAMAP 非退化流；InlineGeneration=字节扫描+结构证据门）+总入口 |

产物契约 `TchBinaryPayload`：`{Stream(TchStringStream?), Properties(Dictionary<string,string?>), TextItems(List<string>), PointTriples(List<TchPointTriple>), InlineGeneration(bool), TrailingStreamGeneration(bool)}`。

**移植坑**（台账复用）：Rust `f64::MIN_POSITIVE`≠C# `double.Epsilon`（地板量级显式常量对齐）；RoundSig12=12 位有效数字；GBK 用 `Encoding.GetEncoding(18030)`（注册 CodePages 提供程序）。

**值域不变量**（测试钉住）：密文哨兵位丢弃（解码索引 0 和 2）；三元组与长字符串位段重叠弃三元组、短噪声不否决真位置；字高只探针不否决位置。

## 4. 组装层（`TarchAssembler.cs`，移植 tarch.rs 语义核心）

1. **类判别**：`classify_tarch_class`（TCH_WALL→Wall；TCH_OPENING/TCH_DOOR/TCH_WINDOW→Opening 合类（上游同口径，DOOR/WINDOW 之分靠 DxfClass 原文保留）；TCH_COLUMN→Column；TCH_AXIS→Axis；TCH_ELEVATION→Elevation；TCH_DIMENSION2→Dimension2；TCH_TEXT/TCH_MTEXT→Text；TCH_MULTILEADER→Multileader；TCH_DRAWINGNAME→DrawingName；TCH_SPACE→Space；TCH_EQUIPMENT→Equipment）+ TDbClassMap 既有映射并入统一；未匹配→`TchEntityKind.Custom(kindName)` 保留原文。
2. **防误报**：TCH_ 检测带前字边界（`PITCH_CIRCLE`/`SWITCH_BOX` 等普通块名不误判；上游 tarch.rs 158 行附近设计照搬）。
3. **代际路由**：TrailingStreamGeneration→流结构提取器；InlineGeneration→内联提取器（首个字符串不作几何边界）。
4. **label 拼装**：TCH_MULTILEADER 多行全保留；TCH_DIMENSION2 标注字高=纸面 3.0mm×对象自身 DIMSCALE（不看宿主）；TCH_DRAWINGNAME 图名+比例配对。
5. **电气钩子**：TCH_EQUIPMENT 解出内容（黑盒已证「TWTSYS(00000386)」）进 TextItems；TCH_ELEC* 桥架/配件语义映射**留接口不造声明**。

产物 `TarchDecodedRecord[]`：`{Handle, DxfClass, TarchKind, Layer, Label, TextItems, Properties, PointTriples, Generation, RawBytesLen, Warnings}`。
持久化：DrawingSession 侧车（UnparsedCensus 同款：SourcePath+SourceHash、二跑加载、每轮 Load 前清陈旧 sidecar）。

## 5. ②消费层（ArchInfoService 属性级升级）

`ArchInfoContext.Build(exploded, original, rules)` 增一路输入=original 的 `TarchDecodedRecord[]`：

| ②项目 | census 级现状 | 属性级来源 |
|---|---|---|
| 房间深化 | 房名/面积仅 T3 导出件成立 | TCH_SPACE 房名+面积文字配对 |
| 标高 | 计数 | TCH_ELEVATION 标高值 |
| 围护+门洞 | 碎段粒度 | TCH_WALL 中心线+厚、TCH_DOOR/WINDOW 编号+宽度 |
| 轴网 | 轴线无轴号 | TCH_AXIS 轴号文字 |
| 图例对账 | N/A | 不动（范围外） |

**降级口径**：解码不可得的项 facts 保持 census 级+`tarchDecode: unavailable` 事实回指；炸开预处理管道保留为兜底；census 与解码**分行披露不混计数**。
CLI：`archinfo extract` 输出加 `tarch` 段；新增只读查看口 `archinfo tarch <图纸>` 展示解码记录（类/句柄/label/text_items/属性）。

## 6. 错误处理

- 单对象解码抛错=该对象 warning+跳过，不断整图（205 对象不因 1 个坏对象丢）。
- 负载捕获失败/句柄错位：`tarchDecode: unavailable`+原因进 warnings，census 照旧。
- 数值安全：坐标/字高过有限性检查（NaN/∞ 丢该字段不吞对象）。
- 解码层无异常上抛边界以外：所有解析入口返回值化（Option/bool+产物），组装层容错消费。

## 7. 验收与测试

1. **golden 夹具**：一次性跑黑盒 v11.7.0（`outputs/tarch-spike/blackbox/maiyulao-cad.exe`，SHA 876cdcc2…0433）产期望值固化 `tests/fixtures/tarch-golden/`。来源图两组：elec-tdbe-01/02（电气：TCH_EQUIPMENT/引注/图名）+ ②三真图（建筑：TCH_SPACE/TCH_ELEVATION/TCH_WALL/TCH_AXIS）。golden 分两层：**全量层**=对象计数（电气 205/342，建筑图各自实测值）+类分布；**样本层**=inspect 样本的 text_items/label/抽样字段逐值。此后 CI 离线，不依赖黑盒二进制（AGPL 进程调用不入测试链）。
2. **单元**（Core.Tests）：BitReader 位级、密文对拍（含「喷淋」GBK 形似密文负例）、代际判别、防误报（PITCH_CIRCLE 负例）、字高合理域、重叠择长、哨兵位丢弃。
3. **端到端**：elec-tdbe 两图 DrawingSession→解码→侧车→计数/字符串对 golden；语料约定沿用 `CorpusTestLocator`+SkippableFact（语料缺失跳过、在场必绿不 vacuous）。
4. **②回归**：既有 arch-info 门禁全绿，未升级项输出逐字不变（census 路径零迁移）。
5. **纪律**：ACadSharp IO 测试程序集 `[assembly: CollectionBehavior(DisableTestParallelization = true)]`（reader/writer 静态表坑）；变异自检红绿证；合并前 ISTQB 审查（台账惯例）。

## 8. 批次切分（受控单任务批次，逐批门禁绿再下一批）

| 批 | 内容 | 验收 |
|---|---|---|
| T1 | vendor 引入+DWG 负载捕获+收集器测试 | 标本负载字节数=黑盒 raw_bytes_len 抽样一致 |
| T2 | BitReader+字符串流移植 | 位级单测+流定位单测 |
| T3 | 内联扫描+密文/GBK | 单测（含负例） |
| T4 | 点三元组+Dimension2 | 单测（含字高域、哨兵位） |
| T5 | 组装层（分类/label/防误报） | 单测+elec-tdbe 类分布对 golden |
| T6 | 侧车+CLI 查看口 | 端到端（01/02 对 golden 字符串） |
| T7 | ②房间/标高属性级 | 三真图重跑+census 零迁移回归 |
| T8 | ②门窗/墙/轴网属性级 | 同上 |
| T9 | golden 固化收口+全量门禁+变异自检 | ISTQB 审查后请合并指令 |

## 9. 风险披露

- vendor 后 ACadSharp 上游升级自行跟进（锁 3.8.35）。
- **TCH_SPACE 负载内容未实证**：②房名+面积只在 T3 导出件+显示图形不含文字已被证实；负载里是否有房名/面积串是本切片假设。golden 生成时先跑建筑真图黑盒——若黑盒也解不出 TCH_SPACE 房名，T7 改为「解码增强+census 并存」如实交付，不造声明。
- TCH_DIMENSION2 加密数字域若与真图有出入，T4 实证后如实修订（不造声明）。
- 图名跨条目拼装（探针 19 miss 的根因）依赖 tarch.rs label 逻辑全量移植，T5 验收点名图名串逐字断言。
- 电气类语义（桥架/配件）本切片不解，能力上限=字符串/属性/坐标可读。
- golden 来自黑盒（MIT v11.7.0 同源），期望值=事实固化非代码复制，无许可问题；黑盒二进制不入库不分发。

## 10. 许可合规

- tarch_binary.rs/tarch.rs 移植：THIRD-PARTY-NOTICES.md 追加条目（源文件→C# 落点逐项列明）。
- ACadSharp vendor：MIT 全文入 NOTICE（已核上游 MIT）。
- 取码基线恒=v11.7.0（e0c34b0）；v12 树零接触。
