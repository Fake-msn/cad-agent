using System.Text;
using System.Text.RegularExpressions;
using ACadSharp.IO;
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
	// 读侧降级关联口径 = CadDocumentBuilder 补丁（createMissingHandles）：
	//   "TCH-READ-DEGRADED duplicate=0x{原句柄} new=0x{重分配句柄} type={fullName}"
	//   —— 真实管线里被降级对象的句柄被清零后重新分配，**写崩句柄 ≠ 告警句柄**；
	//      只有靠这条关联才能把写崩句柄归因到「文件本身重复句柄」(a)。
	// 写侧通知口径 = DwgObjectWriter 补丁：
	//   "TCH-DUP-ENQUEUE handle=0x{hex} type={fullName} first={src} again={src} count={n}"
	//   "TCH-DUP-REGISTER handle=0x{hex} type={fullName} first={src} count={n}"

	private const string ReadDup358 = "Repeated handle found 358.";
	private const string ReadDegraded358To501 =
		"TCH-READ-DEGRADED duplicate=0x166 new=0x1F5 type=ACadSharp.Objects.Material";
	private const string WriteEnqueue358 =
		"TCH-DUP-ENQUEUE handle=0x166 type=ACadSharp.Objects.Material first=root-dictionary again=dictionary-entries count=2";
	private const string WriteRegister358 =
		"TCH-DUP-REGISTER handle=0x166 type=ACadSharp.Objects.Material first=root-dictionary count=2";
	private const string WriteEnqueue501 =
		"TCH-DUP-ENQUEUE handle=0x1F5 type=ACadSharp.Objects.Material first=writeDictionary(owner=0x15D) again=writeDictionary(owner=0x118C5) count=2";

	private static string RootNote(IReadOnlyList<string> notes)
		=> Assert.Single(notes.Where(n => n.StartsWith("根因", StringComparison.Ordinal)));

	/// <summary>
	/// (a) 真实可达：读侧告警句柄（358/0x166）≠ 写崩句柄（501/0x1F5 = 读侧降级后重新分配的句柄）。
	/// 这才是真实管线在「文件本身重复句柄」时能产生的输入组合；
	/// 「写崩句柄 == 告警句柄」在真实管线里不可产生（被降级对象的句柄必被清零重分配），不得再用来证明 (a)。
	/// </summary>
	[Fact]
	public void Diagnose_ReaderDegradedReplacementHandle_YieldsRootCauseA()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			new[] { ReadDup358, ReadDegraded358To501 }, Array.Empty<string>(), 501);

		string root = RootNote(notes);
		Assert.StartsWith("根因(a)", root, StringComparison.Ordinal);
		Assert.Contains("文件本身含重复句柄", root, StringComparison.Ordinal);
		Assert.Contains("0x166", root, StringComparison.Ordinal); // 读侧告警句柄（被降级对象原句柄）
		Assert.Contains("0x1F5", root, StringComparison.Ordinal); // 读侧重分配句柄 = 本次写崩句柄
		Assert.Contains("来源=读侧", root, StringComparison.Ordinal);
	}

	/// <summary>
	/// 写崩句柄 == 读侧告警句柄、但没有降级关联：该句柄在真实管线里是**未被降级的幸存对象**，
	/// 读侧告警不足以把写崩归因于文件重复 → 必须保留「根因未判定」第三态（不得硬判 (a)），
	/// 同时读侧证据不得静默丢弃（须在条目里披露）。
	/// </summary>
	[Fact]
	public void Diagnose_ReadWarningOnFailingHandle_WithoutDegradationCorrelation_IsUndetermined()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			new[] { ReadDup358 }, Array.Empty<string>(), 358);

		string root = RootNote(notes);
		Assert.StartsWith("根因未判定", root, StringComparison.Ordinal);
		Assert.DoesNotContain("根因(a)", root, StringComparison.Ordinal);
		Assert.DoesNotContain("根因(b)", root, StringComparison.Ordinal);
		Assert.Contains("0x166", root, StringComparison.Ordinal);
		Assert.Contains("Repeated handle found 358", root, StringComparison.Ordinal);
		Assert.Contains("来源=读侧", root, StringComparison.Ordinal);
	}

	/// <summary>同句柄读侧降级证据 + 写侧重复入队证据并存 → 两侧都必须进 Notes（不得静默丢弃写侧）。</summary>
	[Fact]
	public void Diagnose_SameHandleReadDegradedAndWriteEvidence_ShowsBothSides()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			new[] { ReadDup358, ReadDegraded358To501 }, new[] { WriteEnqueue501 }, 501);

		string root = RootNote(notes);
		Assert.StartsWith("根因(a)", root, StringComparison.Ordinal);
		Assert.Contains("来源=读侧", root, StringComparison.Ordinal);
		Assert.Contains("同句柄写侧证据", root, StringComparison.Ordinal);
		Assert.Contains("来源=写侧", root, StringComparison.Ordinal);
		Assert.Contains("首次来源=writeDictionary(owner=0x15D)", root, StringComparison.Ordinal);
		Assert.Contains("再次来源=writeDictionary(owner=0x118C5)", root, StringComparison.Ordinal);
	}

	/// <summary>同句柄读侧告警（幸存对象）+ 写侧重复入队证据并存 → 两侧都必须进 Notes（不得静默丢弃读侧）。</summary>
	[Fact]
	public void Diagnose_SameHandleReadWarningAndWriteEvidence_ShowsBothSides()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			new[] { ReadDup358 }, new[] { WriteEnqueue358, WriteRegister358 }, 358);

		string root = RootNote(notes);
		Assert.StartsWith("根因(b)", root, StringComparison.Ordinal);
		Assert.Contains("来源=写侧", root, StringComparison.Ordinal);
		Assert.Contains("同句柄读侧证据", root, StringComparison.Ordinal);
		Assert.Contains("Repeated handle found 358", root, StringComparison.Ordinal);
		Assert.Contains("来源=读侧", root, StringComparison.Ordinal);
	}

	/// <summary>读侧无告警、写侧同句柄入队/注册 ≥2 次 → 归类 (b) 写侧多路径入队，带类型全名与两次来源。</summary>
	[Fact]
	public void Diagnose_NoReaderWarning_ButWriteSideEnqueuedTwice_YieldsRootCauseB()
	{
		IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
			Array.Empty<string>(), new[] { WriteEnqueue358, WriteRegister358 }, 358);

		string root = RootNote(notes);
		Assert.StartsWith("根因(b)", root, StringComparison.Ordinal);
		Assert.Contains("写侧多路径入队", root, StringComparison.Ordinal);
		Assert.Contains("读侧无该句柄的", root, StringComparison.Ordinal);
		Assert.Contains("0x166", root, StringComparison.Ordinal);
		Assert.Contains("ACadSharp.Objects.Material", root, StringComparison.Ordinal);
		Assert.Contains("首次来源=root-dictionary", root, StringComparison.Ordinal);
		Assert.Contains("再次来源=dictionary-entries", root, StringComparison.Ordinal);
		Assert.Contains("来源=写侧", root, StringComparison.Ordinal);
	}

	/// <summary>判别力：两类真实可产生的输入产出的根因前缀必须不同（不得两处都只写「重复句柄」）。</summary>
	[Fact]
	public void Diagnose_TwoRootCauses_AreDistinguishable()
	{
		IReadOnlyList<string> fromReader = TchWritebackService.diagnoseDuplicateHandle(
			new[] { ReadDup358, ReadDegraded358To501 }, Array.Empty<string>(), 501);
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

		string root = RootNote(notes);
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

		string root = RootNote(notes);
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

	// —— 外层兜底 catch 是否挂诊断的门（I3：正负两分支都必须钉住）——

	/// <summary>
	/// 门必须同时满足：① 异常消息本身点名重复句柄 ② 读侧或写侧确有重复证据。
	/// 只看「有证据」会把与重复句柄无关的后续异常误挂根因（误归因）；
	/// 只看「消息点名」则会在无证据时凭空产 Notes。
	/// </summary>
	[Fact]
	public void ShouldAttachDuplicateDiagnosis_PinsBothBranches()
	{
		// 正：写侧证据 + 原始字节直通守卫的重复句柄消息 → 挂
		Assert.True(TchWritebackService.shouldAttachDuplicateDiagnosis(
			Array.Empty<string>(), new[] { WriteEnqueue358 },
			"duplicate handle 358 during raw writeback"));
		// 正：读侧证据 + 重复键消息（RawObjectWriteback.Add 同句柄重复）→ 挂
		Assert.True(TchWritebackService.shouldAttachDuplicateDiagnosis(
			new[] { ReadDup358, ReadDegraded358To501 }, Array.Empty<string>(),
			"An item with the same key has already been added. Key: 501"));
		// 负：无关异常（即使此前已捕获写侧重复证据）→ 不挂（不得把无关异常误归因）
		Assert.False(TchWritebackService.shouldAttachDuplicateDiagnosis(
			Array.Empty<string>(), new[] { WriteEnqueue358 },
			"Access to the path 'C:\\out.dwg' is denied."));
		// 负：消息点名重复句柄但两侧均无证据 → 不挂（不得凭空产 Notes）
		Assert.False(TchWritebackService.shouldAttachDuplicateDiagnosis(
			Array.Empty<string>(), Array.Empty<string>(),
			"duplicate handle 358 during raw writeback"));
	}

	// —— 读侧补丁端到端（真实读侧代码 + 真实文件形态）——

	private static string? WorkingDxf()
	{
		string p = Path.Combine(
			TarchGolden.RepoRoot(), "outputs", "specimens", "elec-tdbe", "elec-tdbe-01.dwg.working.dxf");
		return File.Exists(p) ? p : null;
	}

	/// <summary>
	/// 把 DXF OBJECTS 段最后一个对象的句柄改成倒数第二个对象的句柄 → 造出**文件本身重复句柄**（根因 (a) 的真实文件形态）。
	/// 只改句柄定义，不改任何引用（引用悬空只产生告警，不影响我们要观察的读侧降级行为）。
	/// </summary>
	private static (string Path, string DuplicatedHandle) MakeDuplicateHandleDxf(string src)
	{
		string[] lines = File.ReadAllLines(src);

		int section = Array.FindIndex(lines, l => string.Equals(l.Trim(), "OBJECTS", StringComparison.OrdinalIgnoreCase));
		Assert.True(section >= 0, "DXF 无 OBJECTS 段");
		int end = Array.FindIndex(lines, section + 1, l => string.Equals(l.Trim(), "ENDSEC", StringComparison.OrdinalIgnoreCase));
		if (end < 0)
		{
			end = lines.Length;
		}

		// 对象定义起点：组码 "0" + 非数字类型名（排除 ENDSEC / 数值行）
		var starts = new List<int>();
		for (int i = section + 1; i < end - 1; i++)
		{
			if (lines[i].Trim() != "0")
			{
				continue;
			}

			string type = lines[i + 1].Trim();
			if (type.Length == 0 || type == "ENDSEC" || char.IsDigit(type[0]))
			{
				continue;
			}

			starts.Add(i);
		}

		// 每个对象的句柄 = 起点后前 8 行内的第一个组码 "5"（DXF 对象头固定为 0/TYPE/5/handle/330/…）
		var handleValueIndexes = new List<int>();
		foreach (int start in starts)
		{
			for (int i = start + 2; i < Math.Min(start + 10, end - 1); i++)
			{
				if (lines[i].Trim() == "5" && lines[i + 1].Trim().Length > 0)
				{
					handleValueIndexes.Add(i + 1);
					break;
				}
			}
		}

		Assert.True(handleValueIndexes.Count >= 2, $"OBJECTS 段可定位句柄的对象不足 2 个（{handleValueIndexes.Count}）");
		int target = handleValueIndexes[^1];
		int source = handleValueIndexes[^2];
		string duplicated = lines[source].Trim();
		lines[target] = duplicated;

		string dst = Path.Combine(Path.GetTempPath(), $"tch-dup-dxf-{Guid.NewGuid():N}.dxf");
		File.WriteAllLines(dst, lines);
		return (dst, duplicated);
	}

	/// <summary>
	/// 读侧端到端：真实读侧代码（CadDocumentBuilder.addToMap + createMissingHandles）在重复句柄文件上
	/// 必须产出 ①「Repeated handle found {原句柄}」告警 ② 降级重分配关联通知（重分配句柄 ≠ 原句柄）；
	/// 再把**真实读侧产出的通知**喂进分类函数，证明 (a) 在真实管线可产生的输入下可达。
	/// </summary>
	[SkippableFact]
	public void Reader_DuplicateHandleFile_EmitsDegradedCorrelation_AndDiagnosisYieldsRootCauseA()
	{
		string? src = WorkingDxf();
		Skip.If(src is null, "标本导出的 working.dxf 不在场");

		(string patched, string duplicatedHex) = MakeDuplicateHandleDxf(src!);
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
					// 造出的重复句柄文件可能后续读崩；诊断证据（通知）在此之前已收集，判据不受影响
					this._output.WriteLine($"read threw after notifications: {ex.GetType().Name}");
				}
			}

			ulong duplicated = Convert.ToUInt64(duplicatedHex, 16);
			Assert.Contains(notifications, n => n.Contains($"Repeated handle found {duplicated}.", StringComparison.Ordinal));

			// 只认「原句柄 == 本次注入的重复句柄」的那条关联通知（文件本身若另有重复句柄也不干扰判据）
			Match? degraded = notifications
				.Select(n => Regex.Match(n, @"TCH-READ-DEGRADED duplicate=0x([0-9A-Fa-f]+) new=0x([0-9A-Fa-f]+)"))
				.FirstOrDefault(m => m.Success && Convert.ToUInt64(m.Groups[1].Value, 16) == duplicated);
			Assert.True(degraded is not null, $"读侧未产出降级关联通知；通知数={notifications.Count}");
			ulong newHandle = Convert.ToUInt64(degraded!.Groups[2].Value, 16);
			Assert.NotEqual(duplicated, newHandle);

			IReadOnlyList<string> notes = TchWritebackService.diagnoseDuplicateHandle(
				notifications, Array.Empty<string>(), newHandle);
			string root = RootNote(notes);
			Assert.StartsWith("根因(a)", root, StringComparison.Ordinal);
			Assert.Contains($"0x{newHandle:X}", root, StringComparison.Ordinal);
		}
		finally
		{
			File.Delete(patched);
		}
	}
}
