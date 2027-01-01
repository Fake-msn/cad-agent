using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using Xunit.Abstractions;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 切片#2 T10：真机验收——AutoCAD 2014 + T20 电气 V5.0 下自动深读产出墙体/房间候选/障碍集。
/// 守卫链（任一不满足 → SkippableFact 显式 Skip，原因如实，绝不伪造绿）：
/// ⓪ 真机授权门（<c>CADAGENT_RUNTIME=acad</c>，**先于探针**——探针会 COM 激活 AutoCAD，
///    非授权会话绝不拉起实例，沿用生产「前置检查失败一律不启动厂商实例」纪律；
///    该环境变量同时是 <c>DeepReadPolicy</c> runtime 闸的生产口径，真机运行命令见
///    docs/verification/tarch-deepread-protocol.md）；
/// ① AutoCAD 探针可用（<see cref="AcadProbe"/> 四态；Available 会激活实例并 Quit+WaitForProcessExit 收尾）；
/// ② 桥可用（<see cref="AcadRuntime.CheckBridgeAvailability"/> **纯只读零 COM**：DLL 解析 + 空桩扫描 +
///    TRUSTEDPATHS **注册表**预检——R17：绝不为信任判定启动实例）；
/// ③ 标本存在（R6：文件名以 <c>outputs/specimens/elec-tdbe/</c> **实际目录清单**解析，优先
///    elec-tdbe-01*（切片B T5 同源），否则按名序取首；Skip 原因必须写出实际路径，
///    绝不写死不存在的名字让用例永远 Skip——那是假绿）；
/// ④ 无外来 CAD 实例（探针第四态已守激活前并发；此处复核**起始进程计数**，残留即 Skip，不并发激活）。
/// 纪律：标本先复制到临时工作目录，源件只读（SHA256 记入证据）；所有传给 CLI/COM 的路径
/// **绝对化**（spec §11 陷阱1：相对路径让 COM <c>SaveAs</c> 报 <c>E_FAIL</c>）；T10 是只读验收——
/// 语义扫描/自动深读不写图纸。CLI 调用按**实际契约**用 <c>--project &lt;work&gt;</c>
/// （agentDir = &lt;project&gt;/.cadagent，overlay 落 &lt;work&gt;/.cadagent/semantic.json；
/// brief 草图的 <c>--agent-dir</c> 非 CommandRouter 所识旗标，静默忽略会让 overlay 落到 CWD）。
/// 证据：逐图事实（native/explode/rooms/obstacles/unavailable + 标本 SHA + 降级原因）追加到
/// <c>outputs/deepread-acceptance/</c>（gitignored）——结论只对记录的标本成立，不外推。
/// </summary>
[Collection("AcadLive")]
[Trait("Category", "RequiresAutoCAD")]
public class AcadDeepReadRoomLiveTests : IDisposable
{
    /// <summary>深读真机授权环境变量。生产口径 = <c>CadAgent.Cli</c> DeepReadPreflight.RuntimeVariable
    /// （internal 于 Cli 程序集且其 InternalsVisibleTo 不含本测试程序集，故逐字镜像并注明来源）。</summary>
    private const string RuntimeVariable = "CADAGENT_RUNTIME";

    /// <summary>电类标本目录覆盖环境变量（切片B AcadBridgeLiveTests 同名口径）。</summary>
    private const string ElecTdbeSpecimenDirEnv = "CADAGENT_ELEC_TDBE_SPECIMEN_DIR";

    /// <summary>T3 对照件（R6：按 brief 指定的实际仓库相对路径解析；缺失 → Skip 且原因写明该路径）。</summary>
    private const string T3SpecimenRelative = "outputs\\perf-baseline\\corpus\\16#1116_t3_export.dwg";

    private readonly ITestOutputHelper _out;

    public AcadDeepReadRoomLiveTests(ITestOutputHelper output)
    {
        _out = output;
        // T9 复审第二轮结构性守卫：真机类**显式**声明需要真实 COM 激活（Dispose 还原 fail-loud）。
        AcadRuntime.CreateComInstance = TestComActivationGuard.AllowRealComActivation();
        // T9 复审第三轮 Important-2：真机类同时显式声明「真实进程启动」与「真实探针求值」。
        AcadRuntime.ProcessLauncher = TestComActivationGuard.AllowRealProcessLaunch();
        TestComActivationGuard.AllowRealProbeActivation();
    }

    public void Dispose()
    {
        // T9 复审第二轮结构性守卫：还原 fail-loud 默认（不得把真实激活泄漏给后续单测）。
        TestComActivationGuard.RestoreFailLoudDefault();
        TestComActivationGuard.RestoreProcessLaunchFailLoudDefault();
        TestComActivationGuard.RestoreProbeFailLoudDefault();
    }

