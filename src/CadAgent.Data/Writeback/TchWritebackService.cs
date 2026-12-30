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
/// 天正 TCH 写回服务（P1，Task 4：identity 往返；Task 5：接入往返保真门禁①②；
/// Task 6：按计划等长改写 TCH_DIMENSION2 明文 double 字段并经门禁①②产出新文件；
/// Task 7：可注入门禁③（真机验证门）——注入时任何未验证/修复框/计数不符均阻断交付）。
/// 路线：Gate 0 裁定整文件重写（AcDbObjects 走 LZ77 压缩，原位补丁否决）。
/// 不变量：源 DWG 只读（输出路径不得与源相同——规范化后按平台大小写口径比较，相同即 Ok=false；
/// 先复制到临时副本再读；写前写后各记一次源 SHA256）；
/// 写前闸双向（载荷 ↔ UnknownEntity：无对应图元的载荷与无载荷的未知图元均 fail-closed，后者防整文件重写静默丢弃）；
/// 写侧 TCH 载荷按句柄原样带过；任何异常/闸口不满足即 fail-closed 且不产出目标文件。
/// 门禁（Task 5）：再读回输出后必须过 <see cref="TchRoundTripGate.Evaluate"/>
///（载荷级①②）与 <see cref="TchRoundTripGate.EvaluateDocuments"/>（非 TCH 文档级，R-G0-d），
/// 不通过则 Ok=false 且目标路径不落任何文件。
/// 门禁③（Task 7）：经 <c>liveVerify</c> 委托注入（真机验证在 Adapters.Acad 的 TchLiveVerifier 实现，
/// 本程序集不引用它）；未注入时不做真机验证、行为与既有一致。注入后仅
/// <see cref="TchLiveVerdict.Verified"/>=true 且 <see cref="TchLiveVerdict.Blocked"/>=false 才放行。
/// </summary>
public static class TchWritebackService
{
	/// <summary>identity 往返：不改任何字段，TCH 载荷字节级原样带过。</summary>
	public static TchWritebackOutcome WriteIdentity(string sourceDwg, string outputDwg)
	{
		return Write(sourceDwg, outputDwg);
	}

	/// <summary>identity 往返（带门禁③ 注入：Task 7）；不注入时与两参重载等价。</summary>
	public static TchWritebackOutcome WriteIdentity(
		string sourceDwg, string outputDwg, Func<string, TchLiveVerdict>? liveVerify)
	{
		return Write(sourceDwg, outputDwg, liveVerify: liveVerify);
	}

	/// <summary>
	/// 按字段写回计划等长改写（Task 6）：源 → 副本 → 按句柄定位 TCH_DIMENSION2 载荷 →
	/// Task 2 trace 取字段 span → Task 3 <see cref="TchPayloadPatcher.Apply"/> 等长位级补丁 →
	/// <c>ClassBytes</c> 坐标系的补丁按捕获的位偏移（<see cref="TchRawPayload.ClassDataStartBits"/>）
	/// 回映进 <c>RawBytes</c> → 写侧照抄 <c>RawBytes</c> 整文件重写 → 门禁①②（带计划）→ 产出新文件。
	/// plans 为空等价 identity；任何一条编辑被拒（压缩选择子/未知字段/越界/非有限值/载荷不可解）→
	/// 整体 fail-closed（Ok=false + Reason），不部分应用、不产出半成品。
	/// </summary>
	public static TchWritebackOutcome WriteWithPlan(string sourceDwg, string outputDwg, IReadOnlyList<TchWritebackPlan> plans)
	{
		if (plans is null || plans.Count == 0)
			return WriteIdentity(sourceDwg, outputDwg);

		return Write(sourceDwg, outputDwg, plans);
	}

	/// <summary>按计划写回（带门禁③ 注入：Task 7）；不注入时与三参重载等价（空计划走 identity）。</summary>
	public static TchWritebackOutcome WriteWithPlan(
		string sourceDwg, string outputDwg, IReadOnlyList<TchWritebackPlan> plans,
		Func<string, TchLiveVerdict>? liveVerify)
	{
		if (plans is null || plans.Count == 0)
			return WriteIdentity(sourceDwg, outputDwg, liveVerify);

		return Write(sourceDwg, outputDwg, plans, liveVerify);
	}

