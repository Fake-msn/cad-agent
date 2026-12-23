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
}
