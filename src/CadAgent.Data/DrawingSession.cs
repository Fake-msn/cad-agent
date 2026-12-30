using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data;

public sealed class DrawingSession : IDrawingSession, IHashRevision
{
    /// <summary>
    /// 项3b Task 8：悬空块引用 Insert（DwgReader 产出 Block==null）写出前的占位块记录名。
    /// DxfWriter 对 Block==null 的 Insert 整条不写出（B 类静默丢实体，spec §13.5），
    /// 写盘前把这类 Insert 挂到本空块记录上即可保实体与句柄存活（用户裁定：占位保留，非拒写）。
    /// </summary>
    public const string NullBlockPlaceholderName = "CADAGENT$NULLBLOCK";

    /// <summary>
    /// 占位块判定的**唯一谓词**（T8 复审：全仓禁止再写块名字符串比较）：
    /// 块名 == <see cref="NullBlockPlaceholderName"/>、实体为空且未绑定布局。
    /// 真实块不得因同名被劫持；非空/布局绑定同名块按普通内容参与摘要、证据与哈希。
    /// </summary>
    public static bool IsPlaceholderBlock(BlockRecord? block) =>
        block is not null
        && string.Equals(block.Name, NullBlockPlaceholderName, StringComparison.OrdinalIgnoreCase)
        && block.Entities.Count == 0
        && block.Layout is null;

    /// <summary>
    /// Insert 块名的证据/展示口径（seeder Evidence、视觉 GT Source 共用）：
    /// 未解析（Block==null）与占位块统一投影为 "?"——同一实体跨 SaveWorking/Reload
    /// （悬空→占位）证据文本逐字不变，占位名不泄漏进任何对外文本。
    /// </summary>
    public static string BlockNameOrUnresolved(Insert insert) =>
        IsPlaceholderBlock(insert.Block) ? "?" : insert.Block?.Name ?? "?";

    public CadDocument Doc { get; private set; }
    public string SourcePath { get; }

    private long _revision;
    private HashCacheEntry? _hashCache;
    private int _hashComputeCount;
    private readonly object _hashCacheSync = new();

    /// <summary>哈希缓存条目：不可变，带计算时捕获的修订号（命中须与当前修订相等）。</summary>
    private sealed record HashCacheEntry(long Revision, string Hash);

    /// <summary>项3 §5：内容修订号（0=载入态）；InvalidateHash/Reload/RestoreState 递增。</summary>
    public long Revision => Interlocked.Read(ref _revision);

    /// <summary>测试 seam：真实哈希计算次数（缓存命中不增）。</summary>
    internal int HashComputeCount => Volatile.Read(ref _hashComputeCount);

    /// <summary>测试 seam：在缓存未命中且捕获修订号后暂停投影，确定性交错失效操作。</summary>
    internal Action? HashProjectionGateForTests { get; set; }

    /// <summary>测试 seam：当前缓存条目的修订号；无条目时为 null。</summary>
    internal long? HashCacheRevisionForTests
    {
        get { lock (_hashCacheSync) return Volatile.Read(ref _hashCache)?.Revision; }
    }

    /// <summary>测试 seam：写入指定修订号的缓存条目（验证陈旧条目不会被命中）。</summary>
    internal void SeedHashCacheForTests(long revision, string hash)
    {
        lock (_hashCacheSync) Volatile.Write(ref _hashCache, new HashCacheEntry(revision, hash));
    }

    /// <summary>
    /// 声明内容已变：递增修订并清缓存。StepEngine 每个成功步自动调用；绕过引擎直接改
    /// <see cref="Doc"/> 的调用方必须在 ComputeHash 前显式调用，否则得到旧值。
    /// </summary>
    public void InvalidateHash()
    {
        lock (_hashCacheSync)
        {
            Interlocked.Increment(ref _revision);
            Volatile.Write(ref _hashCache, null);
        }
    }

    private IReadOnlyList<SheetRecord>? _sheets;
    private string? _sheetsFingerprint;
    /// <summary>
    /// 幅面登记簿（懒加载 + 轻量指纹校验，T4）：每次访问校验实体计数+图框句柄/插入点/属性指纹，
    /// handler 就地编辑（加图框/移动图框等）后指纹变化→重建，不再陈旧；指纹不变→复用缓存。
    /// Reload/RestoreState 整体替换文档仍显式失效。
    /// </summary>
    public IReadOnlyList<SheetRecord> Sheets
    {
        get
        {
            string fp = Data.Sheets.SheetRegistryBuilder.Fingerprint(Doc);
            if (_sheets == null || _sheetsFingerprint != fp)
            {
                _sheets = Data.Sheets.SheetRegistryBuilder.Build(Doc);
                _sheetsFingerprint = fp;
            }
            return _sheets;
        }
    }

