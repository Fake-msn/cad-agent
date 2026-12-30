using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Writeback;

/// <summary>
/// 写回结果：<paramref name="Ok"/> 为 false 时 <paramref name="Reason"/> 必非空（fail-closed）；
/// <paramref name="TchWritten"/> 为写回后我方读侧再读回的源 TCH 载荷数，
/// <paramref name="TchExpected"/> 为源文件 TCH 载荷数（identity 下两者必须相等）。
/// </summary>
public sealed record TchWritebackOutcome(bool Ok, string? Reason, int TchWritten, int TchExpected);

/// <summary>
/// 天正 TCH 写回服务（P1，Task 4：identity 往返；Task 5：接入往返保真门禁①②）。
/// 路线：Gate 0 裁定整文件重写（AcDbObjects 走 LZ77 压缩，原位补丁否决）。
/// 不变量：源 DWG 只读（先复制到临时副本再读；写前写后各记一次源 SHA256）；
/// 写侧 TCH 载荷按句柄原样带过；任何异常/闸口不满足即 fail-closed 且不产出目标文件。
/// 门禁（Task 5）：再读回输出后必须过 <see cref="TchRoundTripGate.Evaluate"/>
///（载荷级①②）与 <see cref="TchRoundTripGate.EvaluateDocuments"/>（非 TCH 文档级，R-G0-d），
/// 不通过则 Ok=false 且目标路径不落任何文件。
/// </summary>
public static class TchWritebackService
{
	/// <summary>identity 往返：不改任何字段，TCH 载荷字节级原样带过。</summary>
	public static TchWritebackOutcome WriteIdentity(string sourceDwg, string outputDwg)
	{
		return Write(sourceDwg, outputDwg);
	}

	/// <summary>
	/// 按字段写回计划写回（字段改写属 Task 6；本任务仅 identity）。
	/// plans 为空等价 identity；非空时 fail-closed 拒绝（不得静默忽略计划改回 identity）。
	/// </summary>
	public static TchWritebackOutcome WriteWithPlan(string sourceDwg, string outputDwg, IReadOnlyList<TchWritebackPlan> plans)
	{
		if (plans is null || plans.Count == 0)
			return WriteIdentity(sourceDwg, outputDwg);

		return new TchWritebackOutcome(false, "字段计划写回尚未实现（Task 6）：拒绝以 identity 冒充计划写回", 0, 0);
	}

