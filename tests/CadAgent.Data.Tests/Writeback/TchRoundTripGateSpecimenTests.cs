using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写回 P1 Task 5：往返保真门禁①② 在真实标本上的断言。
/// 判据：
/// - 载荷级：TchRoundTripGate.Evaluate(源载荷, 输出载荷, 空计划) → Passed；
///   门禁非空洞（篡改输出字节 → unmodified-changed；缺句柄 → missing）。
/// - 文档级（R-G0-d）：非 TCH 实体类型直方图 / 句柄集合强等；文本值 AC1027 强等、AC1018 只记录不判失败。
/// - 服务：门禁接入 TchWritebackService（identity 产出必须过门禁）；
///   非法/非空计划 fail-closed → Ok=false 且不产出输出文件。
/// 暂存输出全部走 Path.GetTempPath()；标本目录只读，不落任何文件。
/// </summary>
public class TchRoundTripGateSpecimenTests
{
	private readonly ITestOutputHelper _output;

	public TchRoundTripGateSpecimenTests(ITestOutputHelper output)
	{
		this._output = output;
	}

	private static string TempCopy(string src)
	{
		string dst = Path.Combine(Path.GetTempPath(), $"tch-gate-src-{Guid.NewGuid():N}.dwg");
		File.Copy(src, dst);
		return dst;
	}

	private static string TempPath()
	{
		return Path.Combine(Path.GetTempPath(), $"tch-gate-out-{Guid.NewGuid():N}.dwg");
	}

	private static (CadDocument Doc, IReadOnlyList<TchRawPayload> Payloads) ReadAll(string path)
	{
		using var reader = new DwgReader(path);
		reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
		CadDocument doc = reader.Read();
		// 读完即拷贝载荷列表（reader 释放后 Items 仍在但避免悬空引用语义）
		return (doc, reader.TchPayloads.Items.ToList());
	}

