# 天正位流解码 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把 maiyulao-cad v11.7.0（MIT）的天正 TCH_* 位流解码移植进本产品：vendor ACadSharp 捕获未列实体负载 → 移植 tarch_binary 解码层 → tarch.rs 组装层 → 侧车/CLI → ②建筑信息读出升级为属性级。

**Architecture:** 三层单向：提取层（vendored ACadSharp 3.8.35 负载捕获 `TchRawPayloadCapture`）→ 解码层（`src/CadAgent.Core/Cad/Tarch/` 纯函数移植，零 I/O）→ 组装层（`TarchAssembler` 产出 `TarchDecodedRecord[]`）→ 消费层（`ArchInfoContext` 增路输入）。验收基线来自黑盒 v11.7.0 一次性跑出的 golden 夹具（`tests/fixtures/tarch-golden/`）。

**Tech Stack:** .NET 8 / C#、xunit + Xunit.SkippableFact（语料门控）、`System.Text.Json`、`System.Text.Encoding.CodePages`（GB18030）、vendored ACadSharp 3.8.35（MIT）。

**Spec:** `docs/superpowers/specs/2026-12-23-tarch-bitstream-decode-design.md`

## Global Constraints

- **取码红线**：移植源只取 `outputs/maiyulao-cad-v1170`（tag v11.7.0 / `e0c34b0`，MIT）；main/v12 树是 AGPL-3.0-only，一行不取。
- **来源标注**：每个移植文件头部写 `// 移植自 maiyulao-cad v11.7.0（MIT）<源文件路径> @ e0c34b0`；每批结束在 `THIRD-PARTY-NOTICES.md` 追加「引入文件（移植至 C#）」条目。
- **门禁**：`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`；首次执行前先跑一遍记录基线（总数/失败/跳过），每批结束不得劣化。
- **提交身份用环境变量**（不改 git config）：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`。
- **语料不入库**：标本（`outputs/specimens/elec-tdbe/*.dwg`、`outputs/spike-xindu/drawings/arch/*.dwg`）与黑盒二进制（`outputs/tarch-spike/blackbox/`）只在本机；golden JSON 夹具入 git（`tests/fixtures/tarch-golden/`）。
- **语料门控测试**：用 `[SkippableFact]` + `Skip.If(path is null, "…标本不在场")`，语料在场则必须真断言（不 vacuous 跳过）。
- **ACadSharp IO 测试程序集已全部 `DisableTestParallelization = true`（11/11）**——不要动，也不要新增并行。
- **解码层零 I/O、零 ACadSharp 依赖**：`src/CadAgent.Core/Cad/Tarch/` 只吃 `byte[]`。
- **输出脱敏**：CLI 输出/侧车 JSON 不得含绝对路径/机名（只写句柄/类名/label）。
- **降级诚实**：解不出=披露（`tarchDecode: unavailable`），不假绿、不造声明、不阻塞。
- **确定性**：解码层无 `DateTime.Now`/随机/线程；同输入同输出。

## Rulings（计划层裁定）

- **R-1**：解码层命名空间 `CadAgent.Core.Cad.Tarch`，落点 `src/CadAgent.Core/Cad/Tarch/`；类型按 v11.7.0 公开面 1:1 对齐（`TchBitReader`、`TchStringEntry`、`TchStringStream`、`TchPointTriple`、`TchPoint`、`TchRawPoint`、`TchDimension2Run`、`TchDimension2StreamRun`、`Dimension2ScaleSource`、`Dimension2StreamFailure`、`TchBinaryPayload`）。
- **R-2**：提取层类型放 vendored ACadSharp：`ACadSharp.IO.TchRawPayload(ulong Handle, string DxfClassName, byte[] RawBytes)` + `TchRawPayloadCapture`（`Items`）；`DwgReader.TchPayloads` 属性暴露；DXF 最小捕获为 `TchDxfPayload(string DxfClassName, IReadOnlyList<TchDxfCode> Codes)`（本切片不解 DXF 负载，只留证据+披露）。
- **R-3**：组装层 `TarchDecodedRecord(string Handle, string DxfClass, TarchEntityKind Kind, string? Layer, string? Label, IReadOnlyList<string> TextItems, IReadOnlyDictionary<string, string?> Properties, IReadOnlyList<TchPointTriple> PointTriples, string Generation, int RawBytesLen, IReadOnlyList<string> Warnings)`；`Generation ∈ {"inline","stream","none"}`。
- **R-4**：`TarchEntityKind { Axis, Wall, Opening, Column, Elevation, Text, Pipe, PipeFitting, Equipment, Dimension, Symbol, Other, Space }`；未匹配类→`Other`，原文在 `DxfClass`（满足 spec「保留原文」）。`TCH_SPACE/TCH_ROOM→Space`（spec §4 列举）；其余映射照 tarch.rs `classify_tarch_class`。
- **R-5**：`TarchDecodedRecord.Layer` 从捕获的 LayerHandle 经 `doc.Layers` 解析（捕获取 handle 值）；拿不到填 null。
- **R-6**：②新增事实 Provenance=`Provenance.NativeObject`，Confidence=`ArchConfidence.Rule`；无几何定位依据的轴号进 `AmbiguousLabels` 不造位置（不造精度）。
- **R-7**：侧车 `TarchDecodeStore` 落 `<projectDir>/.cadagent/tarch-decoded.json`，SourcePath+SourceHash 校验（UnparsedCensusStore 同款）；CLI 侧 `archinfo extract` 读不出就解码+回写。
- **R-8**：golden 夹具文件名 `elec-tdbe-01/elec-tdbe-02/arch-s1/arch-s2/arch-s3.json`，格式见 Task 1。
- **R-9**：golden 样本的 `rawBytesLen` 是唯一长度口径基准（如捕获长度不符 → 调切片口径向金标对齐，不改金标）。

---

### Task 1: golden 夹具固化 + 语料定位器

**Files:**
- Create: `tests/fixtures/tarch-golden/elec-tdbe-01.json`、`elec-tdbe-02.json`、`arch-s1.json`、`arch-s2.json`、`arch-s3.json`
- Create: `tests/CadAgent.Data.Tests/Tarch/TarchGolden.cs`（装载器 + 标本定位器）
- Test: `tests/CadAgent.Data.Tests/Tarch/TarchGoldenTests.cs`

**一次生成夹具**（本机 python3，从 `outputs/tarch-spike/inspect-*.json` 提取，脚本一次性不入库）：

```python
import json, io, os
def conv(src, dst, name):
    d = json.load(open(src, encoding='utf-8'))
    ins = d['inspect']; c = ins['custom_object_enablers']
    samples = []
    for s in c.get('samples', []):
        sp = s.get('semantic_props') or {}
        samples.append({
            'handle': s.get('handle'), 'dxfClass': sp.get('dxf_class'),
            'tarchKind': sp.get('tarch_kind'), 'rawBytesLen': sp.get('raw_bytes_len'),
            'label': sp.get('label'), 'textItems': sp.get('text_items') or [],
        })
    out = {'name': name, 'matchedTotal': c.get('matched_total'),
           'truncated': bool(c.get('truncated', False)), 'samples': samples}
    io.open(dst, 'w', encoding='utf-8').write(json.dumps(out, ensure_ascii=False, indent=1))
m = {'inspect-01.json':'elec-tdbe-01','inspect-02.json':'elec-tdbe-02',
     'inspect-arch-1114-建施-低碳中心+洗车房__t8_t8_t8.json':'arch-s1',
     'inspect-arch-20240927-建筑-总平面图_t8.json':'arch-s2',
     'inspect-arch-20241031-建筑-公交停车楼-平面图_t8.json':'arch-s3'}
base = 'outputs/tarch-spike/'; dst = 'tests/fixtures/tarch-golden/'
os.makedirs(dst, exist_ok=True)
for k, n in m.items(): conv(base+k, dst+n+'.json', n)
```

- [ ] **Step 1: 写夹具装载器**

`tests/CadAgent.Data.Tests/Tarch/TarchGolden.cs`（Data.Tests 里）：

```csharp
using System.Text.Json;

namespace CadAgent.Data.Tests.Tarch;

public sealed record TarchGoldenSample(
    string Handle, string? DxfClass, string? TarchKind, int? RawBytesLen,
    string? Label, IReadOnlyList<string> TextItems);

public sealed record TarchGolden(
    string Name, int MatchedTotal, bool Truncated, IReadOnlyList<TarchGoldenSample> Samples)
{
    private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true };

    public static TarchGolden Load(string name)
    {
        var path = Path.Combine(RepoRoot(), "tests", "fixtures", "tarch-golden", name + ".json");
        return JsonSerializer.Deserialize<TarchGolden>(File.ReadAllText(path), Opts)
            ?? throw new InvalidDataException("golden fixture empty: " + name);
    }

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CadAgent.sln"))) dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }
}

/// <summary>本机标本定位（不入库；缺失返回 null 由 SkippableFact Skip）。</summary>
public static class TarchSpecimens
{
    private static string? Exists(params string[] rel)
    {
        var p = Path.Combine(new[] { TarchGolden.RepoRoot() }.Concat(rel).ToArray());
        return File.Exists(p) ? p : null;
    }

    public static string? ElecTdbe01() => Exists("outputs", "specimens", "elec-tdbe", "elec-tdbe-01.dwg");
    public static string? ElecTdbe02() => Exists("outputs", "specimens", "elec-tdbe", "elec-tdbe-02.dwg");
    public static string? ArchS1() => Exists("outputs", "spike-xindu", "drawings", "arch", "1114-建施-低碳中心+洗车房__t8_t8_t8.dwg");
    public static string? ArchS2() => Exists("outputs", "spike-xindu", "drawings", "arch", "20240927-建筑-总平面图_t8.dwg");
    public static string? ArchS3() => Exists("outputs", "spike-xindu", "drawings", "arch", "20241031-建筑-公交停车楼-平面图_t8.dwg");
}
```

- [ ] **Step 2: 写夹具自检测试**

`tests/CadAgent.Data.Tests/Tarch/TarchGoldenTests.cs`：

```csharp
namespace CadAgent.Data.Tests.Tarch;

public class TarchGoldenTests
{
    [Fact]
    public void Elec01_Golden_Has_Counts_And_Sample_118F1()
    {
        var g = TarchGolden.Load("elec-tdbe-01");
        Assert.Equal(205, g.MatchedTotal);
        Assert.False(g.Truncated);
        var s = g.Samples.Single(x => x.Handle == "118F1");
        Assert.Equal("TCH_DRAWINGNAME", s.DxfClass);
        Assert.Equal(225, s.RawBytesLen);
        Assert.Contains("1:100", s.TextItems);
    }

    [Fact]
    public void Arch_Golden_Truncation_Flags_Recorded()
    {
        Assert.True(TarchGolden.Load("arch-s1").Truncated);
        Assert.False(TarchGolden.Load("arch-s2").Truncated);
        Assert.Equal(121, TarchGolden.Load("arch-s2").MatchedTotal);
    }
}
```

- [ ] **Step 3: 跑测试验证通过并提交**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~TarchGoldenTests"`
Expected: PASS（2/2）

```bash
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "test(tarch): golden 夹具固化（黑盒 v11.7.0 一次性跑）+ 装载器/标本定位器"
```

---

### Task 2: vendor ACadSharp 3.8.35 源码并入

**Files:**
- Create: `src/third-party/ACadSharp/ACadSharp/`（上游 `src/ACadSharp` 整树）、`src/third-party/ACadSharp/CSUtilities/`（子模块 @ `a6505ab24bb45eac91e912179b2049136b7e88af`）、`src/third-party/ACadSharp/ACadSharp.snk`、`src/third-party/ACadSharp/LICENSE`
- Modify: `src/CadAgent.Core/CadAgent.Core.csproj`、`src/CadAgent.Data/CadAgent.Data.csproj`（PackageReference → ProjectReference）
- Modify: `THIRD-PARTY-NOTICES.md`
- Modify: `CadAgent.sln`（`dotnet sln add`）

**取源码**（本机联网）：

```bash
git clone --depth 1 --branch v3.8.35 https://github.com/DomCR/ACadSharp.git /tmp/acadsharp
git -C /tmp/acadsharp submodule update --init --recursive src/CSUtilities
# 复制到 src/third-party/ACadSharp/（保持上相对布局，csproj 里 ../CSUtilities/... 才.resolve）
```

**csproj 最小改造**（`src/third-party/ACadSharp/ACadSharp/ACadSharp.csproj`）：
- `<TargetFrameworks>net8.0</TargetFrameworks>`（原 multi-TFM 删）
- 删 `<GeneratePackageOnBuild>`、`PackageOutputPath`、`PackageReadmeFile` 与 `None Include="..\..\README.md"` 项（README 不随拷）
- 保留 `SignAssembly` + `AssemblyOriginatorKeyFile ../ACadSharp.snk`（snk 已拷）
- `..\CSUtilities\CSMath\CSMath.projitems` / `CSUtilities.projitems` 两个 `<Import>` 原样保留

**引用替换**：

```xml
<!-- CadAgent.Core.csproj 与 CadAgent.Data.csproj 各一处 -->
<PackageReference Include="ACadSharp" Version="3.8.35" />
<!-- → -->
<ProjectReference Include="..\third-party\ACadSharp\ACadSharp\ACadSharp.csproj" />
```

**NOTICES**：`THIRD-PARTY-NOTICES.md` 追加 `## ACadSharp 3.8.35`（来源 `https://github.com/DomCR/ACadSharp`，tag `v3.8.35`，MIT，版权 `Copyright (c) 2026 Albert Domenech` + MIT 全文）。

- [ ] **Step 1: 取码并放入 `src/third-party/ACadSharp/`**
- [ ] **Step 2: 改 csproj / 加 ProjectReference / add sln / 追加 NOTICE**
- [ ] **Step 3: 验证编译与既有测试不变（真判定）**

Run: `dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`
Expected: 与首跑基线一致（同计/0 fail/同 skip）

```bash
git add src/third-party/ACadSharp src/CadAgent.Core/CadAgent.Core.csproj src/CadAgent.Data/CadAgent.Data.csproj THIRD-PARTY-NOTICES.md CadAgent.sln
git commit -m "build(vendor): vendor ACadSharp 3.8.35 源码（MIT）替换 NuGet 引用"
```

---

### Task 3: DWG 负载捕获（patch）+ DXF 最小捕获

**Files:**
- Create: `src/third-party/ACadSharp/ACadSharp/IO/TchRawPayloadCapture.cs`
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DwgReader.cs`
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamReaders/DwgObjectReader.cs`
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DXF/DxfStreamReader/DxfSectionReaderBase.cs`、`src/third-party/ACadSharp/ACadSharp/IO/DXF/DxfDocumentBuilder.cs`、`src/third-party/ACadSharp/ACadSharp/IO/DxfReader.cs`（DXF 最小）
- Test: `tests/CadAgent.Data.Tests/Tarch/TchPayloadCaptureTests.cs`

**新文件 `TchRawPayloadCapture.cs`（namespace ACadSharp.IO）**：

```csharp
namespace ACadSharp.IO;

/// <summary>天正（TCH_*/TDb*）未列对象读取期原始负载（CadAgent 补丁，非上游代码）。</summary>
public sealed record TchRawPayload(ulong Handle, string DxfClassName, byte[] RawBytes);

