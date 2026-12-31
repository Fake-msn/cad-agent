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
/// <see cref="FontPathsVariable"/>，或由人工设 <see cref="SkipFontPreflightVariable"/>=1——
/// 该环境变量本身就是协议 §1 的「人工决定忽略缺失 SHX」显式机制（记录在案、缺失清单仍披露）。
/// </summary>
public static class DeepReadPreflight
{
    /// <summary>测试 seam：进程名枚举（默认 <see cref="Process.GetProcesses()"/>）——测试注入以钉住外来实例判定，不触碰真实进程表。</summary>
    internal static Func<IEnumerable<string>> ProcessNames { get; set; } =
        () => Process.GetProcesses().Select(p => p.ProcessName).ToArray();

    /// <summary>
    /// 测试 seam：已安装 AutoCAD 的字体目录枚举（默认 <see cref="DefaultInstalledFontDirs"/>：
    /// 只读注册表扫描 <c>&lt;INSTALLDIR&gt;\Fonts</c>）——测试注入以钉住「真实 SHX 在安装目录」
    /// 这一来源，且不因注册表布局差异而抖动。默认实现**绝不抛**：不可读的根/键安静跳过。
    /// </summary>
    internal static Func<IEnumerable<string>> InstalledFontDirs { get; set; } = DefaultInstalledFontDirs;

    /// <summary>
    /// 测试 seam：天正（Tangent）安装根枚举（默认 <see cref="DefaultTangentFontRoots"/>：<c>C:\Tangent</c>
    /// + <see cref="TangentRootsVariable"/> 追加根）。发现逻辑按 <c>&lt;root&gt;\*\sys*</c> 扫描各产品
    /// SYS 目录（见 <see cref="DiscoverTangentSysDirs"/>）；测试注入临时根即可钉住发现，
    /// 不依赖本机是否装了天正。默认实现**绝不抛**。
    /// </summary>
    internal static Func<IEnumerable<string>> TangentFontRoots { get; set; } = DefaultTangentFontRoots;

    /// <summary>
    /// 测试 seam：AutoCAD 的 <c>UserDataCache\Support</c> 与漫游用户 <c>Support</c> 字体目录
    /// （默认 <see cref="DefaultUserDataCacheFontDirs"/>：注册表安装目录下
    /// <c>&lt;INSTALLDIR&gt;\UserDataCache\Support</c> + <c>%APPDATA%\Autodesk\AutoCAD &lt;ver&gt;\&lt;release&gt;[\&lt;lang&gt;]\Support</c>）。
    /// 只返回**存在**的目录；默认实现**绝不抛**。
    /// </summary>
    internal static Func<IEnumerable<string>> UserDataCacheFontDirs { get; set; } = DefaultUserDataCacheFontDirs;

    /// <summary>字体搜索的额外目录环境变量名（分号分隔）。</summary>
    internal const string FontPathsVariable = "CADAGENT_FONT_PATHS";

    /// <summary>天正安装根追加环境变量名（分号分隔；与默认 <c>C:\Tangent</c> 合并去重）。</summary>
    internal const string TangentRootsVariable = "CADAGENT_TANGENT_ROOTS";

    /// <summary>
    /// 人工「忽略缺失 SHX」显式开关（协议 §1 的人工决定项）：设 <c>1</c> 即人工决定
    /// **忽略字体缺失继续深读**——该设置本身就是记录在案的「忽略」决定：缺失清单仍随
    /// <see cref="FontPreflight.MissingHint"/> 下行（<see cref="DeepReadInputs.MissingFontHint"/>），
    /// 供指引/证据/审计披露，**绝不静默**。未设时字体缺失照常降级 font-missing；
    /// <c>--no-deep</c> 依旧不是绕过开关（那是整体关闭深读）。
    /// </summary>
    internal const string SkipFontPreflightVariable = "CADAGENT_SKIP_FONT_PREFLIGHT";

    /// <summary>运行时选择环境变量名（无 → zwcad 语义，与 <c>CommandRouter.ResolveRuntimeName</c> 一致）。</summary>
    internal const string RuntimeVariable = "CADAGENT_RUNTIME";

    /// <summary>深读退出开关（操作者显式降级）。</summary>
    internal const string NoDeepFlag = "--no-deep";

