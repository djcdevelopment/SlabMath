using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SlabMath.Core;

public sealed class SlabComputeResult
{
    public required double[] Scores { get; init; }
    public int[]? RawIntScores { get; init; }
    public required double ComputeMs { get; init; }
    public required string Backend { get; init; }
    public required string Device { get; init; }
}

public sealed class RuleQuantizationAudit
{
    public required string RuleId { get; init; }
    public required double MaxAbsError { get; init; }
    public required double Rmse { get; init; }
    public required double NormalizedMaePct { get; init; }
    public required double Top10Overlap { get; init; }
    public required double SpearmanApprox { get; init; }
}

public sealed class QuantizationAudit
{
    public required string Precision { get; init; }
    public required string PrimaryObjectiveId { get; init; }
    public required double MaxAbsError { get; init; }
    public required double Rmse { get; init; }
    public required double NormalizedMaePct { get; init; }
    public required double Top10Overlap { get; init; }
    public required double SpearmanApprox { get; init; }
    public required List<RuleQuantizationAudit> PerRule { get; init; }
}

public static class SimdSlabEngine
{
    private const int RowTileSize = 1024;

    public static SlabComputeResult Compute(SlabPack pack, bool forcePortableVector = false)
    {
        ArgumentNullException.ThrowIfNull(pack);

        var sw = Stopwatch.StartNew();
        double[] scores;
        int[]? rawIntScores = null;
        string backend;
        string simdLabel;

        if (pack.Precision == SlabPrecision.Fp64)
        {
            var aFp64 = pack.AFp64 ?? throw new InvalidDataException("FP64 SlabPack missing AFp64.");
            var bFp64 = pack.BFp64 ?? throw new InvalidDataException("FP64 SlabPack missing BFp64.");
            scores = ComputeFp64Simd(aFp64, bFp64, pack.Bias, pack.N, pack.K, pack.M);
            backend = "dotnet-simd-fp64";
            simdLabel = $"Vector<double>[{Vector<double>.Count}]";
        }
        else
        {
            var aQuant = pack.AQuantized ?? throw new InvalidDataException($"{pack.Precision} SlabPack missing AQuantized.");
            var bQuant = pack.BQuantized ?? throw new InvalidDataException($"{pack.Precision} SlabPack missing BQuantized.");

            if (!forcePortableVector && Avx2.IsSupported)
            {
                (rawIntScores, scores) = ComputeQuantizedAvx2(
                    aQuant, bQuant, pack.ScaleB, pack.Bias, pack.N, pack.K, pack.M);
                backend = "dotnet-simd-avx2";
                simdLabel = "AVX2-VPMADDWD";
            }
            else
            {
                (rawIntScores, scores) = ComputeQuantizedVector(
                    aQuant, bQuant, pack.ScaleB, pack.Bias, pack.N, pack.K, pack.M);
                backend = "dotnet-simd-vector";
                simdLabel = $"Vector<int>[{Vector<int>.Count}]";
            }
        }

        sw.Stop();
        string device = $"CPU ({RuntimeInformation.ProcessArchitecture}, {simdLabel}, {Environment.ProcessorCount} threads)";
        return new SlabComputeResult
        {
            Scores = scores,
            RawIntScores = rawIntScores,
            ComputeMs = sw.Elapsed.TotalMilliseconds,
            Backend = backend,
            Device = device
        };
    }

    public static double[] ComputeFp64Simd(
        double[] aFp64,
        double[] bFp64,
        double[] bias,
        int n,
        int k,
        int m)
    {
        int simdWidth = Vector<double>.Count;
        int kPadded = ((k + simdWidth - 1) / simdWidth) * simdWidth;
        if (kPadded == 0) kPadded = simdWidth;

        // Pre-transpose B [K x M] -> B_t [M x kPadded] for contiguous SIMD reads
        var bTransposed = new double[m * kPadded];
        for (int rule = 0; rule < m; rule++)
        {
            int dstOff = rule * kPadded;
            for (int col = 0; col < k; col++)
            {
                bTransposed[dstOff + col] = bFp64[col * m + rule];
            }
        }

        var scores = new double[(long)n * m];
        int tileCount = (n + RowTileSize - 1) / RowTileSize;

        Parallel.For(0, tileCount, tileIdx =>
        {
            int rowStart = tileIdx * RowTileSize;
            int rowEnd = Math.Min(rowStart + RowTileSize, n);
            Span<double> rowBuf = kPadded <= 512 ? stackalloc double[kPadded] : new double[kPadded];
            rowBuf[k..].Clear();

            for (int r = rowStart; r < rowEnd; r++)
            {
                aFp64.AsSpan(r * k, k).CopyTo(rowBuf);
                int outOff = r * m;

                for (int rule = 0; rule < m; rule++)
                {
                    var bRow = bTransposed.AsSpan(rule * kPadded, kPadded);
                    Vector<double> acc = Vector<double>.Zero;
                    for (int col = 0; col < kPadded; col += simdWidth)
                    {
                        var va = new Vector<double>(rowBuf.Slice(col, simdWidth));
                        var vb = new Vector<double>(bRow.Slice(col, simdWidth));
                        acc += va * vb;
                    }
                    scores[outOff + rule] = Vector.Sum(acc) + bias[rule];
                }
            }
        });

        return scores;
    }