public sealed class TchRawPayloadCapture
{
    private readonly List<TchRawPayload> _items = new();
    public IReadOnlyList<TchRawPayload> Items => _items;
    public void Add(TchRawPayload payload) => _items.Add(payload);
}

/// <summary>DXF 路径最小捕获：未列实体组码对（本切片不解码，只作证据）。</summary>
public sealed record TchDxfCode(int Code, string Value);
public sealed record TchDxfPayload(string DxfClassName, IReadOnlyList<TchDxfCode> Codes);
```

**DwgObjectReader patch**：
- 字段：`private ulong _currentHandle;`、`public TchRawPayloadCapture TchCapture { get; set; }`
- `Read()` 里 dequeue 后：`this._currentHandle = handle;`
- `readUnlistedType` 兜底分支：`if (template == null && c.IsAnEntity) { template = this.readUnknownEntity(c); this._builder.Notify(...); this.captureTchPayload(c); }`（非图元分支同调）
- 方法：

```csharp
private static bool IsTarchLike(string name)
{
    var up = name.Trim().ToUpperInvariant();
    return up.StartsWith("TCH_") || up.StartsWith("TDB") || up.StartsWith("TARCH")
        || up.Contains("TARCH") || up.Contains("TIANZHENG");
}

private void captureTchPayload(DxfClass c)
{
    if (this.TchCapture == null || this._size == 0 || !IsTarchLike(c.DxfName)) return;
    // 对象数据从 _objectInitialPos 起、_size 字节（sizeInBits = _size << 3）
    var sr = DwgStreamReaderBase.GetStreamHandler(this._version,
        HugeMemoryStream.Clone(this._memoryStream), this._reader.Encoding);
    sr.SetPositionInBits(this._objectInitialPos);
    byte[] raw = sr.ReadBytes((int)this._size);
    this.TchCapture.Add(new TchRawPayload(this._currentHandle, c.DxfName, raw));
}
```

**DwgReader patch**：`public TchRawPayloadCapture TchPayloads { get; } = new();`；`readObjects()` 里 `sectionReader.TchCapture = this.TchPayloads;`（构造 `DwgObjectReader` 后加一行）。

**DXF 最小**：`DxfDocumentBuilder` 加 `public List<TchDxfPayload> TchPayloads { get; } = new();`；`DxfReader` 加 `public IReadOnlyList<TchDxfPayload> TchPayloads => this._builder?.TchPayloads ?? Array.Empty<TchDxfPayload>();`；`DxfSectionReaderBase` 的 `default:` 未列实体分支：`do { if (captured != null && this._reader.DxfCode != DxfCode.Start) captured.Add(new TchDxfCode((int)this._reader.Code, this._reader.ValueAsString)); ... } while`，循环后 `this._builder.TchPayloads.Add(...)`。

**测试**：

```csharp
[SkippableFact]
public void DwgReader_Captures_TchPayloads_Matching_Golden()
{
    var path = TarchSpecimens.ElecTdbe01();
    Skip.If(path is null, "elec-tdbe-01.dwg 标本不在场");
    using var reader = new ACadSharp.IO.DwgReader(path);
    reader.Read();
    var golden = TarchGolden.Load("elec-tdbe-01");
    Assert.Equal(golden.MatchedTotal, reader.TchPayloads.Items.Count);
    foreach (var s in golden.Samples.Where(x => x.RawBytesLen is not null))
    {
        var rec = reader.TchPayloads.Items.Single(x => x.Handle.ToString("X") == s.Handle);
        Assert.Equal(s.DxfClass, rec.DxfClassName);
        Assert.Equal(s.RawBytesLen!.Value, rec.RawBytes.Length);   // 118F1 = 225
    }
}
```

- [ ] **Step 1: 写测试 → 跑（红：无 `TchPayloads`）**
- [ ] **Step 2: 实现 patch**（长度若与 golden `rawBytesLen` 不符：只调切片口径对齐金标，不改金标；R-9）
- [ ] **Step 3: 跑测试验证绿**（期望 01=205 条、02=342 条；样本长度 225/339/280 一致）
- [ ] **Step 4: 跑全量门禁不劣化并提交**

```bash
git commit -m "feat(vendor): ACadSharp 未列实体负载捕获（TchRawPayloadCapture，DWG+DXF最小）"
```

---

### Task 4: TchBitReader + TchStringStream（T2）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchBitReader.cs`、`TchStringStream.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchBitReaderTests.cs`、`TchStringStreamTests.cs`、`TchTestBitWriter.cs`（测试助手，移植 Rust tests::BitWriter：`Bit/Bits/BitShort8/InlineStr/Utf16Str/U16Le/BitDoubleRaw/RawDouble/BitDoubleZero`）

