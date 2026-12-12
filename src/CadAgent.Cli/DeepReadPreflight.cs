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
/// 注意 <c>--no-deep</c> **不是字体门的绕过开关**：它整体关闭深读
/// （<see cref="DeepReadInputs.UserOptedOut"/>，不深读、也就不需要字体），
/// 而非「跳过字体检查、继续深读」；字体缺失的补救是把 SHX 所在目录加入
/// <see cref="FontPathsVariable"/>。
/// </summary>
public static class DeepReadPreflight
{
    /// <summary>测试 seam：进程名枚举（默认 <see cref="Process.GetProcesses()"/>）——测试注入以钉住外来实例判定，不触碰真实进程表。</summary>
    internal static Func<IEnumerable<string>> ProcessNames { get; set; } =
        () => Process.GetProcesses().Select(p => p.ProcessName).ToArray();

    /// <summary>
    /// 测试 seam：已安装 AutoCAD 的字体目录枚举（默认 <see cref="DefaultInstalledFontDirs"/>：
    /// 只读注册表扫描 <c>&lt;AcadLocation&gt;\Fonts</c>）——测试注入以钉住「真实 SHX 在安装目录」
    /// 这一来源，且不因注册表布局差异而抖动。默认实现**绝不抛**：不可读的根/键安静跳过。
    /// </summary>
    internal static Func<IEnumerable<string>> InstalledFontDirs { get; set; } = DefaultInstalledFontDirs;

    /// <summary>字体搜索的额外目录环境变量名（分号分隔）。</summary>
    internal const string FontPathsVariable = "CADAGENT_FONT_PATHS";

    /// <summary>运行时选择环境变量名（无 → zwcad 语义，与 <c>CommandRouter.ResolveRuntimeName</c> 一致）。</summary>
    internal const string RuntimeVariable = "CADAGENT_RUNTIME";

    /// <summary>深读退出开关（操作者显式降级）。</summary>
    internal const string NoDeepFlag = "--no-deep";

