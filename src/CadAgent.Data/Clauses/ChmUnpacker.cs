using System.Diagnostics;

namespace CadAgent.Data.Clauses;

public sealed record ChmUnpackResult(bool Ok, string? UnpackDir, int FileCount, string? Error);

/// <summary>
/// ③CHM 解包（spec §0.2 发现①）：hh.exe -decompile 只吃**纯 ASCII 路径**（中文/· 静默失败返回 0）。
/// 头验 ITSF；进程退出后按「文件数稳定」轮询收敛；测试缝 RunHhForTests/PollIntervalForTests。
/// 终审 C1：显式目录非空拒绝复用（防混库，UnpackDir 回 null 护用户内容）；默认临时目录解包前删除重建自清。
/// </summary>
public static class ChmUnpacker
{
    public const string FallbackAsciiDir = @"C:\ProgramData\CadAgent\chm-unpack";
    internal static Func<string, string, int> RunHhForTests = DefaultRunHh;
    internal static TimeSpan PollIntervalForTests = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PollDeadline = TimeSpan.FromMinutes(10);

    public static bool IsAsciiPath(string p) => !string.IsNullOrEmpty(p) && p.All(c => c < 128);

    public static bool IsChmHeader(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> b = stackalloc byte[4];
            return fs.Read(b) == 4 && b[0] == 'I' && b[1] == 'T' && b[2] == 'S' && b[3] == 'F';
        }
        catch { return false; }
    }

    public static string? DefaultUnpackDir()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "cadagent-chm-unpack");
        if (IsAsciiPath(tmp)) return tmp;
        return IsAsciiPath(FallbackAsciiDir) ? FallbackAsciiDir : null;
    }

    public static ChmUnpackResult Unpack(string chmPath, string? unpackDir = null)
    {
        if (!File.Exists(chmPath))
            return new ChmUnpackResult(false, null, 0, $"CHM 不存在: {Path.GetFileName(chmPath)}");
        if (!IsChmHeader(chmPath))
            return new ChmUnpackResult(false, null, 0, "非合法 CHM（缺 ITSF 魔数）");
        if (!IsAsciiPath(chmPath))
            return new ChmUnpackResult(false, null, 0,
                "源 CHM 路径须为纯 ASCII（hh.exe 对非 ASCII 源 CHM 路径会静默失败）；请先把 CHM 复制到纯 ASCII 路径（如 C:\\Temp\\src.chm）再重试");
        string? dir = unpackDir ?? DefaultUnpackDir();
        if (dir is not null) dir = Path.GetFullPath(dir);
        if (dir is null || !IsAsciiPath(dir))
            return new ChmUnpackResult(false, null, 0,
                "解包目录须为纯 ASCII 路径（hh.exe 中文路径会静默失败）；请用 --unpack-dir 指定如 C:\\ProgramData\\CadAgent\\chm-unpack");
        if (unpackDir is not null)
        {
            // 终审 C1-裁定1：显式目标目录已存在且非空（含任意文件/子目录）→ 拒绝复用。
            // hh 不清旧产物，复用会让上次解包残留混入本次语料（混库）且 chm 哈希只记本次 → stale 守卫失明。
            // UnpackDir 回 null：目录里是用户既有内容，交由 CLI 失败清理会误删（失败清理仅及本次 hh 半成品）。
            if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
                return new ChmUnpackResult(false, null, 0,
                    "解包目录已存在且非空（复用会混入上次解包产物）；请先清空该目录或换新目录（避免混入上次解包产物）");
            Directory.CreateDirectory(dir);   // 不存在则创建 / 空目录沿用
        }
        else
        {
            // 终审 C1-裁定2：默认临时目录为产品自有，解包前删除重建（自清防混库）；删不掉仍脏 → 拒绝（fail-closed）。
            if (Directory.Exists(dir))
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
            Directory.CreateDirectory(dir);
            if (Directory.EnumerateFileSystemEntries(dir).Any())
                return new ChmUnpackResult(false, null, 0,
                    "解包临时目录残留上次产物且无法清理（防混库已拒绝）；请手动删除该目录后重试");
        }
        int rc = RunHhForTests(dir, chmPath);
        if (rc != 0)
            return new ChmUnpackResult(false, dir, 0, $"hh.exe 退出码 {rc}");

        int last = -1, stable = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < PollDeadline)
        {
            int c = CountFiles(dir);
            if (c > 0 && c == last)
            {
                if (++stable >= 2) return new ChmUnpackResult(true, dir, c, null);
            }
            else { stable = 0; last = c; }
            Thread.Sleep(PollIntervalForTests);
        }
        return new ChmUnpackResult(false, dir, last, last == 0 ? "解包超时且零产物" : "解包轮询超时（产物可能不全）");
    }

    private static int CountFiles(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count() : 0;

    internal static int DefaultRunHh(string dir, string chm)
    {
        try
        {
            var psi = new ProcessStartInfo("hh.exe") { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-decompile");
            psi.ArgumentList.Add(dir);
            psi.ArgumentList.Add(chm);
            using var p = Process.Start(psi)!;
            p.WaitForExit(15000);   // hh 异步拉起，尽快返回；产物由文件数稳定轮询收敛
            return 0;
        }
        catch { return -1; }
    }
}
