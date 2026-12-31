# 天正 TCH 写回管道与往返保真门禁（P1）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 让 `TCH_DIMENSION2` 能「读 → 改 → 写 → 再读」，并用三档门禁保证不丢、不坏、不静默漂移。

**Architecture:** 字节流写回器为主（源 DWG 只读 → 副本 → 写回 → 我方解码器再读回），真机（AutoCAD 2017 + 天正 V10 `sys21x64`）只作验证门。首期只做 identity 往返基线 + **等长明文字段改**（不改任何流长度）。

**Tech Stack:** .NET 8 / C#、vendored ACadSharp 3.8.35（已带 CadAgent 补丁）、xUnit、`TchBitReader`/`TchPayloadCodec`/`TchEncDim2Decoder`/`TchDim2V5Decoder`、AutoCAD COM（`AcadRuntime`）。

**Spec:** `docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md`

## Global Constraints

- **原件只读**：源 DWG 永不写；一切产出为新文件；每次写回前后对源做 SHA256 记账与复核。
- **等长硬约束**：首期改写不得改变任何流长度；BitDouble 字段**仅当原编码选择子为 0（原始 double）**才可改，选择子 1/2（压缩 1.0/0.0，仅 2 位）一律拒绝。
- **fail-closed**：结构不符/越界/非有限/长度变化 → 返回 null 或拒绝，绝不猜。
- **门禁不降级**：真机门不可用 → 标记「未验证」并**阻断交付**，不得记为通过。
- **内核基准**：以真机 `sys21x64`（sha256 `a0159df70724fded1454e0123716d5847db6825641316f6818dcb2ee2c524b13`）为准；已逆向的 `sys22x64`（`0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`）仅作对照；内核参数必须显式配置，不硬编码。
- **标本**：`outputs/specimens/elec-tdbe/elec-tdbe-01|02.dwg`、`outputs/spike-xindu/drawings/arch/`（s1/s2/s3）、`outputs/specimens/tch-extra/*.dwg`；测试用 `[SkippableFact]` + 缺席跳过 + 在场必真断言；**不得在标本目录落 working sidecar**（先 `File.Copy` 到临时目录）。
- **提交身份**：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit …`（不改 git config）。
- **不 push、不建 PR、不合并**；合并前另派 C# 测试 ISTQB 审查（由主控派）。
- **分支与载体**：本计划按「整文件重写」分支编写（最可能，因 DWG section 走 LZ77）。若 Task 1 判定目标 section **未压缩**，Task 1 报告须附「原位补丁」可行性评估，由主控裁定是否改写 Task 4/5；Task 2/3/6/7/8/9 在两条分支下都成立。

---

### Task 1: Gate 0 前置探针（3 项）+ 分支裁定

**Files:**
- Create: `outputs/tch-writeback-acceptance/gate0/report.md`（gitignored 证据）
- Create: `tests/CadAgent.Data.Tests/Writeback/Gate0ProbeTests.cs`（探针的可复跑部分）

**Interfaces:**
- Produces: 报告三节结论 `G0-1 压缩判定` / `G0-2 非 TCH identity 往返保真` / `G0-3 写侧三流钩子可行性`，每节含证据与**分支裁定**；后续 Task 4 的挂点（vendored 方法名 + 行号）以本报告为准。

- [ ] **Step 1: 写探针测试（G0-2 骨架）**

```csharp
// tests/CadAgent.Data.Tests/Writeback/Gate0ProbeTests.cs
using ACadSharp.IO;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

