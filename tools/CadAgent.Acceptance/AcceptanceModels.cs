namespace CadAgent.Acceptance;

public enum AcceptanceStatus
{
    Pass,
    Fail,
    NotRun,
    Partial
}

public enum CaseStatus
{
    Passed,
    Failed,
    Skipped,
    MissingPrerequisite
}

public sealed record AcceptanceCase(
    string Id,
    string Profile,
    CaseStatus Status,
    string Reason,
    long DurationMs,
    string? InputSha256,
    string? StdoutRef,
    string? StderrRef,
    IReadOnlyDictionary<string, string> Evidence);

public sealed record AcceptanceReport(
    string SchemaVersion,
    string RunId,
    string Profile,
    AcceptanceStatus OverallStatus,
    int ExitCode,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    long DurationMs,
    string GitCommit,
    bool DirtyTree,
    string Os,
    string Architecture,
    string DotnetRuntime,
    string DotnetSdk,
    string? ManifestSha256,
    string? ScenarioSha256,
    IReadOnlyDictionary<string, string> SkillPackageHashes,
    string? TestCommand,
    string? TrxSha256,
    bool RealCorpusExecuted,
    bool LiveGreenExecuted,
    IReadOnlyList<AcceptanceCase> Cases);

public static class AcceptanceExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int NotRun = 2;
    public const int Invalid = 3;

    public static int For(AcceptanceStatus status) => status switch
    {
        AcceptanceStatus.Pass => Success,
        AcceptanceStatus.Fail => Failure,
        AcceptanceStatus.NotRun or AcceptanceStatus.Partial => NotRun,
        _ => Invalid,
    };
}