**接口**：

```csharp
namespace CadAgent.Core.Cad.Tarch;

public sealed class TchBitReader
{
    public TchBitReader(byte[] data, long position = 0);
    public long Position { get; set; }
    public long LengthBits => (long)data.Length * 8L;
    public ulong? ReadBits(int count);      // peek_bits 语义（越界 null；MSB-first；count=0→0）
    public bool? ReadBit();
    public long? ReadBitShort();             // 00→u16le; 01→8bit; 10→0; 11→256
    public ushort? ReadU16Le();
    public double? ReadRawDouble();          // 8 字节，little-endian IEEE-754
    public double? ReadBitDouble();          // 0→raw, 1→1.0, 其余→0.0
    public (double Value, byte Selector)? ReadBitDoubleStrict(); // selector 3 拒→null
    public long? ReadBitLong();
    public string? ReadUtf16String();        // BitShort len; len<=0||>4096 → ""
}

public sealed record TchStringEntry(long StartBit, long EndBit, string Text);
public sealed record TchStringStream(long StartBit, long EndBit, IReadOnlyList<TchStringEntry> Entries);

public static class TchStringStreamReader
{
    public static (long Start, long End)? FindStringStream(byte[] data, long handleOffset);
    public static TchStringStream? ReadStringStream(byte[] data);
}
```