	private static TchWritebackOutcome Write(
		string sourceDwg, string outputDwg, IReadOnlyList<TchWritebackPlan>? plans = null,
		Func<string, TchLiveVerdict>? liveVerify = null)
	{
		if (string.IsNullOrWhiteSpace(sourceDwg) || !File.Exists(sourceDwg))
			return new TchWritebackOutcome(false, $"源 DWG 不存在（只读不变量）：{sourceDwg}", 0, 0);

		if (string.IsNullOrWhiteSpace(outputDwg))
			return new TchWritebackOutcome(false, "输出路径为空", 0, 0);

		// 原件只读：输出路径与源文件相同（含大小写/相对路径指向同一文件）时严格拒绝，
		// 否则末尾 File.Move(..., overwrite: true) 会把源文件覆盖掉（写后 SHA 复核在此之前，拦不住）。
		if (isSamePath(sourceDwg, outputDwg))
		{
			return new TchWritebackOutcome(
				false,
				$"输出路径不得与源文件相同（原件只读）：{sourceDwg}",
				0, 0);
		}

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

			// 写前闸（双向）：
			// 正向：每条 TCH 载荷句柄必须在文档模型中有对应 UnknownEntity（否则写侧无从写回，fail-closed）；
			// 反向：文档中每个 UnknownEntity 必须有一条 TchRawPayload（否则写侧无载荷可写、整文件重写会静默丢弃，
			// 门禁② 的快照又排除 UnknownEntity，会造成「不丢」承诺失守且两门禁均不可见 → fail-closed）。
			HashSet<ulong> unknownHandles = collectUnknownEntityHandles(doc);
			List<TchRawPayload> orphan = payloads.Where(p => !unknownHandles.Contains(p.Handle)).ToList();
			if (orphan.Count > 0)
			{
				return new TchWritebackOutcome(
					false,
					$"写前闸失败：{orphan.Count} 条 TCH 载荷在文档模型中无对应 UnknownEntity（首个句柄 {orphan[0].Handle:X}，{orphan[0].DxfClassName}）",
					0, expected);
			}
			List<ulong> noPayload = findUnknownEntityHandlesWithoutPayload(doc, payloads);
			if (noPayload.Count > 0)
			{
				string listed = string.Join(", ", noPayload.Take(8).Select(h => $"{h:X}"));
				if (noPayload.Count > 8)
					listed += $" …（共 {noPayload.Count} 个）";
				return new TchWritebackOutcome(
					false,
					$"写前闸失败：文档含无载荷未知图元（整文件重写会丢弃）：handle {listed}",
					0, expected);
			}

			// 计划写回（Task 6）：等长位级改写只作用于「待写出载荷」，源载荷列表原样留给门禁①做前后比对
			IReadOnlyList<TchRawPayload> effectivePayloads = payloads;
			if (plans is { Count: > 0 })
			{
				(IReadOnlyList<TchRawPayload>? Payloads, string? Error) applied = ApplyPlans(payloads, plans);
				if (applied.Error is not null)
					return new TchWritebackOutcome(false, applied.Error, 0, expected);
				effectivePayloads = applied.Payloads!;
			}

			var writeback = new TchPayloadWriteback();
			foreach (TchRawPayload payload in effectivePayloads)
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
					payloads, afterPayloads, plans ?? Array.Empty<TchWritebackPlan>());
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

