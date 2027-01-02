# 天正 TCH 写回管道与往返保真门禁（P1）· 设计 spec

**日期**：2026-12-30　**状态**：设计方向已由用户批准（2026-12-30）　**前置**：TCH_DIMENSION2 双路解码器已在 main（PR #65/#66）；PR #73（Batch 14–23）待合但本切片不依赖它

## 0 目标与范围

**目标**：让天正 `TCH_*` 对象能「读 → 改 → 写 → 再读」，并用可判定的门禁保证**不丢、不坏、不静默漂移**。

**首期范围内**：

- 仅 `TCH_DIMENSION2` 单类（解码器与写侧逆向最深，已有 668 条全量验证）。
- **identity 往返基线**（不改任何值）+ **等长明文字段改**（见 §5）。
- **双轨**：字节流写回器为主，真机（AutoCAD 2017 + 天正 V10 `sys21x64`）只作验证门。
- 内核基准以真机 `sys21x64` 为准（见 §4.3）。

**范围外（各自独立开 spec，不并入本切片）**：

- 变长改写（改文本、加密串数值重写）——见 §9 停损后的后续档。
- 其他 `TCH_*` 类的写回。
- TCH 可编辑字段范围与只读 `Locked` 路由的冲突裁决（P5）。
- 消费面接线：CLI/PlanPreview 闸口矩阵（P3）、布局视口与块内渲染覆盖（P4）。
- flags 条件段（`0x10`/`0x80`/`&1`）的语义补齐（P2）——但它是变长档的前置，见 §10。
- `export` 闸口接线：**保持现状不放行**（理由见 §2.6）。

## 1 已核定决策

| # | 决策 | 依据 |
|---|---|---|
| D1 | 范围含真往返（读→改→写→再读），不只做只读边界 | 用户 2026-12-30 核定 |
| D2 | 双轨：字节流写回器为主 + 真机验证门 | 用户核定 |
| D3 | 首期 = identity 基线 + 等长明文字段改（不做变长重写） | 用户核定 |
| D4 | 内核基准 = 真机 `sys21x64`，补 `sys21 ↔ sys22` 写侧差异核对，内核参数显式配置 | 用户核定 |
| D5 | 本切片只做 P1；P2/P3/P4/P5 各自独立 spec | 用户核定 |
| D6 | 原件只读不变量不变：写回一律产出**新文件**，源 DWG 永不改写（SHA 记账 + 复核） | 既有不变量 1 |

## 2 已知事实（实测/归档，spec 的事实基线）

### 2.1 写侧现状：TCH 对象写不出去

- `DwgObjectWriter` 对 `UnknownEntity` 直接 `return false`（`src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamWriters/DwgObjectWriter.cs:147`）——天正对象读成 `UnknownEntity`，写侧无路径。
- 读侧已有对称钩子：`DwgObjectReader.TchCapture`（`:52`）+ `captureTchPayload`（`:6091`）。**写侧必须新增对称的「TCH 原始载荷写回」分支。**

### 2.2 压缩：原位补丁可能不成立

- DWG section 走 LZ77：读侧 `DwgLZ77AC18Decompressor`/`DwgLZ77AC21Decompressor`，写侧 `DwgLZ77AC18Compressor`/`DwgLZ77AC21Compressor`，文件头写器 `DwgFileHeaderWriterAC15/AC18/AC21`。
- 若目标对象所在 section 为压缩态，则**无法只改字节**；只能解压 → 改 → 重压 → 重写 section/页表/CRC（即整文件重写路径）。

### 2.3 捕获不含定位信息

`TchRawPayload` 只有 `Handle`/`DxfClassName`/`RawBytes`/`LayerHandle`/`TextBytes?`/`HandleBytes?`/`ClassBytes?`/`EntityMode`/`OwnerBlockHandle`——**没有三流在文件中的绝对偏移，也没有字段级位位置**。原位补丁或位级改写都需要补记（读侧解码过程可给出位位置，需 trace 落盘）。

### 2.4 字段分布（AC1027 加密路 vs AC1018 V5 明文路）

| 字段 | AC1027（V8/V10 加密路） | AC1018（V5 内联路） |
|---|---|---|
| origin 三点 | 主数据流 `Read3BitDouble`，**明文** | 明文 |
| 方向 / 偏移（d168/d170；V5 为 d140/d148） | **文本流加密串** | 明文 double |
| 段长表（count + n×double） | **文本流加密串** | 明文 double |
| flags | **文本流加密串** | 明文 BitShort |
| `flags&2` 点表 | 主数据流 `Point2d`，**明文** | 明文（`ReadRawDouble`×2） |
| `flags&4` 文本表 | 文本流 `readString` **明文但变长** | 内联 ASCII **变长** |

现行 `TchEncDim2Decoder` 只消费 `flags&2`（点表）与 `flags&4`（文本表）；`0x10`（2 个 double）、`0x80`（count+count×double）、`&1`（SoftPointerId）**未消费未披露**，`0x40` 语义未核。

**标本分布**（arch-s1，668 条 dim2，2026-12-25 全量验证）：`flags` = 0:506 / 2:108 / 4:21 / 0x80:12 / 0xD0:12 / 0x90:6 / 6:2 / 0x50:1。由此 `flags&2` 命中 110 条、`flags&4` 命中 23 条、`0x10` 命中 19 条、`0x40` 命中 13 条。

### 2.5 内核与真机

| 项 | 值 |
|---|---|
| 已逆向（V10） | `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`，sha256 `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`（`ACDB22` = AutoCAD 2018） |
| 已逆向（V5） | `C:\Tangent\TElecT20V5\sys22x64\tch_kernal.arx`，sha256 `f610fd68da1bf872e0074f352027b851aaebeb7f0bd69772c0778f90d81910df` |
| 真机实际加载 | AutoCAD **2017** → 天正 V10 `sys21x64`，sha256 `a0159df70724fded1454e0123716d5847db6825641316f6818dcb2ee2c524b13`（**不同二进制**） |
| 已装 CAD | AutoCAD 2014、AutoCAD 2017、ZWCAD 2025 |
| 天正 V10 覆盖 | `sys19x64`–`sys24x64`（建筑/电气同 sha） |

### 2.6 编辑态与导出的现状（写回必须绕开的两处）

- 编辑态在 working DXF，而 **working DXF 已丢失 TCH 对象**（`DrawingSession` 注释原文），源 `.dwg` 永不写 → 写回必须**从源 DWG 派生**，不能从 working 派生。
- `export` 走 working→厂商 SaveAs→读回计数比对的保真双闸口，且仅 `Green` 放行。**本切片不接线 export**：TCH 对象在导出链里本就会丢，接线等于放行静默丢失。

### 2.7 天正自身的非字节保真行为（门禁必须显式登记为已知例外）

- **erased 引用回写成空 ID**（天正自身行为，不是 bug）→ 往返本就不是字节保真。
- `IsBind()` = `(flags&1) && (this+0x1E8!=0)` **读写不等价**：位已置但引用为空时写侧跳过、读侧会读 → 错位；规避＝写前 `if (this+0x1E8==0) flags&=~1`，或写侧改为 `if (flags&1) 就写`。
- `IsAssociate ≡ flags&0x80`：无风险。

### 2.8 归档中 5 项未定论（构成本切片的验证矩阵）

