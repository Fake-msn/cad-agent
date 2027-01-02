using System.Security.Cryptography;
using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 炸开链真机验收（spec §7.3）。守卫链与 BaseBindLiveTests.cs 同款（照抄其四道守卫与 Skip 原因写法：
/// 任何 Skip 必须写出**实际路径**——缺环境导致的 Skip 是预期行为，不是失败）。
/// 标本 local-only：环境变量 CADAGENT_ARCHINFO_SPECIMEN 指向原生 T8 建筑图副本。
/// </summary>
[Collection("AcadLive")]
[Trait("Category", "RequiresAutoCAD")]
public class ExplodePreprocessorLiveTests : IDisposable
{
    public ExplodePreprocessorLiveTests()
    {
        // T9 复审第二轮结构性守卫：真机类**显式**声明需要真实 COM 激活（Dispose 还原 fail-loud）。
        AcadRuntime.CreateComInstance = TestComActivationGuard.AllowRealComActivation();
        // T9 复审第三轮 Important-2：真机类同时显式声明「真实进程启动」与「真实探针求值」。
        AcadRuntime.ProcessLauncher = TestComActivationGuard.AllowRealProcessLaunch();
        TestComActivationGuard.AllowRealProbeActivation();
    }

    public void Dispose()
    {
        // T9 复审第二轮结构性守卫：还原 fail-loud 默认（不得把真实激活泄漏给后续单测）。
        TestComActivationGuard.RestoreFailLoudDefault();
        TestComActivationGuard.RestoreProcessLaunchFailLoudDefault();
        TestComActivationGuard.RestoreProbeFailLoudDefault();
    }

    [LiveLaneSkippableFact]
    public void ExplodeAll_OnT8Specimen_CompletesWithoutUnknownDialogs_AndKeepsOriginalUntouched()
    {
        // —— 四道守卫（照 BaseBindLiveTests）——
        // ⓪ 真机授权门：CADAGENT_RUNTIME=acad，先于探针（探针会 COM 激活 AutoCAD，非授权会话绝不拉起实例）。
        Skip.IfNot(Environment.GetEnvironmentVariable("CADAGENT_RUNTIME") == "acad",
            "未设 CADAGENT_RUNTIME=acad：真机授权门");
        // ① 标本存在（Skip 原因必须写出实际路径）。
        var specimen = Environment.GetEnvironmentVariable("CADAGENT_ARCHINFO_SPECIMEN");
        Skip.If(string.IsNullOrWhiteSpace(specimen) || !File.Exists(specimen),
            $"标本不存在（实际路径: {specimen ?? "<未设 CADAGENT_ARCHINFO_SPECIMEN>"}）");
        // ② AutoCAD 探针（BaseBindLiveTests 现成实现复制）：四态原因如实；外来实例由探针第四态守
        //    （激活前检出已有 acad 进程即 Skip，不并发激活/CUIX 竞态守卫）。
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);

        var work = Path.Combine(Path.GetTempPath(), $"archinfo-live-{Guid.NewGuid():N}.dwg");
        var exploded = Path.ChangeExtension(work, ".exploded.dwg");
        File.Copy(specimen!, work, overwrite: true);
        var shaBefore = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(specimen!)));

        try
        {
            using var runtime = new AcadRuntime();
            runtime.Open(work);
            var result = runtime.ExplodeAll(new ExplodeOptions(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(30)));
            Assert.True(result.Completed, $"炸开未完成: {result.FailureReason}");
            Assert.Empty(result.UnknownDialogs);
            runtime.SaveAs(exploded);
            runtime.Close(false);

            Assert.True(File.Exists(exploded));
            Assert.True(new FileInfo(exploded).Length > new FileInfo(work).Length, "炸开产物应大于副本（物化图元）");
            Assert.Equal(shaBefore, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(specimen!))));
        }
        finally
        {
            foreach (var p in new[] { work, exploded })
                if (File.Exists(p)) File.Delete(p);
        }
    }
}
