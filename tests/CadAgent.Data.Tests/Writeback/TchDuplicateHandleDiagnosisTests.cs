using System.Text;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// G3-6：重复句柄 <c>Material</c> 根因诊断通道（零行为变更）。
/// 判据：写崩仍必须 fail-closed 且不产出目标文件（既有断言不得放宽）；
/// 同时 <see cref="TchWritebackOutcome.Notes"/> 必须给出可区分两类根因的条目——
/// (a) 读侧出现 <c>Repeated handle found</c>（文件本身重复）；(b) 读侧无该告警但写侧同句柄被入队/注册 ≥2 次。
/// 证据写入 outputs/tch-writeback-acceptance/gate0/dup-handle-diagnosis-{key}.txt（gitignored）。
/// </summary>
public class TchDuplicateHandleDiagnosisTests
{
	private readonly ITestOutputHelper _output;

	public TchDuplicateHandleDiagnosisTests(ITestOutputHelper output)
	{
		this._output = output;
	}

	private static string TempCopy(string src)
	{
		string dst = Path.Combine(Path.GetTempPath(), $"tch-dup-src-{Guid.NewGuid():N}.dwg");
		File.Copy(src, dst);
		return dst;
	}

	private static string TempPath()
	{
		return Path.Combine(Path.GetTempPath(), $"tch-dup-out-{Guid.NewGuid():N}.dwg");
	}

	private static void FlushEvidence(string key, string content)
	{
		string dir = Path.Combine(TarchGolden.RepoRoot(), "outputs", "tch-writeback-acceptance", "gate0");
		Directory.CreateDirectory(dir);
		File.WriteAllText(Path.Combine(dir, $"dup-handle-diagnosis-{key}.txt"), content, Encoding.UTF8);
	}

	private static string? Specimen(string key) => key switch
	{
		"elec01" => TarchSpecimens.ElecTdbe01(),
		"elec02" => TarchSpecimens.ElecTdbe02(),
		_ => null,
	};

