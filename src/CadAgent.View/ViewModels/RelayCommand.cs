using System.Windows.Input;

namespace CadAgent.View.ViewModels;

/// <summary>
/// 最小 ICommand 实现（切片#2 T9 房间候选面板命令）。仓库此前没有命令封装（View 面板一律
/// 用 Click 事件），本类只为使面板 VM 可 headless 单测而引入；<see cref="CanExecute"/> 恒 true，
/// 拒绝语义一律走状态文案（按钮不静默失效——禁用态会让「为什么点不动」无从解释）。
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;

    public RelayCommand(Action<object?> execute) =>
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));

    /// <summary>恒定可用 → 无外部触发点（空实现，避免 WPF/Avalonia 侧泄漏订阅）。</summary>
    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => _execute(parameter);
}