1. 写侧名字编码不对称（19/20 组读写槽位差恒 +8，字符串 +0x10；1 处不对称未定论）。
2. `g_nSaveTArchVer` 版本字节换算表的 if/else 链疑似漏渲染分支。
3. 通用字段表计数 i32 配对，但容器 `@+0x0C` 与真实链表是否脱节未验证（增删元素时计数与迭代数不一致 → 读端错位）。
4. 量测文本表写回顺序 `{u16 键, 字符串}`、own 版本恒写 1、**标志字读写判定不对称**。
5. 上述均标注「定论需真实标本往返验证」。

证据归档：`outputs/tch-native-decoding-20261224/`（`01`–`12` 文档 + `raw/*.c` + `roundtrip/`）。

## 3 Gate 0：前置探针（3 项，各带翻转判据）

Gate 0 全部通过才进实现；任一项不过按 §9 停损/翻转。

| 探针 | 怎么测 | 通过判据 | 翻转后果 |
|---|---|---|---|
| **G0-1 section 压缩判定** | 对 s1（AC1027）与 s3（AC1018）定位目标对象所在 section，判定是否 LZ77 压缩 | 明确得出「压缩 / 未压缩」两类结论，且两类标本各至少一条对象可判定 | 压缩 → 走**整文件重写**；未压缩 → 才允许评估**原位补丁**（省去重压与页表重写） |
| **G0-2 非 TCH 部分 identity 往返保真** | 用 vendored `DwgWriter` 把源 DWG 原样写出（不写 TCH 载荷），与源比对 | 除 TCH 对象外**零差异**（对象/句柄/头/类表/CRC），且我方解码器再读回结果与源一致 | 不过 → 整文件重写路线停损（保真兜不住），改评估「仅 COM 写回」 |
| **G0-3 写侧三流钩子可行性** | 在 `DwgObjectWriter` 增 TCH 载荷写回分支（对称于读侧 `captureTchPayload`），把读到的 `ClassBytes`/`TextBytes`/`HandleBytes` 原样写回并再读回 | identity 往返下三流字节逐字一致、我方解码结果一致 | 不过 → 字节流路线停损，改评估「仅 COM 写回」 |

**G0 产出**：一份探针报告（落 `outputs/tch-writeback-acceptance/gate0/`），逐项给结论 + 证据 + 走哪条分支。

## 4 架构

### 4.1 数据流

```
源 DWG（只读，SHA 记账）
   └─ 副本（工作区/项目目录内新文件）
        └─ 写回器：按字段计划改值（G0-1 定分支：整文件重写 / 原位补丁）
             └─ 产出 DWG（新文件）
                  ├─ 门禁①：我方解码器再读回 → 语义逐字段比对
                  ├─ 门禁②：未改对象零差异比对（整文件重写时以「除目标对象外零差异」为锚）
                  └─ 门禁③：真机验证门（AutoCAD 2017 + 天正 V10 sys21x64）
                       ├─ 打开不弹修复框
                       └─ 天正对象数 / 句柄计数守恒
                  └─ 源 SHA 复核（不变量 1）
```

### 4.2 单元划分（每个单元单一职责、可独立测）

| 单元 | 职责 | 依赖 |
|---|---|---|
| `TchWritebackPlan` | 描述「改哪些对象的哪些字段、改成什么」；纯数据、无 I/O | 无 |
| `TchFieldLocator` | 由读侧解码 trace 给出字段位位置：**三流内位偏移**两种分支都需要；**文件内绝对位置**仅原位补丁分支需要 | 读侧 trace 扩展 |
| `TchPayloadPatcher` | 位级等长改写（只改明文等长字段，不动流长度） | `TchFieldLocator` |
| `TchDwgWriterHook` | 写侧 TCH 载荷写回分支（对称于读侧捕获），含三流写回与偏移补记 | vendored ACadSharp |
| `TchRoundTripGate` | 门禁①②：再读回语义比对 + 未改对象零差异 | 我方解码器 |
| `TchLiveVerifier` | 门禁③：真机打开 + 修复框探测 + 计数守恒 | AutoCAD COM |

### 4.3 内核基准（D4）

- 写回器的字段布局参数**显式配置**（内核标识 + 偏移表 + 版本闸），不硬编码。
- 首期必须先完成 `sys21 ↔ sys22` **写侧差异核对**，范围限 `TDbDimension2` + `TEntityBase`/`TEntityFields` 写侧路径：
  - 仅偏移/版本闸差异 → 参数化吸收；
  - 结构差异 → 补 `sys21` 逆向（证据落 `outputs/`，观察/推断/未知分开标注）。

## 5 首期可改字段（等长明文）

| 字段 | AC1027 | AC1018 | 等长 | 首期 |
|---|---|---|---|---|
| origin 三点 | 主数据流明文 `BitDouble` | 明文 | 是 | **纳入** |
| `flags&2` 点表坐标 | 主数据流明文 `Point2d` | 明文 | 是 | **纳入** |
| 方向 / 偏移 | 加密串（改值需重加密，串长可能变） | 明文 double | AC1018 是 | **仅 AC1018 纳入** |
| 段长表 | 加密串 | 明文 double | AC1018 是 | **仅 AC1018 纳入** |
| flags | 加密串 | 明文 BitShort | AC1018 是 | **仅 AC1018 纳入**（且受 §2.7 `IsBind` 规避约束） |
| `flags&4` 文本表 | 明文但**变长** | 变长 | 否 | 不纳入（变长档） |
| `0x10` / `0x80` / `&1` 条件段 | 未消费 | 未消费 | — | 不纳入（P2 前置） |

**首期硬约束**：任何改写都不得改变三流长度；改写前后对象数据区**长度与位布局不变**（仅值变）。

## 6 保真门禁

### 6.1 三档断言

| 档 | 断言 | 失败动作 |
|---|---|---|
| ① 语义 | 我方解码器再读回：被改字段等于目标值；未改字段与源逐字段相等 | fail-closed 拒绝交付 + 审计留痕 |
| ② 结构 | 除目标对象外零差异（对象集合、句柄、头/类表、CRC）；目标对象数据区长度与位布局不变 | 同上 |
| ③ 真机 | AutoCAD 2017 + 天正 V10 `sys21x64` 打开**不弹修复框**；天正对象数与句柄计数守恒 | 同上 |

### 6.2 已知例外（显式登记，不算失败）

**适用范围**：仅当写回经**天正写侧重序列化**（COM / 天正 `DwgOut`）时适用。字节流原样写回路径**不适用**——该路径下 identity 往返必须字节一致，出现引用差异即判失败。

- erased 引用回写成空 ID（§2.7）——门禁②对「引用字段」改用**语义等价**而非字节相等。
- `IsBind` 读写不等价——写前按 §2.7 规避；规避本身要在门禁①里可观测。

### 6.3 真机门的环境风险与处置

已知：CAD 2017 授权提示框（Nonvalid Software）反复弹会阻自动化存盘；本会话 UAC 提权不可用。**不设「绝不尝试」**：允许尝试 + 看门狗（超时上界 ≥3600s 量级）+ 一次性人工指引 + 误拒时明文排障信息；真机门不可用时**不降级为「通过」**，而是标记为「未验证」并阻断交付。

## 7 验证矩阵（对应 §2.8 五项未定论）

| # | 待定论项 | 首期验证方式 | 结论落点 |
|---|---|---|---|
| V1 | 写侧名字编码不对称 | identity 往返 + 改名字字段的等长用例（若首期不改名，则以「未改名字字段零差异」间接约束） | 归档 + spec closure |
| V2 | `g_nSaveTArchVer` 分支 | 往返后版本字节与源一致；跨标本（AC1027/AC1018）各一例 | 同上 |
| V3 | 字段表计数 `@+0x0C` | identity 往返下字段表逐条一致；含「非零 fieldCnt」的合成用例 | 同上 |
| V4 | 量测文本表写回顺序 / own 恒写 1 / 标志字不对称 | identity 往返下文本表逐条一致（首期不改文本，但必须**不因写回而变**） | 同上 |
| V5 | `IsBind` 错位 | 构造「位已置但引用为空」的合成载荷，验证规避后往返不错位 | 同上 |

