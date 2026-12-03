using System.Diagnostics;
using System.Globalization;

namespace SlabMath.Core;

public readonly record struct WheelStep(string Value, string Label, double Numeric, bool IsPeak);

public sealed class ExpandedWheel
{
    public required WheelSpec Spec { get; init; }
    public required WheelStep[] Steps { get; init; }
    public int OptionCount => Steps.Length;
}

public sealed class StampedScenarioGrid
{
    public required StampSpec Spec { get; init; }
    public required ExpandedWheel[] Wheels { get; init; }
    public required int RowCount { get; init; }
    public required int FeatureCount { get; init; }
    public required int RuleCount { get; init; }
    public required long TotalCombinations { get; init; }
    public required string SamplingMode { get; init; }
    public required long[] ComboIndices { get; init; }
    public required int[] WheelIndices { get; init; }
    public required string[] FeatureNames { get; init; }
    public required string[] RuleIds { get; init; }
    public required double[] AFp64 { get; init; }
    public required double[] BFp64 { get; init; }
    public required double[] Bias { get; init; }
    public required double StampMs { get; init; }
}

public sealed class SlabMetadata
{
    public string SpecId { get; set; } = string.Empty;
    public List<string> FeatureNames { get; set; } = [];
    public List<string> RuleIds { get; set; } = [];
    public string SamplingMode { get; set; } = "exact_cartesian";
    public long TotalCombinations { get; set; }
    public string Sha256Payload { get; set; } = string.Empty;
}

public sealed class SlabPack
{
    public uint Version { get; init; } = 1;
    public required SlabPrecision Precision { get; init; }
    public required int N { get; init; }
    public required int K { get; init; }
    public required int M { get; init; }
    public required double[] ScaleA { get; init; }
    public required double[] ScaleB { get; init; }
    public required double[] Bias { get; init; }
    public sbyte[]? AQuantized { get; init; }
    public sbyte[]? BQuantized { get; init; }
    public double[]? AFp64 { get; init; }
    public double[]? BFp64 { get; init; }
    public required SlabMetadata Metadata { get; init; }
    public long TotalBinaryBytes { get; internal set; }
    public long Fp64BaselineBytes => ((long)N * K + (long)K * M) * 8L;
}

public static class SlabStamper
{
    public static double RoundHalfAwayFromZero(double value) =>
        Math.Round(value, MidpointRounding.AwayFromZero);

    public static sbyte QuantizeValue(double value, double scale, int qMax)
    {
        double scaled = value / scale;
        double rounded = Math.Round(scaled, MidpointRounding.AwayFromZero);
        int clamped = Math.Clamp((int)rounded, -qMax, qMax);
        return (sbyte)clamped;
    }

    public static ExpandedWheel[] ExpandWheels(StampSpec spec)
    {
        var result = new ExpandedWheel[spec.Wheels.Count];
        for (int wIdx = 0; wIdx < spec.Wheels.Count; wIdx++)
        {
            var wheel = spec.Wheels[wIdx];
            WheelStep[] steps = wheel.Kind switch
            {
                "category" => ExpandCategoryWheel(wheel),
                "date_range" => ExpandDateRangeWheel(wheel),
                "value_range" => ExpandValueRangeWheel(wheel),
                _ => throw new InvalidDataException($"Unsupported wheel kind '{wheel.Kind}'.")
            };

            result[wIdx] = new ExpandedWheel { Spec = wheel, Steps = steps };
        }
        return result;
    }

