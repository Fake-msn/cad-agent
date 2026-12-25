using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseIngestResult(string OutPath, int EntryCount, IReadOnlyList<string> Warnings);

/// <summary>
/// 落盘 MinerU 原始层 JSON 到 standards-src（spec §4.3 坑 2/3/4）：
/// 命名 MinerU_<名>__<yyyyMMddHHmmss>.json（MinerUJsonSegmenter 的 StampRx 去戳）；同标准名重跑=替换；
/// 零条目报原因 + 兜底提示（不猜条目）。
/// </summary>
public static class ClauseIngestService
{
    public static ClauseIngestResult Write(string standardsDir, string standardName, string layoutJson, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(standardName)) throw new ArgumentException("标准名不能为空", nameof(standardName));
        Directory.CreateDirectory(standardsDir);
        string stamp = now.ToString("yyyyMMddHHmmss");
        string outPath = Path.Combine(standardsDir, $"MinerU_{standardName}__{stamp}.json");

        // 坑 2：去戳对比——同标准名旧戳文件先删（重跑替换、不重复入）
        string targetBase = $"MinerU_{standardName}";
        foreach (string old in Directory.GetFiles(standardsDir, "MinerU_*.json"))
        {
            string stem = Path.GetFileNameWithoutExtension(old);
            int sep = stem.LastIndexOf("__", StringComparison.Ordinal);
            string baseName = sep > 0 ? stem[..sep] : stem;
            if (string.Equals(baseName, targetBase, StringComparison.Ordinal)
                && !string.Equals(Path.GetFileName(old), Path.GetFileName(outPath), StringComparison.Ordinal))
                File.Delete(old);
        }

        File.WriteAllText(outPath, layoutJson);

        var seg = MinerUJsonSegmenter.Segment(layoutJson, Path.GetFileName(outPath));
        var warnings = new List<string>();
        if (seg.Entries.Count == 0)
        {
            // 坑 3：零条目+原因
            warnings.Add("零条目：MinerU 原始层切不出条款号条目（无带条款号 title / 表格式），未入库任何条款");
            // 坑 4：兜底口径
            warnings.Add("兜底：该本走已核验 extraction 层兜底，或记为源缺口（不硬凑数字）");
        }
        return new ClauseIngestResult(outPath, seg.Entries.Count, warnings);
    }
}