## 8 测试策略

1. **合成位流单测**（Core，零 I/O）：`TchPayloadPatcher` 等长改写的位级正确性；越界/截断/非有限/长度变化即拒绝；每个用例遵循「改坏 → 必红 → 还原」。
2. **identity 往返**（Data，标本在场必真断言、缺席 `SkippableFact`）：s1（AC1027，668 条 dim2）、s3（AC1018，136 条）、elec-tdbe-01（AC1018，6 条）——三流字节逐字一致 + 解码结果一致。
3. **等长改写往返**：按 §5 表逐字段（AC1027：origin + `flags&2` 点表；AC1018：加方向/偏移/段长/flags），断言「被改字段等于目标值 + 其余零差异」。
4. **门禁单测**：三档断言各自的失败路径（造坏数据 → 门禁必须拒），含「真机门不可用 → 标记未验证并阻断」。
5. **变异自检**：对每条门禁做一次「改坏生产代码 → 对应测试必红 → 还原」实证，写进报告。
6. **门禁**：相关测试项目全绿；合并前另派 C# 测试 ISTQB 审查（本项目固定合并门禁）。

## 9 停损与翻转

| 触发 | 动作 |
|---|---|
| G0-1 判定 section 压缩 | 走整文件重写；原位补丁分支不进实现 |
| G0-2 非 TCH 部分 identity 往返不保真 | **整文件重写停损**；改评估「仅 COM 写回」（写侧由天正负责，我方只做再读回验证） |
| G0-3 写侧三流钩子不可行 | 字节流路线停损；同上改评估 COM |
| 真机门长期不可用（授权/弹框） | 不降级为通过；标记未验证 + 阻断交付，升级为人工门禁议题 |
| 首期发现等长改写仍改变流长度 | 该字段退出首期范围，记入残差，不放宽门禁 |

**不变的红线**：任何情况下不得改写源 DWG；不得因门禁不可用而放行交付；不得把「未验证」记为「通过」。

## 10 与其他切片的关系

- **P2（flags 条件段补齐）**：变长档的前置。`0x10`/`0x80`/`&1` 未消费时，写侧若不按条件段写出，往返必然漂移——因此**变长档必须在 P2 之后**。
- **P3（CLI/PlanPreview 闸口接线）**：独立；本切片不动闸口。
- **P4（布局视口 / 块内渲染覆盖）**：独立。
- **P5（TCH 可编辑字段范围）**：依赖本切片管道；首期只暴露「等长明文字段改」这一最小编辑面，且不改只读 `Locked` 路由语义。
- **PR #73（Batch 14–23）**：不阻塞本切片；但本切片的真机门与标本口径应在其合并后复核一次（标本集与 overlay 结构可能变）。

## 11 披露与风险

- 本 spec 的可行性**尚未被证明**：Gate 0 三项探针是前置条件，不是实现细节。
- 已逆向内核（`sys22x64`）与真机内核（`sys21x64`）不同二进制；§4.3 的差异核对未做，结论未知。
- §2.8 五项未定论在首期只做「不因写回而变」的保守验证，不承诺定论。
- 天正自身非字节保真（§2.7）意味着「字节级完全保真」不可作为目标；门禁以**语义等价 + 结构零差异（引用字段除外）**为准。

## 12 Closure 实测（2026-12-31，P1 收口；不改写上文设计/决策）

本节只追加 P1 实测结果与残差披露，不改写 §0–§11 的原文。完整证据见 `outputs/tch-writeback-acceptance/closure/report.md`（gitignored）。

### 12.1 验证矩阵 V1~V5 实测结论（§7 落点）

测试：`tests/CadAgent.Data.Tests/Writeback/TchVerificationMatrixTests.cs`（8 条：5 条标本 `[SkippableFact]`（V1、V2×2、V3 真实标本、V4 真实标本） + 3 条合成 `[Fact]`（V3 / V4 / V5 合成））；
复跑 `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~TchVerificationMatrix" -v minimal --logger "console;verbosity=detailed"` → **8 通过 / 0 失败 / 0 跳过**。
口径背景：本实现的写回整段 `RawBytes` 原样写回（不重序列化字段/句柄流），identity 下三流逐字节不变为硬断言。

| # | 结论 | 实测要点 |
|---|---|---|
| V1 名字编码 | 通过（不改名的间接约束） | s1 441 条 + s3 893 条名字载荷（`TCH_TEXT`/`TCH_DRAWINGNAME`/`TCH_MTEXT`/`TCH_MULTILEADER`，全部可解）四流逐字节零差异 + 解码几何按位相等；**正向改名未做**（首期无改名编辑面） |
| V2 版本字节 | 通过 | AC1027（s1）dim2 668/668 可解，ver 全 10、ver18 全 `0x11`（V8 密钥表）、ver2=2；AC1018（s3）dim2 136/136 可解，ver 全 5、ver2 全 1；两侧逐值相等，文档头版本不变；`g_nSaveTArchVer` 漏渲染分支仍未定论 |
| V3 字段表 | 通过（真实标本恒 0 + 非零合成 fail-closed，口径已声明） | s1+s3 共 804 条 dim2 全部 fieldCnt=0、三流逐字节不变、解码视图逐字段相等；合成 fieldCnt=1 时 `TchDim2V5Decoder.cs:55` 与 `TchEncDim2Decoder.cs:108` 均 fail-closed 拒绝（不 coerce）→ 真实写回路径不可达（编辑 API 对非零 fieldCnt 的任何编辑亦 fail-closed 拒绝）；fieldCnt=0 正对照可解。字节原样写回与门禁的 identity 证据由 Task 4 真实标本测试覆盖（`TchIdentityRoundTripTests` / `TchRoundTripGateSpecimenTests`），合成用例不以「空编辑原样返回」作证据 |
| V4 量测文本表 | 通过 | s1 23 条（34 项）+ s3 1 条（1 项）`flags&4` 载荷键/文本/顺序逐条一致、flags 与文本流字节不变；合成路径仅改 `origin.x` 时文本表/flags 不变、变化位全在该字段区间 |
| V5 `IsBind` | 通过（合成载荷；写回路径天然规避） | 合成 `flags=5`（`&1` 位已置）且 `HandleBytes=null`（引用为空）：解码不错位；等长改写 `origin.x` 后 flags 仍 5、引用仍空（不凭空写引用）、其余字段与文本表不错位、门禁带计划通过。原理：写侧逐字节照抄 `RawBytes`（`DwgObjectWriter.cs:199/:348`），不重序列化引用（identity 字节不变由 Task 4 真实标本测试覆盖） |

### 12.2 三项目全量门禁（2026-12-31 实测）

| 项目 | 结果 | 跳过说明 |
|---|---|---|
| Core | 1262 通过 / 0 失败 / 0 跳过 | — |
| Data | 1888 通过 / 0 失败 / 6 跳过 | 6 条为既有标本/语料缺席跳过（Census ×3、DxfRoundTripCorpus、RealBlockFingerprint、SheetTiler），与写回无关 |
| Adapters.Acad | 223 通过 / 0 失败 / 25 跳过 | 25 条为既有 `RequiresAutoCAD` 真机类 Skip（探针不可用 / 既有 `acad.exe` CUIX 竞态守卫 / 未设 `CADAGENT_RUNTIME=acad`），含 `Verify_RealAutoCad_NoRepairDialog_CountsPreserved` |

