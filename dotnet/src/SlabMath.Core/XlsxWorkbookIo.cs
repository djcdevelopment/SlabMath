using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace SlabMath.Core;

public static class XlsxWorkbookIo
{
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static void WriteResultGraph(string path, ResultGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        StampSpec.EnsureParentDirectory(path);

        var sheets = new List<(string Name, List<List<XlsxCell>> Rows)>
        {
            ("Summary", BuildSummarySheet(graph)),
            ("TopScenarios", BuildScenarioSheet(graph.TopScenarios, graph.Summary.PrimaryObjectives, isPareto: false)),
            ("ParetoFrontier", BuildScenarioSheet(graph.ParetoFrontier, graph.Summary.PrimaryObjectives, isPareto: true)),
            ("WheelSensitivity", BuildSensitivitySheet(graph))
        };

        WriteWorkbook(path, sheets);
    }

    public static void WriteStampSpec(string path, StampSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();
        StampSpec.EnsureParentDirectory(path);

        var wheelsRows = new List<List<XlsxCell>>
        {
            HeaderRow("id", "label", "kind", "spec", "unit", "labels")
        };

        foreach (var w in spec.Wheels)
        {
            string specText;
            string labelsText = string.Empty;
            if (w.Kind == "category" && w.Options is not null)
            {
                specText = string.Join("|", w.Options.Select((opt, idx) =>
                    $"{opt.Value}={StampSpec.FormatDouble(opt.Numeric ?? idx)}"));
                labelsText = string.Join("|", w.Options.Select(opt => opt.Label));
            }
            else if (w.Kind == "date_range")
            {
                specText = $"{w.Start}|{w.Step}|{w.Count?.ToString(CultureInfo.InvariantCulture)}";
            }
            else
            {
                specText = $"{StampSpec.FormatDouble(w.Min ?? 0)}|{StampSpec.FormatDouble(w.Max ?? 0)}|{w.Steps?.ToString(CultureInfo.InvariantCulture)}";
            }

            wheelsRows.Add([
                XlsxCell.Str(w.Id),
                XlsxCell.Str(w.Label),
                XlsxCell.Str(w.Kind),
                XlsxCell.Str(specText),
                XlsxCell.Str(w.Unit ?? string.Empty),
                XlsxCell.Str(labelsText)
            ]);
        }

        var rulesRows = new List<List<XlsxCell>>
        {
            HeaderRow("id", "label", "unit", "goal", "bias", "constraint_min", "constraint_max", "weights")
        };

        foreach (var r in spec.Rules)
        {
            string weightsText = string.Join(";", r.Weights.Select(kv =>
                $"{kv.Key}:{StampSpec.FormatDouble(kv.Value)}"));
            rulesRows.Add([
                XlsxCell.Str(r.Id),
                XlsxCell.Str(r.Label),
                XlsxCell.Str(r.Unit ?? string.Empty),
                XlsxCell.Str(r.Goal),
                XlsxCell.Num(r.Bias),
                r.Constraint?.Min is double cMin ? XlsxCell.Num(cMin) : XlsxCell.Str(string.Empty),
                r.Constraint?.Max is double cMax ? XlsxCell.Num(cMax) : XlsxCell.Str(string.Empty),
                XlsxCell.Str(weightsText)
            ]);
        }

        var sheets = new List<(string Name, List<List<XlsxCell>> Rows)>
        {
            ("Wheels", wheelsRows),
            ("Rules", rulesRows)
        };

        if (spec.DerivedFeatures.Count > 0)
        {
            var derivedRows = new List<List<XlsxCell>>
            {
                HeaderRow("id", "label", "op", "args", "threshold")
            };
            foreach (var df in spec.DerivedFeatures)
            {
                derivedRows.Add([
                    XlsxCell.Str(df.Id),
                    XlsxCell.Str(df.Label),
                    XlsxCell.Str(df.Op),
                    XlsxCell.Str(string.Join(",", df.Args)),
                    df.Threshold is double th ? XlsxCell.Num(th) : XlsxCell.Str(string.Empty)
                ]);
            }
            sheets.Add(("Derived", derivedRows));
        }

        List<List<XlsxCell>> metaRows =
        [
            HeaderRow("key", "value"),
            [XlsxCell.Str("schemaVersion"), XlsxCell.Str(spec.SchemaVersion)],
            [XlsxCell.Str("id"), XlsxCell.Str(spec.Id)],
            [XlsxCell.Str("title"), XlsxCell.Str(spec.Title)],
            [XlsxCell.Str("description"), XlsxCell.Str(spec.Description ?? string.Empty)],
            [XlsxCell.Str("precision"), XlsxCell.Str(spec.Precision)],
            [XlsxCell.Str("maxPermutations"), XlsxCell.Int(spec.MaxPermutations)],
            [XlsxCell.Str("primaryObjectives"), XlsxCell.Str(string.Join(",", spec.PrimaryObjectives))]
        ];
        sheets.Add(("Meta", metaRows));

        WriteWorkbook(path, sheets);
    }

