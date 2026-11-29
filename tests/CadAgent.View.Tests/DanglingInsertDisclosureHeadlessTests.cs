using ACadSharp;
using ACadSharp.Entities;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.View.ViewModels;
using CSMath;

namespace CadAgent.View.Tests;

/// <summary>
/// 项3b Task 8 披露：悬空块引用占位保留的视图状态栏注记。
/// B 类（null 块 Insert 被 DxfWriter 静默弃写）经占位保留修复后，会话暴露
/// <see cref="DrawingSession.DanglingInsertCount"/>；MainWindow 状态栏在 N&gt;0 时追加
/// 「悬空块引用 N 个已占位保留」，N=0 时状态栏逐字不变（行为零变化钉住）。
/// 夹具用 Data.Tests 的悬空 INSERT 合成 DXF（与语料 B 类同态：Block==null、句柄 9F5A1）。
/// </summary>
public class DanglingInsertDisclosureHeadlessTests
{
    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    private sealed class Fixture : IDisposable
    {
        public string ProjectDir { get; }
        public string DxfPath { get; }

        public Fixture(bool dangling)
        {
            ProjectDir = Path.Combine(Path.GetTempPath(),
                "cadagent-dangling-disclose-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(ProjectDir);
            var doc = new CadDocument();
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
            string tmp = dangling
                ? NullBlockInsertPlaceholderTests.WriteTempDxfWithDanglingInsert(doc,
                    handleHex: "9F5A1", layer: "DIM", x: 123.5, y: -45.25, degrees: 0, sx: 1, sy: 1, sz: 1)
                : DxfFixture.WriteTempDxf(doc);
            DxfPath = Path.Combine(ProjectDir, "draw.dxf");
            File.Move(tmp, DxfPath);
        }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(ProjectDir)) Directory.Delete(ProjectDir, true);
        }
    }

    [AvaloniaFact]
    public void DanglingInsert_N1_StatusBarShowsPlaceholderDisclosure()
    {
        using var f = new Fixture(dangling: true);
        var vm = new MainViewModel(f.DxfPath, f.ProjectDir);
        Assert.Equal(1, vm.Session.DanglingInsertCount); // Load(.dxf) 即扫描披露（不物化不改文档）
        var window = new MainWindow(vm, new FixedIdentity(new OperatorIdentity("tester", Role.Draw)));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.NotNull(window.Status);
            Assert.Contains("悬空块引用 1 个已占位保留", window.Status!.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void NoDanglingInsert_StatusBarUnchanged()
    {
        using var f = new Fixture(dangling: false);
        var vm = new MainViewModel(f.DxfPath, f.ProjectDir);
        Assert.Equal(0, vm.Session.DanglingInsertCount);
        var window = new MainWindow(vm, new FixedIdentity(new OperatorIdentity("tester", Role.Draw)));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.NotNull(window.Status);
            Assert.DoesNotContain("悬空块引用", window.Status!.Text); // N=0 → 披露隐藏，零行为变化
        }
        finally { window.Close(); }
    }
}