### 12.3 残差披露（未闭合项；均未以「通过」冒充）

1. **门禁③ 真机 Verified 证据缺失**：既有 `acad.exe`（PID 3164，2026-12-25 启动，未启停）触发 CUIX 竞态守卫 → 真机用例 Skip；直接 `Verify` 实测 `Verified=false, Blocked=true`（原文：「检测到已有 AutoCAD 进程：并发实例共享用户配置会竞态损坏 CUIX…」）。按 §6.3 / §9 保持阻断，需人工关闭该实例后在 `CADAGENT_RUNTIME=acad` 重跑取证据。
2. 修复弹框标题针（`TchLiveVerifier.RepairDialogTitleNeedles`）为启发式词针，未用真机损坏样本校准。
3. N7/N10 属 PR#73 复审后续 ticket，不在本切片。
4. `Ver18Set=18` 的 sys21 端特判未复核（依据为 V10 标本实测 + sys22 内核特判 + 写侧 `g & 0xff` 逻辑）；`g_nSaveTArchVer` 运行时置值未追。
5. elec01/elec02 写侧对象队列重复句柄 `Material`（handle 358 / 135591）**根因已定位（2026-12-31，P1 Task 1，零行为变更）**：两标本均归 **(b) 写侧多路径入队**——读侧零条 `Repeated handle found` 告警（文件本身无重复句柄定义），同一 `Material` 实例被两个不同字典同时作为条目引用（elec01 `0x166` ← `writeDictionary(owner=0x15D)` + `writeDictionary(owner=0x118C5)`；elec02 `0x211A7` ← `writeDictionary(owner=0xD)` + `writeDictionary(owner=0x70F56)`），写侧 `enqueueValidObject` 按条目入队、5 处入队路径互不去重，`registerObject` 的 `Map.Add` 抛重复键。诊断通道 `TchWritebackService.diagnoseDuplicateHandle` 已落地（`outcome.Notes` 区分「根因(a) 文件本身重复」/「根因(b) 写侧多路径入队」，各带十六进制句柄、类型全名与入队来源；两侧无证据时显式「根因未判定」）。**复审修正（2026-12-31）**：(a) 判据收紧为「写崩句柄是读侧为被降级重复句柄对象重新分配的句柄」（读侧 `CadDocumentBuilder` 补丁 notify `TCH-READ-DEGRADED duplicate=… new=… type=…`）——被降级对象句柄必被清零重分配，「写崩句柄 == 告警句柄」不可达；证据不足保留「根因未判定」第三态；同句柄读/写两侧证据必须同时进 Notes；写崩仍 fail-closed、Reason 逐字不变、不产出文件。**最小去重已落地（2026-12-31，P1 Task 2）**：写侧 `enqueueValidObject` 按句柄去重（**同一实例**多路径可达只入队一次 + notify `TCH-DUP-ENQUEUE-SKIP`，成功路径也进 `outcome.Notes`；同句柄不同实例不去重、继续 fail-closed），并新增读侧重复句柄闸 `RejectOnReadSideDuplicates`（读侧出现 `Repeated handle found` / `TCH-READ-DEGRADED` 即 fail-closed、不产出文件）；两标本 identity 往返已可写回（elec01 205/205、elec02 342/342，门禁①②通过），该残差就此闭合。证据：`outputs/tch-writeback-acceptance/gate0/dup-handle-diagnosis-elec01.txt`、`dup-handle-diagnosis-elec02.txt`（gitignored）。
6. AC1018 文本保真未判定（s3 模型空间无文字；既有实证 `DwgWriter` AC1018 写中文有损、AC1027 保真）；门禁对 AC1018 文本差异只记 `Notes` 不判失败。
7. 保守验证的边界：V1 正向改名、V3 非零 fieldCnt 真实标本、V4 天正自身写侧顺序/own 恒写 1/标志字不对称、V5 重序列化写侧均未做（§7 允许；首期不改名、不重写文本表、不重序列化引用）。
8. 门禁② 口径：对象集合/句柄/类型直方图/文本值/类表不覆盖头变量与 CRC（CRC/页校验和由真机门③承担）；spec §6.1 的「CRC」措辞是计划侧笔误，实现不含。
9. 门禁③ 是 opt-in：未注入 `liveVerify` 的 `WriteIdentity`/`WriteWithPlan` 返回 `Ok=true` 不含真机门；`Ok=true` 不等于「真机已验证」，由调用方（P3 接线）负责注入。
10. `TchKernelParams` 为已核实基线登记，**尚未被写回路径消费**（P1 字节透传不依赖内核参数；P2+ 重序列化写回必须接入）。
11. 字节透传路径不重序列化参考/句柄流（故不存在 `IsBind` 等写侧重排错位风险）。

### 12.4 可改字段命中率实测（Task 6 数字，本任务未改）

s1 1634/2302（71.0%）、s3 1990/2004（99.3%）、elec-01 49/55（89.1%）；系统性不可改唯一来源为 `origin.z`（三标本全 `Selector=2` 压缩零），另 s3 有 14/136 条 `dir` 为 `Selector=2`；AC1027 加密路 dir/off/segment 无 span（仅 AC1018 纳入）。详见 `task-6-report.md` §4。

## 13 隐患收口波（2026-12-31，P1 之后；只追加，不改写 §0–§12）

触发：复盘 P1 的 13 条 Rulings 时发现四条隐患，逐条落到代码核对后由一次性探针（9 个标本读→写→读回）量化。
证据：`outputs/tch-writeback-acceptance/hazards/report.md`（gitignored）。

### 13.1 探针实测（修复前）

| 现象 | 实测 |
|---|---|
| 对象层静默丢失（门禁② 全绿、Ok=true） | s1：EvaluationGraph 2、BlockRepresentationData 2、DynamicBlockPurgePreventer 5、动态块子对象 31、VisualStyle 25；s3：BlockRepresentationData 240、DimensionAssociation 6、EvaluationGraph 8、动态块子对象 45、VisualStyle 3、CadDictionary 1333→1330、XRecord 703→700；notext 另 Layer 455→454 |
| 写侧可挽回项 | 打开 `WriteDynamicBlockData` + `WriteShapes` 后动态块全套挽回，s1/s3 读回无损坏；仅剩 VisualStyle / DimensionAssociation / AC1018 TableEntity / 连带字典与 XRecord |
| 写侧丢弃实体 | extra-notext（AC1018）含 `TableEntity=8` 被丢，门禁② 报 `doc-type-histogram-differs`（报错指向门禁而非根因） |
| AC1018 文本差异 | s2/s3/jt19 门禁② `notes=[]` → 本语料无实际文本有损（机制缺失仍需补） |
| `IsValid=false` 分支 | 9 个标本全部 0 命中 |

### 13.2 政策（用户裁定）

- **内容级丢失必拒**：整实体 / 整表 / 整对象 / 表条目丢失 → 写前闸 fail-closed，点名层级、类型与句柄，不产出目标文件。
- **装饰/关联性有损登记放行**：仅 `ACadSharp.Objects.VisualStyle` 与 `ACadSharp.Objects.DimensionAssociation`；放行但强制把实际丢弃清单（含归属连带句柄）写进 `TchWritebackOutcome.Dropped`，不允许静默。
- **动态块与 Shape 默认写出**：写侧配置 `WriteDynamicBlockData=true`、`WriteShapes=true`，写前闸与写侧共用同一份配置。

### 13.3 修复

