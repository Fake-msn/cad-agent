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
        // ThrowOnDropLayer=该层 Drop 动作的应用调用抛（模拟“删不动”）；ThrowOnLayer=该层任意动作抛；
        // RemoveLayerOnApply=该层在 Apply 调用时从 Layers 真删（模拟批量路径已删掉该层、重做时“层已不存在”）。
        public string? ThrowOnDropLayer;
        public string? ThrowOnLayer;
        public string? RemoveLayerOnApply;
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
            if (RemoveLayerOnApply is not null)
                Layers = Layers.Where(l => !string.Equals(l.Name, RemoveLayerOnApply, StringComparison.OrdinalIgnoreCase)).ToList();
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

    // 判别力：二阶兜底分支——Drop 层「删对象+删层」与「降级 Hide 重试」双失败且层仍在
    // → 整体降级引用式（Bound=false），不得吞错继续其余层，也不得谎报 hide 降级成功。
    [Fact]
    public void TryBind_DropAndHideRetryBothFail_DegradesWholeBindToReference()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        try
        {
            // ThrowOnLayer=该层任意动作（Drop 与 Hide 重试）均抛；不设 RemoveLayerOnApply → 层仍在。
            var fake = new FakeRuntime { ThrowOnLayer = "A-DETAIL", ThrowMessage = "对象被其他对象参照" };
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.False(r.Bound);                       // 整体降级引用式（吞错继续其余层→此断言红）
            Assert.NotNull(r.DegradedReason);
            Assert.Contains("A-DETAIL", r.DegradedReason!);   // 归因到该层的二阶失败
            Assert.Empty(r.Warnings);                    // Hide 重试亦失败≠「降级 hide 成功」，不得记 drop degraded
            // 双失败前序动作确已发生（Drop 尝试 + Hide 重试均逐层发出）
            Assert.Contains(fake.ApplyCalls, c => c.Count == 1 && c[0].Name == "A-DETAIL" && c[0].Action == BaseAction.Drop);
            Assert.Contains(fake.ApplyCalls, c => c.Count == 1 && c[0].Name == "A-DETAIL" && c[0].Action == BaseAction.Hide);
            Assert.Contains(fake.Calls, c => c == "Close:False");   // 降级路径仍关文档
            Assert.Contains(fake.Calls, c => c == "Dispose");
        }
        finally { File.Delete(arch); }
    }

    // 判别力：已删层消歧分支——批量路径已把该层真删（Apply 后 Layers 移除）→逐层重做该层 Drop/Hide
    // 双失败→查 ReadBaseLayers 证实层已消失→continue 静默跳过：Bound=true 且 Warnings 空（不误报
    // drop degraded），其余层动作照常。消歧若被删（误报 Warnings 或整体失败）→此用例红。
    [Fact]
    public void TryBind_DropLayerAlreadyGoneAfterBatch_SkipsSilentlyWithoutWarning()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        try
        {
            // RemoveLayerOnApply=批量 Apply 即真删该层；ThrowOnLayer=该层重做（Drop 与 Hide）因“层已不存在”双抛。
            var fake = new FakeRuntime
            {
                RemoveLayerOnApply = "A-DETAIL",
                ThrowOnLayer = "A-DETAIL",
                ThrowMessage = "图层不存在",
            };
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.True(r.Bound);                 // 不得整体降级引用式（消歧误判为失败→此断言红）
            Assert.Null(r.DegradedReason);
            Assert.Empty(r.Warnings);            // 静默跳过，不误报 drop degraded
            // 消歧确经查证：首读 + 双失败后 ReadBaseLayers 证实层消失，恰 2 次 Read
            Assert.Equal(2, fake.Calls.Count(c => c == "Read"));
            // 该层重做双失败前序动作确已发生（Drop 尝试 + Hide 重试均逐层发出）
            Assert.Contains(fake.ApplyCalls, c => c.Count == 1 && c[0].Name == "A-DETAIL" && c[0].Action == BaseAction.Drop);
            Assert.Contains(fake.ApplyCalls, c => c.Count == 1 && c[0].Name == "A-DETAIL" && c[0].Action == BaseAction.Hide);
            // 其余层动作照常（逐层重做路径：Gray/Hide 单层调用均发出，不受该层静默跳过影响）
            Assert.Contains(fake.ApplyCalls, c => c.Count == 1 && c[0].Name == "A-WALL" && c[0].Action == BaseAction.Gray);
            Assert.Contains(fake.ApplyCalls, c => c.Count == 1 && c[0].Name == "A-ANNO-TEXT" && c[0].Action == BaseAction.Hide);
            Assert.Contains(fake.Calls, c => c == "SaveAs");
            Assert.Contains(fake.Calls, c => c == "Close:False");
        }
        finally { File.Delete(arch); }
    }
}
