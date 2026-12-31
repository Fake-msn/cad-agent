using System.Collections;
using System.Reflection;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Data.Tests.Tarch;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写回 P1 计划 Task 1 的 Gate 0 可复跑探针。
/// G0-1：AcDbObjects section 是否压缩 + TCH 载荷在文件中的绝对偏移能否落到页数据区 → 决定「原位补丁」分支。
/// G0-2：DwgWriter 整文件重写对非 TCH 实体的 identity 往返保真 + TCH 类定义存活 + TCH 图元能否进入文档模型。
/// G0-3（写侧三流钩子可行性）是静态结论，落在 outputs/tch-writeback-acceptance/gate0/report.md。
/// 证据写入 outputs/tch-writeback-acceptance/gate0/probe-{key}-{g01|g02}.txt（gitignored）。
/// </summary>
public class Gate0ProbeTests
{
	private const string ObjectsSection = "AcDb:AcDbObjects"; // DwgSectionDefinition.AcDbObjects（internal）

	/// <summary>AC18/AC21 共用页头长度：decryptDataSection 连读 8 个 raw long。</summary>
	private const int PageHeaderSize = 0x20;

	private readonly ITestOutputHelper _output;

	public Gate0ProbeTests(ITestOutputHelper output)
	{
		this._output = output;
	}

	private static string? Specimen(string key) => key switch
	{
		"s1-ac1027" => TarchSpecimens.ArchS1(),
		"s3-ac1018" => TarchSpecimens.ArchS3(),
		"elec01-ac1018" => TarchSpecimens.ElecTdbe01(),
		"elec02-ac1027" => TarchSpecimens.ElecTdbe02(),
		_ => null,
	};

	private void Record(StringBuilder sb, string line)
	{
		this._output.WriteLine(line);
		sb.AppendLine(line);
	}

	private static void Flush(string key, string tag, StringBuilder sb)
	{
		string dir = Path.Combine(TarchGolden.RepoRoot(), "outputs", "tch-writeback-acceptance", "gate0");
		Directory.CreateDirectory(dir);
		File.WriteAllText(Path.Combine(dir, $"probe-{key}-{tag}.txt"), sb.ToString(), Encoding.UTF8);
	}

	private static object? GetProp(object obj, string name)
	{
		PropertyInfo? p = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
		return p?.GetValue(obj);
	}

	private static object? GetFileHeader(DwgReader reader)
	{
		FieldInfo? f = typeof(DwgReader).GetField("_fileHeader", BindingFlags.NonPublic | BindingFlags.Instance);
		return f?.GetValue(reader);
	}

	private static int IndexOf(byte[] haystack, byte[] needle)
	{
		if (needle.Length == 0 || haystack.Length < needle.Length)
		{
			return -1;
		}

		int last = haystack.Length - needle.Length;
		for (int i = 0; i <= last; i++)
		{
			bool match = true;
			for (int j = 0; j < needle.Length; j++)
			{
				if (haystack[i + j] != needle[j])
				{
					match = false;
					break;
				}
			}

			if (match)
			{
				return i;
			}
		}

		return -1;
	}

	private static List<string> Histogram(IEnumerable<Entity> entities)
	{
		return entities
			.GroupBy(e => e.GetType().Name)
			.Select(g => $"{g.Key}={g.Count()}")
			.OrderBy(s => s, StringComparer.Ordinal)
			.ToList();
	}

	private static List<string> TarchClassNames(CadDocument doc)
	{
		return doc.Classes
			.Where(c => TchRawPayloadCapture.IsTarchLike(c.DxfName))
			.Select(c => c.DxfName)
			.OrderBy(n => n, StringComparer.Ordinal)
			.ToList();
	}

	private static List<string> TextValues(CadDocument doc)
	{
		return doc.Entities
			.Select(e => e switch
			{
				TextEntity t => "T:" + t.Value,
				MText m => "M:" + m.Value,
				_ => null,
			})
			.Where(s => s is not null)
			.Select(s => s!)
			.OrderBy(s => s, StringComparer.Ordinal)
			.ToList();
	}

