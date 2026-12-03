using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace SlabMath.Core;

public sealed class ResultGraph
{
    public const string CurrentSchemaVersion = "slabmath.result-graph.v1";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required string SpecId { get; init; }
    public required string SpecTitle { get; init; }
    public required string GeneratedAtUtc { get; init; }
    public required ExecutionReceipt Execution { get; init; }
    public required QuantizationAudit QuantizationAudit { get; init; }
    public required ResultSummary Summary { get; init; }
    public required List<ScenarioResult> TopScenarios { get; init; }
    public required List<ScenarioResult> ParetoFrontier { get; init; }
    public required List<WheelSensitivity> WheelSensitivities { get; init; }
    public required HeatmapSlice HeatmapSlice { get; init; }
}

public sealed class ExecutionReceipt
{
    public required string Backend { get; init; }
    public required string Device { get; init; }
    public required string Precision { get; init; }
    public required int ScenariosEvaluated { get; init; }
    public required long TotalCombinations { get; init; }
    public required string SamplingMode { get; init; }
    public required int FeatureColumns { get; init; }
    public required int RuleCount { get; init; }
    public required long EvaluatedCells { get; init; }
    public required double StampMs { get; init; }
    public required double ComputeMs { get; init; }
    public required double ProjectMs { get; init; }
    public required double CellsPerSecond { get; init; }
    public required long SlabBytes { get; init; }
    public required long Fp64BaselineBytes { get; init; }
    public required double MemoryCompressionRatio { get; init; }
    public required string ReceiptSha256 { get; init; }
}

public sealed class ResultSummary
{
    public required int TotalEvaluated { get; init; }
    public required int FeasibleCount { get; init; }
    public required int InfeasibleCount { get; init; }
    public required double FeasiblePct { get; init; }
    public required List<string> PrimaryObjectives { get; init; }
    public int? BestRowIndex { get; init; }
    public double? BestPrimaryScore { get; init; }
    public required int ParetoCount { get; init; }
    public required List<RuleSummaryStat> RuleStats { get; init; }
}

public sealed class RuleSummaryStat
{
    public required string RuleId { get; init; }
    public required string Label { get; init; }
    public required string Unit { get; init; }
    public required string Goal { get; init; }
    public required double Min { get; init; }
    public required double Max { get; init; }
    public required double Mean { get; init; }
    public double? FeasibleMin { get; init; }
    public double? FeasibleMax { get; init; }
    public double? FeasibleMean { get; init; }
}

public sealed class ScenarioResult
{
    public required int Rank { get; init; }
    public required int RowIndex { get; init; }
    public required long ComboIndex { get; init; }
    public required bool Feasible { get; init; }
    public required double PrimaryScore { get; init; }
    public required double SecondaryScore { get; init; }
    public required Dictionary<string, string> WheelValues { get; init; }
    public required Dictionary<string, string> WheelLabels { get; init; }
    public required Dictionary<string, double> Scores { get; init; }
}

public sealed class WheelSensitivity
{
    public required string WheelId { get; init; }
    public required string WheelLabel { get; init; }
    public required string Kind { get; init; }
    public required string ObjectiveId { get; init; }
    public required double ImpactRange { get; init; }
    public required double ImpactSharePct { get; init; }
    public required string BestOption { get; init; }
    public required string WorstOption { get; init; }
    public required List<WheelOptionImpact> Breakdown { get; init; }
}

public sealed class WheelOptionImpact
{
    public required string Value { get; init; }
    public required string Label { get; init; }
    public required int Count { get; init; }
    public required int FeasibleCount { get; init; }
    public required double MeanScore { get; init; }
    public required double BestScore { get; init; }
    public required double MinScore { get; init; }
    public required double MaxScore { get; init; }
}

