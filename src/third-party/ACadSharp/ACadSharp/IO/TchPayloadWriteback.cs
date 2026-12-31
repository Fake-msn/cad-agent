using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ACadSharp.IO;

/// <summary>
/// 天正（TCH_*/TDb*）未列图元写侧原始负载提供器（CadAgent 补丁，非上游代码）。
/// 镜像 <see cref="TchRawPayloadCapture"/>：按对象句柄给出读取期捕获的原始负载，
/// 供 <c>DwgObjectWriter</c> 在整文件重写时把整段对象数据区原样写回（identity 往返）。
/// </summary>
public sealed class TchPayloadWriteback
{
	private readonly Dictionary<ulong, TchRawPayload> _byHandle = new();

	/// <summary>写侧载荷（键：对象句柄）。</summary>
	public IReadOnlyDictionary<ulong, TchRawPayload> ByHandle => this._byHandle;

	/// <summary>追加一条写回载荷；同句柄重复即拒绝（fail-closed）。</summary>
	public void Add(TchRawPayload payload)
	{
		this._byHandle.Add(payload.Handle, payload);
	}

	/// <summary>按句柄取载荷；无载荷返回 null（写侧不得整批放行 UnknownEntity）。</summary>
	public TchRawPayload? Get(ulong handle)
	{
		return this._byHandle.TryGetValue(handle, out TchRawPayload? payload) ? payload : null;
	}

	/// <summary>文档 → 写回载荷 的弱关联表（避免全局可变状态；并行写不同文档互不干扰）。</summary>
	private static readonly ConditionalWeakTable<CadDocument, TchPayloadWriteback> _byDocument = new();

	/// <summary>把载荷提供器挂到待写出的文档上（仅对该文档实例生效）。</summary>
	public static void Attach(CadDocument document, TchPayloadWriteback writeback)
	{
		_byDocument.Remove(document);
		_byDocument.Add(document, writeback);
	}

	/// <summary>解除文档与写回载荷的关联。</summary>
	public static void Detach(CadDocument document)
	{
		_byDocument.Remove(document);
	}

	/// <summary>取文档当前挂载的写回载荷提供器；未挂载返回 null（写侧按原行为丢弃 UnknownEntity）。</summary>
	public static TchPayloadWriteback? For(CadDocument document)
	{
		return _byDocument.TryGetValue(document, out TchPayloadWriteback? writeback) ? writeback : null;
	}
}
