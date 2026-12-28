// DWG 句柄引用流读取（TchRawPayload.HandleBytes；DwgStreamReaderBase.HandleReference 同构）：
//   首字节 form：高 4 位 code、低 4 位字节数；code<=5 直接绝对句柄（字节大端）；
//   code==0xA/0xC 为相对参考句柄偏移（此处以参考 0 处理，仅用于通用解析）。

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