	/// <summary>
	/// 标本级负向用例（隔离分支）：两个电气标本整文件重写必须仍 fail-closed、不产出目标文件；
	/// Reason 必须命中「写中重复句柄闸」——证明它确实走到写侧重复点，而不是被更早的
	/// 写前闸 / 类号闸 / 交付闸先拒掉（那些闸的 Reason 前缀不同，逐一断言不出现）。
	/// 同时 Notes 必须给出唯一的根因归类（根因(a) 或 根因(b)），并带十六进制句柄与来源信息。
	/// </summary>
	[SkippableTheory]
	[InlineData("elec01")]
	[InlineData("elec02")]
	public void Specimen_DuplicateHandle_FailsClosed_And_CarriesRootCauseDiagnosis(string key)
	{
		string? src = Specimen(key);
		Skip.If(src is null, $"标本不在场: {key}");

		string tmpSrc = TempCopy(src!), tmpOut = TempPath();
		try
		{
			TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);

			var sb = new StringBuilder();
			sb.AppendLine($"G3-6 duplicate-handle diagnosis {key}: specimen={src}");
			sb.AppendLine($"  ok={outcome.Ok} expected={outcome.TchExpected} written={outcome.TchWritten}");
			sb.AppendLine($"  reason={outcome.Reason}");
			sb.AppendLine($"  notes={outcome.Notes.Count}");
			foreach (string note in outcome.Notes)
			{
				sb.AppendLine($"    note: {note}");
			}

			FlushEvidence(key, sb.ToString());
			this._output.WriteLine(sb.ToString());

			// —— 行为零变更：写崩仍 fail-closed，且不产出任何目标文件 ——
			Assert.False(outcome.Ok, "写侧重复句柄必须 fail-closed");
			Assert.False(File.Exists(tmpOut), "fail-closed 不得留下半成品输出文件");

			// —— 隔离分支：必须是写中重复句柄闸拒的，不是更早的闸 ——
			Assert.Contains("写侧对象队列出现重复句柄", outcome.Reason!, StringComparison.Ordinal);
			Assert.DoesNotContain("写前闸失败", outcome.Reason!, StringComparison.Ordinal);
			Assert.DoesNotContain("交付被阻断", outcome.Reason!, StringComparison.Ordinal);
			Assert.DoesNotContain("门禁①②失败", outcome.Reason!, StringComparison.Ordinal);

			// —— 诊断通道：本次写崩句柄必须有且仅有一条根因条目，且归入 (a) 或 (b) ——
			Assert.NotEmpty(outcome.Notes);
			List<string> rootNotes = outcome.Notes
				.Where(n => n.StartsWith("根因", StringComparison.Ordinal))
				.ToList();
			Assert.Single(rootNotes);
			Assert.True(
				rootNotes[0].StartsWith("根因(a)", StringComparison.Ordinal)
					|| rootNotes[0].StartsWith("根因(b)", StringComparison.Ordinal),
				$"根因必须归入 (a) 或 (b)，实际：{rootNotes[0]}");

			// 根因条目必须带十六进制句柄与来源信息（不得只写「重复句柄」）
			Assert.Contains("0x", rootNotes[0], StringComparison.Ordinal);
			Assert.Contains("来源", rootNotes[0], StringComparison.Ordinal);
		}
		finally
		{
			File.Delete(tmpSrc);
			if (File.Exists(tmpOut))
			{
				File.Delete(tmpOut);
			}
		}
	}

	// —— 纯函数级分类（合成输入，不依赖标本）——
	// 读侧告警原文口径 = ACadSharp CadDocumentBuilder.addToMap：$"Repeated handle found {handle}."（十进制句柄）
	// 写侧通知口径 = DwgObjectWriter 补丁：
	//   "TCH-DUP-ENQUEUE handle=0x{hex} type={fullName} first={src} again={src} count={n}"
	//   "TCH-DUP-REGISTER handle=0x{hex} type={fullName} first={src} count={n}"

	private const string ReadDup358 = "Repeated handle found 358.";
	private const string WriteEnqueue358 =
		"TCH-DUP-ENQUEUE handle=0x166 type=ACadSharp.Objects.Material first=root-dictionary again=dictionary-entries count=2";
	private const string WriteRegister358 =
		"TCH-DUP-REGISTER handle=0x166 type=ACadSharp.Objects.Material first=root-dictionary count=2";

	/// <summary>读侧出现 <c>Repeated handle found</c> → 归类 (a) 文件本身重复，带十六进制句柄与来源。</summary>
	[Fact]
	public void Diagnose_ReaderReportedRepeatedHandle_YieldsRootCauseA()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			new[] { ReadDup358 }, Array.Empty<string>(), 358);

		string root = Assert.Single(notes.Where(n => n.StartsWith("根因", StringComparison.Ordinal)));
		Assert.StartsWith("根因(a)", root, StringComparison.Ordinal);
		Assert.Contains("文件本身含重复句柄", root, StringComparison.Ordinal);
		Assert.Contains("0x166", root, StringComparison.Ordinal);
		Assert.Contains("来源=读侧", root, StringComparison.Ordinal);
	}

	/// <summary>读侧无告警、写侧同句柄入队/注册 ≥2 次 → 归类 (b) 写侧多路径入队，带类型全名与两次来源。</summary>
	[Fact]
	public void Diagnose_NoReaderWarning_ButWriteSideEnqueuedTwice_YieldsRootCauseB()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			Array.Empty<string>(), new[] { WriteEnqueue358, WriteRegister358 }, 358);

		string root = Assert.Single(notes.Where(n => n.StartsWith("根因", StringComparison.Ordinal)));
		Assert.StartsWith("根因(b)", root, StringComparison.Ordinal);
		Assert.Contains("写侧多路径入队", root, StringComparison.Ordinal);
		Assert.Contains("读侧无该句柄的", root, StringComparison.Ordinal);
		Assert.Contains("0x166", root, StringComparison.Ordinal);
		Assert.Contains("ACadSharp.Objects.Material", root, StringComparison.Ordinal);
		Assert.Contains("首次来源=root-dictionary", root, StringComparison.Ordinal);
		Assert.Contains("再次来源=dictionary-entries", root, StringComparison.Ordinal);
		Assert.Contains("来源=写侧", root, StringComparison.Ordinal);
	}

	/// <summary>判别力：同样句柄下两类输入产出的根因前缀必须不同（不得两处都只写「重复句柄」）。</summary>
	[Fact]
	public void Diagnose_TwoRootCauses_AreDistinguishable()
	{
		IReadOnlyList<string> fromReader = TchWritebackService.diagnoseDuplicateHandle(
			new[] { ReadDup358 }, Array.Empty<string>(), 358);
		IReadOnlyList<string> fromWriter = TchWritebackService.diagnoseDuplicateHandle(
			Array.Empty<string>(), new[] { WriteEnqueue358 }, 358);

		Assert.StartsWith("根因(a)", fromReader[0], StringComparison.Ordinal);
		Assert.StartsWith("根因(b)", fromWriter[0], StringComparison.Ordinal);
		Assert.NotEqual(fromReader[0], fromWriter[0]);
	}

	/// <summary>两侧都无证据 → 必须显式「未判定」，不得冒充 (a)/(b)，也不得静默无 Notes。</summary>
	[Fact]
	public void Diagnose_NoEvidenceOnEitherSide_YieldsUndetermined()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			Array.Empty<string>(), Array.Empty<string>(), 358);

		string root = Assert.Single(notes.Where(n => n.StartsWith("根因", StringComparison.Ordinal)));
		Assert.StartsWith("根因未判定", root, StringComparison.Ordinal);
		Assert.DoesNotContain("根因(a)", root, StringComparison.Ordinal);
		Assert.DoesNotContain("根因(b)", root, StringComparison.Ordinal);
		Assert.Contains("0x166", root, StringComparison.Ordinal);
	}

	/// <summary>读侧告警属于别句柄时，不得把本次写崩句柄误判成 (a)：它仍按 (b) 归类，别句柄只作旁证。</summary>
	[Fact]
	public void Diagnose_ReaderWarningForAnotherHandle_DoesNotMisclassifyFailingHandle()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			new[] { "Repeated handle found 200." }, new[] { WriteEnqueue358 }, 358);

		string root = Assert.Single(notes.Where(n => n.StartsWith("根因", StringComparison.Ordinal)));
		Assert.StartsWith("根因(b)", root, StringComparison.Ordinal);
		Assert.Contains(notes, n => n.StartsWith("旁证(a)", StringComparison.Ordinal) && n.Contains("0xC8", StringComparison.Ordinal));
	}

	/// <summary>入队与注册通知同句柄时合并为一条（计数取大、来源取首次/再次），不得产出两条互相矛盾的根因。</summary>
	[Fact]
	public void Diagnose_EnqueueAndRegisterForSameHandle_MergeIntoSingleRootCause()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			Array.Empty<string>(), new[] { WriteEnqueue358, WriteRegister358 }, 358);

		Assert.Single(notes.Where(n => n.StartsWith("根因(", StringComparison.Ordinal)));
	}
}
