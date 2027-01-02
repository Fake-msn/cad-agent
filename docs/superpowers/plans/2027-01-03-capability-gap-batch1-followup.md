# 第一批整改跟进（F1–F4）：超高幅面定义 + 跳过报出 + 真端到端验证

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development。
> **Spec:** `docs/superpowers/specs/2027-01-03-capability-gap-remediation-design-v2.md` §3.1（G6-1）、§5（收口要求）
> **背景（用户挑战）**：原裁定 `MaxHeightPx = 16000` 无依据（魔数）、退化/超高幅面**静默跳过不报错不留痕**；真图框标本端到端未验证。本跟进计划把这三项补齐。

## Global Constraints

- 不引入新依赖；`.cs`/`.md` LF；`git diff --check`；提交身份用环境变量 Fake-msn；测试前台同步跑；**不派子代理**。
- 不改变既有导出口径：`RenderPng` 原样透传 `FrameBounds`（不重算）；文件名/尺寸只由 Core 规划层决定。
- 所有「跳过」必须**可观察**：原因进结构化输出 + stderr 一行 + 非零退出码（部分成功）。

---

### Task F1–F3（一批，跨 Core/View/CLI 的耦合改动）

**Files:**
- Modify: `src/CadAgent.Core/SheetExportPlanner.cs`
- Modify: `src/CadAgent.View/SheetExportMode.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.Sheet.cs`
- Test: `tests/CadAgent.Core.Tests/SheetExportPlannerTests.cs`、`tests/CadAgent.View.Tests/SheetExportModeTests.cs`、`tests/CadAgent.Cli.Tests/SheetExportCliTests.cs`

**新接口（Core，定稿）：**
```csharp
/// <summary>被跳过的幅面（原因必须带数字依据；不得静默）。</summary>
public sealed record SheetExportSkip(string SheetId, string Name, string Reason);

/// <summary>出图规划结果：可导出目标 + 被跳过幅面（含原因）。</summary>
public sealed record SheetExportPlan(IReadOnlyList<SheetExportTarget> Targets, IReadOnlyList<SheetExportSkip> Skipped);

public static class SheetExportPlanner
{
    public const int DefaultWidthPx = 2400;
    public const int MaxWidthPx = 8000;
    /// <summary>单张导出图的像素数预算（W×H）。依据：RGBA 位图 4 B/px，64,000,000 px ≈ 256 MiB 单份位图
    /// （编码/绘制期间可能同时存在 1–2 份，峰值约 512 MiB）；可用 `--max-pixels` 覆盖。</summary>
    public const long DefaultMaxPixels = 64_000_000;
    public static SheetExportPlan Plan(IReadOnlyList<SheetRecord>? sheets, int widthPx, long maxPixels = DefaultMaxPixels);
}
```
- **移除 `MaxHeightPx`**（不再保留魔数高度上限）。
- 跳过原因（两条，必须带数字）：
  - 退化：`幅面边界退化（宽 {w:0.###} × 高 {h:0.###} 非正或非有限）`（w/h 用原始 min/max 差）
  - 超预算：`像素数超预算（{widthPx}×{heightPx}={pixels} > max-pixels {maxPixels}）`（heightPx = AwayFromZero 取整后；`pixels = (long)widthPx * heightPx`）
- `maxPixels < 1` → `ArgumentOutOfRangeException`；`widthPx < 1` 保持同样抛。
- 边界：`pixels == maxPixels` **允许**；`pixels == maxPixels + 1` 跳过。

**View `SheetExportMode`（要点）：**
- `RunWithSheets(IReadOnlyList<SheetRecord> sheets, string outDir, int widthPx, IRenderSnapshot provider, TextWriter stdout, TextWriter stderr, long maxPixels = SheetExportPlanner.DefaultMaxPixels)` → **返回码：0=全部导出；2=有跳过（部分成功，文件已写出）；1（异常时由 Run 统一 catch）=致命**。
- 有跳过时：stdout JSON 增 `"skipped":[{"sheetId":..,"name":..,"reason":..}]`（始终带该字段，空则 `[]`）；stderr 每个跳过一个行：`跳过幅面 {sheetId}（{name}）：{reason}`（并汇总一行 `共跳过 N 个幅面（详见 skipped）`）。
- `Run` 增解析 `--max-pixels <正整数>`（不合法 → stderr 用法 + 1）；透传给 `RunWithSheets`；返回其返回码（0/2/1）。
- 更新类注释契约（①–⑥ 增加：跳过必须报出、退出码 2 语义、预算定义与依据）。

