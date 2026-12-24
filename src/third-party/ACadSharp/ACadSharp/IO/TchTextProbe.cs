using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ACadSharp.IO.DWG.DwgStreamReaders;

namespace ACadSharp.IO
{
	/// <summary>天正（TCH_*/TDb*）文本流探针（CadAgent 补丁，非上游代码）。
	/// 用 ACadSharp 自带位读器从捕获的文本段字节里顺序读出 ReadVariableText 串。</summary>
	public static class TchTextProbe
	{
		public static List<string> ReadAllStrings(ACadVersion version, byte[] textBytes, int maxStrings = 20000)
		{
			var result = new List<string>();
			if (textBytes == null || textBytes.Length == 0)
				return result;

			var stream = new MemoryStream(textBytes, writable: false);
			var reader = DwgStreamReaderBase.GetStreamHandler(version, stream, Encoding.Unicode);
			long totalBits = (long)textBytes.Length * 8;

			for (int i = 0; i < maxStrings && reader.PositionInBits() < totalBits; i++)
			{
				long before = reader.PositionInBits();
				try
				{
					string s = reader.ReadVariableText();
					result.Add(s);
				}
				catch
				{
					break;
				}
				if (reader.PositionInBits() <= before)
					break;
			}
			return result;
		}
	}
}
