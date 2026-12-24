using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ACadSharp.IO.DWG.DwgStreamReaders;

namespace ACadSharp.IO
{
	/// <summary>天正（TCH_*/TDb*）主数据流探针（CadAgent 补丁，非上游代码）。
	/// 用 ACadSharp 自带位读器，从跳过前 N 字节处按位读取若干原始原语，帮助对齐 V10 布局。</summary>
	public static class TchMainProbe
	{
		public static string Peek(ACadVersion version, byte[] main, int skipBytes, int count)
		{
			var sb = new StringBuilder();
			var stream = new MemoryStream(main, writable: false);
			var r = DwgStreamReaderBase.GetStreamHandler(version, stream, Encoding.Unicode);
			for (int i = 0; i < skipBytes; i++)
				r.ReadByte();

			long p0 = r.PositionInBits();
			sb.AppendLine($"after skip {skipBytes} bytes, bitpos={p0}");

			// 备份位置以便各试各的
			// (1) BitLong
			{
				var st2 = new MemoryStream(main, writable: false);
				var r2 = DwgStreamReaderBase.GetStreamHandler(version, st2, Encoding.Unicode);
				for (int i = 0; i < skipBytes; i++) r2.ReadByte();
				sb.Append("BitLong x8:");
				for (int i = 0; i < count; i++)
				{
					try { sb.Append(" " + r2.ReadBitLong() + "@" + r2.PositionInBits()); }
					catch (Exception e) { sb.Append(" ERR:" + e.GetType().Name); break; }
				}
				sb.AppendLine();
			}
			// (2) BitShort
			{
				var st2 = new MemoryStream(main, writable: false);
				var r2 = DwgStreamReaderBase.GetStreamHandler(version, st2, Encoding.Unicode);
				for (int i = 0; i < skipBytes; i++) r2.ReadByte();
				sb.Append("BitShort x8:");
				for (int i = 0; i < count; i++)
				{
					try { sb.Append(" " + r2.ReadBitShort() + "@" + r2.PositionInBits()); }
					catch (Exception e) { sb.Append(" ERR:" + e.GetType().Name); break; }
				}
				sb.AppendLine();
			}
			// (3) BitDouble
			{
				var st2 = new MemoryStream(main, writable: false);
				var r2 = DwgStreamReaderBase.GetStreamHandler(version, st2, Encoding.Unicode);
				for (int i = 0; i < skipBytes; i++) r2.ReadByte();
				sb.Append("BitDouble x6:");
				for (int i = 0; i < count; i++)
				{
					try { sb.Append(" " + r2.ReadBitDouble() + "@" + r2.PositionInBits()); }
					catch (Exception e) { sb.Append(" ERR:" + e.GetType().Name); break; }
				}
				sb.AppendLine();
			}
			// (4) 顺序模型 trace: TEntityFields count → XDataMap 类型码 → double 值 → ver2 → ...
			{
				var st2 = new MemoryStream(main, writable: false);
				var r2 = DwgStreamReaderBase.GetStreamHandler(version, st2, Encoding.Unicode);
				for (int i = 0; i < skipBytes; i++) r2.ReadByte();
				sb.Append("TRACE:");
				try
				{
					sb.Append(" count=" + r2.ReadBitLong() + "@" + r2.PositionInBits());
					sb.Append(" type=" + r2.ReadBitLong() + "@" + r2.PositionInBits());
					sb.Append(" dbl=" + r2.ReadBitDouble() + "@" + r2.PositionInBits());
					sb.Append(" byte=" + r2.ReadByte() + "@" + r2.PositionInBits());
					sb.Append(" byte2=" + r2.ReadByte() + "@" + r2.PositionInBits());
					sb.Append(" p3=" + r2.Read3BitDouble() + "@" + r2.PositionInBits());
					sb.Append(" bitShort=" + r2.ReadBitShort() + "@" + r2.PositionInBits());
				}
				catch (Exception e) { sb.Append(" ERR:" + e.GetType().Name); }
				sb.AppendLine();
			}
			return sb.ToString();
		}