    public static StampSpec ReadStampSpec(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var sharedStrings = ReadSharedStrings(zip);
        var sheetPaths = ReadSheetMap(zip);

        string fallbackId = SanitizeSpecId(Path.GetFileNameWithoutExtension(path));
        var spec = new StampSpec
        {
            SchemaVersion = StampSpec.CurrentSchemaVersion,
            Id = fallbackId,
            Title = Path.GetFileNameWithoutExtension(path),
            Precision = "int8",
            MaxPermutations = 65536
        };

        // Optional Meta sheet
        if (TryFindSheet(sheetPaths, "Meta", out var metaPath))
        {
            var metaTable = ReadSheetRows(zip, metaPath, sharedStrings);
            for (int r = 1; r < metaTable.Count; r++)
            {
                string key = GetCell(metaTable[r], 0).Trim();
                string val = GetCell(metaTable[r], 1);
                switch (key.ToLowerInvariant())
                {
                    case "schemaversion":
                        if (!string.IsNullOrWhiteSpace(val)) spec.SchemaVersion = val.Trim();
                        break;
                    case "id":
                        if (!string.IsNullOrWhiteSpace(val)) spec.Id = val.Trim();
                        break;
                    case "title":
                        if (!string.IsNullOrWhiteSpace(val)) spec.Title = val.Trim();
                        break;
                    case "description":
                        spec.Description = val;
                        break;
                    case "precision":
                        if (!string.IsNullOrWhiteSpace(val)) spec.Precision = val.Trim();
                        break;
                    case "maxpermutations":
                        if (int.TryParse(val.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxP))
                        {
                            spec.MaxPermutations = maxP;
                        }
                        break;
                    case "primaryobjectives":
                        spec.PrimaryObjectives = val
                            .Split([',', '|', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .ToList();
                        break;
                }
            }
        }

        // Required Wheels sheet
        if (!TryFindSheet(sheetPaths, "Wheels", out var wheelsPath))
        {
            throw new InvalidDataException($"Input .xlsx '{path}' is missing required 'Wheels' worksheet.");
        }
        var wheelsTable = ReadSheetRows(zip, wheelsPath, sharedStrings);
        var wheelCols = IndexHeaders(wheelsTable);
        for (int r = 1; r < wheelsTable.Count; r++)
        {
            var row = wheelsTable[r];
            string id = GetByHeader(row, wheelCols, "id", 0).Trim();
            if (string.IsNullOrEmpty(id)) continue;

            string label = GetByHeader(row, wheelCols, "label", 1).Trim();
            string kind = GetByHeader(row, wheelCols, "kind", 2).Trim();
            string specStr = GetByHeader(row, wheelCols, "spec", 3).Trim();
            string unit = GetByHeader(row, wheelCols, "unit", 4).Trim();
            string labelsStr = GetByHeader(row, wheelCols, "labels", 5);

            var wheel = new WheelSpec
            {
                Id = id,
                Label = string.IsNullOrEmpty(label) ? id : label,
                Kind = kind,
                Unit = string.IsNullOrEmpty(unit) ? null : unit
            };

            switch (kind)
            {
                case "category":
                {
                    var optTokens = specStr.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var optLabels = string.IsNullOrEmpty(labelsStr)
                        ? []
                        : labelsStr.Split('|');
                    wheel.Options = [];
                    for (int i = 0; i < optTokens.Length; i++)
                    {
                        string tok = optTokens[i];
                        string optVal;
                        string optLbl;
                        double? optNum = null;

                        int eqIdx = tok.LastIndexOf('=');
                        if (eqIdx > 0 && double.TryParse(tok[(eqIdx + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedNum))
                        {
                            optVal = tok[..eqIdx].Trim();
                            optNum = parsedNum;
                        }
                        else
                        {
                            optVal = tok;
                            optNum = i;
                        }

                        int colonIdx = optVal.IndexOf(':');
                        if (colonIdx > 0)
                        {
                            optLbl = optVal[(colonIdx + 1)..].Trim();
                            optVal = optVal[..colonIdx].Trim();
                        }
                        else
                        {
                            optLbl = i < optLabels.Length && !string.IsNullOrWhiteSpace(optLabels[i])
                                ? optLabels[i].Trim()
                                : optVal;
                        }

                        wheel.Options.Add(new WheelOption
                        {
                            Value = optVal,
                            Label = optLbl,
                            Numeric = optNum
                        });
                    }
                    break;
                }
                case "date_range":
                {
                    var parts = specStr.Split('|', StringSplitOptions.TrimEntries);
                    if (parts.Length != 3)
                    {
                        throw new InvalidDataException($"Wheel '{id}' date_range spec '{specStr}' must be 'start|step|count'.");
                    }
                    wheel.Start = parts[0];
                    wheel.Step = parts[1];
                    wheel.Count = int.Parse(parts[2], CultureInfo.InvariantCulture);
                    break;
                }
                case "value_range":
                {
                    var parts = specStr.Split('|', StringSplitOptions.TrimEntries);
                    if (parts.Length != 3)
                    {
                        throw new InvalidDataException($"Wheel '{id}' value_range spec '{specStr}' must be 'min|max|steps'.");
                    }
                    wheel.Min = double.Parse(parts[0], CultureInfo.InvariantCulture);
                    wheel.Max = double.Parse(parts[1], CultureInfo.InvariantCulture);
                    wheel.Steps = int.Parse(parts[2], CultureInfo.InvariantCulture);
                    break;
                }
                default:
                    throw new InvalidDataException($"Wheel '{id}' has invalid kind '{kind}'.");
            }

            spec.Wheels.Add(wheel);
        }

        // Optional Derived sheet
        if (TryFindSheet(sheetPaths, "Derived", out var derivedPath))
        {
            var derivedTable = ReadSheetRows(zip, derivedPath, sharedStrings);
            var derivedCols = IndexHeaders(derivedTable);
            for (int r = 1; r < derivedTable.Count; r++)
            {
                var row = derivedTable[r];
                string id = GetByHeader(row, derivedCols, "id", 0).Trim();
                if (string.IsNullOrEmpty(id)) continue;

                string label = GetByHeader(row, derivedCols, "label", 1).Trim();
                string op = GetByHeader(row, derivedCols, "op", 2).Trim();
                string argsStr = GetByHeader(row, derivedCols, "args", 3).Trim();
                string threshStr = GetByHeader(row, derivedCols, "threshold", 4).Trim();

                spec.DerivedFeatures.Add(new DerivedFeatureSpec
                {
                    Id = id,
                    Label = string.IsNullOrEmpty(label) ? id : label,
                    Op = op,
                    Args = argsStr
                        .Split([',', '|', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList(),
                    Threshold = string.IsNullOrEmpty(threshStr)
                        ? null
                        : double.Parse(threshStr, CultureInfo.InvariantCulture)
                });
            }
        }

        // Required Rules sheet
        if (!TryFindSheet(sheetPaths, "Rules", out var rulesPath))
        {
            throw new InvalidDataException($"Input .xlsx '{path}' is missing required 'Rules' worksheet.");
        }
        var rulesTable = ReadSheetRows(zip, rulesPath, sharedStrings);
        var ruleCols = IndexHeaders(rulesTable);
        for (int r = 1; r < rulesTable.Count; r++)
        {
            var row = rulesTable[r];
            string id = GetByHeader(row, ruleCols, "id", 0).Trim();
            if (string.IsNullOrEmpty(id)) continue;

            string label = GetByHeader(row, ruleCols, "label", 1).Trim();
            string unit = GetByHeader(row, ruleCols, "unit", 2).Trim();
            string goal = GetByHeader(row, ruleCols, "goal", 3).Trim();
            string biasStr = GetByHeader(row, ruleCols, "bias", 4).Trim();
            string cMinStr = GetByHeader(row, ruleCols, "constraint_min", 5).Trim();
            string cMaxStr = GetByHeader(row, ruleCols, "constraint_max", 6).Trim();
            string weightsStr = GetByHeader(row, ruleCols, "weights", 7).Trim();

            double? cMin = string.IsNullOrEmpty(cMinStr) ? null : double.Parse(cMinStr, CultureInfo.InvariantCulture);
            double? cMax = string.IsNullOrEmpty(cMaxStr) ? null : double.Parse(cMaxStr, CultureInfo.InvariantCulture);

            var weights = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var pair in weightsStr.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = pair.LastIndexOf(':');
                if (colon <= 0)
                {
                    throw new InvalidDataException($"Rule '{id}' has malformed weight entry '{pair}'. Expected 'feature:weight'.");
                }
                string feat = pair[..colon].Trim();
                double wVal = double.Parse(pair[(colon + 1)..].Trim(), CultureInfo.InvariantCulture);
                weights[feat] = wVal;
            }

            spec.Rules.Add(new RuleSpec
            {
                Id = id,
                Label = string.IsNullOrEmpty(label) ? id : label,
                Unit = unit,
                Goal = string.IsNullOrEmpty(goal) ? "maximize" : goal,
                Bias = string.IsNullOrEmpty(biasStr) ? 0.0 : double.Parse(biasStr, CultureInfo.InvariantCulture),
                Constraint = (cMin is not null || cMax is not null) ? new RuleConstraint { Min = cMin, Max = cMax } : null,
                Weights = weights
            });
        }

        // If no Meta primaryObjectives provided, default to first 2 non-track rules (or first 2 rules)
        if (spec.PrimaryObjectives.Count != 2 && spec.Rules.Count >= 2)
        {
            var preferred = spec.Rules.Where(r => r.Goal != "track").Take(2).Select(r => r.Id).ToList();
            if (preferred.Count < 2)
            {
                preferred = spec.Rules.Take(2).Select(r => r.Id).ToList();
            }
            spec.PrimaryObjectives = preferred;
        }

        spec.Validate();
        return spec;
    }

    private static List<List<XlsxCell>> BuildSummarySheet(ResultGraph g)
    {
        var e = g.Execution;
        var q = g.QuantizationAudit;
        var s = g.Summary;

        List<List<XlsxCell>> rows =
        [
            HeaderRow("Section", "Metric", "Value"),
            [XlsxCell.Str("Spec"), XlsxCell.Str("Spec ID"), XlsxCell.Str(g.SpecId)],
            [XlsxCell.Str("Spec"), XlsxCell.Str("Title"), XlsxCell.Str(g.SpecTitle)],
            [XlsxCell.Str("Spec"), XlsxCell.Str("Schema Version"), XlsxCell.Str(g.SchemaVersion)],
            [XlsxCell.Str("Spec"), XlsxCell.Str("Generated UTC"), XlsxCell.Str(g.GeneratedAtUtc)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Backend"), XlsxCell.Str(e.Backend)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Device"), XlsxCell.Str(e.Device)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Precision"), XlsxCell.Str(e.Precision)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Scenarios Evaluated"), XlsxCell.Int(e.ScenariosEvaluated)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Total Combinations"), XlsxCell.Int(e.TotalCombinations)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Sampling Mode"), XlsxCell.Str(e.SamplingMode)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Feature Columns (K)"), XlsxCell.Int(e.FeatureColumns)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Rule Count (M)"), XlsxCell.Int(e.RuleCount)],
            [XlsxCell.Str("Execution"), XlsxCell.Str("Evaluated Cells (N*M)"), XlsxCell.Int(e.EvaluatedCells)],
            [XlsxCell.Str("Timing"), XlsxCell.Str("Stamp (ms)"), XlsxCell.Num(e.StampMs, StyleDecimal4)],
            [XlsxCell.Str("Timing"), XlsxCell.Str("Compute (ms)"), XlsxCell.Num(e.ComputeMs, StyleDecimal4)],
            [XlsxCell.Str("Timing"), XlsxCell.Str("Project (ms)"), XlsxCell.Num(e.ProjectMs, StyleDecimal4)],
            [XlsxCell.Str("Timing"), XlsxCell.Str("Throughput (cells/sec)"), XlsxCell.Int((long)e.CellsPerSecond)],
            [XlsxCell.Str("Memory"), XlsxCell.Str("Slab Bytes"), XlsxCell.Int(e.SlabBytes)],
            [XlsxCell.Str("Memory"), XlsxCell.Str("FP64 Baseline Bytes"), XlsxCell.Int(e.Fp64BaselineBytes)],
            [XlsxCell.Str("Memory"), XlsxCell.Str("Compression Ratio (x)"), XlsxCell.Num(e.MemoryCompressionRatio, StyleDecimal2)],
            [XlsxCell.Str("Provenance"), XlsxCell.Str("Receipt SHA-256"), XlsxCell.Str(e.ReceiptSha256)],
            [XlsxCell.Str("Quantization Audit"), XlsxCell.Str("Max Abs Error"), XlsxCell.Num(q.MaxAbsError, StyleDecimal4)],
            [XlsxCell.Str("Quantization Audit"), XlsxCell.Str("RMSE"), XlsxCell.Num(q.Rmse, StyleDecimal4)],
            [XlsxCell.Str("Quantization Audit"), XlsxCell.Str("Normalized MAE (%)"), XlsxCell.Num(q.NormalizedMaePct, StyleDecimal4)],
            [XlsxCell.Str("Quantization Audit"), XlsxCell.Str("Top-10 Overlap"), XlsxCell.Num(q.Top10Overlap, StyleDecimal4)],
            [XlsxCell.Str("Quantization Audit"), XlsxCell.Str("Spearman Approx"), XlsxCell.Num(q.SpearmanApprox, StyleDecimal4)],
            [XlsxCell.Str("Feasibility"), XlsxCell.Str("Feasible Scenarios"), XlsxCell.Int(s.FeasibleCount)],
            [XlsxCell.Str("Feasibility"), XlsxCell.Str("Infeasible Scenarios"), XlsxCell.Int(s.InfeasibleCount)],
            [XlsxCell.Str("Feasibility"), XlsxCell.Str("Feasible (%)"), XlsxCell.Num(s.FeasiblePct, StyleDecimal2)],
            [XlsxCell.Str("Feasibility"), XlsxCell.Str("Pareto Frontier Count"), XlsxCell.Int(s.ParetoCount)],
            [],
            HeaderRow("RuleId", "Label", "Unit", "Goal", "Min", "Max", "Mean", "FeasibleMin", "FeasibleMax", "FeasibleMean")
        ];

        foreach (var rs in s.RuleStats)
        {
            rows.Add([
                XlsxCell.Str(rs.RuleId),
                XlsxCell.Str(rs.Label),
                XlsxCell.Str(rs.Unit),
                XlsxCell.Str(rs.Goal),
                XlsxCell.Num(rs.Min, StyleDecimal2),
                XlsxCell.Num(rs.Max, StyleDecimal2),
                XlsxCell.Num(rs.Mean, StyleDecimal2),
                rs.FeasibleMin is double fMin ? XlsxCell.Num(fMin, StyleDecimal2) : XlsxCell.Str(string.Empty),
                rs.FeasibleMax is double fMax ? XlsxCell.Num(fMax, StyleDecimal2) : XlsxCell.Str(string.Empty),
                rs.FeasibleMean is double fMean ? XlsxCell.Num(fMean, StyleDecimal2) : XlsxCell.Str(string.Empty)
            ]);
        }

        return rows;
    }

    private static List<List<XlsxCell>> BuildScenarioSheet(
        List<ScenarioResult> scenarios,
        List<string> primaryObjectives,
        bool isPareto)
    {
        var rows = new List<List<XlsxCell>>();
        if (scenarios.Count == 0)
        {
            rows.Add(HeaderRow("Rank", "RowIndex", "ComboIndex", "Feasible"));
            return rows;
        }

        var first = scenarios[0];
        var wheelKeys = first.WheelValues.Keys.ToList();
        var ruleKeys = first.Scores.Keys.ToList();

        var headerNames = new List<string> { "Rank", "RowIndex", "ComboIndex", "Feasible" };
        if (isPareto && primaryObjectives.Count == 2)
        {
            headerNames.Add($"Primary:{primaryObjectives[0]}");
            headerNames.Add($"Secondary:{primaryObjectives[1]}");
        }
        headerNames.AddRange(wheelKeys);
        headerNames.AddRange(ruleKeys);
        rows.Add(HeaderRow(headerNames.ToArray()));

        foreach (var sc in scenarios)
        {
            var r = new List<XlsxCell>(headerNames.Count)
            {
                XlsxCell.Int(sc.Rank),
                XlsxCell.Int(sc.RowIndex),
                XlsxCell.Int(sc.ComboIndex),
                XlsxCell.Str(sc.Feasible ? "TRUE" : "FALSE")
            };
            if (isPareto && primaryObjectives.Count == 2)
            {
                r.Add(XlsxCell.Num(sc.PrimaryScore, StyleDecimal2));
                r.Add(XlsxCell.Num(sc.SecondaryScore, StyleDecimal2));
            }
            foreach (var wk in wheelKeys)
            {
                r.Add(XlsxCell.Str(sc.WheelLabels.TryGetValue(wk, out var lbl) ? lbl : sc.WheelValues[wk]));
            }
            foreach (var rk in ruleKeys)
            {
                r.Add(XlsxCell.Num(sc.Scores[rk], StyleDecimal2));
            }
            rows.Add(r);
        }

        return rows;
    }

    private static List<List<XlsxCell>> BuildSensitivitySheet(ResultGraph g)
    {
        var rows = new List<List<XlsxCell>>
        {
            HeaderRow("WheelId", "WheelLabel", "Kind", "ObjectiveId", "ImpactRange", "ImpactSharePct", "BestOption", "WorstOption")
        };

        foreach (var ws in g.WheelSensitivities)
        {
            rows.Add([
                XlsxCell.Str(ws.WheelId),
                XlsxCell.Str(ws.WheelLabel),
                XlsxCell.Str(ws.Kind),
                XlsxCell.Str(ws.ObjectiveId),
                XlsxCell.Num(ws.ImpactRange, StyleDecimal2),
                XlsxCell.Num(ws.ImpactSharePct, StyleDecimal2),
                XlsxCell.Str(ws.BestOption),
                XlsxCell.Str(ws.WorstOption)
            ]);
        }

        rows.Add([]);
        rows.Add(HeaderRow("WheelId", "OptionValue", "OptionLabel", "Count", "FeasibleCount", "MeanScore", "BestScore", "MinScore", "MaxScore"));

        foreach (var ws in g.WheelSensitivities)
        {
            foreach (var opt in ws.Breakdown)
            {
                rows.Add([
                    XlsxCell.Str(ws.WheelId),
                    XlsxCell.Str(opt.Value),
                    XlsxCell.Str(opt.Label),
                    XlsxCell.Int(opt.Count),
                    XlsxCell.Int(opt.FeasibleCount),
                    XlsxCell.Num(opt.MeanScore, StyleDecimal2),
                    XlsxCell.Num(opt.BestScore, StyleDecimal2),
                    XlsxCell.Num(opt.MinScore, StyleDecimal2),
                    XlsxCell.Num(opt.MaxScore, StyleDecimal2)
                ]);
            }
        }

        return rows;
    }

    private static void WriteWorkbook(string path, List<(string Name, List<List<XlsxCell>> Rows)> sheets)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteZipText(zip, "[Content_Types].xml", BuildContentTypesXml(sheets.Count));
        WriteZipText(zip, "_rels/.rels", BuildRootRelsXml());
        WriteZipText(zip, "xl/workbook.xml", BuildWorkbookXml(sheets));
        WriteZipText(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(sheets.Count));
        WriteZipText(zip, "xl/styles.xml", BuildStylesXml());

        for (int i = 0; i < sheets.Count; i++)
        {
            WriteZipText(zip, $"xl/worksheets/sheet{i + 1}.xml", BuildWorksheetXml(sheets[i].Rows));
        }
    }