    /// <summary>
    /// 字体前置检查（best-effort）：<c>TextStyle.Filename</c>/<c>BigFontFilename</c> 若在
    /// 图纸目录 / Windows Fonts / 已安装 AutoCAD 的 <c>Fonts</c> / <see cref="FontPathsVariable"/>
    /// （分号）都找不到 → Ok=false。绝对路径（作者机上的 <c>C:\...\hztxt.shx</c>）先原样探测，
    /// 不存在再退回按文件名在各目录中搜索——分发后该绝对路径必然失效，只有文件名还有意义。
    /// 不是保证：漏判仍有桥看门狗兜底；字体缺失的补救见 <see cref="FontPathsVariable"/>
    /// （<c>--no-deep</c> 是关闭深读，不是跳过字体门）。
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
                string.Join("、", missing) + "（图纸目录/Windows Fonts/AutoCAD Fonts/" + FontPathsVariable +
                " 均未找到）（可将 SHX 所在目录加入 " + FontPathsVariable + "）");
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
    /// 字体搜索目录（按序去重）：图纸目录 → Windows Fonts → 已安装 AutoCAD 的
    /// <c>&lt;AcadLocation&gt;\Fonts</c> → CADAGENT_FONT_PATHS 各项。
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

        // 相对源路径（如 `rel.dxf`）必须先 GetFullPath：GetDirectoryName("rel.dxf") 返回 ""，
        // 图纸目录整个丢失 → 图纸旁 SHX 一律误判缺失。GetFullPath 按当前工作目录解析，
        // 与 DrawingSession.Load 打开相对路径时的解析口径一致。
        try { Add(Path.GetDirectoryName(Path.GetFullPath(drawing.SourcePath))); } catch { /* 非法路径→跳过该来源 */ }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Fonts));
        // 真实 SHX 多在 AutoCAD 安装目录的 Fonts 下，而不在 %WINDIR%\Fonts（后者基本只有 TrueType）。
        // 只给三源（图纸目录/Windows Fonts/环境变量）会把绝大多数真图误判为缺字体。
        try
        {
            foreach (string dir in InstalledFontDirs() ?? Array.Empty<string>())
                Add(dir);
        }
        catch { /* 注册表/枚举异常→该来源缺失，不得让字体探测整体失败 */ }
        string? extra = Environment.GetEnvironmentVariable(FontPathsVariable);
        if (!string.IsNullOrWhiteSpace(extra))
            foreach (string part in extra.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                Add(part);
        return dirs;
    }

    /// <summary>
    /// 字体名解析：绝对路径先原样查文件（命中即返回），**未命中则退回按文件名在各搜索目录下搜索**——
    /// 图纸常引用作者机绝对路径 <c>C:\...\fonts\hztxt.shx</c>，分发/换机后该绝对路径必然不存在，
    /// 但同名 SHX 常就在图纸目录或 AutoCAD Fonts 里（此时不应判缺失）。
    /// 相对名先按原样（允许带子目录）查，再按文件名查一遍。
    /// 字体名可能只是 "romans.shx"（SHX）或 "arial.ttf"（TrueType）。
    /// </summary>
    private static bool FontExists(string name, List<string> dirs)
    {
        bool rooted;
        try { rooted = Path.IsPathRooted(name); } catch { rooted = false; } // 非法名字→按相对名探测（必失败即缺失）
        if (rooted && FileExists(name)) return true;
        foreach (string candidateName in CandidateFontNames(name))
        {
            foreach (string dir in dirs)
            {
                string candidate;
                try { candidate = Path.Combine(dir, candidateName); } catch { break; } // 非法名字（通配/保留字符）→该名不命中
                if (FileExists(candidate)) return true;
            }
        }
        return false;
    }

    /// <summary>候选字体名（按序）：相对名保留原样（可带子目录）；再补纯文件名（去目录前缀）。</summary>
    private static List<string> CandidateFontNames(string name)
    {
        var names = new List<string>();
        bool rooted;
        try { rooted = Path.IsPathRooted(name); } catch { rooted = true; } // 非法→只试纯文件名
        if (!rooted) names.Add(name);
        string leaf = "";
        try { leaf = Path.GetFileName(name); } catch { /* 非法字符→无纯文件名可用 */ }
        if (!string.IsNullOrWhiteSpace(leaf) && !names.Contains(leaf, StringComparer.OrdinalIgnoreCase))
            names.Add(leaf);
        return names;
    }

    private static bool FileExists(string path)
    {
        try { return File.Exists(path); } catch { return false; }
    }

    /// <summary>
    /// 默认已安装字体目录（只读注册表）：HKLM/HKCU 的
    /// <c>Software\Autodesk\AutoCAD\R*\ACAD-*\AcadLocation</c> → <c>&lt;loc&gt;\Fonts</c>，
    /// 并兼容把安装根直接挂在 <c>R*</c> 下的布局（<c>Software\Autodesk\AutoCAD\R*\AcadLocation</c>）。
    /// 每根独立 try/catch：HKLM 不可读不得连带跳过 HKCU（用户级覆盖是缺 HKLM 时的唯一来源）；
    /// **绝不抛**——字体探测是 best-effort，注册表异常只意味着「该来源缺失」。
    /// </summary>
    private static IEnumerable<string> DefaultInstalledFontDirs()
    {
        var locations = new List<string>();
        foreach (var root in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            try
            {
                using var acad = root.OpenSubKey(@"Software\Autodesk\AutoCAD");
                if (acad == null) continue;
                foreach (string release in acad.GetSubKeyNames())
                {
                    if (!release.StartsWith("R", StringComparison.OrdinalIgnoreCase)) continue;
                    using var rk = acad.OpenSubKey(release);
                    if (rk == null) continue;
                    if (rk.GetValue("AcadLocation") is string releaseLoc && !string.IsNullOrWhiteSpace(releaseLoc))
                        locations.Add(releaseLoc);
                    foreach (string product in rk.GetSubKeyNames())
                    {
                        if (!product.StartsWith("ACAD-", StringComparison.OrdinalIgnoreCase)) continue;
                        using var pk = rk.OpenSubKey(product);
                        if (pk?.GetValue("AcadLocation") is string loc && !string.IsNullOrWhiteSpace(loc))
                            locations.Add(loc);
                    }
                }
            }
            catch
            {
                // 该根/该键不可读（权限/布局差异）→ 继续下一根；不得静默当「无安装」。
            }
        }

        var fontDirs = new List<string>();
        foreach (string location in locations)
        {
            try
            {
                string dir = Path.Combine(location, "Fonts");
                if (!fontDirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) fontDirs.Add(dir);
            }
            catch { /* 非法安装路径→跳过 */ }
        }
        return fontDirs;
    }
}
