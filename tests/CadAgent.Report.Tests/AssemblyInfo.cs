using Xunit;

// 终审Minor收口：与其余测试程序集统一，程序集内禁用 xUnit 集合并行，消除并发争用面。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