1. **写侧丢弃判定同源化**：新增 `ACadSharp.IO.DwgWriteDropPolicy`（vendored 补丁），把 `DwgObjectWriter` 的三条丢弃分支（`isEntitySupported` / `skipEntry` / `writeEntries`）提取为纯函数，写侧与写前闸共用；`CadDocument` 增 internal `AllCadObjects`。重构前后 9 个标本的丢弃集合、计数与失败原因逐项一致。
2. **写前闸（写侧丢弃闸）**：`TchWritebackService.findWriteSideDrops` 枚举实体 / 非图形对象 / 表条目，按 `TchWritebackLossPolicy` 分类；硬拒项 fail-closed，登记项进 `outcome.Dropped`。
3. **门禁② 补对象层对账**：`TchDocumentSnapshot.Objects`（非实体对象 `类型全名|句柄|名称`）强等；登记放行项按**句柄级**豁免（G3-2 后：drop 自身句柄 + 归属连带句柄，被丢对象的扩展字典及其条目、递归；不再按类型豁免），无法归属的缺失一律判 `doc-object-set-differs`。
4. **门禁观察项可见**：`TchWritebackOutcome.Notes` 回传门禁①② 的非判定观察项（成功路径亦回传），消除「只记录 = 只丢弃」。
5. **源文件只读护栏改内容级**：`isSameContent`（源与输出 SHA256 相同即判同一文件）在最早点拦截，覆盖符号链接 / 目录 junction / 8.3 短名 / 副本等路径字符串比较挡不住的别名。
6. **门禁③ 不得静默降级**：新增 `TchLiveGateState`（`NotInjected` / `Verified` / `Rejected`）随结果回传；新增交付入口 `WriteForDelivery`，未注入 `liveVerify` 即 fail-closed。

### 13.4 对 §12.3 的覆盖关系

- §12.3-6（AC1018 文本只记 Notes 不判失败）：**仍不判失败**，但 Notes 现随 `outcome.Notes` 回传调用方（不再在服务边界被丢弃）。
- §12.3-8（门禁② 口径）：对象层现已覆盖；**类表仍未覆盖**（措辞以本节为准）。
- §12.3-9（门禁③ opt-in）：库级调用仍为 opt-in，但结果明示 `LiveGate=NotInjected`；交付必须走 `WriteForDelivery`（未注入即阻断）。

### 13.5 本波新增残差

1. **连带归属按扩展字典归属判定**：若某连带对象同时被存活对象引用，豁免可能掩盖该存活对象的损失（未做引用图分析）。
2. **表条目层丢弃分支当前不可达**：ACadSharp 表条目对 DWG 恒有效（Invalid 分支不可达），且无第 10 种表条目类型（Unsupported 分支无真实类型）；extra-notext 的 `Layer 455→454` 根因未定位，现由门禁② 对象层 fail-closed 兜住。
3. **对象枚举基于文档注册表**（`_cadObjects`）：实测覆盖表条目与字典，但未对「注册表遗漏」做显式表枚举兜底。
4. **符号链接护栏用例本机无权限跳过**；内容级护栏由「字节相同副本」用例证明。
5. **Shape 写出未在含 Shape 的真实标本上验证**（本语料 0 个 Shape）。
6. **extra-arch1p 写回仍不可用**：写后 498 条 TCH 载荷缺失（门禁① fail-closed），根因未定位。
7. **登记放行意味着交付图会丢 VisualStyle / DimensionAssociation**：调用方必须读 `outcome.Dropped` 自行判断是否接受。

## 14 残差收口波（2026-12-31；只追加，不改写 §0–§13）

依据用户裁定「三条残差按建议执行（②-A/②-D → ①-C → ①-A → ②-B → ③，含各条结尾建议）」。

### 14.1 三条残差的根因（实测）

| 残差 | 根因（实测） |
|---|---|
| arch1p 门禁① 498 项失败 | `CadWriterBase.Write()` 每次写出前调 `CadDocument.UpdateDxfClasses(...)`，其内部**无条件** `Classes.ResetClassNumbers()`（`DxfClassCollection` 按字典插入顺序把类号重排为 500..N）。TCH 载荷按字节原样写回（内嵌源类号），重排后文件类表与对象内类号错位：读回时对象被映射到别的类 —— 97 条映射到已知类型解析失败被丢弃（`missing`），401 条映射到别的未列类（类名被改，`unmodified-changed`）。s1/s3 类号本就与插入顺序一致（重排为恒等）故未暴露。决定性实验：临时禁掉重置后 arch1p identity `ok=True 3257/3257`（改动已还原）。 |
| VisualStyle / DimensionAssociation 被丢 | `DimensionAssociation` 写侧**已有** `writeDimensionAssociation`（与读侧 `readDimensionAssociation` 对称）只是被 `skipEntry` 挡住；`VisualStyle` 写侧**无**写出实现。二者被无条件跳过。 |
| 门禁③ 无 Verified 证据 | `AcadRuntime` 自启实例 + `VendorGuard.EnsureNoForeignInstance`（存在任何 `acad` 进程即拒绝），此前既有 acad.exe（他人会话）在跑 → 必然阻断；判据仅「不弹修复框 + 计数守恒」，无逐对象证据。 |

### 14.2 本波修复

1. **①-C/①-A 类号不变量**：`CadWriterConfiguration.PreserveClassNumbers`（vendored 开关，默认 false 保持上游行为；启用时保留源类号、新增类撞号即抛异常 fail-closed）与 `CadWriterBase.updateDxfClassesPreservingClassNumbers`；写前闸 `validateClassNumbers`（源类号必须唯一且 ≥500；未启用保留且重排会改类号时 fail-closed 并说明原因）；门禁② 增 `TchDocumentSnapshot.ClassNumbers`（`DxfName=ClassNumber` 强等，失败码 `doc-class-numbers-differ`）；写回配置默认启用保留。
2. **②-A DimensionAssociation 写出**：从写侧跳过表移除（`DwgWriteDropPolicy.GetObjectDrop` 不再列它）；门禁② 对象层为其加**字段指纹**（`|fp=...`，只覆盖 DWG 往返承载字段：`AssociativityFlags` / `IsTransSpace` / `RotatedDimensionType` / `Dimension` 句柄 / 四点引用 `ObjectOsnapType`+`Geometry` 句柄），同句柄字段不同即报 `doc-object-fields-differ`。
3. **②-B VisualStyle 原始字节直通**：读侧 `DwgWriteDropPolicy.IsRawPassthroughClass`（目前仅 `VISUALSTYLE`）判定 → `captureRawObjectPayload` 捕获对象数据区 + 三流位长 → `DwgReader.RawObjectPayloads`/`RawObjects`；写侧 `RawObjectWriteback` 提供器（按文档弱关联）+ `writeRawObjectData`；`writeObject` 直通时补扩展字典入队（`obj.XDictionary`，否则字典与其条目连带丢失）；`GetObjectDrop` 增 `rawPassthroughAvailable`。
4. **②-D 交付显式确认**：`WriteForDelivery(..., allowRegisteredLoss = false)`；`describeUnacknowledgedRegisteredLoss` 在写前拦截并回传 `Dropped`（未确认即 fail-closed、不产出目标文件）。
5. **③ 判据补强 + 证据**：`TchLiveBaseline.SampledHandles`（模型空间句柄抽样：UnknownEntity ≤32 + 常规实体 ≤32，按句柄排序均匀取）+ `ITchLiveCadSession.ResolveHandles`（`Document.HandleToObject` 逐句柄可解析）+ `Verify` 判据 3（抽样命中率 <100% 即阻断；基线实体 >0 而抽样为空亦阻断——判据不得静默失效）。真机实跑（AutoCAD 2017）：`Verify_RealAutoCad_NoRepairDialog_CountsPreserved` 通过（35 s，无修复框、计数守恒、抽样全命中）；交付全链路 `WriteForDelivery` → `ok=True liveGate=Verified written=3474/3474 dropped=0`（产物 `outputs/tch-writeback-acceptance/hazards/live-delivered-s3.dwg`，1435677 字节）。