public sealed class HeatmapSlice
{
    public required string XWheelId { get; init; }
    public required string XWheelLabel { get; init; }
    public required string YWheelId { get; init; }
    public required string YWheelLabel { get; init; }
    public required string ObjectiveId { get; init; }
    public required string ObjectiveLabel { get; init; }
    public required List<string> XLabels { get; init; }
    public required List<string> YLabels { get; init; }
    public required List<List<double>> Values { get; init; }
    public required List<List<int>> FeasibleCounts { get; init; }
}

public static class ResultGraphProjector
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static ResultGraph Project(
        StampSpec spec,
        StampedScenarioGrid grid,
        SlabPack pack,
        SlabComputeResult compute,
        QuantizationAudit audit,
        int topK = 25)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(compute);
        ArgumentNullException.ThrowIfNull(audit);

        var sw = Stopwatch.StartNew();

        int n = grid.RowCount;
        int m = grid.RuleCount;
        int wCount = grid.Wheels.Length;
        double[] scores = compute.Scores;

        var ruleIndexMap = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < m; i++) ruleIndexMap[spec.Rules[i].Id] = i;

        int obj0Idx = ruleIndexMap[spec.PrimaryObjectives[0]];
        int obj1Idx = ruleIndexMap[spec.PrimaryObjectives[1]];
        double dir0 = string.Equals(spec.Rules[obj0Idx].Goal, "minimize", StringComparison.Ordinal) ? -1.0 : 1.0;
        double dir1 = string.Equals(spec.Rules[obj1Idx].Goal, "minimize", StringComparison.Ordinal) ? -1.0 : 1.0;

        // 1. Constraint feasibility evaluation & per-rule summary statistics
        var feasibleFlags = new bool[n];
        var feasibleRows = new List<int>(n);

        var ruleMin = new double[m];
        var ruleMax = new double[m];
        var ruleSum = new double[m];
        var feasMin = new double[m];
        var feasMax = new double[m];
        var feasSum = new double[m];
        Array.Fill(ruleMin, double.PositiveInfinity);
        Array.Fill(ruleMax, double.NegativeInfinity);
        Array.Fill(feasMin, double.PositiveInfinity);
        Array.Fill(feasMax, double.NegativeInfinity);

        var minConstraints = new double?[m];
        var maxConstraints = new double?[m];
        for (int rule = 0; rule < m; rule++)
        {
            minConstraints[rule] = spec.Rules[rule].Constraint?.Min;
            maxConstraints[rule] = spec.Rules[rule].Constraint?.Max;
        }

        for (int r = 0; r < n; r++)
        {
            int rowOff = r * m;
            bool ok = true;
            for (int rule = 0; rule < m; rule++)
            {
                double val = scores[rowOff + rule];
                if (val < ruleMin[rule]) ruleMin[rule] = val;
                if (val > ruleMax[rule]) ruleMax[rule] = val;
                ruleSum[rule] += val;

                const double eps = 1e-9;
                if (minConstraints[rule] is double cMin && val < cMin - eps) ok = false;
                if (maxConstraints[rule] is double cMax && val > cMax + eps) ok = false;
            }

            feasibleFlags[r] = ok;
            if (ok)
            {
                feasibleRows.Add(r);
                for (int rule = 0; rule < m; rule++)
                {
                    double val = scores[rowOff + rule];
                    if (val < feasMin[rule]) feasMin[rule] = val;
                    if (val > feasMax[rule]) feasMax[rule] = val;
                    feasSum[rule] += val;
                }
            }
        }

        int feasibleCount = feasibleRows.Count;
        var candidateRows = feasibleCount > 0 ? feasibleRows : Enumerable.Range(0, n).ToList();

        // 2. Sort candidates by primary objective (dir0 * score0 desc, dir1 * score1 desc, rowIndex asc)
        candidateRows.Sort((a, b) =>
        {
            double a0 = dir0 * scores[a * m + obj0Idx];
            double b0 = dir0 * scores[b * m + obj0Idx];
            int cmp0 = b0.CompareTo(a0);
            if (cmp0 != 0) return cmp0;

            double a1 = dir1 * scores[a * m + obj1Idx];
            double b1 = dir1 * scores[b * m + obj1Idx];
            int cmp1 = b1.CompareTo(a1);
            if (cmp1 != 0) return cmp1;

            return a.CompareTo(b);
        });

        int takeTop = Math.Min(Math.Max(1, topK), candidateRows.Count);
        var topScenarios = new List<ScenarioResult>(takeTop);
        for (int i = 0; i < takeTop; i++)
        {
            topScenarios.Add(BuildScenarioResult(
                rank: i + 1,
                rowIndex: candidateRows[i],
                grid: grid,
                scores: scores,
                feasible: feasibleFlags[candidateRows[i]],
                obj0Idx: obj0Idx,
                obj1Idx: obj1Idx));
        }

        // 3. Exact 2D Pareto Frontier (candidateRows is already sorted by d0 desc, d1 desc, row asc!)
        var paretoIndices = new List<int>();
        double bestD1 = double.NegativeInfinity;
        foreach (int r in candidateRows)
        {
            double d1 = dir1 * scores[r * m + obj1Idx];
            if (d1 > bestD1 + 1e-12)
            {
                paretoIndices.Add(r);
                bestD1 = d1;
            }
        }

        var paretoFrontier = new List<ScenarioResult>(paretoIndices.Count);
        for (int i = 0; i < paretoIndices.Count; i++)
        {
            paretoFrontier.Add(BuildScenarioResult(
                rank: i + 1,
                rowIndex: paretoIndices[i],
                grid: grid,
                scores: scores,
                feasible: feasibleFlags[paretoIndices[i]],
                obj0Idx: obj0Idx,
                obj1Idx: obj1Idx));
        }

        // 4. Wheel Sensitivity Breakdown (marginal impact on primary objective 0)
        var rawSensitivities = new List<(int WheelIdx, WheelSensitivity Item)>(wCount);
        double totalImpactRange = 0.0;

        for (int w = 0; w < wCount; w++)
        {
            var ew = grid.Wheels[w];
            int optCount = ew.OptionCount;
            var counts = new int[optCount];
            var feasCounts = new int[optCount];
            var sumScores = new double[optCount];
            var minScores = new double[optCount];
            var maxScores = new double[optCount];
            var bestScores = new double[optCount];
            Array.Fill(minScores, double.PositiveInfinity);
            Array.Fill(maxScores, double.NegativeInfinity);
            Array.Fill(bestScores, dir0 > 0 ? double.NegativeInfinity : double.PositiveInfinity);

            for (int r = 0; r < n; r++)
            {
                int optIdx = grid.WheelIndices[r * wCount + w];
                double val = scores[r * m + obj0Idx];
                counts[optIdx]++;
                if (feasibleFlags[r]) feasCounts[optIdx]++;
                sumScores[optIdx] += val;
                if (val < minScores[optIdx]) minScores[optIdx] = val;
                if (val > maxScores[optIdx]) maxScores[optIdx] = val;
                if (dir0 * val > dir0 * bestScores[optIdx]) bestScores[optIdx] = val;
            }

            var breakdown = new List<WheelOptionImpact>(optCount);
            double minMean = double.PositiveInfinity;
            double maxMean = double.NegativeInfinity;
            string bestOptLabel = ew.Steps[0].Label;
            string worstOptLabel = ew.Steps[0].Label;
            double bestDirMean = double.NegativeInfinity;
            double worstDirMean = double.PositiveInfinity;

            for (int optIdx = 0; optIdx < optCount; optIdx++)
            {
                double mean = counts[optIdx] > 0 ? sumScores[optIdx] / counts[optIdx] : 0.0;
                if (mean < minMean) minMean = mean;
                if (mean > maxMean) maxMean = mean;

                double dirMean = dir0 * mean;
                if (dirMean > bestDirMean)
                {
                    bestDirMean = dirMean;
                    bestOptLabel = ew.Steps[optIdx].Label;
                }
                if (dirMean < worstDirMean)
                {
                    worstDirMean = dirMean;
                    worstOptLabel = ew.Steps[optIdx].Label;
                }

                breakdown.Add(new WheelOptionImpact
                {
                    Value = ew.Steps[optIdx].Value,
                    Label = ew.Steps[optIdx].Label,
                    Count = counts[optIdx],
                    FeasibleCount = feasCounts[optIdx],
                    MeanScore = mean,
                    BestScore = counts[optIdx] > 0 ? bestScores[optIdx] : 0.0,
                    MinScore = counts[optIdx] > 0 ? minScores[optIdx] : 0.0,
                    MaxScore = counts[optIdx] > 0 ? maxScores[optIdx] : 0.0
                });
            }

            double impactRange = optCount > 0 ? maxMean - minMean : 0.0;
            totalImpactRange += impactRange;

            rawSensitivities.Add((w, new WheelSensitivity
            {
                WheelId = ew.Spec.Id,
                WheelLabel = ew.Spec.Label,
                Kind = ew.Spec.Kind,
                ObjectiveId = spec.Rules[obj0Idx].Id,
                ImpactRange = impactRange,
                ImpactSharePct = 0.0,
                BestOption = bestOptLabel,
                WorstOption = worstOptLabel,
                Breakdown = breakdown
            }));
        }

        rawSensitivities.Sort((a, b) =>
        {
            int cmp = b.Item.ImpactRange.CompareTo(a.Item.ImpactRange);
            return cmp != 0 ? cmp : a.WheelIdx.CompareTo(b.WheelIdx);
        });

        var wheelSensitivities = new List<WheelSensitivity>(wCount);
        foreach (var (_, item) in rawSensitivities)
        {
            double share = totalImpactRange > 1e-12
                ? (item.ImpactRange / totalImpactRange) * 100.0
                : (wCount > 0 ? 100.0 / wCount : 0.0);

            wheelSensitivities.Add(new WheelSensitivity
            {
                WheelId = item.WheelId,
                WheelLabel = item.WheelLabel,
                Kind = item.Kind,
                ObjectiveId = item.ObjectiveId,
                ImpactRange = item.ImpactRange,
                ImpactSharePct = share,
                BestOption = item.BestOption,
                WorstOption = item.WorstOption,
                Breakdown = item.Breakdown
            });
        }

        // 5. 2D Heatmap Slice on top-2 highest-impact wheels
        int yWheelIdx = rawSensitivities[0].WheelIdx;
        int xWheelIdx = rawSensitivities.Count > 1 ? rawSensitivities[1].WheelIdx : yWheelIdx;
        var yWheel = grid.Wheels[yWheelIdx];
        var xWheel = grid.Wheels[xWheelIdx];
        int yLen = yWheel.OptionCount;
        int xLen = xWheel.OptionCount;

        var cellAllSum = new double[yLen, xLen];
        var cellAllCnt = new int[yLen, xLen];
        var cellFeasSum = new double[yLen, xLen];
        var cellFeasCnt = new int[yLen, xLen];

        for (int r = 0; r < n; r++)
        {
            int yi = grid.WheelIndices[r * wCount + yWheelIdx];
            int xi = grid.WheelIndices[r * wCount + xWheelIdx];
            double val = scores[r * m + obj0Idx];
            cellAllSum[yi, xi] += val;
            cellAllCnt[yi, xi]++;
            if (feasibleFlags[r])
            {
                cellFeasSum[yi, xi] += val;
                cellFeasCnt[yi, xi]++;
            }
        }

        var heatValues = new List<List<double>>(yLen);
        var heatFeasCounts = new List<List<int>>(yLen);
        for (int yi = 0; yi < yLen; yi++)
        {
            var vRow = new List<double>(xLen);
            var fRow = new List<int>(xLen);
            for (int xi = 0; xi < xLen; xi++)
            {
                double cellVal = cellFeasCnt[yi, xi] > 0
                    ? cellFeasSum[yi, xi] / cellFeasCnt[yi, xi]
                    : (cellAllCnt[yi, xi] > 0 ? cellAllSum[yi, xi] / cellAllCnt[yi, xi] : 0.0);
                vRow.Add(cellVal);
                fRow.Add(cellFeasCnt[yi, xi]);
            }
            heatValues.Add(vRow);
            heatFeasCounts.Add(fRow);
        }

        var heatmap = new HeatmapSlice
        {
            XWheelId = xWheel.Spec.Id,
            XWheelLabel = xWheel.Spec.Label,
            YWheelId = yWheel.Spec.Id,
            YWheelLabel = yWheel.Spec.Label,
            ObjectiveId = spec.Rules[obj0Idx].Id,
            ObjectiveLabel = spec.Rules[obj0Idx].Label,
            XLabels = xWheel.Steps.Select(s => s.Label).ToList(),
            YLabels = yWheel.Steps.Select(s => s.Label).ToList(),
            Values = heatValues,
            FeasibleCounts = heatFeasCounts
        };

        // 6. Rule summary stats
        var ruleStats = new List<RuleSummaryStat>(m);
        for (int rule = 0; rule < m; rule++)
        {
            var rSpec = spec.Rules[rule];
            ruleStats.Add(new RuleSummaryStat
            {
                RuleId = rSpec.Id,
                Label = rSpec.Label,
                Unit = rSpec.Unit,
                Goal = rSpec.Goal,
                Min = n > 0 ? ruleMin[rule] : 0.0,
                Max = n > 0 ? ruleMax[rule] : 0.0,
                Mean = n > 0 ? ruleSum[rule] / n : 0.0,
                FeasibleMin = feasibleCount > 0 ? feasMin[rule] : null,
                FeasibleMax = feasibleCount > 0 ? feasMax[rule] : null,
                FeasibleMean = feasibleCount > 0 ? feasSum[rule] / feasibleCount : null
            });
        }

        string receiptSha = ComputeReceiptSha256(spec.Id, pack.Precision, n, grid.FeatureCount, m, scores);
        sw.Stop();

        long evaluatedCells = (long)n * m;
        double computeSec = Math.Max(compute.ComputeMs / 1000.0, 1e-9);
        long slabBytes = pack.TotalBinaryBytes > 0 ? pack.TotalBinaryBytes : pack.Fp64BaselineBytes;
        long fp64Bytes = pack.Fp64BaselineBytes;
        double compressionRatio = slabBytes > 0 ? (double)fp64Bytes / slabBytes : 1.0;

        var execution = new ExecutionReceipt
        {
            Backend = compute.Backend,
            Device = compute.Device,
            Precision = pack.Precision.ToWireString(),
            ScenariosEvaluated = n,
            TotalCombinations = grid.TotalCombinations,
            SamplingMode = grid.SamplingMode,
            FeatureColumns = grid.FeatureCount,
            RuleCount = m,
            EvaluatedCells = evaluatedCells,
            StampMs = grid.StampMs,
            ComputeMs = compute.ComputeMs,
            ProjectMs = sw.Elapsed.TotalMilliseconds,
            CellsPerSecond = evaluatedCells / computeSec,
            SlabBytes = slabBytes,
            Fp64BaselineBytes = fp64Bytes,
            MemoryCompressionRatio = compressionRatio,
            ReceiptSha256 = receiptSha
        };

        var summary = new ResultSummary
        {
            TotalEvaluated = n,
            FeasibleCount = feasibleCount,
            InfeasibleCount = n - feasibleCount,
            FeasiblePct = n > 0 ? (double)feasibleCount / n * 100.0 : 0.0,
            PrimaryObjectives = [.. spec.PrimaryObjectives],
            BestRowIndex = topScenarios.Count > 0 ? topScenarios[0].RowIndex : null,
            BestPrimaryScore = topScenarios.Count > 0 ? topScenarios[0].PrimaryScore : null,
            ParetoCount = paretoFrontier.Count,
            RuleStats = ruleStats
        };

        return new ResultGraph
        {
            SchemaVersion = ResultGraph.CurrentSchemaVersion,
            SpecId = spec.Id,
            SpecTitle = spec.Title,
            GeneratedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Execution = execution,
            QuantizationAudit = audit,
            Summary = summary,
            TopScenarios = topScenarios,
            ParetoFrontier = paretoFrontier,
            WheelSensitivities = wheelSensitivities,
            HeatmapSlice = heatmap
        };
    }

    public static string ComputeReceiptSha256(
        string specId,
        SlabPrecision precision,
        int n,
        int k,
        int m,
        double[] scores)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hasher.AppendData(Encoding.UTF8.GetBytes($"{specId}|{precision.ToWireString()}|{n}|{k}|{m}|"));

        byte[] chunk = new byte[4096];
        int pos = 0;
        for (int i = 0; i < scores.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(pos, 8), scores[i]);
            pos += 8;
            if (pos == chunk.Length)
            {
                hasher.AppendData(chunk);
                pos = 0;
            }
        }
        if (pos > 0)
        {
            hasher.AppendData(chunk.AsSpan(0, pos));
        }

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    public static string ToJson(ResultGraph graph, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return JsonSerializer.Serialize(graph, indented ? JsonOptions : CompactJsonOptions);
    }

    public static void SaveJson(string path, ResultGraph graph, bool indented = true)
    {
        StampSpec.EnsureParentDirectory(path);
        File.WriteAllText(path, ToJson(graph, indented));
    }

    public static string ToXml(ResultGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var e = graph.Execution;
        var q = graph.QuantizationAudit;
        var s = graph.Summary;

        var root = new XElement("ResultGraph",
            new XAttribute("schemaVersion", graph.SchemaVersion),
            new XAttribute("specId", graph.SpecId),
            new XAttribute("specTitle", graph.SpecTitle),
            new XAttribute("generatedAtUtc", graph.GeneratedAtUtc),
            new XElement("Execution",
                new XAttribute("backend", e.Backend),
                new XAttribute("device", e.Device),
                new XAttribute("precision", e.Precision),
                new XAttribute("scenariosEvaluated", e.ScenariosEvaluated),
                new XAttribute("totalCombinations", e.TotalCombinations),
                new XAttribute("samplingMode", e.SamplingMode),
                new XAttribute("featureColumns", e.FeatureColumns),
                new XAttribute("ruleCount", e.RuleCount),
                new XAttribute("evaluatedCells", e.EvaluatedCells),
                new XAttribute("stampMs", Fmt(e.StampMs)),
                new XAttribute("computeMs", Fmt(e.ComputeMs)),
                new XAttribute("projectMs", Fmt(e.ProjectMs)),
                new XAttribute("cellsPerSecond", Fmt(e.CellsPerSecond)),
                new XAttribute("slabBytes", e.SlabBytes),
                new XAttribute("fp64BaselineBytes", e.Fp64BaselineBytes),
                new XAttribute("memoryCompressionRatio", Fmt(e.MemoryCompressionRatio)),
                new XAttribute("receiptSha256", e.ReceiptSha256)),
            new XElement("QuantizationAudit",
                new XAttribute("precision", q.Precision),
                new XAttribute("primaryObjectiveId", q.PrimaryObjectiveId),
                new XAttribute("maxAbsError", Fmt(q.MaxAbsError)),
                new XAttribute("rmse", Fmt(q.Rmse)),
                new XAttribute("normalizedMaePct", Fmt(q.NormalizedMaePct)),
                new XAttribute("top10Overlap", Fmt(q.Top10Overlap)),
                new XAttribute("spearmanApprox", Fmt(q.SpearmanApprox)),
                q.PerRule.Select(r => new XElement("RuleAudit",
                    new XAttribute("ruleId", r.RuleId),
                    new XAttribute("maxAbsError", Fmt(r.MaxAbsError)),
                    new XAttribute("rmse", Fmt(r.Rmse)),
                    new XAttribute("normalizedMaePct", Fmt(r.NormalizedMaePct)),
                    new XAttribute("top10Overlap", Fmt(r.Top10Overlap)),
                    new XAttribute("spearmanApprox", Fmt(r.SpearmanApprox))))),
            new XElement("Summary",
                new XAttribute("totalEvaluated", s.TotalEvaluated),
                new XAttribute("feasibleCount", s.FeasibleCount),
                new XAttribute("infeasibleCount", s.InfeasibleCount),
                new XAttribute("feasiblePct", Fmt(s.FeasiblePct)),
                new XAttribute("paretoCount", s.ParetoCount),
                s.RuleStats.Select(rs => new XElement("RuleStat",
                    new XAttribute("ruleId", rs.RuleId),
                    new XAttribute("label", rs.Label),
                    new XAttribute("unit", rs.Unit),
                    new XAttribute("goal", rs.Goal),
                    new XAttribute("min", Fmt(rs.Min)),
                    new XAttribute("max", Fmt(rs.Max)),
                    new XAttribute("mean", Fmt(rs.Mean))))),
            new XElement("TopScenarios", graph.TopScenarios.Select(BuildScenarioElement)),
            new XElement("ParetoFrontier", graph.ParetoFrontier.Select(BuildScenarioElement)),
            new XElement("WheelSensitivities",
                graph.WheelSensitivities.Select(ws => new XElement("WheelSensitivity",
                    new XAttribute("wheelId", ws.WheelId),
                    new XAttribute("wheelLabel", ws.WheelLabel),
                    new XAttribute("kind", ws.Kind),
                    new XAttribute("objectiveId", ws.ObjectiveId),
                    new XAttribute("impactRange", Fmt(ws.ImpactRange)),
                    new XAttribute("impactSharePct", Fmt(ws.ImpactSharePct)),
                    new XAttribute("bestOption", ws.BestOption),
                    new XAttribute("worstOption", ws.WorstOption),
                    ws.Breakdown.Select(b => new XElement("OptionImpact",
                        new XAttribute("value", b.Value),
                        new XAttribute("label", b.Label),
                        new XAttribute("count", b.Count),
                        new XAttribute("feasibleCount", b.FeasibleCount),
                        new XAttribute("meanScore", Fmt(b.MeanScore)),
                        new XAttribute("bestScore", Fmt(b.BestScore)),
                        new XAttribute("minScore", Fmt(b.MinScore)),
                        new XAttribute("maxScore", Fmt(b.MaxScore))))))),
            new XElement("HeatmapSlice",
                new XAttribute("xWheelId", graph.HeatmapSlice.XWheelId),
                new XAttribute("yWheelId", graph.HeatmapSlice.YWheelId),
                new XAttribute("objectiveId", graph.HeatmapSlice.ObjectiveId),
                graph.HeatmapSlice.YLabels.Select((yl, yi) => new XElement("Row",
                    new XAttribute("label", yl),
                    graph.HeatmapSlice.XLabels.Select((xl, xi) => new XElement("Cell",
                        new XAttribute("x", xl),
                        new XAttribute("value", Fmt(graph.HeatmapSlice.Values[yi][xi])),
                        new XAttribute("feasibleCount", graph.HeatmapSlice.FeasibleCounts[yi][xi]))))))
        );

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        using var sw = new Utf8StringWriter();
        doc.Save(sw, SaveOptions.None);
        return sw.ToString();
    }

    public static void SaveXml(string path, ResultGraph graph)
    {
        StampSpec.EnsureParentDirectory(path);
        File.WriteAllText(path, ToXml(graph));
    }

    public static string ToCsv(ResultGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var sb = new StringBuilder();
        if (graph.TopScenarios.Count == 0)
        {
            return "rank,rowIndex,comboIndex,feasible\n";
        }

        var first = graph.TopScenarios[0];
        var wheelKeys = first.WheelValues.Keys.ToList();
        var ruleKeys = first.Scores.Keys.ToList();

        var headers = new List<string> { "rank", "rowIndex", "comboIndex", "feasible" };
        headers.AddRange(wheelKeys);
        headers.AddRange(ruleKeys);
        sb.AppendLine(string.Join(",", headers.Select(EscapeCsv)));

        foreach (var sc in graph.TopScenarios)
        {
            var cols = new List<string>(headers.Count)
            {
                sc.Rank.ToString(CultureInfo.InvariantCulture),
                sc.RowIndex.ToString(CultureInfo.InvariantCulture),
                sc.ComboIndex.ToString(CultureInfo.InvariantCulture),
                sc.Feasible ? "true" : "false"
            };
            foreach (var wk in wheelKeys)
            {
                cols.Add(sc.WheelLabels.TryGetValue(wk, out var lbl) ? lbl : sc.WheelValues[wk]);
            }
            foreach (var rk in ruleKeys)
            {
                cols.Add(sc.Scores[rk].ToString("F4", CultureInfo.InvariantCulture));
            }
            sb.AppendLine(string.Join(",", cols.Select(EscapeCsv)));
        }

        return sb.ToString();
    }

    public static void SaveCsv(string path, ResultGraph graph)
    {
        StampSpec.EnsureParentDirectory(path);
        File.WriteAllText(path, ToCsv(graph));
    }

    private static ScenarioResult BuildScenarioResult(
        int rank,
        int rowIndex,
        StampedScenarioGrid grid,
        double[] scores,
        bool feasible,
        int obj0Idx,
        int obj1Idx)
    {
        int wCount = grid.Wheels.Length;
        int m = grid.RuleCount;

        var wheelVals = new Dictionary<string, string>(wCount, StringComparer.Ordinal);
        var wheelLbls = new Dictionary<string, string>(wCount, StringComparer.Ordinal);
        for (int w = 0; w < wCount; w++)
        {
            int optIdx = grid.WheelIndices[rowIndex * wCount + w];
            var step = grid.Wheels[w].Steps[optIdx];
            wheelVals[grid.Wheels[w].Spec.Id] = step.Value;
            wheelLbls[grid.Wheels[w].Spec.Id] = step.Label;
        }

        var ruleScores = new Dictionary<string, double>(m, StringComparer.Ordinal);
        int rowOff = rowIndex * m;
        for (int rule = 0; rule < m; rule++)
        {
            ruleScores[grid.RuleIds[rule]] = scores[rowOff + rule];
        }

        return new ScenarioResult
        {
            Rank = rank,
            RowIndex = rowIndex,
            ComboIndex = grid.ComboIndices[rowIndex],
            Feasible = feasible,
            PrimaryScore = scores[rowOff + obj0Idx],
            SecondaryScore = scores[rowOff + obj1Idx],
            WheelValues = wheelVals,
            WheelLabels = wheelLbls,
            Scores = ruleScores
        };
    }

    private static XElement BuildScenarioElement(ScenarioResult sc) =>
        new("Scenario",
            new XAttribute("rank", sc.Rank),
            new XAttribute("rowIndex", sc.RowIndex),
            new XAttribute("comboIndex", sc.ComboIndex),
            new XAttribute("feasible", sc.Feasible ? "true" : "false"),
            new XAttribute("primaryScore", Fmt(sc.PrimaryScore)),
            new XAttribute("secondaryScore", Fmt(sc.SecondaryScore)),
            new XElement("Wheels",
                sc.WheelValues.Select(kv => new XElement("WheelValue",
                    new XAttribute("id", kv.Key),
                    new XAttribute("value", kv.Value),
                    new XAttribute("label", sc.WheelLabels[kv.Key])))),
            new XElement("Scores",
                sc.Scores.Select(kv => new XElement("Score",
                    new XAttribute("ruleId", kv.Key),
                    new XAttribute("value", Fmt(kv.Value))))));

    private static string Fmt(double v) => v.ToString("G15", CultureInfo.InvariantCulture);

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
        return value;
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
