// TDbConfig（TCH_DBCONFIG）全局配置最小解码：房间显示方式（+0x34）与面积精度（+0x1f8）。
// RE 依据：docs/superpowers/specs/2026-12-29-tch-space-config-handles-holes-design.md §2
//   - TDbConfig::dwgInFields @0x1c246800；GetSpaceDispMode @0x1c034d30（+0x34）；
//     GetSpaceAreaPrecision @0x1c081a10（+0x1f8）；GetDwgGlobal @0x1c245b00（NOD 字典查找）。
//   - 非图元对象单流（AC1027 带文本流存串；legacy 内联串），版本 4..11 解码到 +0x1f8 即可；
//     版本 <4 fail-closed（无标本；上层回退默认 1 / 2 位）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchGlobalConfig(
    int Version, int RoomDisplayFlag, int AreaPrecision, uint ConfigFlags = 0)
{
    public static readonly TchGlobalConfig Default = new(0, 1, 2);

    /// <summary>TDbConfig +0x4c bit5：单剖切控制（TDbStair::ExplodeOrDraw2d 2DFlag=3 分支）。</summary>
    public bool SingleSectionControl => ((ConfigFlags >> 5) & 1u) != 0;
}

public static class TchConfigDecoder
{
    public static TchGlobalConfig? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            var tr = textStream is { Length: > 0 } ? new TchBitReader(textStream) : null;
            string? ReadStr() => tr is not null ? TchPayloadCodec.ReadUtf16String(tr) : TchPayloadCodec.ReadInlineAnsi(r);

            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 4 || ver >= 12) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null || TchPayloadCodec.ReadBitDouble(r) is null) return null;
            if (r.ReadBitShort() is null) return null;
            if (r.ReadBits(8) is null || r.ReadBits(8) is null) return null;
            if (r.ReadBits(8) is not ulong dispRaw || dispRaw > 0xFF) return null;
            if (r.ReadBits(8) is null) return null;
            int displayFlag = (int)dispRaw;
            if (ver < 7) return new TchGlobalConfig(ver, displayFlag, 2);

            if (TchPayloadCodec.ReadBitDouble(r) is null || TchPayloadCodec.ReadBitDouble(r) is null) return null;
            if (r.ReadBits(8) is null || r.ReadBits(8) is null) return null;
            if (r.ReadBitLong() is not long flagsRaw) return null;
            uint configFlags = unchecked((uint)flagsRaw);
            if (TchPayloadCodec.ReadBitDouble(r) is null || TchPayloadCodec.ReadBitDouble(r) is null) return null;
            for (int i = 0; i < 12; i++) if (ReadStr() is null) return null;
            for (int i = 0; i < 12; i++) if (TchPayloadCodec.ReadBitDouble(r) is null) return null;
            // v>=5: 2 hard pointers (handle stream ignored)
            for (int i = 0; i < 4; i++) if (ReadStr() is null) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null || TchPayloadCodec.ReadBitDouble(r) is null) return null;
            for (int i = 0; i < 2; i++) if (ReadStr() is null) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null || TchPayloadCodec.ReadBitDouble(r) is null) return null;
            for (int i = 0; i < 8; i++) if (r.ReadBits(1) is null) return null; // +0x160..17c 8 bool
            // v>=6: 8 hard pointers (handle stream ignored)
            for (int i = 0; i < 8; i++) if (r.ReadBitShort() is null) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null; // +0x1f0
            if (r.ReadBits(8) is not ulong precisionRaw || precisionRaw > 8) return null;
            return new TchGlobalConfig(ver, displayFlag, (int)precisionRaw, configFlags);
        }
        catch
        {
            return null;
        }
    }
}