    public static StampedScenarioGrid Stamp(StampSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();

        var sw = Stopwatch.StartNew();
        var expandedWheels = ExpandWheels(spec);
        int wheelCount = expandedWheels.Length;

        long totalCombinations = 1;
        var wheelLengths = new int[wheelCount];
        for (int j = 0; j < wheelCount; j++)
        {
            wheelLengths[j] = expandedWheels[j].OptionCount;
            checked
            {
                totalCombinations *= wheelLengths[j];
            }
        }

        int n = (int)Math.Min(totalCombinations, spec.MaxPermutations);
        string samplingMode = n == totalCombinations ? "exact_cartesian" : "uniform_stride";

        // Build deterministic feature layout matching SPEC-SLAB-FORMAT.md Section 3
        var featureNamesList = new List<string> { "const_one" };
        var featureMap = new Dictionary<string, int>(StringComparer.Ordinal) { ["const_one"] = 0 };
        var wheelFeatureOffsets = new int[wheelCount];

        for (int j = 0; j < wheelCount; j++)
        {
            var w = expandedWheels[j];
            wheelFeatureOffsets[j] = featureNamesList.Count;
            switch (w.Spec.Kind)
            {
                case "category":
                    for (int optIdx = 0; optIdx < w.Steps.Length; optIdx++)
                    {
                        AddFeature(featureNamesList, featureMap, $"{w.Spec.Id}={w.Steps[optIdx].Value}");
                    }
                    AddFeature(featureNamesList, featureMap, w.Spec.Id);
                    break;
                case "date_range":
                    AddFeature(featureNamesList, featureMap, w.Spec.Id);
                    AddFeature(featureNamesList, featureMap, $"{w.Spec.Id}__peak");
                    break;
                case "value_range":
                    AddFeature(featureNamesList, featureMap, w.Spec.Id);
                    break;
            }
        }

        var derivedOps = new CompiledDerivedOp[spec.DerivedFeatures.Count];
        for (int d = 0; d < spec.DerivedFeatures.Count; d++)
        {
            var df = spec.DerivedFeatures[d];
            int destCol = AddFeature(featureNamesList, featureMap, df.Id);
            int arg0 = featureMap[df.Args[0]];
            int arg1 = df.Args.Count > 1 ? featureMap[df.Args[1]] : -1;
            int arg2 = df.Args.Count > 2 ? featureMap[df.Args[2]] : -1;
            derivedOps[d] = new CompiledDerivedOp(destCol, df.Op, arg0, arg1, arg2, df.Threshold ?? 0.0);
        }

        int k = featureNamesList.Count;
        int m = spec.Rules.Count;

        var comboIndices = new long[n];
        var wheelIndices = new int[n * wheelCount];
        var aFp64 = new double[(long)n * k];

        // Stamp rows in parallel (completely independent per row, deterministic!)
        Parallel.For(0, n, r =>
        {
            long comboIdx = samplingMode == "exact_cartesian"
                ? r
                : (long)(((Int128)r * totalCombinations) / n);
            comboIndices[r] = comboIdx;

            int wBase = r * wheelCount;
            long rem = comboIdx;
            for (int j = wheelCount - 1; j >= 0; j--)
            {
                int len = wheelLengths[j];
                wheelIndices[wBase + j] = (int)(rem % len);
                rem /= len;
            }

            long rowOffset = (long)r * k;
            aFp64[rowOffset] = 1.0; // const_one

            for (int j = 0; j < wheelCount; j++)
            {
                int optIdx = wheelIndices[wBase + j];
                var ew = expandedWheels[j];
                var step = ew.Steps[optIdx];
                int fOff = wheelFeatureOffsets[j];

                switch (ew.Spec.Kind)
                {
                    case "category":
                        aFp64[rowOffset + fOff + optIdx] = 1.0;
                        aFp64[rowOffset + fOff + ew.OptionCount] = step.Numeric;
                        break;
                    case "date_range":
                        aFp64[rowOffset + fOff] = step.Numeric;
                        aFp64[rowOffset + fOff + 1] = step.IsPeak ? 1.0 : 0.0;
                        break;
                    case "value_range":
                        aFp64[rowOffset + fOff] = step.Numeric;
                        break;
                }
            }

            for (int d = 0; d < derivedOps.Length; d++)
            {
                ref readonly var op = ref derivedOps[d];
                double val = op.Op switch
                {
                    "product" => aFp64[rowOffset + op.Arg0] * aFp64[rowOffset + op.Arg1],
                    "scaled_diff" => aFp64[rowOffset + op.Arg0] * (1.0 - aFp64[rowOffset + op.Arg1] / 100.0),
                    "net_revenue" => aFp64[rowOffset + op.Arg0] * (1.0 - aFp64[rowOffset + op.Arg1] / 100.0) * aFp64[rowOffset + op.Arg2],
                    "step_gt" => aFp64[rowOffset + op.Arg0] > op.Threshold ? 1.0 : 0.0,
                    "step_lt" => aFp64[rowOffset + op.Arg0] < op.Threshold ? 1.0 : 0.0,
                    "ratio" => Math.Abs(aFp64[rowOffset + op.Arg1]) > 1e-12
                        ? aFp64[rowOffset + op.Arg0] / aFp64[rowOffset + op.Arg1]
                        : 0.0,
                    _ => throw new InvalidOperationException($"Unknown derived op '{op.Op}'.")
                };
                aFp64[rowOffset + op.DestCol] = val;
            }
        });

        // Build Rules Matrix B [K x M] and Bias [M]
        var bFp64 = new double[k * m];
        var bias = new double[m];
        var ruleIds = new string[m];
        for (int ruleIdx = 0; ruleIdx < m; ruleIdx++)
        {
            var rule = spec.Rules[ruleIdx];
            ruleIds[ruleIdx] = rule.Id;
            bias[ruleIdx] = rule.Bias;
            foreach (var kv in rule.Weights)
            {
                int featCol = featureMap[kv.Key];
                bFp64[featCol * m + ruleIdx] = kv.Value;
            }
        }

        sw.Stop();
        return new StampedScenarioGrid
        {
            Spec = spec,
            Wheels = expandedWheels,
            RowCount = n,
            FeatureCount = k,
            RuleCount = m,
            TotalCombinations = totalCombinations,
            SamplingMode = samplingMode,
            ComboIndices = comboIndices,
            WheelIndices = wheelIndices,
            FeatureNames = featureNamesList.ToArray(),
            RuleIds = ruleIds,
            AFp64 = aFp64,
            BFp64 = bFp64,
            Bias = bias,
            StampMs = sw.Elapsed.TotalMilliseconds
        };
    }

