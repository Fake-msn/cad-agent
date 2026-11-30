using System.Text;
using CadAgent.Acceptance;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 1 && args[0] == "--help")
{
    Console.Out.WriteLine("CadAgent.Acceptance - 开发期验收 CLI");
    Console.Out.WriteLine();
    Console.Out.WriteLine("用法：");
    Console.Out.WriteLine("  CadAgent.Acceptance --help");
    Console.Out.WriteLine();
    Console.Out.WriteLine("当前仅提供 CLI 骨架；验收 profile 路由将在后续任务接入。");
    return AcceptanceExitCodes.Success;
}

Console.Error.WriteLine("非法参数。使用 --help 查看用法。");
return AcceptanceExitCodes.Invalid;