    /// <summary>
    /// 读取器通知 census（防假 Green）：ACadSharp 把天正 TCH_* 读为 UnknownEntity 但不暴露进对象图，
    /// 图内 Unknowns 普查为 0 也不代表图纸可全解析——本 census 记录通知侧的未解析对象类×计数。
    /// 无 TCH 图纸恒为 Empty（行为保持）；Reload/RestoreState 不重置（内存 DXF 无 TCH，census 保持原值）。
    /// </summary>
    public UnparsedCensus Unparsed { get; }

    /// <summary>
    /// 已点亮天正类的解码产物（TCH_WALL 几何 + TCH_DIMENSION2 量测）：DWG 首载随同一次读取解码，
    /// working/DXF 分支沿用 sidecar persisted 值或 Empty。
    /// </summary>
    public TchOverlay TchOverlay { get; }

    /// <summary>
    /// 会话级有效支持矩阵（R-2 不变量 (c)）：静态 TchSupportMatrix 只判「解码器已点亮」，
    /// 本矩阵进一步要求本次会话 <see cref="TchOverlay"/> 中该类确有解码产物。
    /// overlay 空（DXF 源/侧车缺失）→ 全 false：已点亮类仍按未解析处理（Yellow 只读），
    /// 防假 Green 与写回源/工作副本丢 TCH 对象。由 ctor 经 <see cref="TchSessionSupportMatrix.For"/> 计算。
    /// </summary>
    public ISupportMatrix TchSupport { get; }

    // R1：internal（原 private）+ 第三可选参——经 InternalsVisibleTo 供 Data.Tests 合成 session；public 面不变。
    internal DrawingSession(string path, CadDocument doc, UnparsedCensus? unparsed = null,
        TchOverlay? tchOverlay = null)
    {
        SourcePath = path;
        Doc = doc;
        Unparsed = unparsed ?? UnparsedCensus.Empty;
        TchOverlay = tchOverlay ?? TchOverlay.Empty;
        TchSupport = TchSessionSupportMatrix.For(TchOverlay);
    }

    /// <summary>
    /// Maps a source path to THE WORKING FILE the engine snapshots/restores.
    /// A .dwg source gets a sidecar ".working.dxf"; the original .dwg is never written.
    /// Any other extension is used unchanged.
    /// </summary>
    public static string WorkingPathFor(string sourcePath)
    {
        return Path.GetExtension(sourcePath).ToLowerInvariant() == ".dwg"
            ? sourcePath + ".working.dxf"
            : sourcePath;
    }

    /// <summary>
    /// Load-decision for .dwg sources: an existing working copy IS the durable
    /// editable state (committed edits live there) and must be loaded as-is;
    /// only when absent may it be materialized from the read-only .dwg original.
    /// </summary>
    internal static bool ShouldLoadWorkingCopy(string workingPath) => File.Exists(workingPath);

