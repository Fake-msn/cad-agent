using System.Text;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Rules;
using CadAgent.Data.Semantic;

namespace CadAgent.Acceptance;

public static partial class GreenRunner
{
    private static Dictionary<string, string> RunIntake(GreenState state)
    {
        CliResult result = CliRunner.Run(state.ProjectDir!, "intake", state.CopyPath!, "--session", state.RunId);
        if (result.ExitCode != 0)
        {
            throw new GreenStepException($"intake exit {result.ExitCode}: {FirstLine(result)}");
        }

        using JsonDocument json = ParseJson(result.Stdout);
        JsonElement root = json.RootElement;
        string level = root.TryGetProperty("level", out JsonElement levelEl)
                       && levelEl.ValueKind == JsonValueKind.String
            ? levelEl.GetString() ?? string.Empty
            : string.Empty;
        int unsupported = RequiredArrayLength(root, "unsupported");
        int unparsed = root.TryGetProperty("unparsed", out JsonElement unparsedEl)
                        && unparsedEl.ValueKind == JsonValueKind.Array
            ? unparsedEl.GetArrayLength()
            : 0;

        if (!string.Equals(level, "Green", StringComparison.Ordinal))
        {
            throw new GreenStepException($"intake 闸口非 Green（实际 {level}）。");
        }

        if (unsupported != 0)
        {
            throw new GreenStepException($"intake 报告 {unsupported} 个 unsupported 项。");
        }

        if (unparsed != 0)
        {
            throw new GreenStepException($"intake 报告 {unparsed} 个 unparsed 类（要求 0）。");
        }

        return Evidence(
            ("level", level),
            ("unsupported", Number(unsupported)),
            ("unparsed", Number(unparsed)),
            ("expectedCensusTotal", Number(state.Scenario!.Specimen.ExpectedCensusTotal)));
    }

    private static Dictionary<string, string> RunSkillLoad(GreenState state)
    {
        state.Packages = state.Scenario!.SkillDirs.Select(SkillLoader.LoadDirectory).ToArray();
        state.RuleSet = SkillSet.Compose(BuiltinRules.Load(), state.Packages);
        return Evidence(
            ("rulePackVersion", state.RuleSet.RulePackVersion),
            ("rules", Number(state.RuleSet.AllRules.Count)),
            ("packages", Number(state.Packages.Count)));
    }

    private static Dictionary<string, string> RunScan(GreenState state)
    {
        string agentDir = AgentDir(state);
        Directory.CreateDirectory(agentDir);
        string overlayPath = Path.Combine(agentDir, OverlayFileName);
        state.Session = DrawingSession.Load(state.CopyPath!);
        // Scan 与 Apply 必须同一 overlay 实例（裁定器对错配 fail-closed）。
        state.Overlay = SemanticOverlay.Load(overlayPath);
        state.Scan = SemanticScanner.Scan(
            state.Session, state.Overlay, state.RuleSet!.MergedAliases, symbolPackages: state.Packages);
        if (!ReferenceEquals(state.Scan.Overlay, state.Overlay))
        {
            throw new GreenStepException("扫描结果 overlay 与输入 overlay 不是同一实例。");
        }

        state.Overlay.Save(overlayPath);
        BlockMatchResult? match = state.Scan.BlockMatch;
        string hash = state.Session!.ComputeHash();
        AppendAcceptanceAudit(agentDir, state.RunId, ScanAuditKind, Path.GetFileName(state.CopyPath!), hash,
            new
            {
                annotations = state.Overlay.Annotations.Count,
                ambiguous = state.Scan.Ambiguous.Count,
                blockSeeds = match?.AutoSeeds.Count ?? 0,
                blockSuggestions = match?.Suggestions.Count ?? 0,
                rulePackVersion = state.RuleSet.RulePackVersion,
                runId = state.RunId
            });

        return Evidence(
            ("annotations", Number(state.Overlay.Annotations.Count)),
            ("ambiguous", Number(state.Scan.Ambiguous.Count)),
            ("blockSeeds", Number(match?.AutoSeeds.Count ?? 0)),
            ("blockSuggestions", Number(match?.Suggestions.Count ?? 0)),
            ("rulePackVersion", state.RuleSet.RulePackVersion));
    }

