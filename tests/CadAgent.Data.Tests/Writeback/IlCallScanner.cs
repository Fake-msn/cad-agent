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
	public static List<(int Offset, MethodBase Target)> DecodeCalls(MethodInfo method)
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
					calls.Add((offset, method.Module.ResolveMethod(token)!));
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

	/// <summary>最早一处「声明类型全名 + 方法名」匹配的调用偏移；无命中返回 -1。</summary>
	public static int FirstCallOffset(
		IReadOnlyList<(int Offset, MethodBase Target)> calls, string declaringType, string name)
	{
		var hits = calls
			.Where(c => c.Target.Name == name
				&& string.Equals(c.Target.DeclaringType?.FullName, declaringType, StringComparison.Ordinal))
			.Select(c => c.Offset)
			.ToList();
		return hits.Count > 0 ? hits.Min() : -1;
	}

	/// <summary>命中处数（「声明类型全名 + 方法名」匹配）。</summary>
	public static int CallCount(
		IReadOnlyList<(int Offset, MethodBase Target)> calls, string declaringType, string name)
		=> calls.Count(c => c.Target.Name == name
			&& string.Equals(c.Target.DeclaringType?.FullName, declaringType, StringComparison.Ordinal));
}
