using CadAgent.Core;
using CadAgent.Core.Cad;
using Xunit;

namespace CadAgent.Core.Tests;

/// <summary>BaseBindRunner：绑定编排（Open→读层→改层→SaveAs→Close(false)→Dispose）、Drop 真删、失败降级信号。</summary>
public class BaseBindRunnerTests
{
    private sealed class FakeRuntime : ICadRuntime
    {
        public readonly List<string> Calls = new();
        public List<BaseLayerEdit>? Applied;
        public Exception? ApplyThrows;
        // R8 用例注入缝（附加记录/条件抛；既有用例行为不动）：
        // ThrowOnDropLayer=该层 Drop 动作的应用调用抛（模拟“删不动”）；ThrowOnLayer=该层任意动作抛。
        public string? ThrowOnDropLayer;
        public string? ThrowOnLayer;
        public string ThrowMessage = "对象被其他对象参照";
        public readonly List<List<BaseLayerEdit>> ApplyCalls = new();
        public IReadOnlyList<BaseLayerState> Layers = new[]
        {
            new BaseLayerState("A-WALL", 2, true, false, true),
            new BaseLayerState("A-ANNO-TEXT", 3, true, false, true),
            new BaseLayerState("A-DETAIL", 5, true, false, true),
        };
        public IReadOnlyList<BaseLayerState> ReadBaseLayers() { Calls.Add("Read"); return Layers; }
        public void ApplyBaseLayerEdits(IReadOnlyList<BaseLayerEdit> edits)
        {
            Calls.Add("Apply");
            ApplyCalls.Add(edits.ToList());
            Applied = edits.ToList();
            if (ApplyThrows is not null) throw ApplyThrows;
            foreach (var e in edits)
            {
                if (ThrowOnDropLayer == e.Name && e.Action == BaseAction.Drop) throw new CadRuntimeException(ThrowMessage);
                if (ThrowOnLayer == e.Name) throw new CadRuntimeException(ThrowMessage);
            }
        }
        public void Open(string drawingPath) => Calls.Add("Open");
        public void SaveAs(string outputPath) => Calls.Add("SaveAs");
        public void Close(bool save) => Calls.Add("Close:" + save);
        public void Dispose() => Calls.Add("Dispose");
        // 其余 ICadRuntime 抽象成员照 tests/CadAgent.Cli.Tests/ExportCommandTests.cs 既有 fake 补 throw NotImplementedException
        public RuntimeInfo GetInfo() => throw new NotImplementedException();
        public void Restart() => throw new NotImplementedException();
        public void AddLine(double x1, double y1, double x2, double y2, string? layer = null) => throw new NotImplementedException();
        public void AddText(double x, double y, string text, double height, string? layer = null) => throw new NotImplementedException();
        public void AddCircle(double x, double y, double radius, string? layer = null) => throw new NotImplementedException();
        public void AddInsert(string blockName, double x, double y, double scale = 1, double rotation = 0, string? layer = null) => throw new NotImplementedException();
        public void EnsureBlock(string blockName, IReadOnlyList<BlockPrimitive> primitives) => throw new NotImplementedException();
        public int EntityCount() => throw new NotImplementedException();
    }

    private static BaseRuleSet Rules() => BaseRuleLoader.LoadYaml(
        "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");

    [Fact]
    public void TryBind_Success_AppliesGrayHideAndRealDrop_AndCloseWithoutSave()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });   // 存在性即可（fake runtime 不读文件）
        try
        {
            var fake = new FakeRuntime();
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.True(r.Bound);
            Assert.Null(r.DegradedReason);
            Assert.Equal(new[] { "Open", "Read", "Apply", "SaveAs", "Close:False", "Dispose" }, fake.Calls.ToArray());
            Assert.Equal(BaseAction.Gray, fake.Applied!.Single(e => e.Name == "A-WALL").Action);
            Assert.Equal(BaseAction.Hide, fake.Applied!.Single(e => e.Name == "A-ANNO-TEXT").Action);
            Assert.Equal(BaseAction.Drop, fake.Applied!.Single(e => e.Name == "A-DETAIL").Action);   // bind 下真删
        }
        finally { File.Delete(arch); }
    }

    [Fact]
    public void TryBind_RuntimeFailure_ReturnsDegraded_AndCloses()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        try
        {
            var fake = new FakeRuntime { ApplyThrows = new CadRuntimeException("COM busy") };
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.False(r.Bound);
            Assert.Contains("COM busy", r.DegradedReason);
            Assert.Contains(fake.Calls, c => c == "Close:False");
            Assert.Contains("Dispose", fake.Calls);
        }
        finally { File.Delete(arch); }
    }

    [Fact]
    public void TryBind_OutEqualsArch_Throws_BeforeRuntimeCreated()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        bool created = false;
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                BaseBindRunner.TryBind(() => { created = true; return new FakeRuntime(); }, arch, arch, Rules()));
            Assert.False(created);
        }
        finally { File.Delete(arch); }
    }

    // R8：Drop 单层删不动→该层降级 Hide 重试并记 Warnings，其余层照常、整体 Bound=true（不得整体降级引用式）。
    [Fact]
    public void TryBind_DropLayerFails_DegradesThatLayerToHide_WarnsAndStaysBound()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        try
        {
            var fake = new FakeRuntime { ThrowOnDropLayer = "A-DETAIL", ThrowMessage = "对象被其他对象参照" };
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.True(r.Bound);            // 不得整体降级引用式
            Assert.Null(r.DegradedReason);
            Assert.Contains(r.Warnings, w => w.StartsWith("drop degraded to hide: A-DETAIL") && w.Contains("对象被其他对象参照"));
            var applied = fake.ApplyCalls.SelectMany(c => c).ToList();
            // 该层改 Hide 重试：先试 Drop、抛后以 Hide 重做
            Assert.Contains(applied, e => e.Name == "A-DETAIL" && e.Action == BaseAction.Drop);
            Assert.Contains(applied, e => e.Name == "A-DETAIL" && e.Action == BaseAction.Hide);
            // 其余层照常（Gray/Hide 不受该层降级影响）
            Assert.Contains(applied, e => e.Name == "A-WALL" && e.Action == BaseAction.Gray);
            Assert.Contains(applied, e => e.Name == "A-ANNO-TEXT" && e.Action == BaseAction.Hide);
            Assert.Contains(fake.Calls, c => c == "SaveAs");
            Assert.Contains(fake.Calls, c => c == "Close:False");
        }
        finally { File.Delete(arch); }
    }

    // R8：非 Drop 层失败（及同路径的整体运行期失败）→仍降级引用式（Bound=false）。
    [Fact]
    public void TryBind_NonDropLayerFailure_StillDegradesToReference()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        try
        {
            var fake = new FakeRuntime { ThrowOnLayer = "A-ANNO-TEXT", ThrowMessage = "层写入失败" };
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.False(r.Bound);
            Assert.Contains("层写入失败", r.DegradedReason);
            Assert.Contains(fake.Calls, c => c == "Close:False");
            Assert.Contains(fake.Calls, c => c == "Dispose");
        }
        finally { File.Delete(arch); }
    }
}