移植源：`tarch_binary.rs` 的 `peek_bits`/`TchBitReader`（92-221 行）、`fills_stream`/`find_string_stream`/`read_string_stream`（223-345 行）。**逐行照搬算法**（回扫 4096bit、size 哨兵、`fills_stream` 整段验证、UTF-16LE 条目）。

**测试（移植 Rust test）**：
- `ReadBits_IsMsbFirst`（Rust `test_bitreader_msb_order_and_bitshort`：`[0b1010_0110,0b0100_0000]` → `0b101`、`0b00110`；`[0b0100_0001,0b1100_0000]` → `ReadBitShort()==7`）
- `ReadBitShort_LittleEndianSelector`（selector 00 → 300）
- `FindStringStream_LocatesTrailingUtf16Stream`：用 `TchTestBitWriter` 构 40 个 0 bit → `Utf16Str("PIPE_SYSTEM_NAME")` → `Utf16Str("消防")` → `U16Le(size)` → `Bit(true)`；断言 `FindStringStream` 返回 (start,end)，`ReadStringStream` 条目为 ["PIPE_SYSTEM_NAME","消防"]。

---

### Task 5: TchTextCodec + TchInlineScan（T3）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchTextCodec.cs`、`TchInlineScan.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchTextCodecTests.cs`、`TchInlineScanTests.cs`

