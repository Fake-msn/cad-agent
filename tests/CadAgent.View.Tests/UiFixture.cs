using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.Data.Tests;
using CadAgent.View.Services;
using CadAgent.View.ViewModels;
using CSMath;
using Xunit;

namespace CadAgent.View.Tests;

/// <summary>UI 壳类 headless 测试的共享夹具（镜像 MainWindowHeadlessTests 建窗法）。</summary>
internal sealed class UiFixture : IDisposable
{
    public string ProjectDir { get; }
    public string DxfPath { get; }
    public MainViewModel Vm { get; }
    public PlanPreviewViewModel PlanVm { get; }
    public ChatViewModel ChatVm { get; }
    public SemaphoreSlim Gate { get; }
    public MainWindow Window { get; }
    private readonly SqliteAuditStore _audit;

    public UiFixture(UiLayout initialLayout = UiLayout.Floating)
    {
        ProjectDir = Path.Combine(Path.GetTempPath(), "cadagent-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(ProjectDir, ".cadagent"));
        CadAgent.View.Services.UiLayoutStore.Save(ProjectDir, initialLayout);
        DxfPath = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Line
            { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) }));
        string auditDbPath = Path.Combine(ProjectDir, ".cadagent", "audit.db");
        using (var seed = new SqliteAuditStore(auditDbPath)) { }
        Vm = new MainViewModel(DxfPath, ProjectDir);
        try
        {
            // M-6：夹具 DXF 加载必须健康；否则后续断言只会以 NRE/错路径暴露，诊断差。
            Assert.Null(Vm.ErrorMessage);
        }
        catch
        {
            try { File.Delete(DxfPath); } catch { }
            try { Directory.Delete(ProjectDir, true); } catch { }
            throw;
        }
        _audit = new SqliteAuditStore(auditDbPath);
        Gate = new SemaphoreSlim(1, 1);
        var identity = new UiFixedIdentity(new OperatorIdentity("tester", Role.Draw));
        PlanVm = new PlanPreviewViewModel(Vm.Session, ProjectDir, _audit, identity,
            new RoleChecker(), Gate, new FakeLlmClient("""{"steps":[]}"""), UiLocalProfile());
        ChatVm = new ChatViewModel(Vm.Session, ProjectDir, Vm.SkillDirs, _audit, identity, PlanVm,
            clientOverride: new FakeLlmClient("""{"steps":[]}"""), profileOverride: UiLocalProfile());
        Window = new MainWindow(Vm, identity, Gate, PlanVm, chat: ChatVm);
        Window.Show();
        Dispatcher.UIThread.RunJobs();
    }

    private static ProviderProfile UiLocalProfile() => new(
        "local", "http://localhost:11434/v1", "fake-model",
        VisionCapable: false, DataPolicy.LocalOnly, new ProfileLimits());

    private sealed class UiFixedIdentity : IIdentityProvider
    {
        public UiFixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    public void Dispose()
    {
        try { Window.Close(); } catch { }
        try { _audit.Dispose(); } catch { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(ProjectDir, true); } catch { }
        try { File.Delete(DxfPath); } catch { }
    }
}
