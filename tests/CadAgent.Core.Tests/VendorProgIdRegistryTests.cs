using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9：ProgID → CLSID → LocalServer32 的**只读**校验测试。
/// 注册表读取缝全部注入，**不读本机注册表、不激活任何 COM**。
/// 覆盖：校验通过 / 未注册 / 孤儿注册（无 LocalServer32）/ 版本标记不符 / 读取异常。
/// </summary>
public class VendorProgIdRegistryTests : IDisposable
{
    private readonly Func<string, ProgIdRegistration> _origReader = VendorProgIdRegistry.RegistrationReader;

    public void Dispose() => VendorProgIdRegistry.RegistrationReader = _origReader;

    private const string Acad2017 = @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation";
    private const string Acad2014 = @"C:\Program Files\Autodesk\AutoCAD 2014\acad.exe /Automation";

    [Fact]
    public void Validate_PinnedProgIdPointsAtExpectedVersion_Ok()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}", Acad2017, null);

        ProgIdValidation v = VendorProgIdRegistry.Validate("AutoCAD.Application.21", "AutoCAD 2017");

        Assert.True(v.Ok);
        Assert.Equal("ok", v.Problem);
        Assert.Equal(Acad2017, v.LocalServer32);
    }

    [Fact]
    public void Validate_ProgIdNotRegistered_ReportsNotRegistered()
    {
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(progId, false, null, null, null);

        ProgIdValidation v = VendorProgIdRegistry.Validate("AutoCAD.Application.21", "AutoCAD 2017");

        Assert.False(v.Ok);
        Assert.Equal("not-registered", v.Problem);
        Assert.Contains("未在本机注册", v.Message);
        Assert.Contains("AutoCAD.Application.21", v.Message);
    }

    [Fact]
    public void Validate_ClsidWithoutLocalServer32_ReportsOrphanRegistration()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{363E5B47-885D-44C3-89EB-A2AB2129B57E}", null, null);

        ProgIdValidation v = VendorProgIdRegistry.Validate("AutoCAD.Application.25", "AutoCAD 2017");

        Assert.False(v.Ok);
        Assert.Equal("orphan-registration", v.Problem);
        Assert.Contains("孤儿注册", v.Message);
        Assert.Contains("{363E5B47-885D-44C3-89EB-A2AB2129B57E}", v.Message);
        Assert.Contains("LocalServer32", v.Message);
    }

    [Fact]
    public void Validate_LocalServer32PointsAtOtherVersion_ReportsVersionMismatch()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{BD0DEB94-63DB-4392-9420-6EEE05094B1F}", Acad2014, null);

        ProgIdValidation v = VendorProgIdRegistry.Validate("AutoCAD.Application.19", "AutoCAD 2017");

        Assert.False(v.Ok);
        Assert.Equal("version-mismatch", v.Problem);
        Assert.Contains("AutoCAD 2014", v.Message);
        Assert.Contains("AutoCAD 2017", v.Message);
    }

    [Fact]
    public void Validate_RegistryReadThrows_ReportsUnreadableNotOrphan()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, false, null, null, "SecurityException: 拒绝访问");

        ProgIdValidation v = VendorProgIdRegistry.Validate("AutoCAD.Application.21", "AutoCAD 2017");

        Assert.False(v.Ok);
        Assert.Equal("unreadable", v.Problem);
        Assert.Contains("拒绝访问", v.Message);
        Assert.DoesNotContain("孤儿注册", v.Message);
    }

    [Fact]
    public void Validate_NoExpectedMarker_SkipsVersionCheck()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{X}", Acad2014, null);

        ProgIdValidation v = VendorProgIdRegistry.Validate("ZWCAD.Application", null);

        Assert.True(v.Ok);
        Assert.Equal("ok", v.Problem);
    }

    // ---- 钉版本事实（产品数据，必须钉住） ----

    [Fact]
    public void AcadProfile_PinsVersionedProgIdWithUnversionedFallback()
    {
        Assert.Equal("AutoCAD.Application.21", VendorProfiles.Acad.ProgId);
        Assert.Equal("AutoCAD.Application", VendorProfiles.Acad.FallbackProgId);
        Assert.Equal("AutoCAD 2017", VendorProfiles.Acad.ExpectedLocalServerMarker);
    }

    [Fact]
    public void ZwcadProfile_HasNoPinnedMarker()
    {
        Assert.Null(VendorProfiles.Zwcad.ExpectedLocalServerMarker);
        Assert.Null(VendorProfiles.Zwcad.FallbackProgId);
    }
}
