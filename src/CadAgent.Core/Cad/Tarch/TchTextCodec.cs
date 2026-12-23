// 天正文本编解码（TchTextCodec）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：天正 TCH_* 对象的文本层——成对 26 进制密文（含解码下标 0/2 哨兵丢弃与
// 「仅数字解码才算密文」判别）、GBK/GB18030 明文回退、属性名/GUID/正文形状判别、
// 稀疏属性表（BTreeMap→SortedDictionary Ordinal）与文本条目提取（BLOCK_END 枢轴）。
// 零 I/O、零 ACadSharp 依赖。注意：Rust str::len() 计 UTF-8 字节数，此处以 Utf8Len 对齐。

using System.Globalization;
using System.Text;

namespace CadAgent.Core.Cad.Tarch;

/// <summary>天正文本编解码与形状判别（对应 Rust is_ciphertext/decode_cipher/…/text_items）。</summary>
public static class TchTextCodec
{
    private static readonly Encoding Gb18030;

    // encoding_rs::GB18030.decode 是 BOM 嗅探 API：命中 BOM 时按 BOM 指定编码解码余部
    // 并剥离 BOM，故需与 had_errors 对齐的严格解码器（非法序列抛 DecoderFallbackException）。
    private static readonly Encoding Utf8Strict = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding Utf16LeStrict = new UnicodeEncoding(
        bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly Encoding Utf16BeStrict = new UnicodeEncoding(
        bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    static TchTextCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gb18030 = Encoding.GetEncoding(
            "GB18030",
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
    }

    /// <summary>Rust str::len()：UTF-8 字节数（非 UTF-16 码元数），逐处对齐字节长度语义。</summary>
    private static int Utf8Len(string value) => Encoding.UTF8.GetByteCount(value);

    /// <summary>
    /// 密文形状：长度 ≥2 且为偶、每个字符低字节 ≥0xC0（对应 Rust is_ciphertext）。
    /// </summary>
    public static bool IsCiphertext(string value)
    {
        int len = Utf8Len(value);
        if (len < 2 || len % 2 != 0)
        {
            return false;
        }
        foreach (char c in value)
        {
            if ((c & 0xff) < 0xc0)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 解码天正成对十进制密文（对应 Rust decode_cipher）：每对 (c0,c1) 低字节减 0xDF 得
    /// 26 进制 (a,b)，(a*26+b) 截断为 u8 后与 xor 异或；解码下标 0/2 的哨兵字符丢弃
    /// （对齐 TgDataEncrypt::TDReadDouble）；解码结果 <4 字符时仅保留 out[1]。
    /// </summary>
    public static string? DecodeCipher(string value, byte xor)
    {
        if (!IsCiphertext(value))
        {
            return null;
        }
        var decoded = new List<char>();
        for (int i = 0; i + 1 < value.Length; i += 2)
        {
            long a = (value[i] & 0xff) - 0xdf;
            long b = (value[i + 1] & 0xff) - 0xdf;
            if (a < 0 || a > 25 || b < 0 || b > 25)
            {
                return null;
            }
            decoded.Add((char)(byte)(((a * 26 + b) & 0xff) ^ xor));
        }
        if (decoded.Count < 4)
        {
            return decoded.Count >= 2 ? decoded[1].ToString() : null;
        }
        var result = new StringBuilder();
        result.Append(decoded[1]);
        for (int i = 3; i < decoded.Count; i++)
        {
            result.Append(decoded[i]);
        }
        return result.ToString();
    }

    /// <summary>解码密文并解析为 f64（对应 Rust decode_cipher_number）。</summary>
    public static double? DecodeCipherNumber(string value, byte xor)
    {
        string? text = DecodeCipher(value, xor);
        if (text is null)
        {
            return null;
        }
        return double.TryParse(
            text,
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out double result)
            ? result
            : null;
    }

    /// <summary>
    /// T20* 类型描述符（对应 Rust is_typed_field_descriptor）：T20 + 可选 V<digits>_ +
    /// 类型字符 b/d/s/u，且类型字符后至少还有一个字节。
    /// </summary>
    private static bool IsTypedFieldDescriptor(string value)
    {
        if (!value.StartsWith("T20", StringComparison.Ordinal) || Utf8Len(value) < 5)
        {
            return false;
        }
        int i = 3;
        if (i < value.Length && value[i] == 'V')
        {
            i++;
            while (i < value.Length && value[i] is >= '0' and <= '9')
            {
                i++;
            }
            if (i >= value.Length || value[i] != '_')
            {
                return false;
            }
            i++;
        }
        if (i >= value.Length)
        {
            return false;
        }
        bool typeOk = value[i] is 'b' or 'd' or 's' or 'u';
        return typeOk && i + 1 < value.Length;
    }

    /// <summary>
    /// 属性名形状（对应 Rust is_property_name）：T20* 类型描述符，或「≥3 字节、仅大写字母/
    /// 数字/下划线、含字母、有数字则必须有下划线」。
    /// </summary>
    public static bool IsPropertyName(string value)
    {
        if (IsTypedFieldDescriptor(value))
        {
            return true;
        }
        if (Utf8Len(value) < 3)
        {
            return false;
        }
        bool hasLetter = false;
        bool hasDigit = false;
        bool hasUnderscore = false;
        foreach (char c in value)
        {
            if (c is >= 'a' and <= 'z')
            {
                return false;
            }
            if (c is >= 'A' and <= 'Z')
            {
                hasLetter = true;
            }
            else if (c is >= '0' and <= '9')
            {
                hasDigit = true;
            }
            else if (c == '_')
            {
                hasUnderscore = true;
            }
            else
            {
                return false;
            }
        }
        return hasLetter && (!hasDigit || hasUnderscore);
    }

    /// <summary>GUID 形状（对应 Rust is_guid）：38 字节、{…} 包裹。</summary>
    public static bool IsGuid(string value)
    {
        return Utf8Len(value) == 38 && value.StartsWith('{') && value.EndsWith('}');
    }

    /// <summary>
    /// 正文字符集核（对应 Rust text_charset_core）：允许 ASCII 可见/制表换行、CJK 汉字、
    /// CJK 符号、全半角区与少量标点（–—''""…°×±）；越界返回 null，否则返回字母数字计数。
    /// </summary>
    private static int? TextCharsetCore(string value)
    {
        int core = 0;
        foreach (char c in value)
        {
            int o = c;
            bool allowed = (o is >= 0x20 and <= 0x7e)
                || c is '\t' or '\n' or '\r' or '\x0b' or '\x0c'
                || (o is >= 0x4e00 and <= 0x9fff)
                || (o is >= 0x3000 and <= 0x303f)
                || (o is >= 0xff00 and <= 0xffef)
                || o is 0x2011 or 0x2013 or 0x2014 or 0x2018 or 0x2019
                    or 0x201c or 0x201d or 0x2026 or 0xb0 or 0xd7 or 0xb1;
            if (!allowed)
            {
                return null;
            }
            // Rust c.is_alphanumeric() = Alphabetic ∪ Nd/Nl/No；Nl/No 以 Unicode 类别补齐
            // （如 U+3007 〇）。
            if (char.IsLetterOrDigit(c)
                || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber)
            {
                core++;
            }
        }
        return core;
    }

    /// <summary>
    /// 正文形状（对应 Rust is_text_content）：2..=400 字节、非密文/GUID/数据映射/属性名，
    /// 且字母数字核心 ≥2。
    /// </summary>
    public static bool IsTextContent(string value)
    {
        int len = Utf8Len(value);
        if (len < 2 || len > 400 || IsCiphertext(value) || IsGuid(value))
        {
            return false;
        }
        if (value.StartsWith("TDBXDATAMAP", StringComparison.Ordinal)
            || value.StartsWith("T20", StringComparison.Ordinal)
            || IsPropertyName(value))
        {
            return false;
        }
        return TextCharsetCore(value) is int core && core >= 2;
    }

    /// <summary>
    /// 载荷尾正文（对应 Rust is_payload_tail_text）：属性表之后，短大写/单字符标注合法，
    /// 仅要求字母数字核心 ≥1。
    /// </summary>
    private static bool IsPayloadTailText(string value)
    {
        if (value.Length == 0 || Utf8Len(value) > 400 || IsCiphertext(value) || IsGuid(value))
        {
            return false;
        }
        if (value.StartsWith("TDBXDATAMAP", StringComparison.Ordinal)
            || value.StartsWith("T20", StringComparison.Ordinal))
        {
            return false;
        }
        return TextCharsetCore(value) is int core && core >= 1;
    }

    /// <summary>
    /// 稀疏属性表（对应 Rust parse_properties / BTreeMap）：键为属性名条目；数值描述符值在
    /// 字符串流之外，这些键保留 null 而不与下一条记录名错配。枚举序为 Ordinal（BTreeMap 字节序）。
    /// </summary>
    public static SortedDictionary<string, string?> ParseProperties(IReadOnlyList<TchStringEntry> entries)
    {
        var outMap = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        int idx = 0;
        while (idx < entries.Count)
        {
            string entry = entries[idx].Text.Trim();
            idx++;
            if (entry.Length == 0
                || entry.StartsWith("TDBXDATAMAP", StringComparison.Ordinal)
                || IsGuid(entry))
            {
                continue;
            }
            if (!IsPropertyName(entry))
            {
                continue;
            }
            string? value = null;
            if (idx < entries.Count)
            {
                string next = entries[idx].Text.Trim();
                if (next.Length > 0
                    && !next.StartsWith("TDBXDATAMAP", StringComparison.Ordinal)
                    && !IsGuid(next)
                    && !IsPropertyName(next)
                    && !IsCiphertext(next))
                {
                    value = next;
                    idx++;
                }
            }
            outMap[entry] = value;
        }
        return outMap;
    }

    /// <summary>
    /// 提取正文条目（对应 Rust text_items）：TDBXDATAMAP_BLOCK_END 为属性段/载荷尾枢轴
    /// （取最后一次出现），其后走宽松的载荷尾判别；无枢轴的旧负载回退严格词法过滤。
    /// </summary>
    public static List<string> TextItems(IReadOnlyList<TchStringEntry> entries)
    {
        int pivot = -1;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].Text.Trim().StartsWith("TDBXDATAMAP_BLOCK_END", StringComparison.Ordinal))
            {
                pivot = i + 1;
                break;
            }
        }
        var result = new List<string>();
        if (pivot >= 0)
        {
            for (int i = pivot; i < entries.Count; i++)
            {
                string s = entries[i].Text.Trim();
                if (IsPayloadTailText(s))
                {
                    result.Add(s);
                }
            }
        }
        else
        {
            for (int i = 0; i < entries.Count; i++)
            {
                string s = entries[i].Text.Trim();
                if (IsTextContent(s))
                {
                    result.Add(s);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// 去首尾 0 字节（对应 Rust trim_zero_bytes）：内联串长度计结尾 null，短值还带补位。
    /// </summary>
    internal static byte[] TrimZeroBytes(byte[] bytes)
    {
        int start = 0;
        int end = bytes.Length;
        while (start < end && bytes[start] == 0)
        {
            start++;
        }
        while (end > start && bytes[end - 1] == 0)
        {
            end--;
        }
        var core = new byte[end - start];
        Array.Copy(bytes, start, core, 0, core.Length);
        return core;
    }

    /// <summary>
    /// 解码单字节代内联字节串（对应 Rust decode_byte_string）：ASCII 可见段直读；
    /// 密文形状段仅当解出数字文本时按密文保留（GBK 明文可具同形——喷淋 c5e7c1dc——
    /// 形状本身不是证据）；否则回退 encoding_rs::GB18030.decode——该 API 先嗅探 BOM
    /// （EF BB BF→UTF-8、FF FE→UTF-16LE、FE FF→UTF-16BE，解余部并剥离 BOM），
    /// 无 BOM 才走 GB18030；解码失败（had_errors）返回 null。
    /// </summary>
    public static string? DecodeByteString(byte[] bytes)
    {
        byte[] core = TrimZeroBytes(bytes);
        if (core.Length < 2)
        {
            return null;
        }
        bool ascii = true;
        foreach (byte b in core)
        {
            if (b is < 32 or > 126)
            {
                ascii = false;
                break;
            }
        }
        if (ascii)
        {
            return new string(core.Select(b => (char)b).ToArray());
        }
        if (core.Length % 2 == 0 && core.All(b => b >= 0xc0))
        {
            string asText = new(core.Select(b => (char)b).ToArray());
            if (IsCiphertext(asText))
            {
                bool numericish = false;
                foreach (byte xor in new byte[] { 0x0a, 0x09 })
                {
                    string? t = DecodeCipher(asText, xor);
                    if (t is not null
                        && t.Length > 0
                        && t.All(c => c is >= '0' and <= '9' or '.' or '-' or '+' or 'e' or 'E')
                        && t.Any(c => c is >= '0' and <= '9'))
                    {
                        numericish = true;
                        break;
                    }
                }
                if (numericish)
                {
                    return asText;
                }
            }
        }
        if (core.Any(b => b >= 0x80))
        {
            try
            {
                // BOM 嗅探对齐 encoding_rs::GB18030.decode（BOM 嗅探 API）：EF BB BF→UTF-8、
                // FF FE→UTF-16LE、FE FF→UTF-16BE，剥离 BOM 解余部；无 BOM 才走 GB18030。
                // 余部起点跳过前导 0 补位（与 core 对齐）；UTF-8 余部即修剪后 core 段
                // （对齐 Rust trim→decode）；UTF-16 余部取原始尾段并按码元剥除结尾补 0——
                // 尾 0x00 常是 ASCII 高字节数据（钉死 FF FE 41 00 42 00 → "AB"），字节粒度
                // trim 会误伤成奇数长度余部。非法序列（had_errors）→ null。
                int start = 0;
                while (start < bytes.Length && bytes[start] == 0)
                {
                    start++;
                }
                if (core.Length >= 3 && core[0] == 0xEF && core[1] == 0xBB && core[2] == 0xBF)
                {
                    return Utf8Strict.GetString(bytes, start + 3, core.Length - 3);
                }
                if (core.Length >= 2 && core[0] == 0xFF && core[1] == 0xFE)
                {
                    return Utf16LeStrict.GetString(bytes, start + 2, BomRemainderLen(bytes, start + 2, 2));
                }
                if (core.Length >= 2 && core[0] == 0xFE && core[1] == 0xFF)
                {
                    return Utf16BeStrict.GetString(bytes, start + 2, BomRemainderLen(bytes, start + 2, 2));
                }
                return Gb18030.GetString(core);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>BOM 余部长度：from 至字节串末尾，按码元粒度剥除结尾补 0（UTF-16 的尾 0x00 可为数据）。</summary>
    private static int BomRemainderLen(byte[] bytes, int from, int codeUnitSize)
    {
        int end = bytes.Length;
        while (end - from >= codeUnitSize)
        {
            bool allZero = true;
            for (int i = end - codeUnitSize; i < end; i++)
            {
                if (bytes[i] != 0)
                {
                    allZero = false;
                    break;
                }
            }
            if (!allZero)
            {
                break;
            }
            end -= codeUnitSize;
        }
        return end - from;
    }
}
