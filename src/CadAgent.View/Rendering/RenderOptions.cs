using System.Text.Json;
using System.Text.Json.Serialization;

namespace CadAgent.View.Rendering;

/// <summary>
/// 渲染阈值配置（项3 泛化 Task 3）：把 LOD/索引/缓存/交互/选中的硬编码阈值收敛为可注入记录。
/// 纯 C#（无 Avalonia 依赖）。默认值与旧常量逐值相等（默认零变化）；载入优先级 =
/// 内置默认 → JSON 文件（camelCase、部分覆盖、缺省字段保留默认）→ 测试 seam 直接注入（最高）。
/// 错误策略 fail-open：文件不存在/JSON 非法 → 默认 + 警告；越界字段逐字段回退各自默认并警告
/// （警告含字段名、原值与合法区间）。<see cref="Load"/> 永不抛异常（不阻断打开图纸）。
/// 全部记录采用属性初始化器（非位置主构造函数）——System.Text.Json 反序列化先跑属性初始化器
/// 再按 JSON 覆盖出现的字段，部分覆盖时缺省字段自然保留默认。
/// </summary>
public sealed record RenderOptions
{
    /// <summary>内置默认（与旧硬编码常量逐值相等）。</summary>
    public static RenderOptions Default { get; } = new();

    public IndexOptions Index { get; init; } = new();
    public QualityOptions Quality { get; init; } = new();
    public SelectionOptions Selection { get; init; } = new();
    public CacheOptions Cache { get; init; } = new();
    public InteractionOptions Interaction { get; init; } = new();
    public TextOptions Text { get; init; } = new();

    /// <summary>逐字段校验本实例：越界字段回退默认并追加警告（含字段名/原值/区间）。永不抛。</summary>
    public RenderOptionsLoadResult Validate()
    {
        var warnings = new List<string>();
        int minCells = Check("index.minCellsPerAxis", Index.MinCellsPerAxis, 1, 4096, 32, warnings);
        int maxCells = Check("index.maxCellsPerAxis", Index.MaxCellsPerAxis, minCells, 4096, 512, warnings);
        if (maxCells < minCells)
        {
            warnings.Add($"index.maxCellsPerAxis={maxCells} < minCellsPerAxis={minCells}, corrected to {minCells}");
            maxCells = minCells;
        }
        var index = new IndexOptions
        {
            MinCellsPerAxis = minCells,
            MaxCellsPerAxis = maxCells,
            MaxCellsPerItem = Check("index.maxCellsPerItem", Index.MaxCellsPerItem, 1, 1024, 64, warnings),
        };
        return new RenderOptionsLoadResult(new RenderOptions
        {
            Index = index,
            Quality = ValidateQuality(Quality, warnings),
            Selection = ValidateSelection(Selection, warnings),
            Cache = ValidateCache(Cache, warnings),
            Interaction = ValidateInteraction(Interaction, warnings),
            Text = ValidateText(Text, warnings),
        }, warnings);
    }

