using CadAgent.Core.Chat;

namespace CadAgent.Core.Tests.Chat;

public class ChatRouterTests
{
    [Fact]
    public void Parse_Query_ClauseSearch_WithTerms()
    {
        var r = ChatRouter.Parse("""{"route":"query","capability":"clause-search","terms":["配电房","变配电室","配电所"]}""");
        Assert.Equal(ChatRouteKind.Query, r.Kind);
        Assert.Equal(ChatCapabilities.ClauseSearch, r.Capability);
        Assert.Equal(new[] { "配电房", "变配电室", "配电所" }, r.Terms);
    }

    [Fact]
    public void Parse_Query_ClauseSearch_EmptyTerms_Throws()
    {
        Assert.Throws<InvalidChatRouteException>(() =>
            ChatRouter.Parse("""{"route":"query","capability":"clause-search","terms":[]}"""));
    }

    [Fact]
    public void Parse_Query_ClauseAsk_EmptyTerms_Throws()
    {
        // T1 台账补强（终审修复波）：clause-ask 空 terms 同样必抛——此前无此测，
        // 删 `|| cap == ClauseAsk` 判别式全绿（判别力洞）。
        Assert.Throws<InvalidChatRouteException>(() =>
            ChatRouter.Parse("""{"route":"query","capability":"clause-ask","terms":[]}"""));
    }

    [Fact]
    public void Parse_Query_UnknownCapability_Throws()
    {
        Assert.Throws<InvalidChatRouteException>(() =>
            ChatRouter.Parse("""{"route":"query","capability":"drop-table","terms":["x"]}"""));
    }

    [Fact]
    public void Parse_Garbage_FailsClosed()
    {
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("抱歉我不太明白"));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""{"route":"hack"}"""));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""[]"""));
    }

    [Fact]
    public void Parse_Draw_RequiresIntent()
    {
        var r = ChatRouter.Parse("""{"route":"draw","intent":"给一层商铺1-3布灯，间距3米"}""");
        Assert.Equal(ChatRouteKind.Draw, r.Kind);
        Assert.Equal("给一层商铺1-3布灯，间距3米", r.Intent);
        Assert.Equal(ChatCapabilities.Plan, r.Capability);
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""{"route":"draw","intent":""}"""));
    }

    [Fact]
    public void Parse_Draw_FencedJson()
    {
        var r = ChatRouter.Parse("```json\n{\"route\":\"draw\",\"intent\":\"在 y=5 加一条线\"}\n```");
        Assert.Equal("在 y=5 加一条线", r.Intent);
    }

    [Fact]
    public void Parse_Ask_RequiresQuestion()
    {
        var r = ChatRouter.Parse("""{"route":"ask","question":"哪几间房？"}""");
        Assert.Equal(ChatRouteKind.Ask, r.Kind);
        Assert.Equal("哪几间房？", r.Question);
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""{"route":"ask","question":""}"""));
    }

    [Fact]
    public void Parse_Help_Ok()
    {
        Assert.Equal(ChatRouteKind.Help, ChatRouter.Parse("""{"route":"help"}""").Kind);
    }

    [Fact]
    public void Parse_Admin_Adjudicate_Valid()
    {
        var r = ChatRouter.Parse("""{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-1","force":"recommended","reason":"业主确认"}}""");
        Assert.Equal(ChatRouteKind.Admin, r.Kind);
        Assert.Equal("R-1", r.Params!["ruleId"]);
    }

    [Fact]
    public void Parse_Admin_Adjudicate_ExemptOnly_Valid()
    {
        // Minor8 台账补强（终审修复波）：exempt:"true" 独立分支正向测（无 force 也须通过）。
        var r = ChatRouter.Parse("""{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-2","reason":"不适用本项目","exempt":"true"}}""");
        Assert.Equal(ChatRouteKind.Admin, r.Kind);
        Assert.Equal("R-2", r.Params!["ruleId"]);
        Assert.Equal("true", r.Params["exempt"]);
        // JSON 布尔形 params（StrMap 规范化为 "true"）同分支。
        var b = ChatRouter.Parse("""{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-3","reason":"x","exempt":true}}""");
        Assert.Equal("true", b.Params!["exempt"]);
    }

    [Fact]
    public void Parse_Admin_MissingRequired_Throws()
    {
        // 缺 reason / 缺 force 与 exempt / 未知 capability 都 fail-closed
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-1","force":"recommended"}}"""));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-1","reason":"x"}}"""));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"rm-rf","params":{}}"""));
    }

    [Fact]
    public void Parse_Admin_Signoff_ValidAndInvalid()
    {
        var r = ChatRouter.Parse("""{"route":"admin","capability":"signoff","params":{"txId":"tx1","approved":"true","comment":""}}""");
        Assert.Equal("tx1", r.Params!["txId"]);
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"signoff","params":{"txId":"tx1"}}"""));
    }

    [Theory]
    [InlineData("/rooms", ChatCapabilities.Rooms)]
    [InlineData("/storeys", ChatCapabilities.Storeys)]
    [InlineData("/building", ChatCapabilities.Building)]
    [InlineData("/check", ChatCapabilities.Check)]
    public void TryParseSlash_QueryCommands(string input, string cap)
    {
        var r = ChatRouter.TryParseSlash(input);
        Assert.NotNull(r);
        Assert.Equal(ChatRouteKind.Query, r!.Kind);
        Assert.Equal(cap, r.Capability);
    }

    [Fact]
    public void TryParseSlash_Clause_Terms()
    {
        var r = ChatRouter.TryParseSlash("/clause 消防 配电房");
        Assert.Equal(ChatCapabilities.ClauseSearch, r!.Capability);
        Assert.Equal(new[] { "消防", "配电房" }, r.Terms);
        Assert.Null(ChatRouter.TryParseSlash("/clause"));
        Assert.Null(ChatRouter.TryParseSlash("/unknown"));
        Assert.Null(ChatRouter.TryParseSlash("自由文字"));
    }

    [Fact]
    public void TryParseSlash_Help()
        => Assert.Equal(ChatRouteKind.Help, ChatRouter.TryParseSlash("/help")!.Kind);

    [Fact]
    public void BuildRouterPrompt_ContainsSchemaAndCapabilities()
    {
        string p = ChatRouter.BuildRouterPrompt();
        Assert.Contains("query", p);
        Assert.Contains("clause-search", p);
        Assert.Contains("adjudicate", p);
    }
}
