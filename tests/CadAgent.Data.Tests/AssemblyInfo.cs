using Xunit;

// ACadSharp 的 DXF reader/writer 共享进程级静态表模板；程序集级串行是最终隔离边界，
// 不依赖各测试类是否手工标注 AcadIoCollection。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
