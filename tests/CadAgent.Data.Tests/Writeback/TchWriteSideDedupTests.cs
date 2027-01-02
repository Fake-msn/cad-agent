using System.Reflection;
using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Objects;
using CadAgent.Data.Writeback;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// G3-6 条件性最小去重（写侧按句柄去重）：
/// 同一非图形对象**实例**经两条入队路径可达时，写侧只写出一次（对象流按句柄唯一），
/// 且去重事件必须可观察（写侧 notify + 诊断通道 Notes）——不得静默丢对象。
/// 负向：读侧出现「Repeated handle found」/「TCH-READ-DEGRADED」（文件本身重复句柄）时仍必须 fail-closed，
/// 不得因去重而放行。
/// </summary>
public class TchWriteSideDedupTests
{
	private const string DictName = "CADAGENT_G36_DUP_DICT";
	private const string MatName = "CADAGENT_G36_DUP_MAT";

	private readonly ITestOutputHelper _output;

	public TchWriteSideDedupTests(ITestOutputHelper output)
	{
		this._output = output;
	}

	/// <summary>
	/// 合成夹具：同一个 <see cref="Material"/> 实例挂在同一字典的两个不同条目名下（两条入队路径）。
	/// 公有 <c>CadDictionary.Add</c> 会触发 <c>CadDocument.AddCadObject</c>，同一实例第二次注册直接抛
	/// （读侧构建的文档模型不走该注册，故真实标本里同一实例可以挂在两个条目下）；
	/// 这里用反射把第二条条目塞进私有 <c>_entries</c>，复刻「同一实例经两条路径可达」的模型形态。
	/// </summary>
	private static (CadDocument Doc, Material Material) BuildSharedEntryDocument()
	{
		var doc = new CadDocument();
		doc.Header.Version = ACadVersion.AC1027;

		var dict = new CadDictionary(DictName);
		var material = new Material(MatName);
		dict.Add(MatName + "_A", material);
		doc.RootDictionary.Add(dict);

		FieldInfo entriesField = typeof(CadDictionary).GetField("_entries", BindingFlags.NonPublic | BindingFlags.Instance)!;
		var entries = (Dictionary<string, NonGraphicalObject>)entriesField.GetValue(dict)!;
		entries.Add(MatName + "_B", material);
		return (doc, material);
	}

