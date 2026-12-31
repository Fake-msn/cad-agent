using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ACadSharp.IO;

/// <summary>
/// 写侧无写出实现的对象（目前 VisualStyle）原始字节直通写回提供器（CadAgent 补丁，非上游代码）。
/// 镜像 <see cref="DwgReader.RawObjectPayloads"/>：按对象句柄给出读取期捕获的原始对象数据区，
/// 供 <c>DwgObjectWriter</c> 在整文件重写时原样写回（句柄与字典条目引用保持不变）。
/// </summary>
public sealed class RawObjectWriteback
{
	private readonly Dictionary<ulong, TchRawPayload> _byHandle = new();

	/// <summary>写侧原始对象载荷（键：对象句柄）。</summary>
	public IReadOnlyDictionary<ulong, TchRawPayload> ByHandle => this._byHandle;

	/// <summary>追加一条直通载荷；同句柄重复即拒绝（fail-closed）。</summary>
	public void Add(TchRawPayload payload)
	{
		this._byHandle.Add(payload.Handle, payload);
	}

	/// <summary>按句柄取载荷；无载荷返回 null（写侧不得整批放行未知对象）。</summary>
	public TchRawPayload? Get(ulong handle)
	{
		return this._byHandle.TryGetValue(handle, out TchRawPayload? payload) ? payload : null;
	}

	/// <summary>文档 → 写回载荷 的弱关联表（并行写不同文档互不干扰）。</summary>
	private static readonly ConditionalWeakTable<CadDocument, RawObjectWriteback> _byDocument = new();

	/// <summary>把载荷提供器挂到待写出的文档上（仅对该文档实例生效）。</summary>
	public static void Attach(CadDocument document, RawObjectWriteback writeback)
	{
		_byDocument.Remove(document);
		_byDocument.Add(document, writeback);
	}

	/// <summary>解除文档与写回载荷的关联。</summary>
	public static void Detach(CadDocument document)
	{
		_byDocument.Remove(document);
	}

	/// <summary>取文档当前挂载的直通载荷提供器；未挂载返回 null（写侧按原行为处理）。</summary>
	public static RawObjectWriteback? For(CadDocument document)
	{
		return _byDocument.TryGetValue(document, out RawObjectWriteback? writeback) ? writeback : null;
	}
}
