using System.Security.Cryptography;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写回 P1 Task 4：identity 往返门（源 DWG → 副本 → 整文件重写 → 我方 DwgReader 再读回）。
/// 判据：TCH 载荷 RawBytes/ClassBytes/TextBytes/HandleBytes 逐字节相等（不得放宽）。
/// 暂存输出全部走 Path.GetTempPath()；标本目录只读，不落任何文件。
/// </summary>
public class TchIdentityRoundTripTests
{
	private readonly ITestOutputHelper _output;

	public TchIdentityRoundTripTests(ITestOutputHelper output)
	{
		this._output = output;
	}

	private static string TempCopy(string src)
	{
		string dst = Path.Combine(Path.GetTempPath(), $"tch-id-src-{Guid.NewGuid():N}.dwg");
		File.Copy(src, dst);
		return dst;
	}

	private static string TempPath(string ext)
	{
		return Path.Combine(Path.GetTempPath(), $"tch-id-out-{Guid.NewGuid():N}{ext}");
	}

	private static string Sha256(string path)
	{
		using var sha = SHA256.Create();
		using var fs = File.OpenRead(path);
		return Convert.ToHexString(sha.ComputeHash(fs));
	}

	private static void AssertTchPayloadsByteIdentical(string sourceDwg, string outputDwg, ITestOutputHelper output)
	{
		using var a = new DwgReader(sourceDwg);
		a.Read();
		using var b = new DwgReader(outputDwg);
		b.Read();

		var byHandleB = b.TchPayloads.Items.ToDictionary(p => p.Handle);
		output.WriteLine($"source tch payloads={a.TchPayloads.Items.Count} output tch payloads={b.TchPayloads.Items.Count}");
		Assert.NotEmpty(a.TchPayloads.Items);

		// 回归（终审 Finding 2）：输出载荷句柄集合必须与源完全相等——不缺（下方逐条断言）也不多（不得残留无源载荷）
		List<ulong> srcHandles = a.TchPayloads.Items.Select(p => p.Handle).OrderBy(h => h).ToList();
		List<ulong> outHandles = b.TchPayloads.Items.Select(p => p.Handle).OrderBy(h => h).ToList();
		Assert.Equal(srcHandles, outHandles);

		foreach (var p in a.TchPayloads.Items)
		{
			Assert.True(byHandleB.TryGetValue(p.Handle, out var q), $"写回后缺少 TCH 载荷句柄 {p.Handle:X}（{p.DxfClassName}）");
			Assert.Equal(p.RawBytes, q!.RawBytes);
			Assert.Equal(p.ClassBytes, q.ClassBytes);
			Assert.Equal(p.TextBytes, q.TextBytes);
			Assert.Equal(p.HandleBytes, q.HandleBytes);
		}
	}

