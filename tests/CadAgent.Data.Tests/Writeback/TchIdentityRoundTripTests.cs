using System.Security.Cryptography;
using ACadSharp.IO;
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
	/// Ruling 1：写侧对象队列重复句柄（Gate 0 的 elec01 现象：Material 同句柄入队两次）→ fail-closed：
	/// Ok=false、Reason 说明 duplicate handle 语义、不得留下半成品输出文件。
	/// </summary>
	[SkippableFact]
	public void WriteIdentity_Elec01_DuplicateHandle_FailsClosed()
	{
		string? src = TarchSpecimens.ElecTdbe01();
		Skip.If(src is null, "标本不在场");
		string tmpSrc = TempCopy(src!), tmpOut = TempPath(".dwg");
		try
		{
			var outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
			this._output.WriteLine($"outcome ok={outcome.Ok} reason={outcome.Reason}");
			Assert.False(outcome.Ok, "elec01 写侧存在重复句柄，必须 fail-closed");
			Assert.False(string.IsNullOrWhiteSpace(outcome.Reason));
			Assert.Contains("duplicate handle", outcome.Reason!, StringComparison.OrdinalIgnoreCase);
			Assert.False(File.Exists(tmpOut), "fail-closed 不得留下半成品输出文件");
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