public class Gate0ProbeTests
{
    [SkippableFact]
    public void G0_2_DwgWriter_RoundTrips_NonTch_Payloads()
    {
        string? src = TarchSpecimens.ArchS3();          // AC1018
        Skip.If(src is null, "标本不在场");
        string tmpSrc = Path.Combine(Path.GetTempPath(), $"g02-{Guid.NewGuid():N}.dwg");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"g02-{Guid.NewGuid():N}-out.dwg");
        File.Copy(src!, tmpSrc, overwrite: true);
        try
        {
            using var reader = new DwgReader(tmpSrc);
            var doc = reader.Read();
            var tchBefore = reader.TchPayloads.Items.Count;
            using (var writer = new DwgWriter(tmpOut, doc)) { writer.Write(); }

            using var re = new DwgReader(tmpOut);
            var doc2 = re.Read();
            Assert.Equal(doc.Entities.Count, doc2.Entities.Count);   // 非 TCH 实体数守恒
            Assert.Equal(tchBefore, re.TchPayloads.Items.Count);      // 探针期 TCH 仍被写器丢弃，仅记录不断言为 0
        }
        finally { File.Delete(tmpSrc); File.Delete(tmpOut); }
    }
}
```

- [ ] **Step 2: 跑测试确认当前行为**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~Gate0Probe" -v minimal`
Expected: 若 `DwgWriter` 存在可用构造/写入口则 PASS 或因 TCH 计数不等 FAIL（两种都要记录实际数字）；若 API 不可用则编译失败——**编译失败即 G0-2 的第一条证据**，记录后按 Step 3 调整调用方式再跑。

- [ ] **Step 3: 完成 G0-1 压缩判定**

在 `src/third-party/ACadSharp/ACadSharp/IO/DWG/` 读 `DwgReader`/`DwgFileHeader*` 的 section 读取路径，确认 s1（AC1027）与 s3（AC1018）目标对象所在 section 是否经 `DwgLZ77AC18Decompressor`/`DwgLZ77AC21Decompressor`。把结论（压缩/未压缩 + 证据文件:行）写进报告。

- [ ] **Step 4: 完成 G0-3 写侧钩子可行性**

读 `DwgStreamWriters/DwgObjectWriter.cs`（`isEntitySupported` 的 `case UnknownEntity: return false`、`writeCommonEntityData`/`writeCommonData`）与 `DwgStreamReaders/DwgObjectReader.cs:6091 captureTchPayload`，给出**写侧对称挂点**（方法名 + 行号 + 需要写回的字段：handle/owner/layer/entityMode + `ClassBytes`/`TextBytes`/`HandleBytes`）。若 R2010+ 三流写回需要 `DwgMergedStreamWriter` 支持而当前不可用，如实记为阻塞。

- [ ] **Step 5: 写报告 + 裁定 + 提交**

报告须含：三节结论、每节证据（文件:行 / 测试输出）、**分支裁定**（整文件重写 / 原位补丁 / 停损）、Task 4 挂点清单。
Run: `git add tests/CadAgent.Data.Tests/Writeback/Gate0ProbeTests.cs && git commit -m "test(writeback): Gate 0 探针骨架与可复跑证据"`
**停损**：任一项不过 → 停止本计划后续任务，按 spec §9 改评估「仅 COM 写回」并向主控报告。

---

### Task 2: 写回计划模型 + 字段位位置 trace

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchWritebackPlan.cs`
- Create: `src/CadAgent.Core/Cad/Tarch/TchFieldTrace.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchEncDim2Decoder.cs`（`Decode` 增可选 trace 参数，**读取顺序单一来源**）
- Modify: `src/CadAgent.Core/Cad/Tarch/TchDim2V5Decoder.cs`（同上）
- Test: `tests/CadAgent.Core.Tests/Tarch/TchFieldTraceTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record TchFieldEdit(string Field, int Index, double Value);`（`Field` ∈ `origin.x|origin.y|origin.z|dir|off|segment|point.x|point.y`）
  - `public sealed record TchWritebackPlan(string Handle, IReadOnlyList<TchFieldEdit> Edits);`
  - `public sealed record TchFieldSpan(string Field, int Index, long BitStart, int BitLength, byte Selector);`
  - `public static class TchFieldTrace { public static IReadOnlyList<TchFieldSpan> FromEnc(TchEncDim2Result r, byte[] main, IReadOnlyList<string> textStrings); public static IReadOnlyList<TchFieldSpan> FromV5(TchDim2V5Result r, byte[] main); }`
  - 解码器新签名：`Decode(byte[] main, IReadOnlyList<string> textStrings, List<TchFieldSpan>? spans = null)` / `Decode(byte[] main, List<TchFieldSpan>? spans = null)`；**既有调用零改动**（默认 null）。

- [ ] **Step 1: 写失败测试（位置正确性）**

```csharp
// tests/CadAgent.Core.Tests/Tarch/TchFieldTraceTests.cs
using CadAgent.Core.Cad.Tarch;
using Xunit;