    private static Dictionary<string, string> RunAdjudication(GreenState state)
    {
        string agentDir = AgentDir(state);
        using var audit = new SqliteAuditStore(Path.Combine(agentDir, "audit.db"));
        AdjudicationResult result = AcceptanceAdjudicator.Apply(
            state.Session!, state.Overlay!, state.Scan!, state.Scenario!, state.RunId,
            audit, IdentityFor(agentDir));
        if (result.Errors.Count > 0)
        {
            throw new GreenStepException("自动裁定失败: " + string.Join("; ", result.Errors));
        }

        state.BlockDecisions = result.Decisions.Count(
            decision => string.Equals(decision.Kind, "block", StringComparison.Ordinal));
        state.Decisions = result.Decisions;
        state.Overlay!.Save(Path.Combine(agentDir, OverlayFileName));
        return Evidence(
            ("decisions", Number(result.Decisions.Count)),
            ("layers", Number(result.Decisions.Count - state.BlockDecisions)),
            ("blocks", Number(state.BlockDecisions)));
    }

    private static Dictionary<string, string> RunRescan(GreenState state)
    {
        ScanResult rescan = SemanticScanner.Scan(
            state.Session!, state.Overlay!, state.RuleSet!.MergedAliases, symbolPackages: state.Packages);
        int ambiguous = rescan.Ambiguous.Count;
        GreenAssertions assertions = state.Scenario!.Assertions;
        if (assertions.RequireNoAmbiguousItems && ambiguous != 0)
        {
            throw new GreenStepException($"重扫仍有 {ambiguous} 个歧义项（要求 0）。");
        }

        int mappedLayers = state.Overlay!.Mappings.Count;
        if (mappedLayers < assertions.RequireMappedLayersAtLeast)
        {
            throw new GreenStepException(
                $"重扫映射层数 {mappedLayers} 低于要求 {assertions.RequireMappedLayersAtLeast}。");
        }

        if (state.BlockDecisions < assertions.RequireMappedBlocksAtLeast)
        {
            throw new GreenStepException(
                $"重扫映射块数 {state.BlockDecisions} 低于要求 {assertions.RequireMappedBlocksAtLeast}。");
        }

        string agentDir = AgentDir(state);
        state.Overlay.Save(Path.Combine(agentDir, OverlayFileName));
        string hash = state.Session!.ComputeHash();
        AppendAcceptanceAudit(agentDir, state.RunId, RescanAuditKind, Path.GetFileName(state.CopyPath!), hash,
            new
            {
                annotations = state.Overlay.Annotations.Count,
                ambiguous,
                mappedLayers,
                blockDecisions = state.BlockDecisions,
                rulePackVersion = state.RuleSet.RulePackVersion,
                runId = state.RunId
            });

        return Evidence(
            ("annotations", Number(state.Overlay.Annotations.Count)),
            ("ambiguous", Number(ambiguous)),
            ("mappedLayers", Number(mappedLayers)),
            ("requiredMappedLayers", Number(assertions.RequireMappedLayersAtLeast)),
            ("requiredMappedBlocks", Number(assertions.RequireMappedBlocksAtLeast)));
    }

    private static Dictionary<string, string> RunTransaction(GreenState state)
    {
        string planPath = Path.Combine(state.IsolationRoot!, "acceptance-green-plan.json");
        File.WriteAllText(
            planPath,
            BuildPlanJson(state.Scenario!.Transaction, state.RunId),
            new UTF8Encoding(false));
        CliResult result = CliRunner.Run(
            state.ProjectDir!, "run", planPath, "--drawing", state.CopyPath!, "--session", state.RunId);
        if (result.ExitCode != 0)
        {
            throw new GreenStepException($"run exit {result.ExitCode}: {FirstLine(result)}");
        }

        using JsonDocument json = ParseJson(result.Stdout);
        JsonElement root = json.RootElement;
        if (!root.TryGetProperty("ok", out JsonElement ok)
            || ok.ValueKind != JsonValueKind.True
            || !ok.GetBoolean())
        {
            throw new GreenStepException("run 未返回 ok=true。");
        }

        if (!root.TryGetProperty("txId", out JsonElement txEl) || txEl.ValueKind != JsonValueKind.String)
        {
            throw new GreenStepException("run 未返回有效 txId。");
        }

        string? txId = txEl.GetString();
        if (string.IsNullOrWhiteSpace(txId))
        {
            throw new GreenStepException("run 未返回有效 txId。");
        }

        int stepsDone = root.TryGetProperty("stepsDone", out JsonElement stepsEl) && stepsEl.TryGetInt32(out int done)
            ? done
            : -1;
        if (stepsDone < 1)
        {
            throw new GreenStepException($"run 未完成任何步骤（stepsDone={stepsDone}）。");
        }

        state.TxId = txId;
        return Evidence(("txId", txId), ("stepsDone", Number(stepsDone)));
    }

