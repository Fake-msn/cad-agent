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

            // census 拆分：205 = 46 已支持（TCH_WALL 40 + TCH_DIMENSION2 6）+ 159 未解析
            // 会话级有效矩阵：真实 DWG overlay 解出产物 → 已点亮类生效（静态矩阵不单独作为证据）。
            UnparsedCensus census = vm.Session.Unparsed;
            Assert.Equal(205, census.TotalCount);
            UnparsedSplit split = census.SplitBy(vm.Session.TchSupport);
            Assert.Equal(46, split.SupportedCount);
            Assert.Equal(159, split.UnsupportedCount);

            IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, vm.Session.TchSupport);
            Assert.Contains(notes, n => n == "含 159 个未解析天正对象，显示不完整（只读审查）");
            Assert.Contains(notes, n => n == "另 46 个已支持天正对象已解析显示（TCH_WALL 40、TCH_DIMENSION2 6）");

            // 渲染注入：40 墙折线 + 25 尺寸段线（#65 golden tarchDimension2=25），全部 Locked
            List<RenderItem> tchItems = vm.Items.Where(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix)).ToList();
            Assert.Equal(40, tchItems.Count(i => i.Kind == RenderKind.Polyline));
            Assert.Equal(25, tchItems.Count(i => i.Kind == RenderKind.Line));
            Assert.All(tchItems, i => Assert.True(i.Locked));

            // 侧车已写；二次打开走 working 分支经侧车恢复 overlay（渲染与拆分一致）
            Assert.True(File.Exists(Path.Combine(projectDir, ".cadagent", "tch-overlay.json")));
            var second = new MainViewModel(work, projectDir);
            Assert.Null(second.ErrorMessage);
            Assert.Equal(205, second.Session.Unparsed.TotalCount);
            Assert.Equal(40, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Polyline));
            Assert.Equal(25, second.Items.Count(i => i.Handle.StartsWith(TchRenderItems.HandlePrefix) && i.Kind == RenderKind.Line));
        }
        finally
        {
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }
}
