using System.Text.RegularExpressions;

namespace CadAgent.Core.Chat;

/// <summary>token 粗估（H-3，文章口径）：CJK 每字 1 token，其余字符每 4 字符 1 token（向上取整）。</summary>
public static class ChatTokens
{
    private static readonly Regex Cjk = new(
        @"[\u3000-\u303F\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF\uFF00-\uFFEF]",
        RegexOptions.Compiled);

    public static int Estimate(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int cjk = Cjk.Matches(text).Count;
        int rest = text.Length - cjk;
        return cjk + (rest + 3) / 4;
    }
}
