using Microsoft.Win32;

namespace CadAgent.Core.Cad;

/// <summary>
/// ProgID 注册事实（**只读**）：<c>HKCR\&lt;ProgID&gt;\CLSID</c> → <c>HKCR\CLSID\{clsid}\LocalServer32</c>。
/// <see cref="ReadError"/> 非 null 表示注册表读取本身失败（不可判定），与「未注册」严格区分。
/// </summary>
public sealed record ProgIdRegistration(
    string ProgId,
    bool Registered,
    string? Clsid,
    string? LocalServer32,
    string? ReadError);

/// <summary>
/// 钉版本校验结论。<see cref="Problem"/> ∈
/// <c>ok</c> | <c>not-registered</c> | <c>orphan-registration</c> | <c>version-mismatch</c> | <c>unreadable</c>。
/// 三类失败各有独立文案，**不得互相顶替**（尤其不得把「已有实例拒绝呼叫」猜成「孤儿注册」）。
/// </summary>
public sealed record ProgIdValidation(
    bool Ok,
    string ProgId,
    string? Clsid,
    string? LocalServer32,
    string Problem,
    string Message);

/// <summary>
/// ProgID → CLSID → LocalServer32 的只读校验（T9 R20：ProgID 必须钉版本）。
/// <para>
/// 读 <see cref="Microsoft.Win32.Registry.ClassesRoot"/>（即 HKCR 合并视图：HKCU 覆盖 HKLM，
/// 与 <c>Type.GetTypeFromProgID</c> 的解析口径一致——本机无版本 <c>AutoCAD.Application</c>
/// **只在 HKCU** 注册，只读 HKLM 会误判为「未注册」）。
/// 全程只读：<c>OpenSubKey</c> 不带写权限，**不激活任何 COM、不启动任何进程**。
/// </para>
/// </summary>
public static class VendorProgIdRegistry
{
    /// <summary>注册事实读取缝（测试注入，单元测试不读本机注册表）。</summary>
    internal static Func<string, ProgIdRegistration> RegistrationReader = DefaultRead;

    /// <summary>读注册事实（绝不抛：读取异常归入 <see cref="ProgIdRegistration.ReadError"/>）。</summary>
    public static ProgIdRegistration Read(string progId)
    {
        try { return RegistrationReader(progId); }
        catch (Exception ex)
        {
            return new ProgIdRegistration(progId, false, null, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 钉版本校验：ProgID 必须已注册、CLSID 必须有 LocalServer32（否则＝孤儿注册），
    /// 且 LocalServer32 必须含 <paramref name="expectedLocalServerMarker"/>（null=不校验版本标记）。
    /// </summary>
    public static ProgIdValidation Validate(string progId, string? expectedLocalServerMarker)
    {
        ProgIdRegistration reg = Read(progId);

        if (reg.ReadError != null)
            return new ProgIdValidation(false, progId, reg.Clsid, reg.LocalServer32, "unreadable",
                $"ProgID {progId} 注册表读取失败（{reg.ReadError}）：无法完成钉版本校验，拒绝启动。");

        if (!reg.Registered || string.IsNullOrWhiteSpace(reg.Clsid))
            return new ProgIdValidation(false, progId, reg.Clsid, reg.LocalServer32, "not-registered",
                $"ProgID {progId} 未在本机注册（HKCR\\{progId}\\CLSID 不存在）：无法激活。");

        if (string.IsNullOrWhiteSpace(reg.LocalServer32))
            return new ProgIdValidation(false, progId, reg.Clsid, reg.LocalServer32, "orphan-registration",
                $"ProgID {progId} 为孤儿注册：CLSID {reg.Clsid} 存在但无 LocalServer32（COM 服务器路径缺失），激活必然失败。");

        if (expectedLocalServerMarker != null &&
            !reg.LocalServer32!.Contains(expectedLocalServerMarker, StringComparison.OrdinalIgnoreCase))
            return new ProgIdValidation(false, progId, reg.Clsid, reg.LocalServer32, "version-mismatch",
                $"ProgID {progId} 的 LocalServer32 指向「{reg.LocalServer32}」，不含期望版本标记「{expectedLocalServerMarker}」：" +
                "钉版本校验不过，拒绝启动（避免拿错版本的接口去驱动本机 AutoCAD）。");

        return new ProgIdValidation(true, progId, reg.Clsid, reg.LocalServer32, "ok",
            $"ProgID {progId} 校验通过：CLSID {reg.Clsid} → LocalServer32「{reg.LocalServer32}」。");
    }

    private static ProgIdRegistration DefaultRead(string progId)
    {
        try
        {
            using RegistryKey? progIdKey = Registry.ClassesRoot.OpenSubKey(progId + @"\CLSID");
            if (progIdKey == null)
                return new ProgIdRegistration(progId, false, null, null, null);

            string? clsid = progIdKey.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(clsid))
                return new ProgIdRegistration(progId, false, null, null, "CLSID 值为空");

            using RegistryKey? serverKey = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}\LocalServer32");
            string? server = serverKey?.GetValue(null) as string;
            return new ProgIdRegistration(progId, true, clsid, server, null);
        }
        catch (Exception ex)
        {
            return new ProgIdRegistration(progId, false, null, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