namespace CadAgent.Core.Tests.Tarch;

public class TchFieldTraceTests
{
    [Fact]
    public void FromV5_OriginSpans_PointAtRawDoubles()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);                 // ver=5
        w.BitDoubleRaw(200.0);        // d8
        w.BitDoubleRaw(0.0);          // d10
        w.Bits(0, 8);                 // tbf
        w.BitLongZero();              // fieldCnt=0
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);                 // ver2=1
        w.BitDoubleRaw(10.0); w.BitDoubleRaw(20.0); w.BitDoubleRaw(0.0);   // origin (X,Y,Z)
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);                          // dir, off
        w.BitShort8(0);               // n=0 段
        w.BitShort8(0);               // flags=0
        byte[] main = w.ToArray();

        var spans = new List<TchFieldSpan>();
        var r = TchDim2V5Decoder.Decode(main, spans);
        Assert.NotNull(r);
        var ox = Assert.Single(spans, s => s.Field == "origin.x");
        Assert.Equal(0, ox.Selector);              // 原始 double
        Assert.Equal(66, ox.BitLength);            // 2 位选择子 + 64 位
        var probe = new TchBitReader(main, ox.BitStart + 2);
        Assert.Equal(10.0, probe.ReadRawDouble()); // 位置确实指向该值
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~TchFieldTrace" -v minimal`
Expected: FAIL（`TchFieldSpan`/`Decode(main, spans)` 未定义）。

- [ ] **Step 3: 实现 trace（解码器内记录，读取顺序不变）**

在两个 `Decode` 中，把每处 `r.ReadBitDouble()` / `r.ReadRawDouble()` 改为「先记 `long start = r.Position;` → 读 → 记 span」，用 `ReadBitDoubleStrict()` 取选择子（选择子 3 → 仍按原逻辑返回 null）。示例（V5 origin）：

```csharp
long s0 = r.Position;
var oxr = r.ReadBitDoubleStrict();
if (oxr is null) return null;
spans?.Add(new TchFieldSpan("origin.x", 0, s0, (int)(r.Position - s0), oxr.Value.Selector));
```

AC1027 路注意流内顺序为 **(Y, Z, X)**：`a`→`origin.y`、`b`→`origin.z`、`c`→`origin.x`（与 `TchEncDim2Decoder` 现有 `ox = c, oy = a, oz = b` 一致）。点表 `ReadRawDouble` 记 `point.x`/`point.y`（`Selector = 0`，`BitLength = 64`）。段长记 `segment`（AC1018）。

- [ ] **Step 4: 跑测试 + 既有解码器测试全绿**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal`
Expected: PASS，且既有 `TchEncDim2DecoderTests`/`TchDim2V5DecoderTests` 数量与结果不变（零回归）。

- [ ] **Step 5: 提交**

`git add` 上述 5 个文件 → `git commit -m "feat(writeback): 写回计划模型与字段位位置 trace（解码器单一读取来源）"`

---

### Task 3: 等长位级补丁器

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchPayloadPatcher.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchPayloadPatcherTests.cs`

**Interfaces:**
- Consumes: `TchFieldSpan`（Task 2）、`TchWritebackPlan`。
- Produces: `public static class TchPayloadPatcher { public static byte[]? Apply(byte[] main, IReadOnlyList<TchFieldSpan> spans, IReadOnlyList<TchFieldEdit> edits); }` —— 返回**新数组**（不就地改入参）；任何不可改情形返回 `null`。

- [ ] **Step 1: 写失败测试（成功 + 四类拒绝）**

