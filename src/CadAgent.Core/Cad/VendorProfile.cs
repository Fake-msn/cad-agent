namespace CadAgent.Core.Cad;

/// <summary>
/// 厂商运行时差异数据（spec §3/§11）：守卫进程名/ProgID/COM 签名序参数化。
/// Core 厂商无关——本记录仅数据，不含厂商逻辑。
/// </summary>
/// <param name="Vendor">厂商显示名（报错文案用）。</param>
/// <param name="ProgId">**钉版本** ProgID（T9 R20）：本机同时注册多个 AutoCAD 版本时，
/// 无版本 ProgID 会随注册顺序漂移，必须钉死。</param>
/// <param name="ProcessName">守卫进程名（不含扩展名）。</param>
/// <param name="BlocksAddNameFirst">Blocks.Add 实测签名序。</param>
public sealed record VendorProfile(string Vendor, string ProgId, string ProcessName, bool BlocksAddNameFirst)
{
    /// <summary>
    /// 无版本兜底 ProgID（仅当钉版本 ProgID 未注册时使用；使用前同样过钉版本校验）。
    /// null＝不兜底。
    /// </summary>
    public string? FallbackProgId { get; init; }

    /// <summary>
    /// 钉版本校验期望 <c>LocalServer32</c> 必须包含的标记（大小写不敏感子串）。
    /// null＝只校验「有 CLSID 且有 LocalServer32」，不校验版本。
    /// </summary>
    public string? ExpectedLocalServerMarker { get; init; }
}

public static class VendorProfiles
{
    // ZWCAD Blocks.Add 实测签名序=(origin, Name)（2026-11-20 真机探针核定，与 AutoCAD 文档序相反）
    public static readonly VendorProfile Zwcad = new("ZWCAD", "ZWCAD.Application", "ZWCAD", BlocksAddNameFirst: false);

    // AutoCAD Blocks.Add 实测签名序=(origin, Name)（2026-11-24 真机探针核定，AutoCAD 2014 R19.1）：
    // 文档序 (Name, origin) 调用抛「Could not convert argument 0 for call to Add」
    // （g3 证据：CallSite ComObject,String,Double[] 参数 0 转换失败）——与 ZWCAD 实测一致，
    // 与 Autodesk 文档相反。不赌文档，两厂商均真机核定（docs/verification/autocad-adapter-protocol.md 步骤 4）。
    //
    // T9（2027-01-01）钉版本：本机同时注册 AutoCAD 2014（.19/.19.1）与 2017（.21），
    // 另有 .25 为孤儿注册（CLSID 无 LocalServer32）；无版本 AutoCAD.Application 解析到哪个版本
    // 取决于注册表状态（最后注册者胜），未钉死。故 ProgID 钉到 AutoCAD.Application.21，
    // 并在启动前只读校验 CLSID→LocalServer32 指向 AutoCAD 2017。
    // 只读注册表核对（2027-01-01）：无版本 AutoCAD.Application（HKCU）→ CLSID
    // {0D327DA6-B4DF-4842-B833-2CFF84F0948F}；AutoCAD.Application.21（HKLM+HKCU）→ **同一 CLSID**，
    // LocalServer32 = C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation
    // → 钉版本**不改变当前实际驱动的 AutoCAD 版本**（仍是 2017）。
    public static readonly VendorProfile Acad = new("AutoCAD", "AutoCAD.Application.21", "acad", BlocksAddNameFirst: false)
    {
        FallbackProgId = "AutoCAD.Application",
        ExpectedLocalServerMarker = "AutoCAD 2017",
    };
}
