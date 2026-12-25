using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tests.Tarch;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class TchSupportMatrixLightUpTests
{
    [SkippableFact]
    public void ElecTdbe01_LitClasses_RenderedAndCensusSplit_SidecarRestoredOnReopen()
    {
        string? specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01.dwg 标本不在场");
        string projectDir = Directory.CreateTempSubdirectory("tch-lightup").FullName;
        try
        {
            // 复制到临时目录：不得在标本目录落 working sidecar
            string work = Path.Combine(projectDir, "elec-tdbe-01.dwg");
            File.Copy(specimen!, work);

            var vm = new MainViewModel(work, projectDir);
            Assert.Null(vm.ErrorMessage);

            // census 拆分：205 = 122 已支持（TCH_TEXT 48 + TCH_WALL 40 + TCH_MULTILEADER 28 + TCH_DIMENSION2 6）
            // + 83 未解析（几何类 49 + 纯标注类 34 = DRAWINGNAME 33 + MTEXT 1）
            // 会话级有效矩阵：真实 DWG overlay 解出产物 → 已点亮类生效（静态矩阵不单独作为证据）。
            UnparsedCensus census = vm.Session.Unparsed;
            Assert.Equal(205, census.TotalCount);
            UnparsedSplit split = census.SplitBy(vm.Session.TchSupport);
            Assert.Equal(122, split.SupportedCount);
            Assert.Equal(83, split.UnsupportedCount);

            IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, vm.Session.TchSupport);
            Assert.Contains(notes, n => n == "含 49 个未解析天正几何对象，显示不完整（只读审查）");
            Assert.Contains(notes, n => n == "含 34 个未解析天正标注对象（仅警示，不阻断修改）");
            Assert.Contains(notes, n => n == "另 122 个已支持天正对象已解析显示（TCH_TEXT 48、TCH_WALL 40、TCH_MULTILEADER 28、TCH_DIMENSION2 6）");

            // 渲染注入：40 墙折线 + 25 尺寸段线（#65 golden tarchDimension2=25）+ 模型空间非空文本
            // （TCH_TEXT 19 条 + TCH_MULTILEADER 28 条；纸面/块内与空文本按渲染空间规则跳过），全部 Locked
            List<RenderItem> tchItems = vm.Items.Where(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix)).ToList();
            Assert.Equal(40, tchItems.Count(i => i.Kind == RenderKind.Polyline));
            Assert.Equal(25, tchItems.Count(i => i.Kind == RenderKind.Line));
            // 文本图元句柄形如 tch:{handle}:t（两冒号）；尺寸标注文本为 tch:{handle}:{seg}:t（三冒号）。
            Assert.Equal(47, tchItems.Count(i => i.Kind == RenderKind.Text && i.Handle.Count(c => c == ':') == 2));
            RenderItem sampleMl = tchItems.Single(i => i.Handle == "tch:11931:t");
            Assert.Equal(RenderKind.Text, sampleMl.Kind);
            Assert.Equal("DC24V电源线，ZNRV-2X2.5-JDG20-WC.CC 余同\n火灾报警总线，ZNRVS-2X1.5-JDG20-WC.CC 余同", sampleMl.Text);
            Assert.Equal(350.0, sampleMl.TextHeight, 1);
            Assert.Equal("TEL_LEAD", sampleMl.Layer);
            Assert.True(sampleMl.Locked);
            RenderItem sampleText = tchItems.Single(i => i.Handle == "tch:1551C:t");
            Assert.Equal(RenderKind.Text, sampleText.Kind);
            Assert.Equal("液位显示仪", sampleText.Text);
            Assert.Equal(175.0, sampleText.TextHeight, 1);
            Assert.Equal("TEL_TEXT", sampleText.Layer);
            Assert.True(sampleText.Locked);
            Assert.All(tchItems, i => Assert.True(i.Locked));

            // 侧车已写；二次打开走 working 分支经侧车恢复 overlay（渲染与拆分一致）
            Assert.True(File.Exists(Path.Combine(projectDir, ".cadagent", "tch-overlay.json")));
            var second = new MainViewModel(work, projectDir);
            Assert.Null(second.ErrorMessage);
            Assert.Equal(205, second.Session.Unparsed.TotalCount);
            Assert.Equal(40, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Polyline));
            Assert.Equal(25, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Line));
            RenderItem secondText = second.Items.Single(i => i.Handle == "tch:1551C:t");
            Assert.Equal("液位显示仪", secondText.Text);
            Assert.True(secondText.Locked);
            RenderItem secondMl = second.Items.Single(i => i.Handle == "tch:11931:t");
            Assert.Contains("火灾报警总线", secondMl.Text);
            Assert.True(secondMl.Locked);
            Assert.Equal(47, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix)
                && i.Kind == RenderKind.Text && i.Handle.Count(c => c == ':') == 2));
        }
        finally
        {
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }
}