	private static TchWritebackOutcome Write(string sourceDwg, string outputDwg)
	{
		if (string.IsNullOrWhiteSpace(sourceDwg) || !File.Exists(sourceDwg))
			return new TchWritebackOutcome(false, $"源 DWG 不存在（只读不变量）：{sourceDwg}", 0, 0);

		if (string.IsNullOrWhiteSpace(outputDwg))
			return new TchWritebackOutcome(false, "输出路径为空", 0, 0);

		string tempSource = Path.Combine(Path.GetTempPath(), $"tch-wb-src-{Guid.NewGuid():N}.dwg");
		string tempOutput = Path.Combine(Path.GetTempPath(), $"tch-wb-out-{Guid.NewGuid():N}.dwg");
		int expected = 0;

		try
		{
			string shaBefore = sha256(sourceDwg);

			// 源只读：只读临时副本，源路径全程不打开写入
			File.Copy(sourceDwg, tempSource, overwrite: true);

			CadDocument doc;
			IReadOnlyList<TchRawPayload> payloads;
			using (var reader = new DwgReader(tempSource))
			{
				// 读侧：必须物化未知图元，才能把旁路载荷按句柄挂到 UnknownEntity 上
				reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
				doc = reader.Read();
				payloads = reader.TchPayloads.Items;
			}

			expected = payloads.Count;
			// 门禁（R-G0-d）：源文档非 TCH 快照（类型直方图 / 句柄集合 / 文本值），写后与输出比对
			TchDocumentSnapshot sourceSnapshot = TchRoundTripGate.Snapshot(doc);

			// 写前闸：每条 TCH 载荷句柄必须在文档模型中有对应 UnknownEntity（否则写侧无从写回，fail-closed）
			HashSet<ulong> unknownHandles = collectUnknownEntityHandles(doc);
			List<TchRawPayload> orphan = payloads.Where(p => !unknownHandles.Contains(p.Handle)).ToList();
			if (orphan.Count > 0)
			{
				return new TchWritebackOutcome(
					false,
					$"写前闸失败：{orphan.Count} 条 TCH 载荷在文档模型中无对应 UnknownEntity（首个句柄 {orphan[0].Handle:X}，{orphan[0].DxfClassName}）",
					0, expected);
			}

			var writeback = new TchPayloadWriteback();
			foreach (TchRawPayload payload in payloads)
				writeback.Add(payload);

			TchPayloadWriteback.Attach(doc, writeback);
			try
			{
				try
				{
					using (FileStream fs = File.Create(tempOutput))
					{
						new DwgWriter(fs, doc).Write();
					}
				}
				catch (ArgumentException ex) when (isDuplicateHandle(ex))
				{
					// 写中闸（Ruling 1）：写侧对象队列出现重复句柄（Gate 0 elec01/elec02 的 Material 现象）
					string key = extractDuplicateKey(ex.Message);
					return new TchWritebackOutcome(
						false,
						$"写侧对象队列出现重复句柄（duplicate handle{key}），整文件重写 fail-closed 中止：{ex.Message}",
						0, expected);
				}
			}
			finally
			{
				TchPayloadWriteback.Detach(doc);
			}

			// 不变量 1 复核：写前写后源文件 SHA256 必须一致
			string shaAfter = sha256(sourceDwg);
			if (!string.Equals(shaBefore, shaAfter, StringComparison.Ordinal))
				return new TchWritebackOutcome(false, "源 DWG 在写回期间被修改（SHA256 不一致），fail-closed", 0, expected);

			// 写后闸（门禁①②）：我方读侧再读回输出，载荷级（语义 + 结构零差异）与非 TCH 文档级比对
			// 必须全部通过；任一不过即 fail-closed（不移动临时文件）
			int written;
			using (var verify = new DwgReader(tempOutput))
			{
				verify.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
				CadDocument outputDoc = verify.Read();
				IReadOnlyList<TchRawPayload> afterPayloads = verify.TchPayloads.Items;

				TchGateResult payloadGate = TchRoundTripGate.Evaluate(
					payloads, afterPayloads, Array.Empty<TchWritebackPlan>());
				TchGateResult documentGate = TchRoundTripGate.EvaluateDocuments(
					sourceSnapshot, TchRoundTripGate.Snapshot(outputDoc));

				TchWritebackOutcome? rejected = RejectOnGateFailure(payloadGate, documentGate, expected);
				if (rejected is not null)
				{
					return rejected; // 门禁不过：不移动临时文件（目标路径不落任何文件）
				}

				var outHandles = new HashSet<ulong>(afterPayloads.Select(p => p.Handle));
				written = payloads.Count(p => outHandles.Contains(p.Handle));
			}

			// 通过全部闸口才落目标路径（原子替换；此前目标路径不存在半成品）
			File.Move(tempOutput, outputDwg, overwrite: true);

			return new TchWritebackOutcome(true, null, written, expected);
		}
		catch (Exception ex)
		{
			return new TchWritebackOutcome(false, $"写回失败（fail-closed）：{ex.GetType().Name}: {ex.Message}", 0, expected);
		}
		finally
		{
			tryDelete(tempSource);
			tryDelete(tempOutput);
		}
	}

	/// <summary>
	/// 门禁①② 收口判定（internals 可见供测试直钉映射）：两侧门禁全过 → null（放行）；
	/// 任一不过 → Ok=false 且 Reason 含失败码（不降级、不移动临时文件）。
	/// </summary>
	internal static TchWritebackOutcome? RejectOnGateFailure(
		TchGateResult payloadGate, TchGateResult documentGate, int expected)
	{
		if (payloadGate.Passed && documentGate.Passed)
			return null;

		var failures = new List<string>(payloadGate.Failures.Count + documentGate.Failures.Count);
		failures.AddRange(payloadGate.Failures);
		failures.AddRange(documentGate.Failures);
		string detail = string.Join("; ", failures.Take(8))
			+ (failures.Count > 8 ? $" …（共 {failures.Count} 项）" : string.Empty);
		return new TchWritebackOutcome(false, $"门禁①②失败：{detail}", 0, expected);
	}

	private static HashSet<ulong> collectUnknownEntityHandles(CadDocument doc)
	{
		var handles = new HashSet<ulong>();
		foreach (Entity entity in doc.Entities)
		{
			if (entity is UnknownEntity)
				handles.Add(entity.Handle);
		}

		foreach (BlockRecord record in doc.BlockRecords)
		{
			foreach (Entity entity in record.Entities)
			{
				if (entity is UnknownEntity)
					handles.Add(entity.Handle);
			}
		}

		return handles;
	}

	private static bool isDuplicateHandle(ArgumentException ex)
	{
		string message = ex.Message ?? string.Empty;
		return message.Contains("same key", StringComparison.OrdinalIgnoreCase)
			|| message.Contains("相同键", StringComparison.Ordinal)
			|| message.Contains("Key:", StringComparison.OrdinalIgnoreCase);
	}

	private static string extractDuplicateKey(string message)
	{
		Match match = Regex.Match(message ?? string.Empty, @"Key:\s*(\d+)");
		return match.Success ? $" {match.Groups[1].Value}" : string.Empty;
	}

	private static string sha256(string path)
	{
		using SHA256 sha = SHA256.Create();
		using FileStream fs = File.OpenRead(path);
		return Convert.ToHexString(sha.ComputeHash(fs));
	}

	private static void tryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
				File.Delete(path);
		}
		catch
		{
			// 清理失败不改变已判定的结果
		}
	}
}