**接口**：

```csharp
public static class TchTextCodec
{
    public static bool IsCiphertext(string value);          // len>=2 && 偶 && 全 c&0xff>=0xc0
    public static string? DecodeCipher(string value, byte xor);
    public static double? DecodeCipherNumber(string value, byte xor);
    public static bool IsPropertyName(string value);        // 含 T20* 类型描述符
    public static bool IsGuid(string value);                // 38 字符 {...}
    public static bool IsTextContent(string value);
    public static string? DecodeByteString(byte[] bytes);   // ASCII / 密文 / GB18030
    public static SortedDictionary<string, string?> ParseProperties(IReadOnlyList<TchStringEntry> entries);
    public static List<string> TextItems(IReadOnlyList<TchStringEntry> entries);
}

public static class TchInlineScan
{
    public const int MaxInlineStringLen = 64;
    public const int MinVetoStringSpanBits = 5 * 8;
    public static List<TchStringEntry> ScanByteStrings(byte[] data);
}
```

移植源：`tarch_binary.rs` `is_ciphertext`/`decode_cipher`/`decode_cipher_number`/`is_typed_field_descriptor`/`is_property_name`/`is_guid`/`text_charset_core`/`is_text_content`/`is_payload_tail_text`/`parse_properties`/`text_items`（479-686 行）；`decode_byte_string`（424-461 行）；`scan_byte_string_hits`/`scan_byte_strings`（300-478 行）。

**GBK/GB18030**：`TchTextCodec` 静态构造里 `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`；`Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)`，解码抛 `DecoderFallbackException` → null（对应 Rust `had_errors`）。`CadAgent.Core.csproj` 需加 `<PackageReference Include="System.Text.Encoding.CodePages" Version="8.0.0" />`。

**测试（移植 Rust）**：
- `CipherShapeGuard`：`IsCiphertext("DN25")==false`；`DecodeCipher("DN25",0x0a)==null`。
- `PropertyNameShapes`：`PIPE_SYSTEM_NAME`/`T20V9_dRealDist2DimLine` true；`DN25`/`消防` false。
- `PayloadTailText_Keeps_ShortUppercase_Drops_Properties`：见 Rust `test_payload_tail_text_keeps_short_uppercase_and_drops_properties`（结果 ["EXIT","X"]）。
- `GbkCipherShaped_DecodesAsText`：`DecodeByteString({0xc5,0xe7,0xc1,0xdc}) == "喷淋"`。
- `InlineScan_Decodes_Properties_And_Gbk`：`TchTestBitWriter` `InlineStr("PIPE_SYSTEM_NAME")`、`InlineStr({0xce,0xdb,0xcb,0xae})`、`InlineStr("TDBXDATAMAP_BLOCK_BEGIN_")` → `ScanByteStrings` 含 "PIPE_SYSTEM_NAME"/"污水"。

---

### Task 6: TchPointScan + TchDimension2 + TchBinaryDecoder（T4）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchPointScan.cs`、`TchDimension2.cs`、`TchBinaryDecoder.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchPointScanTests.cs`、`TchDimension2Tests.cs`、`TchBinaryDecoderTests.cs`

**接口**：

