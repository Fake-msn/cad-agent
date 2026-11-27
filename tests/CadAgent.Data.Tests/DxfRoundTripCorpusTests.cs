using System.Text;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.4：DXF 往返保真（语料 gated）。
/// 语料副本 `Load → SaveWorking → Reload` 后：顶层实体数与全空间 <see cref="DrawingSession.ComputeHash"/>
/// 必须不变。**失败不弱化**：不删断言、不加 Skip、不改口径——每张失败图披露
/// 实体数前后、首个差异句柄与差异内容（Proxy/Unknown 往返风险显性化，spec §10 决定修复或披露）。
/// 逐图结果（12 行表）尽力写 <c>outputs/perf-baseline/generalization/roundtrip-corpus.md</c>
/// （写盘失败不影响测试判定）。无计时断言。
/// </summary>
public class DxfRoundTripCorpusTests
{
    [Fact]
    public void SaveWorking_Reload_PreservesEntityCountAndHash()
    {
        var drawings = CorpusTestLocator.Drawings();
        if (drawings.Count == 0) return; // CI 无语料：等价 Skip（不 Assert.Fail）

        var failures = new List<string>();
        var table = new StringBuilder();
        table.AppendLine("# Task 6 §6.4 DXF 往返保真（语料逐图结果）");
        table.AppendLine();
        table.AppendLine($"生成：{DateTime.Now:yyyy-MM-dd HH:mm:ss}（DxfRoundTripCorpusTests 运行随记，非独立门禁产物）");
        table.AppendLine();
        table.AppendLine("| 图纸 | 实体数 before | 实体数 after | 计数 | 哈希 | 首差异句柄 |");
        table.AppendLine("|---|---|---|---|---|---|");

        foreach (string path in drawings)
        {
            string rel = Path.GetRelativePath(CorpusTestLocator.Resolve()!, path).Replace('\\', '/');
            string copy = CopyToTemp(path);
            try
            {
                var session = DrawingSession.Load(copy);
                int before = session.Doc.Entities.Count;
                string hashBefore = session.ComputeHash();
                List<string> rowsBefore = ProjectionRows(session);
                session.SaveWorking();
                session.Reload();
                int after = session.Doc.Entities.Count;
                string hashAfter = session.ComputeHash();
                List<string> rowsAfter = ProjectionRows(session);

                bool countOk = before == after;
                bool hashOk = hashBefore == hashAfter;
                string firstDiff = FirstDiff(rowsBefore, rowsAfter);
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | {1} | {2} | {3} | {4} | {5} |",
                    rel, before, after, countOk ? "OK" : "FAIL", hashOk ? "OK" : "FAIL", firstDiff));
                if (!countOk || !hashOk)
                    failures.Add($"{rel}: entities {before} -> {after}; hash {(hashOk ? "same" : "CHANGED")}; first diff: {firstDiff}");
            }
            catch (Exception ex)
            {
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | - | - | ERROR | ERROR | {1} |", rel, ex.GetType().Name + ": " + ex.Message));
                failures.Add($"{rel}: roundtrip threw {ex.GetType().Name}: {ex.Message}");
            }
            finally { TryDeleteTree(Path.GetDirectoryName(copy)!); }
        }

        TryWriteTable(table.ToString());
        Assert.True(failures.Count == 0,
            $"DXF 往返保真失败 {failures.Count}/{drawings.Count} 图（不弱化口径，逐项披露）:\n" +
            string.Join("\n", failures));
    }

    /// <summary>
    /// 全空间投影响应行（对齐 DrawingSession.ComputeHash 的投影字段集，仅诊断用）：
    /// L 层表 + E 模型实体 + P 纸面实体 + B 块定义实体 + A 插入属性，逐类深字段。
    /// 按句柄序，首差异行即披露“什么变了”。
    /// </summary>
    private static List<string> ProjectionRows(DrawingSession session)
    {
        var rows = new List<string>();
        foreach (var layer in session.Doc.Layers.OrderBy(l => l.Name, StringComparer.Ordinal))
            rows.Add($"L|{layer.Name}|{layer.Color}");
        foreach (var e in session.Doc.Entities.OrderBy(e => e.Handle))
            rows.Add(Proj("E", e));
        if (session.Doc.Layouts is not null)
            foreach (var layout in session.Doc.Layouts
                         .Where(l => l.IsPaperSpace && l.AssociatedBlock is not null)
                         .OrderBy(l => l.Name, StringComparer.Ordinal))
                foreach (var e in layout.AssociatedBlock!.Entities.OrderBy(e => e.Handle))
                    rows.Add(Proj("P|" + layout.Name, e));
        foreach (var block in session.Doc.BlockRecords
                     .Where(b => b.Layout is null)
                     .OrderBy(b => b.Name, StringComparer.Ordinal))
            foreach (var e in block.Entities.OrderBy(e => e.Handle))
                rows.Add(Proj("B|" + block.Name, e));
        return rows;
    }

    /// <summary>单实体深投影（字段集与 ComputeHash.ProjectEntity 同口径，FormattableString "R" 同格式）。</summary>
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

    private static string FirstDiff(List<string> a, List<string> b)
    {
        int n = Math.Min(a.Count, b.Count);
        for (int i = 0; i < n; i++)
            if (a[i] != b[i]) return $"#{i}: before={a[i]} after={b[i]}";
        if (a.Count != b.Count)
        {
            string? extra = a.Count > b.Count
                ? a.Skip(b.Count).FirstOrDefault()
                : b.Skip(a.Count).FirstOrDefault();
            return $"count {a.Count}->{b.Count}; extra@tail={extra}";
        }
        return "-"; // 行面全同 → 差异在层/块/纸面/属性投影（哈希仍可能不同）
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
