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

            // census 拆分：205 = 205 已支持（Task 7 点亮 TCH_RECT 后 elec-tdbe-01 无未解析项：
            // TCH_TEXT 48 + TCH_WALL 40 + TCH_DRAWINGNAME 33 + TCH_MULTILEADER 28 + TCH_OPENING 20
            // + TCH_COLUMN 18 + TCH_CABLETRY 7 + TCH_DIMENSION2 6 + TCH_EFITTING 3 + TCH_MTEXT 1 + TCH_RECT 1）
            // 会话级有效矩阵：真实 DWG overlay 解出产物 → 已点亮类生效（静态矩阵不单独作为证据）。
            UnparsedCensus census = vm.Session.Unparsed;
            Assert.Equal(205, census.TotalCount);
            UnparsedSplit split = census.SplitBy(vm.Session.TchSupport);
            Assert.Equal(205, split.SupportedCount);
            Assert.Equal(0, split.UnsupportedCount);

            IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, vm.Session.TchSupport);
            Assert.Equal("另 205 个已支持天正对象已解析显示（1 点锚点类仅渲染定位标记（×，非真实符号几何）；TCH_TEXT 48、TCH_WALL 40、TCH_DRAWINGNAME 33、TCH_MULTILEADER 28、TCH_OPENING 20、TCH_COLUMN 18、TCH_CABLETRY 7、TCH_DIMENSION2 6、TCH_EFITTING 3、TCH_RECT 1、TCH_MTEXT 1）", Assert.Single(notes));

            // 渲染注入：40 墙折线 + 20 门窗轮廓折线 + 18 柱截面折线 + 7×4 桥架轮廓边折线 + 25 尺寸段线（#65 golden tarchDimension2=25）
            // + 3×7 电气附件（弯头）轮廓边折线 + 1 矩形轮廓折线（TCH_RECT）
            // + 模型空间非空文本（TCH_TEXT 19 + TCH_MULTILEADER 28 + TCH_DRAWINGNAME 33 + TCH_MTEXT 1；
            // 纸面/块内与空文本按渲染空间规则跳过），全部 Locked
            List<RenderItem> tchItems = vm.Items.Where(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix)).ToList();
            Assert.Equal(128, tchItems.Count(i => i.Kind == RenderKind.Polyline));
            RenderItem sampleTray = tchItems.Single(i => i.Handle == "tch:101B804:0");
            Assert.Equal(RenderKind.Polyline, sampleTray.Kind);
            Assert.False(sampleTray.Closed);
            Assert.Equal(2, sampleTray.Points.Count);
            Assert.Equal("CABLETRAY_WEAK", sampleTray.Layer);
            Assert.True(sampleTray.Locked);
            RenderItem sampleEFit = tchItems.Single(i => i.Handle == "tch:101BBA2:0");
            Assert.Equal(RenderKind.Polyline, sampleEFit.Kind);
            Assert.False(sampleEFit.Closed);
            Assert.Equal(2, sampleEFit.Points.Count);
            Assert.Equal("CABLETRAY_WEAK", sampleEFit.Layer);
            Assert.True(sampleEFit.Locked);
            RenderItem sampleOpening = tchItems.Single(i => i.Handle == "tch:101B6BF:0");
            Assert.Equal(RenderKind.Polyline, sampleOpening.Kind);
            Assert.True(sampleOpening.Closed);
            Assert.Equal(4, sampleOpening.Points.Count);
            Assert.True(sampleOpening.Locked);
            RenderItem sampleColumn = tchItems.Single(i => i.Handle == "tch:101B9F2:0");
            Assert.Equal(RenderKind.Polyline, sampleColumn.Kind);
            Assert.True(sampleColumn.Closed);
            Assert.Equal(8, sampleColumn.Points.Count);
            Assert.True(sampleColumn.Locked);
            RenderItem sampleRect = tchItems.Single(i => i.Handle == "tch:101C934:0");
            Assert.Equal(RenderKind.Polyline, sampleRect.Kind);
            Assert.True(sampleRect.Closed);
            Assert.Equal(4, sampleRect.Points.Count);
            Assert.True(sampleRect.Locked);
            Assert.Equal(25, tchItems.Count(i => i.Kind == RenderKind.Line));
            // 文本图元句柄形如 tch:{handle}:t（两冒号）；尺寸标注文本为 tch:{handle}:{seg}:t（三冒号）。
            Assert.Equal(81, tchItems.Count(i => i.Kind == RenderKind.Text && i.Handle.Count(c => c == ':') == 2));
            RenderItem sampleMt = tchItems.Single(i => i.Handle == "tch:1020B34:t");
            Assert.Equal(RenderKind.Text, sampleMt.Kind);
            Assert.StartsWith("说明：", sampleMt.Text);
            Assert.Equal(646.66, sampleMt.TextHeight, 2);
            Assert.Equal("_ACM-E-CCTV-AANO", sampleMt.Layer);
            Assert.True(sampleMt.Locked);
            RenderItem sampleDn = tchItems.Single(i => i.Handle == "tch:118F1:t");
            Assert.Equal("地下室A区防火分区一火灾报警及消防联动系统图", sampleDn.Text);
            Assert.Equal(700.0, sampleDn.TextHeight, 1);
            Assert.Equal("TEL_SYMB", sampleDn.Layer);
            Assert.True(sampleDn.Locked);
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
            Assert.Equal(128, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Polyline));
            RenderItem secondOpening = second.Items.Single(i => i.Handle == "tch:101B6BF:0");
            Assert.True(secondOpening.Closed);
            Assert.True(secondOpening.Locked);
            RenderItem secondColumn = second.Items.Single(i => i.Handle == "tch:101B9F2:0");
            Assert.True(secondColumn.Closed);
            Assert.True(secondColumn.Locked);
            Assert.Equal(8, secondColumn.Points.Count);
            Assert.Equal(25, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Line));
            RenderItem secondText = second.Items.Single(i => i.Handle == "tch:1551C:t");
            Assert.Equal("液位显示仪", secondText.Text);
            Assert.True(secondText.Locked);
            RenderItem secondMl = second.Items.Single(i => i.Handle == "tch:11931:t");
            Assert.Contains("火灾报警总线", secondMl.Text);
            Assert.True(secondMl.Locked);
            RenderItem secondDn = second.Items.Single(i => i.Handle == "tch:118F1:t");
            Assert.Contains("地下室A区", secondDn.Text);
            Assert.True(secondDn.Locked);
            RenderItem secondMt = second.Items.Single(i => i.Handle == "tch:1020B34:t");
            Assert.StartsWith("说明：", secondMt.Text);
            Assert.True(secondMt.Locked);
            Assert.Equal(81, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix)
                && i.Kind == RenderKind.Text && i.Handle.Count(c => c == ':') == 2));
        }
        finally
        {
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }
}
