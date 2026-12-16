using System.Reflection;
using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 删除面扩展（Task 8）块引用计数的口径单测——锁住三个边界口径：
/// ①MINSERT 计 1（不按行×列实例展开）②嵌套 INSERT 按直接引用计 1（外层块多实例不传递展开）
/// ③非 INSERT 实体 / 空名不计、大小写不敏感合并。
/// 被测对象是 AcadRuntime 的私有静态 CountInserts（COM 遍历的单容器计数）——用假容器反射调用，
/// 不启 AutoCAD、不改生产代码（Task 8 双审在途）。
/// 不覆盖：计数**范围**（模型+活动纸面+非布局块定义；非活动布局不计）在 CountBlockReferences 内，
/// 需真机覆盖，见协议 §6 披露。
/// </summary>
public class BlockReferenceCountTests
{
    private static readonly MethodInfo CountInsertsMethod = typeof(AcadRuntime)
        .GetMethod("CountInserts", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException(
            "AcadRuntime.CountInserts(dynamic, Dictionary<string,int>) 未找到——私有计数函数改名或改签名，需同步本测试");

    public sealed class FakeEntity
    {
        public string? ObjectName { get; init; }
        public string? Name { get; init; }
    }

    public sealed class FakeSpace
    {
        private readonly FakeEntity[] _items;
        public FakeSpace(params FakeEntity[] items) => _items = items;
        public int Count => _items.Length;
        public FakeEntity Item(int index) => _items[index];
    }

    private static FakeEntity Insert(string name) => new() { ObjectName = "AcDbBlockReference", Name = name };
    private static FakeEntity MInsert(string name) => new() { ObjectName = "AcDbMInsertBlock", Name = name };

    /// <summary>按容器顺序把各容器的 INSERT 累加进同一计数表（等价 CountBlockReferences 的多容器遍历）。</summary>
    private static Dictionary<string, int> Tally(params FakeSpace[] spaces)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var space in spaces)
            CountInsertsMethod.Invoke(null, new object[] { space, counts });
        return counts;
    }

    [Fact]
    public void CountInserts_MInsert_CountsAsOneReference()
    {
        // 一个 MINSERT（行×列多实例）只计 1 次引用，不按实例数展开。
        var counts = Tally(new FakeSpace(MInsert("BLK-A")));
        Assert.Equal(1, counts["BLK-A"]);
        Assert.Single(counts);
    }

    [Fact]
    public void CountInserts_BlockReference_CountsAsOneReference()
    {
        var counts = Tally(new FakeSpace(Insert("BLK-A"), Insert("BLK-A")));
        Assert.Equal(2, counts["BLK-A"]);
    }

    [Fact]
    public void CountInserts_NestedInsertInBlockDefinition_CountsAsDirectReferenceWithoutTransitiveExpansion()
    {
        // 外层块 BLK-OUT 在模型空间被插 3 次；BLK-OUT 的块定义里有 1 个 BLK-IN 的 INSERT。
        // 口径＝直接引用计数：BLK-IN 计 1（不因外层 3 实例传递展开成 3）。
        var model = new FakeSpace(Insert("BLK-OUT"), Insert("BLK-OUT"), Insert("BLK-OUT"));
        var outerDefinition = new FakeSpace(Insert("BLK-IN"));
        var counts = Tally(model, outerDefinition);
        Assert.Equal(3, counts["BLK-OUT"]);
        Assert.Equal(1, counts["BLK-IN"]);
    }

    [Fact]
    public void CountInserts_NonInsertEntities_AreNotCounted()
    {
        var counts = Tally(new FakeSpace(
            new FakeEntity { ObjectName = "AcDbLine", Name = "BLK-A" },
            new FakeEntity { ObjectName = "AcDbText", Name = "BLK-A" }));
        Assert.Empty(counts);
    }

    [Fact]
    public void CountInserts_EmptyOrNullName_IsNotCounted()
    {
        var counts = Tally(new FakeSpace(
            new FakeEntity { ObjectName = "AcDbBlockReference", Name = "" },
            new FakeEntity { ObjectName = "AcDbBlockReference", Name = null }));
        Assert.Empty(counts);
    }

    [Fact]
    public void CountInserts_SameBlockDifferentCase_MergesIntoOneKey()
    {
        var counts = Tally(new FakeSpace(Insert("blk-a"), Insert("BLK-A")));
        Assert.Single(counts);
        Assert.Equal(2, counts["Blk-A"]);   // 键大小写不敏感（OrdinalIgnoreCase）
    }
}
