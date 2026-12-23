using System.Security.Cryptography;
using System.Text.Json;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TarchDecodeStoreTests
{
    [Fact]
    public void TarchDecodeStore_Roundtrip_And_HashMismatch_ReturnsEmpty()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tarch-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string src = Path.Combine(dir, "a.dwg");
            File.WriteAllText(src, "v1");
            var records = new List<TarchDecodedRecord>
            {
                new("118F1", "TCH_DRAWINGNAME", TarchEntityKind.Text, "E-TEXT", "标高",
                    new[] { "标高", "1:100" },
                    new Dictionary<string, string?> { ["PIPE_OUTER_DN"] = "20" },
                    new[] { new TchPointTriple(0, 64, new[] { 1.5, 2.5, 3.5 }, 300.0) },
                    "stream", 225, new List<string>()),
                new("11931", "TCH_WALL", TarchEntityKind.Wall, null, null,
                    Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
                    "none", 7, new[] { "decode-error: InvalidDataException" }),
            };

            Assert.True(TarchDecodeStore.Save(dir, src, records));
            var loaded = TarchDecodeStore.Load(dir, src);
            Assert.Equal(2, loaded.Count);

            // JSON 往返：字段逐一等值（IReadOnlyList/Dictionary 引用相等不构成结构比较）
            var a = loaded[0];
            Assert.Equal("118F1", a.Handle);
            Assert.Equal("TCH_DRAWINGNAME", a.DxfClass);
            Assert.Equal(TarchEntityKind.Text, a.Kind);
            Assert.Equal("E-TEXT", a.Layer);
            Assert.Equal("标高", a.Label);
            Assert.Equal(new[] { "标高", "1:100" }, a.TextItems);
            Assert.Equal("20", a.Properties["PIPE_OUTER_DN"]);
            var pt = Assert.Single(a.PointTriples);
            Assert.Equal(0, pt.StartBit);
            Assert.Equal(64, pt.EndBit);
            Assert.Equal(new[] { 1.5, 2.5, 3.5 }, pt.Values);
            Assert.Equal(300.0, pt.HeightAfter);
            Assert.Equal("stream", a.Generation);
            Assert.Equal(225, a.RawBytesLen);
            Assert.Empty(a.Warnings);

            var b = loaded[1];
            Assert.Equal("11931", b.Handle);
            Assert.Equal(TarchEntityKind.Wall, b.Kind);
            Assert.Null(b.Layer);
            Assert.Null(b.Label);
            Assert.Equal("none", b.Generation);
            Assert.Equal(7, b.RawBytesLen);
            Assert.Equal(new[] { "decode-error: InvalidDataException" }, b.Warnings);

            // 序列化契约：camelCase + 枚举字符串（sidecar 原文取证）
            string sidecar = Path.Combine(dir, ".cadagent", "tarch-decoded.json");
            Assert.True(File.Exists(sidecar));
            using (var doc = JsonDocument.Parse(File.ReadAllText(sidecar)))
            {
                var rec0 = doc.RootElement.GetProperty("records")[0];
                Assert.Equal("Text", rec0.GetProperty("kind").GetString());
                Assert.Equal("TCH_DRAWINGNAME", rec0.GetProperty("dxfClass").GetString());
                Assert.Equal(225, rec0.GetProperty("rawBytesLen").GetInt32());
            }

            // 源变化 → SourceHash 失配 → fail-closed 空（同 UnparsedCensusStore 语义）
            File.WriteAllText(src, "v2");
            Assert.Empty(TarchDecodeStore.Load(dir, src));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Load_MissingSidecar_Or_MissingSource_ReturnsEmpty()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tarch-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string src = Path.Combine(dir, "a.dwg");
            File.WriteAllText(src, "v1");
            Assert.Empty(TarchDecodeStore.Load(dir, src));   // 无 sidecar

            Assert.True(TarchDecodeStore.Save(dir, src, new[]
            {
                new TarchDecodedRecord("1", "TCH_WALL", TarchEntityKind.Wall, null, null,
                    Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
                    "none", 1, Array.Empty<string>()),
            }));
            File.Delete(src);
            Assert.Empty(TarchDecodeStore.Load(dir, src));   // 源缺失 → 空
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Load_CorruptRecordElements_ReturnsEmpty()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tarch-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string src = Path.Combine(dir, "a.dwg");
            File.WriteAllText(src, "v1");
            // 自含夹具：手写侧车字节 + 与 store 同法取指纹（SHA-256 全大写 hex + GetFullPath），
            // 确保 SourcePath+SourceHash 命中——空结果只能来自元素闸，不可能是哈希失配。
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(src)));
            string cadagent = Path.Combine(dir, ".cadagent");
            Directory.CreateDirectory(cadagent);
            string sidecar = Path.Combine(cadagent, "tarch-decoded.json");

            static string Envelope(string srcPathJson, string hash, string recordsJson) =>
                $$"""
                {
                  "sourcePath": {{srcPathJson}},
                  "sourceHash": "{{hash}}",
                  "producer": "test",
                  "records": {{recordsJson}}
                }
                """;

            const string validRecord =
                """{"handle":"AB","dxfClass":"TCH_WALL","kind":"Wall","textItems":[],"properties":{},"pointTriples":[],"generation":"none","rawBytesLen":3,"warnings":[]}""";
            string srcPathJson = JsonSerializer.Serialize(Path.GetFullPath(src));

            // 正控：路径+哈希匹配 + 合法元素 → 正常载入（钉住夹具指纹确实命中）。
            File.WriteAllText(sidecar, Envelope(srcPathJson, hash, "[" + validRecord + "]"));
            var ok = TarchDecodeStore.Load(dir, src);
            Assert.Equal("AB", Assert.Single(ok).Handle);

            // 元素闸（Fix Round 1）：JSON 合法 + 指纹命中但元素损坏 → 整体空。
            // 1) null 元素——旧实现原样返回 1 条 null，下游 TarchJson.Project(r.Handle) NRE 杀 extract。
            File.WriteAllText(sidecar, Envelope(srcPathJson, hash, "[null]"));
            Assert.Empty(TarchDecodeStore.Load(dir, src));

            // 2) {} 元素（缺 Handle/DxfClass 等必填）→ 同判损坏。
            File.WriteAllText(sidecar, Envelope(srcPathJson, hash, "[{}]"));
            Assert.Empty(TarchDecodeStore.Load(dir, src));

            // 3) 混入（合法+坏元素同列表）→ 同样整体空（不做部分信任）。
            File.WriteAllText(sidecar, Envelope(srcPathJson, hash, "[" + validRecord + ", null]"));
            Assert.Empty(TarchDecodeStore.Load(dir, src));

            // 4) 列表缺字段（textItems/properties/warnings 省略）→ 同判损坏（终审 Fix 4）：
            //    旧闸放行后 rec.TextItems.Where(...) NRE 杀 extract——corrupt → empty，绝不炸下游。
            File.WriteAllText(sidecar, Envelope(srcPathJson, hash,
                """[{"handle":"AC","dxfClass":"TCH_SPACE","kind":"Space"}]"""));
            Assert.Empty(TarchDecodeStore.Load(dir, src));

            // 5) 显式 null 列表 → 同判损坏（JSON null 与缺字段同门）。
            File.WriteAllText(sidecar, Envelope(srcPathJson, hash,
                """[{"handle":"AD","dxfClass":"TCH_SPACE","kind":"Space","textItems":null,"properties":null,"warnings":null}]"""));
            Assert.Empty(TarchDecodeStore.Load(dir, src));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