### 14.3 门禁与测试

- 新增 `TchClassNumberGateTests`、`TchObjectPassthroughTests`；更新 `DwgWriteDropPolicyTests`、`TchWriteSideDropGateTests`、`TchRoundTripGateSpecimenTests`、`TchWritebackDeliveryGateTests`、`TchLiveVerifierTests`。
- 全量门禁结果见 `outputs/tch-writeback-acceptance/hazards/final-gate3.log`（收口时回填数字，见 §14.5）。

### 14.4 本波后仍存在的残差

1. 类号保留只校验「唯一且 ≥500」；源类号 <500 或重复 → 写前闸 fail-closed（不写崩，但该类文件仍不可写回）。
2. VisualStyle 直通依赖读侧捕获：读取后由调用方新增的 VisualStyle 无捕获 → 仍按 Unsupported → 登记放行（进 `outcome.Dropped`）。**门禁② 豁免已改为句柄级（G3-2，2026-12-31）**：仅豁免登记 drop 的 `Handle` 与 `CollateralHandles`，类型豁免恒空——有捕获+无捕获混合场景下，已捕获的同类 VisualStyle 若丢失仍会被门禁② 判 `doc-object-set-differs`（不再被类型级豁免掩盖）。
3. 直通对象只补扩展字典入队；其 reactor 引用对象仍由各自 owner 写出（与本波前相同）。
4. 字段指纹只覆盖 DimensionAssociation；其余对象仍为「类型+句柄+名称」存在性对账。
5. 门禁③ 句柄抽样上限 64（UnknownEntity 32 + 其他 32），非全量逐句柄；`HandleToObject` 未命中即阻断。

### 14.5 全量门禁（收口实测）

`dotnet test CadAgent.sln`（最终代码树；日志 `outputs/tch-writeback-acceptance/hazards/final-gate3.log`，`FINAL_GATE_EXIT=0`）：

| 项目 | 通过 | 失败 | 跳过 |
|---|---|---|---|
| Core | 1262 | 0 | 0 |
| Data | 1971 | 0 | 7 |
| View | 927 | 0 | 3 |
| Cli | 615 | 0 | 14 |
| Adapters.Acad | 226 | 0 | 25 |
| Acceptance | 194 | 0 | 0 |
| PerfBaseline | 98 | 0 | 0 |
| TArchBridge | 76 | 0 | 0 |
| Llm | 43 | 0 | 0 |
| Report | 31 | 0 | 0 |
| Adapters.Zwcad | 16 | 0 | 0 |
| **合计** | **5459** | **0** | **49** |

- 较上一波基线（5436 / 0 / 49）：**+23 通过、跳过不变**。新增测试文件：`TchClassNumberGateTests`、`TchObjectPassthroughTests`；既有用例扩充：`DwgWriteDropPolicyTests`、`TchRoundTripGateObjectLayerTests`、`TchWritebackDeliveryGateTests`、`TchLiveVerifierTests`、`TchWriteSideDropGateTests`、`TchRoundTripGateSpecimenTests`。
- Data 的 7 条跳过 = 既有 6 条标本/语料缺席 + 符号链接用例本机无权限；Acad 25 条与 Cli 14 条为既有真机/标本缺席跳过，与本波无关。

## 15 合并前 ISTQB 审查与修复（PR #75，2026-12-31）

审查范围：`feat/tch-writeback` 待并入 main 的代码（分支全量 diff + 最新提交 `7894011`），按 ISTQB 准则（测试判别力 / 断言有效性 / 边界与负向覆盖 / fail-closed 契约 / 测试命名与 AAA）。

| 级别 | 编号 | 发现 | 处置 |
|---|---|---|---|
| Important | I-1 | 同句柄仅字段指纹变化时同时报 `doc-object-fields-differ` 与 `doc-object-set-differs`（同根因双码，会误导为「对象集合变化」） | 修：集合比较剔除已判字段差异的句柄；测试补 `DoesNotContain doc-object-set-differs` 断言 |
| Important | I-2 | 判据 3（句柄抽样对账）在 `SampledHandles` 为空时静默跳过（违反「未验证即阻断」原则） | 修：基线实体数 >0 且抽样为空 → 阻断；补两例（有实体空抽样阻断 / 0 实体空抽样通过）；既有 9 例假基线补抽样句柄 |
| Minor | M-1 | §14.4-2 把「未捕获 VisualStyle」写成 HardReject（实为 Unsupported → 登记放行 + 门禁② 按类型豁免） | 修：措辞改正并披露混合场景豁免可能掩盖其它意外丢失（历史记录；该披露项已由 G3-2 句柄级豁免闭合，见 §14.4-2） |
| Minor | M-2 | 报告 §9.6 同上 | 修 |
| Minor | M-3 | 字段指纹仅覆盖 DimensionAssociation；其余对象仍为存在性对账 | 披露（§14.4-4） |
| Minor | M-4 | `CadWriterBase` 类号冲突抛异常、`RawObjectWriteback` 类名不一致抛异常无单测 | 披露（vendor fail-closed 路径，未单测） |
| Minor | M-5 | 测试对 `WriteForDelivery` 登记放行确认只做判定函数层验证（标本已无登记放行项） | 接受（分支逻辑由 `describeUnacknowledgedRegisteredLoss` 三例覆盖） |

修复后定向测试：`TchRoundTripGateObjectLayerTests` 7/7、`TchLiveVerifierTests` 19/19；全量门禁复跑 `dotnet test CadAgent.sln`：**5461 通过 / 0 失败 / 49 跳过**（`final-gate4.log`，`FINAL_GATE_EXIT=0`；较 §14.5 +2 通过 = 新增两例抽样 fail-closed 用例，Adapters.Acad 226→228）。

## 16 G3-7 AC1018 `TableEntity` 写侧口径定案（2026-12-31，P1 Task 3；只追加，不改写 §0–§15）

### 16.1 定案：选项 b——明确不支持 + fail-closed（不做选项 a）

`DwgWriteDropPolicy.GetEntityDrop`（`src/third-party/ACadSharp/ACadSharp/IO/DwgWriteDropPolicy.cs:86-88`）对 `TableEntity when version < ACadVersion.AC1024` 判 `EntityDropKind.Unsupported`，reason 含「{version} 不支持 TableEntity，需 AC1024+」；写侧 `isEntitySupported` 与写前闸共用同一判定（零漂移），写前闸按内容级丢失 fail-closed 且不产出目标文件。**本次不改判定语义**，只补判别力测试与写前闸文案的 reason 透传。

**定案理由（写侧真根因）**：写侧 pre-R2010 分支直接 `throw new NotImplementedException()`（`DwgObjectWriter.Entities.cs:2841`，分支范围 `:2753-2842`）；现有 `writeTableCell`（`:2535-2602`）是 R2010+ 单元格式，与读侧 AC1018 单元布局**不同构**；`HasLinkedData` 亦直接 throw（`:2553-2565`）；读侧 overrides 仍有 TODO（`DwgObjectReader.Entities.cs:1079`）；且 AC1018 文本保真本就未判定（本 spec §12.3-6 / §13.1）。

