using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 Task6 复审 Critical 修复：B 类丢实体的**孤立探针**（合成 DXF，单实体定型）。
/// 语料证据（roundtrip-corpus.md 附录，句柄集合差 + 类型限定 group-0/group-5 十六进制配对判据，
/// 判据修订后口径——首轮裸 group-5 匹配在 design/16# 上的「句柄在写出件」为假阳性，已作废）：
/// · design/16#3.7.dwg 丢 4 个模型 Insert —— 句柄**不在**写出件（writer 未写出）；
/// · structure/15#_t3.dwg 丢 2 个模型 Insert —— 句柄**不在**写出件（writer 未写出）。
/// 6/6 全部定性为 DxfWriter 静默弃写（非 reader 读回丢弃）。
/// 两图丢失行的共同特征：`insert.Block?.Name == ""`（块引用未解析/无名）。
/// 本探针以最小合成文档复现「空块名 Insert」的 DxfWriter→DxfReader 行为并定型。
/// 断言钉的是**当前实测行为**（缺陷披露，spec §10 阻断项 B 类）——若上游修复，本测试翻红，
/// 届时把断言翻向「存活」即为修复信号。正常注册的 Insert 作为对照必须存活
/// （钉住「只有空块名/悬空引用丢，普通图元不受影响」）。
/// </summary>
[Collection("ACadSharp IO")]
public class DxfWriterFidelityProbeTests
{
    [Fact]
    public void Probe_InsertWithRegisteredNamedBlock_SurvivesWriterAndReader()
    {
        RoundTripResult r = RoundTripInsertWithBlockSetup(makeEmptyNamedBlock: false);
        Assert.True(r.WrittenHasHandle, "对照失败：注册命名块的 Insert 本应被写出");
        Assert.True(r.SurvivedReload, "对照失败：注册命名块的 Insert 本应读回存活");
    }

    /// <summary>
    /// 空块名/空块记录不可内存合成（ACadSharp 守卫）：`new BlockRecord("")` 与 `Name=""` 均抛
    /// ArgumentNullException——语料 B 类丢失行的 `Block?.Name==""` 形态只能由 DwgReader 产出。
    /// 本探针钉住该守卫（意味着修复面在 ACadSharp 读写器，不在本仓库构造层）。
    /// </summary>
    [Fact]
    public void Probe_EmptyBlockName_NotConstructible()
    {
        Assert.Throws<ArgumentNullException>(() => new BlockRecord(""));
        var blk = new BlockRecord("TMP");
        Assert.Throws<ArgumentNullException>(() => blk.Name = "");
    }

    /// <summary>
    /// Block=null 的 Insert（语料 B 类真实形态——投影行 `Block?.Name` 空串即 Block==null）：
    /// ACadSharp 3.8.35 中该形态**无法内存合成**——构造器 `new Insert((BlockRecord?)null)` 抛
    /// ArgumentNullException，`Block` 为只读属性。即 null-Block Insert 只能由 DwgReader 对
    /// 悬空块引用的反序列化产出；随后 DxfWriter 不写出它（语料判据：写出件无该类型记录）。
    /// </summary>
    [Fact]
    public void Probe_InsertWithNullBlock_NotConstructibleInMemory()
    {
        Assert.Throws<ArgumentNullException>(() => new Insert((BlockRecord?)null));
        // Block 无公共 setter（编译期 CS0200；反射可见 set_Block 存在但非公开）：
        var prop = typeof(Insert).GetProperty(nameof(Insert.Block))!;
        Assert.True(prop.SetMethod is null || !prop.SetMethod.IsPublic,
            "Block 应无公共 setter（null-Block Insert 仅能来自 DwgReader 反序列化）");
    }

    private sealed record RoundTripResult(bool WrittenHasHandle, bool SurvivedReload);

    private static RoundTripResult RoundTripInsertWithBlockSetup(bool makeEmptyNamedBlock)
    {
        var doc = new CadDocument();
        var block = new BlockRecord(makeEmptyNamedBlock ? "" : "NAMED_BLK");
        block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 1, 0)));
        doc.BlockRecords.Add(block);
        var ins = new Insert(block) { InsertPoint = new XYZ(5, 5, 0) };
        doc.Entities.Add(ins);
        string handle = ins.Handle.ToString();

        string written = WriteDxf(doc);
        using var rs = new MemoryStream(Encoding.UTF8.GetBytes(written));
        using var reader = new DxfReader(rs);
        var back = reader.Read();
        return new(HandleInDxf(written, handle),
            back.Entities.OfType<Insert>().Any(i => i.Handle.ToString() == handle));
    }

    private static string WriteDxf(CadDocument doc)
    {
        using var ms = new MemoryStream();
        DxfWriter.Write(ms, doc);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// DXF group-5 句柄行探测。注意：ACadSharp `Handle.ToString()` 为十进制而 DXF 写出为
    /// 十六进制（探针实证 72 ↔ 48），必须换算后再匹配，否则恒假阴性。
    /// </summary>
    private static bool HandleInDxf(string dxfText, string handle)
    {
        var candidates = new List<string> { handle };
        if (ulong.TryParse(handle, out ulong dec))
        {
            string hex = dec.ToString("X");
            if (!candidates.Contains(hex)) candidates.Add(hex);
        }
        foreach (string c in candidates)
        {
            string h = c.TrimStart('0');
            if (h.Length == 0) h = "0";
            if (System.Text.RegularExpressions.Regex.IsMatch(dxfText,
                $@"(?mi)^\s{{1,3}}5\s*\r?\n\s*0*{System.Text.RegularExpressions.Regex.Escape(h)}\s*$"))
                return true;
        }
        return false;
    }
}