    private static string BuildContentTypesXml(int sheetCount)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        for (int i = 1; i <= sheetCount; i++)
        {
            sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        }
        sb.Append("</Types>");
        return sb.ToString();
    }

    private static string BuildRootRelsXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
        "</Relationships>";

    private static string BuildWorkbookXml(List<(string Name, List<List<XlsxCell>> Rows)> sheets)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append("<sheets>");
        for (int i = 0; i < sheets.Count; i++)
        {
            sb.Append($"<sheet name=\"{EscapeXmlAttr(sheets[i].Name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
        }
        sb.Append("</sheets></workbook>");
        return sb.ToString();
    }

    private static string BuildWorkbookRelsXml(int sheetCount)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (int i = 1; i <= sheetCount; i++)
        {
            sb.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
        }
        sb.Append($"<Relationship Id=\"rId{sheetCount + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        sb.Append("</Relationships>");
        return sb.ToString();
    }

    private static string BuildStylesXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.0000\"/></numFmts>" +
        "<fonts count=\"2\">" +
        "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
        "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
        "</fonts>" +
        "<fills count=\"3\">" +
        "<fill><patternFill patternType=\"none\"/></fill>" +
        "<fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE8EEF5\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "</fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"5\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
        "<xf numFmtId=\"2\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"3\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "</cellXfs>" +
        "</styleSheet>";

    private static string BuildWorksheetXml(List<List<XlsxCell>> rows)
    {
        var sb = new StringBuilder(4096);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");

        for (int rIdx = 0; rIdx < rows.Count; rIdx++)
        {
            int excelRow = rIdx + 1;
            var row = rows[rIdx];
            if (row.Count == 0)
            {
                sb.Append($"<row r=\"{excelRow}\"/>");
                continue;
            }

            sb.Append($"<row r=\"{excelRow}\">");
            for (int cIdx = 0; cIdx < row.Count; cIdx++)
            {
                var cell = row[cIdx];
                string cellRef = $"{ColumnLetters(cIdx + 1)}{excelRow}";
                string styleAttr = cell.StyleIndex > 0 ? $" s=\"{cell.StyleIndex}\"" : string.Empty;

                if (cell.IsNumber && double.IsFinite(cell.NumberValue))
                {
                    sb.Append($"<c r=\"{cellRef}\"{styleAttr}><v>{cell.NumberValue.ToString("G17", CultureInfo.InvariantCulture)}</v></c>");
                }
                else
                {
                    string safeText = SanitizeXmlText(cell.TextValue ?? string.Empty);
                    sb.Append($"<c r=\"{cellRef}\" t=\"inlineStr\"{styleAttr}><is><t xml:space=\"preserve\">{EscapeXmlText(safeText)}</t></is></c>");
                }
            }
            sb.Append("</row>");
        }

        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var result = new List<string>();
        var entry = FindZipEntry(zip, "xl/sharedStrings.xml");
        if (entry is null) return result;

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        if (doc.Root is null) return result;

        foreach (var si in doc.Root.Elements(MainNs + "si"))
        {
            var directT = si.Element(MainNs + "t");
            if (directT is not null)
            {
                result.Add(directT.Value);
            }
            else
            {
                var sb = new StringBuilder();
                foreach (var run in si.Elements(MainNs + "r"))
                {
                    var rt = run.Element(MainNs + "t");
                    if (rt is not null) sb.Append(rt.Value);
                }
                result.Add(sb.ToString());
            }
        }
        return result;
    }

    private static Dictionary<string, string> ReadSheetMap(ZipArchive zip)
    {
        var wbEntry = FindZipEntry(zip, "xl/workbook.xml")
            ?? throw new InvalidDataException("Invalid .xlsx archive: missing xl/workbook.xml.");
        var relsEntry = FindZipEntry(zip, "xl/_rels/workbook.xml.rels")
            ?? throw new InvalidDataException("Invalid .xlsx archive: missing xl/_rels/workbook.xml.rels.");

        var relTargets = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var rs = relsEntry.Open())
        {
            var relDoc = XDocument.Load(rs);
            foreach (var rel in relDoc.Root?.Elements(PkgRelNs + "Relationship") ?? [])
            {
                string? id = (string?)rel.Attribute("Id");
                string? target = (string?)rel.Attribute("Target");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                {
                    relTargets[id] = NormalizeWorksheetTarget(target);
                }
            }
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var ws = wbEntry.Open())
        {
            var wbDoc = XDocument.Load(ws);
            var sheetsEl = wbDoc.Root?.Element(MainNs + "sheets");
            foreach (var sheetEl in sheetsEl?.Elements(MainNs + "sheet") ?? [])
            {
                string? name = (string?)sheetEl.Attribute("name");
                string? rid = (string?)sheetEl.Attribute(RelNs + "id");
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(rid) && relTargets.TryGetValue(rid, out var target))
                {
                    map[name] = target;
                }
            }
        }

        return map;
    }

    private static List<List<string>> ReadSheetRows(ZipArchive zip, string sheetPath, List<string> sharedStrings)
    {
        var entry = FindZipEntry(zip, sheetPath)
            ?? throw new InvalidDataException($"Worksheet entry '{sheetPath}' not found in .xlsx archive.");

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        var sheetData = doc.Root?.Element(MainNs + "sheetData");
        var rows = new List<List<string>>();
        if (sheetData is null) return rows;

        foreach (var rowEl in sheetData.Elements(MainNs + "row"))
        {
            var cells = new List<string>();
            int nextCol = 0;

            foreach (var cEl in rowEl.Elements(MainNs + "c"))
            {
                string? cellRef = (string?)cEl.Attribute("r");
                int colIdx = !string.IsNullOrEmpty(cellRef) ? ParseColumnIndex(cellRef) : nextCol;
                while (cells.Count <= colIdx) cells.Add(string.Empty);

                string cellType = (string?)cEl.Attribute("t") ?? string.Empty;
                string val = cellType switch
                {
                    "s" => ParseSharedString(cEl.Element(MainNs + "v")?.Value, sharedStrings),
                    "inlineStr" => ParseInlineString(cEl.Element(MainNs + "is")),
                    "str" => cEl.Element(MainNs + "v")?.Value ?? string.Empty,
                    "b" => cEl.Element(MainNs + "v")?.Value == "1" ? "true" : "false",
                    _ => cEl.Element(MainNs + "v")?.Value ?? string.Empty
                };

                cells[colIdx] = val;
                nextCol = colIdx + 1;
            }

            rows.Add(cells);
        }

        return rows;
    }

    private static string ParseSharedString(string? idxRaw, List<string> sharedStrings)
    {
        if (int.TryParse(idxRaw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
            && idx >= 0 && idx < sharedStrings.Count)
        {
            return sharedStrings[idx];
        }
        return string.Empty;
    }

    private static string ParseInlineString(XElement? isEl)
    {
        if (isEl is null) return string.Empty;
        var directT = isEl.Element(MainNs + "t");
        if (directT is not null) return directT.Value;

        var sb = new StringBuilder();
        foreach (var rEl in isEl.Elements(MainNs + "r"))
        {
            var rt = rEl.Element(MainNs + "t");
            if (rt is not null) sb.Append(rt.Value);
        }
        return sb.ToString();
    }

    private static int ParseColumnIndex(string cellRef)
    {
        int col = 0;
        for (int i = 0; i < cellRef.Length; i++)
        {
            char ch = cellRef[i];
            if (ch is >= 'A' and <= 'Z')
            {
                col = col * 26 + (ch - 'A' + 1);
            }
            else if (ch is >= 'a' and <= 'z')
            {
                col = col * 26 + (ch - 'a' + 1);
            }
            else
            {
                break;
            }
        }
        return Math.Max(0, col - 1);
    }

    private static string ColumnLetters(int oneBasedCol)
    {
        var sb = new StringBuilder(4);
        int n = oneBasedCol;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    private static string NormalizeWorksheetTarget(string target)
    {
        string norm = target.Replace('\\', '/').TrimStart('/');
        if (!norm.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
        {
            norm = "xl/" + norm;
        }
        return norm;
    }

    private static ZipArchiveEntry? FindZipEntry(ZipArchive zip, string path) =>
        zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, path, StringComparison.OrdinalIgnoreCase));

    private static bool TryFindSheet(Dictionary<string, string> sheetPaths, string name, out string path) =>
        sheetPaths.TryGetValue(name, out path!);

    private static Dictionary<string, int> IndexHeaders(List<List<string>> table)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (table.Count == 0) return map;
        for (int i = 0; i < table[0].Count; i++)
        {
            string h = table[0][i].Trim();
            if (!string.IsNullOrEmpty(h)) map[h] = i;
        }
        return map;
    }

    private static string GetByHeader(List<string> row, Dictionary<string, int> headers, string name, int fallbackCol)
    {
        int idx = headers.TryGetValue(name, out int mapped) ? mapped : fallbackCol;
        return GetCell(row, idx);
    }

    private static string GetCell(List<string> row, int idx) =>
        idx >= 0 && idx < row.Count ? row[idx] : string.Empty;

    private static string SanitizeSpecId(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.ToLowerInvariant())
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-')
            {
                sb.Append(ch);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
        }
        string clean = sb.ToString().Trim('-', '_');
        return string.IsNullOrEmpty(clean) ? "xlsx-spec" : clean;
    }

    private static string SanitizeXmlText(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c is '\t' or '\n' or '\r' || c >= 0x20)
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static string EscapeXmlText(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeXmlAttr(string s) =>
        EscapeXmlText(s).Replace("\"", "&quot;").Replace("'", "&apos;");

    private const int StyleDefault = 0;
    private const int StyleHeader = 1;
    private const int StyleDecimal2 = 2;
    private const int StyleInteger = 3;
    private const int StyleDecimal4 = 4;

    private static List<XlsxCell> HeaderRow(params string[] cols) =>
        cols.Select(c => new XlsxCell(false, 0.0, c, StyleHeader)).ToList();

    private readonly record struct XlsxCell(bool IsNumber, double NumberValue, string? TextValue, int StyleIndex)
    {
        public static XlsxCell Str(string text, int style = StyleDefault) => new(false, 0.0, text, style);
        public static XlsxCell Num(double value, int style = StyleDefault) => new(true, value, null, style);
        public static XlsxCell Int(long value) => new(true, value, null, StyleInteger);
    }
}
