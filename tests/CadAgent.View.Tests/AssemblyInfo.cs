using Xunit;

// ACadSharp 的 DXF reader/writer 共享进程级静态表模板；View.Tests 的渲染、编辑与幅面用例
// 会并发打开/写出夹具，故程序集级串行是最终隔离边界。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