    public static QuantizationAudit AuditAgainstFp64(
        StampSpec spec,
        StampedScenarioGrid grid,
        double[] scoresHat,
        SlabPrecision precision,
        double[]? fp64ScoresOverride = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(scoresHat);

        int n = grid.RowCount;
        int m = grid.RuleCount;

        double[] fp64Scores = fp64ScoresOverride
            ?? (precision == SlabPrecision.Fp64
                ? scoresHat
                : ComputeFp64Simd(grid.AFp64, grid.BFp64, grid.Bias, n, grid.FeatureCount, m));

        string primaryObjId = spec.PrimaryObjectives[0];
        var perRule = new List<RuleQuantizationAudit>(m);

        double globalMaxAbs = 0.0;
        double globalSumSq = 0.0;
        double sumNormMae = 0.0;
        double primaryTop10 = 1.0;
        double primarySpearman = 1.0;

        int spearmanSampleCount = Math.Min(n, 4096);
        var sampleIndices = new int[spearmanSampleCount];
        for (int i = 0; i < spearmanSampleCount; i++)
        {
            sampleIndices[i] = spearmanSampleCount == n ? i : (int)((long)i * n / spearmanSampleCount);
        }

        for (int ruleIdx = 0; ruleIdx < m; ruleIdx++)
        {
            var rule = spec.Rules[ruleIdx];
            double dir = string.Equals(rule.Goal, "minimize", StringComparison.Ordinal) ? -1.0 : 1.0;

            double maxAbs = 0.0;
            double sumAbs = 0.0;
            double sumSq = 0.0;
            double minExact = double.PositiveInfinity;
            double maxExact = double.NegativeInfinity;

            for (int r = 0; r < n; r++)
            {
                int cell = r * m + ruleIdx;
                double exact = fp64Scores[cell];
                double approx = scoresHat[cell];
                double err = Math.Abs(approx - exact);

                if (err > maxAbs) maxAbs = err;
                sumAbs += err;
                sumSq += err * err;
                if (exact < minExact) minExact = exact;
                if (exact > maxExact) maxExact = exact;
            }

            if (maxAbs > globalMaxAbs) globalMaxAbs = maxAbs;
            globalSumSq += sumSq;

            double rmse = n > 0 ? Math.Sqrt(sumSq / n) : 0.0;
            double mae = n > 0 ? sumAbs / n : 0.0;
            double range = maxExact - minExact;
            double normMaePct = range > 1e-12
                ? (mae / range) * 100.0
                : (mae <= 1e-12 ? 0.0 : 100.0);
            sumNormMae += normMaePct;

            double top10 = precision == SlabPrecision.Fp64
                ? 1.0
                : ComputeTopKOverlap(fp64Scores, scoresHat, n, m, ruleIdx, dir, Math.Min(10, n));

            double spearman = precision == SlabPrecision.Fp64
                ? 1.0
                : ComputeSpearman(fp64Scores, scoresHat, sampleIndices, m, ruleIdx, maxAbs);

            perRule.Add(new RuleQuantizationAudit
            {
                RuleId = rule.Id,
                MaxAbsError = maxAbs,
                Rmse = rmse,
                NormalizedMaePct = normMaePct,
                Top10Overlap = top10,
                SpearmanApprox = spearman
            });

            if (string.Equals(rule.Id, primaryObjId, StringComparison.Ordinal))
            {
                primaryTop10 = top10;
                primarySpearman = spearman;
            }
        }

        long totalCells = (long)n * m;
        return new QuantizationAudit
        {
            Precision = precision.ToWireString(),
            PrimaryObjectiveId = primaryObjId,
            MaxAbsError = globalMaxAbs,
            Rmse = totalCells > 0 ? Math.Sqrt(globalSumSq / totalCells) : 0.0,
            NormalizedMaePct = m > 0 ? sumNormMae / m : 0.0,
            Top10Overlap = primaryTop10,
            SpearmanApprox = primarySpearman,
            PerRule = perRule
        };
    }

