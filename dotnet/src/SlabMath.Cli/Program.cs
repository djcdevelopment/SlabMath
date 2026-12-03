using System.Globalization;
using SlabMath.Core;

namespace SlabMath.Cli;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }

        string cmd = args[0].Trim().ToLowerInvariant();
        var opts = ParseArgs(args.Skip(1).ToArray());

        try
        {
            return cmd switch
            {
                "run" => RunCommand(opts),
                "stamp" => StampCommand(opts),
                "compute-slab" => ComputeSlabCommand(opts),
                "convert" => ConvertCommand(opts),
                "bench" => BenchCommand(opts),
                _ => Fail($"Unknown command '{cmd}'. Run with --help for usage.")
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[SlabMath ERROR] {ex.Message}");
            return 1;
        }
    }

    private static int RunCommand(Dictionary<string, string> opts)
    {
        string input = Require(opts, "--input");
        int topK = opts.TryGetValue("--top", out var topRaw)
            ? int.Parse(topRaw, CultureInfo.InvariantCulture)
            : 25;

        var spec = StampSpec.LoadFile(input);
        SlabPrecision precision = opts.TryGetValue("--precision", out var precRaw)
            ? SlabPrecisionExtensions.ParsePrecision(precRaw)
            : spec.GetPrecision();

        var (grid, pack) = SlabStamper.StampAndQuantize(spec, precision);
        var compute = SimdSlabEngine.Compute(pack);
        var audit = SimdSlabEngine.AuditAgainstFp64(spec, grid, compute.Scores, precision);
        var graph = ResultGraphProjector.Project(spec, grid, pack, compute, audit, topK);

        if (opts.TryGetValue("--out-slab", out var outSlab))
        {
            SlabBinaryIo.Write(outSlab, pack);
        }
        if (opts.TryGetValue("--out-json", out var outJson))
        {
            ResultGraphProjector.SaveJson(outJson, graph);
        }
        if (opts.TryGetValue("--out-xml", out var outXml))
        {
            ResultGraphProjector.SaveXml(outXml, graph);
        }
        if (opts.TryGetValue("--out-xlsx", out var outXlsx))
        {
            XlsxWorkbookIo.WriteResultGraph(outXlsx, graph);
        }
        if (opts.TryGetValue("--out-csv", out var outCsv))
        {
            ResultGraphProjector.SaveCsv(outCsv, graph);
        }

        PrintRunSummary(graph, opts);
        return 0;
    }

    private static int StampCommand(Dictionary<string, string> opts)
    {
        string input = Require(opts, "--input");
        string outSlab = Require(opts, "--out-slab");

        var spec = StampSpec.LoadFile(input);
        SlabPrecision precision = opts.TryGetValue("--precision", out var precRaw)
            ? SlabPrecisionExtensions.ParsePrecision(precRaw)
            : spec.GetPrecision();

        var (grid, pack) = SlabStamper.StampAndQuantize(spec, precision);
        SlabBinaryIo.Write(outSlab, pack);

        double ratio = (double)pack.Fp64BaselineBytes / Math.Max(1, pack.TotalBinaryBytes);
        Console.WriteLine($"Stamped '{spec.Id}' ({precision.ToWireString()}) -> {outSlab}");
        Console.WriteLine($"  Grid:        N={pack.N:N0} ({grid.SamplingMode} of {grid.TotalCombinations:N0}), K={pack.K}, M={pack.M}");
        Console.WriteLine($"  Size:        {pack.TotalBinaryBytes:N0} bytes (FP64 baseline {pack.Fp64BaselineBytes:N0} bytes, {ratio:F2}x compression)");
        Console.WriteLine($"  Stamp time:  {grid.StampMs:F3} ms");
        Console.WriteLine($"  SHA-256:     {pack.Metadata.Sha256Payload}");
        return 0;
    }

    private static int ComputeSlabCommand(Dictionary<string, string> opts)
    {
        string slabPath = Require(opts, "--slab");
        string specPath = Require(opts, "--spec");
        string outJson = Require(opts, "--out-json");
        int topK = opts.TryGetValue("--top", out var topRaw)
            ? int.Parse(topRaw, CultureInfo.InvariantCulture)
            : 25;

        var pack = SlabBinaryIo.Read(slabPath);
        var spec = StampSpec.LoadFile(specPath);
        var grid = SlabStamper.Stamp(spec);

        if (pack.N != grid.RowCount || pack.K != grid.FeatureCount || pack.M != grid.RuleCount)
        {
            throw new InvalidDataException(
                $"Dimension mismatch between .slab [{pack.N}x{pack.K}x{pack.M}] and spec '{spec.Id}' [{grid.RowCount}x{grid.FeatureCount}x{grid.RuleCount}].");
        }
        if (pack.Metadata.FeatureNames.Count > 0 && !pack.Metadata.FeatureNames.SequenceEqual(grid.FeatureNames, StringComparer.Ordinal))
        {
            throw new InvalidDataException("Feature column layout in .slab metadata does not match spec feature order.");
        }
        if (pack.Metadata.RuleIds.Count > 0 && !pack.Metadata.RuleIds.SequenceEqual(grid.RuleIds, StringComparer.Ordinal))
        {
            throw new InvalidDataException("Rule order in .slab metadata does not match spec rules.");
        }

        var compute = SimdSlabEngine.Compute(pack);
        var audit = SimdSlabEngine.AuditAgainstFp64(spec, grid, compute.Scores, pack.Precision);
        var graph = ResultGraphProjector.Project(spec, grid, pack, compute, audit, topK);

        ResultGraphProjector.SaveJson(outJson, graph);
        if (opts.TryGetValue("--out-xml", out var outXml))
        {
            ResultGraphProjector.SaveXml(outXml, graph);
        }
        if (opts.TryGetValue("--out-xlsx", out var outXlsx))
        {
            XlsxWorkbookIo.WriteResultGraph(outXlsx, graph);
        }
        if (opts.TryGetValue("--out-csv", out var outCsv))
        {
            ResultGraphProjector.SaveCsv(outCsv, graph);
        }

        Console.WriteLine($"Computed external .slab '{slabPath}' ({pack.Precision.ToWireString()}) against spec '{spec.Id}'");
        PrintRunSummary(graph, opts);
        return 0;
    }

    private static int ConvertCommand(Dictionary<string, string> opts)
    {
        string input = Require(opts, "--input");
        string output = Require(opts, "--out");

        var spec = StampSpec.LoadFile(input);
        spec.SaveFile(output);

        Console.WriteLine($"Converted StampSpec '{spec.Id}' ({spec.Wheels.Count} wheels, {spec.DerivedFeatures.Count} derived, {spec.Rules.Count} rules)");
        Console.WriteLine($"  {input} -> {output}");
        return 0;
    }

    private static int BenchCommand(Dictionary<string, string> opts)
    {
        string input = Require(opts, "--input");
        int runs = opts.TryGetValue("--runs", out var runsRaw)
            ? Math.Max(1, int.Parse(runsRaw, CultureInfo.InvariantCulture))
            : 5;

        var spec = StampSpec.LoadFile(input);
        var gridWarm = SlabStamper.Stamp(spec);

        Console.WriteLine($"SlabMath .NET 10 SIMD Benchmark | Spec: {spec.Id} ({spec.Title})");
        Console.WriteLine($"Grid: N={gridWarm.RowCount:N0} ({gridWarm.SamplingMode} of {gridWarm.TotalCombinations:N0}), K={gridWarm.FeatureCount}, M={gridWarm.RuleCount}, Cells={(long)gridWarm.RowCount * gridWarm.RuleCount:N0}, Runs={runs}");
        Console.WriteLine();

        // Compute FP64 baseline once for quantization audits
        var fp64Baseline = SimdSlabEngine.ComputeFp64Simd(
            gridWarm.AFp64, gridWarm.BFp64, gridWarm.Bias,
            gridWarm.RowCount, gridWarm.FeatureCount, gridWarm.RuleCount);

        Console.WriteLine($"{"Precision",-9} | {"Backend",-18} | {"Stamp ms",9} | {"Compute ms",10} | {"Project ms",10} | {"Cells/sec",14} | {"Comp",6} | {"NormMAE%",8} | {"Spearman",8} | {"Top10",6}");
        Console.WriteLine(new string('-', 122));

        SlabPrecision[] precisions = [SlabPrecision.Int8, SlabPrecision.Int4, SlabPrecision.Fp64];
        foreach (var precision in precisions)
        {
            // Warmup JIT & thread pool
            var (_, warmPack) = SlabStamper.StampAndQuantize(spec, precision);
            _ = SimdSlabEngine.Compute(warmPack);

            var stampTimes = new List<double>(runs);
            var computeTimes = new List<double>(runs);
            var projectTimes = new List<double>(runs);
            ResultGraph? lastGraph = null;

            for (int r = 0; r < runs; r++)
            {
                var (g, p) = SlabStamper.StampAndQuantize(spec, precision);
                var c = SimdSlabEngine.Compute(p);
                var a = SimdSlabEngine.AuditAgainstFp64(spec, g, c.Scores, precision, fp64Baseline);
                var graph = ResultGraphProjector.Project(spec, g, p, c, a);

                stampTimes.Add(g.StampMs);
                computeTimes.Add(c.ComputeMs);
                projectTimes.Add(graph.Execution.ProjectMs);
                lastGraph = graph;
            }

            double medStamp = Median(stampTimes);
            double medCompute = Median(computeTimes);
            double medProject = Median(projectTimes);
            long cells = (long)gridWarm.RowCount * gridWarm.RuleCount;
            double medCps = cells / Math.Max(medCompute / 1000.0, 1e-9);
            var ex = lastGraph!.Execution;
            var qa = lastGraph.QuantizationAudit;

            Console.WriteLine(
                $"{precision.ToWireString(),-9} | {ex.Backend,-18} | {medStamp,9:F3} | {medCompute,10:F3} | {medProject,10:F3} | {medCps,14:N0} | {ex.MemoryCompressionRatio,5:F2}x | {qa.NormalizedMaePct,8:F3} | {qa.SpearmanApprox,8:F4} | {qa.Top10Overlap,6:F2}");
        }

        Console.WriteLine();
        Console.WriteLine($"Device: {SimdSlabEngine.Compute(SlabStamper.Quantize(gridWarm, SlabPrecision.Int8)).Device}");
        return 0;
    }

    private static void PrintRunSummary(ResultGraph g, Dictionary<string, string> opts)
    {
        var e = g.Execution;
        var s = g.Summary;
        var q = g.QuantizationAudit;

        Console.WriteLine($"Spec:        {g.SpecId} — {g.SpecTitle}");
        Console.WriteLine($"Backend:     {e.Backend} | {e.Device} | precision={e.Precision}");
        Console.WriteLine($"Grid:        N={e.ScenariosEvaluated:N0} ({e.SamplingMode} of {e.TotalCombinations:N0}), K={e.FeatureColumns}, M={e.RuleCount}, Cells={e.EvaluatedCells:N0}");
        Console.WriteLine($"Timing:      stamp={e.StampMs:F3} ms, compute={e.ComputeMs:F3} ms, project={e.ProjectMs:F3} ms ({e.CellsPerSecond:N0} cells/s)");
        Console.WriteLine($"Memory:      slab={e.SlabBytes:N0} B vs fp64={e.Fp64BaselineBytes:N0} B ({e.MemoryCompressionRatio:F2}x)");
        Console.WriteLine($"Feasibility: {s.FeasibleCount:N0}/{s.TotalEvaluated:N0} ({s.FeasiblePct:F1}%) feasible | Pareto frontier={s.ParetoCount}");
        Console.WriteLine($"QuantAudit:  maxAbs={q.MaxAbsError:F4}, rmse={q.Rmse:F4}, normMAE={q.NormalizedMaePct:F3}%, top10={q.Top10Overlap:F2}, spearman={q.SpearmanApprox:F4}");
        Console.WriteLine($"Receipt:     {e.ReceiptSha256}");

        if (g.TopScenarios.Count > 0)
        {
            var top = g.TopScenarios[0];
            string wheels = string.Join(", ", top.WheelLabels.Select(kv => $"{kv.Key}={kv.Value}"));
            Console.WriteLine($"Best #1:     row={top.RowIndex}, {s.PrimaryObjectives[0]}={top.PrimaryScore:F2}, {s.PrimaryObjectives[1]}={top.SecondaryScore:F2} [{wheels}]");
        }

        string[] outFlags = ["--out-json", "--out-xml", "--out-xlsx", "--out-csv", "--out-slab"];
        foreach (var flag in outFlags)
        {
            if (opts.TryGetValue(flag, out var path))
            {
                Console.WriteLine($"Wrote:       {flag} -> {path}");
            }
        }
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) * 0.5;
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[arg] = args[++i];
            }
            else
            {
                map[arg] = "true";
            }
        }
        return map;
    }

    private static string Require(Dictionary<string, string> opts, string flag)
    {
        if (!opts.TryGetValue(flag, out var val) || string.IsNullOrWhiteSpace(val))
        {
            throw new ArgumentException($"Missing required option '{flag}'.");
        }
        return val;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            SlabMath .NET 10 CLI (Zero-Dependency Production Engine)

            Usage:
              slabmath run --input <file.json|xml|xlsx> [--precision <int8|int4|fp64>] [--out-json <p>] [--out-xml <p>] [--out-xlsx <p>] [--out-csv <p>] [--out-slab <p>]
              slabmath stamp --input <file.json|xml|xlsx> [--precision <int8|int4|fp64>] --out-slab <file.slab>
              slabmath compute-slab --slab <file.slab> --spec <file.json|xml|xlsx> --out-json <file.json> [--out-xml <p>] [--out-xlsx <p>] [--out-csv <p>]
              slabmath convert --input <file.json|xml|xlsx> --out <file.json|xml|xlsx>
              slabmath bench --input <file.json|xml|xlsx> [--runs 5]
            """);
    }
}
