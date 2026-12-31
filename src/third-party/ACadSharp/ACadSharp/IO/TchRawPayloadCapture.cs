using System.Collections.Generic;

namespace ACadSharp.IO;

/// <summary>天正（TCH_*/TDb*）未列对象读取期原始负载（CadAgent 补丁，非上游代码）。</summary>
/// <param name="Handle">对象句柄（十六进制原文由调用方格式化）。</param>
/// <param name="DxfClassName">DXF 类名原文（如 TCH_DRAWINGNAME）。</param>
/// <param name="RawBytes">对象数据区原始字节（口径由金标 rawBytesLen 校准）。</param>
/// <param name="LayerHandle">图层句柄（图元才有；非图元为 null）。</param>
/// <param name="ClassBytes">类数据区原始字节（R2010+ 三流分离时捕获）。</param>
/// <param name="EntityMode">实体空间归属模式（0=块内实体（OwnerBlockHandle 非空）/ 1=图纸空间 / 2=模型空间，取自实体模板）。</param>
/// <param name="OwnerBlockHandle">归属块记录句柄（块内实体非空；模型/图纸空间实体为 null）。</param>
/// <param name="MainStreamBits">主数据流位长（对象起点到文本流起点；R2010+ 无文本流时到句柄流前 1 位文本标志；旧版为到句柄区起点）。未捕获为 0。</param>
/// <param name="TextStreamBits">文本流位长（R2010+ 三流分离；旧版无独立文本流为 0）。未捕获为 0。</param>
/// <param name="HandleStreamBits">句柄流位长（含尾部填充位，即 R2010+ 的 MC 值）。未捕获为 0。</param>
/// <param name="ClassDataStartBits">类数据起点相对对象数据起点（RawBytes 首字节）的位偏移；<c>ClassBytes</c> 第 k 位对应 <c>RawBytes</c> 第 <c>ClassDataStartBits + k</c> 位（二者相差 bit 级对齐，非字节对齐）。未捕获为 0（处理时按未捕获 fail-closed）。（CadAgent 补丁，非上游代码）</param>
public sealed record TchRawPayload(ulong Handle, string DxfClassName, byte[] RawBytes, ulong? LayerHandle, byte[]? TextBytes = null, byte[]? HandleBytes = null, byte[]? ClassBytes = null, byte EntityMode = 0, ulong? OwnerBlockHandle = null, long MainStreamBits = 0, long TextStreamBits = 0, long HandleStreamBits = 0, long ClassDataStartBits = 0);

/// <summary>天正原始负载捕获容器（读取期收集，随 <see cref="DwgReader.TchPayloads"/> 暴露）。</summary>
public sealed class TchRawPayloadCapture
{
	private readonly List<TchRawPayload> _items = new();
	private readonly List<TchRawPayload> _objects = new();

	/// <summary>按读取顺序排列的捕获项（图元口径；金标 census 总体）。</summary>
	public IReadOnlyList<TchRawPayload> Items => _items;

	/// <summary>非图元 TCH/TDB 对象捕获项（如全局配置 TDbConfig；与图元 Items 分离）。</summary>
	public IReadOnlyList<TchRawPayload> Objects => _objects;

	/// <summary>追加一条捕获项。</summary>
	public void Add(TchRawPayload payload) => _items.Add(payload);

	/// <summary>追加一条非图元对象捕获项。</summary>
	public void AddObject(TchRawPayload payload) => _objects.Add(payload);

	/// <summary>天正类名判定：TCH_*/TDB*/TARCH* 前缀或包含 TARCH/TIANZHENG（大写不敏感）。</summary>
	public static bool IsTarchLike(string name)
	{
		if (string.IsNullOrEmpty(name))
			return false;

		var up = name.Trim().ToUpperInvariant();
		return up.StartsWith("TCH_") || up.StartsWith("TDB") || up.StartsWith("TARCH")
			|| up.Contains("TARCH") || up.Contains("TIANZHENG");
	}
}

/// <summary>DXF 路径最小捕获：未列实体组码对（本切片不解码，只作证据）。</summary>
public sealed record TchDxfCode(int Code, string Value);

/// <summary>DXF 路径最小捕获：未列实体完整组码序列（CadAgent 补丁，非上游代码）。</summary>
public sealed record TchDxfPayload(string DxfClassName, IReadOnlyList<TchDxfCode> Codes);
