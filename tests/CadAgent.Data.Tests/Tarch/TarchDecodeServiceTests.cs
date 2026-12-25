// 天正解码单对象兜底（spec §6 错误路径）
// 钉死 TarchDecodeService.DecodeOne 的逐对象容错契约：损坏对象（参数级异常）→ 兜底记录
// 带 "decode-error: " + 异常类型名；同批后续对象照常解码（批次存活），异常绝不穿透出解码口。

using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TarchDecodeServiceTests
{
    // 合成 AC1018 内联代最小可解码负载（BitShort8 长度 + 字节 + 结尾 null 三段）：
    // 属性名 "PIPE_SYSTEM_NAME" + GBK 值 污水(CE DB CB AE) + 证据门 "TDBXDATAMAP_BLOCK_BEGIN_"。
    private static readonly byte[] GoodPayload =
    {
        0x44, 0x54, 0x12, 0x54, 0x11, 0x57, 0xD4, 0xD6, 0x54, 0xD5, 0x11, 0x53, 0x57, 0xD3, 0x90, 0x53,
        0x51, 0x40, 0x10, 0x5C, 0xED, 0xBC, 0xBA, 0xE0, 0x04, 0x65, 0x51, 0x11, 0x09, 0x61, 0x11, 0x05,
        0x51, 0x05, 0x35, 0x05, 0x41, 0x7D, 0x09, 0x31, 0x3D, 0x0D, 0x2D, 0x7D, 0x09, 0x15, 0x1D, 0x25,
        0x39, 0x7C, 0x00,
    };

    [Fact]
    public void DecodeOne_BrokenObject_FallsBackAndBatchSurvives()
    {
        // 损坏记录：类名 null → ClassifyTarchClass 的 Trim() 抛 NullReferenceException →
        // 兜底记录（Other/空正文/空属性/"none" 代际 + decode-error 告警），不向批次抛出。
        var broken = new TchRawPayload(0xDEAD, null!, new byte[] { 0x01, 0x02 }, null);
        var good = new TchRawPayload(0xBEEF, "TCH_SPACE", GoodPayload, null);

        // 与 DecodeFile 同形的逐条回路：坏对象不得中断好对象的解码。
        var results = new List<TarchDecodedRecord>
        {
            TarchDecodeService.DecodeOne(broken, "DEAD", null),
            TarchDecodeService.DecodeOne(good, "BEEF", null),
        };

        TarchDecodedRecord fallback = results[0];
        Assert.Equal("DEAD", fallback.Handle);
        Assert.Equal(TarchEntityKind.Other, fallback.Kind);
        Assert.Equal("none", fallback.Generation);
        Assert.Empty(fallback.TextItems);
        Assert.Empty(fallback.Properties);
        Assert.Equal("decode-error: NullReferenceException", Assert.Single(fallback.Warnings));

        // 批次存活：其后对象照常解码出真记录（非兜底、无 decode-error）。
        TarchDecodedRecord ok = results[1];
        Assert.Equal("BEEF", ok.Handle);
        Assert.Equal("TCH_SPACE", ok.DxfClass);
        Assert.Equal(TarchEntityKind.Space, ok.Kind);
        Assert.Equal("污水", ok.Properties["PIPE_SYSTEM_NAME"]);
        Assert.DoesNotContain(ok.Warnings, w => w.StartsWith("decode-error: ", StringComparison.Ordinal));
    }

    [SkippableFact]
    public void DecodeFile_AssignsSpace_BlockVsModel()
    {
        var path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var records = TarchDecodeService.DecodeFile(path!);
        var inBlock = records.Single(r => r.Handle == "1D4F");
        Assert.Equal("block:R54QA3H5", inBlock.Space);
        var model = records.Single(r => r.Handle == "12");
        Assert.Null(model.Space);
    }

    // Task 3 review ruling 闭合：ACadSharp readEntityMode 契约 —— entmode=0 不适用于
    // *MODEL_SPACE/*PAPER_SPACE 块定义内实体，模型/图纸空间实体不会被误标成 "block:*Model_Space"。
    // 语料断言：arch-s1 解码记录中不得出现 Space 含 *Model_Space / *Paper_Space 的记录。
    [SkippableFact]
    public void DecodeFile_SpaceNeverModelOrPaperSpaceBlock()
    {
        var path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var records = TarchDecodeService.DecodeFile(path!);
        Assert.NotEmpty(records);
        Assert.DoesNotContain(records, r => r.Space is not null
            && (r.Space.Contains("*Model_Space", StringComparison.OrdinalIgnoreCase)
                || r.Space.Contains("*Paper_Space", StringComparison.OrdinalIgnoreCase)));
    }
}
