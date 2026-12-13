using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CadAgent.Core;

/// <summary>
/// 切片#1：提案存储。原子写（tmp+GUID+Move，覆盖既有文件；失败清理 tmp）；
/// Load 不吞损坏（抛异常由 CLI LoadOrReject 留痕拒绝，不静默当空）；源哈希覆盖
/// 房间 Id|PolygonHash 与排序后的障碍 Handle|Bbox（stale 判据）。
/// </summary>
public static class LightingProposalStore
{
    public static List<LightingProposal> Load(string path)
    {
        if (!File.Exists(path)) return new List<LightingProposal>();
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<LightingProposal>>(json)
               ?? throw new InvalidDataException($"提案文件为空或无法解析: {path}");
    }

    public static void Save(string path, IEnumerable<LightingProposal> proposals)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(proposals.ToList()));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public static string ComputeSourceHash(RoomCandidate room, IReadOnlyList<ObstacleItem> obstacles)
    {
        var sb = new StringBuilder();
        sb.Append(room.Id).Append('|').Append(room.PolygonHash).Append('\n');
        foreach (var o in obstacles.OrderBy(o => o.Handle, StringComparer.Ordinal))
        {
            sb.Append(o.Handle).Append('|');
            if (o.Bbox is { Length: > 0 })
                foreach (double v in o.Bbox)
                    sb.Append(v.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            sb.Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
