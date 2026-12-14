using System.Security.Cryptography;
using System.Text;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.4：DXF 往返「实体数 + 独立语义签名 + 投影哈希」（语料 gated）。
/// 语料副本 `Load → SaveWorking → Reload` 后：顶层实体数、独立语义签名与全空间
/// <see cref="DrawingSession.ComputeHash"/> 均须不变。独立签名不调用 ComputeHash/ProjectEntity，
/// 另走实体遍历与字段序列化，覆盖公共字段及 Line/Arc/Circle/折线/Text/MText/Insert/属性/Hatch 路径几何；未单列类型仅公共字段入签名。
/// 「在写出件」判据按 .NET→DXF 类型名映射；未映射类型落 third state，不得误判 writer 丢弃。
/// 差异定型（Task6 复审 Critical 修订）：不再按「行序首个错位」报告——行序错位只是删行后的
/// 尾部对齐假象。改为**句柄集合差**：对哈希投影覆盖的全部空间（模型 E / 纸面 P / 块定义 B /
/// 插入属性 A）建 `where|handle → (类型, 行)` 映射，报告
/// ①丢失句柄（before 有 after 无）②新增句柄 ③类型直方图差（如 `Insert@E -2`）
/// ④丢失句柄是否出现在 DxfWriter 实际写出的 working DXF 文本中（区分「writer 未写出」/
/// 「reader 未读回」两种机制；并对写出件缺失、IO 不可读单列 **unreadable 第三态**——写出件不可判时
/// 不得被当成「writer 未写出」，该态同时写入产物）⑤共有句柄的首个值漂移行（A 类 1-ULP 证据）。
/// 逐图结果（12 行表 + 定型附录）尽力写 <c>outputs/perf-baseline/generalization/roundtrip-corpus.md</c>
/// （写盘失败不影响测试判定）。无计时断言。
/// </summary>
[Collection("ACadSharp IO")]
public class DxfRoundTripCorpusTests
{
    [Trait("Category", "RealCorpus")]
    [SkippableFact]
    public void SaveWorking_Reload_PreservesEntityCountSemanticSignatureAndProjectedHash()
    {
        Skip.If(CorpusTestLocator.Resolve() is null, "真实泛化语料未配置或不存在");
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();

        var failures = new List<string>();
        var appendix = new StringBuilder();
        var table = new StringBuilder();
        table.AppendLine("# Task 6 §6.4 DXF 往返：实体数 + 独立语义签名 + 投影哈希（语料逐图结果，句柄集合差定型）");
        table.AppendLine();
        table.AppendLine($"生成：{DateTime.Now:yyyy-MM-dd HH:mm:ss}（DxfRoundTripCorpusTests 运行随记，非独立门禁产物）");
        table.AppendLine();
        table.AppendLine("定型口径：`where|handle` 全空间句柄映射（E 模型 / P 纸面 / B 块定义 / A 插入属性）。");
        table.AppendLine("「丢失」= before 有、after 无；「在写出件」= 丢失句柄是否作为**同类型记录**（group-0 类型");
        table.AppendLine("+group-5 十六进制句柄配对）出现在 SaveWorking 写出的 working DXF 中。存活实体句柄跨往返**保持不变**");
        table.AppendLine("（共有句柄可按 E|handle 对齐即证，非「写出件重编句柄」）；但丢失句柄的 hex 仍可能作为其他记录");
        table.AppendLine("的所有者/硬指针（group 330/331/5）出现在 OBJECTS 节——故裸 group-5 匹配不安全，必须类型限定 + 记录内配对");
        table.AppendLine("（design/16# 首轮即此假阳性：hex 行前后是 331 硬指针链，非该实体）。");
        table.AppendLine("`no`=writer 未写出；`yes`=reader 读回丢；`missing`/`unreadable`=写出件不存在或读取失败，写出件不可判、不作 writer 丢弃结论；`unmapped-type`=.NET 类型名未映射到 DXF group-0，同样不作 writer 丢弃结论。");
        table.AppendLine("独立语义签名：不调用 ComputeHash/ProjectEntity；公共字段 + 类型专属几何/文本/属性，G12（12 位有效数字，约 1e-12 相对精度）规范化；角度按 DXF 存储语义以 2π 取模，作为跨周期写出的预防性容差（本批实测漂移为 1-ULP）。");
        table.AppendLine("所有 double 数值字段以 G12 序列化，且 |value|<1e-12 的近零噪声归零；G12 吸收其余 1-ULP 文本漂移。钉测证明 1-ULP 噪声不改签名、约 2e-9 相对几何变化必改签名，实体数与投影哈希仍严格相等。");
        table.AppendLine("Hatch 边界样条 XY/结点/有理权重覆盖；非有理样条的 Z（权重而非高程）与派生 Weights 归一，避免写出默认权重 1 被误判为几何变化。");
        table.AppendLine("未覆盖：OCS 法向/厚度（Ellipse 除外——已单列 normal/thickness 入签名）、线型名称、文字样式/对齐模式/宽度因子、折线 ConstantWidth/曲线切线、Hatch 图案/关联边界句柄、表格/布局元数据；顶层 Ellipse/Spline/Dimension/Leader/RasterImage 五类已单列专属字段入签名与哈希（切片 #4），其余未单列类型（如 Point/Solid/3DFace）仅公共字段入签名与哈希。");
        table.AppendLine();
        table.AppendLine("| 图纸 | 实体数 before | 实体数 after | 计数 | 投影哈希 | 语义签名 | 丢失 | 新增 | 类型直方图Δ | 值漂移行数 | 首值漂移 |");
        table.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");

        foreach (string path in drawings)
        {
            string rel = Path.GetRelativePath(CorpusTestLocator.Resolve()!, path).Replace('\\', '/');
            string copy = CopyToTemp(path);
            try
            {
                var session = DrawingSession.Load(copy);
                int before = session.Doc.Entities.Count;
                string hashBefore = session.ComputeHash();
                string signatureBefore = SemanticSignature(session);
                var rowsBefore = SpaceRows(session);
                session.SaveWorking();
                // SaveWorking 落盘的 working DXF（.dwg 源 → *.working.dxf）：丢失句柄是否真被写出。
                // 三态读取——读成功 / 写出件缺失 / IO 不可读：后两者都不得被误当成「writer 未写出」。
                (DxfReadState state, string? writtenDxf) = SafeRead(session.SourcePath);
                session.Reload();
                int after = session.Doc.Entities.Count;
                string hashAfter = session.ComputeHash();
                string signatureAfter = SemanticSignature(session);
                var rowsAfter = SpaceRows(session);

                DiffResult diff = Diff(rowsBefore, rowsAfter, () => ReadWrittenDxf(state, writtenDxf));

                bool countOk = before == after;
                bool hashOk = hashBefore == hashAfter;
                bool signatureOk = signatureBefore == signatureAfter;
                string semanticFirst = signatureOk ? "-" : $"digest {signatureBefore[..12]}→{signatureAfter[..12]}";
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} |",
                    rel, before, after, countOk ? "OK" : "FAIL", hashOk ? "OK" : "FAIL",
                    signatureOk ? "OK" : "FAIL", diff.Missing.Count, diff.Added.Count, diff.HistogramDelta,
                    diff.Changed, diff.FirstChanged));
                if (diff.Missing.Count > 0 || diff.Added.Count > 0)
                {
                    appendix.AppendLine($"### {rel} — 实体集合差定型");
                    appendix.AppendLine();
                    appendix.AppendLine($"- 顶层实体数：{before} → {after}");
                    foreach (string m in diff.Missing) appendix.AppendLine($"- 丢失：{m}");
                    foreach (string a in diff.Added) appendix.AppendLine($"- 新增：{a}");
                    appendix.AppendLine($"- 类型直方图Δ（after−before）：{diff.HistogramDelta}");
                    appendix.AppendLine($"- 机制判据：丢失句柄在写出件中的出现情况见上（no=writer 未写出；yes=reader 未读回；missing/unreadable=写出件不可判）");
                    if (state != DxfReadState.Read)
                        appendix.AppendLine($"- **写出件读取状态 = {state}**（{session.SourcePath}）：无法读取写出件，" +
                            "上面各丢失句柄的「在写出件」按该态标注，**不得据此断定 writer 静默丢弃**——需人工复核读盘环境");
                    if (diff.Changed > 0)
                        appendix.AppendLine($"- 共有句柄值漂移：{diff.Changed} 行，示例 {diff.FirstChanged}");
                    appendix.AppendLine();
                }
                if (!countOk || !hashOk || !signatureOk)
                    failures.Add($"{rel}: entities {before} -> {after}; projectedHash {(hashOk ? "same" : "CHANGED")}; " +
                        $"semanticSignature {(signatureOk ? "same" : "CHANGED")} first={semanticFirst}; " +
                        $"lost=[{string.Join(" ; ", diff.Missing)}] added=[{string.Join(" ; ", diff.Added)}] " +
                        $"histΔ=[{diff.HistogramDelta}] driftRows={diff.Changed} firstDrift={diff.FirstChanged}");
            }
            catch (Exception ex)
            {
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | - | - | ERROR | ERROR | ERROR | - | - | - | - | {1} |", rel, ex.GetType().Name + ": " + ex.Message));
                failures.Add($"{rel}: roundtrip threw {ex.GetType().Name}: {ex.Message}");
            }
            finally { TryDeleteTree(Path.GetDirectoryName(copy)!); }
        }

        if (appendix.Length > 0)
        {
            table.AppendLine();
            table.AppendLine("## 附录：句柄集合差定型（仅列有实体丢失/新增的图）");
            table.AppendLine();
            table.Append(appendix);
        }
        TryWriteTable(table.ToString());
        Assert.True(failures.Count == 0,
            $"DXF 往返「实体数 + 独立语义签名 + 投影哈希」失败 {failures.Count}/{drawings.Count} 图（不弱化口径，句柄集合差逐项披露）:\n" +
            string.Join("\n", failures));
    }

    [Fact]
    public void SemanticSignature_TypeSpecificGeometryAndTextFields_AreNonVacuous()
    {
        var line = new ACadSharp.Entities.Line { StartPoint = new(0, 0, 0), EndPoint = new(10, 0, 0) };
        var arc = new ACadSharp.Entities.Arc { Center = new(20, 0, 0), Radius = 4, StartAngle = 0.2, EndAngle = 1.3 };
        var circle = new ACadSharp.Entities.Circle { Center = new(30, 0, 0), Radius = 3 };
        var poly = new ACadSharp.Entities.LwPolyline { Elevation = 7 };
        poly.Vertices.Add(new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(0, 5)) { Bulge = 0.25 });
        poly.Vertices.Add(new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(8, 5)) { Bulge = -0.1 });
        var text = new ACadSharp.Entities.TextEntity { InsertPoint = new(2, 9, 0), Value = "A", Height = 2, Rotation = 0.3 };
        var edge = new ACadSharp.Entities.Hatch.BoundaryPath.Line(new ACadSharp.Entities.Line
        { StartPoint = new(0, 0, 0), EndPoint = new(6, 0, 0) });
        var hatch = new ACadSharp.Entities.Hatch();
        hatch.Paths.Add(new ACadSharp.Entities.Hatch.BoundaryPath(new[] { edge }));
        var block = new ACadSharp.Tables.BlockRecord("SYM");
        block.Entities.Add(new ACadSharp.Entities.Line(new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(1, 1, 0)));
        var insert = new ACadSharp.Entities.Insert(block)
        { InsertPoint = new(12, 15, 0), XScale = 1, YScale = 2, ZScale = 3, Rotation = 0.4 };
        insert.Attributes.Add(new ACadSharp.Entities.AttributeEntity { Tag = "NO", Value = "A-01", Height = 2.5 });
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Entities.Add(line); doc.Entities.Add(arc); doc.Entities.Add(circle);
            doc.Entities.Add(poly); doc.Entities.Add(text); doc.Entities.Add(hatch);
            doc.BlockRecords.Add(block); doc.Entities.Add(insert);
        });
        try
        {
            var session = DrawingSession.Load(path);
            var loadedLine = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Line>());
            var loadedArc = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Arc>());
            var loadedCircle = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Circle>(),
                c => c.GetType() == typeof(ACadSharp.Entities.Circle));
            var loadedPoly = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.LwPolyline>());
            var loadedText = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.TextEntity>());
            var loadedInsert = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Insert>());
            var loadedEdge = Assert.Single(Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Hatch>())
                .Paths[0].Edges.OfType<ACadSharp.Entities.Hatch.BoundaryPath.Line>());
            string baseline = SemanticSignature(session);
            void Changed(Action mutate, string field)
            {
                mutate();
                string actual = SemanticSignature(session);
                Assert.False(baseline == actual, $"语义签名必须覆盖 {field}");
            }

            Changed(() => loadedLine.EndPoint = new(11, 0, 0), "Line endpoint");
            loadedLine.EndPoint = new(10, 0, 0);
            Changed(() => loadedArc.StartAngle = 0.4, "Arc angle");
            loadedArc.StartAngle = 0.2;
            Changed(() => loadedCircle.Radius = 3.5, "Circle radius");
            loadedCircle.Radius = 3;
            Changed(() => loadedPoly.Elevation = 8, "polyline elevation");
            loadedPoly.Elevation = 7;
            Changed(() => loadedPoly.Vertices[0].Bulge = 0.5, "polyline bulge");
            loadedPoly.Vertices[0].Bulge = 0.25;
            Changed(() => loadedText.Rotation = 0.6, "text rotation");
            loadedText.Rotation = 0.3;
            Changed(() => loadedText.Height = 3, "text height");
            loadedText.Height = 2;
            Changed(() => loadedText.Value = "B", "text value");
            loadedText.Value = "A";
            Changed(() => loadedInsert.XScale = 2, "Insert transform");
            loadedInsert.XScale = 1;
            Changed(() => loadedInsert.Attributes[0].Value = "B-02", "Insert attribute");
            loadedInsert.Attributes[0].Value = "A-01";
            Changed(() => loadedEdge.End = new(7, 0), "Hatch path geometry");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    /// <summary>切片 #4 Task 2：五类实体（Ellipse/Spline/Dimension/Leader/RasterImage）签名专属字段非空判别。
    /// 与哈希投影同字段口径；不可投影字段（Flags1/ClipMode）不入签名。</summary>
    [Fact]
    public void SemanticSignature_FiveTypes_CoversTypeSpecificFields()
    {
        var ellipse = new ACadSharp.Entities.Ellipse
        {
            Center = new(10, 20, 0), MajorAxisEndPoint = new(5, 0, 0), RadiusRatio = 0.5,
            StartParameter = 0.25, EndParameter = 2.75,
        };
        var spline = new ACadSharp.Entities.Spline { Degree = 3, Flags = ACadSharp.Entities.SplineFlags.Rational };
        spline.ControlPoints.AddRange(new[] { new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(10, 0, 0), new CSMath.XYZ(10, 10, 0), new CSMath.XYZ(0, 10, 0) });
        spline.Knots.AddRange(new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0 });
        spline.Weights.AddRange(new[] { 1.0, 0.75, 1.5, 1.0 });
        var dimension = new ACadSharp.Entities.DimensionLinear
        {
            DefinitionPoint = new CSMath.XYZ(10, 2, 0), InsertionPoint = new CSMath.XYZ(5, 5, 0),
            Text = "%%c10", TextRotation = 0.5, TextMiddlePoint = new CSMath.XYZ(5, 6, 0),
        };
        var leader = new ACadSharp.Entities.Leader
        {
            ArrowHeadEnabled = true, PathType = ACadSharp.Entities.LeaderPathType.StraightLineSegments,
            TextHeight = 2.5, TextWidth = 10,
        };
        leader.Vertices.AddRange(new[] { new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(10, 10, 0), new CSMath.XYZ(20, 10, 0) });
        var definition = new ACadSharp.Objects.ImageDefinition("probe.png");
        var image = new ACadSharp.Entities.RasterImage(definition)
        {
            InsertPoint = new CSMath.XYZ(1, 2, 0), UVector = new CSMath.XYZ(3, 0, 0), VVector = new CSMath.XYZ(0, 2, 0),
            Size = new CSMath.XY(640, 480), Flags = ACadSharp.Entities.ImageDisplayFlags.ShowImage,
        };
        var doc = new ACadSharp.CadDocument();
        doc.ImageDefinitions.Add(definition);
        doc.Entities.Add(ellipse); doc.Entities.Add(spline); doc.Entities.Add(dimension);
        doc.Entities.Add(leader); doc.Entities.Add(image);
        var session = new DrawingSession("mem", doc);

        string baseline = SemanticSignature(session);
        void Changed(Action mutate, string field)
        {
            mutate();
            Assert.False(baseline == SemanticSignature(session), $"语义签名必须覆盖 {field}");
            baseline = SemanticSignature(session);
        }

        Changed(() => ellipse.RadiusRatio = 0.25, "Ellipse radiusRatio");
        Changed(() => spline.Weights[1] = 0.5, "Spline weight");
        Changed(() => dimension.Text = "%%c12", "Dimension text");
        Changed(() => leader.TextWidth = 12, "Leader textWidth");
        Changed(() => image.Brightness = 51, "RasterImage brightness");
    }

    [Fact]
    public void SemanticSignature_HatchSpline_CoversPlanarGeometryAndRationalWeights_IgnoresUnusedNonRationalWeights()
    {
        var spline = new ACadSharp.Entities.Hatch.BoundaryPath.Spline { Degree = 3, IsRational = false };
        spline.ControlPoints.AddRange(new[]
        {
            new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(10, 0, 0),
            new CSMath.XYZ(10, 10, 0), new CSMath.XYZ(0, 10, 0),
        });
        spline.FitPoints.AddRange(new[] { new CSMath.XY(0, 0), new CSMath.XY(10, 10) });
        spline.Knots.AddRange(new[] { 0.0, 0.0, 1.0, 1.0 });
        var hatch = new ACadSharp.Entities.Hatch();
        hatch.Paths.Add(new ACadSharp.Entities.Hatch.BoundaryPath(new[] { spline }));
        var doc = new ACadSharp.CadDocument();
        doc.Entities.Add(hatch);
        var session = new DrawingSession("mem", doc);

        string baseline = SemanticSignature(session);
        spline.ControlPoints[0] = new CSMath.XYZ(0, 0, 1);
        Assert.Equal(baseline, SemanticSignature(session)); // 非有理样条的 Z/权重不参与几何

        spline.ControlPoints[0] = new CSMath.XYZ(1, 0, 1);
        Assert.NotEqual(baseline, SemanticSignature(session)); // XY 路径几何必须覆盖

        spline.IsRational = true;
        string rational = SemanticSignature(session);
        spline.ControlPoints[0] = new CSMath.XYZ(1, 0, 2);
        Assert.NotEqual(rational, SemanticSignature(session)); // 有理样条权重必须覆盖
    }

    [Fact]
    public void SemanticSignature_OneUlpGeometryDriftIsIgnored_MeaningfulRelativeChangeIsDetected()
    {
        string path = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Line
            {
                StartPoint = new(0, 0, 0),
                EndPoint = new(10_000_000, 0, 0),
            }));
        try
        {
            var session = DrawingSession.Load(path);
            var line = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Line>());
            double original = line.EndPoint.X;
            Assert.Equal(10_000_000d, original);
            string baseline = SemanticSignature(session);

            double oneUlp = BitConverter.UInt64BitsToDouble(BitConverter.DoubleToUInt64Bits(original) + 1);
            Assert.NotEqual(original, oneUlp);
            line.EndPoint = new(oneUlp, line.EndPoint.Y, line.EndPoint.Z);
            Assert.Equal(baseline, SemanticSignature(session));

            double meaningful = original * (1 + 2e-9);
            Assert.True(Math.Abs(meaningful - original) / Math.Abs(original) > 1e-9);
            line.EndPoint = new(meaningful, line.EndPoint.Y, line.EndPoint.Z);
            Assert.NotEqual(baseline, SemanticSignature(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    [Fact]
    public void SemanticSignature_NearZeroAngleNoiseIsIgnored_MeaningfulAngleChangeIsDetected()
    {
        string path = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.TextEntity
            {
                InsertPoint = new(2, 9, 0), Value = "A", Height = 2, Rotation = 0,
            }));
        try
        {
            var session = DrawingSession.Load(path);
            var text = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.TextEntity>());
            string baseline = SemanticSignature(session);

            text.Rotation = 6.860966872765437e-24;
            Assert.Equal(baseline, SemanticSignature(session));

            text.Rotation = -6.860966872765437e-24;
            Assert.Equal(baseline, SemanticSignature(session));

            text.Rotation = 2 * Math.PI - 1e-13;
            Assert.Equal(baseline, SemanticSignature(session));

            text.Rotation = -1e-13;
            Assert.Equal(baseline, SemanticSignature(session));

            text.Rotation = 1e-6;
            Assert.NotEqual(baseline, SemanticSignature(session));

            text.Rotation = -1e-6;
            Assert.NotEqual(baseline, SemanticSignature(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    [Fact]
    public void SemanticSignature_WrappedAnglesAreEqual_AndMeaningfulAngleChangeIsDetected()
    {
        var arc = new ACadSharp.Entities.Arc
        {
            Center = new(20, 0, 0), Radius = 4,
            StartAngle = 6.40253501344,
            EndAngle = 0.119349706259 + 2 * Math.PI,
        };
        var doc = new ACadSharp.CadDocument();
        doc.Entities.Add(arc);
        var session = new DrawingSession("mem", doc);

        string baseline = SemanticSignature(session);
        arc.StartAngle -= 2 * Math.PI;
        arc.EndAngle -= 2 * Math.PI;
        Assert.Equal(baseline, SemanticSignature(session));

        arc.EndAngle += 1e-6;
        Assert.NotEqual(baseline, SemanticSignature(session));
    }

    /// <summary>切片 #4 Task 3：整圆弧 end=0 与 end=2π 在签名腿必须不同（取模不再吞差异）。</summary>
    [Fact]
    public void SemanticSignature_FullCircleArc_DistinguishesEndZeroFromTwoPi()
    {
        string pathZero = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Arc { Center = new(0, 0, 0), Radius = 5, StartAngle = 0, EndAngle = 0 }));
        string pathFull = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Arc { Center = new(0, 0, 0), Radius = 5, StartAngle = 0, EndAngle = 2 * Math.PI }));
        try
        {
            string zeroSig = SemanticSignature(DrawingSession.Load(pathZero));
            string fullSig = SemanticSignature(DrawingSession.Load(pathFull));
            Assert.NotEqual(zeroSig, fullSig);
        }
        finally
        {
            foreach (string p in new[] { pathZero, pathFull })
            {
                File.Delete(p);
                File.Delete(p + ".working.dxf");
            }
        }
    }

    /// <summary>切片 #4 Task 4（D4-3 合成兜底，证据等级=SyntheticFile）：
    /// 顶层 Spline 有理权重（非全 1）经 DxfWriter 落盘 → DxfReader 读回后签名全等；
    /// 权重变异必改签名。语料若含有理样条，由 SaveWorking_Reload_* 语料用例覆盖真实往返。</summary>
    [Fact]
    public void SemanticSignature_RationalSpline_FileRoundTrip_PreservesWeights()
    {
        var spline = new ACadSharp.Entities.Spline { Degree = 3, Flags = ACadSharp.Entities.SplineFlags.Rational };
        spline.ControlPoints.AddRange(new[] { new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(10, 0, 0), new CSMath.XYZ(10, 10, 0), new CSMath.XYZ(0, 10, 0) });
        spline.Knots.AddRange(new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0 });
        spline.Weights.AddRange(new[] { 1.0, 0.75, 1.5, 1.0 });
        string path = DxfFixture.CreateTempDxf(doc => doc.Entities.Add(spline));
        try
        {
            var session = DrawingSession.Load(path);
            string before = SemanticSignature(session);
            session.SaveWorking();
            session.Reload();
            var reread = Assert.Single(session.Doc.Entities.OfType<ACadSharp.Entities.Spline>());
            Assert.Equal(new[] { 1.0, 0.75, 1.5, 1.0 }, reread.Weights);
            Assert.Equal(before, SemanticSignature(session));

            string baseline = SemanticSignature(session);
            reread.Weights[1] = 0.5;
            Assert.NotEqual(baseline, SemanticSignature(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    /// <summary>切片 #4 Task 3：整圆标记对 DXF 往返不变（13 组实测形态；写出器归一化口径）。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 2 * Math.PI)]
    [InlineData(0, 2 * Math.PI - 1e-9)]
    [InlineData(0, 2 * Math.PI + 0.1)]
    [InlineData(0, 4 * Math.PI)]
    [InlineData(Math.PI, 3 * Math.PI)]
    [InlineData(1.0, 1.0 + 2 * Math.PI)]
    [InlineData(-Math.PI, Math.PI)]
    [InlineData(-0.5, 0.5)]
    [InlineData(0.2, 1.3)]
    [InlineData(2 * Math.PI, 4 * Math.PI)]
    [InlineData(2 * Math.PI, 2 * Math.PI)]
    [InlineData(0, 6.5)]
    public void SemanticSignature_ArcAngleForms_AreRoundTripInvariant(double start, double end)
    {
        string path = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Arc { Center = new(3, 4, 0), Radius = 2, StartAngle = start, EndAngle = end }));
        try
        {
            var session = DrawingSession.Load(path);
            string before = SemanticSignature(session);
            session.SaveWorking();
            session.Reload();
            Assert.Equal(before, SemanticSignature(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    [Fact]
    public void Diff_ReaderReturnsFalse_ClassifiesMissingNotWriterDropped()
    {
        var before = MissingLineRows();
        var diff = DxfRoundTripCorpusTests.Diff(before, new(), () => (false, null));

        string missing = Assert.Single(diff.Missing);
        Assert.Contains("在写出件=missing", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("writer未写出", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("unreadable", missing, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_ReaderThrows_ClassifiesUnreadableNotMissingOrWriterDropped()
    {
        var before = MissingLineRows();
        var diff = DxfRoundTripCorpusTests.Diff(before, new(),
            () => throw new IOException("injected reader failure"));

        string missing = Assert.Single(diff.Missing);
        Assert.Contains("在写出件=unreadable", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("在写出件=missing", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("writer未写出", missing, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0\nINSERT\n330\n48\n", false)]
    [InlineData("0\nLINE\n5\n48\n", false)]
    [InlineData("0\nINSERT\n5\n00048\n", true)]
    [InlineData("\n0\n\nINSERT\n\n5\n00048\n", true)]
    public void RecordInDxf_RequiresSameTypeCode0AndCode5Pair(string dxf, bool expected)
    {
        Assert.Equal(expected, DxfRoundTripCorpusTests.RecordInDxf(dxf.Split('\n'), "72", "INSERT"));
    }

    [Theory]
    [InlineData("LwPolyline", "LWPOLYLINE")]
    [InlineData("Polyline2D", "POLYLINE")]
    [InlineData("MText", "MTEXT")]
    [InlineData("TextEntity", "TEXT")]
    [InlineData("AttributeDefinition", "ATTDEF")]
    public void DxfRecordName_MapsEntityTypeToGroup0Keyword(string entityType, string expected)
    {
        Assert.Equal(expected, DxfRoundTripCorpusTests.DxfRecordName(entityType));
    }

    [Fact]
    public void Diff_UnmappedEntityType_ClassifiesWriterReaderUnknownNotWriterDropped()
    {
        var before = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["E|72"] = "E|72|Widget|0|ByLayer|1|2|3|4|5|6",
        };
        var diff = DxfRoundTripCorpusTests.Diff(before, new(), () => (true, "0\nLINE\n5\n48\n"));

        string missing = Assert.Single(diff.Missing);
        Assert.Contains("unmapped-type", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("writer未写出", missing, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> MissingLineRows() => new(StringComparer.Ordinal)
    {
        ["E|72"] = "E|72|Line|0|ByLayer|1|2|3|4|5|6",
    };

    /// <summary>全空间句柄→投影行映射（与 ComputeHash 投影同口径的键集：E/P/B 实体 + A 属性）。</summary>
    private static Dictionary<string, string> SpaceRows(DrawingSession session)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in session.Doc.Entities)
            map["E|" + e.Handle] = Proj("E", e);
        if (session.Doc.Layouts is not null)
            foreach (var layout in session.Doc.Layouts)
                if (layout.IsPaperSpace && layout.AssociatedBlock is not null)
                    foreach (var e in layout.AssociatedBlock.Entities)
                        map["P|" + layout.Name + "|" + e.Handle] = Proj("P|" + layout.Name, e);
        foreach (var block in session.Doc.BlockRecords)
            if (block.Layout is null && !DrawingSession.IsPlaceholderBlock(block))
                foreach (var e in block.Entities)
                    map["B|" + block.Name + "|" + e.Handle] = Proj("B|" + block.Name, e);
        // 插入属性（哈希收录于宿主 Insert 行内，此处独立成键以定型属性级丢失）
        foreach (var ins in AllInserts(session))
            foreach (var attr in ins.Attributes)
                map["A|" + attr.Handle] = $"A|{attr.Handle}|AttributeEntity|{attr.Layer?.Name ?? "0"}|{attr.Tag}|{attr.Value}";
        return map;
    }

    private static IEnumerable<ACadSharp.Entities.Insert> AllInserts(DrawingSession session)
    {
        foreach (var e in session.Doc.Entities.OfType<ACadSharp.Entities.Insert>()) yield return e;
        if (session.Doc.Layouts is not null)
            foreach (var layout in session.Doc.Layouts)
                if (layout.IsPaperSpace && layout.AssociatedBlock is not null)
                    foreach (var e in layout.AssociatedBlock.Entities.OfType<ACadSharp.Entities.Insert>()) yield return e;
        foreach (var block in session.Doc.BlockRecords)
            if (block.Layout is null && !DrawingSession.IsPlaceholderBlock(block))
                foreach (var e in block.Entities.OfType<ACadSharp.Entities.Insert>()) yield return e;
    }

    /// <summary>
    /// 独立语义签名：不复用 ComputeHash/ProjectEntity/SpaceRows。按空间与句柄建键，
    /// 公共字段 + 类型专属字段另行走查；数值用 G12（12 位有效数字，约 1e-12 相对精度）
    /// 吸收已定型的 1-ULP 文本往返噪声；所有 double 数值字段统一执行 |value|<1e-12 近零归零，
    /// 角度另按 DXF 存储语义以 2π 取模。钉测另要求约 2e-9 相对几何变化必改签名。
    /// </summary>
    private static List<(string Key, string Space, ACadSharp.Entities.Entity Entity)> SemanticEntries(DrawingSession session)
    {
        var rows = new List<(string Key, string Space, ACadSharp.Entities.Entity Entity)>();
        void Add(string space, ACadSharp.Entities.Entity entity) =>
            rows.Add(($"{space}|{entity.Handle}", space, entity));
        foreach (var e in session.Doc.Entities) Add("E", e);
        if (session.Doc.Layouts is not null)
            foreach (var layout in session.Doc.Layouts)
                if (layout.IsPaperSpace && layout.AssociatedBlock is not null)
                    foreach (var e in layout.AssociatedBlock.Entities) Add("P|" + layout.Name, e);
        foreach (var block in session.Doc.BlockRecords)
            if (block.Layout is null && !DrawingSession.IsPlaceholderBlock(block))
                foreach (var e in block.Entities) Add("B|" + block.Name, e);
        return rows;
    }

    internal static string SemanticSignature(DrawingSession session)
    {
        var rows = SemanticEntries(session);
        rows.Sort((a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (key, space, entity) in rows)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(key + "\t" + SemanticEntity(space, entity) + "\n"));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string SemanticEntity(string space, ACadSharp.Entities.Entity e)
    {
        var sb = new StringBuilder();
        sb.Append(FormattableString.Invariant(
            $"space={Field(space)};handle={e.Handle};type={e.GetType().Name};layer={Field(e.Layer?.Name ?? "0")};color={e.Color}"));
        sb.Append(FormattableString.Invariant(
            $";lineWeight={e.LineWeight};transparency={e.Transparency};invisible={e.IsInvisible}"));
        switch (e)
        {
            case ACadSharp.Entities.AttributeDefinition adef:
                sb.Append($";tag={Field(adef.Tag)};value={Field(adef.Value)};insert={Point(adef.InsertPoint)};" +
                    $"align={Point(adef.AlignmentPoint)};rotation={Angle(adef.Rotation)};height={Num(adef.Height)}");
                break;
            case ACadSharp.Entities.Line line:
                sb.Append($";start={Point(line.StartPoint)};end={Point(line.EndPoint)}");
                break;
            case ACadSharp.Entities.Arc arc:
                sb.Append($";center={Point(arc.Center)};radius={Num(arc.Radius)};startAngle={Angle(arc.StartAngle)};endAngle={Angle(arc.EndAngle)};fullCircle={ArcIsFullCircle(arc)}");
                break;
            case ACadSharp.Entities.Circle circle:
                sb.Append($";center={Point(circle.Center)};radius={Num(circle.Radius)}");
                break;
            case ACadSharp.Entities.LwPolyline lw:
                sb.Append($";closed={lw.IsClosed};elevation={Num(lw.Elevation)}");
                foreach (var v in lw.Vertices)
                    sb.Append($";vertex={Num(v.Location.X)},{Num(v.Location.Y)},{Num(lw.Elevation)};bulge={Num(v.Bulge)};startWidth={Num(v.StartWidth)};endWidth={Num(v.EndWidth)}");
                break;
            case ACadSharp.Entities.Polyline2D p2:
                sb.Append($";closed={p2.IsClosed};elevation={Num(p2.Elevation)}");
                foreach (var v in p2.Vertices)
                    sb.Append($";vertex={Point(v.Location)};bulge={Num(v.Bulge)};startWidth={Num(v.StartWidth)};endWidth={Num(v.EndWidth)}");
                break;
            case ACadSharp.Entities.Polyline3D p3:
                sb.Append($";closed={p3.IsClosed};elevation={Num(p3.Elevation)}");
                foreach (var v in p3.Vertices) sb.Append($";vertex={Point(v.Location)}");
                break;
            case ACadSharp.Entities.TextEntity text:
                sb.Append($";insert={Point(text.InsertPoint)};align={Point(text.AlignmentPoint)};rotation={Angle(text.Rotation)};" +
                    $"height={Num(text.Height)};value={Field(text.Value)}");
                break;
            case ACadSharp.Entities.MText mt:
                sb.Append($";insert={Point(mt.InsertPoint)};rotation={Angle(mt.Rotation)};height={Num(mt.Height)};value={Field(mt.Value)}");
                break;
            case ACadSharp.Entities.Insert insert:
                sb.Append($";block={Field(insert.Block is null || DrawingSession.IsPlaceholderBlock(insert.Block) ? null : insert.Block.Name)};" +
                    $"insert={Point(insert.InsertPoint)};rotation={Angle(insert.Rotation)};scale={Num(insert.XScale)},{Num(insert.YScale)},{Num(insert.ZScale)}");
                foreach (var attr in insert.Attributes.OrderBy(a => a.Tag, StringComparer.Ordinal))
                    sb.Append($";attr={Field(attr.Tag)},{Field(attr.Value)},{Point(attr.InsertPoint)},{Angle(attr.Rotation)},{Num(attr.Height)}," +
                        $"{Field(attr.Layer?.Name ?? "0")},{attr.Color},{attr.LineWeight},{attr.Transparency},{attr.IsInvisible}");
                break;
            case ACadSharp.Entities.Hatch hatch:
                sb.Append($";solid={hatch.IsSolid};paths={hatch.Paths.Count}");
                foreach (var path in hatch.Paths)
                {
                    sb.Append($";pathFlags={path.Flags};pathPolyline={path.IsPolyline};edges={path.Edges.Count}");
                    // 直接序列化可访问的边界边，避免 GetPoints 插值点数/退化边在往返后漂移。
                    foreach (var edge in path.Edges)
                    {
                        switch (edge)
                        {
                            case ACadSharp.Entities.Hatch.BoundaryPath.Line line:
                                sb.Append($";hline={PointXY(line.Start)},{PointXY(line.End)}");
                                break;
                            case ACadSharp.Entities.Hatch.BoundaryPath.Arc arc:
                                sb.Append($";harc={PointXY(arc.Center)},{Num(arc.Radius)},{Angle(arc.StartAngle)},{Angle(arc.EndAngle)},{arc.CounterClockWise},{arc.Type}");
                                break;
                            case ACadSharp.Entities.Hatch.BoundaryPath.Ellipse ellipse:
                                sb.Append($";hellipse={PointXY(ellipse.Center)},{PointXY(ellipse.MajorAxisEndPoint)},{Num(ellipse.RadiusRatio)}," +
                                    $"{Angle(ellipse.Rotation)},{Angle(ellipse.StartAngle)},{Angle(ellipse.EndAngle)},{ellipse.CounterClockWise},{ellipse.Type}");
                                break;
                            case ACadSharp.Entities.Hatch.BoundaryPath.Polyline poly:
                                sb.Append($";hpoly={poly.IsClosed},{poly.HasBulge}");
                                foreach (var vertex in poly.Vertices) sb.Append($";hp={Point(vertex)}");
                                foreach (double bulge in poly.Bulges) sb.Append($";hb={Num(bulge)}");
                                break;
                            case ACadSharp.Entities.Hatch.BoundaryPath.Spline spline:
                                sb.Append($";hspline={spline.Degree},{spline.IsRational},{spline.IsPeriodic}," +
                                    $"{PointXY(spline.StartTangent)},{PointXY(spline.EndTangent)}");
                                // Hatch 边界样条的 XYZ.Z 是权重而非高程；非有理样条该值不参与几何，
                                // DXF 写出会补默认权重 1。仅有理样条保留 Z/Weights，XY 始终严格覆盖。
                                foreach (var point in spline.ControlPoints)
                                    sb.Append($";hcp={Point(new CSMath.XYZ(point.X, point.Y, spline.IsRational ? point.Z : 0))}");
                                foreach (var point in spline.FitPoints) sb.Append($";hfp={PointXY(point)}");
                                foreach (double knot in spline.Knots) sb.Append($";hk={Num(knot)}");
                                foreach (double weight in spline.Weights) sb.Append($";hw={(spline.IsRational ? Num(weight) : "0")}");
                                break;
                            default:
                                sb.Append($";hedge={edge.Type}");
                                break;
                        }
                    }
                }
                break;
            // 切片 #4：五类专属签名（G12 容差口径不变；不可投影字段不入签名）。
            case ACadSharp.Entities.Ellipse ellipse:
                sb.Append($";center={Point(ellipse.Center)};major={Point(ellipse.MajorAxisEndPoint)};radiusRatio={Num(ellipse.RadiusRatio)};" +
                    $"startParameter={Angle(ellipse.StartParameter)};endParameter={Angle(ellipse.EndParameter)};fullEllipse={ellipse.IsFullEllipse};" +
                    $"normal={Point(ellipse.Normal)};thickness={Num(ellipse.Thickness)}");
                break;
            case ACadSharp.Entities.Spline spline:
                sb.Append($";degree={spline.Degree};flags={(int)spline.Flags};closed={spline.IsClosed};periodic={spline.IsPeriodic}");
                foreach (var cp in spline.ControlPoints) sb.Append($";cp={Point(cp)}");
                foreach (var fp in spline.FitPoints) sb.Append($";fp={Point(fp)}");
                foreach (double knot in spline.Knots) sb.Append($";knot={Num(knot)}");
                foreach (double weight in spline.Weights) sb.Append($";weight={Num(weight)}");
                break;
            case ACadSharp.Entities.Dimension dimension:
                // 剔字段（切片 #4 语料实测）：Text 空串/Null 区分往返不保真（写盘丢空组 1→读回 null），
                // 与哈希投影同口径归一（插值时空串≡null 坍缩）；非空文本内容仍全覆盖（钉测不放宽）。
                sb.Append($";definition={Point(dimension.DefinitionPoint)};insertion={Point(dimension.InsertionPoint)};" +
                    $"text={Field(string.IsNullOrEmpty(dimension.Text) ? null : dimension.Text)};textMiddle={Point(dimension.TextMiddlePoint)};textRotation={Angle(dimension.TextRotation)};" +
                    $"style={Field(dimension.Style?.Name)};flags={(int)dimension.Flags};version={dimension.Version}");
                break;
            case ACadSharp.Entities.Leader leader:
                sb.Append($";pathType={leader.PathType};creationType={leader.CreationType};arrowHead={leader.ArrowHeadEnabled};" +
                    $"hookDirection={leader.HookLineDirection};hasHookline={leader.HasHookline};" +
                    $"textHeight={Num(leader.TextHeight)};textWidth={Num(leader.TextWidth)}");
                foreach (var v in leader.Vertices) sb.Append($";vertex={Point(v)}");
                break;
            case ACadSharp.Entities.RasterImage image:
                sb.Append($";insert={Point(image.InsertPoint)};u={Point(image.UVector)};v={Point(image.VVector)};size={PointXY(image.Size)};" +
                    $"flags={(int)image.Flags};showImage={image.ShowImage};brightness={image.Brightness};" +
                    $"contrast={image.Contrast};fade={image.Fade};file={Field(image.Definition?.FileName)}");
                foreach (var v in image.ClipBoundaryVertices) sb.Append($";clip={PointXY(v)}");
                break;
            case ACadSharp.Entities.UnknownEntity unknown:
                sb.Append($";object={Field(unknown.ObjectName)};class={Field(unknown.DxfClass?.CppClassName)}");
                break;
            case ACadSharp.Entities.ProxyEntity proxy:
                sb.Append($";object={Field(proxy.ObjectName)};class={Field(proxy.DxfClass?.CppClassName)}");
                break;
        }
        return sb.ToString();
    }

    private static string Field(string? value) => (value?.Length ?? -1) + ":" + value;
    private static string Point(CSMath.XYZ p) => $"{Num(p.X)},{Num(p.Y)},{Num(p.Z)}";
    private static string PointXY(CSMath.XY p) => $"{Num(p.X)},{Num(p.Y)}";
    private static string Num(double value) => Math.Abs(value) < 1e-12
        ? "0"
        : value.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);

    private static string Angle(double value)
    {
        if (Math.Abs(value) < 1e-12) return "0";
        const double Tau = 2 * Math.PI;
        double normalized = ((value % Tau) + Tau) % Tau;
        return Math.Abs(normalized) < 1e-12 || Math.Abs(normalized - Tau) < 1e-12
            ? "0"
            : normalized.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>整圆弧判定（切片 #4）：按 DxfWriter 的角度归一口径先折算两端（负角 +2π；
    /// &gt;2π 减 2π 倍数；恰 2π 原样保留），再判 |end-start| ≈ 2π。该口径经 13 组形态实测
    /// 对 DXF 往返不变（0/2π 与 2π/0 判整圆；π/3π、1/1+2π、-π/π 判非整圆且往返后结论一致）。</summary>
    private static bool ArcIsFullCircle(ACadSharp.Entities.Arc arc)
    {
        const double Tau = 2 * Math.PI;
        double start = NormalizeLikeWriter(arc.StartAngle);
        double end = NormalizeLikeWriter(arc.EndAngle);
        return Math.Abs(Math.Abs(end - start) - Tau) < 1e-9;
    }

    private static double NormalizeLikeWriter(double angle)
    {
        const double Tau = 2 * Math.PI;
        if (angle < 0) angle += Tau;
        while (angle > Tau) angle -= Tau;
        return angle;
    }


    /// <summary>单实体深投影（字段集同 ComputeHash.ProjectEntity；刻意保留 "R" 以便观测原始 1-ULP 漂移——
    /// 哈希侧已改 F12 量化，本投影不参与哈希判定）。</summary>
    private static string Proj(string prefix, ACadSharp.Entities.Entity e)
    {
        var sb = new StringBuilder(FormattableString.Invariant(
            $"{prefix}|{e.Handle}|{e.GetType().Name}|{e.Layer?.Name ?? "0"}|{e.Color}"));
        switch (e)
        {
            case ACadSharp.Entities.AttributeDefinition adef:
                sb.Append(FormattableString.Invariant(
                    $"|ADEF|{adef.Tag}|{adef.Value}|{adef.Height:R}|{adef.Rotation:R}|{adef.InsertPoint.X:R}|{adef.InsertPoint.Y:R}"));
                break;
            case ACadSharp.Entities.Line line:
                sb.Append(FormattableString.Invariant(
                    $"|{line.StartPoint.X:R}|{line.StartPoint.Y:R}|{line.StartPoint.Z:R}|{line.EndPoint.X:R}|{line.EndPoint.Y:R}|{line.EndPoint.Z:R}"));
                break;
            case ACadSharp.Entities.TextEntity text:
                sb.Append(FormattableString.Invariant(
                    $"|{text.InsertPoint.X:R}|{text.InsertPoint.Y:R}|{text.InsertPoint.Z:R}|{text.Value}|{text.Height:R}"));
                break;
            case ACadSharp.Entities.MText mt:
                sb.Append(FormattableString.Invariant(
                    $"|{mt.InsertPoint.X:R}|{mt.InsertPoint.Y:R}|{mt.Value}|{mt.Height:R}"));
                break;
            case ACadSharp.Entities.LwPolyline lw:
                sb.Append(FormattableString.Invariant($"|{(lw.IsClosed ? 1 : 0)}"));
                foreach (var v in lw.Vertices)
                    sb.Append(FormattableString.Invariant($"|{v.Location.X:R},{v.Location.Y:R}"));
                break;
            case ACadSharp.Entities.Polyline2D p2:
                foreach (var v in p2.Vertices)
                    sb.Append(FormattableString.Invariant($"|{v.Location.X:R},{v.Location.Y:R},{v.Location.Z:R}"));
                break;
            case ACadSharp.Entities.Arc arc:
                sb.Append(FormattableString.Invariant(
                    $"|{arc.Center.X:R}|{arc.Center.Y:R}|{arc.Radius:R}|{arc.StartAngle:R}|{arc.EndAngle:R}"));
                break;
            case ACadSharp.Entities.Circle circle:
                sb.Append(FormattableString.Invariant($"|{circle.Center.X:R}|{circle.Center.Y:R}|{circle.Radius:R}"));
                break;
            case ACadSharp.Entities.Insert insert:
                sb.Append(FormattableString.Invariant(
                    $"|{insert.Block?.Name}|{insert.InsertPoint.X:R}|{insert.InsertPoint.Y:R}|{insert.InsertPoint.Z:R}|{insert.XScale:R}|{insert.YScale:R}|{insert.ZScale:R}|{insert.Rotation:R}"));
                foreach (var attr in insert.Attributes.OrderBy(a => a.Tag, StringComparer.Ordinal))
                    sb.Append(FormattableString.Invariant(
                        $"|A|{attr.Tag}|{attr.Value}|{attr.Layer?.Name ?? "0"}|{attr.InsertPoint.X:R},{attr.InsertPoint.Y:R}|{attr.Height:R}"));
                break;
            case ACadSharp.Entities.Hatch hatch:
                sb.Append(FormattableString.Invariant($"|{hatch.IsSolid}|{hatch.Paths.Count}"));
                break;
            case ACadSharp.Entities.UnknownEntity unknown:
                sb.Append(FormattableString.Invariant($"|{unknown.ObjectName}|{unknown.DxfClass?.CppClassName}"));
                break;
            case ACadSharp.Entities.ProxyEntity proxy:
                sb.Append(FormattableString.Invariant($"|{proxy.ObjectName}|{proxy.DxfClass?.CppClassName}"));
                break;
        }
        return sb.ToString();
    }

    internal sealed record DiffResult(
        List<string> Missing, List<string> Added, string HistogramDelta, int Changed, string FirstChanged);

    /// <summary>
    /// 句柄集合差：missing/added 带类型与所属空间；直方图按「类型@空间族」计 after−before 差；
    /// 共有键逐行比对得值漂移（A 类）；missing 实体逐一探测是否出现在写出 DXF（机制判据）。
    /// <paramref name="readWrittenDxf"/> 返回 false=写出件缺失，抛 IO/访问异常=不可读；
    /// 两者都不得标成「writer 未写出」。委托按调用注入，无静态 seam 需要复位。
    /// </summary>
    internal static DiffResult Diff(Dictionary<string, string> before, Dictionary<string, string> after,
        Func<(bool Readable, string? Text)> readWrittenDxf)
    {
        DxfReadState state;
        string? writtenDxf;
        try
        {
            (bool readable, writtenDxf) = readWrittenDxf();
            state = readable ? DxfReadState.Read : DxfReadState.Missing;
        }
        catch (IOException) { state = DxfReadState.Unreadable; writtenDxf = null; }
        catch (UnauthorizedAccessException) { state = DxfReadState.Unreadable; writtenDxf = null; }

        string[]? writtenLines = state == DxfReadState.Read && !string.IsNullOrEmpty(writtenDxf)
            ? writtenDxf.Split('\n') : null;
        var missing = before.Keys.Where(k => !after.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        var added = after.Keys.Where(k => !before.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();

        // 类型直方图差（空间族 E/P/B/A 归并，布局/块名不入桶——块改名噪声不掩盖真实增减）
        var hist = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (k, v) in before) AddHist(hist, k, v, -1);
        foreach (var (k, v) in after) AddHist(hist, k, v, +1);
        string histDelta = hist.Count == 0 ? "-" : string.Join(", ",
            hist.Where(kv => kv.Value != 0)
                .OrderBy(kv => -Math.Abs(kv.Value))
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + (kv.Value > 0 ? " +" : " ") + kv.Value));

        int changed = 0;
        string firstChanged = "-";
        foreach (var (k, v) in before)
        {
            if (after.TryGetValue(k, out string? w) && v != w)
            {
                changed++;
                if (firstChanged == "-") firstChanged = $"#{k}: {Tail(v)} → {Tail(w)}";
            }
        }

        var missingDesc = missing.Select(k =>
        {
            string type = TypeOf(before[k], k);
            string fam = Family(k);
            string handle = k.Split('|')[^1];
            string? recordType = DxfRecordName(type);
            string probe = fam == "A" ? "attr"
                : recordType is null ? "在写出件=unmapped-type(.NET/DXF类型名未知，writer/reader不可判)"
                : state switch
                {
                    DxfReadState.Read => RecordInDxf(writtenLines ?? Array.Empty<string>(), handle, recordType)
                        ? "在写出件=yes(reader丢)" : "在写出件=no(writer未写出)",
                    DxfReadState.Missing => "在写出件=missing(写出件不存在，writer/reader 不可判)",
                    _ => "在写出件=unreadable(读取失败，writer/reader 不可判)",
                };
            return $"{k} {type} [{probe}] 行={Tail(before[k])}";
        }).ToList();
        var addedDesc = added.Select(k => $"{k} {TypeOf(after[k], k)}").ToList();
        return new(missingDesc, addedDesc, histDelta == "" ? "-" : histDelta, changed, firstChanged);
    }

    private static void AddHist(Dictionary<string, int> hist, string key, string row, int delta)
    {
        string bucket = $"{TypeOf(row, key)}@{Family(key)}";
        hist[bucket] = hist.GetValueOrDefault(bucket) + delta;
    }

    private static string Family(string key) => key.Split('|')[0];

    /// <summary>从投影行取实体类型名：类型紧跟句柄段（E/A 行句柄在 index 1，P/B 行在 index 2——按句柄定位）。</summary>
    private static string TypeOf(string row, string key)
    {
        string handle = key.Split('|')[^1];
        string[] parts = row.Split('|');
        for (int i = 1; i < parts.Length - 1; i++)
            if (parts[i] == handle) return parts[i + 1];
        return "?";
    }

    private static string Tail(string row) => row.Length > 160 ? row[..160] + "…" : row;

    /// <summary>.NET 实体类型名 → DXF group-0 记录名；未映射时返回 null，禁止猜成「writer未写出」。</summary>
    internal static string? DxfRecordName(string entityType) => entityType switch
    {
        "AcTable" => "ACAD_TABLE",
        "Arc" => "ARC",
        "AttributeDefinition" => "ATTDEF",
        "AttributeEntity" => "ATTRIB",
        "BlockRecord" => "BLOCK",
        "Circle" => "CIRCLE",
        "Dimension" => "DIMENSION",
        "Ellipse" => "ELLIPSE",
        "Face3D" => "3DFACE",
        "Hatch" => "HATCH",
        "Image" => "IMAGE",
        "Insert" => "INSERT",
        "Leader" => "LEADER",
        "Line" => "LINE",
        "LwPolyline" => "LWPOLYLINE",
        "MText" => "MTEXT",
        "MLeader" => "MULTILEADER",
        "Point" => "POINT",
        "Polyline2D" => "POLYLINE",
        "Polyline3D" => "POLYLINE",
        "Spline" => "SPLINE",
        "TextEntity" => "TEXT",
        _ => null,
    };

    /// <summary>
    /// 类型限定记录探测：丢失实体是否作为**同类型记录**被写出（group-0 类型 + group-5 句柄）。
    /// 三个已知坑：①ACadSharp Handle.ToString() 十进制而 DXF 写十六进制（探针实证 72↔48）；
    /// ②存活实体句柄**跨往返保持不变**（非「重编」——共有句柄可按 E|handle 对齐即证），但丢失句柄的
    /// 十六进制值仍可能作为其他记录的所有者/硬指针（group 330/331/5）出现在 OBJECTS 节里，裸 group-5
    /// 匹配会命中这些同值指针行（首轮 design/16# 假阳性实证：hex 行前后是 331 硬指针链，非实体本身）。
    /// 必须按 `0 &lt;Type&gt; ... 5 &lt;hex&gt;` 记录内配对；
    /// ③配对必须强制 (code,value) 行奇偶锚定——否则某实体的值行恰为 "5"（如颜色=5）、
    /// 其后代码行恰为该 hex 时会被误判「在写出件=yes」，把 writer 丢失错怪成 reader 丢失。
    /// 从首个非空行锚定，代码行只认偶数位；内嵌空行先剔除，避免奇偶整体漂移；330 硬指针引用是代码 330 不是 5，天然排除。
    /// </summary>
    internal static bool RecordInDxf(string[] lines, string handleDecimal, string type)
    {
        if (lines.Length < 2 || !ulong.TryParse(handleDecimal, out ulong dec)) return false;
        string[] pairs = lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        if (pairs.Length < 2) return false;
        string hex = dec.ToString("X");
        string currentType = "";
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            string code = pairs[i];
            string value = pairs[i + 1];
            if (code == "0") currentType = value;
            else if (code == "5" && currentType.Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                string h = value.TrimStart('0');
                if (h.Length == 0) h = "0";
                if (h.Equals(hex, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    /// <summary>写出件读取三态：读成功 / 文件不存在 / 存在但 IO 不可读。</summary>
    private enum DxfReadState { Read, Missing, Unreadable }

    private static (bool Readable, string? Text) ReadWrittenDxf(DxfReadState state, string? text) => state switch
    {
        DxfReadState.Read => (true, text),
        DxfReadState.Missing => (false, null),
        _ => throw new IOException("working DXF unreadable"),
    };

    /// <summary>
    /// 三态读取 SaveWorking 落盘的 working DXF：<see cref="DxfReadState.Read"/> 携内容；
    /// 文件不存在 → <see cref="DxfReadState.Missing"/>；存在但读取抛 IOException（锁定/IO 故障）
    /// → <see cref="DxfReadState.Unreadable"/>。调用方必须区分后两者与「读到空内容」——
    /// 写出件不可判时不得据此断定 DxfWriter 静默丢弃（Task6 复审遗留 Minor 加固）。
    /// </summary>
    private static (DxfReadState State, string? Text) SafeRead(string path)
    {
        if (!File.Exists(path)) return (DxfReadState.Missing, null);
        try { return (DxfReadState.Read, File.ReadAllText(path)); }
        catch (IOException) { return (DxfReadState.Unreadable, null); }
        catch (UnauthorizedAccessException) { return (DxfReadState.Unreadable, null); }
    }

    private static string CopyToTemp(string source)
    {
        string dir = Path.Combine(Path.GetTempPath(), "corpus-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string copy = Path.Combine(dir, Path.GetFileName(source));
        File.Copy(source, copy);
        return copy;
    }

    private static void TryDeleteTree(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException ex) { Console.WriteLine($"WARN temp cleanup failed: {dir}: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>逐图结果表落盘（UTF-8，尽力而为）：报告素材；写盘失败不影响判定。</summary>
    private static void TryWriteTable(string content)
    {
        try
        {
            string outDir = Path.Combine(CorpusTestLocator.RepoRoot, "outputs", "perf-baseline", "generalization");
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "roundtrip-corpus.md"), content,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (IOException) { }
    }
}