		/// <summary>V5 规格 TEntityBase::DwgInFields 阶梯探针（AC1018 旧格式）：ver<7。</summary>
		public static string V5Trace(ACadVersion version, byte[] main)
		{
			var sb = new StringBuilder();
			var r = DwgStreamReaderBase.GetStreamHandler(version, new MemoryStream(main, false), Encoding.ASCII);
			int ver = r.ReadByte();
			sb.Append($" ver={ver}@{r.PositionInBits()}");
			if (ver < 7)
			{
				if (ver > 1) sb.Append($" d8={r.ReadBitDouble()}@{r.PositionInBits()}");
				if (ver > 2) sb.Append($" d10={r.ReadBitDouble()}@{r.PositionInBits()}");
				if (ver > 3)
				{
					int tbf = r.ReadByte();
					sb.Append($" tbf={tbf}@{r.PositionInBits()}");
				}
				if (ver > 4)
				{
					sb.Append($" at TEntityFields @{r.PositionInBits()}");
					int c = r.ReadBitLong();
					sb.Append($" fieldCnt={c}@{r.PositionInBits()}");
				}
				if (ver > 5)
				{
					// TDbXDataMap::dwgInFields（V5 同构）：readString 拿串 → key/type/value 循环到 END
					try
					{
						string first = r.ReadVariableText();
						sb.Append($" | XD0='{first}'@{r.PositionInBits()}");
						for (int g = 0; g < 30; g++)
						{
							string k = r.ReadVariableText();
							sb.Append($" | XDk='{k}'");
							if (k == "TDBXDATAMAP_BLOCK_END_") break;
							int ty = r.ReadBitLong();
							sb.Append($" ty={ty}");
							switch (ty)
							{
								case 3: sb.Append($" v={r.ReadBitLong()}"); break;
								case 5: sb.Append($" v={r.ReadBitDouble()}"); break;
								case 8: sb.Append($" s='{r.ReadVariableText()}'"); break;
								case 0x4005: case 0x4006: sb.Append($" p3={r.Read3BitDouble()}"); break;
								case 0x4007: case 0x4008: sb.Append($" vec={r.Read3BitDouble()}"); break;
								case 0x4009: sb.Append($" s2='{r.ReadVariableText()}'"); break;
								default: sb.Append(" (unknown ty)"); g = 99; break;
							}
						}
					}
					catch (Exception ex) { sb.Append($" | XD ERR:{ex.GetType().Name}"); }
				}

				// —— TDbDimension2 own 层（V5）——
				int ver2 = r.ReadByte();
				sb.Append($" | ver2={ver2}@{r.PositionInBits()}");
				if (ver2 < 2)
				{
					sb.Append($" origin={r.Read3BitDouble()}@{r.PositionInBits()}");
					sb.Append($" d140={r.ReadBitDouble()}@{r.PositionInBits()}");
					sb.Append($" d148={r.ReadBitDouble()}@{r.PositionInBits()}");
					// 接着 V5 TDbDimension2 余下: readHardPointerId(句柄流) → n=readUShort → n×double → flags
					try
					{
						int n = r.ReadBitShort();
						sb.Append($" n={n}");
						double sum = 0;
						for (int k = 0; k < n; k++) sum += r.ReadBitDouble();
						sb.Append($" sum={sum}");
						int fl = r.ReadBitShort();
						sb.Append($" fl={fl}@{r.PositionInBits()}");
						if ((fl & 2) != 0)
						{
							int c = r.ReadBitShort();
							sb.Append($" ptN={c}");
							for (int k = 0; k < c; k++) { int kk = r.ReadBitShort(); var p2 = r.Read2RawDouble(); if (k < 3) sb.Append($" [{kk}:{p2}]"); }
						}
						if ((fl & 4) != 0)
						{
							int c = r.ReadBitShort();
							sb.Append($" textN={c}");
							for (int k = 0; k < c; k++) { int kk = r.ReadBitShort(); string sv = r.ReadVariableText(); sb.Append($" [{kk}:'{sv}']"); }
						}
						if ((fl & 0x80) != 0)
						{
							int c = r.ReadBitShort();
							sb.Append($" assocN={c}");
							double s2 = 0;
							for (int k = 0; k < c; k++) s2 += r.ReadBitDouble();
							sb.Append($" assocSum={s2}@{r.PositionInBits()}");
						}
					}
					catch (Exception ex) { sb.Append($" tail ERR:{ex.GetType().Name}"); }
				}
			}
			return sb.ToString();
		}

		/// <summary>用 ACadSharp 句柄流位读器读取若干 HandleReference。</summary>
		public static string PeekHandles(ACadVersion version, byte[] handleBytes, int count)
		{
			var sb = new StringBuilder();
			var stream = new MemoryStream(handleBytes, writable: false);
			var r = DwgStreamReaderBase.GetStreamHandler(version, stream, Encoding.Unicode);
			for (int i = 0; i < count; i++)
			{
				try
				{
					ulong h = r.HandleReference();
					sb.Append($" [{i}] h={h:X} @{r.PositionInBits()}");
				}
				catch (Exception e) { sb.Append($" [{i}] ERR:{e.GetType().Name}"); break; }
			}
			return sb.ToString();
		}
	}
}
