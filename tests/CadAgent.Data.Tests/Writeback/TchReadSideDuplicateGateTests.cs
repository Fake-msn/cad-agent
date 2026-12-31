using System.Reflection;
using System.Reflection.Emit;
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

	// —— R7：语料级断言「本语料无标本被新闸拒」必须落成提交内测试 ——

	private static string? Specimen(string key) => key switch
	{
		"elec-tdbe-01" => TarchSpecimens.ElecTdbe01(),
		"elec-tdbe-02" => TarchSpecimens.ElecTdbe02(),
		"s1" => TarchSpecimens.ArchS1(),
		"s2" => TarchSpecimens.ArchS2(),
		"s3" => TarchSpecimens.ArchS3(),
		"tch-extra/arch-1p-0928" => TarchSpecimens.TchExtraArch1p0928(),
		"tch-extra/arch-b17-18" => TarchSpecimens.TchExtraArchB1718(),
		"tch-extra/arch-b17-37" => TarchSpecimens.TchExtraArchB1737(),
		"tch-extra/arch-jt-19" => TarchSpecimens.TchExtraArchJt19(),
		"tch-extra/struct-2p-stair" => TarchSpecimens.TchExtraStruct2pStair(),
		"tch-extra/elec-notext" => TarchSpecimens.ElecNotext(),
		_ => null,
	};

	/// <summary>
	/// R7：每个在场标本的**读侧重复句柄通知数必须为 0**，即新读侧闸不会拒掉本语料里的任何写回标本。
	/// 用与服务相同的读侧配置（<c>KeepUnknownEntities = true</c>）读真实 DWG，统计
	/// 「Repeated handle found」与「TCH-READ-DEGRADED」两条读侧证据，并要求闸返回 null（放行）。
	/// 标本缺席按既有 <c>Skip</c> 口径跳过。
	/// </summary>
	[SkippableTheory]
	[InlineData("elec-tdbe-01")]
	[InlineData("elec-tdbe-02")]
	[InlineData("s1")]
	[InlineData("s2")]
	[InlineData("s3")]
	[InlineData("tch-extra/arch-1p-0928")]
	[InlineData("tch-extra/arch-b17-18")]
	[InlineData("tch-extra/arch-b17-37")]
	[InlineData("tch-extra/arch-jt-19")]
	[InlineData("tch-extra/struct-2p-stair")]
	[InlineData("tch-extra/elec-notext")]
	public void Corpus_ReadSideDuplicateHandleNotifications_AreZero(string key)
	{
		string? src = Specimen(key);
		Skip.If(src is null, $"标本不在场: {key}");

		var notifications = new List<string>();
		using (var reader = new DwgReader(src!))
		{
			reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
			reader.OnNotification += (_, e) => notifications.Add(e.Message ?? string.Empty);
			reader.Read();
		}

		int repeated = notifications.Count(n => n.Contains("Repeated handle found", StringComparison.Ordinal));
		int degraded = notifications.Count(n => n.StartsWith("TCH-READ-DEGRADED", StringComparison.Ordinal));
		this._output.WriteLine($"{key}: notifications={notifications.Count} repeatedHandle={repeated} degraded={degraded}");

		Assert.Equal(0, repeated);
		Assert.Equal(0, degraded);
		Assert.Null(TchWritebackService.RejectOnReadSideDuplicates(notifications, 1));
	}

	// —— I2：读侧闸在 Write 里的接线判别力 ——

	/// <summary>单字节/双字节（0xFE 前缀）操作码查表；<c>OneByteDefined</c> 用来区分「未定义」与 <c>nop</c>。</summary>
	private static class IlTables
	{
		public static readonly OpCode[] OneByte = new OpCode[256];
		public static readonly OpCode[] TwoByte = new OpCode[256];
		public static readonly bool[] OneByteDefined = new bool[256];

		static IlTables()
		{
			foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
			{
				if (field.GetValue(null) is not OpCode op)
				{
					continue;
				}

				ushort value = (ushort)op.Value;
				if (value < 0x100)
				{
					OneByte[value] = op;
					OneByteDefined[value] = true;
				}
				else if ((value & 0xFF00) == 0xFE00)
				{
					TwoByte[value & 0xFF] = op;
				}
			}
		}
	}

	private static int OperandSize(OperandType type, byte[] il, int operandStart)
	{
		switch (type)
		{
			case OperandType.InlineNone:
				return 0;
			case OperandType.ShortInlineBrTarget:
			case OperandType.ShortInlineI:
			case OperandType.ShortInlineVar:
				return 1;
			case OperandType.InlineVar:
				return 2;
			case OperandType.InlineI:
			case OperandType.InlineBrTarget:
			case OperandType.InlineMethod:
			case OperandType.InlineField:
			case OperandType.InlineType:
			case OperandType.InlineTok:
			case OperandType.InlineSig:
			case OperandType.InlineString:
			case OperandType.ShortInlineR:
				return 4;
			case OperandType.InlineI8:
			case OperandType.InlineR:
				return 8;
			case OperandType.InlineSwitch:
				return 4 + (4 * BitConverter.ToInt32(il, operandStart));
			default:
				throw new InvalidOperationException($"未覆盖的操作数类型 {type}");
		}
	}

	/// <summary>解码方法体 IL，返回每处 call/callvirt/newobj 的（IL 偏移，被调方法）。</summary>
	private static List<(int Offset, MethodBase Target)> DecodeCalls(MethodInfo method)
	{
		byte[] il = method.GetMethodBody()?.GetILAsByteArray()
			?? throw new InvalidOperationException($"{method.Name} 无方法体");
		var calls = new List<(int, MethodBase)>();
		int i = 0;
		while (i < il.Length)
		{
			int offset = i;
			byte first = il[i++];
			OpCode op;
			if (first == 0xFE)
			{
				op = IlTables.TwoByte[il[i++]];
			}
			else
			{
				if (!IlTables.OneByteDefined[first])
				{
					throw new InvalidOperationException($"未知操作码 0x{first:X2} @ IL_{offset:X4}");
				}

				op = IlTables.OneByte[first];
			}

			int size = OperandSize(op.OperandType, il, i);
			if (op.Value == OpCodes.Call.Value
				|| op.Value == OpCodes.Callvirt.Value
				|| op.Value == OpCodes.Newobj.Value)
			{
				int token = BitConverter.ToInt32(il, i);
				try
				{
					calls.Add((offset, method.Module.ResolveMethod(token)));
				}
				catch (ArgumentException)
				{
					// 无法解析的元数据令牌（泛型实例化等）不影响本用例的判据
				}
			}

			i += size;
		}

		return calls;
	}

	private static int FirstCallOffset(
		IReadOnlyList<(int Offset, MethodBase Target)> calls, string declaringType, string name)
	{
		var hits = calls
			.Where(c => c.Target.Name == name
				&& string.Equals(c.Target.DeclaringType?.FullName, declaringType, StringComparison.Ordinal))
			.Select(c => c.Offset)
			.ToList();
		return hits.Count > 0 ? hits.Min() : -1;
	}

	/// <summary>
	/// I2：读侧闸在 <c>Write</c> 里的**接线**必须钉住——闸调用存在，且 IL 偏移严格早于
	/// 写前闸（双向写前闸 / 类号闸 / 写侧丢弃闸）与任何落盘动作（<c>File.Create</c> / <c>DwgWriter</c> 构造 / <c>File.Move</c>）。
	/// 这是「闸是阻止去重放行文件级重复句柄的唯一防线」的结构性证据：把 <c>Write</c> 里那次闸调用删掉
	/// （或挪到写前闸之后），本用例立刻转红。
	/// 说明：真实「读侧有重复句柄 + 通过全部写前闸」的 DWG 无法用公有 API 构造（写侧自身会因重复句柄崩），
	/// 故本用例以接缝断言形态钉住调用点与顺序，而不是伪造端到端输入。
	/// </summary>
	[Fact]
	public void Write_CallsReadSideDuplicateGate_BeforePreWriteGatesAndBeforeAnyDiskOutput()
	{
		MethodInfo write = Assert.Single(typeof(TchWritebackService)
			.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
			.Where(m => m.Name == "Write"));

		List<(int Offset, MethodBase Target)> calls = DecodeCalls(write);

		int gateOffset = FirstCallOffset(
			calls, typeof(TchWritebackService).FullName!, nameof(TchWritebackService.RejectOnReadSideDuplicates));
		Assert.True(gateOffset >= 0, "Write 未调用 RejectOnReadSideDuplicates（读侧重复句柄闸被摘掉）");

		// 写前闸与落盘动作必须真的在 Write 里（否则下面的顺序断言是空洞的）
		var laterMarkers = new (string Type, string Name)[]
		{
			(typeof(TchWritebackService).FullName!, "collectUnknownEntityHandles"),
			(typeof(TchWritebackService).FullName!, "findUnknownEntityHandlesWithoutPayload"),
			(typeof(TchWritebackService).FullName!, "validateClassNumbers"),
			(typeof(TchWritebackService).FullName!, "findWriteSideDrops"),
			("System.IO.File", "Create"),
			("ACadSharp.IO.DwgWriter", ".ctor"),
			("System.IO.File", "Move"),
		};

		foreach ((string type, string name) in laterMarkers)
		{
			int offset = FirstCallOffset(calls, type, name);
			Assert.True(offset >= 0, $"Write 未调用 {type}.{name}（顺序断言失去判别力）");
			Assert.True(gateOffset < offset,
				$"读侧重复句柄闸（IL_{gateOffset:X4}）必须早于 {type}.{name}（IL_{offset:X4}）");
		}
	}
}
