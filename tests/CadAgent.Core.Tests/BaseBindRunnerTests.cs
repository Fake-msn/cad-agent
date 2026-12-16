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
        public IReadOnlyList<BaseLayerState> Layers = new[]
        {
            new BaseLayerState("A-WALL", 2, true, false, true),
            new BaseLayerState("A-ANNO-TEXT", 3, true, false, true),
            new BaseLayerState("A-DETAIL", 5, true, false, true),
        };
        public IReadOnlyList<BaseLayerState> ReadBaseLayers() { Calls.Add("Read"); return Layers; }
        public void ApplyBaseLayerEdits(IReadOnlyList<BaseLayerEdit> edits)
        { Calls.Add("Apply"); Applied = edits.ToList(); if (ApplyThrows is not null) throw ApplyThrows; }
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
}