    public static SlabPack Quantize(StampedScenarioGrid grid, SlabPrecision precision)
    {
        ArgumentNullException.ThrowIfNull(grid);

        int n = grid.RowCount;
        int k = grid.FeatureCount;
        int m = grid.RuleCount;

        var scaleA = new double[k];
        var scaleB = new double[m];
        var bias = (double[])grid.Bias.Clone();

        SlabPack pack;
        if (precision == SlabPrecision.Fp64)
        {
            Array.Fill(scaleA, 1.0);
            Array.Fill(scaleB, 1.0);
            pack = new SlabPack
            {
                Precision = SlabPrecision.Fp64,
                N = n,
                K = k,
                M = m,
                ScaleA = scaleA,
                ScaleB = scaleB,
                Bias = bias,
                AFp64 = (double[])grid.AFp64.Clone(),
                BFp64 = (double[])grid.BFp64.Clone(),
                Metadata = new SlabMetadata
                {
                    SpecId = grid.Spec.Id,
                    FeatureNames = [.. grid.FeatureNames],
                    RuleIds = [.. grid.RuleIds],
                    SamplingMode = grid.SamplingMode,
                    TotalCombinations = grid.TotalCombinations
                }
            };
        }
        else
        {
            int qMax = precision == SlabPrecision.Int4 ? 7 : 127;
            var aFp64 = grid.AFp64;
            var bFp64 = grid.BFp64;

            // Step 1: Per-column scale sA[k] and quantized A_q [N x K]
            for (int col = 0; col < k; col++)
            {
                double maxAbs = 0.0;
                for (int r = 0; r < n; r++)
                {
                    double av = Math.Abs(aFp64[(long)r * k + col]);
                    if (av > maxAbs) maxAbs = av;
                }
                scaleA[col] = maxAbs > 0.0 ? maxAbs / qMax : 1.0;
            }

            var aQuant = new sbyte[(long)n * k];
            Parallel.For(0, n, r =>
            {
                long rowOff = (long)r * k;
                for (int col = 0; col < k; col++)
                {
                    aQuant[rowOff + col] = QuantizeValue(aFp64[rowOff + col], scaleA[col], qMax);
                }
            });

            // Step 2: Absorb sA[k] into B [K x M], compute per-rule sB[m], quantize B_q [K x M]
            var bQuant = new sbyte[k * m];
            var bScaled = new double[k];
            for (int rule = 0; rule < m; rule++)
            {
                double maxAbs = 0.0;
                for (int col = 0; col < k; col++)
                {
                    double sv = scaleA[col] * bFp64[col * m + rule];
                    bScaled[col] = sv;
                    double av = Math.Abs(sv);
                    if (av > maxAbs) maxAbs = av;
                }

                double sb = maxAbs > 0.0 ? maxAbs / qMax : 1.0;
                scaleB[rule] = sb;

                for (int col = 0; col < k; col++)
                {
                    bQuant[col * m + rule] = QuantizeValue(bScaled[col], sb, qMax);
                }
            }

            pack = new SlabPack
            {
                Precision = precision,
                N = n,
                K = k,
                M = m,
                ScaleA = scaleA,
                ScaleB = scaleB,
                Bias = bias,
                AQuantized = aQuant,
                BQuantized = bQuant,
                Metadata = new SlabMetadata
                {
                    SpecId = grid.Spec.Id,
                    FeatureNames = [.. grid.FeatureNames],
                    RuleIds = [.. grid.RuleIds],
                    SamplingMode = grid.SamplingMode,
                    TotalCombinations = grid.TotalCombinations
                }
            };
        }

        SlabBinaryIo.PopulateMetadataDigestAndSize(pack);
        return pack;
    }

    public static (StampedScenarioGrid Grid, SlabPack Pack) StampAndQuantize(
        StampSpec spec,
        SlabPrecision? precisionOverride = null)
    {
        var precision = precisionOverride ?? spec.GetPrecision();
        var grid = Stamp(spec);
        var pack = Quantize(grid, precision);
        return (grid, pack);
    }

    private static int AddFeature(List<string> names, Dictionary<string, int> map, string name)
    {
        int idx = names.Count;
        names.Add(name);
        map[name] = idx;
        return idx;
    }

