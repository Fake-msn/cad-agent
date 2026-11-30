using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>
/// ACadSharp 的 DXF reader/writer 使用进程级静态表模板；同一进程并发读写会在
/// DxfTablesSectionReader 内触发偶发 NullReferenceException（sln 并行实测，隔离全绿）。
/// 本集合禁用并行：ACadSharp IO 用例独占执行阶段，避免把库级静态竞态误判为业务失败。
/// 最终隔离边界是 AssemblyInfo 的程序集级 DisableTestParallelization；本集合保留作显式语义标注。
/// </summary>
[CollectionDefinition("ACadSharp IO", DisableParallelization = true)]
public sealed class AcadIoCollection;