    private static (int[] RawInt, double[] Scores) ComputeQuantizedAvx2(
        sbyte[] aQuant,
        sbyte[] bQuant,
        double[] scaleB,
        double[] bias,
        int n,
        int k,
        int m)
    {
        int kPadded = ((k + 15) / 16) * 16;
        if (kPadded == 0) kPadded = 16;

        // Pre-transpose B_q [K x M] -> B_t [M x kPadded] as int16 for VPMADDWD
        var bTransposed = new short[m * kPadded];
        for (int rule = 0; rule < m; rule++)
        {
            int dstOff = rule * kPadded;
            for (int col = 0; col < k; col++)
            {
                bTransposed[dstOff + col] = bQuant[col * m + rule];
            }
        }

        var rawInt = new int[(long)n * m];
        var scores = new double[(long)n * m];
        int tileCount = (n + RowTileSize - 1) / RowTileSize;

        Parallel.For(0, tileCount, tileIdx =>
        {
            int rowStart = tileIdx * RowTileSize;
            int rowEnd = Math.Min(rowStart + RowTileSize, n);
            Span<short> rowBuf = kPadded <= 512 ? stackalloc short[kPadded] : new short[kPadded];
            rowBuf[k..].Clear();

            for (int r = rowStart; r < rowEnd; r++)
            {
                var aRow = aQuant.AsSpan(r * k, k);
                int col = 0;
                for (; col + 16 <= k; col += 16)
                {
                    var vBytes = Vector128.Create(aRow.Slice(col, 16));
                    var vShorts = Avx2.ConvertToVector256Int16(vBytes);
                    vShorts.CopyTo(rowBuf.Slice(col, 16));
                }
                for (; col < k; col++)
                {
                    rowBuf[col] = aRow[col];
                }

                int outOff = r * m;
                for (int rule = 0; rule < m; rule++)
                {
                    var bRow = bTransposed.AsSpan(rule * kPadded, kPadded);
                    Vector256<int> acc = Vector256<int>.Zero;
                    for (int c = 0; c < kPadded; c += 16)
                    {
                        var va = Vector256.Create(rowBuf.Slice(c, 16));
                        var vb = Vector256.Create(bRow.Slice(c, 16));
                        acc = Avx2.Add(acc, Avx2.MultiplyAddAdjacent(va, vb));
                    }

                    int sum = Vector256.Sum(acc);
                    rawInt[outOff + rule] = sum;
                    scores[outOff + rule] = sum * scaleB[rule] + bias[rule];
                }
            }
        });

        return (rawInt, scores);
    }

    private static (int[] RawInt, double[] Scores) ComputeQuantizedVector(
        sbyte[] aQuant,
        sbyte[] bQuant,
        double[] scaleB,
        double[] bias,
        int n,
        int k,
        int m)
    {
        int simdWidth = Vector<int>.Count;
        int kPadded = ((k + simdWidth - 1) / simdWidth) * simdWidth;
        if (kPadded == 0) kPadded = simdWidth;

        var bTransposed = new int[m * kPadded];
        for (int rule = 0; rule < m; rule++)
        {
            int dstOff = rule * kPadded;
            for (int col = 0; col < k; col++)
            {
                bTransposed[dstOff + col] = bQuant[col * m + rule];
            }
        }

        var rawInt = new int[(long)n * m];
        var scores = new double[(long)n * m];
        int tileCount = (n + RowTileSize - 1) / RowTileSize;

        Parallel.For(0, tileCount, tileIdx =>
        {
            int rowStart = tileIdx * RowTileSize;
            int rowEnd = Math.Min(rowStart + RowTileSize, n);
            Span<int> rowBuf = kPadded <= 512 ? stackalloc int[kPadded] : new int[kPadded];
            rowBuf[k..].Clear();

            for (int r = rowStart; r < rowEnd; r++)
            {
                int aOff = r * k;
                for (int col = 0; col < k; col++)
                {
                    rowBuf[col] = aQuant[aOff + col];
                }

                int outOff = r * m;
                for (int rule = 0; rule < m; rule++)
                {
                    var bRow = bTransposed.AsSpan(rule * kPadded, kPadded);
                    Vector<int> acc = Vector<int>.Zero;
                    for (int col = 0; col < kPadded; col += simdWidth)
                    {
                        var va = new Vector<int>(rowBuf.Slice(col, simdWidth));
                        var vb = new Vector<int>(bRow.Slice(col, simdWidth));
                        acc += va * vb;
                    }

                    int sum = Vector.Sum(acc);
                    rawInt[outOff + rule] = sum;
                    scores[outOff + rule] = sum * scaleB[rule] + bias[rule];
                }
            }
        });

        return (rawInt, scores);
    }