	private static void ForceHandle(CadObject obj, ulong handle)
	{
		FieldInfo field = typeof(CadObject).GetField("<Handle>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!;
		field.SetValue(obj, handle);
	}

	private static void ForceOwner(CadObject obj, IHandledCadObject owner)
	{
		FieldInfo field = typeof(CadObject).GetField("<Owner>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!;
		field.SetValue(obj, owner);
	}

	/// <summary>
	/// 夹具（I1）：**同一句柄、两个不同实例**——同一字典的两个条目各指向一个**不同的**
	/// <see cref="Material"/> 实例，但两个实例的句柄被强制成同一个。
	/// 这就是「文件本身重复句柄」在写侧的表现：去重口径是「同句柄 + 同一实例」，故此处**不得**去重。
	/// 第二个实例不注册进文档（<c>CadDocument.AddCadObject</c> 会重新分配句柄），
	/// 用反射设句柄/Owner 并塞进字典私有 <c>_entries</c>，与本文件既有反射技巧同源。
	/// </summary>
	private static (CadDocument Doc, Material First, Material Second) BuildSameHandleTwoInstanceDocument()
	{
		var doc = new CadDocument();
		doc.Header.Version = ACadVersion.AC1027;

		var dict = new CadDictionary(DictName);
		var first = new Material(MatName + "_A");
		dict.Add(MatName + "_A", first);
		doc.RootDictionary.Add(dict);

		var second = new Material(MatName + "_B");
		ForceHandle(second, first.Handle);
		ForceOwner(second, dict);

		FieldInfo entriesField = typeof(CadDictionary).GetField("_entries", BindingFlags.NonPublic | BindingFlags.Instance)!;
		var entries = (Dictionary<string, NonGraphicalObject>)entriesField.GetValue(dict)!;
		entries.Add(MatName + "_B", second);

		return (doc, first, second);
	}

	/// <summary>对照夹具：两个字典各挂一个**不同**的 <see cref="Material"/> 实例（两条路径、两个句柄）。</summary>
	private static (CadDocument Doc, Material Material) BuildDistinctInstanceDocument()
	{
		var doc = new CadDocument();
		doc.Header.Version = ACadVersion.AC1027;

		var dict = new CadDictionary(DictName);
		var material = new Material(MatName);
		dict.Add(MatName + "_A", material);
		doc.RootDictionary.Add(dict);

		var other = new CadDictionary(DictName + "_OTHER");
		other.Add(new Material(MatName + "_OTHER"));
		doc.RootDictionary.Add(other);
		return (doc, material);
	}

	private static (List<string> Notifications, string Path) WriteToTemp(CadDocument doc)
	{
		string path = Path.Combine(Path.GetTempPath(), $"g36-dedup-{Guid.NewGuid():N}.dwg");
		var notifications = new List<string>();
		using (FileStream fs = File.Create(path))
		{
			var writer = new DwgWriter(fs, doc);
			writer.OnNotification += (_, e) => notifications.Add(e.Message ?? string.Empty);
			writer.Write();
		}

		return (notifications, path);
	}

	/// <summary>
	/// 正向（合成夹具，零标本）：同一实例经两条入队路径可达 → 写侧只写一次、不得抛重复键；
	/// 去重事件必须 notify（<c>TCH-DUP-ENQUEUE-SKIP</c>）且带十六进制句柄/类型/两次来源。
	/// </summary>
	[Fact]
	public void Write_SameInstanceReachableViaTwoPaths_WritesOnceAndNotifiesDedup()
	{
		(CadDocument doc, Material material) = BuildSharedEntryDocument();
		(List<string> notifications, string path) = WriteToTemp(doc);
		try
		{
			foreach (string note in notifications)
			{
				this._output.WriteLine(note);
			}

			string hex = $"handle=0x{material.Handle:X}";
			Assert.Contains(notifications, n => n.StartsWith("TCH-DUP-ENQUEUE-SKIP ", StringComparison.Ordinal));
			Assert.Contains(notifications, n => n.Contains(hex, StringComparison.Ordinal)
				&& n.Contains(typeof(Material).FullName!, StringComparison.Ordinal)
				&& n.Contains("again=", StringComparison.Ordinal));

			// 重复入队证据（Task 1 通道）仍须可见，去重不得把它吞掉
			Assert.Contains(notifications, n => n.StartsWith("TCH-DUP-ENQUEUE ", StringComparison.Ordinal));

			var readNotifications = new List<string>();
			using var reader = new DwgReader(path);
			reader.OnNotification += (_, e) => readNotifications.Add(e.Message ?? string.Empty);
			CadDocument back = reader.Read();

			// 对象守恒：输出里该句柄的对象恰好一份（既没被去重抹掉，也没写出重复句柄文件）
			Assert.Single(DwgWriteDropPolicy.AllObjects(back).OfType<Material>().Where(m => m.Handle == material.Handle));
			Assert.DoesNotContain(readNotifications, n => n.Contains("Repeated handle found", StringComparison.Ordinal));
			Assert.NotNull(back.RootDictionary.GetEntry<CadDictionary>(DictName));
		}
		finally
		{
			File.Delete(path);
		}
	}

	/// <summary>去重事件 → Notes（纯函数，零标本）：必须点名句柄、类型与两次来源；同句柄多条通知合并为一条。</summary>
	[Fact]
	public void DescribeWriteSideDedupNotes_NamesHandleTypeAndBothSources()
	{
		IReadOnlyList<string> notes = TchWritebackService.DescribeWriteSideDedupNotes(new[]
		{
			"TCH-DUP-ENQUEUE handle=0x166 type=ACadSharp.Objects.Material first=a again=b count=2",
			"TCH-DUP-ENQUEUE-SKIP handle=0x166 type=ACadSharp.Objects.Material first=a again=b count=2",
			"TCH-DUP-ENQUEUE-SKIP handle=0x166 type=ACadSharp.Objects.Material first=a again=c count=3",
		});

		string note = Assert.Single(notes);
		Assert.Contains("0x166", note, StringComparison.Ordinal);
		Assert.Contains("ACadSharp.Objects.Material", note, StringComparison.Ordinal);
		Assert.Contains("首次来源=a", note, StringComparison.Ordinal);
		Assert.Contains("再次来源=b", note, StringComparison.Ordinal);

		Assert.Empty(TchWritebackService.DescribeWriteSideDedupNotes(Array.Empty<string>()));
		Assert.Empty(TchWritebackService.DescribeWriteSideDedupNotes(null));
	}

	/// <summary>
	/// 承重安全断言（I1）：**同一句柄、两个不同实例**不得被去重——写出必须 fail-closed 且不产出可用文件。
	/// 这是「去重不得掩盖文件本身重复句柄」在写侧的表现：去重口径是「同句柄 + 同一实例」，
	/// 同句柄的不同实例必须继续走到 <c>registerObject</c> 的 <c>Map.Add</c> 重复键并抛错。
	/// 隔离分支：① 无 <c>TCH-DUP-ENQUEUE-SKIP</c>（证明去重分支未命中，不是被去重静默吞掉）；
	/// ② <c>TCH-DUP-ENQUEUE</c> 与 <c>TCH-DUP-REGISTER</c> 都在（证明两个实例都真入队、第二个真去注册）；
	/// ③ 抛的是重复键 <see cref="ArgumentException"/>（不是更早的 NRE / 未实现类型等无关失败）；
	/// ④ 目标路径上的字节流不是可读 DWG（读回必抛）——即**不产出可用文件**。
	/// </summary>
	[Fact]
	public void Write_SameHandleTwoDistinctInstances_IsNotDeduped_AndFailsClosedWithoutUsableOutput()
	{
		(CadDocument doc, Material first, Material second) = BuildSameHandleTwoInstanceDocument();
		Assert.NotSame(first, second);
		Assert.Equal(first.Handle, second.Handle);

		string path = Path.Combine(Path.GetTempPath(), $"g36-samehandle-{Guid.NewGuid():N}.dwg");
		var notifications = new List<string>();
		Exception? thrown = null;
		try
		{
			try
			{
				using (FileStream fs = File.Create(path))
				{
					var writer = new DwgWriter(fs, doc);
					writer.OnNotification += (_, e) => notifications.Add(e.Message ?? string.Empty);
					writer.Write();
				}
			}
			catch (Exception ex)
			{
				thrown = ex;
			}

			foreach (string note in notifications)
			{
				this._output.WriteLine(note);
			}

			// ① 去重分支未命中：同句柄不同实例不得被跳过（否则就是静默丢真实对象）
			Assert.DoesNotContain(notifications, n => n.StartsWith("TCH-DUP-ENQUEUE-SKIP ", StringComparison.Ordinal));

			// ② 两个实例都真入队、第二个真去注册（诊断证据不得被吞）
			string hex = $"handle=0x{first.Handle:X}";
			Assert.Contains(notifications, n => n.StartsWith("TCH-DUP-ENQUEUE ", StringComparison.Ordinal)
				&& n.Contains(hex, StringComparison.Ordinal));
			Assert.Contains(notifications, n => n.StartsWith("TCH-DUP-REGISTER ", StringComparison.Ordinal)
				&& n.Contains(hex, StringComparison.Ordinal));

			// ③ fail-closed：写侧重复键（不是无关失败）
			Assert.NotNull(thrown);
			Assert.IsType<ArgumentException>(thrown);
			Assert.Contains("same key", thrown!.Message, StringComparison.Ordinal);
			Assert.Contains($"Key: {first.Handle}", thrown.Message, StringComparison.Ordinal);

			// ④ 不产出可用文件：写崩后的字节流不得是可读 DWG
			Assert.ThrowsAny<Exception>(() =>
			{
				using var reader = new DwgReader(path);
				reader.Read();
			});
		}
		finally
		{
			File.Delete(path);
		}
	}

	/// <summary>对象守恒/不误去重：两条路径指向**不同句柄**的实例时不得去重，各写一次。</summary>
	[Fact]
	public void Write_TwoDistinctHandles_AreNotDeduped()
	{
		(CadDocument doc, Material material) = BuildDistinctInstanceDocument();
		(List<string> notifications, string path) = WriteToTemp(doc);
		try
		{
			Assert.DoesNotContain(notifications, n => n.StartsWith("TCH-DUP-ENQUEUE", StringComparison.Ordinal));

			using var reader = new DwgReader(path);
			CadDocument back = reader.Read();
			Assert.Equal(2, DwgWriteDropPolicy.AllObjects(back).OfType<Material>().Count(m => m.Name.StartsWith(MatName, StringComparison.Ordinal)));
			Assert.Contains(DwgWriteDropPolicy.AllObjects(back).OfType<Material>(), m => m.Handle == material.Handle);
		}
		finally
		{
			File.Delete(path);
		}
	}
}