    /// <summary>
    /// 从 JSON 文件载入（camelCase、部分覆盖、允许注释/尾逗号）。
    /// path 空 → 默认无警告（env 未设语义）；文件缺失/非法 → 默认 + 警告（fail-open，不抛）。
    /// 部分覆盖经可空 DTO 逐字段叠加实现：System.Text.Json 对嵌套对象是<b>整体替换</b>
    /// （<c>{"quality":{"refined":{...}}}</c> 会以全零的 QualityThresholds 覆盖默认节，
    /// 属性初始化器只保「节缺失」的顶层默认），故先按字段可空 DTO 解析，再逐字段回落到默认值。
    /// </summary>
    public static RenderOptionsLoadResult Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new(Default, Array.Empty<string>());
        if (!File.Exists(path)) return new(Default, new[] { $"config not found: {path}" });
        try
        {
            var dto = JsonSerializer.Deserialize<RenderOptionsDto>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
            });
            if (dto is null) return new(Default, Array.Empty<string>()); // "null" 字面量 → 全默认
            return Overlay(dto).Validate();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new(Default, new[] { $"config invalid: {ex.Message}" });
        }
    }

    /// <summary>DTO → 生效值：字段缺失（null）逐字段取默认；DTO 节缺失同样回落默认节。</summary>
    private static RenderOptions Overlay(RenderOptionsDto dto)
    {
        var d = Default;
        return new RenderOptions
        {
            Index = new IndexOptions
            {
                MinCellsPerAxis = dto.Index?.MinCellsPerAxis ?? d.Index.MinCellsPerAxis,
                MaxCellsPerAxis = dto.Index?.MaxCellsPerAxis ?? d.Index.MaxCellsPerAxis,
                MaxCellsPerItem = dto.Index?.MaxCellsPerItem ?? d.Index.MaxCellsPerItem,
            },
            Quality = new QualityOptions
            {
                Refined = OverlayThresholds(dto.Quality?.Refined, d.Quality.Refined),
                Interactive = OverlayThresholds(dto.Quality?.Interactive, d.Quality.Interactive),
                Tier = OverlayTier(dto.Quality?.Tier, d.Quality.Tier),
            },
            Selection = new SelectionOptions
            {
                MaxPoints = dto.Selection?.MaxPoints ?? d.Selection.MaxPoints,
                MaxViewportFraction = dto.Selection?.MaxViewportFraction ?? d.Selection.MaxViewportFraction,
            },
            Cache = new CacheOptions
            {
                MarginPx = dto.Cache?.MarginPx ?? d.Cache.MarginPx,
                IdleRefineMs = dto.Cache?.IdleRefineMs ?? d.Cache.IdleRefineMs,
            },
            Interaction = new InteractionOptions
            {
                WheelZoomBase = dto.Interaction?.WheelZoomBase ?? d.Interaction.WheelZoomBase,
                PickTolerancePx = dto.Interaction?.PickTolerancePx ?? d.Interaction.PickTolerancePx,
            },
            Text = new TextOptions { WidthPerHeight = dto.Text?.WidthPerHeight ?? d.Text.WidthPerHeight },
        };
    }

    private static QualityThresholds OverlayThresholds(QualityThresholdsDto? dto, QualityThresholds d) => new()
    {
        HatchMinAreaPx2 = dto?.HatchMinAreaPx2 ?? d.HatchMinAreaPx2,
        HatchMaxPoints = dto?.HatchMaxPoints ?? d.HatchMaxPoints,
        TinyExtentPx = dto?.TinyExtentPx ?? d.TinyExtentPx,
        SimplifyStepPx = dto?.SimplifyStepPx ?? d.SimplifyStepPx,
        TextSkipBelowPx = dto?.TextSkipBelowPx ?? d.TextSkipBelowPx,
        TextSimplifyBelowPx = dto?.TextSimplifyBelowPx ?? d.TextSimplifyBelowPx,
    };

    /// <summary>Tier 节逐字段回落（切片 #4）：Large 节缺失整体回落默认档，存在则逐阈值叠加。</summary>
    internal static QualityTier OverlayTier(QualityTierDto? dto, QualityTier d) => new()
    {
        LargeMinItems = dto?.LargeMinItems ?? d.LargeMinItems,
        Large = dto?.Large is { } large
            ? new QualityOptions
            {
                Refined = OverlayThresholds(large.Refined, d.Large.Refined),
                Interactive = OverlayThresholds(large.Interactive, d.Large.Interactive),
            }
            : d.Large,
    };

    private static QualityOptions ValidateQuality(QualityOptions value, List<string> w)
    {
        var d = new QualityOptions();
        return new QualityOptions
        {
            Refined = ValidateThresholds("quality.refined", value.Refined, d.Refined, w),
            Interactive = ValidateThresholds("quality.interactive", value.Interactive, d.Interactive, w),
            Tier = ValidateTier(value.Tier, w),
        };
    }

    /// <summary>Tier 校验（切片 #4）：LargeMinItems 越界回退默认 0；Large 两档走阈值对偶不变式校验。</summary>
    private static QualityTier ValidateTier(QualityTier value, List<string> w)
    {
        var d = new QualityTier();
        return new QualityTier
        {
            LargeMinItems = Check("quality.tier.largeMinItems", value.LargeMinItems, 0, int.MaxValue, d.LargeMinItems, w),
            Large = new QualityOptions
            {
                Refined = ValidateThresholds("quality.tier.large.refined", value.Large.Refined, d.Large.Refined, w),
                Interactive = ValidateThresholds("quality.tier.large.interactive", value.Large.Interactive, d.Large.Interactive, w),
            },
        };
    }

    private static QualityThresholds ValidateThresholds(string name, QualityThresholds t, QualityThresholds d, List<string> w)
    {
        double skip = Check($"{name}.textSkipBelowPx", t.TextSkipBelowPx, 0.1, 32, d.TextSkipBelowPx, w);
        double simplify = Check($"{name}.textSimplifyBelowPx", t.TextSimplifyBelowPx, skip + 0.1, 64, d.TextSimplifyBelowPx, w);
        // M-3（Task3 复审）：大但合法的 skip 会把越界的 simplify 默认回顶挤到 ≤skip（矛盾对：
        // 简化带为空/倒挂）。校验后强制 simplify = max(skip+0.1, 默认) 并警告指明该修正
        // ——post-Validate 恒有对偶不变式 skip < simplify。
        if (simplify <= skip)
        {
            double corrected = Math.Max(skip + 0.1, d.TextSimplifyBelowPx);
            w.Add($"{name}.textSimplifyBelowPx={simplify} not above textSkipBelowPx={skip}, " +
                $"corrected to {corrected} (pair invariant skip<simplify)");
            simplify = corrected;
        }
        return new QualityThresholds
        {
            HatchMinAreaPx2 = Check($"{name}.hatchMinAreaPx2", t.HatchMinAreaPx2, 0.01, 4096, d.HatchMinAreaPx2, w),
            HatchMaxPoints = Check($"{name}.hatchMaxPoints", t.HatchMaxPoints, 1, 1_000_000, d.HatchMaxPoints, w),
            TinyExtentPx = Check($"{name}.tinyExtentPx", t.TinyExtentPx, 0.01, 16, d.TinyExtentPx, w),
            SimplifyStepPx = Check($"{name}.simplifyStepPx", t.SimplifyStepPx, 0.01, 16, d.SimplifyStepPx, w),
            TextSkipBelowPx = skip,
            TextSimplifyBelowPx = simplify,
        };
    }

    private static SelectionOptions ValidateSelection(SelectionOptions value, List<string> w)
    {
        var d = new SelectionOptions();
        return new SelectionOptions
        {
            MaxPoints = Check("selection.maxPoints", value.MaxPoints, 1, 1_000_000, d.MaxPoints, w),
            MaxViewportFraction = Check("selection.maxViewportFraction", value.MaxViewportFraction, 0.001, 1, d.MaxViewportFraction, w),
        };
    }

    private static CacheOptions ValidateCache(CacheOptions value, List<string> w)
    {
        var d = new CacheOptions();
        return new CacheOptions
        {
            MarginPx = Check("cache.marginPx", value.MarginPx, 0, 1024, d.MarginPx, w),
            IdleRefineMs = Check("cache.idleRefineMs", value.IdleRefineMs, 0, 5000, d.IdleRefineMs, w),
        };
    }

    private static InteractionOptions ValidateInteraction(InteractionOptions value, List<string> w)
    {
        var d = new InteractionOptions();
        return new InteractionOptions
        {
            WheelZoomBase = Check("interaction.wheelZoomBase", value.WheelZoomBase, 1.01, 4, d.WheelZoomBase, w),
            PickTolerancePx = Check("interaction.pickTolerancePx", value.PickTolerancePx, 0.1, 50, d.PickTolerancePx, w),
        };
    }

    private static TextOptions ValidateText(TextOptions value, List<string> w)
    {
        var d = new TextOptions();
        return new TextOptions { WidthPerHeight = Check("text.widthPerHeight", value.WidthPerHeight, 0.1, 2, d.WidthPerHeight, w) };
    }

    private static int Check(string name, int value, int min, int max, int fallback, List<string> warnings)
    {
        if (value < min || value > max) { warnings.Add($"{name}={value} out of [{min},{max}], using {fallback}"); return fallback; }
        return value;
    }

    private static double Check(string name, double value, double min, double max, double fallback, List<string> warnings)
    {
        if (!double.IsFinite(value) || value < min || value > max) { warnings.Add($"{name}={value} out of [{min},{max}], using {fallback}"); return fallback; }
        return value;
    }
}

