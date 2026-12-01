using System.Diagnostics;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using Microsoft.Data.Sqlite;

namespace CadAgent.Acceptance;

/// <summary>
/// Green 全链 runner（spec §8.3/§8.4）：只读源标本 → 隔离副本上跑真实 CLI
/// intake → 直接扫描 → 自动裁定（AcceptanceAdjudicator）→ 重扫断言 → add-text 事务
/// （真实 CLI run）→ 审计链校验 → rollback，并断言源标本与副本字节不变。
/// 每个环节一个独立 <see cref="AcceptanceCase"/>；任何失败即 Fail/1 并写明 case 与原因。
/// liveGreenExecuted 仅在整体 Pass 时为 true；报告 evidence 经路径/用户名/计算机名脱敏。
/// </summary>
public static partial class GreenRunner
{
    private const string Profile = "green";
    private const string SchemaVersion = "1";
    private const string AgentDirName = ".cadagent";
    private const string OverlayFileName = "semantic.json";
    private const string SourceName = "acceptance";
    private const string ScanAuditKind = "acceptance-scan";
    private const string RescanAuditKind = "acceptance-rescan";
    private const string WorkDirPrefix = "acceptance-green-";

    public static AcceptanceReport Run(string scenarioPath, string specimenRoot, string workRoot,
        string outputDir, bool allowDirty, string? specimenOverride = null)
        => Run(scenarioPath, specimenRoot, workRoot, outputDir, allowDirty, specimenOverride,
            workingDirectory: null, gitProbe: null);

    /// <summary>
    /// 可测试重载（公共签名不变）：<paramref name="workingDirectory"/> 指定 git 闸探测目录
    /// （默认从当前目录向上找仓库根，与 corpus 同口径），<paramref name="gitProbe"/> 注入状态探测
    /// （默认执行真实 <c>git rev-parse/status --porcelain</c>），便于在临时仓库上钉住脏树闸。
    /// </summary>
    internal static AcceptanceReport Run(string scenarioPath, string specimenRoot, string workRoot,
        string outputDir, bool allowDirty, string? specimenOverride, string? workingDirectory,
        GitProbe? gitProbe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);

        string fullOutputDir = Path.GetFullPath(outputDir);
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        long startedTimestamp = Stopwatch.GetTimestamp();
        string runId = Guid.NewGuid().ToString("N");
        EnvironmentInfo environment = CaptureEnvironment(workingDirectory, gitProbe);
        var cases = new List<AcceptanceCase>();
        var state = new GreenState { RunId = runId };
        state.SanitizePaths.Add(fullOutputDir);
        state.SanitizePaths.Add(Path.GetTempPath());
        foreach (string? candidate in new[] { scenarioPath, specimenRoot, workRoot, specimenOverride })
        {
            AddSanitizePath(state.SanitizePaths, candidate);
        }

        if (!IsOutputDirectoryAvailable(fullOutputDir, out string? outputError))
        {
            cases.Add(new AcceptanceCase(
                "output-directory", Profile, CaseStatus.Failed,
                outputError ?? "输出目录不可用。", 0, null, null, null,
                new Dictionary<string, string>()));
            return Finish(environment, cases, runId, startedAt, startedTimestamp, null, state) with
            {
                ExitCode = AcceptanceExitCodes.Invalid
            };
        }