```csharp
[Fact]
public void Apply_RawBitDoubleOrigin_ReplacesValueInPlace()
{
    byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);          // 复用 Task 2 的布点助手
    var spans = TraceOf(main);
    byte[]? patched = TchPayloadPatcher.Apply(main, spans,
        new[] { new TchFieldEdit("origin.x", 0, 99.5) });
    Assert.NotNull(patched);
    Assert.Equal(main.Length, patched!.Length);                 // 等长
    var r = TchDim2V5Decoder.Decode(patched);
    Assert.Equal(99.5, r!.Origin.X);
    Assert.Equal(20.0, r.Origin.Y);                            // 未改字段不变
}

[Fact] public void Apply_CompressedSelector_IsRejected() { /* 构造 BitDoubleZero() 的 origin → Apply 返回 null */ }
[Fact] public void Apply_UnknownField_IsRejected() { /* Field="flags" → null */ }
[Fact] public void Apply_NonFiniteValue_IsRejected() { /* double.NaN → null */ }
[Fact] public void Apply_SpanOutOfRange_IsRejected() { /* BitStart 越界 → null */ }
```

- [ ] **Step 2: 跑测试确认失败**（`TchPayloadPatcher` 未定义）。

- [ ] **Step 3: 实现**

```csharp
public static byte[]? Apply(byte[] main, IReadOnlyList<TchFieldSpan> spans, IReadOnlyList<TchFieldEdit> edits)
{
    if (main is null || spans is null || edits is null) return null;
    if (edits.Count == 0) return (byte[])main.Clone();
    var buf = (byte[])main.Clone();
    foreach (var e in edits)
    {
        if (!double.IsFinite(e.Value)) return null;
        var span = spans.FirstOrDefault(s => s.Field == e.Field && s.Index == e.Index);
        if (span is null) return null;                       // 未知字段/索引 → 拒绝
        if (span.Selector != 0) return null;                 // 压缩编码不可等长改写
        long bitPos = span.BitStart + (span.BitLength == 66 ? 2 : 0);   // BitDouble 跳过 2 位选择子；RawDouble 无选择子
        if (bitPos < 0 || bitPos + 64 > (long)buf.Length * 8L) return null;
        long bits = BitConverter.DoubleToInt64Bits(e.Value);
        for (int i = 0; i < 8; i++) WriteByteAtBit(buf, bitPos + 8L * i, (byte)((bits >> (8 * i)) & 0xff));
    }
    return buf;
}

private static void WriteByteAtBit(byte[] buf, long bitPos, byte value)
{
    for (int i = 0; i < 8; i++)
    {
        long p = bitPos + i;
        int mask = 0x80 >> (int)(p & 7);
        int bi = (int)(p >> 3);
        bool on = ((value >> (7 - i)) & 1) != 0;             // MSB-first，与 TchBitReader 一致
        if (on) buf[bi] |= (byte)mask; else buf[bi] &= (byte)~mask;
    }
}
```

- [ ] **Step 4: 跑测试 + 变异自检**

Run: Core.Tests 全量 → PASS。
变异自检（写进报告）：把 `span.Selector != 0` 判断去掉 → `Apply_CompressedSelector_IsRejected` 必红；把 `WriteByteAtBit` 的 MSB-first 改成 LSB-first → `Apply_RawBitDoubleOrigin_ReplacesValueInPlace` 必红；各自还原。

- [ ] **Step 5: 提交** → `feat(writeback): 等长位级补丁器（仅原始 double 字段，压缩编码拒绝）`

---

### Task 4: 写侧 TCH 载荷写回钩子（identity）