/// <summary>载入/校验结果：生效 options + 逐字段警告（fail-open，永不为异常）。</summary>
public sealed record RenderOptionsLoadResult(RenderOptions Options, IReadOnlyList<string> Warnings);

/// <summary>空间索引格参数（RenderItemIndex）。</summary>
public sealed record IndexOptions
{
    public int MinCellsPerAxis { get; init; } = 32;
    public int MaxCellsPerAxis { get; init; } = 512;
    public int MaxCellsPerItem { get; init; } = 64;
}

/// <summary>两档 LOD 阈值（RenderItemDrawer）；默认即项3 T2 起的硬编码值。</summary>
public sealed record QualityOptions
{
    // 切片 #4：QualityOptions.Tier 与 QualityTier.Large 互为默认值（Large 档默认即默认档），
    // 两侧都用 `= new()` 会互相递归构造直至栈溢出（实测测试主机 Stack overflow 崩溃）。
    // 故 Tier 默认值惰性物化：new QualityTier() 只建 LargeMinItems+Large（Large 内嵌的 Tier
    // 同样惰性），任一方向构造链两步内终止；语义与 `= new()` 逐值相等（默认 LargeMinItems=0）。
    private QualityTier? _tier;

    public QualityThresholds Refined { get; init; } = new()
    {
        HatchMinAreaPx2 = 4, HatchMaxPoints = 2000, TinyExtentPx = 0.5,
        SimplifyStepPx = 0.5, TextSkipBelowPx = 2, TextSimplifyBelowPx = 6,
    };
    public QualityThresholds Interactive { get; init; } = new()
    {
        HatchMinAreaPx2 = 16, HatchMaxPoints = 500, TinyExtentPx = 1.0,
        SimplifyStepPx = 1.0, TextSkipBelowPx = 4, TextSimplifyBelowPx = 10,
    };