    /// <summary>
    /// 原生天正标本（Yellow 件）自动深读全链路真机验收：semantic scan 默认 --auto-deep →
    /// COM 读参 + 桥深度读 → WallGeometryBuilder/RoomReconstructor/ObstacleCollector →
    /// overlay 落盘。断言（不赌精确值——标本/天正版本可变是设计内噪声）：
    /// exit 0（理解侧即使降级也 0，spec §9 退出码契约）；deepRead.reason 不得是 font-missing /
    /// foreign-instance（这两者整体关停深读，COM/桥通道没跑，验收即失效）；overlay.NativeEntities
    /// 非空（COM 读参真的读到了）且与 stdout deepRead.native 一致；stdout obstacles 与 overlay 一致。
    /// 收尾把逐图事实追加到证据目录（验收报告引用；结论只对本标本成立）。
    /// </summary>
    [LiveLaneSkippableFact]
    public void AutoDeepRead_OnNativeTarchSpecimen_YieldsWallsRoomsObstacles()
    {
        // 守卫⓪（先于探针）：授权门 + 标本目录实际路径状态披露（R6：skip 原因必须带实际路径）。
        string specimenDir = ElecSpecimenDir();
        int dirDwgCount = Directory.Exists(specimenDir) ? Directory.GetFiles(specimenDir, "*.dwg").Length : -1;
        RequireAuthorizedLiveSession(
            $"标本目录: {specimenDir}（存在={dirDwgCount >= 0}，.dwg 数={dirDwgCount}）");
        // 守卫①：AutoCAD 探针（四态原因如实；Available 内部激活后 Quit + WaitForProcessExit 收尾）。
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        // 守卫②：桥可用（纯只读零 COM；R17：TRUSTEDPATHS 读注册表，不为判定启动实例）。
        var bridge = AcadRuntime.CheckBridgeAvailability();
        Skip.IfNot(bridge.Available,
            $"桥不可用: {bridge.Problem ?? "<无问题描述>"}（指引: {bridge.Guidance ?? "-"}）");
        // 守卫③：标本存在（R6：实际目录清单解析，不写死文件名）。
        string specimen = RequireNativeSpecimen();
        // 守卫④：无外来 CAD 实例（探针收尾后仍见 acad 进程 → Skip，不并发激活/CUIX 竞态守卫）。
        var acadBefore = AcadNativeLiveFixture.AcadProcessTokens();
        Skip.If(acadBefore.Count > 0,
            $"起始已有 acad 进程 {acadBefore.Count} 个 [{string.Join(",", acadBefore)}]（不并发激活/CUIX 竞态守卫）"
            + "——已运行的实例可能仍挂着启动期模态框，须人工关闭后重跑");

        string sha = AcadNativeLiveFixture.Sha256File(specimen);
        _out.WriteLine($"[guard] specimen={specimen} sha256={sha} bridgeDll={bridge.DllPath} acadBefore={acadBefore.Count}");

        // 标本复制到临时工作目录（源件只读；--drawing/--project/--skill 全绝对化——spec §11 陷阱1）。
        string work = Path.Combine(Path.GetTempPath(), "deepread-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string dwg = Path.Combine(work, "specimen.dwg");
        File.Copy(specimen, dwg);
        try
        {
            // 房名词表 skill（spec §7）：按目录加载（SkillLoader.LoadDirectory）；路径绝对化。
            string skill = Path.Combine(RepoRoot(), "examples", "skills", "electrical");
            Skip.IfNot(Directory.Exists(skill),
                $"skill 词表目录缺失: {skill}（房名词表 skill 化，spec §7；缺目录不算验收失败，如实跳过）");

            var so = new StringWriter();
            var se = new StringWriter();
            int code = CommandRouter.Run(new[]
            {
                "semantic", "scan", "--drawing", dwg, "--project", work,
                "--skill", skill,
            }, so, se);

            Assert.Equal(0, code);   // 理解侧：即使降级也 exit 0（spec §9 退出码契约）
            using var doc = JsonDocument.Parse(so.ToString());
            var root = doc.RootElement;
            var deep = root.GetProperty("deepRead");
            // font-missing / foreign-instance 会整体关停深读（COM/桥通道没跑）——验收即失效，
            // 不得以"降级 exit 0"吞掉（R21 判定口径下这两值只可能来自真实前置失败）。
            Assert.NotEqual("font-missing", deep.GetProperty("reason").GetString());
            Assert.NotEqual("foreign-instance", deep.GetProperty("reason").GetString());

            var overlay = SemanticOverlay.Load(Path.Combine(work, ".cadagent", "semantic.json"));
            Assert.NotEmpty(overlay.NativeEntities);   // COM 读参真的读到了
            Assert.Equal(deep.GetProperty("native").GetInt32(), overlay.NativeEntities.Count);
            Assert.Equal(root.GetProperty("obstacles").GetInt32(), overlay.Obstacles.Count);

            _out.WriteLine($"[scan] reason={deep.GetProperty("reason").GetString()} " +
                           $"degraded={deep.GetProperty("degraded").GetBoolean()} " +
                           $"native={overlay.NativeEntities.Count} explode={overlay.ExplodeEvidence.Count} " +
                           $"rooms={overlay.RoomCandidates.Count} obstacles={overlay.Obstacles.Count} " +
                           $"unavailable={overlay.Obstacles.Count(o => !o.GeometryAvailable)}");

            // 逐图事实记录（不外推）：写到证据目录（gitignored），供验收报告引用。
            WriteEvidence(specimen, sha, overlay, deep);
        }
        finally
        {
            TryCleanupWorkDir(work);
        }
    }

    /// <summary>
    /// T3 对照件（天正电气 TExport 全炸开，census=0）→ 自动深读必须判 **census-zero**：
    /// R21（<c>DeepReadPolicy</c> 优先序是唯一口径）census-zero 先于 runtime-not-acad——
    /// 无论 CADAGENT_RUNTIME 是 acad 还是 zwcad，census 0 一律 census-zero，不触发 COM、不出
    /// 房间候选（roomCandidates=0）、不出障碍（obstacles=0）。反向不变量（R17 fail-closed：
    /// census/前置检查异常 → census-failed，绝不落 census-zero）由 Cli.Tests
    /// <c>DeepReadAutoScanTests.Scan_CensusPresent_PreflightProbeThrows_FailClosedCensusFailed</c>
    /// 以 fake 探针钉住，本用例只证真实标本的正向事实。
    /// </summary>
    [LiveLaneSkippableFact]
    public void AutoDeepRead_OnT3Export_IsSkippedAsCensusZero()
    {
        // T3 对照件实际路径（R6：按实际仓库相对路径解析，Skip 原因写明路径）。
        string t3 = Path.Combine(RepoRoot(), T3SpecimenRelative);
        // 守卫⓪（先于探针）：授权门 + T3 对照件实际路径披露。
        RequireAuthorizedLiveSession($"T3 对照件: {t3}（存在={File.Exists(t3)}）");
        // 守卫①：AutoCAD 探针（brief 口径保留；虽然 census-zero 路径不触 COM，
        // 守卫齐备以保持「验收会话=可深读会话」的口径一致）。
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        Skip.IfNot(File.Exists(t3), $"T3 对照件缺失: {t3}（local-only 不入库），跳过真机测试");
        // 守卫④：无外来 CAD 实例（同 native 用例口径：验收会话不与任何 CAD 自动化并行）。
        var acadBefore = AcadNativeLiveFixture.AcadProcessTokens();
        Skip.If(acadBefore.Count > 0,
            $"起始已有 acad 进程 {acadBefore.Count} 个 [{string.Join(",", acadBefore)}]（不并发激活/CUIX 竞态守卫）"
            + "——已运行的实例可能仍挂着启动期模态框，须人工关闭后重跑");

        string work = Path.Combine(Path.GetTempPath(), "deepread-t3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var so = new StringWriter();
            var se = new StringWriter();
            int code = CommandRouter.Run(new[]
            {
                "semantic", "scan", "--drawing", t3, "--project", work,
            }, so, se);

            Assert.Equal(0, code);
            using var doc = JsonDocument.Parse(so.ToString());
            var root = doc.RootElement;
            Assert.Equal("census-zero", root.GetProperty("deepRead").GetProperty("reason").GetString());
            Assert.Equal(0, root.GetProperty("roomCandidates").GetInt32());
            Assert.Equal(0, root.GetProperty("obstacles").GetInt32());
            _out.WriteLine("[t3] deepRead.reason=census-zero（census=0 无需深读，不触 COM）；roomCandidates=0 obstacles=0");
        }
        finally
        {
            TryCleanupWorkDir(work);
        }
    }

    // ---- 守卫与工具 ----

    /// <summary>守卫⓪：真机授权门。深读真机验收只在 <c>CADAGENT_RUNTIME=acad</c> 的显式授权环境行使；
    /// 未授权（未设/空白/zwcad）→ 显式 Skip，原因附授权现状与标本/对照件实际路径状态（R6）。
    /// 必须先于 <see cref="AcadProbe"/>——探针 Available 会 COM 激活 AutoCAD，非授权会话绝不拉起实例。</summary>
    private static void RequireAuthorizedLiveSession(string pathContext)
    {
        string? current = Environment.GetEnvironmentVariable(RuntimeVariable);
        Skip.IfNot(string.Equals(current?.Trim(), "acad", StringComparison.OrdinalIgnoreCase),
            $"深读真机验收须 {RuntimeVariable}=acad 显式授权（当前: {current ?? "<未设>"}）——"
            + "非授权会话不得拉起 AutoCAD 实例（探针/深读前置纪律），显式跳过；"
            + "真机运行命令见 docs/verification/tarch-deepread-protocol.md。" + pathContext);
    }

    /// <summary>电类标本目录：环境变量 <see cref="ElecTdbeSpecimenDirEnv"/> 覆盖，
    /// 默认仓库 <c>outputs/specimens/elec-tdbe</c>（切片B AcadBridgeLiveTests 同口径）。</summary>
    private static string ElecSpecimenDir()
    {
        string? dir = Environment.GetEnvironmentVariable(ElecTdbeSpecimenDirEnv);
        if (string.IsNullOrWhiteSpace(dir))
            dir = Path.Combine(RepoRoot(), "outputs", "specimens", "elec-tdbe");
        return dir;
    }

    /// <summary>守卫③（R6）：原生天正标本按**实际目录清单**解析——优先 elec-tdbe-01*
    /// （切片B T5 同源），否则按文件名序取首个；目录缺失/无 .dwg → Skip，
    /// 原因写实际目录路径（不写死不存在的名字让用例永远 Skip）。</summary>
    private static string RequireNativeSpecimen()
    {
        string dir = ElecSpecimenDir();
        Skip.IfNot(Directory.Exists(dir),
            $"标本目录缺失: {dir}（local-only 不入库；可用环境变量 {ElecTdbeSpecimenDirEnv} 覆盖目录），跳过真机测试");
        string[] dwgs = Directory.GetFiles(dir, "*.dwg")
            .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Skip.If(dwgs.Length == 0,
            $"标本目录无 .dwg 文件: {dir}（R6：文件名以实际目录清单为准），跳过真机测试");
        return dwgs.FirstOrDefault(p => Path.GetFileName(p)
                   .StartsWith("elec-tdbe-01", StringComparison.OrdinalIgnoreCase)) ?? dwgs[0];
    }

    /// <summary>逐图事实记录（不外推）：native/explode/rooms/obstacles/unavailable + 标本 SHA +
    /// 降级原因，追加到 outputs/deepread-acceptance/specimen-&lt;stem&gt;.txt（gitignored）。</summary>
    private void WriteEvidence(string specimen, string sha, SemanticOverlay overlay, JsonElement deep)
    {
        string dir = Path.Combine(RepoRoot(), "outputs", "deepread-acceptance");
        Directory.CreateDirectory(dir);
        string line =
            $"time={DateTimeOffset.UtcNow:O} specimen={specimen} sha256={sha} " +
            $"native={overlay.NativeEntities.Count} explode={overlay.ExplodeEvidence.Count} " +
            $"rooms={overlay.RoomCandidates.Count} obstacles={overlay.Obstacles.Count} " +
            $"unavailable={overlay.Obstacles.Count(o => !o.GeometryAvailable)} " +
            $"deepReason={deep.GetProperty("reason").GetString()} " +
            $"deepNative={deep.GetProperty("native").GetInt32()}" + Environment.NewLine;
        string file = Path.Combine(dir, "specimen-" + Path.GetFileNameWithoutExtension(specimen) + ".txt");
        File.AppendAllText(file, line);
        _out.WriteLine($"[evidence] {file}");
        _out.WriteLine("[evidence] " + line.TrimEnd());
    }

    /// <summary>best-effort 清理临时工作目录（AutoCAD 锁文件释放延迟，AcadLiveTests.Dispose 同款重试口径）；
    /// 清不掉不抛——残留临时目录无害，硬失败反而掩盖验收结论。</summary>
    private static void TryCleanupWorkDir(string work)
    {
        for (int i = 0; i < 10; i++)
        {
            try { Directory.Delete(work, true); return; }
            catch (IOException) { Thread.Sleep(500); }
            catch (UnauthorizedAccessException) { Thread.Sleep(500); }
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CadAgent.sln")))
            dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("未找到仓库根（CadAgent.sln）");
        return dir.FullName;
    }
}