        string? cleanupError = null;
        long cleanupDurationMs = 0;
        try
        {
            // git 闸（fix round 1，仿 CorpusRunner）：green 仍在隔离副本上执行，
            // 但"工作树是否干净"必须可审计——脏树默认拒绝，显式 --allow-dirty 才继续。
            // 闸闭合于 scenario 读取/标本复制/任何 CLI 调用之前。
            RunCase(cases, "green-git-worktree", null, state, () =>
            {
                if (!allowDirty && environment.DirtyTree)
                {
                    throw new GreenStepException(
                        "git 工作树不干净；如需继续请显式允许脏树（--allow-dirty）。");
                }

                return Evidence(
                    ("dirtyTree", environment.DirtyTree ? "true" : "false"),
                    ("allowDirty", allowDirty ? "true" : "false"));
            });

            if (LastPassed(cases))
            {
                RunCase(cases, "green-scenario", null, state, () =>
                {
                    GreenScenario scenario = GreenScenarioService.Load(scenarioPath);
                    state.Scenario = scenario;
                    state.ScenarioSha256 = Sha256File(Path.GetFullPath(scenarioPath));
                    return Evidence(
                        ("gate", scenario.Specimen.ExpectedGate),
                        ("expectedCensusTotal", Number(scenario.Specimen.ExpectedCensusTotal)),
                        ("layerRules", Number(scenario.LayerRules.Count)),
                        ("skillDirs", Number(scenario.SkillDirs.Count)));
                });
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-specimen-sha", null, state, () =>
                {
                    state.SpecimenPath = ResolveSpecimen(specimenRoot, state.Scenario!, specimenOverride);
                    state.SourceSha256 = Sha256File(state.SpecimenPath);
                    if (!string.Equals(state.SourceSha256, state.Scenario!.Specimen.Sha256,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new GreenStepException(
                            $"标本 SHA256 不符（期望 {state.Scenario.Specimen.Sha256}，实际 {state.SourceSha256}）。");
                    }

                    return Evidence(
                        ("expected", state.Scenario.Specimen.Sha256),
                        ("actual", state.SourceSha256));
                });
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-isolation", state.SourceSha256, state, () =>
                {
                    string fullWorkRoot = Path.GetFullPath(workRoot);
                    Directory.CreateDirectory(fullWorkRoot);
                    state.IsolationRoot = Path.Combine(
                        fullWorkRoot, WorkDirPrefix + Guid.NewGuid().ToString("N"));
                    AddSanitizePath(state.SanitizePaths, state.IsolationRoot);
                    state.ProjectDir = Path.Combine(state.IsolationRoot, "project");
                    Directory.CreateDirectory(state.ProjectDir);
                    AddSanitizePath(state.SanitizePaths, state.ProjectDir);
                    state.CopyPath = Path.Combine(
                        state.ProjectDir, Path.GetFileName(state.SpecimenPath!));
                    File.Copy(state.SpecimenPath!, state.CopyPath, overwrite: false);
                    state.CopyShaBeforeTx = Sha256File(state.CopyPath);
                    return Evidence(
                        ("directory", Path.GetFileName(state.IsolationRoot)),
                        ("copySha256", state.CopyShaBeforeTx));
                });
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-intake", state.SourceSha256, state, () => RunIntake(state));
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-skill", state.SourceSha256, state, () => RunSkillLoad(state));
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-scan", state.SourceSha256, state, () => RunScan(state));
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-adjudication", state.SourceSha256, state, () => RunAdjudication(state));
            }

            // 裁定决定入报告（spec §8.3.4 第 4 步）：每条决定一个 Passed case（纯证据，不改状态）。
            if (LastPassed(cases))
            {
                AppendDecisionCases(cases, state);
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-rescan", state.SourceSha256, state, () => RunRescan(state));
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-tx", state.SourceSha256, state, () => RunTransaction(state));
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-audit", state.SourceSha256, state, () => RunAuditChecks(state));
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-rollback", state.SourceSha256, state, () => RunRollback(state));
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-source-bytes", state.SourceSha256, state, () =>
                {
                    string current = Sha256File(state.SpecimenPath!);
                    if (!string.Equals(current, state.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new GreenStepException("源标本字节在验收全链后发生变化。");
                    }

                    return Evidence(("sourceSha256", current));
                });
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-copy-bytes", state.SourceSha256, state, () =>
                {
                    string current = Sha256File(state.CopyPath!);
                    if (!string.Equals(current, state.CopyShaBeforeTx, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new GreenStepException("隔离副本字节在回滚后未恢复原值。");
                    }

                    return Evidence(("copySha256", current));
                });
            }