	private static int CountUnknownEntities(CadDocument doc)
	{
		int count = doc.Entities.Count(e => e is UnknownEntity);
		foreach (BlockRecord record in doc.BlockRecords)
		{
			count += record.Entities.Count(e => e is UnknownEntity);
		}

		return count;
	}

	private sealed record PageRange(long DataStart, long DataEnd, bool IsEmpty, ulong CompressedSize, ulong DecompressedSize, ulong Checksum, int PageNumber);

	/// <summary>G0-1：AcDbObjects 未压缩 + TCH 载荷绝对偏移落在页数据区（原位补丁前提）。</summary>
	[SkippableTheory]
	[InlineData("s1-ac1027")]
	[InlineData("s3-ac1018")]
	[InlineData("elec01-ac1018")]
	[InlineData("elec02-ac1027")]
	public void G0_1_AcDbObjects_Uncompressed_And_PayloadOffsets_MapToPages(string key)
	{
		string? src = Specimen(key);
		Skip.If(src is null, $"标本不在场: {key}");

		var sb = new StringBuilder();
		byte[] file = File.ReadAllBytes(src!);

		using var reader = new DwgReader(src!);
		CadDocument doc = reader.Read();

		object? header = GetFileHeader(reader);
		Assert.NotNull(header);

		var descriptors = (IDictionary?)GetProp(header!, "Descriptors");
		Assert.NotNull(descriptors);
		object? descriptor = descriptors![ObjectsSection];
		Assert.NotNull(descriptor);

		bool isCompressed = (bool)GetProp(descriptor!, "IsCompressed")!;
		int compressedCode = (int)GetProp(descriptor!, "CompressedCode")!;
		int encrypted = (int)GetProp(descriptor!, "Encrypted")!;
		object? encoding = GetProp(descriptor!, "Encoding");
		ulong decompressedSize = (ulong)GetProp(descriptor!, "DecompressedSize")!;
		List<object> pages = ((IEnumerable)GetProp(descriptor!, "LocalSections")!).Cast<object>().ToList();

		var ranges = new List<PageRange>();
		foreach (object page in pages)
		{
			long seeker = (long)GetProp(page, "Seeker")!;
			ulong comp = (ulong)GetProp(page, "CompressedSize")!;
			ulong decomp = (ulong)GetProp(page, "DecompressedSize")!;
			bool empty = (bool)GetProp(page, "IsEmpty")!;
			ulong checksum = (ulong)GetProp(page, "Checksum")!;
			int pageNumber = (int)GetProp(page, "PageNumber")!;
			ranges.Add(new PageRange(seeker + PageHeaderSize, seeker + PageHeaderSize + (long)comp, empty, comp, decomp, checksum, pageNumber));
		}

		this.Record(sb, $"G0-1 {key}: version={doc.Header.Version} fileBytes={file.Length} section={ObjectsSection}");
		this.Record(sb, $"  isCompressed={isCompressed} compressedCode={compressedCode} encrypted={encrypted} encoding={encoding ?? "null"} decompressedSize={decompressedSize} pages={pages.Count}");
		foreach (PageRange r in ranges.Take(6))
		{
			this.Record(sb, $"  page#{r.PageNumber} data=[{r.DataStart},{r.DataEnd}) comp={r.CompressedSize} decomp={r.DecompressedSize} empty={r.IsEmpty} checksum=0x{r.Checksum:X8}");
		}

		List<TchRawPayload> payloads = reader.TchPayloads.Items
			.Where(p => p.RawBytes.Length >= 64)
			.Take(200)
			.ToList();
		Skip.If(payloads.Count == 0, $"标本无 TCH 载荷: {key}");

		int probed = 0;
		int degenerate = 0;
		int hits = 0;
		int hitsInside = 0;
		int hitsOutside = 0;
		long firstHit = -1;

		foreach (TchRawPayload p in payloads)
		{
			byte[] needle = new byte[24];
			Array.Copy(p.RawBytes, 8, needle, 0, needle.Length);
			if (needle.Distinct().Count() < 8)
			{
				degenerate++;
				continue;
			}

			probed++;
			int idx = IndexOf(file, needle);
			if (idx < 0)
			{
				continue;
			}

			hits++;
			if (firstHit < 0)
			{
				firstHit = idx;
			}

			if (ranges.Any(r => !r.IsEmpty && idx >= r.DataStart && idx < r.DataEnd))
			{
				hitsInside++;
			}
			else
			{
				hitsOutside++;
			}
		}

		// 搜索器自检：命中/不命中都必须成立，否则上面的命中率无判别力。
		byte[] selfHaystack = new byte[64];
		byte[] selfNeedle = new byte[24];
		for (int i = 0; i < selfNeedle.Length; i++)
		{
			selfNeedle[i] = (byte)((i * 7) + 3);
		}

		Array.Copy(selfNeedle, 0, selfHaystack, 20, selfNeedle.Length);
		Assert.Equal(20, IndexOf(selfHaystack, selfNeedle));
		Assert.Equal(-1, IndexOf(selfHaystack, new byte[24]));

		// 变异对照：改动窗口中一个字节后必须搜不到（证明命中不是低熵巧合）。
		if (probed > 0)
		{
			byte[] mutated = new byte[24];
			Array.Copy(payloads[0].RawBytes, 8, mutated, 0, mutated.Length);
			if (mutated.Distinct().Count() >= 8)
			{
				mutated[5] = (byte)(mutated[5] ^ 0xFF);
				this.Record(sb, $"  mutationControl: mutatedNeedleFound={IndexOf(file, mutated) >= 0}");
			}
		}

		this.Record(sb, $"  payloadsProbed={probed} degenerateSkipped={degenerate} verbatimHits={hits} hitsInsideObjectsPages={hitsInside} hitsOutside={hitsOutside} firstHitOffset={firstHit}");
		Flush(key, "g01", sb);

		// 结论钉死：AcDbObjects 走 LZ77 → 原位字节补丁不可行，只能整段/整文件重写。
		Assert.True(isCompressed, $"{key}: AcDbObjects 未压缩（compressedCode={compressedCode}）→ 原位补丁分支需重新评估");
		Assert.True(hits == 0, $"{key}: {hits} 个 TCH 载荷字节窗口在文件中原样出现，与压缩结论矛盾，需复核");
	}