    private static double ComputeTopKOverlap(
        double[] exactScores,
        double[] approxScores,
        int n,
        int m,
        int ruleIdx,
        double dir,
        int topK)
    {
        if (topK <= 0) return 1.0;

        var exactTop = SelectTopKRows(exactScores, n, m, ruleIdx, dir, topK);
        var approxTop = SelectTopKRows(approxScores, n, m, ruleIdx, dir, topK);

        var exactSet = new HashSet<int>(exactTop);
        int overlap = 0;
        foreach (int row in approxTop)
        {
            if (exactSet.Contains(row)) overlap++;
        }

        return (double)overlap / topK;
    }

    private static int[] SelectTopKRows(
        double[] scores,
        int n,
        int m,
        int ruleIdx,
        double dir,
        int topK)
    {
        // Maintain sorted top-K list (descending by dir*score, then ascending by rowIndex)
        var bestRows = new int[topK];
        var bestVals = new double[topK];
        int count = 0;

        for (int r = 0; r < n; r++)
        {
            double val = dir * scores[r * m + ruleIdx];
            if (count == topK && val < bestVals[topK - 1])
            {
                continue;
            }
            if (count == topK && val == bestVals[topK - 1] && r > bestRows[topK - 1])
            {
                continue;
            }

            int pos = count < topK ? count++ : topK - 1;
            while (pos > 0 && (val > bestVals[pos - 1] || (val == bestVals[pos - 1] && r < bestRows[pos - 1])))
            {
                bestVals[pos] = bestVals[pos - 1];
                bestRows[pos] = bestRows[pos - 1];
                pos--;
            }
            bestVals[pos] = val;
            bestRows[pos] = r;
        }

        return bestRows;
    }

    private static double ComputeSpearman(
        double[] exactScores,
        double[] approxScores,
        int[] sampleIndices,
        int m,
        int ruleIdx,
        double maxAbsError)
    {
        int len = sampleIndices.Length;
        if (len < 2) return 1.0;

        var exactVals = new double[len];
        var approxVals = new double[len];
        for (int i = 0; i < len; i++)
        {
            int cell = sampleIndices[i] * m + ruleIdx;
            exactVals[i] = exactScores[cell];
            approxVals[i] = approxScores[cell];
        }

        var rankX = ComputeAverageRanks(exactVals);
        var rankY = ComputeAverageRanks(approxVals);

        double meanX = 0.0;
        double meanY = 0.0;
        for (int i = 0; i < len; i++)
        {
            meanX += rankX[i];
            meanY += rankY[i];
        }
        meanX /= len;
        meanY /= len;

        double cov = 0.0;
        double varX = 0.0;
        double varY = 0.0;
        for (int i = 0; i < len; i++)
        {
            double dx = rankX[i] - meanX;
            double dy = rankY[i] - meanY;
            cov += dx * dy;
            varX += dx * dx;
            varY += dy * dy;
        }

        double denom = Math.Sqrt(varX * varY);
        if (denom <= 1e-12)
        {
            return maxAbsError <= 1e-9 ? 1.0 : 0.0;
        }
        return Math.Clamp(cov / denom, -1.0, 1.0);
    }

    private static double[] ComputeAverageRanks(double[] values)
    {
        int n = values.Length;
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;

        Array.Sort(order, (a, b) =>
        {
            int cmp = values[a].CompareTo(values[b]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        var ranks = new double[n];
        int i0 = 0;
        while (i0 < n)
        {
            int i1 = i0;
            double v = values[order[i0]];
            while (i1 + 1 < n && values[order[i1 + 1]] == v)
            {
                i1++;
            }
            double avgRank = (i0 + i1) * 0.5 + 1.0;
            for (int k = i0; k <= i1; k++)
            {
                ranks[order[k]] = avgRank;
            }
            i0 = i1 + 1;
        }

        return ranks;
    }
}
