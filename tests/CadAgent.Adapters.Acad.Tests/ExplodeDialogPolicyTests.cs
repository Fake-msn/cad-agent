using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

public class ExplodeDialogPolicyTests
{
    [Fact]
    public void Decide_DrawOrderWarning_IsWhitelistedClickYes()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD 警告",
            new[] { "该操作可能会花费较长时间。", "是否对该操作忽略绘图次序？" });
        Assert.True(d.IsWhitelisted);
        Assert.True(d.ShouldClickYes);
    }

    [Fact]
    public void Decide_SaveChangesPrompt_IsWhitelistedClickYes()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", new[] { "是否将改动保存到 work.dwg？" });
        Assert.True(d.IsWhitelisted);
        Assert.True(d.ShouldClickYes);
    }

    [Fact]
    public void Decide_UnknownDialog_IsNotWhitelisted_NeverClicks()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", new[] { "是否删除图层？" });
        Assert.False(d.IsWhitelisted);
        Assert.False(d.ShouldClickYes);
        Assert.Contains("是否删除图层", d.Reason);
    }

    [Fact]
    public void Decide_EmptyTexts_IsNotWhitelisted()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", Array.Empty<string>());
        Assert.False(d.IsWhitelisted);
        Assert.False(d.ShouldClickYes);
    }

    // ---- C（2027-01-02）：未签名可执行文件安全弹框 —— 仅「路径在已配置天正 sys 目录内」才点「加载一次」 ----

    private static readonly string[] UnsignedDialogTexts =
    {
        "无法验证该可执行文件的发布者，且该文件可能位于不受信任的路径。",
        "文件名: tch_kernal.arx\n发布者: 未知发布者\n位置: c:\\tangent\\tarcht20v10\\sys21x64\n颁发者: \n日期: 09/07/2023  21:34",
    };

    private static readonly string[] AllowedDirs = { @"C:\Tangent\TArchT20V10\sys21x64" };

    [Fact]
    public void Decide_UnsignedExe_PathInAllowedTangentSysDir_WhitelistedLoadOnce()
    {
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", UnsignedDialogTexts, AllowedDirs);

        Assert.True(d.IsWhitelisted);
        Assert.False(d.ShouldClickYes);                 // 不是「是」类按钮
        Assert.Equal("加载一次", d.ClickButtonText);     // 最小授权：不持久化「始终加载」
        Assert.Contains("sys21x64", d.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decide_UnsignedExe_PathOutsideAllowedDirs_NotWhitelisted()
    {
        var texts = new[]
        {
            "未签名的可执行文件",
            "文件名: evil.arx\n位置: C:\\Users\\Example\\Temp\\evil\\sys21x64\n",
        };
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", texts, AllowedDirs);

        Assert.False(d.IsWhitelisted);
        Assert.Null(d.ClickButtonText);
        Assert.False(d.ShouldClickYes);
    }

    [Fact]
    public void Decide_UnsignedExe_NoAllowedDirs_NotWhitelisted()
    {
        var d1 = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", UnsignedDialogTexts, null);
        var d2 = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", UnsignedDialogTexts, Array.Empty<string>());

        Assert.False(d1.IsWhitelisted);
        Assert.False(d2.IsWhitelisted);
        Assert.Null(d1.ClickButtonText);
    }

    [Fact]
    public void Decide_UnsignedExe_PathUnparseable_NotWhitelisted()
    {
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件",
            new[] { "未签名的可执行文件（没有路径行也没有 .arx 令牌）" }, AllowedDirs);

        Assert.False(d.IsWhitelisted);
        Assert.Contains("不可判定", d.Reason);
    }

    [Fact]
    public void Decide_UnsignedExe_DirPrefixTrap_NotWhitelisted()
    {
        // 目录前缀陷阱：C:\...\sys21x64evil 不是 C:\...\sys21x64 的子路径。
        var texts = new[]
        {
            "未签名的可执行文件",
            "文件名: x.arx\n位置: C:\\Tangent\\TArchT20V10\\sys21x64evil\\x.arx\n",
        };
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", texts, AllowedDirs);

        Assert.False(d.IsWhitelisted);
    }

    [Fact]
    public void Decide_UnsignedExe_PathWithDotDotEscape_NotWhitelisted()
    {
        // 复审 M2：.. 段按真实路径归一化后落在允许目录外 → 不白名单。
        var texts = new[]
        {
            "未签名的可执行文件",
            "文件名: x.arx\n位置: C:\\Tangent\\TArchT20V10\\sys21x64\\..\\evil\\x.arx\n",
        };
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", texts, AllowedDirs);

        Assert.False(d.IsWhitelisted);
        Assert.Null(d.ClickButtonText);
        Assert.False(d.ShouldClickYes);
    }

    [Fact]
    public void Decide_UnsignedExe_PathWithForwardSlashes_Whitelisted()
    {
        // 复审 M2：/ 分隔符经 Path.GetFullPath 归一后可命中允许目录。
        var texts = new[]
        {
            "未签名的可执行文件",
            "文件名: x.arx\n位置: C:/Tangent/TArchT20V10/sys21x64/x.arx\n",
        };
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", texts, AllowedDirs);

        Assert.True(d.IsWhitelisted);
        Assert.Equal("加载一次", d.ClickButtonText);
    }

    [Fact]
    public void Decide_UnsignedExe_ArxTokenFallback_Whitelisted()
    {
        // 复审 M5：无「位置:」行时走 .arx 全路径令牌兜底分支。
        var texts = new[]
        {
            "未签名的可执行文件",
            "将被加载的文件 c:\\tangent\\tarcht20v10\\sys21x64\\tch_kernal.arx 无法验证发布者",
        };
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", texts, AllowedDirs);

        Assert.True(d.IsWhitelisted);
        Assert.Equal("加载一次", d.ClickButtonText);
    }

    [Fact]
    public void Decide_UnsignedExe_RealAutoCad2017UiaText_PathWhitelisted()
    {
        // 2027-01-02 真机 uia-probe.txt 实际文本（DirectUIHWND，UIA ControlType.Text 的 Name）——
        // 钉住真实弹框正文形态（「名称:/位置:」行）可被策略判定为白名单并仅点「加载一次」。
        var texts = new[]
        {
            "无法验证该可执行文件的发布者，且该文件不在受信任文件夹内。您希望执行什么操作？",
            "名称:             tch_kernal.arx\n发布者:           未知发布者\n位置:             c:\\tangent\\tarcht20v10\\sys21x64\n颁发者:           无\n日期:             09/07/2023  21:34\n\n确保该可执行文件来自受信任源且位于受信任文件夹内。",
        };
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", texts, AllowedDirs);

        Assert.True(d.IsWhitelisted);
        Assert.Equal("加载一次", d.ClickButtonText);
        Assert.False(d.ShouldClickYes);
    }

    [Fact]
    public void Decide_UnsignedExe_QuotedPath_Whitelisted()
    {
        // 复审 M-5：真实文案路径可能带引号——提取时剥离引号后再归一化判定。
        var texts = new[]
        {
            "未签名的可执行文件",
            "文件名: x.arx\n位置: \"C:\\Tangent\\TArchT20V10\\sys21x64\\x.arx\"\n",
        };
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", texts, AllowedDirs);

        Assert.True(d.IsWhitelisted);
        Assert.Equal("加载一次", d.ClickButtonText);
    }

    // ---- 复审 I-4：策略 + UIA 正文补读兜底（ScanAndAnswer 实际使用的入口，可单测） ----

    [Fact]
    public void DecideWithTextFallback_AlreadyWhitelisted_DoesNotCallReader()
    {
        int calls = 0;
        var d = ExplodeDialogResponder.DecideWithTextFallback(
            "AutoCAD 警告", new[] { "是否对该操作忽略绘图次序？" }, AllowedDirs,
            () => { calls++; return Array.Empty<string>(); });

        Assert.True(d.IsWhitelisted);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void DecideWithTextFallback_StaticNotWhitelisted_UsesUiaTexts()
    {
        var d = ExplodeDialogResponder.DecideWithTextFallback(
            "安全性 - 未签名的可执行文件", Array.Empty<string>(), AllowedDirs,
            () => new[] { "名称: tch_kernal.arx\n位置: c:\\tangent\\tarcht20v10\\sys21x64" });

        Assert.True(d.IsWhitelisted);
        Assert.Equal("加载一次", d.ClickButtonText);
    }

    [Fact]
    public void DecideWithTextFallback_ReaderEmptyOrThrows_KeepsNotWhitelisted()
    {
        var d1 = ExplodeDialogResponder.DecideWithTextFallback(
            "安全性 - 未签名的可执行文件", Array.Empty<string>(), AllowedDirs, () => Array.Empty<string>());
        var d2 = ExplodeDialogResponder.DecideWithTextFallback(
            "安全性 - 未签名的可执行文件", Array.Empty<string>(), AllowedDirs,
            () => throw new InvalidOperationException("uia-fail"));
        var d3 = ExplodeDialogResponder.DecideWithTextFallback(
            "安全性 - 未签名的可执行文件", Array.Empty<string>(), AllowedDirs, readMore: null);

        Assert.False(d1.IsWhitelisted);
        Assert.False(d2.IsWhitelisted);
        Assert.False(d3.IsWhitelisted);
        Assert.Null(d1.ClickButtonText);
    }

    [Fact]
    public void Decide_UnsignedExe_NullTitle_MatchesByBodyWithoutThrowing()
    {
        // 修复轮复审残留 Minor：title 为空也不得 NRE（标记可只出现在正文）。
        var texts = new[]
        {
            "未签名的可执行文件",
            "文件名: x.arx\n位置: C:\\Tangent\\TArchT20V10\\sys21x64\\x.arx\n",
        };
        var d = ExplodeDialogPolicy.Decide(null!, texts, AllowedDirs);

        Assert.True(d.IsWhitelisted);
        Assert.Equal("加载一次", d.ClickButtonText);
    }

    [Fact]
    public void Decide_DrawingRecoveryDialog_ClickCloseOnly()
    {
        // 2027-01-02 真机：AutoCAD「图形修复」弹框（仅 Button:关闭(&C)）——只读恢复列表，自动关闭。
        var d = ExplodeDialogPolicy.Decide("图形修复", new[] { "上次异常退出时未保存的图纸" }, AllowedDirs);

        Assert.True(d.IsWhitelisted);
        Assert.False(d.ShouldClickYes);
        Assert.Equal("关闭", d.ClickButtonText);
        var selector = ExplodeDialogPolicy.ButtonSelector(d);
        Assert.NotNull(selector);
        Assert.True(selector!("关闭(&C)"));
        Assert.False(selector!("是(&Y)"));
        Assert.False(selector!("加载一次"));
    }

    [Fact]
    public void Decide_RecoveryMarkerInBodyOnly_NotWhitelisted()
    {
        // 仅标题含「图形修复」才关闭；正文提及不触发（防无关弹框误点）。
        var d = ExplodeDialogPolicy.Decide("AutoCAD", new[] { "提示：图形修复可能会覆盖设置" }, AllowedDirs);

        Assert.False(d.IsWhitelisted);
        Assert.Null(d.ClickButtonText);
    }

    // ---- 复审 M5：决策→按钮文本选择纯函数（钉住「加载一次 vs 始终加载」安全边界） ----

    [Fact]
    public void ButtonSelector_UnsignedWhitelisted_PicksLoadOnce_NeverAlwaysLoad()
    {
        var d = ExplodeDialogPolicy.Decide("安全性 - 未签名的可执行文件", UnsignedDialogTexts, AllowedDirs);
        var selector = ExplodeDialogPolicy.ButtonSelector(d);

        Assert.NotNull(selector);
        Assert.True(selector!("加载一次(L)"));
        Assert.False(selector!("始终加载"));
        Assert.False(selector!("不加载"));
        Assert.False(selector!("是"));
    }

    [Fact]
    public void ButtonSelector_YesDecision_PicksYesPrefixOnly()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", new[] { "是否将改动保存到 work.dwg？" });
        var selector = ExplodeDialogPolicy.ButtonSelector(d);

        Assert.NotNull(selector);
        Assert.True(selector!("是(Y)"));
        Assert.False(selector!("否(N)"));
        Assert.False(selector!("加载一次"));
    }

    [Fact]
    public void ButtonSelector_NotWhitelisted_IsNull()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", new[] { "是否删除图层？" });

        Assert.Null(ExplodeDialogPolicy.ButtonSelector(d));
    }

    // ---- 复审 M5：安全目录来源缝（默认实现按 CADAGENT_TANGENT_ROOTS 追加根、仅枚举 <root>\<产品>\sys*） ----

    [Fact]
    public void DefaultSecurityDialogAllowedDirs_ExtraRootEnv_EnumeratesSysDirsOnly_AndIsRestorable()
    {
        string? orig = Environment.GetEnvironmentVariable("CADAGENT_TANGENT_ROOTS");
        string tempRoot = Path.Combine(Path.GetTempPath(), "cadagent-tangent-roots-" + Guid.NewGuid().ToString("N"));
        string sysDir = Path.Combine(tempRoot, "MyProduct", "sys21x64");
        string otherDir = Path.Combine(tempRoot, "MyProduct", "other");
        try
        {
            Directory.CreateDirectory(sysDir);
            Directory.CreateDirectory(otherDir);
            Environment.SetEnvironmentVariable("CADAGENT_TANGENT_ROOTS", tempRoot);

            IReadOnlyList<string> dirs = ExplodeDialogResponder.DefaultSecurityDialogAllowedDirs();

            Assert.Contains(dirs, d => string.Equals(
                Path.GetFullPath(d), Path.GetFullPath(sysDir), StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(dirs, d => string.Equals(
                Path.GetFullPath(d), Path.GetFullPath(otherDir), StringComparison.OrdinalIgnoreCase));
            Assert.All(dirs, d => Assert.Contains("sys", Path.GetFileName(
                Path.GetFullPath(d).TrimEnd('\\', '/')), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CADAGENT_TANGENT_ROOTS", orig);
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* 临时目录清理失败不影响用例结论 */ }
        }
    }
}