```csharp
public sealed record TchPointTriple(long StartBit, long EndBit, double[] Values, double? HeightAfter);
public sealed record TchPoint(double X, double Y, double Z, long StartBit, long EndBit, string Order);
public sealed record TchRawPoint(long StartBit, long EndBit, double X, double Y, double? HeightAfter);

public static class TchPointScan
{
    public static List<TchPointTriple> ScanPointTriplesBefore(byte[] data, long limitBits);
    public static List<TchPointTriple> ScanPointTriplesStrictBefore(byte[] data, long limitBits);
    public static List<TchPointTriple> ScanPipeVertexTriplesBefore(byte[] data, long limitBits);
    public static List<TchRawPoint> ScanRawXyPositionsBefore(byte[] data, long limitBits);
    public static List<(double X, double Y)> ScanContiguousXyRunBefore(byte[] data, long limitBits);
    public static List<TchPoint> PointsFromTriples(IReadOnlyList<TchPointTriple> triples,
        (double MinX, double MinY, double MaxX, double MaxY)? bounds, double padRatio);
    public static List<(double X, double Y)>? ExtractInlinePipeRun(IReadOnlyList<TchPointTriple> triples);
    public static TchOutline? ScanOutlinePolygon(byte[] data);
    public static List<(double X, double Y)> TessellateOutline(TchOutline outline, int arcSegments);
}
public sealed record TchOutlineVertex(double X, double Y, double Bulge);
public sealed class TchOutline { public byte Flags; public long BitOffset; public List<TchOutlineVertex> Vertices; }

public sealed record TchDimension2Run(double[] Anchor, double Direction, double DimlineOffset, IReadOnlyList<double> Segments);
public enum Dimension2ScaleSource { Raw, Compressed }
public sealed record TchDimension2StreamRun(long AnchorBit, long EndBit, double[] Anchor, double Direction,
    double DimlineOffsetPaper, IReadOnlyList<double> Segments, double? ObjectScale, Dimension2ScaleSource? ObjectScaleSource);
public enum Dimension2StreamFailure { NotFound, Ambiguous }
public static class TchDimension2
{
    public static TchDimension2Run? ExtractRunInline(byte[] data);
    public static (TchDimension2StreamRun? Run, Dimension2StreamFailure? Failure) ExtractRunStream(byte[] data, long streamStartBit);
}

public sealed record TchBinaryPayload(
    TchStringStream? Stream, IReadOnlyDictionary<string, string?> Properties, IReadOnlyList<string> TextItems,
    IReadOnlyList<TchPointTriple> PointTriples, bool InlineGeneration, bool TrailingStreamGeneration);
public static class TchBinaryDecoder { public static TchBinaryPayload DecodeBinaryPayload(byte[] data); }
```

移植源：`tarch_binary.rs` `scan_point_triples*`/`points_from_triples`/`scan_pipe_vertex_triples_before`/`scan_raw_xy_positions_before`/`scan_contiguous_xy_run_before`/`extract_inline_pipe_run`/`scan_outline_polygon`/`tessellate_outline`（688-943、1050-1435 行）；`extract_dimension2_run_inline`/`_stream`（1437-1830 行）；`decode_binary_payload`（944-1052 行）。

**测试（移植 Rust）**：
- `Dimension2Inline_ValidatedLayout`：`TchTestBitWriter` 造 payload（pad 153 → `BitDoubleRaw(-2081.5)` → pad 300 → x=3429112.10 → pad 366 → y=175455.24 → pad 434 → dir=π/2 → pad 576 → segs [1350,2900,1189.74] → `BitDoubleZero/BitDoubleZero`）；断言 `Anchor`/`Direction`/`DimlineOffset==-2081.5`/`Segments`。
- `Dimension2Inline_RejectsEmptyAndNoise`（`[]`/全 0/噪声 → null）。
- `CompressedBitDouble_RawRoundtripLE`（raw selector 00 小端往返）。
- `Decode_TrailingStreamGeneration`（Rust `test_trailing_stream_generation_unaffected_by_byte_scan`：40 0 bit + utf16 PIPE_SYSTEM_NAME + 消防 + u16 + sentinel → `!InlineGeneration`，`Properties["PIPE_SYSTEM_NAME"]=="消防"`）。
- `Decode_InlineGeneration_And_EvidenceGate`（Rust `test_byte_scan_without_model_vocabulary_stays_inert` → `!InlineGeneration`）。
- `Decode_InlineProperties`（`test_ac1018_inline_byte_strings_decode_properties`：inline PIPE_SYSTEM_NAME=污水 + datamap marker → `InlineGeneration==true`、`Properties["PIPE_SYSTEM_NAME"]=="污水"`）。

---

### Task 7: TarchAssembler 组装层（T5）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TarchAssembler.cs`（含 `TarchEntityKind`、`TarchDecodedRecord`、`TarchAssembler`）
- Test: `tests/CadAgent.Core.Tests/Tarch/TarchAssemblerTests.cs`

**接口**：

```csharp
public enum TarchEntityKind { Axis, Wall, Opening, Column, Elevation, Text, Pipe, PipeFitting, Equipment, Dimension, Symbol, Other, Space }

public sealed record TarchDecodedRecord(
    string Handle, string DxfClass, TarchEntityKind Kind, string? Layer, string? Label,
    IReadOnlyList<string> TextItems, IReadOnlyDictionary<string, string?> Properties,
    IReadOnlyList<TchPointTriple> PointTriples, string Generation, int RawBytesLen, IReadOnlyList<string> Warnings);

public static class TarchAssembler
{
    public static bool IsTarchClassName(string name);          // TCH_/TDb/TARCH 前缀，或含 TARCH/TIANZHENG
    public static TarchEntityKind? ClassifyTarchClass(string name);
    public static List<string> ScanTarchHeaderMarkers(byte[] buf); // 前字边界（PITCH_CIRCLE 不误判）
    public static TarchDecodedRecord Decode(string handle, string dxfClass, string? layer, byte[] raw);
}
```