			// 门禁③（Task 7）：真机验证门。仅在调用方注入 liveVerify 时启用；未注入=不做真机验证
			//（既有行为不变，由调用方自行决定是否交付）。注入后必须在 File.Move 之前判定：
			// Verified=true 且 Blocked=false 才放行，其余（含不可用/检测到修复框/计数不符/超时）
			// 一律 fail-closed —— 门禁不降级，未验证不得记为通过，目标路径不落任何文件。
			if (liveVerify is not null)
			{
				TchLiveVerdict verdict;
				try
				{
					verdict = liveVerify(tempOutput);
				}
				catch (Exception ex)
				{
					verdict = TchLiveVerdict.Unverified(
						$"门禁③调用异常（{ex.GetType().Name}: {ex.Message}），未验证即阻断");
				}
				if (verdict is null)
					verdict = TchLiveVerdict.Unverified("门禁③返回空判定（fail-closed），未验证即阻断");

				if (!verdict.Verified || verdict.Blocked)
				{
					return new TchWritebackOutcome(
						false,
						$"门禁③失败（真机验证门，未通过即阻断交付）：{describeLiveVerdict(verdict)}",
						0, expected);
				}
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

	/// <summary>
	/// 门禁③ 判定明细拼装（internals 可见供测试直钉）：把 <see cref="TchLiveVerdict.Notes"/> 拼成
	/// Reason 后缀；Notes 为空时按 Verified/Blocked 兜底为非空文本（Reason 必非空契约）。
	/// </summary>
	internal static string describeLiveVerdict(TchLiveVerdict verdict)
	{
		IReadOnlyList<string> notes = verdict.Notes ?? Array.Empty<string>();
		string detail = string.Join("; ", notes.Where(n => !string.IsNullOrWhiteSpace(n)).Take(8));
		if (string.IsNullOrWhiteSpace(detail))
			detail = verdict.Verified ? "已人工判定阻断" : "未验证（真机门返回无明细）";
		if (notes.Count > 8)
			detail += $" …（共 {notes.Count} 项）";
		if (verdict.EntityCount is int count)
			detail += $"[实体计数 {count}]";
		return detail;
	}

	// —— Task 6：计划 → 等长位级补丁 ——

	internal const string Dim2ClassName = "TCH_DIMENSION2";

	/// <summary>
	/// 把计划列表应用到源载荷，返回待写出载荷与错误（任一计划不可应用即整体失败，不部分应用）。
	/// 同一句柄的多条计划按出现顺序合并编辑（与门禁 indexPlans 同口径）；空编辑计划不触碰载荷。
	/// </summary>
	internal static (IReadOnlyList<TchRawPayload>? Payloads, string? Error) ApplyPlans(
		IReadOnlyList<TchRawPayload> payloads, IReadOnlyList<TchWritebackPlan> plans)
	{
		var byHandle = new Dictionary<ulong, TchRawPayload>();
		foreach (TchRawPayload payload in payloads)
		{
			if (!byHandle.ContainsKey(payload.Handle))
				byHandle[payload.Handle] = payload;
		}

		var order = new List<ulong>();
		var editsByHandle = new Dictionary<ulong, List<TchFieldEdit>>();
		foreach (TchWritebackPlan plan in plans)
		{
			if (plan is null)
				return (null, "计划写回拒绝：计划列表含空计划项（fail-closed）");
			if (!tryParseHandle(plan.Handle, out ulong handle))
				return (null, $"计划写回拒绝：句柄串无法解析为十六进制句柄（{plan.Handle ?? "<null>"}）");
			if (!byHandle.ContainsKey(handle))
				return (null, $"计划写回拒绝：句柄 {handle:X} 在源 TCH 载荷中不存在");
			if (!editsByHandle.TryGetValue(handle, out List<TchFieldEdit>? list))
			{
				list = new List<TchFieldEdit>();
				editsByHandle[handle] = list;
				order.Add(handle);
			}
			if (plan.Edits is not null)
				list.AddRange(plan.Edits);
		}

		var patchedByHandle = new Dictionary<ulong, TchRawPayload>();
		foreach (ulong handle in order)
		{
			List<TchFieldEdit> edits = editsByHandle[handle];
			if (edits.Count == 0)
				continue;
			(TchRawPayload? patched, string? error) = ApplyEditsToPayload(byHandle[handle], edits);
			if (error is not null)
				return (null, error);
			patchedByHandle[handle] = patched!;
		}

		var result = new List<TchRawPayload>(payloads.Count);
		foreach (TchRawPayload payload in payloads)
			result.Add(patchedByHandle.TryGetValue(payload.Handle, out TchRawPayload? patched) ? patched : payload);
		return (result, null);
	}

	/// <summary>
	/// 单条载荷等长改写：主数据流 = <c>ClassBytes ?? RawBytes</c>（与门禁 decodeDim2 同口径）；
	/// 有文本流走 AC1027 加密路、无文本流走 AC1018 V5 路取 span；<see cref="TchPayloadPatcher.Apply"/>
	/// 拒绝即整体失败；补丁打在 ClassBytes 上时按 <see cref="TchRawPayload.ClassDataStartBits"/> 位级回映进
	/// RawBytes（写侧只照抄 RawBytes，故须等长、只改被编辑位）。未捕获位偏移（&lt;= 0）→ fail-closed。
	/// </summary>
	internal static (TchRawPayload? Patched, string? Error) ApplyEditsToPayload(
		TchRawPayload payload, IReadOnlyList<TchFieldEdit> edits)
	{
		if (payload is null)
			return (null, "计划写回拒绝：载荷为空");
		if (edits is null || edits.Count == 0)
			return (payload, null);
		if (!string.Equals(payload.DxfClassName, Dim2ClassName, StringComparison.OrdinalIgnoreCase))
		{
			return (null,
				$"计划写回拒绝：句柄 {payload.Handle:X} 类 {payload.DxfClassName} 非 {Dim2ClassName}（等长改写首期仅支持 {Dim2ClassName}）");
		}

		bool hasClass = payload.ClassBytes is { Length: > 0 };
		byte[]? main = hasClass ? payload.ClassBytes : payload.RawBytes;
		if (main is null || main.Length == 0)
			return (null, $"计划写回拒绝：句柄 {payload.Handle:X} 主数据流为空，无法定位字段");

		IReadOnlyList<TchFieldSpan> spans;
		string route;
		if (payload.TextBytes is { Length: > 0 } textBytes)
		{
			route = "AC1027 加密路";
			IReadOnlyList<string> strings = TchEncDim2Decoder.ReadTextStrings(textBytes);
			TchEncDim2Result? enc = TchEncDim2Decoder.Decode(main, strings);
			if (enc is null)
				return (null, $"计划写回拒绝：句柄 {payload.Handle:X} 载荷无法按 {Dim2ClassName}（{route}）解码，fail-closed");
			spans = TchFieldTrace.FromEnc(enc, main, strings);
		}
		else
		{
			route = "AC1018 V5 路";
			TchDim2V5Result? v5 = TchDim2V5Decoder.Decode(main);
			if (v5 is null)
				return (null, $"计划写回拒绝：句柄 {payload.Handle:X} 载荷无法按 {Dim2ClassName}（{route}）解码，fail-closed");
			spans = TchFieldTrace.FromV5(v5, main);
		}
		if (spans.Count == 0)
			return (null, $"计划写回拒绝：句柄 {payload.Handle:X} 无字段位位置 trace（{route}），fail-closed");

		byte[]? patchedMain = TchPayloadPatcher.Apply(main, spans, edits);
		if (patchedMain is null)
		{
			return (null,
				$"计划写回拒绝：句柄 {payload.Handle:X} 等长补丁被拒（压缩选择子/未知字段或索引/非有限值/越界），整体不应用");
		}

		if (!hasClass)
			return (payload with { RawBytes = patchedMain }, null);

		long classStartBits = payload.ClassDataStartBits;
		if (classStartBits <= 0)
		{
			return (null,
				$"计划写回拒绝：句柄 {payload.Handle:X} ClassBytes 起点位偏移未捕获（ClassDataStartBits={classStartBits}），无法回映到 RawBytes");
		}
		byte[]? patchedRaw = spliceClassBitsIntoRaw(payload.RawBytes, patchedMain, classStartBits);
		if (patchedRaw is null)
			return (null, $"计划写回拒绝：句柄 {payload.Handle:X} 类数据位偏移越出 RawBytes 范围（startBits={classStartBits}）");
		return (payload with { RawBytes = patchedRaw, ClassBytes = patchedMain }, null);
	}

	/// <summary>
	/// 把 <paramref name="patchedMain"/>（ClassBytes 坐标系）逐位写进 <paramref name="raw"/> 的
	/// <paramref name="startBits"/> 起位段，返回新数组（不改入参）；区间越界返回 null。
	/// 读侧 ReadBytes 在任意位位置按 MSB-first 连续取位，故 ClassBytes 第 k 位 == RawBytes 第 startBits+k 位。
	/// </summary>
	private static byte[]? spliceClassBitsIntoRaw(byte[] raw, byte[] patchedMain, long startBits)
	{
		if (raw is null || patchedMain is null || startBits < 0)
			return null;
		long totalBits = (long)raw.Length * 8;
		long mainBits = (long)patchedMain.Length * 8;
		if (mainBits > totalBits - startBits)
			return null;
		var buf = (byte[])raw.Clone();
		for (int i = 0; i < patchedMain.Length; i++)
			writeByteAtBit(buf, startBits + 8L * i, patchedMain[i]);
		return buf;
	}

	/// <summary>把 8 位字节 MSB-first 写到 <paramref name="bitPos"/> 起的 8 位（与 TchPayloadPatcher 同口径）。</summary>
	private static void writeByteAtBit(byte[] buf, long bitPos, byte value)
	{
		for (int i = 0; i < 8; i++)
		{
			long p = bitPos + i;
			int mask = 0x80 >> (int)(p & 7);
			int bi = (int)(p >> 3);
			bool on = ((value >> (7 - i)) & 1) != 0;
			if (on)
				buf[bi] |= (byte)mask;
			else
				buf[bi] &= (byte)~mask;
		}
	}

	private static bool tryParseHandle(string? text, out ulong handle)
	{
		handle = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string s = text.Trim();
		if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			s = s.Substring(2);
		if (s.Length == 0 || s.Length > 16)
			return false;
		return ulong.TryParse(s, System.Globalization.NumberStyles.HexNumber,
			System.Globalization.CultureInfo.InvariantCulture, out handle);
	}

	/// <summary>
	/// 写前闸反向检查（internals 可见供测试直钉）：返回文档模型（模型空间 + 全部块记录）中
	/// 没有对应 <see cref="TchRawPayload"/> 的 <see cref="UnknownEntity"/> 句柄（升序）。
	/// 这些实体在写侧无载荷可写，整文件重写会被丢弃（门禁② 快照排除 UnknownEntity 故不可见），
	/// 调用方据此 fail-closed（Reason 列出句柄）且不产出目标文件。
	/// </summary>
	internal static List<ulong> findUnknownEntityHandlesWithoutPayload(
		CadDocument doc, IReadOnlyList<TchRawPayload> payloads)
	{
		HashSet<ulong> unknownHandles = collectUnknownEntityHandles(doc);
		var payloadHandles = new HashSet<ulong>(payloads.Select(p => p.Handle));
		return unknownHandles.Where(h => !payloadHandles.Contains(h)).OrderBy(h => h).ToList();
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

	/// <summary>
	/// 判定两路径是否指向同一文件（原件只读护栏）：两侧先 <see cref="Path.GetFullPath(string)"/> 规范化
	/// （相对路径/大小写差异在 Windows 下按 <see cref="StringComparison.OrdinalIgnoreCase"/> 归一），
	/// 规范化失败（非法路径）返回 false，交由后续步骤按既有 fail-closed 处理。
	/// </summary>
	private static bool isSamePath(string a, string b)
	{
		try
		{
			string fa = Path.GetFullPath(a);
			string fb = Path.GetFullPath(b);
			StringComparison comparison = OperatingSystem.IsWindows()
				? StringComparison.OrdinalIgnoreCase
				: StringComparison.Ordinal;
			return string.Equals(fa, fb, comparison);
		}
		catch
		{
			return false;
		}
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
