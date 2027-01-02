using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ACadSharp;
using ACadSharp.Classes;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Writeback;

/// <summary>
/// 写回结果：<paramref name="Ok"/> 为 false 时 <paramref name="Reason"/> 必非空（fail-closed）；
/// <paramref name="TchWritten"/> 为写回后我方读侧再读回的源 TCH 载荷数，
/// <paramref name="TchExpected"/> 为源文件 TCH 载荷数（identity 下两者必须相等）。
/// </summary>
public sealed record TchWritebackOutcome(bool Ok, string? Reason, int TchWritten, int TchExpected)
{
	/// <summary>
	/// 登记放行的有损项（装饰/关联性，如视觉样式、尺寸关联）：写回成功时必须据此判断是否接受，
	/// 不允许静默丢弃。内容级丢失不会出现在这里——那类一律在写前闸 fail-closed。
	/// </summary>
	public IReadOnlyList<TchDroppedItem> Dropped { get; init; } = Array.Empty<TchDroppedItem>();

	/// <summary>
	/// 门禁的非判定观察项（如 AC1018 文本值差异）：成功路径也必须回传，
	/// 否则「只记录不判失败」在服务边界等于「只丢弃」，调用方无从得知。
	/// </summary>
	public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

	/// <summary>
	/// 门禁③（真机验证门）在本结果中的实际状态：库级调用为 <see cref="TchLiveGateState.NotInjected"/>，
	/// 交付入口必须为 <see cref="TchLiveGateState.Verified"/> 才算通过。
	/// </summary>
	public TchLiveGateState LiveGate { get; init; } = TchLiveGateState.NotInjected;
}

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

	/// <summary>
	/// 交付入口：必须注入门禁③（真机验证），未注入即阻断交付——
	/// 不允许把「没跑门③」静默降级成「通过」。
	/// 存在登记放行的有损项（装饰/关联性，如视觉样式）时，调用方必须显式确认
	/// （<paramref name="allowRegisteredLoss"/>=true）才放行；未确认即 fail-closed 且不产出目标文件，
	/// 同时回传实际丢弃清单。
	/// </summary>
	public static TchWritebackOutcome WriteForDelivery(
		string sourceDwg,
		string outputDwg,
		IReadOnlyList<TchWritebackPlan>? plans,
		Func<string, TchLiveVerdict>? liveVerify,
		bool allowRegisteredLoss = false)
	{
		if (liveVerify is null)
		{
			return new TchWritebackOutcome(
				false,
				"交付路径必须注入门禁③（真机验证），未注入即阻断交付（门禁不降级）",
				0, 0)
			{
				LiveGate = TchLiveGateState.Rejected,
			};
		}

		return Write(sourceDwg, outputDwg, plans, liveVerify, allowRegisteredLoss);
	}

	private static TchWritebackOutcome Write(
		string sourceDwg, string outputDwg, IReadOnlyList<TchWritebackPlan>? plans = null,
		Func<string, TchLiveVerdict>? liveVerify = null, bool allowRegisteredLoss = true)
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

		// 内容级护栏：输出已存在且与源字节完全相同 → 同一文件的别名（符号链接 / 目录 junction /
		// 8.3 短名 / 副本），路径字符串比较挡不住；否则末尾 File.Move(overwrite) 会覆盖源图纸。
		if (isSameContent(sourceDwg, outputDwg))
		{
			return new TchWritebackOutcome(
				false,
				$"输出路径指向与源文件内容相同的文件（同一文件的别名或副本），拒绝覆盖（原件只读）：{outputDwg}",
				0, 0);
		}

		string tempSource = Path.Combine(Path.GetTempPath(), $"tch-wb-src-{Guid.NewGuid():N}.dwg");
		string tempOutput = Path.Combine(Path.GetTempPath(), $"tch-wb-out-{Guid.NewGuid():N}.dwg");
		int expected = 0;

		// G3-6 诊断通道（零行为变更）：只收集读侧/写侧通知作为根因证据，不参与任何闸口判定。
		var readNotifications = new List<string>();
		var writeNotifications = new List<string>();

		try
		{
			string shaBefore = sha256(sourceDwg);

			// 源只读：只读临时副本，源路径全程不打开写入
			File.Copy(sourceDwg, tempSource, overwrite: true);

			CadDocument doc;
			IReadOnlyList<TchRawPayload> payloads;
			IReadOnlyList<TchRawPayload> rawObjects;
			using (var reader = new DwgReader(tempSource))
			{
				// 读侧：必须物化未知图元，才能把旁路载荷按句柄挂到 UnknownEntity 上
				reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
				// G3-6 诊断：订阅读侧通知，收集「Repeated handle found {h}」告警（文件本身重复句柄的证据）
				reader.OnNotification += (_, e) => readNotifications.Add(e.Message ?? string.Empty);
				doc = reader.Read();
				payloads = reader.TchPayloads.Items;
				rawObjects = reader.RawObjects.ToList();
			}

			expected = payloads.Count;

			// 读侧重复句柄闸（G3-6）：文件本身重复句柄一律 fail-closed——
			// 写侧按句柄去重只处理「同一实例经多条路径可达」，不得放行文件本身重复句柄的文件。
			TchWritebackOutcome? readDuplicateRejection = RejectOnReadSideDuplicates(readNotifications, expected);
			if (readDuplicateRejection is not null)
			{
				return readDuplicateRejection;
			}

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

			// 写前闸（写侧丢弃闸）：与写侧同源判定（DwgWriteDropPolicy）。
			// 内容级丢失（整实体 / 整表 / 整对象 / 表条目）一律 fail-closed；
			// 装饰与关联性有损（视觉样式、尺寸关联）登记放行，并强制把实际丢弃清单回传调用方。
			DwgWriterConfiguration writerConfig = createWriterConfiguration();
			string? classNumberError = validateClassNumbers(doc, writerConfig);
			if (classNumberError is not null)
			{
				return new TchWritebackOutcome(false, classNumberError, 0, expected);
			}
			IReadOnlyList<TchDroppedItem> drops = findWriteSideDrops(
				doc, writerConfig, rawObjects.Select(p => p.Handle).ToList());
			List<TchDroppedItem> hardDrops = drops
				.Where(d => d.Disposition == TchLossDisposition.HardReject).ToList();
			if (hardDrops.Count > 0)
			{
				// 每项附带写侧丢弃判定的 reason（与写侧同源）：类型 + 句柄只说明「丢了什么」，
				// reason 才说明「为什么丢」（如 AC1018 不支持 TableEntity，需 AC1024+），否则调用方无从判断该图能否写回。
				string listedDrops = string.Join("; ", hardDrops.Take(8)
					.Select(d => $"{d.Layer} {d.TypeFullName}#{d.Handle:X}：{d.Reason}"));
				if (hardDrops.Count > 8)
					listedDrops += $" …（共 {hardDrops.Count} 项）";
				return new TchWritebackOutcome(
					false,
					$"写前闸失败：写侧会丢弃 {hardDrops.Count} 项内容（整文件重写不可挽回）：{listedDrops}",
					0, expected);
			}
			IReadOnlyList<TchDroppedItem> registeredDrops = drops
				.Where(d => d.Disposition == TchLossDisposition.RegisterLoss).ToList();

			// 交付闸（②-D）：存在登记放行的有损项而调用方未显式确认 → 阻断交付、不产出目标文件，并回传实际丢弃清单
			string? unacknowledgedLoss = describeUnacknowledgedRegisteredLoss(registeredDrops, allowRegisteredLoss);
			if (unacknowledgedLoss is not null)
			{
				return new TchWritebackOutcome(false, unacknowledgedLoss, 0, expected)
				{
					Dropped = registeredDrops,
				};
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

			var rawObjectWriteback = new RawObjectWriteback();
			foreach (TchRawPayload rawObject in rawObjects)
				rawObjectWriteback.Add(rawObject);

			TchPayloadWriteback.Attach(doc, writeback);
			RawObjectWriteback.Attach(doc, rawObjectWriteback);
			try
			{
				try
				{
					using (FileStream fs = File.Create(tempOutput))
					{
						var writer = new DwgWriter(fs, doc) { Configuration = writerConfig };
						// G3-6 诊断：订阅写侧通知，收集重复入队/重复注册的证据（不改写侧行为）
						writer.OnNotification += (_, e) => writeNotifications.Add(e.Message ?? string.Empty);
						writer.Write();
					}
				}
				catch (ArgumentException ex) when (isDuplicateHandle(ex))
				{
					// 写中闸（Ruling 1）：写侧对象队列出现重复句柄（Gate 0 elec01/elec02 的 Material 现象）
					string key = extractDuplicateKey(ex.Message);
					// G3-6 诊断：Reason 逐字不变，根因分类只走 Notes 观测通道
					return new TchWritebackOutcome(
						false,
						$"写侧对象队列出现重复句柄（duplicate handle{key}），整文件重写 fail-closed 中止：{ex.Message}",
						0, expected)
					{
						Notes = diagnoseDuplicateHandle(
							readNotifications, writeNotifications, tryExtractDuplicateHandle(ex.Message)),
					};
				}
			}
			finally
			{
				TchPayloadWriteback.Detach(doc);
				RawObjectWriteback.Detach(doc);
			}

			// 不变量 1 复核：写前写后源文件 SHA256 必须一致
			string shaAfter = sha256(sourceDwg);
			if (!string.Equals(shaBefore, shaAfter, StringComparison.Ordinal))
				return new TchWritebackOutcome(false, "源 DWG 在写回期间被修改（SHA256 不一致），fail-closed", 0, expected);

			// 写后闸（门禁①②）：我方读侧再读回输出，载荷级（语义 + 结构零差异）与非 TCH 文档级比对
			// 必须全部通过；任一不过即 fail-closed（不移动临时文件）
			int written;
			TchGateResult? payloadGateResult = null;
			TchGateResult? documentGateResult = null;
			using (var verify = new DwgReader(tempOutput))
			{
				verify.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
				CadDocument outputDoc = verify.Read();
				IReadOnlyList<TchRawPayload> afterPayloads = verify.TchPayloads.Items;

				TchGateResult payloadGate = TchRoundTripGate.Evaluate(
					payloads, afterPayloads, plans ?? Array.Empty<TchWritebackPlan>());
				// 门禁② 对象层豁免（G3-2）：仅按句柄——登记 drop 的 Handle + 归属连带句柄；
				// 不再按类型豁免（有捕获+无捕获 VisualStyle 混合场景下，类型级豁免会掩盖已捕获项的意外丢失）
				TchGateResult documentGate = RunDocumentGate(
					sourceSnapshot,
					TchRoundTripGate.Snapshot(outputDoc),
					registeredDrops);
				payloadGateResult = payloadGate;
				documentGateResult = documentGate;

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
						0, expected)
					{
						LiveGate = TchLiveGateState.Rejected,
					};
				}
			}

			// 通过全部闸口才落目标路径（原子替换；此前目标路径不存在半成品）
			File.Move(tempOutput, outputDwg, overwrite: true);

			TchWritebackOutcome success = ComposeSuccess(written, expected, registeredDrops, payloadGateResult, documentGateResult);
			return success with
			{
				LiveGate = liveVerify is null ? TchLiveGateState.NotInjected : TchLiveGateState.Verified,
				// G3-6 去重事件必须可观察（成功路径也不得静默）
				Notes = combineNotes(success.Notes, DescribeWriteSideDedupNotes(writeNotifications)),
			};
		}
		catch (Exception ex)
		{
			// G3-6 诊断：仅当「异常消息本身点名重复句柄」且「读/写侧确有重复证据」时才回传根因分类
			//（如原始字节直通守卫「duplicate handle … during raw writeback」或 RawObjectWriteback 同句柄重复键）；
			// 无关异常一律不加 Notes（Notes 是观测通道，不得把无关失败误归因，也不得冒充判定）。
			IReadOnlyList<string> notes = shouldAttachDuplicateDiagnosis(readNotifications, writeNotifications, ex.Message)
				? diagnoseDuplicateHandle(readNotifications, writeNotifications, tryExtractDuplicateHandle(ex.Message))
				: Array.Empty<string>();
			return new TchWritebackOutcome(false, $"写回失败（fail-closed）：{ex.GetType().Name}: {ex.Message}", 0, expected)
			{
				Notes = notes,
			};
		}
		finally
		{
			tryDelete(tempSource);
			tryDelete(tempOutput);
		}
	}

	/// <summary>
	/// 门禁②（对象层）豁免参数（G3-2）：仅按句柄豁免——登记放行 drop 自身的 <see cref="TchDroppedItem.Handle"/>
	/// 与其归属连带句柄 <see cref="TchDroppedItem.CollateralHandles"/>，去重后排序返回；
	/// 类型豁免恒空（不再按类型豁免）。混合场景保护：同类型但未登记的已捕获对象若丢失，
	/// 不会因同类型有登记 drop 而被一并豁免，仍会被门禁② 判 doc-object-set-differs。
	/// </summary>
	internal static (IReadOnlyCollection<string>? Types, IReadOnlyCollection<ulong>? Handles) documentGateExemptions(
		IReadOnlyList<TchDroppedItem> registeredDrops)
	{
		var handles = new HashSet<ulong>();
		foreach (TchDroppedItem drop in registeredDrops)
		{
			handles.Add(drop.Handle);
			foreach (ulong collateral in drop.CollateralHandles)
			{
				handles.Add(collateral);
			}
		}
		// 豁免列表为空时按 null 传（与门禁的「无豁免」默认口径一致）
		return (null, handles.Count == 0 ? null : handles.OrderBy(h => h).ToList());
	}

	/// <summary>
	/// 门禁②（文档/对象层）调用接线（G3-2，internals 可见供测试直钉服务接线）：
	/// 豁免参数只来自 <see cref="documentGateExemptions"/>（登记 drop 的 Handle + CollateralHandles，
	/// 类型豁免恒空），再交给 <see cref="TchRoundTripGate.EvaluateDocuments"/>。
	/// 把接线收在这里，测试调用它即可钉住「服务按句柄豁免」——退回类型级豁免会让同类型未登记对象丢失被误放行。
	/// </summary>
	internal static TchGateResult RunDocumentGate(
		TchDocumentSnapshot before,
		TchDocumentSnapshot after,
		IReadOnlyList<TchDroppedItem> registeredDrops)
	{
		var (exemptTypes, exemptHandles) = documentGateExemptions(registeredDrops);
		return TchRoundTripGate.EvaluateDocuments(before, after, exemptTypes, exemptHandles);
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
		return new TchWritebackOutcome(false, $"门禁①②失败：{detail}", 0, expected)
		{
			Notes = collectGateNotes(payloadGate, documentGate),
		};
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

	/// <summary>
	/// 成功结果组装：必须把门禁观察项与登记放行的丢弃清单一并回传。
	/// </summary>
	internal static TchWritebackOutcome ComposeSuccess(
		int written,
		int expected,
		IReadOnlyList<TchDroppedItem> dropped,
		TchGateResult? payloadGate,
		TchGateResult? documentGate)
		=> new TchWritebackOutcome(true, null, written, expected)
		{
			Dropped = dropped ?? Array.Empty<TchDroppedItem>(),
			Notes = collectGateNotes(payloadGate, documentGate),
		};

	/// <summary>合并两档门禁的非判定观察项（保序、去空）。</summary>
	internal static IReadOnlyList<string> collectGateNotes(TchGateResult? payloadGate, TchGateResult? documentGate)
	{
		var notes = new List<string>();
		if (payloadGate?.Notes is { Count: > 0 } payloadNotes)
		{
			notes.AddRange(payloadNotes);
		}
		if (documentGate?.Notes is { Count: > 0 } documentNotes)
		{
			notes.AddRange(documentNotes);
		}
		return notes;
	}

	/// <summary>按序拼接两组观察项（保序、去空、去重）。</summary>
	internal static IReadOnlyList<string> combineNotes(
		IReadOnlyList<string>? first, IReadOnlyList<string>? second)
	{
		var notes = new List<string>();
		foreach (string note in (first ?? Array.Empty<string>()).Concat(second ?? Array.Empty<string>()))
		{
			if (!string.IsNullOrWhiteSpace(note) && !notes.Contains(note))
			{
				notes.Add(note);
			}
		}

		return notes;
	}

	/// <summary>
	/// 交付闸（②-D）判定：登记放行的有损项存在而调用方未显式确认（allowRegisteredLoss=false）→ 返回阻断原因；
	/// 清单为空或已确认 → null。原因必须点名实际丢弃项（不允许「忘了读 outcome.Dropped」就静默交付）。
	/// </summary>
	internal static string? describeUnacknowledgedRegisteredLoss(
		IReadOnlyList<TchDroppedItem> registeredDrops, bool allowRegisteredLoss)
	{
		if (allowRegisteredLoss || registeredDrops is null || registeredDrops.Count == 0)
		{
			return null;
		}

		string listed = string.Join("; ", registeredDrops.Take(8)
			.Select(d => $"{d.Layer} {d.TypeFullName}#{d.Handle:X}"));
		if (registeredDrops.Count > 8)
			listed += $" …（共 {registeredDrops.Count} 项）";
		return $"交付被阻断：写侧会登记放行 {registeredDrops.Count} 项有损内容（装饰/关联性），交付入口必须显式确认（allowRegisteredLoss=true）：{listed}";
	}

	/// <summary>
	/// 写侧丢弃闸：枚举文档中会被写侧丢弃的实体 / 非图形对象 / 表条目，
	/// 按 <see cref="TchWritebackLossPolicy"/> 分类为内容级必拒或登记放行。
	/// <paramref name="rawPassthroughHandles"/> 为读侧捕获到原始字节直通载荷的对象句柄（写侧可原样写回，不判丢弃）。
	/// </summary>
	internal static IReadOnlyList<TchDroppedItem> findWriteSideDrops(
		CadDocument doc, DwgWriterConfiguration config, IReadOnlyCollection<ulong>? rawPassthroughHandles = null)
	{
		var drops = new List<TchDroppedItem>();
		if (doc is null)
		{
			return drops;
		}

		HashSet<ulong>? passthroughHandles = rawPassthroughHandles is null || rawPassthroughHandles.Count == 0
			? null
			: new HashSet<ulong>(rawPassthroughHandles);

		ACadVersion version = doc.Header?.Version ?? ACadVersion.Unknown;
		bool writeShapes = config?.WriteShapes ?? false;
		bool writeXRecords = config?.WriteXRecords ?? false;
		bool writeDynamicParameters = config?.WriteDynamicBlockData ?? false;

		var seenEntities = new HashSet<ulong>();
		foreach (BlockRecord record in doc.BlockRecords)
		{
			foreach (Entity entity in record.Entities)
			{
				if (!seenEntities.Add(entity.Handle))
				{
					continue;
				}
				addEntityDrop(drops, entity, version, writeShapes);
			}
		}

		foreach (CadObject item in DwgWriteDropPolicy.AllObjects(doc))
		{
			switch (item)
			{
				case Entity entity:
					// 块记录之外的实体（注册表兜底，避免漏判）
					if (seenEntities.Add(entity.Handle))
					{
						addEntityDrop(drops, entity, version, writeShapes);
					}
					break;

				case TableEntry tableEntry:
				{
					DwgWriteDropPolicy.TableEntryDropKind kind = DwgWriteDropPolicy.GetTableEntryDrop(
						tableEntry, version, out string reason);
					if (kind != DwgWriteDropPolicy.TableEntryDropKind.None)
					{
						addDrop(drops, "table-entry", tableEntry, reason);
					}
					break;
				}

				case NonGraphicalObject nonGraphical:
				{
					bool hasRawPassthrough = passthroughHandles is not null && passthroughHandles.Contains(nonGraphical.Handle);
					DwgWriteDropPolicy.ObjectDropKind kind = DwgWriteDropPolicy.GetObjectDrop(
						nonGraphical, version, writeXRecords, writeDynamicParameters, out string reason, hasRawPassthrough);
					// Invalid = 写侧照写不丢，不计入丢弃清单
					if (kind is not DwgWriteDropPolicy.ObjectDropKind.None
						and not DwgWriteDropPolicy.ObjectDropKind.Invalid)
					{
						addDrop(drops, "object", nonGraphical, reason);
					}
					break;
				}
			}
		}

		return drops;
	}

	private static void addEntityDrop(
		List<TchDroppedItem> drops, Entity entity, ACadVersion version, bool writeShapes)
	{
		DwgWriteDropPolicy.EntityDropKind kind = DwgWriteDropPolicy.GetEntityDrop(
			entity, version, writeShapes, out string reason);
		if (kind != DwgWriteDropPolicy.EntityDropKind.None)
		{
			addDrop(drops, "entity", entity, reason);
		}
	}

	private static void addDrop(
		List<TchDroppedItem> drops, string layer, CadObject owner, string reason)
	{
		string type = owner.GetType().FullName ?? "<unknown>";
		drops.Add(new TchDroppedItem(
			layer, type, owner.Handle, reason, TchWritebackLossPolicy.Classify(type))
		{
			CollateralHandles = collectCollateralHandles(owner),
		});
	}

	/// <summary>
	/// 归属该对象的连带句柄：其扩展字典（XDictionary）及字典内条目（递归含嵌套字典）。
	/// 写侧丢弃主体时这些对象一并消失，门禁② 按归属豁免；无法归属的缺失仍判失败。
	/// </summary>
	private static IReadOnlyList<ulong> collectCollateralHandles(CadObject owner)
	{
		var result = new List<ulong>();
		if (owner?.XDictionary is null)
		{
			return result;
		}

		var visited = new HashSet<ulong>();
		var queue = new Queue<CadDictionary>();
		queue.Enqueue(owner.XDictionary);
		while (queue.Count > 0)
		{
			CadDictionary dictionary = queue.Dequeue();
			if (!visited.Add(dictionary.Handle))
			{
				continue;
			}

			result.Add(dictionary.Handle);
			foreach (NonGraphicalObject entry in dictionary)
			{
				if (entry is null || !visited.Add(entry.Handle))
				{
					continue;
				}

				result.Add(entry.Handle);
				if (entry is CadDictionary nested)
				{
					queue.Enqueue(nested);
				}
			}
		}

		return result;
	}

	/// <summary>
	/// 写侧配置：写回与写前闸共用同一份（零漂移）。
	/// 动态块数据与 Shape 默认写出（实测 s1/s3 往返无损）；XRecord / XData 保持上游默认写出。
	/// </summary>
	internal static DwgWriterConfiguration createWriterConfiguration()
		=> new DwgWriterConfiguration
		{
			WriteDynamicBlockData = true,
			WriteShapes = true,
			WriteXRecords = true,
			WriteXData = true,
			// 保留源类号：TCH 载荷按字节原样写回、内嵌源类号，写侧不得把类号按插入顺序重排
			PreserveClassNumbers = true,
		};

	/// <summary>
	/// 写前闸类号校验（①-C / ①-A）：源类号必须唯一且 ≥500（保留写出才合法）；
	/// 若未启用保留源类号且写侧重排会改变任何类号 → fail-closed
	///（TCH 载荷内嵌源类号，重排会让对象读回时映射到别的类）。返回 null 表示通过。
	/// </summary>
	internal static string? validateClassNumbers(CadDocument doc, DwgWriterConfiguration config)
	{
		if (doc is null || doc.Classes.Count == 0)
		{
			return null;
		}

		var byNumber = new Dictionary<short, string>();
		foreach (DxfClass item in doc.Classes)
		{
			if (item.ClassNumber < 500)
			{
				return $"写前闸失败：类号 {item.ClassNumber}（{item.DxfName}）小于 500，保留写出会得到非法类表";
			}

			if (byNumber.TryGetValue(item.ClassNumber, out string? other))
			{
				return $"写前闸失败：类号 {item.ClassNumber} 重复（{other} 与 {item.DxfName}），保留写出会得到非法类表";
			}

			byNumber[item.ClassNumber] = item.DxfName;
		}

		bool preserve = config?.PreserveClassNumbers ?? false;
		if (!preserve)
		{
			// 写侧 CadDocument.UpdateDxfClasses → ResetClassNumbers 按集合顺序重排为 500..N：模拟一次判断是否会改类号
			int index = 0;
			foreach (DxfClass item in doc.Classes)
			{
				short renumbered = (short)(500 + index);
				if (renumbered != item.ClassNumber)
				{
					return $"写前闸失败：写侧类号重排会改变类号（{item.DxfName} {item.ClassNumber} → {renumbered}），"
						+ "TCH 载荷内嵌源类号会失配；须启用 PreserveClassNumbers 或拒绝写回";
				}

				index++;
			}
		}

		return null;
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

	/// <summary>
	/// 内容级同文件护栏：输出路径已存在且与源文件字节完全相同 → 视为同一文件
	/// （含符号链接 / 目录 junction / 8.3 短名 / 副本等路径字符串比较挡不住的别名）。
	/// </summary>
	internal static bool isSameContent(string sourcePath, string outputPath)
	{
		try
		{
			if (!File.Exists(sourcePath) || !File.Exists(outputPath))
			{
				return false;
			}

			return string.Equals(sha256(sourcePath), sha256(outputPath), StringComparison.Ordinal);
		}
		catch
		{
			// 读不到（占用/权限）→ 不判同内容，交后续步骤按既有 fail-closed 处理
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

	// —— G3-6 重复句柄根因诊断（零行为变更：只产 Notes 观测项，不参与任何闸口判定）——

	/// <summary>读侧重复句柄告警（ACadSharp <c>CadDocumentBuilder.addToMap</c>：<c>Repeated handle found {h}.</c>，十进制句柄）。</summary>
	private static readonly Regex ReadDuplicateRegex =
		new(@"Repeated handle found\s+(\d+)", RegexOptions.Compiled);

	/// <summary>
	/// 读侧降级关联通知（CadDocumentBuilder 补丁，见 <c>createMissingHandles</c>）：
	/// <c>TCH-READ-DEGRADED duplicate=0x{原句柄} new=0x{重分配句柄} type={fullName}</c>。
	/// 真实管线里被降级对象的句柄必被清零并重新分配，故**写崩句柄 ≠ 告警句柄**；
	/// 只有这条关联能把写崩句柄归因到「文件本身重复句柄」(a)。
	/// </summary>
	private static readonly Regex ReadDegradedRegex = new(
		@"TCH-READ-DEGRADED duplicate=0x([0-9A-Fa-f]+) new=0x([0-9A-Fa-f]+) type=(\S+)",
		RegexOptions.Compiled);

	/// <summary>写侧重复入队通知（DwgObjectWriter 补丁，见 <c>recordEnqueueSource</c>）。</summary>
	private static readonly Regex WriteDuplicateEnqueueRegex = new(
		@"TCH-DUP-ENQUEUE handle=0x([0-9A-Fa-f]+) type=(\S+) first=(\S+) again=(\S+) count=(\d+)",
		RegexOptions.Compiled);

	/// <summary>写侧重复注册通知（DwgObjectWriter 补丁，见 <c>registerObject</c>）。</summary>
	private static readonly Regex WriteDuplicateRegisterRegex = new(
		@"TCH-DUP-REGISTER handle=0x([0-9A-Fa-f]+) type=(\S+) first=(\S+) count=(\d+)",
		RegexOptions.Compiled);

	/// <summary>写侧按句柄去重通知（DwgObjectWriter 补丁，见 <c>enqueueValidObject</c>）。</summary>
	private static readonly Regex WriteDedupSkipRegex = new(
		@"TCH-DUP-ENQUEUE-SKIP handle=0x([0-9A-Fa-f]+) type=(\S+) first=(\S+) again=(\S+) count=(\d+)",
		RegexOptions.Compiled);

	/// <summary>异常消息里的重复句柄（<c>Key: {十进制}</c> 或 <c>duplicate handle {十进制}</c>）；取不到返回 null。</summary>
	private static ulong? tryExtractDuplicateHandle(string? message)
	{
		string text = message ?? string.Empty;
		Match key = Regex.Match(text, @"Key:\s*(\d+)");
		if (!key.Success)
		{
			key = Regex.Match(text, @"duplicate handle\s+(\d+)", RegexOptions.IgnoreCase);
		}

		return key.Success
			&& ulong.TryParse(key.Groups[1].Value, System.Globalization.NumberStyles.None,
				System.Globalization.CultureInfo.InvariantCulture, out ulong handle)
			? handle
			: null;
	}

	/// <summary>写侧是否捕获到重复入队/重复注册通知（供外层兜底分支决定是否回传根因分类）。</summary>
	private static bool hasWriteSideDuplicateEvidence(IReadOnlyList<string>? writeNotifications)
	{
		foreach (string message in writeNotifications ?? Array.Empty<string>())
		{
			if (string.IsNullOrEmpty(message))
			{
				continue;
			}

			if (message.Contains("TCH-DUP-ENQUEUE", StringComparison.Ordinal)
				|| message.Contains("TCH-DUP-REGISTER", StringComparison.Ordinal))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>写侧单个句柄的重复入队/注册证据（入队与注册通知按句柄合并，计数取大）。</summary>
	internal sealed record TchWriteDuplicateEvent(
		ulong Handle, string TypeFullName, string FirstSource, string AgainSource, int Count, bool Registered);

	/// <summary>读侧降级重分配证据：文件里重复句柄 <see cref="DuplicateHandle"/> 的对象被降级后重新分配为 <see cref="NewHandle"/>。</summary>
	internal sealed record TchReadDegradedEvent(ulong NewHandle, ulong DuplicateHandle, string TypeFullName);

	private static Dictionary<ulong, TchReadDegradedEvent> parseReadDegradedEvents(
		IReadOnlyList<string>? readNotifications)
	{
		var events = new Dictionary<ulong, TchReadDegradedEvent>();
		foreach (string message in readNotifications ?? Array.Empty<string>())
		{
			Match match = ReadDegradedRegex.Match(message ?? string.Empty);
			if (!match.Success)
			{
				continue;
			}

			if (!ulong.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber,
					System.Globalization.CultureInfo.InvariantCulture, out ulong duplicated)
				|| !ulong.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.HexNumber,
					System.Globalization.CultureInfo.InvariantCulture, out ulong reassigned))
			{
				continue;
			}

			events[reassigned] = new TchReadDegradedEvent(reassigned, duplicated, match.Groups[3].Value);
		}

		return events;
	}

	private static SortedSet<ulong> parseReadDuplicateHandles(IReadOnlyList<string>? readNotifications)
	{
		var handles = new SortedSet<ulong>();
		foreach (string message in readNotifications ?? Array.Empty<string>())
		{
			Match match = ReadDuplicateRegex.Match(message ?? string.Empty);
			if (match.Success
				&& ulong.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None,
					System.Globalization.CultureInfo.InvariantCulture, out ulong handle))
			{
				handles.Add(handle);
			}
		}

		return handles;
	}

	private static Dictionary<ulong, TchWriteDuplicateEvent> parseWriteDuplicateEvents(
		IReadOnlyList<string>? writeNotifications)
	{
		var events = new Dictionary<ulong, TchWriteDuplicateEvent>();
		foreach (string message in writeNotifications ?? Array.Empty<string>())
		{
			if (string.IsNullOrEmpty(message))
			{
				continue;
			}

			Match enqueue = WriteDuplicateEnqueueRegex.Match(message);
			if (enqueue.Success
				&& ulong.TryParse(enqueue.Groups[1].Value, System.Globalization.NumberStyles.HexNumber,
					System.Globalization.CultureInfo.InvariantCulture, out ulong enqueueHandle))
			{
				int count = int.Parse(enqueue.Groups[5].Value, System.Globalization.CultureInfo.InvariantCulture);
				if (!events.TryGetValue(enqueueHandle, out TchWriteDuplicateEvent? existing) || count > existing.Count)
				{
					events[enqueueHandle] = new TchWriteDuplicateEvent(
						enqueueHandle, enqueue.Groups[2].Value, enqueue.Groups[3].Value,
						enqueue.Groups[4].Value, count, false);
				}

				continue;
			}

			Match register = WriteDuplicateRegisterRegex.Match(message);
			if (register.Success
				&& ulong.TryParse(register.Groups[1].Value, System.Globalization.NumberStyles.HexNumber,
					System.Globalization.CultureInfo.InvariantCulture, out ulong registerHandle))
			{
				int count = int.Parse(register.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
				if (events.TryGetValue(registerHandle, out TchWriteDuplicateEvent? known))
				{
					events[registerHandle] = known with
					{
						Count = Math.Max(known.Count, count),
						Registered = true,
					};
				}
				else
				{
					events[registerHandle] = new TchWriteDuplicateEvent(
						registerHandle, register.Groups[2].Value, register.Groups[3].Value,
						"<register>", count, true);
				}
			}
		}

		return events;
	}

	private static string describeReadDuplicateWarning(ulong handle, string prefix, string suffix)
		=> $"{prefix} 文件本身含重复句柄：读侧告警「Repeated handle found {handle}」（0x{handle:X}），"
			+ $"来源=读侧 DwgReader/CadDocumentBuilder.addToMap{suffix}";

	private static string describeWriteAction(TchWriteDuplicateEvent ev)
		=> ev.Registered
			? $"在写侧被入队 {ev.Count} 次并触发重复注册（Map.Add 抛重复键）"
			: $"在写侧被入队 {ev.Count} 次";

	/// <summary>
	/// 根因 (a)：本次写崩句柄是**读侧为被降级的重复句柄对象重新分配的句柄**——该对象只因文件本身重复句柄而存在。
	/// 同句柄若另有写侧重复入队证据，必须一并披露（不得静默丢弃任一侧）。
	/// <paramref name="isFailingHandle"/>=false 时本条只是旁证：该重分配句柄不是本次写崩句柄，不得冒称根因。
	/// </summary>
	private static string describeDegradedRootCauseA(
		TchReadDegradedEvent ev, TchWriteDuplicateEvent? write, string prefix, string suffix, bool isFailingHandle)
	{
		string text =
			$"{prefix} 文件本身含重复句柄：读侧告警「Repeated handle found {ev.DuplicateHandle}」（0x{ev.DuplicateHandle:X}）"
			+ $"后该对象被降级，并由读侧重新分配句柄 0x{ev.NewHandle:X}（{ev.TypeFullName}）；"
			+ (isFailingHandle ? "本次写崩句柄即该重分配句柄，" : "该重分配句柄非本次写崩句柄，")
			+ "来源=读侧 DwgReader/CadDocumentBuilder.addToMap+createMissingHandles";
		if (write is not null)
		{
			text += $"；同句柄写侧证据：0x{write.Handle:X}（{write.TypeFullName}）{describeWriteAction(write)}"
				+ $"（首次来源={write.FirstSource}，再次来源={write.AgainSource}），"
				+ "来源=写侧 DwgObjectWriter.enqueueValidObject/registerObject"
				+ (isFailingHandle
					? "（该句柄由读侧降级重分配产生，写侧重复入队是其后果，根因仍归 (a)）"
					: "（写侧证据一并披露，不改本条归类）");
		}

		return text + suffix;
	}

	private static string describeRootCauseB(
		TchWriteDuplicateEvent ev, bool readWarningOnSameHandle, string prefix, string suffix)
	{
		string text = readWarningOnSameHandle
			? $"{prefix} 写侧多路径入队：句柄 0x{ev.Handle:X}（{ev.TypeFullName}）{describeWriteAction(ev)}"
				+ $"（首次来源={ev.FirstSource}，再次来源={ev.AgainSource}），"
				+ "来源=写侧 DwgObjectWriter.enqueueValidObject/registerObject"
			: $"{prefix} 写侧多路径入队：读侧无该句柄的「Repeated handle found」告警；"
				+ $"句柄 0x{ev.Handle:X}（{ev.TypeFullName}）{describeWriteAction(ev)}"
				+ $"（首次来源={ev.FirstSource}，再次来源={ev.AgainSource}），"
				+ "来源=写侧 DwgObjectWriter.enqueueValidObject/registerObject";
		if (readWarningOnSameHandle)
		{
			text += $"；同句柄读侧证据：读侧确有「Repeated handle found {ev.Handle}」（0x{ev.Handle:X}）告警，"
				+ "来源=读侧 DwgReader/CadDocumentBuilder.addToMap"
				+ "（该句柄是未被降级的幸存对象，读侧告警不足以把本次写崩归因于文件重复，故根因仍归 (b)；读侧证据一并披露）";
		}

		return text + suffix;
	}

	private static string describeUndetermined(ulong failing, bool readWarningOnSameHandle, string suffix)
		=> readWarningOnSameHandle
			? $"根因未判定：句柄 0x{failing:X} 未捕获写侧重复入队/注册通知，也不是读侧降级重分配句柄；"
				+ $"但读侧确有「Repeated handle found {failing}」（0x{failing:X}）告警，"
				+ "来源=读侧 DwgReader/CadDocumentBuilder.addToMap"
				+ $"（读侧告警不足以判定写崩根因，证据不足，不硬判 (a)/(b)）{suffix}"
			: $"根因未判定：句柄 0x{failing:X} 读侧无「Repeated handle found」告警、写侧也未捕获重复入队/注册通知"
				+ $"（诊断通道未覆盖该路径，需人工排查）{suffix}";

	/// <summary>
	/// 重复句柄根因分类（G3-6，internals 可见供测试直钉）：把读侧告警/降级关联与写侧通知折成可区分的结论。
	/// (a) 本次写崩句柄是**读侧为被降级的重复句柄对象重新分配的句柄**（文件本身重复）；
	///     真实管线里被降级对象的句柄必被清零重分配，故「写崩句柄 == 告警句柄」不是可达的 (a) 判据。
	/// (b) 写侧同句柄被入队/注册 ≥2 次，且该句柄不是读侧降级重分配句柄 → 写侧多路径入队。
	/// 本次写崩句柄（<paramref name="failingHandle"/>）恒有且仅有一条根因条目；证据不足时显式「未判定」，
	/// 不得冒充 (a)/(b)，也不得只写「重复句柄」。同句柄的读侧与写侧证据必须同时可见，不得静默丢弃任一侧。
	/// 其余句柄只作旁证（逐条上限 <see cref="ContextNoteLimit"/>）。
	/// </summary>
	internal static IReadOnlyList<string> diagnoseDuplicateHandle(
		IReadOnlyList<string>? readNotifications,
		IReadOnlyList<string>? writeNotifications,
		ulong? failingHandle)
	{
		SortedSet<ulong> readDuplicates = parseReadDuplicateHandles(readNotifications);
		Dictionary<ulong, TchReadDegradedEvent> degraded = parseReadDegradedEvents(readNotifications);
		Dictionary<ulong, TchWriteDuplicateEvent> writeDuplicates = parseWriteDuplicateEvents(writeNotifications);

		var notes = new List<string>();
		var others = new SortedSet<ulong>(readDuplicates);
		foreach (ulong handle in degraded.Keys)
		{
			others.Add(handle);
		}

		foreach (ulong handle in writeDuplicates.Keys)
		{
			others.Add(handle);
		}

		if (failingHandle is ulong failing)
		{
			others.Remove(failing);
			const string suffix = "（本次写崩句柄）";
			bool degradedHere = degraded.TryGetValue(failing, out TchReadDegradedEvent? degradedEvent);
			bool writeHere = writeDuplicates.TryGetValue(failing, out TchWriteDuplicateEvent? writeEvent);
			bool readWarningHere = readDuplicates.Contains(failing);

			if (degradedHere)
			{
				notes.Add(describeDegradedRootCauseA(degradedEvent!, writeHere ? writeEvent : null, "根因(a)", suffix, true));
			}
			else if (writeHere)
			{
				notes.Add(describeRootCauseB(writeEvent!, readWarningHere, "根因(b)", suffix));
			}
			else
			{
				notes.Add(describeUndetermined(failing, readWarningHere, suffix));
			}
		}

		int listed = 0;
		foreach (ulong handle in others)
		{
			if (listed >= ContextNoteLimit)
			{
				break;
			}

			if (degraded.TryGetValue(handle, out TchReadDegradedEvent? otherDegraded))
			{
				notes.Add(describeDegradedRootCauseA(
					otherDegraded,
					writeDuplicates.TryGetValue(handle, out TchWriteDuplicateEvent? otherWrite) ? otherWrite : null,
					"旁证(a)", string.Empty, false));
				listed++;
			}
			else if (writeDuplicates.TryGetValue(handle, out TchWriteDuplicateEvent? ev))
			{
				notes.Add(describeRootCauseB(ev, readDuplicates.Contains(handle), "旁证(b)", string.Empty));
				listed++;
			}
			else if (readDuplicates.Contains(handle))
			{
				notes.Add(describeReadDuplicateWarning(handle, "旁证(a)", string.Empty));
				listed++;
			}
		}

		if (others.Count > listed)
		{
			notes.Add($"旁证截断：另有 {others.Count - listed} 个重复句柄未逐条列出（逐条上限 {ContextNoteLimit}）");
		}

		if (notes.Count == 0)
		{
			notes.Add(
				"根因未判定：读侧无「Repeated handle found」告警、写侧也未捕获重复入队/注册通知"
				+ "（诊断通道未覆盖该路径，需人工排查）");
		}
		else
		{
			notes.Add(
				$"诊断汇总：读侧重复句柄告警 {readDuplicates.Count} 个（其中降级重分配 {degraded.Count} 个）、"
				+ $"写侧重复入队/注册句柄 {writeDuplicates.Count} 个"
				+ (failingHandle is ulong f ? $"；本次写崩句柄 0x{f:X}" : string.Empty));
		}

		return notes;
	}

	/// <summary>
	/// 外层兜底 catch 是否挂重复句柄根因诊断（G3-6，internals 可见供测试直钉正负两分支）：
	/// 必须同时满足 ① 异常消息本身点名重复句柄（<c>Key: N</c> / <c>duplicate handle N</c>）
	/// ② 读侧或写侧确有重复证据。
	/// 只看「有证据」会把与重复句柄无关的后续异常误挂根因（误归因）；只看「消息点名」则会在无证据时凭空产 Notes。
	/// </summary>
	internal static bool shouldAttachDuplicateDiagnosis(
		IReadOnlyList<string>? readNotifications,
		IReadOnlyList<string>? writeNotifications,
		string? exceptionMessage)
	{
		if (tryExtractDuplicateHandle(exceptionMessage) is null)
		{
			return false;
		}

		if (hasWriteSideDuplicateEvidence(writeNotifications))
		{
			return true;
		}

		return parseReadDuplicateHandles(readNotifications).Count > 0
			|| parseReadDegradedEvents(readNotifications).Count > 0;
	}

	/// <summary>旁证（本次写崩句柄以外的重复句柄）逐条列出的上限，防止 Notes 无界膨胀。</summary>
	private const int ContextNoteLimit = 8;

	/// <summary>
	/// 读侧重复句柄闸（G3-6，internals 可见供测试直钉正负两分支）：读侧出现「Repeated handle found」
	/// 或「TCH-READ-DEGRADED」即说明**文件本身含重复句柄**——写侧按句柄去重只处理「同一实例经多条路径可达」，
	/// 不得放行这类文件，必须 fail-closed 且不产出目标文件。返回 null 表示放行。
	/// </summary>
	internal static TchWritebackOutcome? RejectOnReadSideDuplicates(
		IReadOnlyList<string>? readNotifications, int expected)
	{
		SortedSet<ulong> readDuplicates = parseReadDuplicateHandles(readNotifications);
		Dictionary<ulong, TchReadDegradedEvent> degraded = parseReadDegradedEvents(readNotifications);
		if (readDuplicates.Count == 0 && degraded.Count == 0)
		{
			return null;
		}

		string evidence = readDuplicates.Count > 0
			? $"读侧告警「Repeated handle found {readDuplicates.Min}」（0x{readDuplicates.Min:X}）"
			: $"读侧降级关联「TCH-READ-DEGRADED duplicate=0x{degraded.Values.First().DuplicateHandle:X}」";
		return new TchWritebackOutcome(
			false,
			$"读侧重复句柄闸失败：文件本身重复句柄（{evidence}），整文件重写 fail-closed 中止（写侧按句柄去重不得放行）",
			0, expected)
		{
			Notes = diagnoseDuplicateHandle(readNotifications, Array.Empty<string>(), null),
		};
	}

	/// <summary>
	/// 写侧按句柄去重事件转观察项（G3-6，internals 可见供测试直钉）：成功路径也必须回传，
	/// 去重不得静默丢对象——每条事件点名句柄、类型、两次入队来源与入队次数。
	/// </summary>
	internal static IReadOnlyList<string> DescribeWriteSideDedupNotes(IReadOnlyList<string>? writeNotifications)
	{
		var events = new List<(ulong Handle, string Type, string First, string Again, string Count)>();
		var seen = new HashSet<ulong>();
		foreach (string message in writeNotifications ?? Array.Empty<string>())
		{
			Match match = WriteDedupSkipRegex.Match(message ?? string.Empty);
			if (!match.Success
				|| !ulong.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber,
					System.Globalization.CultureInfo.InvariantCulture, out ulong handle)
				|| !seen.Add(handle))
			{
				continue;
			}

			events.Add((handle, match.Groups[2].Value, match.Groups[3].Value, match.Groups[4].Value, match.Groups[5].Value));
		}

		var notes = new List<string>();
		foreach ((ulong handle, string type, string first, string again, string count) in events.Take(ContextNoteLimit))
		{
			notes.Add($"写侧按句柄去重：句柄 0x{handle:X}（{type}）经多条路径入队 {count} 次、只写出一次"
				+ $"（首次来源={first}，再次来源={again}），来源=写侧 DwgObjectWriter.enqueueValidObject");
		}

		if (events.Count > ContextNoteLimit)
		{
			notes.Add($"去重事件截断：另有 {events.Count - ContextNoteLimit} 个句柄未逐条列出（逐条上限 {ContextNoteLimit}）");
		}

		return notes;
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
