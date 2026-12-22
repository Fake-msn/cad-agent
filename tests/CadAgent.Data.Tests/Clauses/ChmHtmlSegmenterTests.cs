using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ChmHtmlSegmenterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cst-seg-" + Guid.NewGuid().ToString("N"));
    public ChmHtmlSegmenterTests()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(_root);
    }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void HtmlToText_StripsTagsDecodesEntitiesCollapsesWhitespace()
    {
        string t = ChmHtmlSegmenter.HtmlToText("<p>3.6.1&nbsp;&nbsp;甲乙<br>丙丁&quot;戊&quot;</p><script>x</script><div>&lt;a&gt;</div>");
        Assert.Contains("3.6.1 甲乙", t);
        Assert.Contains("丙丁\"戊\"", t);
        Assert.Contains("<a>", t);
        Assert.DoesNotContain("script", t);
        Assert.DoesNotContain("&nbsp;", t);
    }

    [Fact]
    public void Segment_FamilyA_StandaloneAnchor()
    {
        string html = "<p>3.6</p><p>3.6.1</p><p>箔式变电站的选用应符合现行国家标准</p><p>3.6.2</p><p>高压进线宜采用电缆。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", "GB/T 1234-2020", "dir/a.htm");
        Assert.Equal(2, r.Entries.Count);
        var c = r.Entries[0];
        Assert.Equal("s1#3.6.1", c.Id);
        Assert.Equal("3.6.1", c.Clause);
        Assert.Equal("箔式变电站的选用应符合现行国家标准", c.Text);
        Assert.Equal(ClauseLayer.Verified, c.Layer);
        Assert.Equal("pending-original", c.StandardVerification);
        Assert.Null(c.Title);
    }

    [Fact]
    public void Segment_FamilyB_FullWidthDotInlineTitle_AndChapterBoundary()
    {
        string html = "<p>4  频率以上的交流电流效应</p><p>4．1  概 述</p><p>本章论述频率效应。</p><p>9．2．1  概述</p><p>脉冲效应正文。</p><p>5  特殊波形</p><p>章外文本不进上一条。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("4.1", r.Entries[0].Clause);      // 全角点归一
        Assert.Equal("概 述", r.Entries[0].Title);
        Assert.Contains("本章论述频率效应。", r.Entries[0].Text);
        Assert.Equal("9.2.1", r.Entries[1].Clause);
        Assert.Equal("概述", r.Entries[1].Title);
        Assert.DoesNotContain("章外文本", r.Entries[1].Text); // 章标题边界截断
    }

    [Fact]
    public void Segment_TableInFile_SetsTablePresentFlag()
    {
        string html = "<p>5.0.1</p><table><tr><td>1</td></tr></table><p>5.0.2</p><p>纯文本。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s3", null, "x/c.htm");
        Assert.All(r.Entries, e => Assert.True(e.Flags.HasFlag(ClauseFlags.TablePresent)));
    }

    [Fact]
    public void ExtractStandardNo_NormalizesFullWidthAndSpacing()
    {
        Assert.Equal("GB/T 13870.2-2016", ChmHtmlSegmenter.ExtractStandardNo("中华人民共和国国家标准 GB/T  13870．2－2016 (IEC…)"));
        Assert.Equal("DL/T 5222-2021", ChmHtmlSegmenter.ExtractStandardNo("DL/T 5222-2021 导体和电器选择设计规程"));
        Assert.Null(ChmHtmlSegmenter.ExtractStandardNo("没有标准号的普通封面"));
    }

    [Fact]
    public void SegmentStandard_SkipsImageOnly_AndTiaowen()
    {
        string std1 = Path.Combine(_root, "unp", "规范", "纯图标");
        Directory.CreateDirectory(std1);
        File.WriteAllText(Path.Combine(std1, "01.htm"), "<p>封面</p>", System.Text.Encoding.GetEncoding("gb18030"));
        string std2 = Path.Combine(_root, "unp", "规范", "正常标");
        Directory.CreateDirectory(Path.Combine(std2, "条文说明"));
        File.WriteAllText(Path.Combine(std2, "条文说明", "x.htm"), "<p>说明</p>", System.Text.Encoding.GetEncoding("gb18030"));
        File.WriteAllText(Path.Combine(std2, "01.htm"),
            "<p>GB/T 1234-2020</p><p>3.1.1</p><p>这是正文条文足够长的内容用来通过阈值判定，并且再补充若干中文字符确保总数超过五十个汉字，否则该标准会被当作纯图标为跳过处理，验收用例必须覆盖到阈值边界以上的正常切分路径。</p>",
            System.Text.Encoding.GetEncoding("gb18030"));

        var r1 = ChmHtmlSegmenter.SegmentStandard(std1, "纯图标", Path.Combine(_root, "unp"));
        Assert.Empty(r1.Entries);
        Assert.Contains(r1.Skipped, s => s.Contains("纯图") || s.Contains("文字极少"));

        var r2 = ChmHtmlSegmenter.SegmentStandard(std2, "正常标", Path.Combine(_root, "unp"));
        Assert.Single(r2.Entries);
        Assert.Equal("GB/T 1234-2020", r2.Entries[0].Standard);
        Assert.Contains(r2.Skipped, s => s.Contains("条文说明"));
        Assert.EndsWith("01.htm", r2.Entries[0].SourceFile.Replace('\\', '/'));
    }

    [Fact]
    public void Segment_FamilyB_ListItemWithTerminalPunct_NotChapterBoundary()
    {
        string html = "<p>7．3  等电位联结</p><p>建筑物内的接地导体应实施保护等电位联结：<br>1 进出建筑物外墙处的金属管线；<br>2 钢筋混凝土结构中的钢筋。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", null, "dir/a.htm");
        var c = Assert.Single(r.Entries);
        Assert.Equal("7.3", c.Clause);
        Assert.Contains("1 进出建筑物外墙处的金属管线；", c.Text);
        Assert.Contains("2 钢筋混凝土结构中的钢筋。", c.Text);
    }

    [Fact]
    public void Segment_FamilyB_ChapterHeadingStillFlushes()
    {
        string html = "<p>9．2．1  概述</p><p>脉冲效应正文。</p><p>5  特殊波形</p><p>章外文本不进上一条。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
        var c = Assert.Single(r.Entries);
        Assert.Equal("9.2.1", c.Clause);
        Assert.DoesNotContain("章外文本", c.Text);
    }

    [Fact]
    public void Segment_FamilyB_LongListItemStays()
    {
        string html = "<p>6．1  小节标题</p><p>1 我国各工厂对采用树干式配电已有相当长时间，绝大部分车间的运行电工没有对此配电方式提出否定的意见</p><p>列举后文。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s3", null, "dir/c.htm");
        var c = Assert.Single(r.Entries);
        Assert.Contains("1 我国各工厂", c.Text);
        Assert.Contains("列举后文。", c.Text);
    }

    [Fact]
    public void Segment_FamilyB_SpacedClauseNumber_Anchor_RestSentenceGoesToBody()
    {
        string html = "<p>7．3  等电位联结</p><p>7. 3. 1  建筑物内的接地导体、总接地端子和下列可导电部分应实施保护等电位联结：<br>1 进出建筑物外墙处的金属管线；<br>2 钢筋。</p><p>7. 3. 2  保护联结导体的截面面积应符合表7.3.2的规定。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", null, "dir/a.htm");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("7.3.1", r.Entries[0].Clause);
        Assert.Null(r.Entries[0].Title);
        Assert.StartsWith("建筑物内的接地导体、总接地端子和下列可导电部分应实施保护等电位联结：", r.Entries[0].Text);
        Assert.Contains("2 钢筋。", r.Entries[0].Text);
        Assert.Equal("7.3.2", r.Entries[1].Clause);
        Assert.Equal("保护联结导体的截面面积应符合表7.3.2的规定。", r.Entries[1].Text);
    }

    [Fact]
    public void Segment_FamilyB_ShortTitleLikeRest_StaysTitle()
    {
        string html = "<p>9．2．1  概述</p><p>脉冲效应正文。</p><p>2.0.10  TN系统 TN system</p><p>定义正文。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("概述", r.Entries[0].Title);
        Assert.Equal("TN系统 TN system", r.Entries[1].Title);
        Assert.Equal("定义正文。", r.Entries[1].Text);
    }

    [Theory]
    [InlineData("规范33/GB55024-2022/t073.htm", "GB55024-2022")]
    [InlineData("规范/GB50052-2009/条文说明7.htm", "GB50052-2009")]
    [InlineData("规范/GB50059-2011/T31.htm", "GB50059-2011")]   // 大小写不敏感
    public void SegmentHtml_CommentaryFileName_GetsSuffixId(string sourceFile, string key)
    {
        string html = "<p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；</p>";
        var com = ChmHtmlSegmenter.SegmentHtml(html, key, null, sourceFile);
        var c = Assert.Single(com.Entries);
        Assert.Equal($"{key}#7.3.1-说明", c.Id);
    }

    [Fact]
    public void SegmentHtml_OriginalAndCommentary_SameClause_DistinctIds()
    {
        string html = "<p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；</p>";
        var raw = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/073.htm");
        var com = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/t073.htm");
        var e1 = Assert.Single(raw.Entries);
        var e2 = Assert.Single(com.Entries);
        Assert.Equal("GB55024-2022#7.3.1", e1.Id);
        Assert.Equal("GB55024-2022#7.3.1-说明", e2.Id);
        Assert.Contains("应实施保护等电位联结", e1.Text);   // 内容不删不失
        Assert.Contains("金属管线", e2.Text);
    }

    // —— ISTQB 补强（PR#58 审查 Important-1/Minor-1/2/4/Nit-2）：判据边界值与集合成员直测 ——

    [Theory]
    [InlineData(20, true)]    // 恰好 20 字无标点→标题形态（阈值下界）
    [InlineData(21, false)]   // 21 字→正文形态（阈值上界）
    public void LooksLikeHeading_LengthBoundary(int len, bool expected)
    {
        Assert.Equal(expected, ChmHtmlSegmenter.LooksLikeHeading(new string('电', len)));
    }

    [Theory]
    [InlineData('。')][InlineData('；')][InlineData('：')][InlineData('，')][InlineData('、')][InlineData('？')]
    [InlineData('！')][InlineData('…')][InlineData('）')][InlineData(')')][InlineData('』')][InlineData('」')]
    [InlineData('》')][InlineData('〉')]
    public void LooksLikeHeading_AnySentenceEndChar_NotHeading(char c)
    {
        Assert.False(ChmHtmlSegmenter.LooksLikeHeading("短语" + c));
    }

    [Theory]
    [InlineData('.')][InlineData('．')]
    public void LooksLikeHeading_DotIsNotSentenceEnd_DesignDecision(char c)
    {
        // 显式钉住设计决策：'.'/'．'（条款号用点）不在句末标点集合内
        Assert.True(ChmHtmlSegmenter.LooksLikeHeading("短语" + c));
    }

    [Fact]
    public void LooksLikeHeading_Empty_ReturnsFalse_NotThrow()
    {
        Assert.False(ChmHtmlSegmenter.LooksLikeHeading(""));
    }

    [Theory]
    [InlineData(20, true)]    // 章标题行整行恰好 20 字→仍收口
    [InlineData(21, false)]   // 21 字→不收口
    public void IsChapterHeading_LengthBoundary(int lineLen, bool expected)
    {
        string line = "5 " + new string('波', lineLen - 2);
        Assert.Equal(expected, ChmHtmlSegmenter.IsChapterHeading(line));
    }

    [Fact]
    public void Segment_FamilyB_RestExactly20_NoPunct_StaysTitle()
    {
        string rest = new string('题', 20);
        string html = $"<p>2.0.10  {rest}</p><p>后续正文。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", null, "dir/a.htm");
        var c = Assert.Single(r.Entries);
        Assert.Equal(rest, c.Title);
        Assert.Equal("后续正文。", c.Text);
    }

    [Fact]
    public void Segment_FamilyB_LongRestNoPunct_GoesToBody_NotLost()
    {
        // 长度分支回归护栏：>20 字无标点整句余项必须落 Text——若被塞 Title 会走「无正文」整条静默丢失
        string rest = new string('器', 25);
        string html = $"<p>2.0.10  {rest}</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
        var c = Assert.Single(r.Entries);
        Assert.Equal("2.0.10", c.Clause);
        Assert.Null(c.Title);
        Assert.Equal(rest, c.Text);
    }

    [Fact]
    public void Segment_FamilyB_ShortPunctlessListItem_IsChapterBoundary_KnownResidual()
    {
        // 已披露残余（协议 §7）：≤20 字且无句末标点的短列举项仍被当章标题收口——表征现状防静默漂移；
        // 将来修复该残余时本用例应有意识变红并同步更新披露。
        string html = "<p>9．2．1  概述</p><p>正文一。</p><p>1 金属管线</p><p>列举后文。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s3", null, "dir/c.htm");
        var c = Assert.Single(r.Entries);
        Assert.DoesNotContain("1 金属管线", c.Text);
        Assert.DoesNotContain("列举后文。", c.Text);
    }

    [Theory]
    [InlineData("规范33/GB55024-2022/t073.htm", true)]
    [InlineData("规范/GB50059-2011/T31.htm", true)]        // IgnoreCase 正例
    [InlineData("规范/GB50052-2009/条文说明7.htm", true)]
    [InlineData("规范33/GB55024-2022/073.htm", false)]
    [InlineData("x/tab01.htm", false)]                     // 误报负例
    [InlineData("x/text.htm", false)]
    [InlineData("x/t.htm", false)]
    [InlineData("条文说明/散件.htm", false)]               // 只按文件名匹配；目录级跳过是另一机制
    public void IsCommentarySource_MatchesFileNameOnly(string sourceFile, bool expected)
    {
        Assert.Equal(expected, ChmHtmlSegmenter.IsCommentarySource(sourceFile));
    }

    // —— 未入库面拾遗（2026-12-23 MinerU 回补切片）：零条文兜底扫子目录 ——

    [Fact]
    public void SegmentStandard_TopLevelEmpty_RecursesIntoSubdirs_ExcludingTiaowenDir()
    {
        // GB50098-2009 形态：正文/条文说明藏在 htm401/ 与 htm401tw/ 子目录，顶层无 htm。
        string root = Path.Combine(_root, "unp");
        string std = Path.Combine(root, "规范", "GB50098-2009");
        Directory.CreateDirectory(Path.Combine(std, "htm401"));
        Directory.CreateDirectory(Path.Combine(std, "htm401", "条文说明"));   // 二级目录也须排除
        Directory.CreateDirectory(Path.Combine(std, "htm401tw"));
        Directory.CreateDirectory(Path.Combine(std, "条文说明"));
        var gb = System.Text.Encoding.GetEncoding("gb18030");
        File.WriteAllText(Path.Combine(std, "htm401", "01.htm"),
            "<p>3.1.1</p><p>人民防空工程的防火设计必须贯彻预防为主、防消结合的方针，本条为强制性条文，设计文件应严格执行并经审查合格后方可施工。</p>", gb);
        File.WriteAllText(Path.Combine(std, "htm401", "条文说明", "y.htm"),
            "<p>3.1.1  二级目录内条文说明必须被排除，此文件若出条即为深度排除回归。</p>", gb);
        File.WriteAllText(Path.Combine(std, "htm401tw", "t01.htm"),
            "<p>3.1.1  本条说明了防火设计方针的制定依据与执行要求，供设计人员理解条文原意时参考使用。</p>", gb);
        File.WriteAllText(Path.Combine(std, "条文说明", "x.htm"),
            "<p>3.1.1  目录级条文说明目录整体不入索引，此文件必须被跳过不得出条。</p>", gb);

        var r = ChmHtmlSegmenter.SegmentStandard(std, "GB50098-2009", root);

        Assert.Equal(2, r.Entries.Count);
        Assert.Contains(r.Entries, e => e.Id == "GB50098-2009#3.1.1"
            && e.Text.Contains("预防为主"));
        Assert.Contains(r.Entries, e => e.Id == "GB50098-2009#3.1.1-说明"
            && e.Text.Contains("制定依据"));
        // 递归排除的负向证据（计数断言是排除行为的钉子；SourceFile 顺带钉相对路径形态）。
        Assert.All(r.Entries, e => Assert.DoesNotContain("条文说明", e.SourceFile));
        Assert.All(r.Entries, e => Assert.Contains("GB50098-2009/", e.SourceFile.Replace('\\', '/')));
        Assert.Contains(r.Entries, e => e.SourceFile.Replace('\\', '/').EndsWith("htm401/01.htm"));
        Assert.Contains(r.Skipped, s => s.Contains("递归排除"));
    }

    [Fact]
    public void SegmentStandard_TopLevelHasHtm_DoesNotRecurseIntoSubdirs()
    {
        // 外科口径：顶层已有 htm 的标准不递归（tw/TW 说明子目录拾遗属后续口径，不得静默改变已收口账面）。
        string root = Path.Combine(_root, "unp2");
        string std = Path.Combine(root, "规范", "GB50034-2024");
        Directory.CreateDirectory(Path.Combine(std, "tw"));
        var gb = System.Text.Encoding.GetEncoding("gb18030");
        File.WriteAllText(Path.Combine(std, "01.htm"),
            "<p>3.1.1</p><p>照明节能设计应符合国家现行有关标准的规定，本条在顶层文件内，必须被切分入库为唯一条目，且不得被子目录内容并入或覆盖，以保证已收口账面的行为稳定不变。</p>", gb);
        File.WriteAllText(Path.Combine(std, "tw", "t01.htm"),
            "<p>3.1.1  子目录内条文说明本轮不得入库，此文件若出条即为口径回归。</p>", gb);

        var r = ChmHtmlSegmenter.SegmentStandard(std, "GB50034-2024", root);

        var c = Assert.Single(r.Entries);
        Assert.Equal("GB50034-2024#3.1.1", c.Id);
        Assert.Contains("照明节能设计", c.Text);
    }

    [Fact]
    public void SegmentStandard_TopLevelOnlyNonHtm_StillRecurses()
    {
        // 递归触发判据是「htm 过滤后为 0」而非「目录为空」：顶层只有纯图文件时同样兜底。
        string root = Path.Combine(_root, "unp3");
        string std = Path.Combine(root, "规范", "Z90001");
        Directory.CreateDirectory(Path.Combine(std, "body"));
        var gb = System.Text.Encoding.GetEncoding("gb18030");
        File.WriteAllBytes(Path.Combine(std, "cover.jpg"), new byte[] { 0xFF, 0xD8, 0xFF });
        File.WriteAllText(Path.Combine(std, "body", "01.htm"),
            "<p>1.0.1</p><p>本标准适用于新建工程的验收，全部条文内容均位于子目录文件内，顶层只有封面图片而没有任何超文本文件，兜底递归必须照常扫到本文件并切出条款。</p>", gb);

        var r = ChmHtmlSegmenter.SegmentStandard(std, "Z90001", root);

        var c = Assert.Single(r.Entries);
        Assert.Equal("Z90001#1.0.1", c.Id);
    }

    [Fact]
    public void SegmentStandard_SubdirNonPrefixedCommentary_SameIdCollision_MarkedByDuplicateMarker()
    {
        // 表征现状（PR#59 审查 Important-1 披露）：子目录内不带 t 前缀的说明件不加 -说明 后缀，
        // 与原文同条款号 → 同 Id 撞车 → ClauseDuplicateMarker 打 Duplicate、ClauseResolver 拒载
        // （原条文一并不可解析）。本轮真实数据 t 前缀齐全未踩中；若未来改口径（目录名判说明等），
        // 本用例应有意识变红并同步更新披露。
        string root = Path.Combine(_root, "unp4");
        string std = Path.Combine(root, "规范", "Z90002");
        Directory.CreateDirectory(Path.Combine(std, "htm401"));
        Directory.CreateDirectory(Path.Combine(std, "htm401tw"));
        var gb = System.Text.Encoding.GetEncoding("gb18030");
        File.WriteAllText(Path.Combine(std, "htm401", "01.htm"),
            "<p>3.1.1</p><p>原文条款正文位于主子目录内，本条用于与无前缀说明件构造同号撞车的现状表征。</p>", gb);
        File.WriteAllText(Path.Combine(std, "htm401tw", "02.htm"),
            "<p>3.1.1  说明件但文件名不带 t 前缀，按现行文件名规则不会加后缀，将与原文同号撞车。</p>", gb);

        var r = ChmHtmlSegmenter.SegmentStandard(std, "Z90002", root);

        Assert.Equal(2, r.Entries.Count);
        Assert.All(r.Entries, e => Assert.Equal("Z90002#3.1.1", e.Id));   // 同 Id（无后缀）
    }

    [Theory]
    [InlineData("规范/GB50098-2009/条文说明/x.htm", "规范/GB50098-2009", true)]      // 直接子目录
    [InlineData("规范/G/htm401/条文说明/y.htm", "规范/G", true)]                    // 二级
    [InlineData("规范/G/a/b/条文说明/z.htm", "规范/G", true)]                       // 三级
    [InlineData("规范/G/htm401/01.htm", "规范/G", false)]                          // 普通子目录
    [InlineData("规范/条文说明/GB9-1/x.htm", "规范/条文说明/GB9-1", false)]         // 根自身名为条文说明：不得整树误排除
    public void InNamedTiaowenDir_DepthAndRootBoundary(string file, string std, bool expected)
    {
        Assert.Equal(expected, ChmHtmlSegmenter.InNamedTiaowenDir(file, std));
    }
}