    /// <summary>分级阈值档（切片 #4）：默认 LargeMinItems=0 永不切档（默认零变化）。</summary>
    public QualityTier Tier
    {
        get => _tier ??= new QualityTier();
        init => _tier = value;
    }

    /// <summary>按质量档取阈值组。</summary>
    public QualityThresholds For(RenderQuality quality) => quality == RenderQuality.Refined ? Refined : Interactive;

    /// <summary>按展开图元数取生效档：命中大图档 → 该档阈值；否则本对象（默认零变化）。</summary>
    public QualityOptions ForTier(int expandedItems) =>
        Tier.LargeMinItems > 0 && expandedItems >= Tier.LargeMinItems ? Tier.Large : this;

    // 记录默认相等按字段逐个比较，惰性 _tier 未物化时为 null（语义=默认档但比较不等）——
    // 改为物化后比较，保持「Tier 默认即默认档」的值语义（with 表达式/拷贝构造不受影响）。
    // C1（Task6 复审）：QualityOptions.Tier ↔ QualityTier.Large 互嵌，比较/哈希若深挖一层以上
    // 会沿 Tier.Large.Tier.Large… 无限递归（StackOverflow，进程崩溃级）——Tier 侧由
    // QualityTier 的浅层 Equals/GetHashCode 截断（只比 LargeMinItems + Large 的两档阈值），
    // 本覆写在一层内终止；RenderOptions 等外层记录的合成相等性经此路径同样安全。
    public bool Equals(QualityOptions? other) =>
        ReferenceEquals(this, other)
        || (other is not null
            && Refined.Equals(other.Refined)
            && Interactive.Equals(other.Interactive)
            && Tier.Equals(other.Tier));

    public override int GetHashCode() => HashCode.Combine(Refined, Interactive, Tier);