移植源：`tarch.rs` `classify_tarch_class`（121-149，**加 SPACE/ROOM→Space**，见 R-4）、`has_bounded_ascii_marker`/`scan_tarch_header_markers`（160-180）、`is_tarch_class_name`（delegates cad-enablers，182-185）、`normalize_tarch_label_text`（319-351，上标记法 `m^U2^U→m²`）、`choose_binary_label`（353-386）、`binary_points`（388-439）、`multileader_leader_is_anchored`（441-458）、`read_bit_double_at`/`find_annotation_scale`/`decode_text_height`（460-525）、`dimension2_stream_entity`（560-624）、`decode_binary_tarch_fields`（626-1131）。

**组装要点**：`DecodeBinaryPayload` 给 payload；`TrailingStreamGeneration` → 走流提取器；`InlineGeneration` → 走内联提取器（首字符串不作几何边界，见 Rust 注释）；`TCH_MULTILEADER` 多行全保留 join `"\n"`；`TCH_DIMENSION2` 纸面 3.0mm×对象自身 `$DIMSCALE`（非宿主）；`TCH_DRAWINGNAME` 图名+比例。

**测试**：`Label_Normalization`（`"413.07m^U2^U" → "413.07m²"`）、`Classify_Maps`（TCH_WALL→Wall / TCH_OPENING→Opening / TCH_DOOR→Opening / TCH_WINDOW→Opening / TCH_COLUMN→Column / TCH_AXIS→Axis / TCH_ELEVATION→Elevation / TCH_DIMENSION2→Dimension / TCH_TEXT→Text / TCH_MULTILEADER→Text / TCH_DRAWINGNAME→Text / TCH_SPACE→Space / TCH_EQUIPMENT→Equipment / 非TCH→null）、`HeaderMarker_Boundary`（`"TCH_WALL"` 命中 `"TCH_"`；`"PITCH_CIRCLE"` 不命中）、`ChooseLabel_TitleOverScale`（["总平面图","1:250"] → "总平面图"）。

---

### Task 8: 侧车 + CLI 查看口（T6）

**Files:**
- Create: `src/CadAgent.Data/Tarch/TarchDecodeStore.cs`、`src/CadAgent.Data/Tarch/TarchDecodeService.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.ArchInfo.cs`（`archinfo tarch <图纸>` + `archinfo extract` 输出加 `tarch` 段）
- Modify: `src/CadAgent.Data/ArchInfo/ArchInfoService.cs`、`ArchInfoContext.cs`（加一路输入，见 Task 9）
- Test: `tests/CadAgent.Data.Tests/Tarch/TarchDecodeStoreTests.cs`、`tests/CadAgent.Cli.Tests/ArchInfoTarchCliTests.cs`

**TarchDecodeStore**（`projectDir/.cadagent/tarch-decoded.json`，SourcePath+SourceHash 校验，同 UnparsedCensusStore 形态）：

```csharp
public static class TarchDecodeStore
{
    public static IReadOnlyList<TarchDecodedRecord> Load(string projectDir, string sourcePath);
    public static bool Save(string projectDir, string sourcePath, IReadOnlyList<TarchDecodedRecord> records);
}
```

**TarchDecodeService**（`src/CadAgent.Data/Tarch/TarchDecodeService.cs`）：
`DecodeFile(string dwgPath)`: `new DwgReader(path)` → `Read()` → 取 `TchPayloads` → 对每条用 `doc.Layers`（按 `Handle`）解析 layer 名 → `TarchAssembler.Decode(handle.ToHex, dxfClass, layer, rawBytes)` → 列表。
**单对象容错（spec §6）**：每条 payload 包 `try/catch`——异常→生成 `TarchDecodedRecord(handle, dxfClass, Other, layer, null, [], {}, [], "none", raw.Length, ["decode-error: " + ex.GetType().Name])` 并继续，绝不因 1 个坏对象丢整图；数值有限性检查沿用解码层（`double.IsFinite` 过滤）。

**CLI**：
- `archinfo tarch <图纸>`：只读打开（不改原图）→ 输出 JSON 记录（camelCase：handle/dxfClass/kind/label/textItems/properties，`JsonStringEnumConverter`），脱敏无路径。
- `archinfo extract`：从 `workCopy` 取 `tarch` 记录（先 `TarchDecodeStore.Load`，空则 `DecodeFile`+`Save`）；传给 `ArchInfoService.Run(exploded, original, rules, tarchDecoded)`；stdout JSON 追加 `"tarch": { "count": N, "records": [...] }` 段（`ArchInfoJson.Serialize` 增 optional 参数实现，不改既有字段）。

**测试**：
- `TarchDecodeStore_Roundtrip_And_HashMismatch_ReturnsEmpty`（临时目录，JSON 往返 + 改源哈希 → 空）。
- `Cli_Tarch_MissingFile_ExitsOne`、`Cli_Tarch_Specimen_OutputsCount`（SkippableFact 按标本）。
- `Cli_Extract_OutputIncludesTarchSection`（用合成 DXF 走 `--no-explode`，tarch 段存在且 count 可为 0）。

---

### Task 9: ② 房间/标高属性级（T7）

**Files:**
- Modify: `src/CadAgent.Core/ArchInfo/ArchInfoModel.cs`（不动模型，仅接入）
- Modify: `src/CadAgent.Data/ArchInfo/ArchInfoService.cs`、`ArchInfoContext.cs`（`Build(..., tarchDecoded = null)` 增参 + `TarchDecoded` 属性）
- Modify: `src/CadAgent.Data/ArchInfo/ElevationExtractor.cs`、`RoomDetailExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/TarchAttributeTests.cs`（合成 records 单测）

