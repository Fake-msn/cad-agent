using Xunit;

// 性能基线测试同样经 DxfFixture 使用 ACadSharp 的进程级静态表模板；
// 程序集级串行避免并发 reader/writer 触发库级竞态。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