    // C1 同链：记录合成 ToString 也会经 Tier.Large.Tier… 无限递归（xUnit 断言失败格式化即崩测试主机）——
    // 一并浅层化（只打一层，Tier 节只落 LargeMinItems + Large 两档，与 Equals/GetHashCode 同口径）。
    public override string ToString() =>
        $"QualityOptions {{ Refined = {Refined}, Interactive = {Interactive}, Tier = {Tier} }}";
}

/// <summary>分级阈值（切片 #4）：展开图元数 ≥ LargeMinItems 时切到 Large 档阈值；
/// 默认 0＝永不切档（默认零变化）；建议值由 PerfBaseline --calibrate 产出（只建议不自动应用）。
/// 序列化经 <see cref="QualityTierJsonConverter"/> 只落一层（Large 内嵌 Tier 无语义）。</summary>
[JsonConverter(typeof(QualityTierJsonConverter))]
public sealed record QualityTier
{
    public int LargeMinItems { get; init; } = 0;
    public QualityOptions Large { get; init; } = new();

    // C1（Task6 复审）：Large 是 QualityOptions 而 QualityOptions.Tier 又是 QualityTier——
    // 记录合成相等/哈希若逐层深挖（Large.Tier.Large.Tier…）必无限递归（StackOverflow，进程崩溃级）。
    // 浅层口径（与序列化一层分档一致）：只比 LargeMinItems + Large 的 Refined/Interactive 两档阈值，
    // Large 内嵌 Tier 节无一层语义、不进比较。QualityOptions.Equals/GetHashCode 经此截断后在一层内终止，
    // RenderOptions 等外层记录的合成相等性/哈希同样安全。
    public bool Equals(QualityTier? other) =>
        other is not null
        && LargeMinItems == other.LargeMinItems
        && Large.Refined.Equals(other.Large.Refined)
        && Large.Interactive.Equals(other.Large.Interactive);

    public override int GetHashCode() => HashCode.Combine(LargeMinItems, Large.Refined, Large.Interactive);

    // C1 同链：合成 ToString 走 Large.ToString() → QualityOptions.ToString() → Tier.ToString()… 同样无限递归——
    // 只打一层（Large 的两档阈值直落，不回穿 Large.Tier），与 Equals/GetHashCode 同口径。
    public override string ToString() =>
        $"QualityTier {{ LargeMinItems = {LargeMinItems}, Large = {{ Refined = {Large.Refined}, Interactive = {Large.Interactive} }} }}";
}

/// <summary>单档 LOD 阈值：Hatch 面积/点数、微图元尺寸、折线抽稀步长、文本跳过/简化字高。</summary>
public sealed record QualityThresholds
{
    public double HatchMinAreaPx2 { get; init; }
    public int HatchMaxPoints { get; init; }
    public double TinyExtentPx { get; init; }
    public double SimplifyStepPx { get; init; }
    public double TextSkipBelowPx { get; init; }
    public double TextSimplifyBelowPx { get; init; }
}

/// <summary>选中/高亮全细节预算（RenderItemDrawer.IsOverBudget）。</summary>
public sealed record SelectionOptions
{
    public int MaxPoints { get; init; } = 2000;
    public double MaxViewportFraction { get; init; } = 0.25;
}

/// <summary>位图平移缓存参数（DrawingCanvas）：外扩边距 + 静止精绘延时。</summary>
public sealed record CacheOptions
{
    public double MarginPx { get; init; } = 128;
    public int IdleRefineMs { get; init; } = 150;
}

/// <summary>交互参数（DrawingCanvas）：滚轮缩放底数 + 拾取容差（像素）。</summary>
public sealed record InteractionOptions
{
    public double WheelZoomBase { get; init; } = 1.2;
    public double PickTolerancePx { get; init; } = 5;
}

/// <summary>文本几何估算（命中盒/简化条/删除线共用）：每字符宽 = WidthPerHeight×字高。</summary>
public sealed record TextOptions
{
    public double WidthPerHeight { get; init; } = 0.6;
}

// ---- JSON 载入 DTO（字段级可空 = 「未提供」与「显式覆盖」可区分；仅 Load 内部使用）----