    /// <summary>
    /// 加载图纸。.dwg 首载经 DWG 通知通道重建 census；working 分支内存 DXF 无 TCH 通知，
    /// census 优先用 <paramref name="persisted"/>（sidecar UnparsedCensusStore.LoadTrusted/Load）。
    /// R9（陈旧 working 假 Green 旁路闭合）：persisted Empty/缺 + 源 .dwg 存在 → 从源 DWG
    /// 通知一次性重建 census（只取 census，doc 丢弃，working 不重写）；源缺失 → 拒绝
    /// （InvalidOperationException，无法核验完整性，不得假 Green 放行）。
    /// T3：persisted 对 .dxf 源同样生效（sidecar 注入/恢复 census；null→Empty，无 census 行为逐字不变）。
    /// R11：.dxf 源经 LoadDxf 通知通道重建 census（用户 DXF 含 TCH 防假 Green）；通知 census 非空
    /// 优先于 persisted，无通知（plain/working DXF）回退 persisted——sidecar/LoadWithCensus 自然生效。
    /// 项3 §5.1（R9 语义扩展）：<paramref name="trustEmptySource"/>=true 表示调用方已用 sidecar v2
    /// 验证过「源指纹未变且 census 为空」（UnparsedCensusStore.LoadTrusted）——working 分支直接信任
    /// Empty、不重读源 DWG（源缺失亦放行）；false/缺省 → 既有 R9 fail-closed 重读源。
    /// <paramref name="persistedTch"/>：TCH overlay 侧车（<see cref="TchOverlayStore.Load"/> 结果；
    /// null → Empty）。working 分支 persisted census 非空但 persistedTch 缺失/空（升级或侧车损坏）
    /// 且源存在时，从源 DWG 重建 overlay（Important #3：不持久假称「已解析显示」）；源缺失/不可读
    /// 维持 persistedTch ?? Empty（有效矩阵全 false → 已点亮类按未解析只读处理）。
    /// </summary>
    public static DrawingSession Load(string path, UnparsedCensus? persisted = null,
        bool trustEmptySource = false, TchOverlay? persistedTch = null)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".dwg")
        {
            string workingPath = WorkingPathFor(path);
            if (ShouldLoadWorkingCopy(workingPath))
            {
                // The working copy is durable editable state: committed edits live there.
                // Load it as-is; re-deriving from the pristine .dwg would wipe them.
                // working DXF 已丢失 TCH 对象→census 优先靠 sidecar 持久化值（persisted）恢复。
                // （LoadDxf 通知 census 此处丢弃：working 无 TCH 通知，证据走 persisted/R9 重建。）
                var (workingDoc, _) = LoadDxf(workingPath);
                if (persisted is { TotalCount: > 0 })
                {
                    TchOverlay overlay = persistedTch ?? TchOverlay.Empty;
                    // 终审 Important #3：census 称有 TCH 对象但 overlay 侧车缺失/损坏（或旧版无侧车）→
                    // 源存在时从源 DWG 重建 overlay（与 R9 同口径），杜绝「0 图元却持久宣称已解析显示」。
                    TchSessionSupportMatrix persistedMatrix = TchSessionSupportMatrix.For(overlay);
                    bool missingSupported = persisted.Classes.Any(c =>
                        TchSupportMatrix.Instance.IsSupported(c.CppClassName) && !persistedMatrix.IsSupported(c.CppClassName));
                    if ((overlay.IsEmpty || missingSupported) && File.Exists(path))
                    {
                        try
                        {
                            var (_, _, sourceOverlay) = LoadDwg(path);
                            overlay = sourceOverlay.IsEmpty ? (persistedTch ?? TchOverlay.Empty) : sourceOverlay;
                        }
                        catch (Exception)
                        {
                            // 源不可读（损坏/截断）→ 维持 persistedTch ?? Empty（不点亮、不中断 working 载入）。
                            overlay = persistedTch ?? TchOverlay.Empty;
                        }
                    }
                    return Scanned(new DrawingSession(workingPath, workingDoc, persisted, overlay));
                }
                // 项3 §5.1：sidecar v2 已验证空 census（源哈希/size/mtime 全匹配）→ 信任 Empty，
                // 不重读源 DWG（二次打开 Green 图免 6–12s 源解析；源缺失也合法——指纹已核验过）。
                if (trustEmptySource)
                    return Scanned(new DrawingSession(workingPath, workingDoc,
                        UnparsedCensus.Empty, TchOverlay.Empty));
                // R9：persisted Empty/缺（切片前物化的陈旧 working + 新项目无 sidecar）——
                // 此前直接 Empty 放行 = 假 Green 旁路（intake exit 0 + run tx-commit）。
                if (!File.Exists(path))
                    throw new InvalidOperationException(
                        "working 副本无源图且无 census，无法核验完整性：请提供源图或删除 working 副本重新导入");
                // 源存在 → 从源 DWG 通知一次性重建 census（只取 census，doc 丢弃——
                // working 仍是持久编辑态，绝不重物化）；调用方 LoadWithCensus 既有逻辑回写 sidecar。
                var (_, rebuilt, rebuiltTch) = LoadDwg(path);
                var rebuiltOverlay = rebuiltTch.IsEmpty ? (persistedTch ?? TchOverlay.Empty) : rebuiltTch;
                return Scanned(new DrawingSession(workingPath, workingDoc, rebuilt, rebuiltOverlay));
            }
            // First load only: materialize the working DXF from the read-only original.
            var (dwgDoc, census, tchOverlay) = LoadDwg(path);
            var session = new DrawingSession(workingPath, dwgDoc, census, tchOverlay);
            session.SaveWorking();
            return session;
        }
        if (ext != ".dxf")
            throw new NotSupportedException($"不支持的图纸格式: {ext}");
        var (doc, fresh) = LoadDxf(path);
        // R11：用户 DXF 源含 TCH → 通知 census 为直接证据（优先于 sidecar）；无通知
        // （plain DXF / 引擎 working DXF）→ 回退 persisted（T3 sidecar 恢复，无 census 行为逐字保持）。
        var dxfCensus = fresh.TotalCount > 0 ? fresh : persisted;
        return Scanned(new DrawingSession(WorkingPathFor(path), doc, dxfCensus,
            persistedTch ?? TchOverlay.Empty));
    }

    /// <summary>项3b Task 8：载入态只扫描悬空引用刷披露计数（不物化不改文档——只读语义不变）。</summary>
    private static DrawingSession Scanned(DrawingSession session)
    {
        session.RefreshDanglingCount();
        return session;
    }

    /// <summary>悬空披露计数重扫（不挂占位、不改文档；挂占位在 PrepareDanglingInserts/SaveWorking）。</summary>
    private void RefreshDanglingCount() =>
        DanglingInsertCount = EnumerateAllInserts(Doc)
            .Count(i => i.Block is null || IsPlaceholderBlock(i.Block));

    /// <summary>
    /// DXF 读取 + 通知 census 捕获（R11）：用户 DXF 源可能含天正 TCH_*，ACadSharp DXF 读取器
    /// 将其读为 UnknownEntity 但 KeepUnknownEntities=false 默认丢弃出对象图——通知是唯一证据通道
    /// （文本异于 DWG，见 UnparsedCensus.FromNotifications）。引擎写的 working DXF 无 TCH →
    /// 无通知 → census Empty（行为保持）。
    /// </summary>
    private static (CadDocument Doc, UnparsedCensus Census) LoadDxf(string path)
    {
        using var reader = new DxfReader(path);
        var messages = new List<string>();
        reader.OnNotification += (_, e) => messages.Add(e.Message);
        var doc = reader.Read();
        return (doc, UnparsedCensus.FromNotifications(messages));
    }

    /// <summary>
    /// DWG 读取 + 通知 census 捕获：ACadSharp 3.8.35 将天正 TCH_* 读为 UnknownEntity 但
    /// 不暴露进文档对象图（实证：OnNotification 数千条/全块表普查 0）——通知是唯一证据通道。
    /// </summary>
    private static (CadDocument Doc, UnparsedCensus Census, TchOverlay TchOverlay) LoadDwg(string path)
    {
        using var reader = new DwgReader(path);
        var messages = new List<string>();
        reader.OnNotification += (_, e) => messages.Add(e.Message);
        var doc = reader.Read();
        TchGlobalConfig? config = null;
        foreach (TchRawPayload o in reader.TchObjects)
        {
            if (!o.DxfClassName.Equals("TCH_DBCONFIG", StringComparison.OrdinalIgnoreCase)
                && !o.DxfClassName.Equals("TDbConfig", StringComparison.OrdinalIgnoreCase)) continue;
            config = TchConfigDecoder.Decode(o.ClassBytes, o.TextBytes);
            if (config is not null) break;
        }
        return (doc, UnparsedCensus.FromNotifications(messages),
            TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc, config));
    }

    /// <summary>
    /// 项3b Task 8：被占位保留的悬空块引用 Insert 数（B 类静默丢实体防护的披露计数）。
    /// 口径 = <see cref="PrepareDanglingInserts"/> 实际挂占位数 + 载入/重载时 working 件中
    /// 已引用 <see cref="NullBlockPlaceholderName"/> 的历史占位数（跨重开稳定披露）。
    /// Load（DWG/DXF/working 三分支）、Reload、RestoreState 后刷新；0=无悬空引用。
    /// </summary>
    public int DanglingInsertCount { get; private set; }

    /// <summary>
    /// Insert.Block 只有非公共 setter（ACadSharp 3.8.35；DxfWriterFidelityProbeTests 钉住
    /// 「null-Block Insert 不可公开构造」）→ 挂占位块记录经反射 set_Block。
    /// setter 缺失（上游改版破坏形态）即抛——占位保留不可行时**显式失败**，绝不静默退回丢弃。
    /// </summary>
    private static readonly MethodInfo? InsertBlockSetter =
        typeof(Insert).GetProperty(nameof(Insert.Block))!.GetSetMethod(nonPublic: true);

    private static void AttachBlock(Insert insert, BlockRecord block)
    {
        if (InsertBlockSetter is null)
            throw new InvalidOperationException(
                "ACadSharp Insert.Block 无可访问 setter：悬空块占位保留不可行（升级需重验 Task8 探针）");
        InsertBlockSetter.Invoke(insert, new object?[] { block });
    }

    /// <summary>
    /// 项3b Task 8（B 类修复，spec §13.5）：写盘/捕获前把悬空块引用 Insert（DwgReader 产出
    /// Block==null，DxfWriter 对其**整条不写出**=静默数据丢失）挂到空块记录
    /// <see cref="NullBlockPlaceholderName"/>，使实体、句柄、图层、位置、缩放、旋转全部保真写出
    /// （可行性探针：NullBlockInsertPlaceholderTests.Probe_*，句柄字符串跨写出读回逐字不变）。
    /// 扫描面与 ComputeHash 同源：模型 Doc.Entities + 纸面布局关联块 + 非布局 BlockRecords。
    /// 占位块自身不进 B| 哈希投影、悬空 Insert 的 E| 块名段按占位名归一为 null——
    /// 保真动作不得被审计读成内容变更。幂等：重复调用零增量（占位块记录复用、不重复建）。
    /// </summary>
    private int PrepareDanglingInserts()
    {
        var dangling = EnumerateAllInserts(Doc).Where(i => i.Block is null).ToList();
        if (dangling.Count > 0)
        {
            BlockRecord? collision = Doc.BlockRecords.FirstOrDefault(b =>
                string.Equals(b.Name, NullBlockPlaceholderName, StringComparison.OrdinalIgnoreCase)
                && !IsPlaceholderBlock(b));
            if (collision is not null)
                throw new InvalidOperationException(
                    $"保留块名 {NullBlockPlaceholderName} 已被非空或布局绑定块占用，拒绝覆盖或劫持；请先重命名该真实块");
            var placeholder = Doc.BlockRecords.FirstOrDefault(IsPlaceholderBlock);
            if (placeholder is null)
            {
                placeholder = new BlockRecord(NullBlockPlaceholderName);
                Doc.BlockRecords.Add(placeholder);
            }
            foreach (var ins in dangling) AttachBlock(ins, placeholder);
        }
        // 披露口径含历史占位：working 件重开后悬空已解析为占位引用，仍须计入 N。
        RefreshDanglingCount();
        return dangling.Count;
    }

    /// <summary>全空间 Insert 枚举（模型 E / 纸面 P / 非布局块 B——同 ComputeHash 覆盖集）。</summary>
    private static IEnumerable<Insert> EnumerateAllInserts(CadDocument doc)
    {
        foreach (var e in doc.Entities.OfType<Insert>()) yield return e;
        if (doc.Layouts is not null)
            foreach (var layout in doc.Layouts)
                if (layout.IsPaperSpace && layout.AssociatedBlock is not null)
                    foreach (var e in layout.AssociatedBlock.Entities.OfType<Insert>()) yield return e;
        foreach (var block in doc.BlockRecords)
            if (block.Layout is null && !IsPlaceholderBlock(block))
                foreach (var e in block.Entities.OfType<Insert>()) yield return e;
    }

    /// <summary>
    /// SHA-256 over a canonical content projection of the in-memory document.
    /// 覆盖全空间（T5）：图层 + 模型空间实体（E|）+ 各布局的纸面实体（P|）+ 块定义实体（B|）
    /// + 插入的属性值（A|）——纸面/块/属性编辑必须可观测，否则 audit 显示假 "no change"。
    /// Excludes volatile header fields ($HANDSEED, Julian-date doubles) so the hash
    /// reflects real content changes only. 项3b Task 9：浮点以 invariant "F12" 投影——**12 位小数、
    /// 绝对 1e-12 量子**（不是 12 位有效数字）。稳定口径：**会话内**（修订号不变/未换 Doc）哈希严格稳定，
    /// CaptureState/RestoreState 字节级往返同哈希；跨 SaveWorking+Reload 的文本 DXF 往返在 Task 8/9 后
    /// 亦自等（语料 12/12 计数+哈希 OK）。
    /// **F12 的适用边界（必须知道）**：量子是绝对的，|v| ≥ 2^13（≈8192）时 1 ULP ≥ ~1.8e-12 已超过量子，
    /// 故大量级坐标若出现 1-ULP 漂移**仍会改变哈希**。当前安全来自 ACadSharp 3.8.35 对非角度 double
    /// （坐标/半径/缩放/字高，含 1e5–3.5e6）往返逐位精确写出——探针实测 0 漂移；实际漂移只发生在
    /// Insert.Rotation / Arc.StartAngle 的度↔弧度换算（量级 ~2π）。升级 ACadSharp 或向投影加入
    /// OCS 变换/派生几何字段时必须重验本口径（NullBlockInsertPlaceholderTests/DxfWriterFidelityProbeTests 有探针）。
    /// 项3 §5：结果按修订号缓存——命中须条目修订 == 当前修订，重复计算 O(1)；
    /// 绕过引擎的变更须先 InvalidateHash（见接口契约）。缓存命中/失效/发布在同一短临界区内，
    /// 投影本身在锁外执行；旧修订投影完成后不得重新填入缓存，失效后的调用必重算。
    /// </summary>
    public string ComputeHash()
    {
        long rev;
        lock (_hashCacheSync)
        {
            rev = Revision;
            if (Volatile.Read(ref _hashCache) is { } cached && cached.Revision == rev) return cached.Hash;
        }
        HashProjectionGateForTests?.Invoke();
        var sb = new StringBuilder();
        foreach (var layer in Doc.Layers.OrderBy(l => l.Name, StringComparer.Ordinal))
        {
            sb.Append(FormattableString.Invariant($"L|{layer.Name}|{layer.Color}")).Append('\n');
        }
        foreach (var e in Doc.Entities.OrderBy(e => e.Handle))
        {
            ProjectEntity(sb, "E", e);
        }
        if (Doc.Layouts is not null)
        {
            foreach (var layout in Doc.Layouts.OrderBy(l => l.Name, StringComparer.Ordinal))
            {
                // 只投影纸面布局：Model 布局（IsPaperSpace=false）的关联块就是 *Model_Space，
                // 与 E| 行同一集合，重复投影纯属 2× 成本且语义错误（同 SheetRegistryBuilder 口径）。
                if (!layout.IsPaperSpace || layout.AssociatedBlock is null) continue;
                foreach (var e in layout.AssociatedBlock.Entities.OrderBy(e => e.Handle))
                {
                    ProjectEntity(sb, "P|" + layout.Name, e);
                }
            }
        }
        // 布局关联块（*Model_Space/*Paper_Space/各*_Space 及用户布局块）已由 E|/P| 行投影，
        // 按 BlockRecord.Layout 排除，避免块定义投影双计；无布局的普通块才是 B| 行。
        // 项3b Task 8：占位块按名排除——悬空保留是保真动作不是内容，其（空）块定义不进哈希。
        foreach (var block in Doc.BlockRecords
                     .Where(b => b.Layout is null && !IsPlaceholderBlock(b))
                     .OrderBy(b => b.Name, StringComparer.Ordinal))
        {
            if (string.IsNullOrEmpty(block.Name)) continue;
            foreach (var e in block.Entities.OrderBy(e => e.Handle))
            {
                ProjectEntity(sb, "B|" + block.Name, e);
            }
        }
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        Interlocked.Increment(ref _hashComputeCount);
        // 发布与失效互斥：旧修订投影不得覆盖失效后的空缓存或新修订条目。
        lock (_hashCacheSync)
        {
            if (Revision == rev) Volatile.Write(ref _hashCache, new HashCacheEntry(rev, hash));
        }
        return hash;
    }

    private static void ProjectEntity(StringBuilder sb, string prefix, Entity e)
    {
        sb.Append(FormattableString.Invariant($"{prefix}|{e.Handle}|{e.GetType().Name}|{e.Layer?.Name ?? "0"}|{e.Color}"));
        switch (e)
        {
            // ADEF 必须先于 TextEntity 分支：AttributeDefinition : AttributeBase : TextEntity，
            // 否则块属性定义（其 Value 为默认值）会被泛型文本行吞掉。
            case AttributeDefinition adef:
                sb.Append(FormattableString.Invariant(
                    $"|ADEF|{adef.Tag}|{adef.Value}|{adef.Height:F12}|{adef.Rotation:F12}|{adef.InsertPoint.X:F12}|{adef.InsertPoint.Y:F12}"));
                break;
            case Line line:
                sb.Append(FormattableString.Invariant(
                    $"|{line.StartPoint.X:F12}|{line.StartPoint.Y:F12}|{line.StartPoint.Z:F12}|{line.EndPoint.X:F12}|{line.EndPoint.Y:F12}|{line.EndPoint.Z:F12}"));
                break;
            case TextEntity text:
                sb.Append(FormattableString.Invariant(
                    $"|{text.InsertPoint.X:F12}|{text.InsertPoint.Y:F12}|{text.InsertPoint.Z:F12}|{text.Value}|{text.Height:F12}"));
                break;
            case MText mt:
                sb.Append(FormattableString.Invariant(
                    $"|{mt.InsertPoint.X:F12}|{mt.InsertPoint.Y:F12}|{mt.Value}|{mt.Height:F12}"));
                break;
            case LwPolyline lw:
                sb.Append(FormattableString.Invariant($"|{(lw.IsClosed ? 1 : 0)}"));
                foreach (var v in lw.Vertices)
                {
                    sb.Append(FormattableString.Invariant($"|{v.Location.X:F12},{v.Location.Y:F12}"));
                }
                break;
            case Polyline2D p2:
                foreach (var v in p2.Vertices)
                {
                    sb.Append(FormattableString.Invariant($"|{v.Location.X:F12},{v.Location.Y:F12},{v.Location.Z:F12}"));
                }
                break;
            // ACadSharp 3.8.35: Arc : Circle —— Arc 分支必须先于 Circle，否则不可达（编译期实证）。
            case Arc arc:
                sb.Append(FormattableString.Invariant(
                    $"|{arc.Center.X:F12}|{arc.Center.Y:F12}|{arc.Radius:F12}|{arc.StartAngle:F12}|{arc.EndAngle:F12}"));
                break;
            case Circle circle:
                sb.Append(FormattableString.Invariant($"|{circle.Center.X:F12}|{circle.Center.Y:F12}|{circle.Radius:F12}"));
                break;
            // Z 保留：旧投影已含 InsertPoint.Z，去掉会丢失 Z 向位移可观测性（承重口径不倒退）。
            // 项3b Task 8：块名为占位块 CADAGENT$NULLBLOCK 时按 null 归一投影——
            // 悬空 Insert 挂占位是保真动作，不得被审计/churn 读成块名变更（哈希跨保存往返稳定）。
            case Insert insert:
            {
                string? blockName = IsPlaceholderBlock(insert.Block) ? null : insert.Block?.Name;
                sb.Append(FormattableString.Invariant(
                    $"|{blockName}|{insert.InsertPoint.X:F12}|{insert.InsertPoint.Y:F12}|{insert.InsertPoint.Z:F12}|{insert.XScale:F12}|{insert.YScale:F12}|{insert.ZScale:F12}|{insert.Rotation:F12}"));
                // 属性值（图号/轴号等）是纸面可见内容，必须进哈希；层/位置/字高是可见排版，
                // 移动 ATTRIB 不改值也必须可观测。按 Tag 排序保证确定性。
                foreach (var attr in insert.Attributes.OrderBy(a => a.Tag, StringComparer.Ordinal))
                {
                    sb.Append(FormattableString.Invariant(
                        $"|A|{attr.Tag}|{attr.Value}|{attr.Layer?.Name ?? "0"}|{attr.InsertPoint.X:F12},{attr.InsertPoint.Y:F12}|{attr.Height:F12}"));
                }
                break;
            }
            case Hatch hatch:
                sb.Append(FormattableString.Invariant($"|{hatch.IsSolid}|{hatch.Paths.Count}"));
                break;
            // 切片 #4：五类专属字段投影（替代「Other: base fields only」回退）。
            // 禁止投影往返不保真字段：Spline.Flags1（MethodFitPoints 丢失）、
            // RasterImage.ClipMode（Inside→Outside 漂移）/ClipType（只读）、Leader.AssociatedAnnotation（读回 null）。
            case Ellipse ellipse:
                sb.Append(FormattableString.Invariant(
                    $"|{ellipse.Center.X:F12}|{ellipse.Center.Y:F12}|{ellipse.Center.Z:F12}|{ellipse.MajorAxisEndPoint.X:F12}|{ellipse.MajorAxisEndPoint.Y:F12}|{ellipse.MajorAxisEndPoint.Z:F12}|{ellipse.RadiusRatio:F12}|{ellipse.StartParameter:F12}|{ellipse.EndParameter:F12}|{ellipse.Normal.X:F12}|{ellipse.Normal.Y:F12}|{ellipse.Normal.Z:F12}|{ellipse.Thickness:F12}"));
                break;
            case Spline spline:
                sb.Append(FormattableString.Invariant(
                    $"|{spline.Degree}|{(int)spline.Flags}|{spline.IsClosed}|{spline.IsPeriodic}"));
                foreach (var cp in spline.ControlPoints) sb.Append(FormattableString.Invariant($"|{cp.X:F12},{cp.Y:F12},{cp.Z:F12}"));
                foreach (var fp in spline.FitPoints) sb.Append(FormattableString.Invariant($"|{fp.X:F12},{fp.Y:F12},{fp.Z:F12}"));
                foreach (double knot in spline.Knots) sb.Append(FormattableString.Invariant($"|{knot:F12}"));
                foreach (double weight in spline.Weights) sb.Append(FormattableString.Invariant($"|{weight:F12}"));
                break;
            case Dimension dimension:
                sb.Append(FormattableString.Invariant(
                    $"|{dimension.DefinitionPoint.X:F12}|{dimension.DefinitionPoint.Y:F12}|{dimension.DefinitionPoint.Z:F12}|{dimension.InsertionPoint.X:F12}|{dimension.InsertionPoint.Y:F12}|{dimension.InsertionPoint.Z:F12}|{dimension.Text}|{dimension.TextMiddlePoint.X:F12}|{dimension.TextMiddlePoint.Y:F12}|{dimension.TextRotation:F12}|{dimension.Style?.Name}|{(int)dimension.Flags}|{dimension.Version}"));
                break;
            case Leader leader:
                sb.Append(FormattableString.Invariant(
                    $"|{leader.PathType}|{leader.CreationType}|{leader.ArrowHeadEnabled}|{leader.HookLineDirection}|{leader.TextHeight:F12}|{leader.TextWidth:F12}"));
                foreach (var v in leader.Vertices) sb.Append(FormattableString.Invariant($"|{v.X:F12},{v.Y:F12},{v.Z:F12}"));
                break;
            case RasterImage image:
                sb.Append(FormattableString.Invariant(
                    $"|{image.InsertPoint.X:F12}|{image.InsertPoint.Y:F12}|{image.InsertPoint.Z:F12}|{image.UVector.X:F12}|{image.UVector.Y:F12}|{image.UVector.Z:F12}|{image.VVector.X:F12}|{image.VVector.Y:F12}|{image.VVector.Z:F12}|{image.Size.X:F12}|{image.Size.Y:F12}|{(int)image.Flags}|{image.ShowImage}|{image.Brightness}|{image.Contrast}|{image.Fade}|{image.Definition?.FileName}"));
                foreach (var v in image.ClipBoundaryVertices) sb.Append(FormattableString.Invariant($"|{v.X:F12},{v.Y:F12}"));
                break;
            case UnknownEntity unknown:
                sb.Append(FormattableString.Invariant($"|{unknown.ObjectName}|{unknown.DxfClass?.CppClassName}"));
                break;
            case ProxyEntity proxy:
                sb.Append(FormattableString.Invariant($"|{proxy.ObjectName}|{proxy.DxfClass?.CppClassName}"));
                break;
            // Other entity types: base fields only (documented limitation; extend as handlers grow).
        }
        sb.Append('\n');
    }

    public void SaveWorking()
    {
        // 项3b Task 8：悬空块 Insert 先挂占位（B 类：DxfWriter 对 Block==null 整条弃写=静默丢实体）。
        PrepareDanglingInserts();
        // 原子写（合并前审查 Critical#1）：先写 tmp 再 Move——写中途崩溃不损持久工作副本
        // （spec §12 load-if-exists 持久状态；同 SemanticOverlay/LlmConfigStore/Anchor 模式）。
        string tmp = SourcePath + ".tmp";
        using (var fs = File.Create(tmp)) DxfWriter.Write(fs, Doc);
        File.Move(tmp, SourcePath, overwrite: true);
    }

    public void Reload()
    {
        Doc = LoadDxf(SourcePath).Doc; // 通知 census 丢弃：census 保持原值（见下注）
        _sheets = null; // 文档整体替换→幅面登记簿缓存失效，下次访问重建
        _sheetsFingerprint = null;
        InvalidateHash(); // 文档整体替换→哈希缓存失效（项3 §5）
        RefreshDanglingCount(); // 文档整体替换→悬空披露计数重扫（working 件占位引用仍计入）
        // Unparsed census 保持原值：working DXF 无 TCH 对象/通知，重读不产生新证据（首载或 sidecar 值仍有效）。
    }

    /// <summary>步级 undo（3b-ii）：内存 DXF 序列化捕获模型状态，不触磁盘文件。</summary>
    public byte[] CaptureState()
    {
        // 项3b Task 8：undo 栈同样经 DxfWriter——悬空 Insert 不挂占位即被弃写（步骤恢复后实体蒸发）。
        PrepareDanglingInserts();
        using var ms = new MemoryStream();
        DxfWriter.Write(ms, Doc);
        return ms.ToArray();
    }

    /// <summary>从捕获状态恢复模型（内存 DXF 读回）。</summary>
    public void RestoreState(byte[] state)
    {
        using var ms = new MemoryStream(state);
        using var reader = new DxfReader(ms);
        Doc = reader.Read();
        _sheets = null; // undo 恢复整体替换文档→幅面登记簿缓存失效
        _sheetsFingerprint = null;
        InvalidateHash(); // 文档整体替换→哈希缓存失效（项3 §5）
        RefreshDanglingCount(); // 文档整体替换→悬空披露计数重扫
        // Unparsed census 保持原值：内存 DXF 无 TCH（undo 不改变源图未解析对象事实）。
    }

    public DrawingSummary Summarize()
    {
        var layers = Doc.Layers.Select(l => l.Name).ToList();
        var entities = new List<EntityBrief>();
        var unknowns = new List<UnknownBrief>();
        foreach (var e in Doc.Entities)
        {
            string handle = e.Handle.ToString();
            string layer = e.Layer?.Name ?? "0";
            if (e is UnknownEntity u)
                unknowns.Add(new UnknownBrief(handle, u.ObjectName ?? "",
                    u.DxfClass?.CppClassName ?? "", u.DxfClass?.ApplicationName ?? ""));
            else if (e is ProxyEntity p)
                unknowns.Add(new UnknownBrief(handle, p.ObjectName ?? "",
                    p.DxfClass?.CppClassName ?? "", p.DxfClass?.ApplicationName ?? ""));
            else
                entities.Add(new EntityBrief(handle, e.GetType().Name, layer));
        }
        // census briefs 与图内 Unknowns 分离（不混入）：通知侧未解析对象无句柄/图层可言，
        // Handle=""、ObjectName=CppClassName（通知只给 DXF 名）、ApplicationName=""。
        // 逐对象展开（类×Count → Count 条 brief）：Unparsed.Count == census.TotalCount，
        // 与实体计数同口径（T1 测试钉住：TCH_WALL×2 → 2 条；闸口按对象数比较）。
        var unparsed = new List<UnknownBrief>(Unparsed.TotalCount);
        foreach (var c in Unparsed.Classes)
            for (int i = 0; i < c.Count; i++)
                unparsed.Add(new UnknownBrief("", c.CppClassName, c.CppClassName, ""));
        // 空 census → null（Fix Round 1：无 TCH 图纸 summary/intake stdout 逐字不变，
        // 不得多出 "Unparsed": []；配合 DrawingSummary.Unparsed 的 WhenWritingNull 省略字段）。
        return new DrawingSummary(SourcePath, Doc.Header.Version.ToString(), layers, entities, unknowns,
            unparsed.Count == 0 ? null : unparsed);
    }
}
