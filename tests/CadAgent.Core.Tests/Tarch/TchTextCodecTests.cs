// TchTextCodec 移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：钉死密文形状守卫/成对解码哨兵丢弃/数值化判别、属性名形状、GBK 明文回退、
// 载荷尾文本（BLOCK_END 枢轴）与稀疏属性表（BTreeMap→SortedDictionary 序）语义。

using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchTextCodecTests
{
    private static TchStringEntry Entry(string text) => new(0, 0, text);

    [Fact]
    public void CipherShapeGuard_Rejects_Dn25()
    {
        // Rust test_cipher_shape_and_decode_guard：ASCII 大小写混合形状不满足「全 ≥0xC0」。
        Assert.False(TchTextCodec.IsCiphertext("DN25"));
        Assert.Null(TchTextCodec.DecodeCipher("DN25", 0x0a));
    }

    [Fact]
    public void PropertyNameShapes()
    {
        // Rust test_property_name_shapes：上划线属性名与 T20* 类型描述符为真；
        // 纯大写无下划线（DN25）与 CJK（消防）为假。
        Assert.True(TchTextCodec.IsPropertyName("PIPE_SYSTEM_NAME"));
        Assert.True(TchTextCodec.IsPropertyName("T20V9_dRealDist2DimLine"));
        Assert.False(TchTextCodec.IsPropertyName("DN25"));
        Assert.False(TchTextCodec.IsPropertyName("消防"));
    }

    [Fact]
    public void PayloadTailText_Keeps_ShortUppercase_Drops_Properties()
    {
        // Rust test_payload_tail_text_keeps_short_uppercase_and_drops_properties：
        // TDBXDATAMAP_BLOCK_END_ 为枢轴；其后短大写/单字符标注保留，属性段被丢弃。
        var entries = new[]
        {
            Entry("PIPE_SYSTEM_NAME"),
            Entry("消防"),
            Entry("TDBXDATAMAP_BLOCK_END_"),
            Entry("{209943AA-4212-4AFA-BB0C-AB88470D5E81}"),
            Entry("EXIT"),
            Entry("X"),
        };
        Assert.Equal(new[] { "EXIT", "X" }, TchTextCodec.TextItems(entries));
        Assert.DoesNotContain("消防", TchTextCodec.TextItems(entries));
    }

    [Fact]
    public void GbkCipherShaped_DecodesAsText()
    {
        // Rust test_ac1018_cipher_shaped_gbk_decodes_as_text_not_number：
        // 喷淋 (c5 e7 c1 dc) 满足密文形状（偶长、全 ≥0xC0），但成对密码只编码十进制文本；
        // 数值化判别失败 → 必须回退 GB18030 明文而非密文乱码。
        Assert.Equal("喷淋", TchTextCodec.DecodeByteString(new byte[] { 0xc5, 0xe7, 0xc1, 0xdc }));
    }

    [Fact]
    public void ParseProperties_Pairs_Name_With_Gbk_Value()
    {
        // PIPE_SYSTEM_NAME + 污水(GBK) + 数据映射标记——AC1018 内联代的精确邻接
        // （Rust test_ac1018_inline_byte_strings_decode_properties 的属性表断言）。
        var entries = new[]
        {
            Entry("PIPE_SYSTEM_NAME"),
            Entry("污水"),
            Entry("TDBXDATAMAP_BLOCK_BEGIN_"),
        };
        var props = TchTextCodec.ParseProperties(entries);
        Assert.Single(props);
        Assert.Equal("污水", props["PIPE_SYSTEM_NAME"]);
    }

    [Fact]
    public void ParseProperties_Uses_Ordinal_Key_Order()
    {
        // BTreeMap 字节序 → SortedDictionary(StringComparer.Ordinal)：键序与插入序无关。
        var entries = new[]
        {
            Entry("Z_LAST"),
            Entry("zvalue"),
            Entry("A_FIRST"),
            Entry("avalue"),
        };
        var props = TchTextCodec.ParseProperties(entries);
        Assert.Equal(new[] { "A_FIRST", "Z_LAST" }, props.Keys.ToArray());
        Assert.Equal("avalue", props["A_FIRST"]);
        Assert.Equal("zvalue", props["Z_LAST"]);
    }

    [Fact]
    public void DecodeCipher_Drops_Sentinels_At_Indices_0_And_2()
    {
        // 成对 26 进制 + XOR=0x0A 编码解码串 "0102.5"（下标 0/2 为哨兵）→ "12.5"。
        // 对：(2,6)→'0' (2,7)→'1' (2,6)→'0' (2,4)→'2' (1,10)→'.' (2,11)→'5'，
        // 每字符 c0=df+a, c1=df+b。
        string cipher = new(new[]
        {
            'á', 'å', 'á', 'æ', 'á', 'å', 'á', 'ã', 'à', 'é', 'á', 'ê',
        });
        Assert.True(TchTextCodec.IsCiphertext(cipher));
        Assert.Equal("12.5", TchTextCodec.DecodeCipher(cipher, 0x0a));
        Assert.Equal(12.5, TchTextCodec.DecodeCipherNumber(cipher, 0x0a));
    }

    [Fact]
    public void DecodeCipher_Short_Text_Keeps_Only_First_Payload_Char()
    {
        // 2 对 → 解码 2 字符 < 4：返回 out[1]（下标 0 为哨兵被丢弃）。
        string cipher = new(new[] { 'á', 'å', 'á', 'ê' });
        Assert.Equal("5", TchTextCodec.DecodeCipher(cipher, 0x0a));
    }

    [Fact]
    public void DecodeByteString_Cipher_Numeric_Keeps_Latin1_Cipher_Text()
    {
        // 密文形状 + 数值化判别命中（xor 0x0A 解出 "12.5"）→ 保留拉丁-1 密文文本；
        // 与喷淋负例（GBK 明文）共同钉死「仅数字解码才算密文」判别器。
        byte[] bytes =
        {
            0xe1, 0xe5, 0xe1, 0xe6, 0xe1, 0xe5, 0xe1, 0xe3, 0xe0, 0xe9, 0xe1, 0xea,
        };
        Assert.Equal(
            "áåáæáåáãàéáê",
            TchTextCodec.DecodeByteString(bytes));
    }

    [Fact]
    public void DecodeByteString_Ascii_Trimmed_And_Short_Rejected()
    {
        Assert.Equal("AB", TchTextCodec.DecodeByteString(new byte[] { 0x00, 0x41, 0x42, 0x00 }));
        Assert.Null(TchTextCodec.DecodeByteString(new byte[] { 0x41 }));
    }

    [Fact]
    public void DecodeByteString_Utf8Bom_SniffedAndStripped()
    {
        // 上游 encoding_rs::GB18030.decode 是 BOM 嗅探 API：EF BB BF → 按 UTF-8 解码余部
        // 并剥离 BOM（"AB"），而非把 EF BB/BF 41 按 GBK 解成乱码。
        Assert.Equal("AB", TchTextCodec.DecodeByteString(new byte[] { 0xEF, 0xBB, 0xBF, 0x41, 0x42 }));
    }

    [Fact]
    public void DecodeByteString_Utf16LeBom_ByteTrim_EatsHighZero_OddRemainderIsNull()
    {
        // R10 钉死「trim 陷阱」：上游 decode_byte_string 先做字节粒度 trim_zero_bytes，
        // FF FE 41 00 42 00 尾 0x00（'B' 的高字节数据）被当作补零吃掉 → 余部
        // FF FE 41 00 42 → UTF-16LE 余部 41 00 42 奇数长度 → had_errors → None（null）。
        Assert.Null(TchTextCodec.DecodeByteString(new byte[] { 0xFF, 0xFE, 0x41, 0x00, 0x42, 0x00 }));
    }

    [Fact]
    public void DecodeByteString_Utf16LeBom_SurvivesByteTrim_DecodesU0143()
    {
        // 结尾 0x01 非零 → 字节 trim 不误伤；余部 41 00 42 00 43 01 → "AB" + U+0143。
        // 注意：U+0143 字形是 Ń（N with acute）；R10 文字写作 "Ň" 实为 U+0147（caron）之笔误，
        // 以码位 U+0143（字节 43 01）为准，用 (char)0x0143 钉死避免字形/编码歧义。
        Assert.Equal("AB" + (char)0x0143, TchTextCodec.DecodeByteString(new byte[] { 0xFF, 0xFE, 0x41, 0x00, 0x42, 0x00, 0x43, 0x01 }));
    }

    [Fact]
    public void IsGuid_Requires_38_Byte_Brace_Shape()
    {
        Assert.True(TchTextCodec.IsGuid("{209943AA-4212-4AFA-BB0C-AB88470D5E81}"));
        Assert.False(TchTextCodec.IsGuid("DN25"));
    }

    [Fact]
    public void IsTextContent_Accepts_Cjk_Drops_Property_Shapes()
    {
        Assert.True(TchTextCodec.IsTextContent("消防"));
        // 属性名形状（纯大写/上划线）在键值段不是正文——这正是 BLOCK_END 枢轴存在的原因。
        Assert.False(TchTextCodec.IsTextContent("EXIT"));
        Assert.False(TchTextCodec.IsTextContent("PIPE_SYSTEM_NAME"));
        // core < 2（单字母）。
        Assert.False(TchTextCodec.IsTextContent("X"));
    }
}