**Files:**
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamWriters/DwgObjectWriter.cs`（挂点以 Task 1 报告为准）
- Create: `src/third-party/ACadSharp/ACadSharp/IO/TchPayloadWriteback.cs`（写侧载荷提供器，镜像 `TchRawPayloadCapture`）
- Create: `src/CadAgent.Data/Writeback/TchWritebackService.cs`
- Test: `tests/CadAgent.Data.Tests/Writeback/TchIdentityRoundTripTests.cs`

**Interfaces:**
- Consumes: Task 1 报告的挂点清单；`TchRawPayload`。
- Produces:
  - `public sealed class TchPayloadWriteback { public IReadOnlyDictionary<ulong, TchRawPayload> ByHandle { get; } public void Add(TchRawPayload p); }`（写侧提供器）
  - `public static class TchWritebackService { public static TchWritebackOutcome WriteIdentity(string sourceDwg, string outputDwg); public static TchWritebackOutcome WriteWithPlan(string sourceDwg, string outputDwg, IReadOnlyList<TchWritebackPlan> plans); }`
  - `public sealed record TchWritebackOutcome(bool Ok, string? Reason, int TchWritten, int TchExpected);`

- [ ] **Step 1: 写失败测试（identity 往返，s3 AC1018）**

```csharp
[SkippableFact]
public void WriteIdentity_Ac1018_TchPayloadsSurviveByteForByte()
{
    string? src = TarchSpecimens.ArchS3();
    Skip.If(src is null, "标本不在场");
    string tmpSrc = TempCopy(src!), tmpOut = TempPath(".dwg");
    try
    {
        var outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
        Assert.True(outcome.Ok, outcome.Reason);
        Assert.Equal(outcome.TchExpected, outcome.TchWritten);

        using var a = new DwgReader(tmpSrc); a.Read();
        using var b = new DwgReader(tmpOut); b.Read();
        var byHandleB = b.TchPayloads.Items.ToDictionary(p => p.Handle);
        foreach (var p in a.TchPayloads.Items)
        {
            var q = byHandleB[p.Handle];
            Assert.Equal(p.RawBytes, q.RawBytes);
            Assert.Equal(p.ClassBytes, q.ClassBytes);
            Assert.Equal(p.TextBytes, q.TextBytes);
            Assert.Equal(p.HandleBytes, q.HandleBytes);
        }
    }
    finally { File.Delete(tmpSrc); File.Delete(tmpOut); }
}
```

- [ ] **Step 2: 跑测试确认失败**（`TchWritebackService` 未定义 / TCH 载荷数 0）。

- [ ] **Step 3: 实现写侧提供器 + 钩子**

在 `DwgObjectWriter` 的实体有效性判定处放行带写回载荷的 TCH 实体（不再走 `case UnknownEntity: return false`），并在写实体数据的挂点把 `ClassBytes`/`TextBytes`/`HandleBytes` 按 Task 1 报告确认的流写回（AC1027 走三流；AC1018 走内联）。**不得**改动其它实体类型的写出路径。

- [ ] **Step 4: 实现 `TchWritebackService`**（源只读：先 `File.Copy(source → temp)`，对 temp 读+写；产出 `outputDwg`；源 SHA 记账前后一致，否则 `Ok=false`）。

- [ ] **Step 5: 跑测试（s3 AC1018 + s1 AC1027 各一条 identity）** → PASS；失败则按 Task 1 报告调整挂点，**不得**改测试断言去迁就实现。

- [ ] **Step 6: 提交** → `feat(writeback): 写侧 TCH 载荷写回钩子与 identity 往返服务`

---

### Task 5: 往返保真门禁（①②）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchRoundTripGate.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchRoundTripGateTests.cs`
- Test: `tests/CadAgent.Data.Tests/Writeback/TchRoundTripGateSpecimenTests.cs`

**Interfaces:**
- Consumes: `TchRawPayload` 列表（源/产出）、`TchWritebackPlan`。
- Produces: `public sealed record TchGateResult(bool Passed, IReadOnlyList<string> Failures);` 与 `public static class TchRoundTripGate { public static TchGateResult Evaluate(IReadOnlyList<TchRawPayload> before, IReadOnlyList<TchRawPayload> after, IReadOnlyList<TchWritebackPlan> plans); }`

- [ ] **Step 1: 写失败测试（4 类失败 + 1 类通过）**

```csharp
[Fact] public void Evaluate_IdenticalPayloads_Passes() { /* before==after、plans 空 → Passed */ }
[Fact] public void Evaluate_MissingHandle_Fails() { /* after 少一个 handle → Failures 含 "missing" */ }
[Fact] public void Evaluate_UneditedObjectChanged_Fails() { /* 未在 plan 中的对象字节不同 → Failures 含 "unmodified-changed" */ }
[Fact] public void Evaluate_EditedFieldNotApplied_Fails() { /* plan 改了 origin.x 但 after 未变 → Failures 含 "edit-not-applied" */ }
[Fact] public void Evaluate_StreamLengthChanged_Fails() { /* 目标对象 ClassBytes 长度变化 → Failures 含 "length-changed" */ }
```