    private static Dictionary<string, string> RunAuditChecks(GreenState state)
    {
        string agentDir = AgentDir(state);
        using var audit = new SqliteAuditStore(Path.Combine(agentDir, "audit.db"));
        IReadOnlyList<AuditRecord> all = audit.ReadAll();
        // tx-start/tx-commit 必须绑定本次 txId（SnapshotRef 目录名），且同属本次 runId：
        // 仅按 session 取"第一条"会误认上一次事务的记录（同 session 可多次 run）。
        string txId = state.TxId
            ?? throw new GreenStepException("审计校验前缺少本次 txId（事务步骤未完成）。");
        AuditRecord? txStart = all.FirstOrDefault(record =>
            record.Entry.Kind == "tx-start"
            && record.Entry.Session == state.RunId
            && BelongsToTx(record.Entry, txId));
        AuditRecord? txCommit = all.FirstOrDefault(record =>
            record.Entry.Kind == "tx-commit"
            && record.Entry.Session == state.RunId
            && BelongsToTx(record.Entry, txId));
        if (txStart is null)
        {
            throw new GreenStepException($"审计缺少本次 txId（{txId}）的 tx-start。");
        }

        if (txCommit is null)
        {
            throw new GreenStepException($"审计缺少本次 txId（{txId}）的 tx-commit。");
        }

        if (string.Equals(txStart.Entry.BeforeHash, txCommit.Entry.AfterHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new GreenStepException("tx-start.BeforeHash 与 tx-commit.AfterHash 相等（事务未改变内容）。");
        }

        if (all.Any(record => record.Entry.Kind == "run-rejected"))
        {
            throw new GreenStepException("审计包含 run-rejected 记录。");
        }

        // scan/rescan 审计必须同属本次 runId（含计数证据），否则重扫断言无审计留痕。
        if (!all.Any(record => record.Entry.Kind == ScanAuditKind && record.Entry.Session == state.RunId))
        {
            throw new GreenStepException("审计缺少本 runId 的 acceptance-scan 记录。");
        }

        if (!all.Any(record => record.Entry.Kind == RescanAuditKind && record.Entry.Session == state.RunId))
        {
            throw new GreenStepException("审计缺少本 runId 的 acceptance-rescan 记录。");
        }

        bool chainVerified = false;
        if (state.Scenario!.Assertions.RequireAuditChain)
        {
            if (!audit.VerifyChain(out string error))
            {
                throw new GreenStepException("审计链校验失败: " + error);
            }

            chainVerified = true;
        }

        state.TxStartBeforeHash = txStart.Entry.BeforeHash;
        int acceptanceMaps = all.Count(record => record.Entry.Kind == AcceptanceAdjudicator.LayerAuditKind);
        return Evidence(
            ("txId", txId),
            ("records", Number(all.Count)),
            ("txStartBefore", txStart.Entry.BeforeHash),
            ("txCommitAfter", txCommit.Entry.AfterHash),
            ("acceptanceMaps", Number(acceptanceMaps)),
            ("chainVerified", chainVerified ? "true" : "false"));
    }

    private static Dictionary<string, string> RunRollback(GreenState state)
    {
        CliResult result = CliRunner.Run(
            state.ProjectDir!, "rollback", state.TxId!, "--drawing", state.CopyPath!, "--session", state.RunId);
        if (result.ExitCode != 0)
        {
            throw new GreenStepException($"rollback exit {result.ExitCode}: {FirstLine(result)}");
        }

        if (!state.Scenario!.Assertions.RequireRollbackHash)
        {
            return Evidence(("rolledBack", "true"), ("hashVerified", "false"));
        }

        DrawingSession reloaded = DrawingSession.Load(state.CopyPath!);
        string after = reloaded.ComputeHash();
        if (!string.Equals(after, state.TxStartBeforeHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new GreenStepException(
                $"回滚后哈希与 tx-start.BeforeHash 不一致（{after} != {state.TxStartBeforeHash}）。");
        }

        return Evidence(
            ("beforeHash", state.TxStartBeforeHash!),
            ("afterHash", after),
            ("hashVerified", "true"));
    }
}