**CLI `CommandRouter.Sheet.cs`（要点）：**
- 透传 `--max-pixels <值>`（有则原样传 View；非法值由 View 校验）；返回值直接透传（含 **2**）；非 0 时把 runner 的 stderr 写到 CLI stderr（既有行为保持）。

**测试（必须新增/更新）：**
- Core：旧 `Plan` 断言改读 `plan.Targets`/`plan.Skipped`；新增：退化幅面进 `Skipped` 且 Reason 含「退化」+数字；超预算进 `Skipped` 且 Reason 含 `max-pixels` 与两个数；`pixels == maxPixels` 允许、`+1` 跳过；`maxPixels < 1` 抛。
- View：`RunWithSheets` 调用点补 `stderr`（`StringWriter`）；新增 `跳过幅面 → exit 2 + skipped JSON + stderr 行`；`全部跳过 → exit 2（skipped 非空、sheets 空）`；`--max-pixels` 非法 → 1；无跳过 → 0 且 `skipped: []`。
- CLI：透传 `--max-pixels`；runner 返回 2 → CLI 返回 2 且 stderr 透传。

---

### Task F4：真渲染端到端验证（补「未验证」）

**Files:**
- Test: `tests/CadAgent.View.Tests/SheetExportModeRealTests.cs`（新）

**要求（两个用例，必须真 RenderSnapshotProvider，无 fake）：**
1. `[AvaloniaFact]`（参考 `tests/CadAgent.View.Tests/RenderSnapshotProviderTests.cs` 的 `TwoSheetDxf()` 双图框 DXF 夹具 + `DrawingSession.Load`）：
   `SheetExportMode.Run(["--sheet-export","--drawing",dxf,"--out",dir,"--width","300"], stdout, stderr)`（**不注入** provider/session）→ exit 0；`sheets` 条数 == 2；落盘 2 个 PNG（`0x89 0x50 0x4E 0x47` 头），用 `Avalonia.Media.Imaging.Bitmap` 读回 `PixelSize` 断言 width==300 且高度==`Round(300*h/w)`（与 `SheetExportTarget` 同式）；`skipped` 空。
2. `[AvaloniaFact]` `[SkippableFact]` 真标本（多幅面）：`CadAgent.Data.Tests.Tarch.TarchSpecimens.ArchS1()`（缺席则 Skip）→ 读出 `DrawingSession.Load(s1).Sheets` → 同法 `Run`（`--width 240`，输出到临时目录）→ exit 0；`sheets` 条数 == 源幅面数且 >1；每张 PNG 头合法、`PixelSize.Width == 240`；`skipped` 空。
   - 若 Avalonia 线程约束导致 `Run` 内 `new RenderSnapshotProvider` 在该测试平台下失败：用 `[AvaloniaFact]` 的既有平台（与 `RenderSnapshotProviderTests` 同款），不得改生产代码绕过；实在无法在该断言形态下通过则记录原因并保留用例（Skip 原因须写真实原因）。

- 控制器另跑 **CLI 真子进程 relay** 端到端（不入自动测试）：`dotnet <Cli dll> sheet export --drawing <arch-s1> --out outputs/sheet-export/cli-e2e --width 240`，核对 PNG 文件数 == sheets 数、stdout JSON、`skipped` 空，日志与产物落 `outputs/sheet-export/`（gitignored），写进 ledger。

---

### 收口（Task F5，文档）

- 更新 v2 spec：§3.1 G6-1 行补「超预算=像素预算 64,000,000（≈RGBA 256 MiB，`--max-pixels` 可覆盖）；跳过必须报出（JSON `skipped` + stderr + exit 2）；真端到端用例（TwoSheet + arch-s1）」；§4 第一批标注。
- 证据与门禁数字写 ledger；控制器跑全量门禁。