    /// <summary>
    /// 字体前置检查（best-effort）：<c>TextStyle.Filename</c>/<c>BigFontFilename</c> 若在
    /// 图纸目录 / Windows Fonts / 已安装 AutoCAD 的 <c>&lt;INSTALLDIR&gt;\Fonts</c> /
    /// AutoCAD <c>UserDataCache\Support</c> 与漫游 <c>Support</c> / 天正 <c>&lt;root&gt;\*\sys*</c> /
    /// <see cref="FontPathsVariable"/>（分号）都找不到 → Ok=false。AutoCAD 样式字体名**不带
    /// 扩展名**（TXT、SIMPLEX…），磁盘文件是 <c>TXT.shx</c> 等——无扩展名时按
    /// <c>.shx/.SHX/.ttf</c> 变体一并探测（Windows 下 <c>File.Exists</c> 大小写不敏感，
    /// 大小写变体足够）。绝对路径（作者机上的 <c>C:\...\hztxt.shx</c>）先原样探测，
    /// 不存在再退回按文件名在各目录中搜索——分发后该绝对路径必然失效，只有文件名还有意义。
    /// 人工「忽略」开关 <see cref="SkipFontPreflightVariable"/>=1：Ok=true 但 MissingHint
    /// 仍携带缺失清单（决定被披露，不静默）。不是保证：漏判仍有桥看门狗兜底；字体缺失的
    /// 补救见 <see cref="FontPathsVariable"/>（<c>--no-deep</c> 是关闭深读，不是跳过字体门）。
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
        if (missing.Count == 0) return new FontPreflight(true, null);
        string hint = string.Join("、", missing) + "（图纸目录/Windows Fonts/AutoCAD Fonts/UserDataCache/天正 SYS/" + FontPathsVariable +
            " 均未找到）（可将 SHX 所在目录加入 " + FontPathsVariable + "）";
        // 人工「忽略」开关（协议 §1）：显式设 1 即记录在案的决定 → 门放行；
        // 缺失清单仍随 MissingHint 下行，供指引/证据/审计披露——决定被披露，绝不静默。
        if (string.Equals(Environment.GetEnvironmentVariable(SkipFontPreflightVariable)?.Trim(), "1", StringComparison.Ordinal))
            return new FontPreflight(true, hint);
        return new FontPreflight(false, hint);
    }

    /// <summary>
    /// 测试 seam：既有 CAD 实例的**归属处置**（默认 <see cref="VendorGuard.EnsureNoForeignInstance"/>——
    /// 与产品启动前守卫**同一套**归属判定与处置：<c>Own</c> 按显式授权清除后继续 /
    /// <c>Unknown</c> 轮询等待至超时 / <c>UserSession</c> 立即报告且**不代为关闭**）。
    /// <para>T9 复审 I-2：旧口径「任意 acad 进程名命中即视为他方会话 → 降级 foreign-instance」
    /// 无法区分本工具残留 / 另一任务 / 用户会话，**本工具残留会直接降级**——这正是用户判定不可接受的
    /// 「因有 CAD 进程就降低执行标准」。</para>
    /// </summary>
    internal static Action<VendorProfile> OwnershipGuard { get; set; } = VendorGuard.EnsureNoForeignInstance;

    /// <summary>
    /// 既有 CAD 实例的归属处置结论：<c>MustStop</c>=true 时 <paramref name="Reason"/> 为归属明细原文。
    /// <para>存在性快路径保留（既有可注入点 <see cref="ProcessNames"/> 必须保留）：无本厂商进程名即放行，
    /// 不做详情枚举/归属判定。**只读**：不启动、不附着、不关闭、不杀死任何进程
    /// （清除本工具残留仅在 <c>CADAGENT_ALLOW_KILL_OWN_INSTANCE=1</c> 显式授权 + 二次校验一致时由守卫执行）。</para>
    /// <para>T9 复审第二轮 N-7：本方法**可能经守卫清除本工具残留**（非纯只读探测）——
    /// 需要如实观测时用 <see cref="ForeignInstanceDispositionDetail"/>（含「是否调用了归属守卫」
    /// 与「是否发生了清除」），审计不得只记一个 <c>foreignInstance</c> 布尔。</para>
    /// </summary>
    internal static (bool MustStop, string? Reason) ForeignInstanceDisposition()
    {
        var d = ForeignInstanceDispositionDetail();
        return (d.MustStop, d.Reason);
    }

    /// <summary>
    /// T9 复审第二轮 N-7：归属处置结论 + **副作用可观测性**。
    /// <list type="bullet">
    /// <item><c>GuardInvoked</c>——是否真的调用了归属守卫（存在性快路径未命中时为 false）。</item>
    /// <item><c>Cleared</c>——本次调用期间守卫实际**发出**清除动作的次数
    ///   （<see cref="VendorGuard.ClearedInstanceCount"/> 的差分）。</item>
    /// </list>
    /// </summary>
    internal static (bool MustStop, string? Reason, bool GuardInvoked, int Cleared) ForeignInstanceDispositionDetail()
    {
        if (!ProcessNames().Any(n => string.Equals(n, VendorProfiles.Acad.ProcessName, StringComparison.OrdinalIgnoreCase)))
            return (false, null, false, 0);

        int before = VendorGuard.ClearedInstanceCount;
        try
        {
            OwnershipGuard(VendorProfiles.Acad);
            return (false, null, true, VendorGuard.ClearedInstanceCount - before);   // 干净窗口（或本工具残留已按显式授权清除）→ 继续深读
        }
        catch (CadRuntimeException ex)
        {
            // UserSession / 未授权的 Own / 轮询超时的 Unknown → 如实报告并停手
            return (true, ex.Message, true, VendorGuard.ClearedInstanceCount - before);
        }
    }

    /// <summary>
    /// 是否存在**必须停手**的既有 CAD 实例（只读探测 + 归属判定）。
    /// <para>T9 复审 I-2：不再是「存在 AutoCAD 进程即视为他方会话」。</para>
    /// <para>T9 复审第二轮 N-7：**方法名保留**（既有调用方/测试依赖），但语义不再是纯只读——
    /// 在 <c>CADAGENT_ALLOW_KILL_OWN_INSTANCE=1</c> 显式授权下会经守卫清除本工具残留；
    /// 审计侧须用 <see cref="ForeignInstanceDispositionDetail"/> 的 <c>GuardInvoked</c>/<c>Cleared</c> 体现该副作用。</para>
    /// </summary>
    public static bool ForeignInstanceRunning() => ForeignInstanceDisposition().MustStop;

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
        // T9 复审 I-2：按归属分流（Own 按授权清除后继续 / Unknown 轮询 / UserSession 报告并停），
        // 停手时把归属明细原文一并下传给判定，供指引与审计如实披露。
        // T9 复审第二轮 N-7：同时下传「是否调用了归属守卫 / 是否发生了清除」供审计如实记录副作用。
        var foreign = ForeignInstanceDispositionDetail();
        return new DeepReadInputs(
            RuntimeIsAcad: runtime == "acad",
            BridgeAvailable: bridge.Available,
            BridgeProblem: bridge.Problem,
            FontPreflightOk: fonts.Ok,
            MissingFontHint: fonts.MissingHint,
            ForeignInstanceRunning: foreign.MustStop,
            TchClassCount: tchClassCount,
            UserOptedOut: args.Contains(NoDeepFlag, StringComparer.Ordinal),
            ForeignInstanceDetail: foreign.Reason,
            ForeignGuardInvoked: foreign.GuardInvoked,
            ForeignInstancesCleared: foreign.Cleared);
    }

    /// <summary>
    /// 字体搜索目录（按序去重）：图纸目录 → Windows Fonts → 已安装 AutoCAD 的
    /// <c>&lt;INSTALLDIR&gt;\Fonts</c> → AutoCAD <c>UserDataCache\Support</c> / 漫游 <c>Support</c> →
    /// 天正 <c>&lt;root&gt;\*\sys*</c> → CADAGENT_FONT_PATHS 各项。
    /// 前两类旧源不存在的目录也保留（File.Exists 组合探测自然失败）；后两类发现源只收已存在目录；
    /// 无可搜索时返回空集。<c>internal</c> 仅为测试钉住顺序与去重。
    /// </summary>
    internal static List<string> FontSearchDirectories(DrawingSession drawing)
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
        // 真实 SHX 多在 AutoCAD 安装目录的 Fonts 下（<INSTALLDIR>\Fonts），而不在 %WINDIR%\Fonts
        // （后者基本只有 TrueType）。只给三源（图纸目录/Windows Fonts/环境变量）会把绝大多数
        // 真图误判为缺字体。
        try
        {
            foreach (string dir in InstalledFontDirs() ?? Array.Empty<string>())
                Add(dir);
        }
        catch { /* 注册表/枚举异常→该来源缺失，不得让字体探测整体失败 */ }
        // AutoCAD 的 UserDataCache\Support（实测 …\AutoCAD 2014\UserDataCache\Support）与漫游用户
        // Support（…\Roaming\Autodesk\AutoCAD 2014\R19.1\chs\Support）带随安装下发的 SHX——
        // 不在 <INSTALLDIR>\Fonts 里，缺该源会把真图误判为缺字体并关停深读。
        try
        {
            foreach (string dir in UserDataCacheFontDirs() ?? Array.Empty<string>())
                Add(dir);
        }
        catch { /* 漫游/安装目录不可读→该来源缺失，不得让字体探测整体失败 */ }
        // 天正（Tangent）把 SHX 随产品放在 <root>\<产品>\sys*（如 TElecT20V5\sys、TArchT20V10\sys24x64），
        // 既不在 %WINDIR%\Fonts 也不在 AutoCAD Fonts——缺该源会把天正图误判为缺字体并关停深读。
        try
        {
            foreach (string dir in DiscoverTangentSysDirs(TangentFontRoots()))
                Add(dir);
        }
        catch { /* 天正根不可读→该来源缺失，不得让字体探测整体失败 */ }
        string? extra = Environment.GetEnvironmentVariable(FontPathsVariable);
        if (!string.IsNullOrWhiteSpace(extra))
            foreach (string part in extra.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                Add(part);
        return dirs;
    }

    /// <summary>
    /// 天正 SYS 字体目录发现（<c>&lt;root&gt;\*\sys*</c>）：天正把 SHX 放在各产品版本的
    /// <c>sys*</c> 子目录（<c>sys</c>、<c>sys18x64</c>…<c>sys24x64</c>）。只返回**已存在**的目录，
    /// 顺序确定（根序 → 产品名序 → SYS 目录名序，均序数忽略大小写排序），大小写不敏感去重；
    /// 枚举/权限异常安静跳过——**绝不抛**。
    /// </summary>
    internal static List<string> DiscoverTangentSysDirs(IEnumerable<string>? roots)
    {
        var dirs = new List<string>();
        if (roots == null) return dirs;
        string[] rootList;
        try { rootList = roots.ToArray(); } catch { return dirs; }
        foreach (string root in rootList)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string[] products;
            try { products = Directory.GetDirectories(root); } catch { continue; } // 根不存在/不可读→跳过
            Array.Sort(products, StringComparer.OrdinalIgnoreCase);
            foreach (string product in products)
            {
                string[] sysDirs;
                try { sysDirs = Directory.GetDirectories(product, "sys*"); } catch { continue; }
                Array.Sort(sysDirs, StringComparer.OrdinalIgnoreCase);
                foreach (string sys in sysDirs)
                    if (!dirs.Contains(sys, StringComparer.OrdinalIgnoreCase)) dirs.Add(sys);
            }
        }
        return dirs;
    }

    /// <summary>
    /// AutoCAD <c>UserDataCache\Support</c> 字体目录发现：每个安装目录下
    /// <c>&lt;INSTALLDIR&gt;\UserDataCache\Support</c>；<paramref name="appDataAutodeskRoot"/>
    /// （通常 <c>%APPDATA%\Autodesk</c>）下 <c>AutoCAD &lt;ver&gt;\&lt;release&gt;\Support</c> 与
    /// <c>AutoCAD &lt;ver&gt;\&lt;release&gt;\&lt;lang&gt;\Support</c>（实测 AutoCAD 2014：R19.1\chs\Support）。
    /// 只返回**已存在**的目录，顺序确定（产品名/版本/语言均序数排序），大小写不敏感去重；
    /// 异常安静跳过——**绝不抛**。
    /// </summary>
    internal static List<string> DiscoverUserDataCacheSupportDirs(IEnumerable<string>? installDirs, string? appDataAutodeskRoot)
    {
        var dirs = new List<string>();
        void AddExisting(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try { if (!Directory.Exists(path)) return; } catch { return; }
            if (!dirs.Contains(path, StringComparer.OrdinalIgnoreCase)) dirs.Add(path);
        }

        string[] installs;
        try { installs = (installDirs ?? Array.Empty<string>()).ToArray(); } catch { installs = Array.Empty<string>(); }
        foreach (string install in installs)
        {
            if (string.IsNullOrWhiteSpace(install)) continue;
            try { AddExisting(Path.Combine(install, "UserDataCache", "Support")); } catch { /* 非法安装路径→跳过 */ }
        }

        if (string.IsNullOrWhiteSpace(appDataAutodeskRoot)) return dirs;
        string[] products;
        try { products = Directory.GetDirectories(appDataAutodeskRoot, "AutoCAD *"); } catch { return dirs; }
        Array.Sort(products, StringComparer.OrdinalIgnoreCase);
        foreach (string product in products)
        {
            string[] releases;
            try { releases = Directory.GetDirectories(product); } catch { continue; }
            Array.Sort(releases, StringComparer.OrdinalIgnoreCase);
            foreach (string release in releases)
            {
                // 兼容 <release>\Support 与 <release>\<lang>\Support 两种布局。
                try { AddExisting(Path.Combine(release, "Support")); } catch { /* 非法路径→跳过 */ }
                string[] langs;
                try { langs = Directory.GetDirectories(release); } catch { continue; }
                Array.Sort(langs, StringComparer.OrdinalIgnoreCase);
                foreach (string lang in langs)
                {
                    try { AddExisting(Path.Combine(lang, "Support")); } catch { /* 非法路径→跳过 */ }
                }
            }
        }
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

    /// <summary>
    /// 候选字体名（按序）：相对名保留原样（可带子目录）；再补纯文件名（去目录前缀）。
    /// **无扩展名的名字再补扩展名变体**（按序 <c>.shx/.SHX/.ttf</c>）：AutoCAD 存样式字体名
    /// 不带扩展名（TXT、SIMPLEX、GBENOR…），磁盘文件是 <c>TXT.shx</c> 等——只试原样必误判缺失；
    /// Windows 下 <c>File.Exists</c> 大小写不敏感，故大小写变体足够覆盖。
    /// </summary>
    private static List<string> CandidateFontNames(string name)
    {
        var names = new List<string>();
        bool rooted;
        try { rooted = Path.IsPathRooted(name); } catch { rooted = true; } // 非法→只试纯文件名
        if (!rooted) AddWithExtensionVariants(names, name);
        string leaf = "";
        try { leaf = Path.GetFileName(name); } catch { /* 非法字符→无纯文件名可用 */ }
        if (!string.IsNullOrWhiteSpace(leaf) && !names.Contains(leaf, StringComparer.OrdinalIgnoreCase))
            AddWithExtensionVariants(names, leaf);
        return names;
    }

    /// <summary>加原名；无扩展名时补 <c>.shx/.SHX/.ttf</c> 变体（已带扩展名的名字不再叠加）。</summary>
    private static void AddWithExtensionVariants(List<string> names, string baseName)
    {
        names.Add(baseName);
        bool hasExtension;
        try { hasExtension = !string.IsNullOrEmpty(Path.GetExtension(baseName)); }
        catch { hasExtension = true; } // 非法名字→只试原样（必失败即缺失）
        if (hasExtension) return;
        foreach (string ext in new[] { ".shx", ".SHX", ".ttf" })
            names.Add(baseName + ext);
    }

    private static bool FileExists(string path)
    {
        try { return File.Exists(path); } catch { return false; }
    }

    /// <summary>
    /// 默认已安装字体目录（只读注册表）：<c>Software\Autodesk\AutoCAD\R*\ACAD-*</c> 下
    /// 值 <c>INSTALLDIR</c>（实测 AutoCAD 2014/R19.1 布局：HKCU
    /// <c>…\R19.1\ACAD-D001\Install</c> 值 <c>INSTALLDIR</c>；INSTALLDIR 也可能直接挂在
    /// ACAD-* 子键上，两处都试）→ <c>&lt;INSTALLDIR&gt;\Fonts</c>——每个 R* 取第一个带
    /// INSTALLDIR 的 ACAD-* 子键。旧 <c>AcadLocation</c> 路径在实测机器上解析为空，已弃用。
    /// 每根独立 try/catch：HKLM 不可读不得连带跳过 HKCU（用户级覆盖是缺 HKLM 时的唯一来源）；
    /// **绝不抛**——字体探测是 best-effort，注册表异常只意味着「该来源缺失」。
    /// </summary>
    private static IEnumerable<string> DefaultInstalledFontDirs()
    {
        var fontDirs = new List<string>();
        foreach (string installDir in AcadInstallDirs())
        {
            try
            {
                string dir = Path.Combine(installDir, "Fonts");
                if (!fontDirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) fontDirs.Add(dir);
            }
            catch { /* 非法安装路径→跳过 */ }
        }
        return fontDirs;
    }

    /// <summary>
    /// 注册表扫描已安装 AutoCAD 的 <c>INSTALLDIR</c> 列表（每个 R* 取第一个带 INSTALLDIR 的 ACAD-*）。
    /// 每根独立 try/catch（HKLM 不可读不得连带跳过 HKCU），**绝不抛**；顺序确定（HKLM → HKCU，
    /// 注册表枚举序），大小写不敏感去重。
    /// </summary>
    private static List<string> AcadInstallDirs()
    {
        var installDirs = new List<string>();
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
                    foreach (string product in rk.GetSubKeyNames())
                    {
                        if (!product.StartsWith("ACAD-", StringComparison.OrdinalIgnoreCase)) continue;
                        using var pk = rk.OpenSubKey(product);
                        if (pk == null) continue;
                        // INSTALLDIR 可在 ACAD-* 子键本身，也可在其 Install 子键（R19.1 实测布局）。
                        string? installDir = pk.GetValue("INSTALLDIR") as string;
                        if (string.IsNullOrWhiteSpace(installDir))
                        {
                            using var install = pk.OpenSubKey("Install");
                            installDir = install?.GetValue("INSTALLDIR") as string;
                        }
                        if (string.IsNullOrWhiteSpace(installDir)) continue; // 该产品无安装信息→看下一个
                        if (!installDirs.Contains(installDir, StringComparer.OrdinalIgnoreCase)) installDirs.Add(installDir);
                        break; // 每个 R* 取第一个带 INSTALLDIR 的 ACAD-*
                    }
                }
            }
            catch
            {
                // 该根/该键不可读（权限/布局差异）→ 继续下一根；不得静默当「无安装」。
            }
        }
        return installDirs;
    }

    /// <summary>
    /// 默认 AutoCAD UserDataCache/漫游 Support 字体目录：<see cref="AcadInstallDirs"/> 的
    /// <c>&lt;INSTALLDIR&gt;\UserDataCache\Support</c> + <c>%APPDATA%\Autodesk</c> 下的漫游 Support。
    /// 只返回已存在目录（见 <see cref="DiscoverUserDataCacheSupportDirs"/>），**绝不抛**。
    /// </summary>
    private static IEnumerable<string> DefaultUserDataCacheFontDirs()
    {
        string? appDataAutodesk = null;
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData)) appDataAutodesk = Path.Combine(appData, "Autodesk");
        }
        catch { /* 取不到漫游根→只保留安装目录来源 */ }
        return DiscoverUserDataCacheSupportDirs(AcadInstallDirs(), appDataAutodesk);
    }

    /// <summary>
    /// 默认天正安装根：<c>C:\Tangent</c> + <see cref="TangentRootsVariable"/>（分号分隔）追加根，
    /// 大小写不敏感去重。**绝不抛**（环境变量不可读→只剩默认根）。
    /// </summary>
    internal static IEnumerable<string> DefaultTangentFontRoots()
    {
        var roots = new List<string> { @"C:\Tangent" };
        try
        {
            string? extra = Environment.GetEnvironmentVariable(TangentRootsVariable);
            if (!string.IsNullOrWhiteSpace(extra))
                foreach (string part in extra.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (!roots.Contains(part, StringComparer.OrdinalIgnoreCase)) roots.Add(part);
        }
        catch { /* 环境不可读→只剩默认根 */ }
        return roots;
    }
}