	/// <summary>G0-2：整文件重写的 identity 往返 + TCH 类定义存活 + TCH 图元能否进入文档模型。</summary>
	[SkippableTheory]
	[InlineData("s1-ac1027")]
	[InlineData("s3-ac1018")]
	[InlineData("elec01-ac1018")]
	[InlineData("elec02-ac1027")]
	public void G0_2_DwgWriter_RoundTrips_NonTch_Entities_And_TchClasses(string key)
	{
		string? src = Specimen(key);
		Skip.If(src is null, $"标本不在场: {key}");

		string tmpOut = Path.Combine(Path.GetTempPath(), $"g02-{key}-{Guid.NewGuid():N}.dwg");
		var sb = new StringBuilder();
		try
		{
			using var reader = new DwgReader(src!);
			CadDocument doc = reader.Read();

			ACadVersion version = doc.Header.Version;
			int tchBefore = reader.TchPayloads.Items.Count;
			List<Entity> nonTch = doc.Entities.Where(e => e is not UnknownEntity).ToList();
			List<string> histBefore = Histogram(nonTch);
			List<ulong> handlesBefore = nonTch.Select(e => e.Handle).OrderBy(h => h).ToList();
			List<string> tchClassesBefore = TarchClassNames(doc);
			int classesBefore = doc.Classes.Count();
			List<string> textBefore = TextValues(doc);

			this.Record(sb, $"G0-2 {key}: version={version} modelSpaceEntities={doc.Entities.Count()} nonTch={nonTch.Count} tchPayloads={tchBefore} classes={classesBefore} tchClasses={tchClassesBefore.Count}");
			this.Record(sb, $"  histBefore={string.Join(",", histBefore)}");

			// 文档模型侧：TCH 图元是否可物化（决定整文件重写分支能否保住 TCH）。
			using (var keep = new DwgReader(src!))
			{
				keep.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
				CadDocument kept = keep.Read();
				this.Record(sb, $"  keepUnknownEntities: unknownEntitiesInDocument={CountUnknownEntities(kept)} tchPayloads={keep.TchPayloads.Items.Count}");
			}

			try
			{
				using (FileStream fs = File.Create(tmpOut))
				{
					new DwgWriter(fs, doc).Write();
				}
			}
			catch (Exception ex)
			{
				this.Record(sb, $"  WRITE-FAILED: {ex.GetType().FullName}: {ex.Message}");
				FieldInfo? objsField = typeof(CadDocument).GetField("_cadObjects", BindingFlags.NonPublic | BindingFlags.Instance);
				int objCount = (objsField?.GetValue(doc) as ICollection)?.Count ?? -1;
				this.Record(sb, $"  documentObjects={objCount}");
				System.Text.RegularExpressions.Match dup = System.Text.RegularExpressions.Regex.Match(ex.Message, @"Key: (\d+)");
				if (dup.Success && ulong.TryParse(dup.Groups[1].Value, out ulong dupHandle))
				{
					CadObject? obj = doc.GetCadObject(dupHandle);
					this.Record(sb, $"  duplicateHandle={dupHandle} type={obj?.GetType().FullName} objectName={obj?.ObjectName} isEntity={obj is Entity}");
				}

				this.Record(sb, $"  stack: {ex.StackTrace}");
				Flush(key, "g02", sb);

				// 已知阻塞：写侧对象队列出现重复句柄（Material），registerObject 的 Map.Add 抛。
				// 钉住该失败形态——写前去重闸或写侧修复落地后本断言会转红，提示同步更新。
				Assert.IsType<ArgumentException>(ex);
				Assert.Contains("same key", ex.Message, StringComparison.OrdinalIgnoreCase);
				return;
			}

			long outLen = new FileInfo(tmpOut).Length;

			using var re = new DwgReader(tmpOut);
			CadDocument doc2 = re.Read();

			int tchAfter = re.TchPayloads.Items.Count;
			List<Entity> nonTch2 = doc2.Entities.Where(e => e is not UnknownEntity).ToList();
			List<string> histAfter = Histogram(nonTch2);
			List<ulong> handlesAfter = nonTch2.Select(e => e.Handle).OrderBy(h => h).ToList();
			List<string> tchClassesAfter = TarchClassNames(doc2);
			int classesAfter = doc2.Classes.Count();

			this.Record(sb, $"  outBytes={outLen} versionAfter={doc2.Header.Version} modelSpaceEntities={doc2.Entities.Count()} nonTch={nonTch2.Count} tchPayloadsAfter={tchAfter} classes={classesAfter} tchClasses={tchClassesAfter.Count}");
			this.Record(sb, $"  histAfter={string.Join(",", histAfter)}");

			List<string> textAfter = TextValues(doc2);
			List<string> lostText = textBefore.Except(textAfter).ToList();
			List<string> newText = textAfter.Except(textBefore).ToList();
			this.Record(sb, $"  textValues: before={textBefore.Count} after={textAfter.Count} lostOnlyBefore={lostText.Count} newOnlyAfter={newText.Count}");
			foreach (string s in lostText.Take(3))
			{
				this.Record(sb, $"    lost: {s}");
			}

			foreach (string s in newText.Take(3))
			{
				this.Record(sb, $"    new: {s}");
			}

			Flush(key, "g02", sb);

			Assert.Equal(version, doc2.Header.Version);
			Assert.Equal(histBefore, histAfter);
			Assert.Equal(handlesBefore, handlesAfter);
			Assert.Equal(tchClassesBefore, tchClassesAfter);

			// AC1018 写侧已知有损（见 AcadDwgSnapshotTests CJK 实证），只记录不判定；AC1024+ 必须保真。
			if (version >= ACadVersion.AC1024)
			{
				Assert.Equal(textBefore, textAfter);
			}
			Assert.True(tchAfter == 0, $"{key}: 写回后仍捕获到 {tchAfter} 个 TCH 载荷（预期 0：当前写器对 UnknownEntity 直接丢弃）");
		}
		finally
		{
			if (File.Exists(tmpOut))
			{
				File.Delete(tmpOut);
			}
		}
	}
}