- [ ] **Step 2: 跑测试确认失败**。

- [ ] **Step 3: 实现**（按 handle 对齐；①语义：目标对象用对应解码器再解，被改字段等于目标值、其余字段等于源；②结构：非目标对象三流逐字相等、目标对象三流长度不变、handle 集合相等）。

- [ ] **Step 4: 跑测试 + 接入 Task 4 服务**（`TchWritebackService` 返回前必过门禁，不过则 `Ok=false` 且不产出交付文件）。

- [ ] **Step 5: 提交** → `feat(writeback): 往返保真门禁①②（语义 + 结构零差异）`

---

### Task 6: 等长改写往返（AC1027 / AC1018）

**Files:**
- Modify: `src/CadAgent.Data/Writeback/TchWritebackService.cs`
- Test: `tests/CadAgent.Data.Tests/Writeback/TchEditRoundTripTests.cs`

**Interfaces:**
- Consumes: Task 2/3/4/5。
- Produces: `WriteWithPlan` 端到端可用（源 → 副本 → 补丁 → 写回 → 门禁 → 产出）。

- [ ] **Step 1: 写失败测试**

```csharp
[SkippableFact] public void WriteWithPlan_Ac1027_OriginAndPointTable()   // s1：改 origin.x + 点表坐标
[SkippableFact] public void WriteWithPlan_Ac1018_OriginDirOffSegments()  // s3：改 origin + dir + off + segment[i]
[SkippableFact] public void WriteWithPlan_CompressedField_IsRejectedWithoutOutput()  // 目标字段为压缩编码 → Ok=false 且不产出文件
```

- [ ] **Step 2: 跑测试确认失败**。

- [ ] **Step 3: 实现**：`WriteWithPlan` 对每个 plan：定位 payload（按 handle）→ 用 Task 2 trace 取 spans → Task 3 `Apply`（null 即整体拒绝、不产出）→ 交给写侧提供器 → 写 → 门禁。

- [ ] **Step 4: 跑测试 + 标本规模核对**（s1 668 条 dim2、s3 136 条、elec-01 6 条：记录「可改字段命中率」，如实写进报告，不改 spec 数字）。

- [ ] **Step 5: 提交** → `feat(writeback): 等长改写端到端往返（AC1027 origin+点表 / AC1018 全明文字段）`

---

### Task 7: 真机验证门（③）

**Files:**
- Create: `src/CadAgent.Adapters.Acad/TchLiveVerifier.cs`
- Modify: `src/CadAgent.Data/Writeback/TchWritebackService.cs`（接门禁③）
- Test: `tests/CadAgent.Adapters.Acad.Tests/TchLiveVerifierTests.cs`（单测只覆盖「不可用 → 未验证 → 阻断」与参数装配；真机路径标 `[SkippableFact]`）

**Interfaces:**
- Produces: `public sealed record TchLiveVerdict(bool Verified, bool Blocked, IReadOnlyList<string> Notes, int? EntityCount);` 与 `public static class TchLiveVerifier { public static TchLiveVerdict Verify(string dwgPath, TimeSpan deadline); }`

- [ ] **Step 1: 写失败测试**

```csharp
[Fact] public void Verify_NoRuntime_ReturnsBlockedUnverified()   // 注入不可用运行时 → Verified=false 且 Blocked=true
[Fact] public void Verify_RepairDialogDetected_ReturnsBlocked()  // 注入「发现修复框」→ Blocked=true
[SkippableFact] public void Verify_RealAutoCad_NoRepairDialog_CountsPreserved()  // 真机在场才跑
```

- [ ] **Step 2: 跑测试确认失败**。

- [ ] **Step 3: 实现**（基于既有 `AcadRuntime`：`Open` → 看门狗轮询弹框（复用 `AcadWindows`/`ExplodeOptions` 同款 deadline 语义）→ `EntityCount()` 与源计数比对 → `Close(false)`）。**不得**在真机不可用时返回 Verified=true。

- [ ] **Step 4: 跑单测 + 一次真机尝试**（真机不可用/授权提示框阻塞 → 记录实际现象到报告，判定保持 Blocked）。

