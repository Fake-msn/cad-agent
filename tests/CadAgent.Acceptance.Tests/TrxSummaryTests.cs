using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

public sealed class TrxSummaryTests
{
    [Fact]
    public void Read_ParsesPassedFailedAndNotExecuted()
    {
        string trx = NewTrxPath();
        try
        {
            File.WriteAllText(trx, """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testName="passed" outcome="Passed" duration="00:00:00.1" />
                    <UnitTestResult testName="failed" outcome="Failed" duration="00:00:00.2"><Output><ErrorInfo><Message>boom</Message></ErrorInfo></Output></UnitTestResult>
                    <UnitTestResult testName="skipped" outcome="NotExecuted" duration="00:00:00" />
                  </Results>
                </TestRun>
                """);

            TrxSummary summary = TrxSummaryReader.Read(trx);

            Assert.Equal(3, summary.Total);
            Assert.Equal(1, summary.Passed);
            Assert.Equal(1, summary.Failed);
            Assert.Equal(1, summary.NotExecuted);
            Assert.Equal(100, summary.Cases[0].DurationMs);
            Assert.Equal(200, summary.Cases[1].DurationMs);
            Assert.Equal("boom", summary.Cases[1].Message);
            Assert.Equal(Path.GetFileName(trx), summary.Cases[0].Source);
        }
        finally
        {
            File.Delete(trx);
        }
    }

    [Fact]
    public void Read_IgnoresXmlNamespacePrefixes()
    {
        string trx = NewTrxPath();
        try
        {
            File.WriteAllText(trx, """
                <t:TestRun xmlns:t="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <t:Results>
                    <t:UnitTestResult testName="prefixed" outcome="Passed" duration="00:00:01.234" />
                  </t:Results>
                </t:TestRun>
                """);

            TrxSummary summary = TrxSummaryReader.Read(trx);

            TrxCase test = Assert.Single(summary.Cases);
            Assert.Equal("prefixed", test.Name);
            Assert.Equal(1234, test.DurationMs);
            Assert.Equal(Path.GetFileName(trx), test.Source);
        }
        finally
        {
            File.Delete(trx);
        }
    }

    [Fact]
    public void Read_UsesAssemblyNameFromTestDefinitionsAndFallsBackToFileName()
    {
        string trx = NewTrxPath();
        try
        {
            File.WriteAllText(trx, """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <TestDefinitions>
                    <UnitTest name="Data.Tests" id="u1">
                      <TestMethod codeBase="C:\build\bin\CadAgent.Data.Tests.dll" />
                    </UnitTest>
                  </TestDefinitions>
                  <Results>
                    <UnitTestResult testName="data.one" testId="u1" outcome="Passed" duration="00:00:00.1" />
                    <UnitTestResult testName="unknown.one" outcome="Passed" duration="00:00:00.1" />
                  </Results>
                </TestRun>
                """);

            TrxSummary summary = TrxSummaryReader.Read(trx);

            Assert.Equal("CadAgent.Data.Tests.dll", summary.Cases[0].Source);
            Assert.Equal(Path.GetFileName(trx), summary.Cases[1].Source);
        }
        finally
        {
            File.Delete(trx);
        }
    }

    [Fact]
    public void Read_UnknownOutcome_ThrowsInvalidDataException()
    {
        string trx = NewTrxPath();
        try
        {
            File.WriteAllText(trx, """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testName="unknown" outcome="Timeout" duration="00:00:00" />
                  </Results>
                </TestRun>
                """);

            Assert.Throws<InvalidDataException>(() => TrxSummaryReader.Read(trx));
        }
        finally
        {
            File.Delete(trx);
        }
    }

    [Fact]
    public void Read_NoResults_ReturnsZeroSummary()
    {
        string trx = NewTrxPath();
        try
        {
            File.WriteAllText(trx, """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results />
                </TestRun>
                """);

            TrxSummary summary = TrxSummaryReader.Read(trx);

            Assert.Equal(0, summary.Total);
            Assert.Equal(0, summary.Passed);
            Assert.Equal(0, summary.Failed);
            Assert.Equal(0, summary.NotExecuted);
            Assert.Empty(summary.Cases);
        }
        finally
        {
            File.Delete(trx);
        }
    }

    [Fact]
    public void Read_UsesErrorInfoMessageRatherThanOtherOutput()
    {
        string trx = NewTrxPath();
        try
        {
            File.WriteAllText(trx, """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testName="failed" outcome="Failed" duration="00:00:00.1">
                      <Output>
                        <StdOut><Message>stdout text</Message></StdOut>
                        <ErrorInfo><Message>boom</Message></ErrorInfo>
                      </Output>
                    </UnitTestResult>
                  </Results>
                </TestRun>
                """);

            TrxSummary summary = TrxSummaryReader.Read(trx);

            Assert.Equal("boom", Assert.Single(summary.Cases).Message);
        }
        finally
        {
            File.Delete(trx);
        }
    }

    [Fact]
    public void Read_NegativeDuration_ThrowsInvalidDataException()
    {
        string trx = NewTrxPath();
        try
        {
            File.WriteAllText(trx, """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testName="negative" outcome="Passed" duration="-00:00:00.1" />
                  </Results>
                </TestRun>
                """);

            Assert.Throws<InvalidDataException>(() => TrxSummaryReader.Read(trx));
        }
        finally
        {
            File.Delete(trx);
        }
    }

    private static string NewTrxPath()
        => Path.Combine(Path.GetTempPath(), "acceptance-trx-" + Guid.NewGuid().ToString("N") + ".trx");
}
