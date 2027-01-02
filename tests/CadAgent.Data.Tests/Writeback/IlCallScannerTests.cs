using System.Reflection;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// <see cref="IlCallScanner"/> 的判别力用例：**未解析的 call 令牌不得被静默吞掉**。
/// 背景：解码器对 <c>Module.ResolveMethod</c> 抛 <see cref="ArgumentException"/> 的令牌若静默 <c>continue</c>，
/// <c>CallCount</c> 返回的 0 就无法区分「真的没调用」与「扫描器没看懂」——
/// <c>TchRoundTripGateObjectLayerTests</c> 里 <c>Assert.Equal(0, inlined)</c> 会在令牌不可解析时**空转通过**（假绿）。
/// </summary>
public class IlCallScannerTests
{
	private static MethodInfo WriteMethod() => Assert.Single(typeof(TchWritebackService)
		.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
		.Where(m => m.Name == "Write"));

	/// <summary>令牌不可解析时必须 fail-loud（抛异常），不得静默返回 0。</summary>
	[Fact]
	public void CallCount_UnresolvableCallTokens_FailsLoudInsteadOfSilentlyReportingZero()
	{
		MethodInfo write = WriteMethod();

		IlCallScanner.Scan scan = IlCallScanner.DecodeCalls(
			write, _ => throw new ArgumentException("probe-unresolvable"));

		Assert.NotEmpty(scan.UnresolvedTokens);
		Assert.Throws<InvalidOperationException>(() => IlCallScanner.CallCount(
			scan, typeof(TchRoundTripGate).FullName!, nameof(TchRoundTripGate.EvaluateDocuments)));
	}

	/// <summary>健康方法（当前 <c>TchWritebackService.Write</c>）必须 0 处未解析令牌，否则接缝断言不可信。</summary>
	[Fact]
	public void DecodeCalls_HealthyWriteMethod_HasNoUnresolvedTokens()
	{
		IlCallScanner.Scan scan = IlCallScanner.DecodeCalls(WriteMethod());

		Assert.Empty(scan.UnresolvedTokens);
		Assert.NotEmpty(scan.Calls);
	}
}
