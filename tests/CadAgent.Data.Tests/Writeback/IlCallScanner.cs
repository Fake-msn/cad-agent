using System.Reflection;
using System.Reflection.Emit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// IL 调用点扫描器（测试专用，零产品代码依赖）：解码方法体 IL，返回每处
/// <c>call</c> / <c>callvirt</c> / <c>newobj</c> 的（IL 偏移，被调方法）。
/// 用途：钉住「某闸口/接线点确实在某个方法里、且在指定位置之前」这类**结构判据**——
/// 真实端到端输入无法用公有 API 构造时（见 <c>TchReadSideDuplicateGateTests</c> 的说明），
/// 以接缝断言形态代替伪造输入。
/// </summary>
internal static class IlCallScanner
{
	/// <summary>
	/// 一次扫描的结果：已解析的调用点 + **解码到 call/callvirt/newobj 但元数据令牌无法解析的位置**。
	/// 未解析令牌必须可观测——否则「命中数为 0」与「扫描器没看懂」无法区分，接线面断言会假绿。
	/// </summary>
	internal sealed class Scan
	{
		public Scan(List<(int Offset, MethodBase Target)> calls, List<(int Offset, int Token)> unresolvedTokens)
		{
			Calls = calls;
			UnresolvedTokens = unresolvedTokens;
		}

		public List<(int Offset, MethodBase Target)> Calls { get; }

		/// <summary>（IL 偏移，原始元数据令牌）：调用点存在但 <c>Module.ResolveMethod</c> 抛错。</summary>
		public List<(int Offset, int Token)> UnresolvedTokens { get; }
	}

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
	public static Scan DecodeCalls(MethodInfo method)
		=> DecodeCalls(method, token => method.Module.ResolveMethod(token)!);

	/// <summary>同上，但令牌解析器可注入（测试专用 seam：用于模拟「令牌不可解析」）。</summary>
	internal static Scan DecodeCalls(MethodInfo method, Func<int, MethodBase> resolve)
	{
		byte[] il = method.GetMethodBody()?.GetILAsByteArray()
			?? throw new InvalidOperationException($"{method.Name} 无方法体");
		var calls = new List<(int, MethodBase)>();
		var unresolved = new List<(int, int)>();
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
					calls.Add((offset, resolve(token)));
				}
				catch (ArgumentException)
				{
					// 无法解析的元数据令牌：记录位置，不静默丢弃（调用方据此 fail-loud）。
					unresolved.Add((offset, token));
				}
			}

			i += size;
		}

		return new Scan(calls, unresolved);
	}

	/// <summary>最早一处「声明类型全名 + 方法名」匹配的调用偏移；无命中返回 -1。</summary>
	public static int FirstCallOffset(Scan scan, string declaringType, string name)
	{
		var hits = scan.Calls
			.Where(c => c.Target.Name == name
				&& string.Equals(c.Target.DeclaringType?.FullName, declaringType, StringComparison.Ordinal))
			.Select(c => c.Offset)
			.ToList();
		return hits.Count > 0 ? hits.Min() : -1;
	}

	/// <summary>
	/// 命中处数（「声明类型全名 + 方法名」匹配）。
	/// **fail-loud**：只要本次扫描存在无法解析的 call 令牌就抛 <see cref="InvalidOperationException"/>——
	/// 否则「命中数为 0」可能只是「扫描器没看懂」，调用方的 <c>Assert.Equal(0, ...)</c> 会空转通过（假绿）。
	/// </summary>
	public static int CallCount(Scan scan, string declaringType, string name)
	{
		if (scan.UnresolvedTokens.Count > 0)
		{
			(int offset, int token) = scan.UnresolvedTokens[0];
			throw new InvalidOperationException(
				$"IL 扫描有 {scan.UnresolvedTokens.Count} 处 call 令牌无法解析（首处 IL_{offset:X4} token=0x{token:X8}）：" +
				$"{declaringType}.{name} 的命中数不可信（0 可能是「没调用」也可能是「没看懂」），不得静默放行。");
		}

		return scan.Calls.Count(c => c.Target.Name == name
			&& string.Equals(c.Target.DeclaringType?.FullName, declaringType, StringComparison.Ordinal));
	}
}