    private static WheelStep[] ExpandCategoryWheel(WheelSpec wheel)
    {
        var opts = wheel.Options ?? throw new InvalidDataException($"Wheel '{wheel.Id}' missing options.");
        var steps = new WheelStep[opts.Count];
        for (int i = 0; i < opts.Count; i++)
        {
            var opt = opts[i];
            steps[i] = new WheelStep(
                opt.Value,
                string.IsNullOrEmpty(opt.Label) ? opt.Value : opt.Label,
                opt.Numeric ?? (double)i,
                false);
        }
        return steps;
    }

    private static WheelStep[] ExpandDateRangeWheel(WheelSpec wheel)
    {
        int count = wheel.Count ?? throw new InvalidDataException($"Wheel '{wheel.Id}' missing count.");
        string start = (wheel.Start ?? string.Empty).Trim();
        string step = wheel.Step ?? throw new InvalidDataException($"Wheel '{wheel.Id}' missing step.");
        var steps = new WheelStep[count];

        switch (step)
        {
            case "month":
            {
                var parts = start.Split('-');
                if (parts.Length != 2
                    || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int year)
                    || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int month)
                    || month is < 1 or > 12)
                {
                    throw new InvalidDataException($"Wheel '{wheel.Id}' invalid month start '{start}'. Expected YYYY-MM.");
                }

                for (int i = 0; i < count; i++)
                {
                    int totalM = (year * 12 + (month - 1)) + i;
                    int y = totalM / 12;
                    int m = (totalM % 12) + 1;
                    string label = $"{y:D4}-{m:D2}";
                    bool peak = m is 10 or 11 or 12;
                    steps[i] = new WheelStep(label, label, i, peak);
                }
                break;
            }
            case "quarter":
            {
                var parts = start.Split(["-Q", "-q"], StringSplitOptions.None);
                if (parts.Length != 2
                    || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int year)
                    || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int quarter)
                    || quarter is < 1 or > 4)
                {
                    throw new InvalidDataException($"Wheel '{wheel.Id}' invalid quarter start '{start}'. Expected YYYY-Q#.");
                }

                for (int i = 0; i < count; i++)
                {
                    int totalQ = (year * 4 + (quarter - 1)) + i;
                    int y = totalQ / 4;
                    int q = (totalQ % 4) + 1;
                    string label = $"{y:D4}-Q{q}";
                    bool peak = q == 4;
                    steps[i] = new WheelStep(label, label, i, peak);
                }
                break;
            }
            case "week":
            {
                var parts = start.Split(["-W", "-w"], StringSplitOptions.None);
                if (parts.Length != 2
                    || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int year)
                    || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int week)
                    || week is < 1 or > 53)
                {
                    throw new InvalidDataException($"Wheel '{wheel.Id}' invalid week start '{start}'. Expected YYYY-W##.");
                }

                for (int i = 0; i < count; i++)
                {
                    int totalW = (year * 52 + (week - 1)) + i;
                    int y = totalW / 52;
                    int wk = (totalW % 52) + 1;
                    string label = $"{y:D4}-W{wk:D2}";
                    bool peak = wk >= 40;
                    steps[i] = new WheelStep(label, label, i, peak);
                }
                break;
            }
            default:
                throw new InvalidDataException($"Wheel '{wheel.Id}' unsupported date step '{step}'.");
        }

        return steps;
    }

    private static WheelStep[] ExpandValueRangeWheel(WheelSpec wheel)
    {
        double min = wheel.Min ?? throw new InvalidDataException($"Wheel '{wheel.Id}' missing min.");
        double max = wheel.Max ?? throw new InvalidDataException($"Wheel '{wheel.Id}' missing max.");
        int count = wheel.Steps ?? throw new InvalidDataException($"Wheel '{wheel.Id}' missing steps.");

        var steps = new WheelStep[count];
        for (int i = 0; i < count; i++)
        {
            double val = count <= 1 ? min : min + (max - min) * i / (count - 1);
            string numStr = Math.Abs(val - Math.Round(val)) < 1e-9
                ? ((long)Math.Round(val)).ToString(CultureInfo.InvariantCulture)
                : val.ToString("0.####", CultureInfo.InvariantCulture);

            string label = string.IsNullOrEmpty(wheel.Unit)
                ? numStr
                : wheel.Unit switch
                {
                    "$" => $"${numStr}",
                    "%" => $"{numStr}%",
                    _ => $"{numStr} {wheel.Unit}"
                };

            steps[i] = new WheelStep(numStr, label, val, false);
        }
        return steps;
    }

    private readonly record struct CompiledDerivedOp(
        int DestCol,
        string Op,
        int Arg0,
        int Arg1,
        int Arg2,
        double Threshold);
}