internal sealed record RenderOptionsDto
{
    public IndexOptionsDto? Index { get; init; }
    public QualityOptionsDto? Quality { get; init; }
    public SelectionOptionsDto? Selection { get; init; }
    public CacheOptionsDto? Cache { get; init; }
    public InteractionOptionsDto? Interaction { get; init; }
    public TextOptionsDto? Text { get; init; }
}

internal sealed record IndexOptionsDto
{
    public int? MinCellsPerAxis { get; init; }
    public int? MaxCellsPerAxis { get; init; }
    public int? MaxCellsPerItem { get; init; }
}

internal sealed record QualityOptionsDto
{
    public QualityThresholdsDto? Refined { get; init; }
    public QualityThresholdsDto? Interactive { get; init; }
    public QualityTierDto? Tier { get; init; }
}

internal sealed record QualityTierDto
{
    public int? LargeMinItems { get; init; }
    public QualityOptionsDto? Large { get; init; }
}

/// <summary>
/// <see cref="QualityTier"/> 的 System.Text.Json 转换器（切片 #4）：分档只一层——
/// 写出 <c>{ largeMinItems, large: { refined, interactive } }</c>（Large 内嵌 Tier 无语义、不落盘）。
/// 没有它，QualityOptions.Tier ↔ QualityTier.Large 互嵌的记录图在序列化时无限下探
/// （STJ depth-64「possible object cycle」，实测校准产物 suggested-render-options.json 落盘失败）。
/// 读入按可空 DTO 逐字段回落默认（字段缺失保留默认档）。注意与 <see cref="RenderOptions.Load"/> 的
/// fail-open 口径不同：坏 JSON 在此<b>抛出</b> <see cref="JsonException"/>（不捕获，由调用方决定兜底；
/// Load 路径经 DTO 解析不受此影响，其外层 catch 统一 fail-open）；越界数值不在 Read 内 Check，
/// 由 <see cref="RenderOptions.Validate"/> 统一校验回退（M1 复审：注释如实化，行为不动）。
/// </summary>
internal sealed class QualityTierJsonConverter : JsonConverter<QualityTier>
{
    public override QualityTier Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var dto = JsonSerializer.Deserialize<QualityTierDto>(ref reader, options);
        return dto is null ? new QualityTier() : RenderOptions.OverlayTier(dto, new QualityTier());
    }

    public override void Write(Utf8JsonWriter writer, QualityTier value, JsonSerializerOptions options)
    {
        var dto = new QualityTierDto
        {
            LargeMinItems = value.LargeMinItems,
            Large = new QualityOptionsDto
            {
                Refined = Project(value.Large.Refined),
                Interactive = Project(value.Large.Interactive),
            },
        };
        // 省略 large.tier（null 不写）：一层分档语义，同时杜绝递归形状。
        var writeOptions = new JsonSerializerOptions(options) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        JsonSerializer.Serialize(writer, dto, writeOptions);
    }

    private static QualityThresholdsDto Project(QualityThresholds t) => new()
    {
        HatchMinAreaPx2 = t.HatchMinAreaPx2,
        HatchMaxPoints = t.HatchMaxPoints,
        TinyExtentPx = t.TinyExtentPx,
        SimplifyStepPx = t.SimplifyStepPx,
        TextSkipBelowPx = t.TextSkipBelowPx,
        TextSimplifyBelowPx = t.TextSimplifyBelowPx,
    };
}

internal sealed record QualityThresholdsDto
{
    public double? HatchMinAreaPx2 { get; init; }
    public int? HatchMaxPoints { get; init; }
    public double? TinyExtentPx { get; init; }
    public double? SimplifyStepPx { get; init; }
    public double? TextSkipBelowPx { get; init; }
    public double? TextSimplifyBelowPx { get; init; }
}

internal sealed record SelectionOptionsDto
{
    public int? MaxPoints { get; init; }
    public double? MaxViewportFraction { get; init; }
}

internal sealed record CacheOptionsDto
{
    public double? MarginPx { get; init; }
    public int? IdleRefineMs { get; init; }
}

internal sealed record InteractionOptionsDto
{
    public double? WheelZoomBase { get; init; }
    public double? PickTolerancePx { get; init; }
}

internal sealed record TextOptionsDto
{
    public double? WidthPerHeight { get; init; }
}
