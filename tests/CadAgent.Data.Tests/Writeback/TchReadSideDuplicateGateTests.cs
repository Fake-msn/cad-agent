using ACadSharp.IO;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// G3-6 负向闸：读侧出现「Repeated handle found」/「TCH-READ-DEGRADED」（文件本身重复句柄）时，
/// 写回必须仍 fail-closed 且不产出目标文件——写侧按句柄去重不得放行文件本身重复句柄的场景。
/// </summary>
public class TchReadSideDuplicateGateTests
{
	private readonly ITestOutputHelper _output;

	public TchReadSideDuplicateGateTests(ITestOutputHelper output)
	{
		this._output = output;
	}

	// —— 负向：文件本身重复句柄仍必须 fail-closed（去重不得放行）——

	private const string ReadDup358 = "Repeated handle found 358.";
	private const string ReadDegraded =
		"TCH-READ-DEGRADED duplicate=0x166 new=0x1F5 type=ACadSharp.Objects.Material";

	/// <summary>读侧重复句柄闸（正负两分支）：无证据 → null（放行）；有读侧告警/降级关联 → fail-closed 且带诊断。</summary>
	[Fact]
	public void RejectOnReadSideDuplicates_PinsBothBranches()
	{
		Assert.Null(TchWritebackService.RejectOnReadSideDuplicates(Array.Empty<string>(), 7));
		Assert.Null(TchWritebackService.RejectOnReadSideDuplicates(
			new[] { "Object type not implemented X" }, 7));

		TchWritebackOutcome? byWarning = TchWritebackService.RejectOnReadSideDuplicates(new[] { ReadDup358 }, 7);
		Assert.NotNull(byWarning);
		Assert.False(byWarning!.Ok);
		Assert.Equal(0, byWarning.TchWritten);
		Assert.Equal(7, byWarning.TchExpected);
		Assert.Contains("文件本身重复句柄", byWarning.Reason!, StringComparison.Ordinal);
		Assert.NotEmpty(byWarning.Notes);

		TchWritebackOutcome? byDegraded = TchWritebackService.RejectOnReadSideDuplicates(new[] { ReadDegraded }, 7);
		Assert.NotNull(byDegraded);
		Assert.False(byDegraded!.Ok);
		Assert.Contains("文件本身重复句柄", byDegraded.Reason!, StringComparison.Ordinal);
	}

	/// <summary>
	/// 负向端到端（真实读侧 + 真实文件形态）：把 DXF OBJECTS 段最后一个对象的句柄改成倒数第二个的句柄，
	/// 真实读侧必须产出重复句柄告警/降级关联通知，且这些**真实通知**必须被读侧闸拒掉（Ok=false）。
	/// 隔离分支：Reason 必须是读侧重复句柄闸，不得是写前闸/类号闸/门禁。
	/// </summary>
	[SkippableFact]
	public void Reader_DuplicateHandleFile_IsRejectedByReadSideGate()
	{
		string? src = Path.Combine(
			TarchGolden.RepoRoot(), "outputs", "specimens", "elec-tdbe", "elec-tdbe-01.dwg.working.dxf");
		Skip.If(!File.Exists(src), "标本导出的 working.dxf 不在场");

		(string patched, _) = TchDuplicateHandleDiagnosisTests.MakeDuplicateHandleDxf(src!);
		try
		{
			var notifications = new List<string>();
			using (var reader = new DxfReader(patched))
			{
				reader.OnNotification += (_, e) => notifications.Add(e.Message ?? string.Empty);
				try
				{
					reader.Read();
				}
				catch (Exception ex)
				{
					this._output.WriteLine($"read threw after notifications: {ex.GetType().Name}");
				}
			}

			Assert.Contains(notifications, n => n.Contains("Repeated handle found", StringComparison.Ordinal));

			TchWritebackOutcome? rejected = TchWritebackService.RejectOnReadSideDuplicates(notifications, 3);
			Assert.NotNull(rejected);
			Assert.False(rejected!.Ok);
			Assert.Contains("文件本身重复句柄", rejected.Reason!, StringComparison.Ordinal);
			Assert.DoesNotContain("写前闸失败", rejected.Reason!, StringComparison.Ordinal);
			Assert.DoesNotContain("门禁①②失败", rejected.Reason!, StringComparison.Ordinal);
		}
		finally
		{
			File.Delete(patched);
		}
	}

	/// <summary>健康标本的读侧通知不得触发读侧闸（防止去重闸误伤正常文件）。</summary>
	[SkippableFact]
	public void Reader_HealthySpecimen_IsNotRejectedByReadSideGate()
	{
		string? src = TarchSpecimens.ElecTdbe01();
		Skip.If(src is null, "标本不在场");

		var notifications = new List<string>();
		using (var reader = new DwgReader(src!))
		{
			reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
			reader.OnNotification += (_, e) => notifications.Add(e.Message ?? string.Empty);
			reader.Read();
		}

		Assert.Null(TchWritebackService.RejectOnReadSideDuplicates(notifications, 1));
	}
}