- [ ] **Step 5: 提交** → `feat(writeback): 真机验证门③（不弹修复框 + 计数守恒；不可用即阻断）`

---

### Task 8: 内核参数化 + sys21↔sys22 写侧差异核对

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchKernelParams.cs`
- Create: `outputs/tch-writeback-acceptance/kernel-diff/report.md`（证据，gitignored）
- Test: `tests/CadAgent.Core.Tests/Tarch/TchKernelParamsTests.cs`

**Interfaces:**
- Produces: `public sealed record TchKernelParams(string KernelId, int FieldOffsetShift, int TextTableOffset, int OwnVerGate, int Ver18Set);` + `public static class TchKernelParams { public static TchKernelParams For(string kernelId); }`（未知 kernelId → 抛 `ArgumentException`，不猜）。

- [ ] **Step 1: 用 REA/Ghidra 对照两个内核的写侧路径**（`TDbDimension2::dwgOutFields`、`TEntityBase::DwgOutFields`、`TEntityFields::DwgOut`；目标 `C:\Tangent\TArchT20V10\sys21x64\tch_kernal.arx` 与 `sys22x64\tch_kernal.arx`）。**观察 / 推断 / 未知分开标注**，证据（SHA256 + evidence_id + 采集日期）落报告。
- [ ] **Step 2: 写失败测试**（`For("sys21x64")` 返回与 `For("sys22x64")` 不同的 `FieldOffsetShift`；`For("unknown")` 抛异常）。
- [ ] **Step 3: 实现参数表**（只登记已核实项；未核实项不写默认值，改为「该 kernelId 不可用于写回」）。
- [ ] **Step 4: 跑测试 + 提交** → `feat(writeback): 内核参数表（sys21 基准，sys22 对照，未核实项 fail-closed）`

---

### Task 9: 验证矩阵 V1~V5 + 收口

**Files:**
- Create: `outputs/tch-writeback-acceptance/closure/report.md`
- Modify: `docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md`（回填 closure 实测）
- Test: `tests/CadAgent.Data.Tests/Writeback/TchVerificationMatrixTests.cs`

**Interfaces:**
- Consumes: Task 1~8 全部产物。

- [ ] **Step 1: 逐条落 V1~V5 测试**（V1 名字编码：identity 下名字字段零差异；V2 版本字节：往返后 `ver`/`ver18`/`ver2` 与源一致，AC1027 与 AC1018 各一例；V3 字段表：含「非零 fieldCnt」合成用例的往返一致性；V4 量测文本表：identity 下文本表逐条一致；V5 `IsBind`：构造「位已置但引用为空」合成载荷，验证规避后不错位）。
- [ ] **Step 2: 跑测试 + 全项目门禁**

Run（前台同步，逐项目）:
```
dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj -v minimal
dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj -v minimal
dotnet test tests/CadAgent.Adapters.Acad.Tests/CadAgent.Adapters.Acad.Tests.csproj -v minimal
```
Expected: 0 失败（跳过项如实记录）。

- [ ] **Step 3: 写 closure 报告**（每条 R/V：结论 + 证据；**未闭合项显式列出**；真机门实际状态；可改字段命中率实测）。
- [ ] **Step 4: 回填 spec closure + 提交** → `docs(writeback): P1 收口——验证矩阵 V1~V5 实测与残差披露`

---

## 自检记录（写完计划后自查）

- **Spec 覆盖**：§3 Gate 0 → Task 1；§4 架构/单元 → Task 2~7；§5 可改字段 → Task 3/6；§6 门禁 → Task 5/7；§7 验证矩阵 → Task 9；§4.3 内核 → Task 8；§9 停损 → Task 1 Step 5 + Task 8 Step 3。
- **分支依赖**：Task 4/5 的挂点依赖 Task 1 报告；Task 2/3/6/7/8/9 与载体分支无关。
- **类型一致性**：`TchFieldSpan`/`TchFieldEdit`/`TchWritebackPlan` 在 Task 2 定义，Task 3/5/6 只消费不改签名；`TchWritebackOutcome` 在 Task 4 定义，Task 6/7 复用。
