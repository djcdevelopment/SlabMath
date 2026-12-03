using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using SlabMath.Core;

namespace SlabMath.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static int Main()
    {
        string repoRoot = LocateRepoRoot();
        Console.WriteLine($"SlabMath.Tests (.NET 10 zero-dependency suite) | Repo: {repoRoot}");
        Console.WriteLine(new string('=', 76));

        RunTest("StampSpec JSON <-> XML <-> XLSX round-trip & sharedStrings sparse reader", () => TestSpecRoundTrips(repoRoot));
        RunTest("MidpointRounding.AwayFromZero quantization edge cases", TestMidpointRoundingEdgeCases);
        RunTest("SLAB0001 binary INT8/INT4/FP64 & nibble pack/unpack exactness", () => TestSlabBinaryExactness(repoRoot));
        RunTest("Deterministic feature order, derived ops, date peaks & stride sampling", () => TestFeatureOrderAndOps(repoRoot));
        RunTest("SIMD AVX2 & portable Vector<int> bit-exact parity vs scalar reference", () => TestSimdBitExactParity(repoRoot));
        RunTest("End-to-end presets (saas-pricing, cloud-fleet-cost, retail-promo) & invariants", () => TestEndToEndPresets(repoRoot));
        RunTest("Output .xlsx (ZipArchive + XML sheets), <ResultGraph> XML & CSV validation", () => TestOutputFormats(repoRoot));

        Console.WriteLine(new string('=', 76));
        Console.WriteLine($"TOTAL: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine($"[FAIL] {name}");
            Console.Error.WriteLine($"       {ex.GetType().Name}: {ex.Message}");
            if (ex.StackTrace is not null)
            {
                var firstLine = ex.StackTrace.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
                if (!string.IsNullOrEmpty(firstLine))
                {
                    Console.Error.WriteLine($"       {firstLine}");
                }
            }
        }
    }

    private static void TestSpecRoundTrips(string repoRoot)
    {
        string jsonPath = Path.Combine(repoRoot, "examples", "saas-pricing.json");
        string xmlPath = Path.Combine(repoRoot, "examples", "saas-pricing.xml");

        var fromJson = StampSpec.LoadJson(jsonPath);
        var fromXml = StampSpec.LoadXml(xmlPath);
        AssertSpecsEqual(fromJson, fromXml, "JSON vs reference XML");

        // JSON -> XML -> Spec
        string emittedXml = fromJson.ToXml();
        var roundTripXml = StampSpec.FromXml(emittedXml);
        AssertSpecsEqual(fromJson, roundTripXml, "JSON -> XML -> Spec");

        // XML -> JSON -> Spec
        string emittedJson = fromXml.ToJson();
        var roundTripJson = StampSpec.FromJson(emittedJson);
        AssertSpecsEqual(fromJson, roundTripJson, "XML -> JSON -> Spec");

        // JSON -> XLSX -> Spec
        string tmpDir = CreateTempDir();
        try
        {
            string xlsxPath = Path.Combine(tmpDir, "saas-spec.xlsx");
            XlsxWorkbookIo.WriteStampSpec(xlsxPath, fromJson);
            var roundTripXlsx = XlsxWorkbookIo.ReadStampSpec(xlsxPath);
            AssertSpecsEqual(fromJson, roundTripXlsx, "JSON -> XLSX -> Spec");

            // Synthetic Excel workbook using xl/sharedStrings.xml (plain + rich text) AND sparse omitted cells
            string sharedPath = Path.Combine(tmpDir, "shared-sparse.xlsx");
            WriteSyntheticSharedStringSpecXlsx(sharedPath);
            var fromShared = XlsxWorkbookIo.ReadStampSpec(sharedPath);
            Assert(fromShared.Wheels.Count == 2, $"Expected 2 wheels from sharedStrings xlsx, got {fromShared.Wheels.Count}");
            Assert(fromShared.Wheels[0].Options!.Count == 2, "Expected 2 category options");
            Assert(fromShared.DerivedFeatures.Count == 1, "Expected 1 derived feature");
            Assert(fromShared.Rules.Count == 2, "Expected 2 rules");
            Assert(fromShared.Rules[0].Constraint is { Min: null, Max: 90.0 },
                "Sparse cell G2 (constraint_max=90 while F2 omitted) must parse accurately!");
            Assert(Math.Abs(fromShared.Rules[0].Weights["plan=pro"] - 42.5) < 1e-9, "Shared-string rule weight mismatch");
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static void TestMidpointRoundingEdgeCases()
    {
        // Contrast MidpointRounding.AwayFromZero against banker's ToEven rounding
        (double Input, double Expected)[] cases =
        [
            (0.5, 1.0),
            (1.5, 2.0),
            (2.5, 3.0),
            (3.5, 4.0),
            (-0.5, -1.0),
            (-1.5, -2.0),
            (-2.5, -3.0),
            (-3.5, -4.0),
            (0.499999999, 0.0),
            (-0.499999999, 0.0),
            (0.0, 0.0)
        ];

        foreach (var (input, expected) in cases)
        {
            double actual = SlabStamper.RoundHalfAwayFromZero(input);
            Assert(actual == expected, $"RoundHalfAwayFromZero({input}) expected {expected}, got {actual}");
        }

        // QuantizeValue clamping & tie checks
        Assert(SlabStamper.QuantizeValue(2.5, 1.0, 7) == 3, "QuantizeValue(2.5, 1.0, 7) must be 3");
        Assert(SlabStamper.QuantizeValue(-2.5, 1.0, 7) == -3, "QuantizeValue(-2.5, 1.0, 7) must be -3");
        Assert(SlabStamper.QuantizeValue(999.0, 1.0, 7) == 7, "INT4 positive clamp");
        Assert(SlabStamper.QuantizeValue(-999.0, 1.0, 7) == -7, "INT4 negative clamp");
        Assert(SlabStamper.QuantizeValue(999.0, 1.0, 127) == 127, "INT8 positive clamp");
        Assert(SlabStamper.QuantizeValue(-999.0, 1.0, 127) == -127, "INT8 negative clamp");

        // End-to-end synthetic spec forcing exact 0.5 midpoints in A_q / sA and B_q / sB
        var tieSpec = new StampSpec
        {
            Id = "tie-check",
            Title = "Midpoint Tie Spec",
            Precision = "int4",
            MaxPermutations = 16,
            PrimaryObjectives = ["r1", "r2"],
            Wheels =
            [
                new WheelSpec
                {
                    Id = "x",
                    Label = "X",
                    Kind = "value_range",
                    Min = -14.0,
                    Max = 14.0,
                    Steps = 5 // -14, -7, 0, +7, +14 -> max=14 -> sA=2.0 -> values/sA = -7, -3.5, 0, +3.5, +7
                }
            ],
            Rules =
            [
                new RuleSpec
                {
                    Id = "r1",
                    Label = "R1",
                    Goal = "maximize",
                    Bias = 0.0,
                    Weights = new Dictionary<string, double> { ["x"] = 1.0, ["const_one"] = 0.0 }
                },
                new RuleSpec
                {
                    Id = "r2",
                    Label = "R2",
                    Goal = "minimize",
                    Bias = 0.0,
                    Weights = new Dictionary<string, double> { ["x"] = -0.5, ["const_one"] = 1.0 }
                }
            ]
        };

        var (_, pack4) = SlabStamper.StampAndQuantize(tieSpec, SlabPrecision.Int4);
        // Column 1 is 'x': values [-14, -7, 0, 7, 14], sA = 14/7 = 2.0 -> [-7, -3.5, 0, +3.5, +7]
        // AwayFromZero MUST produce [-7, -4, 0, +4, +7] (whereas ToEven would produce -4/+4 too; test -2.5/+2.5 next!)
        sbyte[] expectedX = [-7, -4, 0, 4, 7];
        for (int r = 0; r < 5; r++)
        {
            sbyte got = pack4.AQuantized![r * pack4.K + 1];
            Assert(got == expectedX[r], $"Row {r} x quantized expected {expectedX[r]}, got {got}");
        }

        // Now test -2.5 / +2.5 specifically (where ToEven produces -2/+2, AwayFromZero MUST produce -3/+3!)
        tieSpec.Wheels[0] = new WheelSpec
        {
            Id = "x",
            Label = "X",
            Kind = "category",
            Options =
            [
                new WheelOption { Value = "a", Label = "A", Numeric = -7.0 },
                new WheelOption { Value = "b", Label = "B", Numeric = -2.5 },
                new WheelOption { Value = "c", Label = "C", Numeric = 2.5 },
                new WheelOption { Value = "d", Label = "D", Numeric = 7.0 }
            ]
        };
        var (_, packTie) = SlabStamper.StampAndQuantize(tieSpec, SlabPrecision.Int4);
        int xCol = packTie.Metadata.FeatureNames.IndexOf("x");
        Assert(packTie.AQuantized![1 * packTie.K + xCol] == -3, "INT4 -2.5 MUST round away from zero to -3 (not -2)");
        Assert(packTie.AQuantized![2 * packTie.K + xCol] == 3, "INT4 +2.5 MUST round away from zero to +3 (not +2)");
    }

    private static void TestSlabBinaryExactness(string repoRoot)
    {
        // 1. Nibble packing exhaustive check across all [-8..+7] and odd/even lengths
        sbyte[] allNibbles = [-8, -7, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6, 7];
        byte[] packedAll = SlabBinaryIo.PackInt4(allNibbles);
        Assert(packedAll.Length == 8, "16 INT4 elements must pack into 8 bytes");
        // Byte 0: lo = -8 & 0xF = 8 (0x8), hi = -7 & 0xF = 9 (0x9) -> 0x98
        Assert(packedAll[0] == 0x98, $"Expected byte[0]=0x98, got 0x{packedAll[0]:X2}");
        // Byte 7: lo = 6, hi = 7 -> 0x76
        Assert(packedAll[7] == 0x76, $"Expected byte[7]=0x76, got 0x{packedAll[7]:X2}");
        sbyte[] unpackedAll = SlabBinaryIo.UnpackInt4(packedAll, allNibbles.Length);
        Assert(unpackedAll.SequenceEqual(allNibbles), "INT4 exhaustive unpack mismatch");

        foreach (int len in new[] { 1, 2, 3, 7, 15, 16, 17, 1025 })
        {
            var src = new sbyte[len];
            for (int i = 0; i < len; i++) src[i] = (sbyte)((i % 15) - 7);
            byte[] p = SlabBinaryIo.PackInt4(src);
            Assert(p.Length == (len + 1) / 2, $"INT4 packed length mismatch for L={len}");
            sbyte[] u = SlabBinaryIo.UnpackInt4(p, len);
            Assert(u.SequenceEqual(src), $"INT4 round-trip mismatch for L={len}");
        }

        // 2. Full SLAB0001 binary container round-trip for INT8, INT4, FP64
        var spec = StampSpec.LoadJson(Path.Combine(repoRoot, "examples", "retail-promo-calendar.json"));
        spec.MaxPermutations = 257; // odd row count to exercise odd INT4 byte padding!
        string tmpDir = CreateTempDir();
        try
        {
            foreach (var prec in new[] { SlabPrecision.Int8, SlabPrecision.Int4, SlabPrecision.Fp64 })
            {
                var (_, pack) = SlabStamper.StampAndQuantize(spec, prec);
                string slabPath = Path.Combine(tmpDir, $"test-{prec.ToWireString()}.slab");
                SlabBinaryIo.Write(slabPath, pack);
                byte[] raw = File.ReadAllBytes(slabPath);

                // Inspect 64-byte header directly
                Assert(Encoding.ASCII.GetString(raw, 0, 8) == "SLAB0001", "Magic mismatch");
                Assert(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(8, 4)) == 1, "Version mismatch");
                Assert(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(12, 4)) == (uint)prec, "Precision code mismatch");
                Assert(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(16, 4)) == (uint)pack.N, "N mismatch");
                Assert(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(20, 4)) == (uint)pack.K, "K mismatch");
                Assert(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(24, 4)) == (uint)pack.M, "M mismatch");
                for (int z = 48; z < 64; z++) Assert(raw[z] == 0, $"Header reserved byte {z} not zero");

                var loaded = SlabBinaryIo.Read(slabPath);
                Assert(loaded.Precision == prec, "Loaded precision mismatch");
                Assert(loaded.N == pack.N && loaded.K == pack.K && loaded.M == pack.M, "Loaded dims mismatch");
                Assert(loaded.ScaleA.SequenceEqual(pack.ScaleA), "ScaleA mismatch");
                Assert(loaded.ScaleB.SequenceEqual(pack.ScaleB), "ScaleB mismatch");
                Assert(loaded.Bias.SequenceEqual(pack.Bias), "Bias mismatch");
                Assert(SlabBinaryIo.VerifyPayloadSha256(loaded), "Payload SHA-256 verification failed");

                if (prec == SlabPrecision.Fp64)
                {
                    Assert(loaded.AFp64!.SequenceEqual(pack.AFp64!), "FP64 A mismatch");
                    Assert(loaded.BFp64!.SequenceEqual(pack.BFp64!), "FP64 B mismatch");
                }
                else
                {
                    Assert(loaded.AQuantized!.SequenceEqual(pack.AQuantized!), $"{prec} A_q mismatch");
                    Assert(loaded.BQuantized!.SequenceEqual(pack.BQuantized!), $"{prec} B_q mismatch");
                }
            }
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static void TestFeatureOrderAndOps(string repoRoot)
    {
        var saas = StampSpec.LoadJson(Path.Combine(repoRoot, "examples", "saas-pricing.json"));
        var grid = SlabStamper.Stamp(saas);

        string[] expectedFeatures =
        [
            "const_one",
            "tier=starter", "tier=growth", "tier=business", "tier=enterprise", "tier",
            "region=na", "region=eu", "region=apac", "region=global", "region",
            "launch_month", "launch_month__peak",
            "price_usd",
            "discount_pct",
            "team_size",
            "billing=monthly", "billing=annual", "billing",
            "realized_price", "gtm_revenue_lift", "high_price_flag", "deep_discount_flag"
        ];
        Assert(grid.FeatureNames.SequenceEqual(expectedFeatures),
            $"Feature order mismatch!\nExpected: {string.Join(", ", expectedFeatures)}\nActual:   {string.Join(", ", grid.FeatureNames)}");

        // Verify odometer rightmost wheel spins fastest: row 0 = monthly, row 1 = annual
        Assert(grid.WheelIndices[0 * 7 + 6] == 0 && grid.WheelIndices[1 * 7 + 6] == 1,
            "Rightmost wheel (billing) must spin fastest");

        // Verify date_range peak indicators (months 10,11,12; quarter 4; week >= 40)
        var launchWheel = grid.Wheels[2]; // 2027-05 .. 2027-12 (8 months)
        Assert(launchWheel.Steps[0].Value == "2027-05" && !launchWheel.Steps[0].IsPeak, "May is not peak");
        Assert(launchWheel.Steps[5].Value == "2027-10" && launchWheel.Steps[5].IsPeak, "Oct must be peak");
        Assert(launchWheel.Steps[7].Value == "2027-12" && launchWheel.Steps[7].IsPeak, "Dec must be peak");

        // Verify uniform_stride sampling when maxPermutations < N_total
        var strideSpec = StampSpec.FromJson(saas.ToJson());
        strideSpec.MaxPermutations = 500;
        var strideGrid = SlabStamper.Stamp(strideSpec);
        Assert(strideGrid.SamplingMode == "uniform_stride", "Expected uniform_stride mode");
        Assert(strideGrid.RowCount == 500, "Expected 500 sampled rows");
        Assert(strideGrid.ComboIndices[0] == 0, "First comboIdx must be 0");
        Assert(strideGrid.ComboIndices[1] == (1L * strideGrid.TotalCombinations) / 500, "Stride formula mismatch");

        // Verify step_lt and ratio (including divide-by-zero protection)
        var opsSpec = new StampSpec
        {
            Id = "derived-ops",
            Title = "Derived Ops Test",
            PrimaryObjectives = ["r1", "r2"],
            Wheels =
            [
                new WheelSpec { Id = "a", Label = "A", Kind = "value_range", Min = 10, Max = 20, Steps = 2 },
                new WheelSpec { Id = "b", Label = "B", Kind = "value_range", Min = 0, Max = 5, Steps = 2 }
            ],
            DerivedFeatures =
            [
                new DerivedFeatureSpec { Id = "is_low_b", Label = "Low B", Op = "step_lt", Args = ["b"], Threshold = 2.0 },
                new DerivedFeatureSpec { Id = "a_over_b", Label = "Ratio", Op = "ratio", Args = ["a", "b"] }
            ],
            Rules =
            [
                new RuleSpec { Id = "r1", Label = "R1", Goal = "maximize", Weights = new Dictionary<string, double> { ["a_over_b"] = 1.0 } },
                new RuleSpec { Id = "r2", Label = "R2", Goal = "minimize", Weights = new Dictionary<string, double> { ["is_low_b"] = 1.0 } }
            ]
        };
        var opsGrid = SlabStamper.Stamp(opsSpec);
        // Row 0: a=10, b=0 -> is_low_b=1, a_over_b=0 (div-by-zero guard)
        Assert(opsGrid.AFp64[0 * opsGrid.FeatureCount + 3] == 1.0, "step_lt expected 1.0");
        Assert(opsGrid.AFp64[0 * opsGrid.FeatureCount + 4] == 0.0, "ratio divide-by-zero must return 0.0");
        // Row 1: a=10, b=5 -> is_low_b=0, a_over_b=2.0
        Assert(opsGrid.AFp64[1 * opsGrid.FeatureCount + 3] == 0.0, "step_lt expected 0.0");
        Assert(Math.Abs(opsGrid.AFp64[1 * opsGrid.FeatureCount + 4] - 2.0) < 1e-12, "ratio 10/5 expected 2.0");
    }

    private static void TestSimdBitExactParity(string repoRoot)
    {
        var spec = StampSpec.LoadJson(Path.Combine(repoRoot, "examples", "saas-pricing.json"));
        spec.MaxPermutations = 4096;
        var grid = SlabStamper.Stamp(spec);

        foreach (var prec in new[] { SlabPrecision.Int8, SlabPrecision.Int4 })
        {
            var pack = SlabStamper.Quantize(grid, prec);
            var simdRes = SimdSlabEngine.Compute(pack, forcePortableVector: false);
            var vecRes = SimdSlabEngine.Compute(pack, forcePortableVector: true);

            // Independent scalar reference loop
            var aq = pack.AQuantized!;
            var bq = pack.BQuantized!;
            for (int r = 0; r < pack.N; r++)
            {
                for (int rule = 0; rule < pack.M; rule++)
                {
                    int sum = 0;
                    for (int col = 0; col < pack.K; col++)
                    {
                        sum += aq[r * pack.K + col] * bq[col * pack.M + rule];
                    }
                    int cell = r * pack.M + rule;
                    Assert(simdRes.RawIntScores![cell] == sum, $"SIMD raw int mismatch at [{r},{rule}] ({prec})");
                    Assert(vecRes.RawIntScores![cell] == sum, $"Portable Vector<int> mismatch at [{r},{rule}] ({prec})");
                    double expectedScore = sum * pack.ScaleB[rule] + pack.Bias[rule];
                    Assert(simdRes.Scores[cell] == expectedScore, $"SIMD dequantized score mismatch at [{r},{rule}]");
                }
            }
        }
    }

    private static void TestEndToEndPresets(string repoRoot)
    {
        (string File, int ExpectedRows)[] presets =
        [
            ("saas-pricing.json", 65536),          // 4*4*8*8*4*8*2 = 65,536 exact Cartesian
            ("cloud-fleet-cost.json", 65536),      // 4*4*4*8*8*4*4 = 65,536 exact Cartesian
            ("retail-promo-calendar.json", 16384)  // 4*4*16*8*4*2  = 16,384 exact Cartesian
        ];

        string[] requiredRootKeys =
        [
            "schemaVersion", "specId", "specTitle", "generatedAtUtc",
            "execution", "quantizationAudit", "summary",
            "topScenarios", "paretoFrontier", "wheelSensitivities", "heatmapSlice"
        ];
        string[] requiredExecKeys =
        [
            "backend", "device", "precision", "scenariosEvaluated", "totalCombinations",
            "samplingMode", "featureColumns", "ruleCount", "evaluatedCells",
            "stampMs", "computeMs", "projectMs", "cellsPerSecond",
            "slabBytes", "fp64BaselineBytes", "memoryCompressionRatio", "receiptSha256"
        ];

        string tmpDir = CreateTempDir();
        try
        {
            foreach (var (file, expectedRows) in presets)
            {
                var spec = StampSpec.LoadJson(Path.Combine(repoRoot, "examples", file));
                var grid = SlabStamper.Stamp(spec);
                Assert(grid.RowCount == expectedRows, $"{file}: expected {expectedRows} rows, got {grid.RowCount}");
                Assert(grid.SamplingMode == "exact_cartesian", $"{file}: expected exact_cartesian");

                var fp64Scores = SimdSlabEngine.ComputeFp64Simd(
                    grid.AFp64, grid.BFp64, grid.Bias, grid.RowCount, grid.FeatureCount, grid.RuleCount);

                foreach (var prec in new[] { SlabPrecision.Int8, SlabPrecision.Int4, SlabPrecision.Fp64 })
                {
                    var pack = SlabStamper.Quantize(grid, prec);
                    var compute = SimdSlabEngine.Compute(pack);
                    var audit = SimdSlabEngine.AuditAgainstFp64(spec, grid, compute.Scores, prec, fp64Scores);
                    var graph = ResultGraphProjector.Project(spec, grid, pack, compute, audit);

                    // Schema check via JsonDocument
                    using var doc = JsonDocument.Parse(ResultGraphProjector.ToJson(graph, indented: false));
                    var root = doc.RootElement;
                    Assert(root.GetProperty("schemaVersion").GetString() == ResultGraph.CurrentSchemaVersion, "schemaVersion mismatch");
                    foreach (var k in requiredRootKeys) Assert(root.TryGetProperty(k, out _), $"Missing ResultGraph key '{k}'");
                    var execEl = root.GetProperty("execution");
                    foreach (var k in requiredExecKeys) Assert(execEl.TryGetProperty(k, out _), $"Missing execution key '{k}'");

                    // Feasibility & ranking invariants
                    Assert(graph.Summary.FeasibleCount > 0, $"{file} ({prec}): expected >0 feasible scenarios");
                    Assert(graph.Summary.FeasibleCount + graph.Summary.InfeasibleCount == expectedRows, "Feasible+Infeasible != N");
                    Assert(graph.TopScenarios.Count > 0 && graph.TopScenarios.All(s => s.Feasible), "TopScenarios must be feasible");

                    // Pareto non-dominance invariant across the ENTIRE feasible population!
                    VerifyParetoInvariant(spec, grid, compute.Scores, graph.ParetoFrontier, $"{file} ({prec})");

                    // Wheel sensitivity invariants
                    double shareSum = graph.WheelSensitivities.Sum(w => w.ImpactSharePct);
                    Assert(Math.Abs(shareSum - 100.0) < 1e-6, $"{file} ({prec}): sensitivity share sum={shareSum}, expected 100");
                    for (int i = 1; i < graph.WheelSensitivities.Count; i++)
                    {
                        Assert(graph.WheelSensitivities[i - 1].ImpactRange >= graph.WheelSensitivities[i].ImpactRange - 1e-12,
                            "WheelSensitivities must be sorted descending by ImpactRange");
                    }
                    foreach (var ws in graph.WheelSensitivities)
                    {
                        Assert(ws.Breakdown.Sum(b => b.Count) == expectedRows, $"Sensitivity option counts for {ws.WheelId} must sum to N");
                    }

                    // Quantization audit sanity bounds
                    if (prec == SlabPrecision.Fp64)
                    {
                        Assert(audit.MaxAbsError == 0.0 && audit.Rmse == 0.0 && audit.Top10Overlap == 1.0 && audit.SpearmanApprox == 1.0,
                            "FP64 audit must be exact zero error");
                    }
                    else if (prec == SlabPrecision.Int8)
                    {
                        Assert(audit.NormalizedMaePct < 2.0, $"{file} INT8 normMAE={audit.NormalizedMaePct:F3}% unexpectedly high");
                        Assert(audit.SpearmanApprox > 0.99, $"{file} INT8 spearman={audit.SpearmanApprox:F4} unexpectedly low");
                    }
                    else if (prec == SlabPrecision.Int4)
                    {
                        Assert(audit.SpearmanApprox > 0.85, $"{file} INT4 spearman={audit.SpearmanApprox:F4} unexpectedly low");
                    }

                    // Verify .slab binary persistence + external compute-slab matches exact receiptSha256!
                    if (prec == SlabPrecision.Int8)
                    {
                        string slabPath = Path.Combine(tmpDir, $"{spec.Id}.slab");
                        SlabBinaryIo.Write(slabPath, pack);
                        var reloaded = SlabBinaryIo.Read(slabPath);
                        var recomputed = SimdSlabEngine.Compute(reloaded);
                        string reSha = ResultGraphProjector.ComputeReceiptSha256(
                            spec.Id, reloaded.Precision, reloaded.N, reloaded.K, reloaded.M, recomputed.Scores);
                        Assert(reSha == graph.Execution.ReceiptSha256, $"{file}: compute-slab receiptSha256 mismatch!");
                    }
                }
            }
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static void TestOutputFormats(string repoRoot)
    {
        var spec = StampSpec.LoadJson(Path.Combine(repoRoot, "examples", "saas-pricing.json"));
        var (grid, pack) = SlabStamper.StampAndQuantize(spec, SlabPrecision.Int8);
        var compute = SimdSlabEngine.Compute(pack);
        var audit = SimdSlabEngine.AuditAgainstFp64(spec, grid, compute.Scores, SlabPrecision.Int8);
        var graph = ResultGraphProjector.Project(spec, grid, pack, compute, audit);

        string tmpDir = CreateTempDir();
        try
        {
            // 1. Validate generated .xlsx via ZipArchive + strict XDocument parsing of every XML part
            string xlsxPath = Path.Combine(tmpDir, "result.xlsx");
            XlsxWorkbookIo.WriteResultGraph(xlsxPath, graph);

            string[] requiredEntries =
            [
                "[Content_Types].xml",
                "_rels/.rels",
                "xl/workbook.xml",
                "xl/_rels/workbook.xml.rels",
                "xl/styles.xml",
                "xl/worksheets/sheet1.xml",
                "xl/worksheets/sheet2.xml",
                "xl/worksheets/sheet3.xml",
                "xl/worksheets/sheet4.xml"
            ];

            using (var zip = ZipFile.OpenRead(xlsxPath))
            {
                foreach (var entryName in requiredEntries)
                {
                    var entry = zip.GetEntry(entryName);
                    Assert(entry is not null, $"Missing required OpenXML entry '{entryName}'");
                    using var stream = entry!.Open();
                    var doc = XDocument.Load(stream);
                    Assert(doc.Root is not null, $"Empty XML document in '{entryName}'");
                }

                using var wbStream = zip.GetEntry("xl/workbook.xml")!.Open();
                var wbDoc = XDocument.Load(wbStream);
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var sheetNames = wbDoc.Root!.Element(ns + "sheets")!.Elements(ns + "sheet")
                    .Select(s => (string)s.Attribute("name")!)
                    .ToArray();
                string[] expectedSheets = ["Summary", "TopScenarios", "ParetoFrontier", "WheelSensitivity"];
                Assert(sheetNames.SequenceEqual(expectedSheets),
                    $"Unexpected workbook sheet names: {string.Join(", ", sheetNames)}");

                // Verify TopScenarios sheet row count = 1 header + graph.TopScenarios.Count
                using var s2Stream = zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
                var s2Doc = XDocument.Load(s2Stream);
                int s2Rows = s2Doc.Root!.Element(ns + "sheetData")!.Elements(ns + "row").Count();
                Assert(s2Rows == graph.TopScenarios.Count + 1, $"TopScenarios expected {graph.TopScenarios.Count + 1} rows, got {s2Rows}");
            }

            // 2. Validate <ResultGraph> XML
            string xmlText = ResultGraphProjector.ToXml(graph);
            var xmlDoc = XDocument.Parse(xmlText);
            Assert(xmlDoc.Root!.Name.LocalName == "ResultGraph", "Expected <ResultGraph> root");
            Assert((string?)xmlDoc.Root.Attribute("schemaVersion") == ResultGraph.CurrentSchemaVersion, "XML schemaVersion mismatch");
            Assert(xmlDoc.Root.Element("TopScenarios")!.Elements("Scenario").Count() == graph.TopScenarios.Count, "XML TopScenarios count mismatch");

            // 3. Validate CSV
            string csvText = ResultGraphProjector.ToCsv(graph);
            var csvLines = csvText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert(csvLines.Length == graph.TopScenarios.Count + 1, $"CSV expected {graph.TopScenarios.Count + 1} lines, got {csvLines.Length}");
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static void VerifyParetoInvariant(
        StampSpec spec,
        StampedScenarioGrid grid,
        double[] scores,
        List<ScenarioResult> frontier,
        string label)
    {
        Assert(frontier.Count > 0, $"{label}: Pareto frontier is empty");

        int m = grid.RuleCount;
        int obj0 = spec.Rules.FindIndex(r => r.Id == spec.PrimaryObjectives[0]);
        int obj1 = spec.Rules.FindIndex(r => r.Id == spec.PrimaryObjectives[1]);
        double dir0 = spec.Rules[obj0].Goal == "minimize" ? -1.0 : 1.0;
        double dir1 = spec.Rules[obj1].Goal == "minimize" ? -1.0 : 1.0;

        // 1. No frontier point dominates another frontier point
        for (int i = 0; i < frontier.Count; i++)
        {
            double a0 = dir0 * frontier[i].PrimaryScore;
            double a1 = dir1 * frontier[i].SecondaryScore;
            for (int j = 0; j < frontier.Count; j++)
            {
                if (i == j) continue;
                double b0 = dir0 * frontier[j].PrimaryScore;
                double b1 = dir1 * frontier[j].SecondaryScore;
                bool dominates = a0 >= b0 - 1e-12 && a1 >= b1 - 1e-12 && (a0 > b0 + 1e-12 || a1 > b1 + 1e-12);
                Assert(!dominates, $"{label}: Pareto point {i} dominates point {j}");
            }
        }

        // 2. No feasible scenario in the entire N-row grid strictly dominates any frontier point
        for (int r = 0; r < grid.RowCount; r++)
        {
            bool ok = true;
            for (int rule = 0; rule < m; rule++)
            {
                double val = scores[r * m + rule];
                var c = spec.Rules[rule].Constraint;
                if (c?.Min is double cMin && val < cMin) { ok = false; break; }
                if (c?.Max is double cMax && val > cMax) { ok = false; break; }
            }
            if (!ok) continue;

            double r0 = dir0 * scores[r * m + obj0];
            double r1 = dir1 * scores[r * m + obj1];

            foreach (var fp in frontier)
            {
                double f0 = dir0 * fp.PrimaryScore;
                double f1 = dir1 * fp.SecondaryScore;
                bool dominates = r0 >= f0 - 1e-12 && r1 >= f1 - 1e-12 && (r0 > f0 + 1e-12 || r1 > f1 + 1e-12);
                Assert(!dominates, $"{label}: feasible row {r} dominates Pareto point row={fp.RowIndex}");
            }
        }
    }

    private static void WriteSyntheticSharedStringSpecXlsx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "</Types>");

        WriteEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");

        WriteEntry(zip, "xl/workbook.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets>" +
            "<sheet name=\"Wheels\" sheetId=\"1\" r:id=\"rId1\"/>" +
            "<sheet name=\"Rules\" sheetId=\"2\" r:id=\"rId2\"/>" +
            "<sheet name=\"Derived\" sheetId=\"3\" r:id=\"rId3\"/>" +
            "</sheets></workbook>");

        WriteEntry(zip, "xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"/xl/worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>" +
            "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet3.xml\"/>" +
            "</Relationships>");

        // Shared string table including rich text (<r><t>)
        WriteEntry(zip, "xl/sharedStrings.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"20\" uniqueCount=\"20\">" +
            "<si><t>id</t></si>" +                     // 0
            "<si><t>label</t></si>" +                  // 1
            "<si><t>kind</t></si>" +                   // 2
            "<si><t>spec</t></si>" +                   // 3
            "<si><t>unit</t></si>" +                   // 4
            "<si><t>plan</t></si>" +                   // 5
            "<si><r><t>Plan </t></r><r><t>Tier</t></r></si>" + // 6 (rich text!)
            "<si><t>category</t></si>" +               // 7
            "<si><t>free=1|pro=2</t></si>" +           // 8
            "<si><t>price</t></si>" +                  // 9
            "<si><t>Price</t></si>" +                  // 10
            "<si><t>value_range</t></si>" +            // 11
            "<si><t>10|50|5</t></si>" +                // 12
            "<si><t>$</t></si>" +                      // 13
            "<si><t>profit</t></si>" +                 // 14
            "<si><t>Profit</t></si>" +                 // 15
            "<si><t>maximize</t></si>" +               // 16
            "<si><t>plan=pro:42.5;price:1.2</t></si>" +// 17
            "<si><t>risk</t></si>" +                   // 18
            "<si><t>minimize</t></si>" +               // 19
            "</sst>");

        WriteEntry(zip, "xl/worksheets/sheet1.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" +
            "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c><c r=\"C1\" t=\"s\"><v>2</v></c><c r=\"D1\" t=\"s\"><v>3</v></c><c r=\"E1\" t=\"s\"><v>4</v></c></row>" +
            "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>5</v></c><c r=\"B2\" t=\"s\"><v>6</v></c><c r=\"C2\" t=\"s\"><v>7</v></c><c r=\"D2\" t=\"s\"><v>8</v></c></row>" +
            "<row r=\"3\"><c r=\"A3\" t=\"s\"><v>9</v></c><c r=\"B3\" t=\"s\"><v>10</v></c><c r=\"C3\" t=\"s\"><v>11</v></c><c r=\"D3\" t=\"s\"><v>12</v></c><c r=\"E3\" t=\"s\"><v>13</v></c></row>" +
            "</sheetData></worksheet>");

        // Rules sheet with SPARSE row 2: F2 (constraint_min) intentionally omitted, jumping E2 -> G2 -> H2!
        WriteEntry(zip, "xl/worksheets/sheet2.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" +
            "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>id</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>label</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>unit</t></is></c><c r=\"D1\" t=\"inlineStr\"><is><t>goal</t></is></c><c r=\"E1\" t=\"inlineStr\"><is><t>bias</t></is></c><c r=\"F1\" t=\"inlineStr\"><is><t>constraint_min</t></is></c><c r=\"G1\" t=\"inlineStr\"><is><t>constraint_max</t></is></c><c r=\"H1\" t=\"inlineStr\"><is><t>weights</t></is></c></row>" +
            "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>14</v></c><c r=\"B2\" t=\"s\"><v>15</v></c><c r=\"C2\" t=\"s\"><v>13</v></c><c r=\"D2\" t=\"s\"><v>16</v></c><c r=\"E2\"><v>5</v></c><c r=\"G2\"><v>90</v></c><c r=\"H2\" t=\"s\"><v>17</v></c></row>" +
            "<row r=\"3\"><c r=\"A3\" t=\"s\"><v>18</v></c><c r=\"B3\" t=\"s\"><v>18</v></c><c r=\"D3\" t=\"s\"><v>19</v></c><c r=\"E3\"><v>10</v></c><c r=\"H3\" t=\"inlineStr\"><is><t>price:0.5;hi_price:8</t></is></c></row>" +
            "</sheetData></worksheet>");

        WriteEntry(zip, "xl/worksheets/sheet3.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" +
            "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>id</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>label</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>op</t></is></c><c r=\"D1\" t=\"inlineStr\"><is><t>args</t></is></c><c r=\"E1\" t=\"inlineStr\"><is><t>threshold</t></is></c></row>" +
            "<row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>hi_price</t></is></c><c r=\"B2\" t=\"inlineStr\"><is><t>High Price</t></is></c><c r=\"C2\" t=\"inlineStr\"><is><t>step_gt</t></is></c><c r=\"D2\" t=\"inlineStr\"><is><t>price</t></is></c><c r=\"E2\"><v>30</v></c></row>" +
            "</sheetData></worksheet>");
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }

    private static void AssertSpecsEqual(StampSpec a, StampSpec b, string context)
    {
        Assert(a.SchemaVersion == b.SchemaVersion, $"{context}: SchemaVersion mismatch");
        Assert(a.Id == b.Id, $"{context}: Id mismatch");
        Assert(a.Title == b.Title, $"{context}: Title mismatch");
        Assert(a.Description == b.Description, $"{context}: Description mismatch");
        Assert(a.Precision == b.Precision, $"{context}: Precision mismatch");
        Assert(a.MaxPermutations == b.MaxPermutations, $"{context}: MaxPermutations mismatch");
        Assert(a.PrimaryObjectives.SequenceEqual(b.PrimaryObjectives), $"{context}: PrimaryObjectives mismatch");
        Assert(a.Wheels.Count == b.Wheels.Count, $"{context}: Wheels count mismatch");

        for (int i = 0; i < a.Wheels.Count; i++)
        {
            var wa = a.Wheels[i];
            var wb = b.Wheels[i];
            Assert(wa.Id == wb.Id && wa.Label == wb.Label && wa.Kind == wb.Kind && (wa.Unit ?? "") == (wb.Unit ?? ""),
                $"{context}: Wheel {i} metadata mismatch");
            if (wa.Kind == "category")
            {
                Assert(wa.Options!.Count == wb.Options!.Count, $"{context}: Wheel {wa.Id} options count mismatch");
                for (int o = 0; o < wa.Options.Count; o++)
                {
                    Assert(wa.Options[o].Value == wb.Options[o].Value
                        && wa.Options[o].Label == wb.Options[o].Label
                        && Math.Abs((wa.Options[o].Numeric ?? o) - (wb.Options[o].Numeric ?? o)) < 1e-12,
                        $"{context}: Wheel {wa.Id} option {o} mismatch");
                }
            }
            else if (wa.Kind == "date_range")
            {
                Assert(wa.Start == wb.Start && wa.Step == wb.Step && wa.Count == wb.Count,
                    $"{context}: Wheel {wa.Id} date_range mismatch");
            }
            else
            {
                Assert(Math.Abs(wa.Min!.Value - wb.Min!.Value) < 1e-12
                    && Math.Abs(wa.Max!.Value - wb.Max!.Value) < 1e-12
                    && wa.Steps == wb.Steps,
                    $"{context}: Wheel {wa.Id} value_range mismatch");
            }
        }

        Assert(a.DerivedFeatures.Count == b.DerivedFeatures.Count, $"{context}: DerivedFeatures count mismatch");
        for (int i = 0; i < a.DerivedFeatures.Count; i++)
        {
            var da = a.DerivedFeatures[i];
            var db = b.DerivedFeatures[i];
            Assert(da.Id == db.Id && da.Label == db.Label && da.Op == db.Op && da.Args.SequenceEqual(db.Args)
                && NullableEqual(da.Threshold, db.Threshold),
                $"{context}: DerivedFeature {da.Id} mismatch");
        }

        Assert(a.Rules.Count == b.Rules.Count, $"{context}: Rules count mismatch");
        for (int i = 0; i < a.Rules.Count; i++)
        {
            var ra = a.Rules[i];
            var rb = b.Rules[i];
            Assert(ra.Id == rb.Id && ra.Label == rb.Label && ra.Unit == rb.Unit && ra.Goal == rb.Goal
                && Math.Abs(ra.Bias - rb.Bias) < 1e-12
                && NullableEqual(ra.Constraint?.Min, rb.Constraint?.Min)
                && NullableEqual(ra.Constraint?.Max, rb.Constraint?.Max)
                && ra.Weights.Count == rb.Weights.Count,
                $"{context}: Rule {ra.Id} mismatch");
            foreach (var kv in ra.Weights)
            {
                Assert(rb.Weights.TryGetValue(kv.Key, out var bv) && Math.Abs(kv.Value - bv) < 1e-12,
                    $"{context}: Rule {ra.Id} weight '{kv.Key}' mismatch");
            }
        }
    }

    private static bool NullableEqual(double? a, double? b) =>
        (a is null && b is null) || (a is double av && b is double bv && Math.Abs(av - bv) < 1e-12);

    private static string LocateRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "examples", "saas-pricing.json")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }

        if (File.Exists(Path.Combine(Environment.CurrentDirectory, "examples", "saas-pricing.json")))
        {
            return Environment.CurrentDirectory;
        }

        throw new DirectoryNotFoundException("Could not locate SlabMath repo root containing examples/saas-pricing.json.");
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"slabmath-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}