	/// <summary>
	/// s1（AC1027）真实标本：identity 产出 → 载荷门禁 Passed + 文档级门禁 Passed（文本值强等）。
	/// </summary>
	[SkippableFact]
	public void Gate_Ac1027Specimen_IdentityOutputPassesPayloadAndDocumentGate()
	{
		string? src = TarchSpecimens.ArchS1();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath();
		try
		{
			TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
			Assert.True(outcome.Ok, outcome.Reason);
			Assert.True(File.Exists(tmpOut));

			var (srcDoc, srcPayloads) = ReadAll(tmpSrc);
			var (outDoc, outPayloads) = ReadAll(tmpOut);
			Assert.Equal(ACadVersion.AC1027, srcDoc.Header.Version);

			TchGateResult payloadGate = TchRoundTripGate.Evaluate(
				srcPayloads, outPayloads, Array.Empty<TchWritebackPlan>());
			this._output.WriteLine($"payload gate: before={srcPayloads.Count} after={outPayloads.Count} passed={payloadGate.Passed} failures={payloadGate.Failures.Count}");
			Assert.True(payloadGate.Passed, string.Join("; ", payloadGate.Failures.Take(5)));
			Assert.Empty(payloadGate.Failures);

			TchDocumentSnapshot srcSnap = TchRoundTripGate.Snapshot(srcDoc);
			TchDocumentSnapshot outSnap = TchRoundTripGate.Snapshot(outDoc);
			this._output.WriteLine($"src snapshot: hist={srcSnap.TypeHistogram.Count} types, handles={srcSnap.Handles.Count}, texts={srcSnap.TextValues.Count}");
			this._output.WriteLine($"out snapshot: hist={outSnap.TypeHistogram.Count} types, handles={outSnap.Handles.Count}, texts={outSnap.TextValues.Count}");
			Assert.NotEmpty(srcSnap.Handles);

			// 对象层对账：视觉样式走原始字节直通、尺寸关联走写侧写出，均不得再丢；
			// 不给任何豁免即须全等（登记放行机制在无丢失时不应被触发）。
			Assert.Empty(outcome.Dropped);
			TchGateResult strictGate = TchRoundTripGate.EvaluateDocuments(srcSnap, outSnap);
			this._output.WriteLine($"strict doc gate: passed={strictGate.Passed} failures={strictGate.Failures.Count}");
			Assert.True(strictGate.Passed, string.Join("; ", strictGate.Failures.Take(5)));
			Assert.Empty(strictGate.Failures);

			// 门禁② 豁免按句柄级（G3-2）：豁免参数取自生产助手（类型豁免恒空，句柄 = drop Handle + CollateralHandles）
			var (exemptTypes, exemptHandles) = TchWritebackService.documentGateExemptions(outcome.Dropped);
			Assert.True(exemptTypes is null || exemptTypes.Count == 0, "门禁② 对象层豁免不得再按类型");
			TchGateResult docGate = TchRoundTripGate.EvaluateDocuments(srcSnap, outSnap, exemptTypes, exemptHandles);
			this._output.WriteLine($"doc gate: passed={docGate.Passed} failures={docGate.Failures.Count} notes={docGate.Notes.Count} dropped={outcome.Dropped.Count}");
			Assert.True(docGate.Passed, string.Join("; ", docGate.Failures.Take(5)));
			Assert.Empty(docGate.Failures);
			Assert.Empty(docGate.Notes); // AC1024+ 文本值强等，无记录项

			// 门禁非空洞：篡改输出一个载荷字节 → unmodified-changed；删掉一条载荷 → missing
			var tampered = outPayloads.ToList();
			TchRawPayload first = tampered[0];
			byte[] changedRaw = (byte[])first.RawBytes.Clone();
			changedRaw[changedRaw.Length - 1] ^= 0xFF;
			tampered[0] = first with { RawBytes = changedRaw };
			TchGateResult tamperGate = TchRoundTripGate.Evaluate(
				srcPayloads, tampered, Array.Empty<TchWritebackPlan>());
			Assert.False(tamperGate.Passed);
			Assert.Contains(tamperGate.Failures, f => f.Contains("unmodified-changed", StringComparison.Ordinal));

			TchGateResult missingGate = TchRoundTripGate.Evaluate(
				srcPayloads, outPayloads.Skip(1).ToList(), Array.Empty<TchWritebackPlan>());
			Assert.False(missingGate.Passed);
			Assert.Contains(missingGate.Failures, f => f.Contains("missing", StringComparison.Ordinal));
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>
	/// s1（AC1027）加密路语义分支（TchEncDim2Decoder.Decode + TchFieldTrace.FromEnc + readPoints）：
	/// 空计划时 checkTargetObject 不会执行，故用「非空 no-op 计划」命中目标对象路径。
	/// - 正向：计划 origin.x = 解码得到的源 Origin.X（identity 未改写）→ Passed（解密-再解-字段比对 + 点表读 span 全程走通）；
	/// - 负向：计划 origin.x = Origin.X + 1.0（输出未应用）→ edit-not-applied（证明加密路的取值比较是活的）。
	/// </summary>
	[SkippableFact]
	public void Gate_Ac1027Specimen_EncryptedDim2NoOpPlanPassesAndWrongValueFails()
	{
		string? src = TarchSpecimens.ArchS1();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath();
		try
		{
			TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			Assert.True(outcome.Ok, outcome.Reason);
			var (_, srcPayloads) = ReadAll(tmpSrc);
			var (_, outPayloads) = ReadAll(tmpOut);

			// 找一条真实的 AC1027 加密路 TCH_DIMENSION2：有文本流、按门禁同一口径（main = ClassBytes 优先否则 RawBytes）可解、
			// origin.x 有限且 +1.0 位型必不同（保证负向目标值严格 ≠ 输出值）。
			bool found = false;
			ulong handle = 0;
			int textBytesLength = 0;
			double originX = 0;
			foreach (TchRawPayload p in srcPayloads)
			{
				if (!string.Equals(p.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				if (p.TextBytes is not { Length: > 0 } textStream)
				{
					continue;
				}
				byte[]? main = p.ClassBytes is { Length: > 0 } cb ? cb : p.RawBytes;
				if (main is null || main.Length == 0)
				{
					continue;
				}
				IReadOnlyList<string> strings = TchEncDim2Decoder.ReadTextStrings(textStream);
				TchEncDim2Result? decoded = TchEncDim2Decoder.Decode(main, strings);
				if (decoded is null)
				{
					continue;
				}
				double ox = decoded.Origin.X;
				if (!double.IsFinite(ox))
				{
					continue;
				}
				if (BitConverter.DoubleToInt64Bits(ox + 1.0) == BitConverter.DoubleToInt64Bits(ox))
				{
					continue;
				}
				found = true;
				handle = p.Handle;
				textBytesLength = textStream.Length;
				originX = ox;
				break;
			}
			Assert.True(found, "s1 中应存在可解的 AC1027 加密路 TCH_DIMENSION2 载荷");
			this._output.WriteLine(
				$"s1 encrypted dim2: handle={handle:X} textBytes={textBytesLength} origin.x={originX:R}");

			// 正向 no-op：值取自源解码结果、输出未应用改写，但 origin.x 被列入「已编辑」→ 需要加密路解码比对才能判过
			var noOpPlan = new TchWritebackPlan(
				handle.ToString("X"), new[] { new TchFieldEdit("origin.x", 0, originX) });
			TchGateResult noOpGate = TchRoundTripGate.Evaluate(
				srcPayloads, outPayloads, new[] { noOpPlan });
			this._output.WriteLine(
				$"no-op plan gate: passed={noOpGate.Passed} failures={noOpGate.Failures.Count}");
			Assert.True(noOpGate.Passed, string.Join("; ", noOpGate.Failures.Take(5)));
			Assert.Empty(noOpGate.Failures);

			// 负向：计划目标值 = 源 Origin.X + 1.0，而输出未应用 → 加密路的取值比较必须报 edit-not-applied
			var wrongPlan = new TchWritebackPlan(
				handle.ToString("X"), new[] { new TchFieldEdit("origin.x", 0, originX + 1.0) });
			TchGateResult wrongGate = TchRoundTripGate.Evaluate(
				srcPayloads, outPayloads, new[] { wrongPlan });
			this._output.WriteLine(
				$"wrong-value plan gate: passed={wrongGate.Passed} failures={wrongGate.Failures.Count} first={wrongGate.Failures.FirstOrDefault()}");
			Assert.False(wrongGate.Passed);
			Assert.Contains(wrongGate.Failures, f => f.Contains("edit-not-applied", StringComparison.Ordinal));
			Assert.Single(wrongGate.Failures); // 唯一失败项即被改字段未应用（非结构/未改字段噪声）
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>
	/// s3（AC1018）真实标本：identity 产出 → 载荷门禁 Passed + 文档级门禁 Passed
	/// （类型直方图/句柄集合强等；文本值若 0→0 则无记录，若有差异只进 Notes 不判失败）。
	/// </summary>
	[SkippableFact]
	public void Gate_Ac1018Specimen_IdentityOutputPassesPayloadAndDocumentGate()
	{
		string? src = TarchSpecimens.ArchS3();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath();
		try
		{
			TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
			Assert.True(outcome.Ok, outcome.Reason);
			Assert.True(File.Exists(tmpOut));

			var (srcDoc, srcPayloads) = ReadAll(tmpSrc);
			var (outDoc, outPayloads) = ReadAll(tmpOut);
			Assert.Equal(ACadVersion.AC1018, srcDoc.Header.Version);

			TchGateResult payloadGate = TchRoundTripGate.Evaluate(
				srcPayloads, outPayloads, Array.Empty<TchWritebackPlan>());
			this._output.WriteLine($"payload gate: before={srcPayloads.Count} after={outPayloads.Count} passed={payloadGate.Passed} failures={payloadGate.Failures.Count}");
			Assert.True(payloadGate.Passed, string.Join("; ", payloadGate.Failures.Take(5)));
			Assert.Empty(payloadGate.Failures);

			TchDocumentSnapshot srcSnap = TchRoundTripGate.Snapshot(srcDoc);
			TchDocumentSnapshot outSnap = TchRoundTripGate.Snapshot(outDoc);
			this._output.WriteLine($"src snapshot: hist={srcSnap.TypeHistogram.Count} types, handles={srcSnap.Handles.Count}, texts={srcSnap.TextValues.Count}");
			this._output.WriteLine($"out snapshot: hist={outSnap.TypeHistogram.Count} types, handles={outSnap.Handles.Count}, texts={outSnap.TextValues.Count}");
			Assert.NotEmpty(srcSnap.Handles);

			// 对象层对账：视觉样式（原始字节直通）与尺寸关联（写侧写出）均不得再丢；不给豁免即须全等
			Assert.Empty(outcome.Dropped);
			TchGateResult strictGate = TchRoundTripGate.EvaluateDocuments(srcSnap, outSnap);
			Assert.True(strictGate.Passed, string.Join("; ", strictGate.Failures.Take(5)));

			// 门禁② 豁免按句柄级（G3-2）：豁免参数取自生产助手（类型豁免恒空，句柄 = drop Handle + CollateralHandles）
			var (exemptTypes, exemptHandles) = TchWritebackService.documentGateExemptions(outcome.Dropped);
			Assert.True(exemptTypes is null || exemptTypes.Count == 0, "门禁② 对象层豁免不得再按类型");
			TchGateResult docGate = TchRoundTripGate.EvaluateDocuments(srcSnap, outSnap, exemptTypes, exemptHandles);
			this._output.WriteLine($"doc gate: passed={docGate.Passed} failures={docGate.Failures.Count} notes={docGate.Notes.Count} dropped={outcome.Dropped.Count}");
			foreach (string note in docGate.Notes)
			{
				this._output.WriteLine("  note: " + note);
			}
			Assert.True(docGate.Passed, string.Join("; ", docGate.Failures.Take(5)));
			Assert.Empty(docGate.Failures);
			// AC1018 文本差异只能进 Notes，绝不判失败
			Assert.All(docGate.Notes, n => Assert.Contains("doc-text-differs", n, StringComparison.Ordinal));
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>
	/// 文档级门禁非空洞（真实文档模型）：AC1027 下文本值差异必判失败；删一个非 TCH 句柄必判 doc-handle-set-differs。
	/// </summary>
	[SkippableFact]
	public void Gate_DocumentSnapshot_DifferenceIsDetectedOnRealModel()
	{
		string? src = TarchSpecimens.ArchS1();
		Skip.If(src is null, "标本不在场");
		var (srcDoc, _) = ReadAll(src!);
		TchDocumentSnapshot snap = TchRoundTripGate.Snapshot(srcDoc);
		Assert.NotEmpty(snap.TextValues);

		// 文本值篡改（AC1027 → 强等失败）
		var texts = snap.TextValues.ToList();
		texts[0] = texts[0] + "-TAMPERED";
		var tamperedText = new TchDocumentSnapshot(
			snap.Version, snap.TypeHistogram, snap.Handles, texts.OrderBy(t => t, StringComparer.Ordinal).ToList());
		TchGateResult textDiff = TchRoundTripGate.EvaluateDocuments(snap, tamperedText);
		Assert.False(textDiff.Passed);
		Assert.Contains(textDiff.Failures, f => f.Contains("doc-text-differs", StringComparison.Ordinal));

		// 句柄缺失
		var fewerHandles = new TchDocumentSnapshot(
			snap.Version, snap.TypeHistogram, snap.Handles.Skip(1).ToList(), snap.TextValues);
		TchGateResult handleDiff = TchRoundTripGate.EvaluateDocuments(snap, fewerHandles);
		Assert.False(handleDiff.Passed);
		Assert.Contains(handleDiff.Failures, f => f.Contains("doc-handle-set-differs", StringComparison.Ordinal));
	}

	/// <summary>
	/// 服务 fail-closed：非空计划（字段改写属 Task 6，含非法编辑）不得以 identity 冒充，
	/// Ok=false + Reason 非空，且不得产出输出文件。
	/// </summary>
	[SkippableFact]
	public void WriteWithPlan_NonEmptyPlan_FailsClosedWithoutOutput()
	{
		string? src = TarchSpecimens.ArchS3();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath();
		try
		{
			var plans = new[]
			{
				new TchWritebackPlan("1", new[] { new TchFieldEdit("origin.x", 0, double.NaN) }),
			};
			TchWritebackOutcome outcome = TchWritebackService.WriteWithPlan(tmpSrc, tmpOut, plans);
			this._output.WriteLine($"outcome ok={outcome.Ok} reason={outcome.Reason}");
			Assert.False(outcome.Ok);
			Assert.False(string.IsNullOrWhiteSpace(outcome.Reason));
			Assert.False(File.Exists(tmpOut), "fail-closed 不得产出输出文件");
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>
	/// 门禁收口映射：任一档门禁未通过 → Ok=false 且 Reason 含失败码；两档都过 → 放行（null）。
	/// 这是 WriteIdentity 在 File.Move 之前的唯一放行判定（不过即返回、目标路径不落文件）。
	/// </summary>
	[Fact]
	public void ServiceRejectOnGateFailure_FailsClosedWithFailureCodeInReason()
	{
		var passed = new TchGateResult(true, Array.Empty<string>());
		Assert.Null(TchWritebackService.RejectOnGateFailure(passed, passed, 2287));

		var payloadFail = new TchGateResult(false, new[] { "missing: handle 1A（TCH_DIMENSION2）在输出载荷中缺失" });
		TchWritebackOutcome? payloadRejected = TchWritebackService.RejectOnGateFailure(payloadFail, passed, 2287);
		Assert.NotNull(payloadRejected);
		Assert.False(payloadRejected!.Ok);
		Assert.Contains("missing", payloadRejected.Reason, StringComparison.Ordinal);
		Assert.Equal(0, payloadRejected.TchWritten);
		Assert.Equal(2287, payloadRejected.TchExpected);

		var docFail = new TchGateResult(false, new[] { "doc-text-differs: 文本值多重集不等" });
		TchWritebackOutcome? docRejected = TchWritebackService.RejectOnGateFailure(passed, docFail, 3474);
		Assert.NotNull(docRejected);
		Assert.False(docRejected!.Ok);
		Assert.Contains("doc-text-differs", docRejected.Reason, StringComparison.Ordinal);
	}

	/// <summary>plans 为空等价 identity（门禁仍须通过）。</summary>
	[SkippableFact]
	public void WriteWithPlan_EmptyPlans_EqualsIdentityAndPassesGate()
	{
		string? src = TarchSpecimens.ArchS3();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath();
		try
		{
			TchWritebackOutcome outcome = TchWritebackService.WriteWithPlan(
				tmpSrc, tmpOut, Array.Empty<TchWritebackPlan>());
			this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
			Assert.True(outcome.Ok, outcome.Reason);
			Assert.True(File.Exists(tmpOut));

			var (_, srcPayloads) = ReadAll(tmpSrc);
			var (_, outPayloads) = ReadAll(tmpOut);
			TchGateResult gate = TchRoundTripGate.Evaluate(
				srcPayloads, outPayloads, Array.Empty<TchWritebackPlan>());
			Assert.True(gate.Passed, string.Join("; ", gate.Failures.Take(5)));
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}
}
