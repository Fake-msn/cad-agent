using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class SupportMatrixNotesTests
{
    [Fact]
    public void Build_EmptyCensus_ReturnsNoNotes()
    {
        Assert.Empty(SupportMatrixNotes.Build(UnparsedCensus.Empty, TchSupportMatrix.Instance));
    }

    [Fact]
    public void Build_AllClassesSupported_OnlySupportedNoteWithoutUnparsedLine()
    {
        var census = new UnparsedCensus(new[]
        {
            new UnparsedClassBrief("TCH_WALL", 40),
            new UnparsedClassBrief("TCH_DIMENSION2", 6),
        });

        IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, TchSupportMatrix.Instance);

        Assert.Equal("另 46 个已支持天正对象已解析显示（1 点锚点类仅渲染定位标记（×，非真实符号几何）；TCH_WALL 40、TCH_DIMENSION2 6）", Assert.Single(notes));
    }

    [Fact]
    public void Build_MixedCensus_TwoNotesInOrder()
    {
        var census = new UnparsedCensus(new[]
        {
            new UnparsedClassBrief("TCH_WALL", 40),
            new UnparsedClassBrief("TCH_RECTCORNERSTAIR", 20),
        });

        IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, TchSupportMatrix.Instance);

        Assert.Equal(new[]
        {
            "含 20 个未解析天正几何对象，显示不完整（只读审查）",
            "另 40 个已支持天正对象已解析显示（1 点锚点类仅渲染定位标记（×，非真实符号几何）；TCH_WALL 40）",
        }, notes);
    }

    [Fact]
    public void Build_MultiLeaderUnlitSessionMatrix_OnlyAnnotationWarning()
    {
        var census = new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_MULTILEADER", 5) });

        IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, TchSessionSupportMatrix.Empty);

        Assert.Equal(new[] { "含 5 个未解析天正标注对象（仅警示，不阻断修改）" }, notes);
    }

    [Fact]
    public void Build_NoSupportedClasses_OnlyUnparsedLine()
    {
        var census = new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_OPACITY_TEST", 3) });

        IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, TchSupportMatrix.Instance);

        Assert.Equal(new[] { "含 3 个未解析天正几何对象，显示不完整（只读审查）" }, notes);
    }

    private sealed class OnlyWallSupportMatrix : ISupportMatrix
    {
        public bool IsSupported(string cppClassName) =>
            string.Equals(cppClassName, "TCH_WALL", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_AnnotationOnlyUnsupported_OnlyAnnotationWarning()
    {
        var census = new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_ERRORMSG", 5) });

        IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, new EmptySupportMatrix());

        Assert.Equal(new[] { "含 5 个未解析天正标注对象（仅警示，不阻断修改）" }, notes);
    }

    [Fact]
    public void Build_GeometryAndAnnotationUnsupported_ThreeNotesInOrder()
    {
        var census = new UnparsedCensus(new[]
        {
            new UnparsedClassBrief("TCH_OPENING", 20),
            new UnparsedClassBrief("TCH_ERRORMSG", 5),
            new UnparsedClassBrief("TCH_WALL", 40),
        });

        IReadOnlyList<string> notes = SupportMatrixNotes.Build(census, new OnlyWallSupportMatrix());

        Assert.Equal(new[]
        {
            "含 20 个未解析天正几何对象，显示不完整（只读审查）",
            "含 5 个未解析天正标注对象（仅警示，不阻断修改）",
            "另 40 个已支持天正对象已解析显示（1 点锚点类仅渲染定位标记（×，非真实符号几何）；TCH_WALL 40）",
        }, notes);
    }
}
