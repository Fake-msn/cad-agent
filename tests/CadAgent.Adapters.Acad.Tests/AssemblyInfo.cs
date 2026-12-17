using Xunit;

// 本装配多个测试类共享同组全局静态缝（AcadAttach.ActiveObjectResolver/RotAttachByPid、
// AcadRuntime.StartupRetry* 等注入点）；并行交错会互相覆盖（OwnershipRetryWindowOverride
// 被他类改成 5s/50ms 即翻车有界断言），程序集级串行是最终隔离边界——与 Data/View/PerfBaseline 同款。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