	/// <summary>brief Step 1 指定用例：s3（AC1018）identity 往返。</summary>
	[SkippableFact]
	public void WriteIdentity_Ac1018_TchPayloadsSurviveByteForByte()
	{
		string? src = TarchSpecimens.ArchS3();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath(".dwg");
		string shaBefore = Sha256(src!);
		try
		{
			var outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
			Assert.True(outcome.Ok, outcome.Reason);
			Assert.Equal(outcome.TchExpected, outcome.TchWritten);

			AssertTchPayloadsByteIdentical(tmpSrc, tmpOut, this._output);
			Assert.Equal(shaBefore, Sha256(src!));
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>brief Step 5：s1（AC1027）identity 往返（三流分离路）。</summary>
	[SkippableFact]
	public void WriteIdentity_Ac1027_TchPayloadsSurviveByteForByte()
	{
		string? src = TarchSpecimens.ArchS1();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath(".dwg");
		string shaBefore = Sha256(src!);
		try
		{
			var outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
			Assert.True(outcome.Ok, outcome.Reason);
			Assert.Equal(outcome.TchExpected, outcome.TchWritten);

			AssertTchPayloadsByteIdentical(tmpSrc, tmpOut, this._output);
			Assert.Equal(shaBefore, Sha256(src!));
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>
	/// G3-6 去重后：elec01 的同一 <c>Material</c> 实例经两个字典入队（写侧多路径入队），
	/// 按句柄去重后必须写回成功、对象守恒（written == expected）且载荷逐字节相等；
	/// 去重事件必须留在 Notes（不得静默丢对象）。
	/// （原断言「必须 fail-closed」因本任务的行为变更而更新：Task 1 已取证根因为写侧多路径入队，
	///   文件本身无重复句柄——读侧告警 0 条，故去重是正确的最小修复；
	///   文件本身重复句柄的 fail-closed 由读侧重复句柄闸另行钉住，见 TchReadSideDuplicateGateTests。）
	/// </summary>
	[SkippableFact]
	public void WriteIdentity_Elec01_WriteSideMultiPathEnqueue_IsDeduped()
	{
		string? src = TarchSpecimens.ElecTdbe01();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath(".dwg");
		try
		{
			var outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
			Assert.True(outcome.Ok, outcome.Reason);
			Assert.Equal(outcome.TchExpected, outcome.TchWritten);
			Assert.Contains(outcome.Notes, n => n.StartsWith("写侧按句柄去重", StringComparison.Ordinal));

			AssertTchPayloadsByteIdentical(tmpSrc, tmpOut, this._output);
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>源 DWG 只读不变量：服务读取副本，源文件字节（SHA256）写前写后一致。</summary>
	[SkippableFact]
	public void WriteIdentity_SourceIsNeverModified()
	{
		string? src = TarchSpecimens.ArchS3();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath(".dwg");
		string sourceSha = Sha256(src!);
		string copySha = Sha256(tmpSrc);
		try
		{
			var outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			Assert.True(outcome.Ok, outcome.Reason);
			Assert.Equal(sourceSha, Sha256(src!));
			Assert.Equal(copySha, Sha256(tmpSrc));
		}
		finally
		{
			File.Delete(tmpSrc);
			File.Delete(tmpOut);
		}
	}

	/// <summary>
	/// 捕获侧补记三流位长（Ruling 3）：R2010+ 主/文本/句柄三段之和 = 对象数据区位数 -（文本标志 16 或 32 位 + 存在位 1）；
	/// AC1018 无独立文本流：主数据 + 句柄 = 对象数据区全部位数。
	/// </summary>
	[SkippableFact]
	public void SourcePayloads_StreamBitLengthsAreConsistent()
	{
		string? s3 = TarchSpecimens.ArchS3();
		string? s1 = TarchSpecimens.ArchS1();
		Skip.If(s3 is null && s1 is null, "标本不在场");

		if (s3 is not null)
		{
			using var reader = new DwgReader(s3);
			var doc = reader.Read();
			Assert.Equal(ACadSharp.ACadVersion.AC1018, doc.Header.Version);
			Assert.NotEmpty(reader.TchPayloads.Items);
			foreach (var p in reader.TchPayloads.Items)
			{
				long total = (long)p.RawBytes.Length * 8;
				Assert.Equal(0, p.TextStreamBits);
				Assert.True(p.MainStreamBits > 0, $"handle {p.Handle:X} mainBits={p.MainStreamBits}");
				Assert.True(p.HandleStreamBits > 0, $"handle {p.Handle:X} handleBits={p.HandleStreamBits}");
				Assert.Equal(total, p.MainStreamBits + p.HandleStreamBits);
			}
		}

		if (s1 is not null)
		{
			using var reader = new DwgReader(s1);
			var doc = reader.Read();
			Assert.Equal(ACadSharp.ACadVersion.AC1027, doc.Header.Version);
			Assert.NotEmpty(reader.TchPayloads.Items);
			foreach (var p in reader.TchPayloads.Items)
			{
				long total = (long)p.RawBytes.Length * 8;
				Assert.True(p.MainStreamBits > 0, $"handle {p.Handle:X} mainBits={p.MainStreamBits}");
				Assert.True(p.HandleStreamBits > 0, $"handle {p.Handle:X} handleBits={p.HandleStreamBits}");
				long gap = total - (p.MainStreamBits + p.TextStreamBits + p.HandleStreamBits);
				Assert.True(gap == 17 || gap == 33, $"handle {p.Handle:X} main={p.MainStreamBits} text={p.TextStreamBits} handle={p.HandleStreamBits} total={total} gap={gap}");
			}
		}
	}

	/// <summary>
	/// 终审 Finding 1（零标本）：outputDwg == sourceDwg（含 Windows 下大小写不同但指向同一文件）→
	/// 必须 fail-closed（原件只读），源文件字节/SHA256 不变，不产出任何输出；
	/// 该护栏位于共享 Write 路径，WriteIdentity / WriteWithPlan（空计划与非空计划）全部生效。
	/// 哨兵文件不是合法 DWG，用于证明拒绝发生在读写之前而非解析报错。
	/// </summary>
	[Fact]
	public void Write_OutputEqualsSource_FailsClosed_SourceUnchanged()
	{
		string path = TempPath(".dwg");
		byte[] sentinel = { 0x41, 0x43, 0x31, 0x30, 0x31, 0x38, 0x00, 0xFF, 0x42 };
		File.WriteAllBytes(path, sentinel);
		string shaBefore = Sha256(path);
		try
		{
			var identity = TchWritebackService.WriteIdentity(path, path);
			Assert.False(identity.Ok);
			Assert.Contains("原件只读", identity.Reason!);
			Assert.Equal(shaBefore, Sha256(path));
			Assert.Equal(sentinel, File.ReadAllBytes(path));

			var emptyPlan = TchWritebackService.WriteWithPlan(path, path, Array.Empty<TchWritebackPlan>());
			Assert.False(emptyPlan.Ok);
			Assert.Contains("原件只读", emptyPlan.Reason!);

			var withPlan = TchWritebackService.WriteWithPlan(
				path, path, new[] { new TchWritebackPlan("0", Array.Empty<TchFieldEdit>()) });
			Assert.False(withPlan.Ok);
			Assert.Contains("原件只读", withPlan.Reason!);

			if (OperatingSystem.IsWindows())
			{
				var caseVariant = TchWritebackService.WriteIdentity(path, path.ToUpperInvariant());
				Assert.False(caseVariant.Ok);
				Assert.Contains("原件只读", caseVariant.Reason!);
			}

			Assert.Equal(shaBefore, Sha256(path));
			Assert.Equal(sentinel, File.ReadAllBytes(path));
		}
		finally
		{
			File.Delete(path);
		}
	}

	/// <summary>
	/// 终审 Finding 2：写前闸反向检查——文档中存在无 TchRawPayload 的 UnknownEntity（非 TCH 代理对象等）时
	/// 必须被识别（写侧无载荷会静默丢弃，门禁② 快照排除 UnknownEntity 故不可见）；
	/// 从源载荷列表移除一条后，该句柄必须被报告；原始标本为 0 条（否则 identity 写回会被该闸拦下）。
	/// </summary>
	[SkippableFact]
	public void PreWriteGate_UnknownEntityWithoutPayload_IsReported()
	{
		string? src = TarchSpecimens.ArchS3();
		Skip.If(src is null, "标本不在场");
		using var reader = new DwgReader(src!);
		reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
		var doc = reader.Read();
		var payloads = reader.TchPayloads.Items;
		Assert.NotEmpty(payloads);

		Assert.Empty(TchWritebackService.findUnknownEntityHandlesWithoutPayload(doc, payloads));

		var dropped = payloads[0];
		var remaining = payloads.Skip(1).ToList();
		var flagged = TchWritebackService.findUnknownEntityHandlesWithoutPayload(doc, remaining);
		Assert.Contains(dropped.Handle, flagged);
	}

	/// <summary>源文件不存在 → fail-closed（Ok=false + Reason），且不产出输出文件。</summary>
	[Fact]
	public void WriteIdentity_MissingSource_FailsClosed()
	{
		string missing = Path.Combine(Path.GetTempPath(), $"tch-id-missing-{Guid.NewGuid():N}.dwg");
		string tmpOut = TempPath(".dwg");
		try
		{
			var outcome = TchWritebackService.WriteIdentity(missing, tmpOut);
			Assert.False(outcome.Ok);
			Assert.False(string.IsNullOrWhiteSpace(outcome.Reason));
			Assert.False(File.Exists(tmpOut));
		}
		finally
		{
			File.Delete(tmpOut);
		}
	}
}
