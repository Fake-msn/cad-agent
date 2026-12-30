// DWG 句柄引用流读取（TchRawPayload.HandleBytes）。首字节 form：高 4 位 code、低 4 位字节数。
// 与上游 DwgStreamReaderBase.HandleReference 的关系（**并非完全同构**，此处显式钉住语义选择）：
//   - code<=5：直接绝对句柄（字节大端）——与上游 `code <= 0x5` 直读一致。
//   - code==0xA：上游为 `referenceHandle + offset`；本实现以参考 0 处理 → 返回 offset（val），
//     与上游「参考句柄为 0」时的结果一致。
//   - code==0xC：上游为 `referenceHandle - offset`，参考句柄为 0 时是**无符号下溢**（巨大值）；
//     本实现显式取 0（= 空句柄）。这是一次有意的语义选择，由 TchSpaceDecoderTests 的
//     Decode_LegacyV5_HandleFormBranches_* 用例钉住。
//   - 其余 code（6..9、0xB、0xD..0xF）：无标本，fail-closed 返回 null。

namespace CadAgent.Core.Cad.Tarch;

internal sealed class TchHandleReader
{
    private readonly byte[] _data;
    private int _pos;

    private TchHandleReader(byte[] data) => _data = data;

    public static TchHandleReader? Create(byte[]? handleBytes) =>
        handleBytes is { Length: > 0 } ? new TchHandleReader(handleBytes) : null;

    public ulong? ReadHandle()
    {
        if (_pos >= _data.Length) return null;
        byte form = _data[_pos++];
        int code = form >> 4;
        int counter = form & 0x0F;
        if (_pos + counter > _data.Length) return null;
        ulong val = 0;
        for (int i = 0; i < counter; i++) val = (val << 8) | _data[_pos++];
        return code switch
        {
            <= 5 => val,
            0xA => val,
            0xC => 0UL,
            _ => null,
        };
    }
}
