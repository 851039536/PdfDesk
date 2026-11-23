using Xunit;

// PDFium 是原生库：多个测试类并行时会同时打开/关闭文档、并发跑渲染线程，
// 偶发在 testhost 退出阶段原生崩溃。串行执行让集成测试稳定可复现。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