            if (LastPassed(cases))
            {
                RunCase(cases, "green-audit-verify", state.SourceSha256, state, () =>
                {
                    CliResult result = CliRunner.Run(state.ProjectDir!, "audit", "verify");
                    if (result.ExitCode != 0)
                    {
                        throw new GreenStepException(
                            $"audit verify exit {result.ExitCode}: {FirstLine(result)}");
                    }

                    return Evidence(("exitCode", "0"));
                });
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            long cleanupStarted = Stopwatch.GetTimestamp();
            if (!string.IsNullOrWhiteSpace(state.IsolationRoot))
            {
                cleanupError = CleanupDirectory(state.IsolationRoot!);
            }

            cleanupDurationMs = ElapsedMilliseconds(cleanupStarted);
            if (cleanupError is not null)
            {
                Console.Error.WriteLine("WARN: " + Sanitize(cleanupError, state.SanitizePaths));
            }
        }

        if (!string.IsNullOrWhiteSpace(state.IsolationRoot))
        {
            string directoryName = Path.GetFileName(state.IsolationRoot);
            cases.Add(new AcceptanceCase(
                "green-cleanup", Profile,
                cleanupError is null ? CaseStatus.Passed : CaseStatus.Failed,
                cleanupError is null ? "ok" : Sanitize(cleanupError!, state.SanitizePaths),
                cleanupDurationMs, null, null, null,
                new Dictionary<string, string>
                {
                    ["directory"] = directoryName,
                    ["warning"] = cleanupError is null ? string.Empty : Sanitize(cleanupError, state.SanitizePaths)
                }));
        }

        AcceptanceReport report = Finish(
            environment, cases, runId, startedAt, startedTimestamp, state.ScenarioSha256, state);
        try
        {
            AcceptanceReportWriter.Write(fullOutputDir, report);
            return report;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return report with
            {
                OverallStatus = AcceptanceStatus.Fail,
                ExitCode = AcceptanceExitCodes.Invalid,
                LiveGreenExecuted = false
            };
        }
    }

    private static AcceptanceReport Finish(EnvironmentInfo environment, IReadOnlyList<AcceptanceCase> cases,
        string runId, DateTimeOffset startedAt, long startedTimestamp, string? scenarioSha256, GreenState state)
    {
        AcceptanceStatus status = cases.Any(item => item.Status == CaseStatus.Failed)
            ? AcceptanceStatus.Fail
            : AcceptanceStatus.Pass;
        return new AcceptanceReport(
            SchemaVersion,
            runId,
            Profile,
            status,
            status == AcceptanceStatus.Pass ? AcceptanceExitCodes.Success : AcceptanceExitCodes.Failure,
            startedAt,
            DateTimeOffset.UtcNow,
            ElapsedMilliseconds(startedTimestamp),
            environment.GitCommit,
            environment.DirtyTree,
            environment.Os,
            environment.Architecture,
            environment.DotnetRuntime,
            environment.DotnetSdk,
            null,
            scenarioSha256,
            CaptureSkillPackageHashes(state),
            null,
            null,
            false,
            status == AcceptanceStatus.Pass,
            cases);
    }

    /// <summary>单次运行的持有状态（规避 lambda 捕获 ref 局部；只由本 runner 线程写）。</summary>
    private sealed class GreenState
    {
        public string RunId { get; init; } = string.Empty;
        public string? ScenarioSha256 { get; set; }
        public GreenScenario? Scenario { get; set; }
        public string? SpecimenPath { get; set; }
        public string? SourceSha256 { get; set; }
        public string? IsolationRoot { get; set; }
        public string? ProjectDir { get; set; }
        public string? CopyPath { get; set; }
        public string? CopyShaBeforeTx { get; set; }
        public DrawingSession? Session { get; set; }
        public SemanticOverlay? Overlay { get; set; }
        public ScanResult? Scan { get; set; }
        public SkillSet? RuleSet { get; set; }
        public IReadOnlyList<SkillPackage> Packages { get; set; } = Array.Empty<SkillPackage>();
        public IReadOnlyList<AdjudicationDecision> Decisions { get; set; } = Array.Empty<AdjudicationDecision>();
        public int BlockDecisions { get; set; }
        public string? TxId { get; set; }
        public string? TxStartBeforeHash { get; set; }
        public List<string> SanitizePaths { get; } = new();
    }

    private sealed class GreenStepException(string message) : Exception(message);
}
