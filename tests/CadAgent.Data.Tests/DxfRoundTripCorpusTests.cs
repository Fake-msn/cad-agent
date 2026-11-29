using System.Text;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.4：DXF 往返保真（语料 gated）。
/// 语料副本 `Load → SaveWorking → Reload` 后：顶层实体数与全空间 <see cref="DrawingSession.ComputeHash"/>
/// 必须不变。**失败不弱化**：不删断言、不加 Skip、不改口径。
/// 差异定型（Task6 复审 Critical 修订）：不再按「行序首个错位」报告——行序错位只是删行后的
/// 尾部对齐假象。改为**句柄集合差**：对哈希投影覆盖的全部空间（模型 E / 纸面 P / 块定义 B /
/// 插入属性 A）建 `where|handle → (类型, 行)` 映射，报告
/// ①丢失句柄（before 有 after 无）②新增句柄 ③类型直方图差（如 `Insert@E -2`）
/// ④丢失句柄是否出现在 DxfWriter 实际写出的 working DXF 文本中（区分「writer 未写出」/
/// 「reader 未读回」两种机制；并对写出件缺失、IO 不可读单列 **unreadable 第三态**——写出件不可判时
/// 不得被当成「writer 未写出」，该态同时写入产物）⑤共有句柄的首个值漂移行（A 类 1-ULP 证据）。
/// 逐图结果（12 行表 + 定型附录）尽力写 <c>outputs/perf-baseline/generalization/roundtrip-corpus.md</c>
/// （写盘失败不影响测试判定）。无计时断言。
/// </summary>
[Collection("ACadSharp IO")]
public class DxfRoundTripCorpusTests
{
    [Fact]
    public void SaveWorking_Reload_PreservesEntityCountAndHash()
    {
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();
        if (drawings.Count == 0) return; // CI 无语料：等价 Skip（不 Assert.Fail）

        var failures = new List<string>();
        var appendix = new StringBuilder();
        var table = new StringBuilder();
        table.AppendLine("# Task 6 §6.4 DXF 往返保真（语料逐图结果，句柄集合差定型）");
        table.AppendLine();
        table.AppendLine($"生成：{DateTime.Now:yyyy-MM-dd HH:mm:ss}（DxfRoundTripCorpusTests 运行随记，非独立门禁产物）");
        table.AppendLine();
        table.AppendLine("定型口径：`where|handle` 全空间句柄映射（E 模型 / P 纸面 / B 块定义 / A 插入属性）。");
        table.AppendLine("「丢失」= before 有、after 无；「在写出件」= 丢失句柄是否作为**同类型记录**（group-0 类型");
        table.AppendLine("+group-5 十六进制句柄配对）出现在 SaveWorking 写出的 working DXF 中。存活实体句柄跨往返**保持不变**");
        table.AppendLine("（共有句柄可按 E|handle 对齐即证，非「写出件重编句柄」）；但丢失句柄的 hex 仍可能作为其他记录");
        table.AppendLine("的所有者/硬指针（group 330/331/5）出现在 OBJECTS 节——故裸 group-5 匹配不安全，必须类型限定 + 记录内配对");
        table.AppendLine("（design/16# 首轮即此假阳性：hex 行前后是 331 硬指针链，非该实体）。");
        table.AppendLine("`no`=writer 未写出；`yes`=reader 读回丢；`missing`/`unreadable`=写出件不存在或读取失败，写出件不可判、不作 writer 丢弃结论。");
        table.AppendLine();
        table.AppendLine("| 图纸 | 实体数 before | 实体数 after | 计数 | 哈希 | 丢失 | 新增 | 类型直方图Δ | 值漂移行数 | 首值漂移 |");
        table.AppendLine("|---|---|---|---|---|---|---|---|---|---|");

        foreach (string path in drawings)
        {
            string rel = Path.GetRelativePath(CorpusTestLocator.Resolve()!, path).Replace('\\', '/');
            string copy = CopyToTemp(path);
            try
            {
                var session = DrawingSession.Load(copy);
                int before = session.Doc.Entities.Count;
                string hashBefore = session.ComputeHash();
                var rowsBefore = SpaceRows(session);
                session.SaveWorking();
                // SaveWorking 落盘的 working DXF（.dwg 源 → *.working.dxf）：丢失句柄是否真被写出。
                // 三态读取——读成功 / 写出件缺失 / IO 不可读：后两者都不得被误当成「writer 未写出」。
                (DxfReadState state, string? writtenDxf) = SafeRead(session.SourcePath);
                session.Reload();
                int after = session.Doc.Entities.Count;
                string hashAfter = session.ComputeHash();
                var rowsAfter = SpaceRows(session);

                DiffResult diff = Diff(rowsBefore, rowsAfter, () => ReadWrittenDxf(state, writtenDxf));

                bool countOk = before == after;
                bool hashOk = hashBefore == hashAfter;
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} |",
                    rel, before, after, countOk ? "OK" : "FAIL", hashOk ? "OK" : "FAIL",
                    diff.Missing.Count, diff.Added.Count, diff.HistogramDelta, diff.Changed,
                    diff.FirstChanged));
                if (diff.Missing.Count > 0 || diff.Added.Count > 0)
                {
                    appendix.AppendLine($"### {rel} — 实体集合差定型");
                    appendix.AppendLine();
                    appendix.AppendLine($"- 顶层实体数：{before} → {after}");
                    foreach (string m in diff.Missing) appendix.AppendLine($"- 丢失：{m}");
                    foreach (string a in diff.Added) appendix.AppendLine($"- 新增：{a}");
                    appendix.AppendLine($"- 类型直方图Δ（after−before）：{diff.HistogramDelta}");
                    appendix.AppendLine($"- 机制判据：丢失句柄在写出件中的出现情况见上（no=writer 未写出；yes=reader 未读回；missing/unreadable=写出件不可判）");
                    if (state != DxfReadState.Read)
                        appendix.AppendLine($"- **写出件读取状态 = {state}**（{session.SourcePath}）：无法读取写出件，" +
                            "上面各丢失句柄的「在写出件」按该态标注，**不得据此断定 writer 静默丢弃**——需人工复核读盘环境");
                    if (diff.Changed > 0)
                        appendix.AppendLine($"- 共有句柄值漂移：{diff.Changed} 行，示例 {diff.FirstChanged}");
                    appendix.AppendLine();
                }
                if (!countOk || !hashOk)
                    failures.Add($"{rel}: entities {before} -> {after}; hash {(hashOk ? "same" : "CHANGED")}; " +
                        $"lost=[{string.Join(" ; ", diff.Missing)}] added=[{string.Join(" ; ", diff.Added)}] " +
                        $"histΔ=[{diff.HistogramDelta}] driftRows={diff.Changed} firstDrift={diff.FirstChanged}");
            }
            catch (Exception ex)
            {
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | - | - | ERROR | ERROR | - | - | - | - | {1} |", rel, ex.GetType().Name + ": " + ex.Message));
                failures.Add($"{rel}: roundtrip threw {ex.GetType().Name}: {ex.Message}");
            }
            finally { TryDeleteTree(Path.GetDirectoryName(copy)!); }
        }

        if (appendix.Length > 0)
        {
            table.AppendLine();
            table.AppendLine("## 附录：句柄集合差定型（仅列有实体丢失/新增的图）");
            table.AppendLine();
            table.Append(appendix);
        }
        TryWriteTable(table.ToString());
        Assert.True(failures.Count == 0,
            $"DXF 往返保真失败 {failures.Count}/{drawings.Count} 图（不弱化口径，句柄集合差逐项披露）:\n" +
            string.Join("\n", failures));
    }

    [Fact]
    public void Diff_ReaderReturnsFalse_ClassifiesMissingNotWriterDropped()
    {
        var before = MissingLineRows();
        var diff = DxfRoundTripCorpusTests.Diff(before, new(), () => (false, null));

        string missing = Assert.Single(diff.Missing);
        Assert.Contains("在写出件=missing", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("writer未写出", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("unreadable", missing, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_ReaderThrows_ClassifiesUnreadableNotMissingOrWriterDropped()
    {
        var before = MissingLineRows();
        var diff = DxfRoundTripCorpusTests.Diff(before, new(),
            () => throw new IOException("injected reader failure"));

        string missing = Assert.Single(diff.Missing);
        Assert.Contains("在写出件=unreadable", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("在写出件=missing", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("writer未写出", missing, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0\nINSERT\n330\n48\n", false)]
    [InlineData("0\nLINE\n5\n48\n", false)]
    [InlineData("0\nINSERT\n5\n00048\n", true)]
    public void RecordInDxf_RequiresSameTypeCode0AndCode5Pair(string dxf, bool expected)
    {
        Assert.Equal(expected, DxfRoundTripCorpusTests.RecordInDxf(dxf.Split('\n'), "72", "INSERT"));
    }

    private static Dictionary<string, string> MissingLineRows() => new(StringComparer.Ordinal)
    {
        ["E|72"] = "E|72|Line|0|ByLayer|1|2|3|4|5|6",
    };

    /// <summary>全空间句柄→投影行映射（与 ComputeHash 投影同口径的键集：E/P/B 实体 + A 属性）。</summary>
    private static Dictionary<string, string> SpaceRows(DrawingSession session)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in session.Doc.Entities)
            map["E|" + e.Handle] = Proj("E", e);
        if (session.Doc.Layouts is not null)
            foreach (var layout in session.Doc.Layouts)
                if (layout.IsPaperSpace && layout.AssociatedBlock is not null)
                    foreach (var e in layout.AssociatedBlock.Entities)
                        map["P|" + layout.Name + "|" + e.Handle] = Proj("P|" + layout.Name, e);
        foreach (var block in session.Doc.BlockRecords)
            if (block.Layout is null)
                foreach (var e in block.Entities)
                    map["B|" + block.Name + "|" + e.Handle] = Proj("B|" + block.Name, e);
        // 插入属性（哈希收录于宿主 Insert 行内，此处独立成键以定型属性级丢失）
        foreach (var ins in AllInserts(session))
            foreach (var attr in ins.Attributes)
                map["A|" + attr.Handle] = $"A|{attr.Handle}|AttributeEntity|{attr.Layer?.Name ?? "0"}|{attr.Tag}|{attr.Value}";
        return map;
    }

    private static IEnumerable<ACadSharp.Entities.Insert> AllInserts(DrawingSession session)
    {
        foreach (var e in session.Doc.Entities.OfType<ACadSharp.Entities.Insert>()) yield return e;
        if (session.Doc.Layouts is not null)
            foreach (var layout in session.Doc.Layouts)
                if (layout.IsPaperSpace && layout.AssociatedBlock is not null)
                    foreach (var e in layout.AssociatedBlock.Entities.OfType<ACadSharp.Entities.Insert>()) yield return e;
        foreach (var block in session.Doc.BlockRecords)
            if (block.Layout is null)
                foreach (var e in block.Entities.OfType<ACadSharp.Entities.Insert>()) yield return e;
    }

    /// <summary>单实体深投影（字段集同 ComputeHash.ProjectEntity；刻意保留 "R" 以便观测原始 1-ULP 漂移——
    /// 哈希侧已改 F12 量化，本投影不参与哈希判定）。</summary>
    private static string Proj(string prefix, ACadSharp.Entities.Entity e)
    {
        var sb = new StringBuilder(FormattableString.Invariant(
            $"{prefix}|{e.Handle}|{e.GetType().Name}|{e.Layer?.Name ?? "0"}|{e.Color}"));
        switch (e)
        {
            case ACadSharp.Entities.AttributeDefinition adef:
                sb.Append(FormattableString.Invariant(
                    $"|ADEF|{adef.Tag}|{adef.Value}|{adef.Height:R}|{adef.Rotation:R}|{adef.InsertPoint.X:R}|{adef.InsertPoint.Y:R}"));
                break;
            case ACadSharp.Entities.Line line:
                sb.Append(FormattableString.Invariant(
                    $"|{line.StartPoint.X:R}|{line.StartPoint.Y:R}|{line.StartPoint.Z:R}|{line.EndPoint.X:R}|{line.EndPoint.Y:R}|{line.EndPoint.Z:R}"));
                break;
            case ACadSharp.Entities.TextEntity text:
                sb.Append(FormattableString.Invariant(
                    $"|{text.InsertPoint.X:R}|{text.InsertPoint.Y:R}|{text.InsertPoint.Z:R}|{text.Value}|{text.Height:R}"));
                break;
            case ACadSharp.Entities.MText mt:
                sb.Append(FormattableString.Invariant(
                    $"|{mt.InsertPoint.X:R}|{mt.InsertPoint.Y:R}|{mt.Value}|{mt.Height:R}"));
                break;
            case ACadSharp.Entities.LwPolyline lw:
                sb.Append(FormattableString.Invariant($"|{(lw.IsClosed ? 1 : 0)}"));
                foreach (var v in lw.Vertices)
                    sb.Append(FormattableString.Invariant($"|{v.Location.X:R},{v.Location.Y:R}"));
                break;
            case ACadSharp.Entities.Polyline2D p2:
                foreach (var v in p2.Vertices)
                    sb.Append(FormattableString.Invariant($"|{v.Location.X:R},{v.Location.Y:R},{v.Location.Z:R}"));
                break;
            case ACadSharp.Entities.Arc arc:
                sb.Append(FormattableString.Invariant(
                    $"|{arc.Center.X:R}|{arc.Center.Y:R}|{arc.Radius:R}|{arc.StartAngle:R}|{arc.EndAngle:R}"));
                break;
            case ACadSharp.Entities.Circle circle:
                sb.Append(FormattableString.Invariant($"|{circle.Center.X:R}|{circle.Center.Y:R}|{circle.Radius:R}"));
                break;
            case ACadSharp.Entities.Insert insert:
                sb.Append(FormattableString.Invariant(
                    $"|{insert.Block?.Name}|{insert.InsertPoint.X:R}|{insert.InsertPoint.Y:R}|{insert.InsertPoint.Z:R}|{insert.XScale:R}|{insert.YScale:R}|{insert.ZScale:R}|{insert.Rotation:R}"));
                foreach (var attr in insert.Attributes.OrderBy(a => a.Tag, StringComparer.Ordinal))
                    sb.Append(FormattableString.Invariant(
                        $"|A|{attr.Tag}|{attr.Value}|{attr.Layer?.Name ?? "0"}|{attr.InsertPoint.X:R},{attr.InsertPoint.Y:R}|{attr.Height:R}"));
                break;
            case ACadSharp.Entities.Hatch hatch:
                sb.Append(FormattableString.Invariant($"|{hatch.IsSolid}|{hatch.Paths.Count}"));
                break;
            case ACadSharp.Entities.UnknownEntity unknown:
                sb.Append(FormattableString.Invariant($"|{unknown.ObjectName}|{unknown.DxfClass?.CppClassName}"));
                break;
            case ACadSharp.Entities.ProxyEntity proxy:
                sb.Append(FormattableString.Invariant($"|{proxy.ObjectName}|{proxy.DxfClass?.CppClassName}"));
                break;
        }
        return sb.ToString();
    }

    internal sealed record DiffResult(
        List<string> Missing, List<string> Added, string HistogramDelta, int Changed, string FirstChanged);

    /// <summary>
    /// 句柄集合差：missing/added 带类型与所属空间；直方图按「类型@空间族」计 after−before 差；
    /// 共有键逐行比对得值漂移（A 类）；missing 实体逐一探测是否出现在写出 DXF（机制判据）。
    /// <paramref name="readWrittenDxf"/> 返回 false=写出件缺失，抛 IO/访问异常=不可读；
    /// 两者都不得标成「writer 未写出」。委托按调用注入，无静态 seam 需要复位。
    /// </summary>
    internal static DiffResult Diff(Dictionary<string, string> before, Dictionary<string, string> after,
        Func<(bool Readable, string? Text)> readWrittenDxf)
    {
        DxfReadState state;
        string? writtenDxf;
        try
        {
            (bool readable, writtenDxf) = readWrittenDxf();
            state = readable ? DxfReadState.Read : DxfReadState.Missing;
        }
        catch (IOException) { state = DxfReadState.Unreadable; writtenDxf = null; }
        catch (UnauthorizedAccessException) { state = DxfReadState.Unreadable; writtenDxf = null; }

        string[]? writtenLines = state == DxfReadState.Read && !string.IsNullOrEmpty(writtenDxf)
            ? writtenDxf.Split('\n') : null;
        var missing = before.Keys.Where(k => !after.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        var added = after.Keys.Where(k => !before.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();

        // 类型直方图差（空间族 E/P/B/A 归并，布局/块名不入桶——块改名噪声不掩盖真实增减）
        var hist = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (k, v) in before) AddHist(hist, k, v, -1);
        foreach (var (k, v) in after) AddHist(hist, k, v, +1);
        string histDelta = hist.Count == 0 ? "-" : string.Join(", ",
            hist.Where(kv => kv.Value != 0)
                .OrderBy(kv => -Math.Abs(kv.Value))
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + (kv.Value > 0 ? " +" : " ") + kv.Value));

        int changed = 0;
        string firstChanged = "-";
        foreach (var (k, v) in before)
        {
            if (after.TryGetValue(k, out string? w) && v != w)
            {
                changed++;
                if (firstChanged == "-") firstChanged = $"#{k}: {Tail(v)} → {Tail(w)}";
            }
        }

        var missingDesc = missing.Select(k =>
        {
            string type = TypeOf(before[k], k);
            string fam = Family(k);
            string handle = k.Split('|')[^1];
            string probe = fam == "A" ? "attr"
                : state switch
                {
                    DxfReadState.Read => RecordInDxf(writtenLines ?? Array.Empty<string>(), handle, type)
                        ? "在写出件=yes(reader丢)" : "在写出件=no(writer未写出)",
                    DxfReadState.Missing => "在写出件=missing(写出件不存在，writer/reader 不可判)",
                    _ => "在写出件=unreadable(读取失败，writer/reader 不可判)",
                };
            return $"{k} {type} [{probe}] 行={Tail(before[k])}";
        }).ToList();
        var addedDesc = added.Select(k => $"{k} {TypeOf(after[k], k)}").ToList();
        return new(missingDesc, addedDesc, histDelta == "" ? "-" : histDelta, changed, firstChanged);
    }

    private static void AddHist(Dictionary<string, int> hist, string key, string row, int delta)
    {
        string bucket = $"{TypeOf(row, key)}@{Family(key)}";
        hist[bucket] = hist.GetValueOrDefault(bucket) + delta;
    }

    private static string Family(string key) => key.Split('|')[0];

    /// <summary>从投影行取实体类型名：类型紧跟句柄段（E/A 行句柄在 index 1，P/B 行在 index 2——按句柄定位）。</summary>
    private static string TypeOf(string row, string key)
    {
        string handle = key.Split('|')[^1];
        string[] parts = row.Split('|');
        for (int i = 1; i < parts.Length - 1; i++)
            if (parts[i] == handle) return parts[i + 1];
        return "?";
    }

    private static string Tail(string row) => row.Length > 160 ? row[..160] + "…" : row;

    /// <summary>
    /// 类型限定记录探测：丢失实体是否作为**同类型记录**被写出（group-0 类型 + group-5 句柄）。
    /// 三个已知坑：①ACadSharp Handle.ToString() 十进制而 DXF 写十六进制（探针实证 72↔48）；
    /// ②存活实体句柄**跨往返保持不变**（非「重编」——共有句柄可按 E|handle 对齐即证），但丢失句柄的
    /// 十六进制值仍可能作为其他记录的所有者/硬指针（group 330/331/5）出现在 OBJECTS 节里，裸 group-5
    /// 匹配会命中这些同值指针行（首轮 design/16# 假阳性实证：hex 行前后是 331 硬指针链，非实体本身）。
    /// 必须按 `0 &lt;Type&gt; ... 5 &lt;hex&gt;` 记录内配对；
    /// ③配对必须强制 (code,value) 行奇偶锚定——否则某实体的值行恰为 "5"（如颜色=5）、
    /// 其后代码行恰为该 hex 时会被误判「在写出件=yes」，把 writer 丢失错怪成 reader 丢失。
    /// 从首个非空行锚定，代码行只认偶数位；330 硬指针引用是代码 330 不是 5，天然排除。
    /// </summary>
    internal static bool RecordInDxf(string[] lines, string handleDecimal, string type)
    {
        if (lines.Length < 2 || !ulong.TryParse(handleDecimal, out ulong dec)) return false;
        string hex = dec.ToString("X");
        int anchor = 0;
        while (anchor < lines.Length && lines[anchor].Trim().Length == 0) anchor++;
        string currentType = "";
        for (int i = anchor; i + 1 < lines.Length; i += 2)
        {
            string code = lines[i].Trim();
            string value = lines[i + 1].Trim();
            if (code == "0") currentType = value;
            else if (code == "5" && currentType.Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                string h = value.TrimStart('0');
                if (h.Length == 0) h = "0";
                if (h.Equals(hex, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    /// <summary>写出件读取三态：读成功 / 文件不存在 / 存在但 IO 不可读。</summary>
    private enum DxfReadState { Read, Missing, Unreadable }

    private static (bool Readable, string? Text) ReadWrittenDxf(DxfReadState state, string? text) => state switch
    {
        DxfReadState.Read => (true, text),
        DxfReadState.Missing => (false, null),
        _ => throw new IOException("working DXF unreadable"),
    };

    /// <summary>
    /// 三态读取 SaveWorking 落盘的 working DXF：<see cref="DxfReadState.Read"/> 携内容；
    /// 文件不存在 → <see cref="DxfReadState.Missing"/>；存在但读取抛 IOException（锁定/IO 故障）
    /// → <see cref="DxfReadState.Unreadable"/>。调用方必须区分后两者与「读到空内容」——
    /// 写出件不可判时不得据此断定 DxfWriter 静默丢弃（Task6 复审遗留 Minor 加固）。
    /// </summary>
    private static (DxfReadState State, string? Text) SafeRead(string path)
    {
        if (!File.Exists(path)) return (DxfReadState.Missing, null);
        try { return (DxfReadState.Read, File.ReadAllText(path)); }
        catch (IOException) { return (DxfReadState.Unreadable, null); }
        catch (UnauthorizedAccessException) { return (DxfReadState.Unreadable, null); }
    }

    private static string CopyToTemp(string source)
    {
        string dir = Path.Combine(Path.GetTempPath(), "corpus-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string copy = Path.Combine(dir, Path.GetFileName(source));
        File.Copy(source, copy);
        return copy;
    }

    private static void TryDeleteTree(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>逐图结果表落盘（UTF-8，尽力而为）：报告素材；写盘失败不影响判定。</summary>
    private static void TryWriteTable(string content)
    {
        try
        {
            string outDir = Path.Combine(CorpusTestLocator.RepoRoot, "outputs", "perf-baseline", "generalization");
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "roundtrip-corpus.md"), content,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (IOException) { }
    }
}
