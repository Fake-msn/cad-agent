using System.Diagnostics;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>字体前置检查结果：Ok=false 时 <see cref="MissingHint"/> 为缺失字体文件名列举。</summary>
public sealed record FontPreflight(bool Ok, string? MissingHint);

/// <summary>
/// 深读前置检查（切片#2 spec §7/§11）：字体 / 外来 AutoCAD 实例 / <see cref="DeepReadInputs"/> 采集。
/// **本类只做只读探测与事实采集**——不判定（<c>DeepReadPolicy.Decide</c> 由调用方做）、
/// **不激活 COM、不结束任何他人进程**。前置检查失败一律不启动厂商实例（避免孤儿实例与
/// NETLOAD 安全框阻塞），故探测必须廉价且无副作用。
/// </summary>
public static class DeepReadPreflight
{
    /// <summary>测试 seam：进程名枚举（默认 <see cref="Process.GetProcesses()"/>）——测试注入以钉住外来实例判定，不触碰真实进程表。</summary>
    internal static Func<IEnumerable<string>> ProcessNames { get; set; } =
        () => Process.GetProcesses().Select(p => p.ProcessName).ToArray();

    /// <summary>字体搜索的额外目录环境变量名（分号分隔）。</summary>
    internal const string FontPathsVariable = "CADAGENT_FONT_PATHS";

    /// <summary>运行时选择环境变量名（无 → zwcad 语义，与 <c>CommandRouter.ResolveRuntimeName</c> 一致）。</summary>
    internal const string RuntimeVariable = "CADAGENT_RUNTIME";

    /// <summary>深读退出开关（操作者显式降级）。</summary>
    internal const string NoDeepFlag = "--no-deep";

    /// <summary>
    /// 字体前置检查（best-effort）：<c>TextStyle.Filename</c>/<c>BigFontFilename</c> 若在
    /// 图纸目录 / Windows Fonts / <c>CADAGENT_FONT_PATHS</c>（分号）都找不到 → Ok=false。
    /// 不是保证：漏判仍有桥看门狗兜底；误判可 --no-deep 绕过。
    /// </summary>
    public static FontPreflight CheckFonts(DrawingSession drawing)
    {
        var dirs = FontSearchDirectories(drawing);
        var missing = new List<string>();
        foreach (var style in drawing.Doc.TextStyles)
        {
            foreach (string? name in new[] { style.Filename, style.BigFontFilename })
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (FontExists(name.Trim(), dirs)) continue;
                if (!missing.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase))
                    missing.Add(name.Trim());
            }
        }
        return missing.Count == 0
            ? new FontPreflight(true, null)
            : new FontPreflight(false,
                string.Join("、", missing) + "（图纸目录/Windows Fonts/" + FontPathsVariable + " 均未找到）");
    }

    /// <summary>外来 CAD 实例探测（只读，不结束任何进程）：存在 AutoCAD 进程即视为他方会话。</summary>
    public static bool ForeignInstanceRunning() =>
        ProcessNames().Any(n => string.Equals(n, VendorProfiles.Acad.ProcessName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 采集 <see cref="DeepReadInputs"/>（不做判定、不启 COM）。census 计数由调用方给出；
    /// 运行时用 CADAGENT_RUNTIME=="acad"（未知/空白按非 acad，用法错误由命令层报）；
    /// 桥用 <see cref="AcadRuntime.CheckBridgeAvailability"/>（纯只读：DLL 解析 + 空桩扫描 + TRUSTEDPATHS）。
    /// </summary>
    public static DeepReadInputs CollectInputs(string[] args, DrawingSession drawing, int tchClassCount)
    {
        var fonts = CheckFonts(drawing);
        var bridge = AcadRuntime.CheckBridgeAvailability();
        string runtime = (Environment.GetEnvironmentVariable(RuntimeVariable) ?? "zwcad").Trim().ToLowerInvariant();
        return new DeepReadInputs(
            RuntimeIsAcad: runtime == "acad",
            BridgeAvailable: bridge.Available,
            BridgeProblem: bridge.Problem,
            FontPreflightOk: fonts.Ok,
            MissingFontHint: fonts.MissingHint,
            ForeignInstanceRunning: ForeignInstanceRunning(),
            TchClassCount: tchClassCount,
            UserOptedOut: args.Contains(NoDeepFlag, StringComparer.Ordinal));
    }

    /// <summary>
    /// 字体搜索目录（按序去重）：图纸目录 → Windows Fonts → CADAGENT_FONT_PATHS 各项。
    /// 不存在的目录也保留（File.Exists 组合探测自然失败），无可搜索时返回空集。
    /// </summary>
    private static List<string> FontSearchDirectories(DrawingSession drawing)
    {
        var dirs = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            if (!dirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) dirs.Add(dir);
        }

        try { Add(Path.GetDirectoryName(drawing.SourcePath)); } catch { /* 非法路径→跳过该来源 */ }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Fonts));
        string? extra = Environment.GetEnvironmentVariable(FontPathsVariable);
        if (!string.IsNullOrWhiteSpace(extra))
            foreach (string part in extra.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                Add(part);
        return dirs;
    }

    /// <summary>
    /// 字体名解析：绝对路径直接查文件；相对名在各搜索目录下查同名文件。
    /// 字体名可能只是 "romans.shx"（SHX）或 "arial.ttf"（TrueType），也允许带子目录。
    /// </summary>
    private static bool FontExists(string name, List<string> dirs)
    {
        if (Path.IsPathRooted(name)) return FileExists(name);
        foreach (string dir in dirs)
        {
            string candidate;
            try { candidate = Path.Combine(dir, name); } catch { continue; } // 非法名字（通配/保留字符）→该目录不命中
            if (FileExists(candidate)) return true;
        }
        return false;
    }

    private static bool FileExists(string path)
    {
        try { return File.Exists(path); } catch { return false; }
    }
}
