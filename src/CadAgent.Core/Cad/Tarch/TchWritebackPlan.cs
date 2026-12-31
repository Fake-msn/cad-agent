// 天正 TCH 写回计划模型（纯数据，无 I/O）。
// 依据：docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md §4.2 / §5。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 单个字段的等长写回编辑：<paramref name="Field"/> ∈
/// origin.x|origin.y|origin.z|dir|off|segment|point.x|point.y，
/// <paramref name="Index"/> 为段序号（segment）或点表项序号（point.*），其余字段为 0。
/// </summary>
public sealed record TchFieldEdit(string Field, int Index, double Value);

/// <summary>按对象句柄组织的写回计划：只描述「改哪些字段、改成什么」，不落盘。</summary>
public sealed record TchWritebackPlan(string Handle, IReadOnlyList<TchFieldEdit> Edits);