**不做选项 a 的成本论证**：补写侧＝新增三段（表头/逐格/overrides）写实现 + 真实 AC1018 TableEntity 往返 + 门禁②直方图 + 真机门③，成本与保真风险远高于收益。**不需要 `KeepUnknownEntities`**（TableEntity 已物化为已知实体）。

### 16.2 写前闸文案（最小改动，判定不变）

写侧丢弃闸的 Reason 原先每项只点名「层级 + 类型 + 句柄」，不点名丢弃原因，调用方无从判断该图能否写回；现每项附带写侧丢弃判定的 reason（与写侧同源），形如
`entity ACadSharp.Entities.TableEntity#1395：Entity type not implemented ACadSharp.Entities.TableEntity with handle 5013（AC1018 不支持 TableEntity，需 AC1024+）`。
硬拒项计数、闸口顺序、fail-closed 与「不产出目标文件」行为均不变。

### 16.3 判别力测试

- 纯函数版本边界（正负成对）：`GetEntityDrop(tableEntity, AC1018 / AC1021)` → `Unsupported` 且 reason 点名类型、句柄与「需 AC1024+」；`GetEntityDrop(tableEntity, AC1024 / AC1027)` → `None`（证明是版本门槛而非无条件拒）。
- 标本负向（`outputs/specimens/tch-extra/elec-notext.dwg`，缺席则 Skip）：`Ok=false`、Reason 点名 TableEntity + 句柄 + 版本门槛、**不产出文件**；隔离分支——Reason 必须来自写侧丢弃闸（`写前闸失败：写侧会丢弃`），且不含读侧重复句柄闸 / 双向载荷闸 / 类号闸的标记；另钉住该标本的硬拒项**只有** TableEntity（8 项）且类号闸通过。
- 正向对照：不含 TableEntity 的 AC1018 仍可写回（s3 identity 既有覆盖，断言未改）。

### 16.4 残差（未闭合，不得写成已修）

1. **含 `TableEntity` 的 AC1018 图仍不可写回**（写前闸 fail-closed、不产出目标文件）。§13.1「extra-notext（AC1018）含 `TableEntity=8` 被丢」是修复前历史实测行，本节不改写它。
2. AC1018 文本保真仍未判定（§12.3-6）：即使将来补 `TableEntity` 写侧，AC1018 文本差异仍只记 `Notes` 不判失败。

## 17 G3-11 s1（AC1027）真机取证 harness（2027-01-01，P1 Task 6；只追加，不改写 §0–§16）

### 17.1 现状与边界

- 母表 G3-11 的缺口（§12.3-1「门禁③ 真机 Verified 证据缺失」/ §14.1「门禁③ 无 Verified 证据」）**未闭合**：s1 的真机 Verified 证据与产物**尚未取得**。本节只记录 harness 就绪，**不把未验证写成通过**（§9 红线 / `:206`）。
- 本节不改门禁③ 的判定逻辑、不改 `TchWritebackService.cs:309-314`、不接线 CLI、不改既有 golden 与既有断言。

### 17.2 harness

`tests/CadAgent.Adapters.Acad.Tests/TchLiveVerifierTests.cs`：

- `TchLiveVerifierRealAutoCadTests.Deliver_ArchS1_WriteForDelivery_LiveGate_ArchivesEvidence`：交付入口 `WriteForDelivery(source, output, plans: null, liveVerify: TchLiveVerifier.Gate(deadline), allowRegisteredLoss: false)`（既有 s3 真机用例只跑 `WriteIdentity`，不覆盖交付入口）；deadline 沿用既有 s3 真机用例口径（3 分钟，不另设魔法超时）；产物落 `outputs/tch-writeback-acceptance/live-s1/live-delivered-s1.dwg`、报告落同目录 `report.md`（`outputs/` 已 gitignore）。
- **默认 Skip**：须同时满足 `CADAGENT_RUNTIME=acad`（既有真机授权门）与本 harness 的显式开关 `CADAGENT_LIVE_S1_DELIVERY=1`；缺一即 Skip，且两门都在任何 CAD 触碰（`AcadProbe` / `AcadRuntime`）之前判定。
- 授权已给但前置条件不满足（标本缺席 / `AcadProbe` 四态不可用）→ 先落「未取证」诊断（原文）再如实 Skip，并清掉上一轮遗留产物（避免残留 dwg 被误读成本轮产物）。
- 证据**先落盘再断言**：断言只决定红绿，不得反过来改写证据。`TchLiveS1DeliveryEvidence` 报告逐条照抄 `Reason` / `Notes` / 门禁③ 判定原文；结论只由实际信号推出——`Ok` + `LiveGate=Verified` + 判定 `Verified && !Blocked` 三者同时成立才写「通过」，其余（未验证 / 阻断 / 门禁③ 未执行 / 未取证）一律写未通过或未取证。

### 17.3 非真机可达性（实测，零 COM）

- s1 经 `WriteForDelivery` **可达门禁③**：未被读侧重复句柄闸 / 写前闸（双向载荷、写侧丢弃、类号）/ 交付闸（登记放行未确认）任一先拒。注入假会话（我方读侧 `DefaultBaselineReader` 取**待验证 DWG 自身**的真实文件基线，零 COM）后：`Ok=true`、`LiveGate=Verified`、`written 2287 / expected 2287`、`Dropped` 空，门禁③ 三判据各留观测证据（修复框探针有效观测 / 真机计数 / 句柄抽样对账）。
- 未注入 `liveVerify` → `LiveGate=Rejected`、不产出目标文件。
- 负向（假会话计数不符）→ 由门禁③ 阻断、不产出文件，且 Reason 不含写前闸 / 读侧重复句柄闸 / 门禁①② 标记（隔离分支成立）。

### 17.4 真机执行前置条件（未满足即不得执行）

1. 用户关闭正在运行的 AutoCAD 2017（既有实例守卫 `VendorGuard.EnsureNoForeignInstance` 在存在任何 `acad` 进程时 10s 后抛；本机当前有 `acad.exe` 在跑）。
2. 显式授权后设置 `CADAGENT_RUNTIME=acad` **与** `CADAGENT_LIVE_S1_DELIVERY=1`（缺一即 Skip）。
3. 2017 授权提示框若干扰自动化存盘，按 Blocked 原文归档，不得改写。

### 17.5 残差（未闭合，不得写成已修）

1. **s1 的门禁③ Verified 证据与产物仍缺失**（与 §12.3-1 同源；本节未闭合它）。
2. harness 本身未经真机实跑验证：真机授权执行待用户关闭 AutoCAD 后进行；本机验证只覆盖「编译通过 + 非真机路径单测通过 + 默认/仅授权门时确实 Skip 且未触碰 CAD 进程」。

### 17.6 复审修复波（2027-01-01；只追加，不改写 §0–§17.5）

