using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>B（2027-01-02）</b>：天正「版本 × 专业」→ /p profile 名 + AutoCAD 产品版本根。
/// <para>全程纯函数/env 注入（零 COM、零进程、零注册表写）。</para>
/// </summary>
public class TarchProfileSelectionTests : IDisposable
{
    private readonly string? _origVersion = Environment.GetEnvironmentVariable(AcadRuntime.TArchVersionVariable);
    private readonly string? _origDiscipline = Environment.GetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable);

    public TarchProfileSelectionTests()
    {
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, null);
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, null);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, _origVersion);
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, _origDiscipline);
    }

    [Fact]
    public void Default_EnvUnset_IsLegacyV5Elec()
    {
        AcadRuntime.TArchLaunchTarget t = AcadRuntime.ResolveTArchLaunchTarget();

        Assert.Equal("V5", t.Version);
        Assert.Equal("elec", t.Discipline);
        Assert.Equal("TElec20V5", t.ProfileName);
        Assert.Equal(@"Software\Autodesk\AutoCAD\R19.1", t.RegistryProductRoot);
        // 默认组合必须与历史硬编码常量逐字一致（兼容性钉住）。
        Assert.Equal(AcadRuntime.TArchProfileName, t.ProfileName);
        Assert.Equal(AcadRuntime.RegistryProductRoot, t.RegistryProductRoot);
        Assert.Equal("TElec20V5", AcadRuntime.CurrentTArchProfileName());
    }

    [Theory]
    [InlineData("V10", "elec", "TElec20V10", @"Software\Autodesk\AutoCAD\R21.0")]
    [InlineData("V10", "arch", "TArch20V10", @"Software\Autodesk\AutoCAD\R21.0")]
    [InlineData("V5", "arch", "TArch20V5", @"Software\Autodesk\AutoCAD\R19.1")]
    [InlineData("v10", "ARCH", "TArch20V10", @"Software\Autodesk\AutoCAD\R21.0")]
    public void Env_SelectsProfileAndProductRoot(string version, string discipline, string expectedProfile, string expectedRoot)
    {
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, version);
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, discipline);

        AcadRuntime.TArchLaunchTarget t = AcadRuntime.ResolveTArchLaunchTarget();

        Assert.Equal(expectedProfile, t.ProfileName);
        Assert.Equal(expectedRoot, t.RegistryProductRoot);
        Assert.Equal(expectedProfile, AcadRuntime.CurrentTArchProfileName());
    }

    [Fact]
    public void OverrideArgs_TakePrecedenceOverEnv()
    {
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, "V5");
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, "elec");

        AcadRuntime.TArchLaunchTarget t = AcadRuntime.ResolveTArchLaunchTarget(versionOverride: "V10", disciplineOverride: "arch");

        Assert.Equal("TArch20V10", t.ProfileName);
        Assert.Equal(@"Software\Autodesk\AutoCAD\R21.0", t.RegistryProductRoot);
    }

    [Theory]
    [InlineData("V7")]
    [InlineData("2017")]
    public void UnsupportedVersion_FailsLoud(string version)
    {
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, version);

        var ex = Assert.Throws<CadRuntimeException>(() => AcadRuntime.ResolveTArchLaunchTarget());

        Assert.Contains(AcadRuntime.TArchVersionVariable, ex.Message);
        Assert.Contains(version, ex.Message);
        Assert.Contains("V5", ex.Message);
        Assert.Contains("V10", ex.Message);
    }

    [Fact]
    public void UnsupportedDiscipline_FailsLoud()
    {
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, "water");

        var ex = Assert.Throws<CadRuntimeException>(() => AcadRuntime.ResolveTArchLaunchTarget());

        Assert.Contains(AcadRuntime.TArchDisciplineVariable, ex.Message);
        Assert.Contains("water", ex.Message);
        Assert.Contains("elec", ex.Message);
        Assert.Contains("arch", ex.Message);
    }

    [Theory]
    [InlineData("TElec20V5", @"Software\Autodesk\AutoCAD\R19.1")]
    [InlineData("TElec20V10", @"Software\Autodesk\AutoCAD\R21.0")]
    [InlineData("TArch20V10", @"Software\Autodesk\AutoCAD\R21.0")]
    [InlineData("TArch20V5", @"Software\Autodesk\AutoCAD\R19.1")]
    [InlineData("tel20v5", @"Software\Autodesk\AutoCAD\R19.1")]
    public void RegistryProductRootForProfile_DerivesBySuffix(string profile, string expectedRoot)
    {
        Assert.Equal(expectedRoot, AcadRuntime.RegistryProductRootForProfile(profile));
    }

    [Fact]
    public void Env_WhitespaceAroundValues_IsTrimmed()
    {
        // 复审 M5：env 带首尾空白按 trim 后解析（不因 '\u00A0' 类空白静默走默认）。
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, " V10 ");
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, " Arch ");

        AcadRuntime.TArchLaunchTarget t = AcadRuntime.ResolveTArchLaunchTarget();

        Assert.Equal("V10", t.Version);
        Assert.Equal("arch", t.Discipline);
        Assert.Equal("TArch20V10", t.ProfileName);
        Assert.Equal(@"Software\Autodesk\AutoCAD\R21.0", t.RegistryProductRoot);
    }

    [Theory]
    [InlineData("TElec9")]
    [InlineData("CustomProfile")]
    [InlineData("")]
    public void RegistryProductRootForProfile_Unrecognized_ReturnsNull(string profile)
    {
        Assert.Null(AcadRuntime.RegistryProductRootForProfile(profile));
    }

    [Fact]
    public void RegistryProductRootForProfile_NullOrWhitespace_ReturnsNull()
    {
        // 复审 M-3：null / 空白边界（既有 Theory 只覆盖 ""）。
        Assert.Null(AcadRuntime.RegistryProductRootForProfile(null!));
        Assert.Null(AcadRuntime.RegistryProductRootForProfile("   "));
    }

    [Fact]
    public void Env_WhitespaceOnly_UsesDefaults()
    {
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, "   ");
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, "   ");

        AcadRuntime.TArchLaunchTarget t = AcadRuntime.ResolveTArchLaunchTarget();

        Assert.Equal("TElec20V5", t.ProfileName);
        Assert.Equal(@"Software\Autodesk\AutoCAD\R19.1", t.RegistryProductRoot);
    }

    [Fact]
    public void SingleOverride_MixesWithEnvForOtherAxis()
    {
        // 复审 M-3：只覆写 discipline 时 version 取 env（反之亦然）。
        Environment.SetEnvironmentVariable(AcadRuntime.TArchVersionVariable, "V10");
        Environment.SetEnvironmentVariable(AcadRuntime.TArchDisciplineVariable, "elec");

        AcadRuntime.TArchLaunchTarget t = AcadRuntime.ResolveTArchLaunchTarget(disciplineOverride: "arch");

        Assert.Equal("V10", t.Version);
        Assert.Equal("TArch20V10", t.ProfileName);
    }
}
