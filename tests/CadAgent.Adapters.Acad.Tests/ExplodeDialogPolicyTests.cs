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
}