1. **异常路径必须仍落如实证据**（原 harness 只 `finally` 删临时副本、无 catch）：`File.Copy` 与交付调用现全部包在 `TchLiveS1DeliveryEvidence.DeliverAndArchive` 内——抛任何异常都落 `report.md`（异常原文 + 「未通过」结论），并处置半截产物（能清则清；清不掉则在报告里点名并声明**不是已验证交付物**）。`WriteNotTaken` 在「清不掉」时不再裸读 `FileInfo.Length`（原实现会抛 `FileNotFoundException` → **没有报告**）；`ClearStaleArtifact` 另把「产物路径被同名目录占用」判为清不掉（fail-closed，原实现因 `File.Exists` 对目录恒 false 会误报已清除）。
2. **默认 Skip / 绝不触碰 CAD 已由测试钉住**：授权判定抽出为 `TchLiveS1DeliveryEvidence.IsAuthorized()`，harness 本体 `TchLiveS1DeliveryHarness.Run()` 的**第一条语句**即授权门；`TchLiveS1DeliveryEvidenceTests` 覆盖双 env / 仅授权门 / 仅专用开关 / 都无四种组合，断言未授权时不创建证据目录、不产出/改写报告、不求值 `AcadProbe`（=不 COM 激活）。该类与真机用例同属 `AcadLive` 集合（进程级环境变量改写不得与真机用例并行）。
3. **§17.3 的 `written 2287 / expected 2287` 已由测试钉住**：`WriteForDelivery_ArchS1_FakeLiveSession_PinsDocumentedTchCounts` 断 `TchExpected == 2287 && TchWritten == 2287`（标本缺席按既有 Skip 口径），不再只断两者相等（0/0 回归会漏检）。
4. **对既有 AutoCAD 实例的行为（读码结论，未在本机验证真机路径）**：真机路径 = `TchLiveVerifier.AcadLiveSession.Open` → `AcadRuntime.Open` → `EnsureApp()`（`AcadRuntime.cs:860/412`；**不走** `EnsureAppTArch`，故 `ProcessLauncher` / `CleanupTArchFailure` / `DefaultTarchProcessCleanup`（CloseMainWindow→Kill，`AcadRuntime.cs:736-808`）在本路径**不可达**）。`EnsureApp` 第一步 `VendorGuard.EnsureNoForeignInstance`（`AcadRuntime.cs:419` → `VendorGuard.cs:18-29`）在存在任何 `acad` 进程时 10s 后抛 → **对既有实例既不附着、也不启动、也不退出、也不杀死**，异常由 `TchLiveVerifier.Verify` 收成 Blocked。守卫通过（干净窗口）时 `Activator.CreateInstance`（`AcadRuntime.cs:424`）**启动新实例**，收尾 `AcadRuntime.Dispose`（`:2361-2393`）对本方实例 `Quit` 并 `WaitForProcessExit`（只等不杀）。**残留风险（须披露）**：守卫检查与 `CreateInstance` 之间存在竞态窗口（`AcadRuntime.cs:419→424`；`AcadProbe.cs:31→41`），窗口内若出现他方 acad 进程，COM 激活可能返回**既有实例**，随后 `AcadProbe` 的 `app.Quit()`（`AcadProbe.cs:56/71`）或 `Dispose` 的 `_app?.Quit()`（`AcadRuntime.cs:2380`）会**退出既有实例**，与本机「只附着、不退出既有实例」纪律冲突。故 harness 新增**既有实例前置拒绝**（只读进程枚举）：检出即落「未取证」并 Skip，不进入 `AcadProbe`。**需用户确认项**：执行前必须先关闭 AutoCAD 2017（PID 25656）。只读面：`AcadLiveSession.ProcessId`（`TchLiveVerifier.cs:429-469`）与修复框探针（EnumWindows + GetWindowTextW）不发任何消息；发 WM_CLOSE 的 `AcadWindows.DismissDialogs` 在本路径不可达（`_launchedProc` 为 null → PID 0 早退）。
5. **§17.5 的残差不变**：s1 的门禁③ Verified 证据与产物**仍缺失**，G3-11 **未闭合**；本节不改门禁③ 判定、不改 `TchWritebackService.cs:309-314`、不接线 CLI。

## 18 T8 收口（2027-01-01；只追加，不改写 §0–§17.6）

> 本节为 P1 批次 T8（docs-only）收口；不改任何代码/测试/golden。

### 18.1 G3-11（s1 真机取证）——已闭合

- 2027-01-01 12:58Z 在 HEAD `dd7142f` 通过：`取证结论：通过（门禁③ 三判据全过）`；`Ok=True`、`LiveGate=Verified`、`TchWritten/TchExpected=2287/2287`、`Dropped=0`；门禁③ `Verified=True`、`Blocked=False`、`EntityCount=6628`（文件基线 6628 / 未知图元 TCH 2177；修复框探针 有效观测 61/61 轮；真机计数 6628；句柄抽样对账 64/64）；产物 `outputs/tch-writeback-acceptance/live-s1/live-delivered-s1.dwg`（2,886,999 字节）；证据 `live-evidence/s1-fix4-20270101T125825Z-report.md`、`outputs/gate-p1-t10-s1-fix4.log`；跑前/跑后 `acad=0 ZWCAD=0`，kill 门全程未设。
- 执行形态：三门 env `CADAGENT_LIVE_LANE=1` + `CADAGENT_RUNTIME=acad` + `CADAGENT_LIVE_S1_DELIVERY=1`；COM 激活钉版本 `AutoCAD.Application.21`（`ExpectedLocalServerMarker="AutoCAD 2017"`）→ **AutoCAD 2017**；未走 `ProcessLauncher /p "TElec20V5"`（那条是 **AutoCAD 2014**、带可见窗口）。
- 阻塞链（本轮已解）：① 文案把配置上界当已等待时长（`8d21c63` 改实测时长并拆分两形态）；② 探针 `app.Quit()` 忙拒绝（`0x8001010A`）无重试（`8d21c63` 补有界重试）；③ 等待返回后立即扫描的 ~0.5s 退出竞态（`dd7142f` 加有界枚举沉降 `SettleWait=3s/250ms`）。另 `71fe90d` 收口 N-i/N-h/N-j。
- §17.4 的「需先关闭 AutoCAD 2017 / 授权提示框」前提**已不再需要**：现行由授权闸 + 归属判定 + 按需启停；2017 许可提示本机已不再出现。

### 18.2 §12.3 残差逐条处置（2027-01-01）

| # | 状态 | 说明 / 触发条件 |
|---|---|---|
| 1 门禁③ 真机 Verified 证据缺失 | **已闭合** | s1 已取证（§18.1）；s3 既有证据在。 |
| 2 修复弹框标题针未用真机损坏样本校准 | 继续 defer | 触发条件：有真实损坏样本时校准；本轮无样本。 |
| 3 N7/N10 → PR#73 后续 ticket | 继续 defer（范围外） | — |
| 4 `Ver18Set=18` 特判未复核 / `g_nSaveTArchVer` 未追 | 继续 defer | 需真机/内核级证据；触发：出现相关缺陷时。 |
| 5 elec01/02 重复句柄 `Material` | **已闭合** | P1 Task 1/2（写侧去重 + 读侧闸；205/205、342/342）。 |
| 6 AC1018 文本保真未判定 | 继续 defer（披露） | 门禁对 AC1018 文本差异只记 `Notes` 不判失败。 |
| 7 保守验证边界（V1/V3/V4/V5） | 继续 defer（披露） | §7 允许。 |
| 8 门禁② 口径（不含头变量/CRC） | 保持披露 | CRC/页校验和由真机门③ 承担。 |
| 9 门禁③ 是 opt-in | 保持设计 | 交付入口 `WriteForDelivery` 强制注入。 |
| 10 `TchKernelParams` 未被写回消费 | 继续 defer | P2+ 重序列化写回时接入。 |
| 11 字节透传不重序列化参考/句柄流 | 保持设计 | — |

### 18.3 数字（T8 时点，可溯源）

- 默认全量门禁（closeout2 态，未设 `CADAGENT_LIVE_LANE`）：**6687/0/58**（11 项目；`outputs/gate-p1-t10-closeout2.log`）。
- 授权门禁最后一次实测：**6692/0/39**（`1a721f4`，`outputs/gate-p1-task10-live.log`）；其后 fix3/fix4/closeout 新增 14 条用例，**授权门禁未重跑**（待补）。