**实现**：
- `ArchInfoContext`：`IReadOnlyList<TarchDecodedRecord> TarchDecoded { get; init; } = Array.Empty<…>();`（record 尾部可选位置参数），`Build(exploded, original, rules, censusOverride=null, tarchDecoded=null)`。
- `ElevationExtractor.Extract`：新增循环 `foreach (var rec in ctx.TarchDecoded.Where(r => r.Kind == TarchEntityKind.Elevation || r.DxfClass.Contains("ELEVATION", StringComparison.OrdinalIgnoreCase)))`：从 `rec.TextItems`/`Label` 用现有 `ValueRx` 解析数值 → `ElevationFact(FactId: ArchFactId.For("elevation", null, rec.Handle, ordinal++), SheetId: null, Text, ValueMeters: value, Handle: rec.Handle, ArchConfidence.Rule, Provenance.NativeObject)`；解不出进 Warnings（不产出事实）。
- `RoomDetailExtractor.Extract`：`rec.Kind == Space` 的 records：从 `TextItems` 找房名（非纯数字/非面积）与面积（`AreaRx`）配对 → `RoomDetailFact(ArchFactId.For("room", null, rec.Handle, ord), Name, AreaM2, Function: 走现有分类/Unknown, ElectricalRelevant 按现有判定, SheetId: null, Handle: rec.Handle, Centroid: null, Bbox: null, Evidence: $"tarch 解码 {rec.DxfClass}", ArchConfidence.Rule, Provenance.NativeObject)`。
- **风险口径（spec §9）**：若建筑真图解码记录中根本无 TCH_SPACE/TCH_ELEVATION 可读文本，如实按「解码增强+census 并存」交付，不造数据（golden 生成时先跑 `archinfo tarch` 实证）。

**测试**：构造 `TarchDecodedRecord` 列表（合成）注入 `ArchInfoContext`（用 `ArchInfoContext.Build(exploded, null, rules, tarchDecoded: list)` 或直接构造 record（按主构造参数）：
- `ElevationFromTarch_ProducesFact`：`Kind=Elevation, TextItems=["±0.000"]` → ElevationFact 出现，ValueMeters 0；
- `RoomFromTarch_PairsNameAndArea`：`Kind=Space, TextItems=["配电间","12.5"]` → RoomDetailFact Name="配电间", AreaM2=12.5；
- `UnparsableTarchElevation_GoesToWarnings`。

---

### Task 10: ② 门窗/墙/轴网属性级（T8）

**Files:**
- Modify: `src/CadAgent.Data/ArchInfo/EnvelopeExtractor.cs`、`AxisGridExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/TarchAttributeTests.cs`（追加）

**实现**：
- `EnvelopeExtractor`：`foreach rec in ctx.TarchDecoded where Kind ∈ {Wall, Opening, Column}`：`ArchElementKind` 映射（Wall→Wall；Column→Column；Opening→看 `rec.DxfClass` 含 DOOR→Door / WINDOW→Window / 否则 Opening）→ `EnvelopeFact(ArchFactId.For("envelope", null, rec.Handle, ordinal++), kind, rec.Layer ?? "", null, rec.Handle, null, $"tarch 解码 {rec.DxfClass}:{rec.Label}", ArchConfidence.Rule, Provenance.NativeObject)`（Bbox null 诚实不造）。
- `AxisGridExtractor`：`Kind == Axis` 的 `rec`，取 `TextItems`/`Label` 中符合 `LabelRx` 的文本；**无几何定位依据**（TCH_DECODED 无轴坐标）时进 `AmbiguousLabels`（`"tarch 轴号 {label}（{rec.Handle}）无法定位"`），不造 AxisFact 位置（R-6）。

**测试**：`EnvelopeFromTarch_Wall_Opening_Mapped`；`AxisFromTarch_Unlocatable_GoesToAmbiguous`。

---

### Task 11: 端到端 golden 对拍 + 全量门禁 + 变异自检收口（T9）

**Files:**
- Test: `tests/CadAgent.Data.Tests/Tarch/TarchDecodeEndToEndTests.cs`

**测试**（SkippableFact 语料门控）：
- `ElecTdbe01_Decode_Vs_Golden`：`TarchDecodeService.DecodeFile(elec-01)` → 计数 == 205；对 golden 样本逐 handle 比 `TextItems` 含 golden 的 textItems（至少含 label/关键项）；类分布匹配（TCH_DRAWINGNAME 16、TCH_MULTILEADER 16 等）。
- `ElecTdbe02_Decode_Vs_Golden`：count 342，TCH_EQUIPMENT 解出 `TwtSys(...)` 文本。
- `ArchS1/2/3` golden：matched 至少对齐 golden 样本（truncated 场景只断言样本层）。

**收口**：
- 全量门禁 `dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`：与基线同计/0 fail/同 skip。
- 变异自检（红绿证）：把 `TchInlineScan.MaxInlineStringLen` 改为 4 → `TchInlineScanTests`/`TchBinaryDecoderTests` 必须红 → 还原 → 绿。
- THIRD-PARTY-NOTICES.md 最终条目校验（tarch_binary.rs/tarch.rs → 各 C# 文件列全）。
- 提交。

```bash
git commit -m "feat(tarch): 天正位流解码端到端——golden 对拍/全量门禁/变异自检收口"
```
