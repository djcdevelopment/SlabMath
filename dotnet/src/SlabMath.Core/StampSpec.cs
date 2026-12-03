using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SlabMath.Core;

public enum SlabPrecision : uint
{
    Int4 = 4,
    Int8 = 8,
    Fp64 = 64
}

public static class SlabPrecisionExtensions
{
    public static string ToWireString(this SlabPrecision precision) => precision switch
    {
        SlabPrecision.Int4 => "int4",
        SlabPrecision.Int8 => "int8",
        SlabPrecision.Fp64 => "fp64",
        _ => throw new ArgumentOutOfRangeException(nameof(precision), precision, "Unsupported precision.")
    };

    public static SlabPrecision ParsePrecision(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return SlabPrecision.Int8;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "int4" => SlabPrecision.Int4,
            "int8" => SlabPrecision.Int8,
            "fp64" => SlabPrecision.Fp64,
            _ => throw new InvalidDataException($"Unsupported precision '{value}'. Expected 'int4', 'int8', or 'fp64'.")
        };
    }

    public static SlabPrecision FromCode(uint code) => code switch
    {
        4 => SlabPrecision.Int4,
        8 => SlabPrecision.Int8,
        64 => SlabPrecision.Fp64,
        _ => throw new InvalidDataException($"Unsupported binary precision code {code}. Expected 4, 8, or 64.")
    };
}

public sealed partial class StampSpec
{
    public const string CurrentSchemaVersion = "slabmath.stamp-spec.v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public string SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Precision { get; set; } = "int8";
    public int MaxPermutations { get; set; } = 65536;
    public List<string> PrimaryObjectives { get; set; } = [];
    public List<WheelSpec> Wheels { get; set; } = [];
    public List<DerivedFeatureSpec> DerivedFeatures { get; set; } = [];
    public List<RuleSpec> Rules { get; set; } = [];

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SpecIdRegex();

    public SlabPrecision GetPrecision() => SlabPrecisionExtensions.ParsePrecision(Precision);

    public void Validate()
    {
        if (!string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Invalid schemaVersion '{SchemaVersion}'. Expected '{CurrentSchemaVersion}'.");
        }

        if (string.IsNullOrWhiteSpace(Id) || !SpecIdRegex().IsMatch(Id))
        {
            throw new InvalidDataException($"Invalid spec id '{Id}'. Must match ^[a-z0-9][a-z0-9_-]*$.");
        }

        if (string.IsNullOrWhiteSpace(Title))
        {
            throw new InvalidDataException("Spec 'title' must be non-empty.");
        }

        _ = GetPrecision();

        if (MaxPermutations is < 1 or > 262144)
        {
            throw new InvalidDataException($"maxPermutations={MaxPermutations} out of valid range [1, 262144].");
        }

        if (Wheels is null || Wheels.Count < 1)
        {
            throw new InvalidDataException("Spec must define at least 1 wheel.");
        }

        var wheelIds = new HashSet<string>(StringComparer.Ordinal);
        var featureNames = new HashSet<string>(StringComparer.Ordinal) { "const_one" };

        foreach (var wheel in Wheels)
        {
            if (string.IsNullOrWhiteSpace(wheel.Id))
            {
                throw new InvalidDataException("Every wheel must have a non-empty 'id'.");
            }
            if (!wheelIds.Add(wheel.Id))
            {
                throw new InvalidDataException($"Duplicate wheel id '{wheel.Id}'.");
            }
            if (string.IsNullOrWhiteSpace(wheel.Label))
            {
                throw new InvalidDataException($"Wheel '{wheel.Id}' must have a non-empty 'label'.");
            }

            switch (wheel.Kind)
            {
                case "category":
                    if (wheel.Options is null || wheel.Options.Count < 1)
                    {
                        throw new InvalidDataException($"Category wheel '{wheel.Id}' must have at least 1 option.");
                    }
                    var optVals = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var opt in wheel.Options)
                    {
                        if (string.IsNullOrWhiteSpace(opt.Value))
                        {
                            throw new InvalidDataException($"Wheel '{wheel.Id}' contains an option with empty 'value'.");
                        }
                        if (!optVals.Add(opt.Value))
                        {
                            throw new InvalidDataException($"Wheel '{wheel.Id}' contains duplicate option value '{opt.Value}'.");
                        }
                        if (string.IsNullOrWhiteSpace(opt.Label))
                        {
                            opt.Label = opt.Value;
                        }
                        featureNames.Add($"{wheel.Id}={opt.Value}");
                    }
                    featureNames.Add(wheel.Id);
                    break;

                case "date_range":
                    if (string.IsNullOrWhiteSpace(wheel.Start))
                    {
                        throw new InvalidDataException($"Date-range wheel '{wheel.Id}' requires 'start'.");
                    }
                    if (wheel.Step is not ("month" or "quarter" or "week"))
                    {
                        throw new InvalidDataException($"Date-range wheel '{wheel.Id}' has invalid step '{wheel.Step}'. Expected month|quarter|week.");
                    }
                    if (wheel.Count is null or < 1 or > 52)
                    {
                        throw new InvalidDataException($"Date-range wheel '{wheel.Id}' count must be in [1, 52].");
                    }
                    featureNames.Add(wheel.Id);
                    featureNames.Add($"{wheel.Id}__peak");
                    break;

                case "value_range":
                    if (wheel.Min is null || wheel.Max is null)
                    {
                        throw new InvalidDataException($"Value-range wheel '{wheel.Id}' requires 'min' and 'max'.");
                    }
                    if (wheel.Steps is null or < 1 or > 64)
                    {
                        throw new InvalidDataException($"Value-range wheel '{wheel.Id}' steps must be in [1, 64].");
                    }
                    featureNames.Add(wheel.Id);
                    break;

                default:
                    throw new InvalidDataException($"Wheel '{wheel.Id}' has invalid kind '{wheel.Kind}'. Expected category|date_range|value_range.");
            }
        }

        DerivedFeatures ??= [];
        foreach (var df in DerivedFeatures)
        {
            if (string.IsNullOrWhiteSpace(df.Id))
            {
                throw new InvalidDataException("Every derived feature must have a non-empty 'id'.");
            }
            if (!featureNames.Add(df.Id))
            {
                throw new InvalidDataException($"Derived feature id '{df.Id}' collides with an existing feature.");
            }
            if (df.Args is null)
            {
                throw new InvalidDataException($"Derived feature '{df.Id}' requires 'args'.");
            }

            int requiredArgs = df.Op switch
            {
                "product" or "scaled_diff" or "ratio" => 2,
                "net_revenue" => 3,
                "step_gt" or "step_lt" => 1,
                _ => throw new InvalidDataException($"Derived feature '{df.Id}' has unsupported op '{df.Op}'.")
            };

            if (df.Args.Count != requiredArgs)
            {
                throw new InvalidDataException($"Derived feature '{df.Id}' (op='{df.Op}') requires {requiredArgs} args, got {df.Args.Count}.");
            }

            foreach (var arg in df.Args)
            {
                if (!featureNames.Contains(arg))
                {
                    throw new InvalidDataException($"Derived feature '{df.Id}' references unknown feature '{arg}'.");
                }
            }

            if (df.Op is "step_gt" or "step_lt" && df.Threshold is null)
            {
                throw new InvalidDataException($"Derived feature '{df.Id}' (op='{df.Op}') requires 'threshold'.");
            }
        }

        if (Rules is null || Rules.Count < 2)
        {
            throw new InvalidDataException("Spec must define at least 2 rules.");
        }

        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                throw new InvalidDataException("Every rule must have a non-empty 'id'.");
            }
            if (!ruleIds.Add(rule.Id))
            {
                throw new InvalidDataException($"Duplicate rule id '{rule.Id}'.");
            }
            if (string.IsNullOrWhiteSpace(rule.Label))
            {
                throw new InvalidDataException($"Rule '{rule.Id}' must have a non-empty 'label'.");
            }
            if (rule.Goal is not ("maximize" or "minimize" or "track"))
            {
                throw new InvalidDataException($"Rule '{rule.Id}' has invalid goal '{rule.Goal}'. Expected maximize|minimize|track.");
            }
            rule.Weights ??= new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var feat in rule.Weights.Keys)
            {
                if (!featureNames.Contains(feat))
                {
                    throw new InvalidDataException($"Rule '{rule.Id}' references unknown feature '{feat}' in weights.");
                }
            }
            if (rule.Constraint is { Min: not null, Max: not null } c && c.Min.Value > c.Max.Value)
            {
                throw new InvalidDataException($"Rule '{rule.Id}' constraint min ({c.Min.Value}) > max ({c.Max.Value}).");
            }
        }

        if (PrimaryObjectives is null || PrimaryObjectives.Count != 2)
        {
            throw new InvalidDataException("Spec 'primaryObjectives' must contain exactly 2 rule IDs.");
        }

        foreach (var obj in PrimaryObjectives)
        {
            if (!ruleIds.Contains(obj))
            {
                throw new InvalidDataException($"Primary objective '{obj}' does not match any rule id.");
            }
        }
    }

    public static StampSpec FromJson(string json)
    {
        var spec = JsonSerializer.Deserialize<StampSpec>(json, JsonOptions)
            ?? throw new InvalidDataException("Failed to deserialize StampSpec JSON (null root).");
        spec.Validate();
        return spec;
    }

    public static StampSpec LoadJson(string path) => FromJson(File.ReadAllText(path));

    public string ToJson(bool indented = true)
    {
        Validate();
        return JsonSerializer.Serialize(this, indented ? JsonOptions : CompactJsonOptions);
    }

    public void SaveJson(string path, bool indented = true)
    {
        EnsureParentDirectory(path);
        File.WriteAllText(path, ToJson(indented));
    }

    public static StampSpec FromXml(string xml)
    {
        var doc = XDocument.Parse(xml, LoadOptions.None);
        var root = doc.Root ?? throw new InvalidDataException("XML document has no root element.");
        if (!string.Equals(root.Name.LocalName, "StampSpec", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Expected root element <StampSpec>, found <{root.Name.LocalName}>.");
        }

        var spec = new StampSpec
        {
            SchemaVersion = (string?)root.Attribute("schemaVersion") ?? CurrentSchemaVersion,
            Id = (string?)root.Attribute("id") ?? string.Empty,
            Precision = (string?)root.Attribute("precision") ?? "int8",
            MaxPermutations = ParseOptionalInt(root.Attribute("maxPermutations")) ?? 65536,
            Title = (string?)root.Element("Title") ?? string.Empty,
            Description = (string?)root.Element("Description") ?? string.Empty
        };

        var primaryEl = root.Element("PrimaryObjectives");
        if (primaryEl is not null)
        {
            foreach (var objEl in primaryEl.Elements("Objective"))
            {
                var text = objEl.Value.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    spec.PrimaryObjectives.Add(text);
                }
            }
        }

        var wheelsEl = root.Element("Wheels");
        if (wheelsEl is not null)
        {
            foreach (var wEl in wheelsEl.Elements("Wheel"))
            {
                var wheel = new WheelSpec
                {
                    Id = (string?)wEl.Attribute("id") ?? string.Empty,
                    Label = (string?)wEl.Attribute("label") ?? string.Empty,
                    Kind = (string?)wEl.Attribute("kind") ?? string.Empty,
                    Unit = (string?)wEl.Attribute("unit"),
                    Start = (string?)wEl.Attribute("start"),
                    Step = (string?)wEl.Attribute("step"),
                    Count = ParseOptionalInt(wEl.Attribute("count")),
                    Min = ParseOptionalDouble(wEl.Attribute("min")),
                    Max = ParseOptionalDouble(wEl.Attribute("max")),
                    Steps = ParseOptionalInt(wEl.Attribute("steps"))
                };

                var optEls = wEl.Elements("Option").ToList();
                if (optEls.Count > 0)
                {
                    wheel.Options = [];
                    foreach (var oEl in optEls)
                    {
                        wheel.Options.Add(new WheelOption
                        {
                            Value = (string?)oEl.Attribute("value") ?? string.Empty,
                            Label = (string?)oEl.Attribute("label") ?? string.Empty,
                            Numeric = ParseOptionalDouble(oEl.Attribute("numeric"))
                        });
                    }
                }

                spec.Wheels.Add(wheel);
            }
        }

        var derivedEl = root.Element("DerivedFeatures");
        if (derivedEl is not null)
        {
            foreach (var dEl in derivedEl.Elements("Derived"))
            {
                var argsRaw = (string?)dEl.Attribute("args") ?? string.Empty;
                var args = argsRaw
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();

                spec.DerivedFeatures.Add(new DerivedFeatureSpec
                {
                    Id = (string?)dEl.Attribute("id") ?? string.Empty,
                    Label = (string?)dEl.Attribute("label") ?? string.Empty,
                    Op = (string?)dEl.Attribute("op") ?? string.Empty,
                    Args = args,
                    Threshold = ParseOptionalDouble(dEl.Attribute("threshold"))
                });
            }
        }

        var rulesEl = root.Element("Rules");
        if (rulesEl is not null)
        {
            foreach (var rEl in rulesEl.Elements("Rule"))
            {
                var minVal = ParseOptionalDouble(rEl.Attribute("min"));
                var maxVal = ParseOptionalDouble(rEl.Attribute("max"));

                var rule = new RuleSpec
                {
                    Id = (string?)rEl.Attribute("id") ?? string.Empty,
                    Label = (string?)rEl.Attribute("label") ?? string.Empty,
                    Unit = (string?)rEl.Attribute("unit") ?? string.Empty,
                    Goal = (string?)rEl.Attribute("goal") ?? string.Empty,
                    Bias = ParseOptionalDouble(rEl.Attribute("bias")) ?? 0.0,
                    Constraint = (minVal is not null || maxVal is not null)
                        ? new RuleConstraint { Min = minVal, Max = maxVal }
                        : null,
                    Weights = new Dictionary<string, double>(StringComparer.Ordinal)
                };

                foreach (var wtEl in rEl.Elements("Weight"))
                {
                    var feat = (string?)wtEl.Attribute("feature")
                        ?? throw new InvalidDataException($"Rule '{rule.Id}' contains a <Weight> without 'feature' attribute.");
                    var val = ParseOptionalDouble(wtEl.Attribute("value"))
                        ?? throw new InvalidDataException($"Rule '{rule.Id}' weight '{feat}' missing numeric 'value'.");
                    rule.Weights[feat] = val;
                }

                spec.Rules.Add(rule);
            }
        }

        spec.Validate();
        return spec;
    }

    public static StampSpec LoadXml(string path) => FromXml(File.ReadAllText(path));

    public string ToXml()
    {
        Validate();
        var root = new XElement("StampSpec",
            new XAttribute("schemaVersion", SchemaVersion),
            new XAttribute("id", Id),
            new XAttribute("precision", Precision),
            new XAttribute("maxPermutations", MaxPermutations.ToString(CultureInfo.InvariantCulture)),
            new XElement("Title", Title),
            new XElement("Description", Description ?? string.Empty),
            new XElement("PrimaryObjectives",
                PrimaryObjectives.Select(o => new XElement("Objective", o))),
            new XElement("Wheels",
                Wheels.Select(BuildWheelElement)),
            new XElement("DerivedFeatures",
                DerivedFeatures.Select(BuildDerivedElement)),
            new XElement("Rules",
                Rules.Select(BuildRuleElement))
        );

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        using var sw = new Utf8StringWriter();
        doc.Save(sw, SaveOptions.None);
        return sw.ToString();
    }

    public void SaveXml(string path)
    {
        EnsureParentDirectory(path);
        File.WriteAllText(path, ToXml());
    }

    public static StampSpec LoadFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".json" => LoadJson(path),
            ".xml" => LoadXml(path),
            ".xlsx" => XlsxWorkbookIo.ReadStampSpec(path),
            _ => throw new InvalidDataException($"Unsupported input file extension '{ext}'. Expected .json, .xml, or .xlsx.")
        };
    }

    public void SaveFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".json":
                SaveJson(path);
                break;
            case ".xml":
                SaveXml(path);
                break;
            case ".xlsx":
                XlsxWorkbookIo.WriteStampSpec(path, this);
                break;
            default:
                throw new InvalidDataException($"Unsupported output file extension '{ext}'. Expected .json, .xml, or .xlsx.");
        }
    }

    private static XElement BuildWheelElement(WheelSpec w)
    {
        var el = new XElement("Wheel",
            new XAttribute("id", w.Id),
            new XAttribute("label", w.Label),
            new XAttribute("kind", w.Kind));

        if (w.Kind == "category" && w.Options is not null)
        {
            foreach (var opt in w.Options)
            {
                var optEl = new XElement("Option",
                    new XAttribute("value", opt.Value),
                    new XAttribute("label", opt.Label));
                if (opt.Numeric.HasValue)
                {
                    optEl.Add(new XAttribute("numeric", FormatDouble(opt.Numeric.Value)));
                }
                el.Add(optEl);
            }
        }
        else if (w.Kind == "date_range")
        {
            if (w.Start is not null) el.Add(new XAttribute("start", w.Start));
            if (w.Step is not null) el.Add(new XAttribute("step", w.Step));
            if (w.Count.HasValue) el.Add(new XAttribute("count", w.Count.Value.ToString(CultureInfo.InvariantCulture)));
        }
        else if (w.Kind == "value_range")
        {
            if (w.Min.HasValue) el.Add(new XAttribute("min", FormatDouble(w.Min.Value)));
            if (w.Max.HasValue) el.Add(new XAttribute("max", FormatDouble(w.Max.Value)));
            if (w.Steps.HasValue) el.Add(new XAttribute("steps", w.Steps.Value.ToString(CultureInfo.InvariantCulture)));
        }

        if (!string.IsNullOrEmpty(w.Unit))
        {
            el.Add(new XAttribute("unit", w.Unit));
        }

        return el;
    }

    private static XElement BuildDerivedElement(DerivedFeatureSpec df)
    {
        var el = new XElement("Derived",
            new XAttribute("id", df.Id),
            new XAttribute("label", df.Label),
            new XAttribute("op", df.Op),
            new XAttribute("args", string.Join(",", df.Args)));

        if (df.Threshold.HasValue)
        {
            el.Add(new XAttribute("threshold", FormatDouble(df.Threshold.Value)));
        }

        return el;
    }

    private static XElement BuildRuleElement(RuleSpec r)
    {
        var el = new XElement("Rule",
            new XAttribute("id", r.Id),
            new XAttribute("label", r.Label),
            new XAttribute("unit", r.Unit ?? string.Empty),
            new XAttribute("goal", r.Goal),
            new XAttribute("bias", FormatDouble(r.Bias)));

        if (r.Constraint?.Min is double minVal)
        {
            el.Add(new XAttribute("min", FormatDouble(minVal)));
        }

        if (r.Constraint?.Max is double maxVal)
        {
            el.Add(new XAttribute("max", FormatDouble(maxVal)));
        }

        foreach (var kv in r.Weights)
        {
            el.Add(new XElement("Weight",
                new XAttribute("feature", kv.Key),
                new XAttribute("value", FormatDouble(kv.Value))));
        }

        return el;
    }

    internal static string FormatDouble(double v) =>
        v.ToString("G17", CultureInfo.InvariantCulture);

    internal static void EnsureParentDirectory(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static int? ParseOptionalInt(XAttribute? attr)
    {
        if (attr is null || string.IsNullOrWhiteSpace(attr.Value))
        {
            return null;
        }
        return int.Parse(attr.Value.Trim(), CultureInfo.InvariantCulture);
    }

    private static double? ParseOptionalDouble(XAttribute? attr)
    {
        if (attr is null || string.IsNullOrWhiteSpace(attr.Value))
        {
            return null;
        }
        return double.Parse(attr.Value.Trim(), CultureInfo.InvariantCulture);
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
    }
}

public sealed class WheelSpec
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string? Unit { get; set; }
    public List<WheelOption>? Options { get; set; }
    public string? Start { get; set; }
    public string? Step { get; set; }
    public int? Count { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public int? Steps { get; set; }
}

public sealed class WheelOption
{
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public double? Numeric { get; set; }
}

public sealed class DerivedFeatureSpec
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Op { get; set; } = string.Empty;
    public List<string> Args { get; set; } = [];
    public double? Threshold { get; set; }
}

public sealed class RuleSpec
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public string Goal { get; set; } = "maximize";
    public double Bias { get; set; }
    public Dictionary<string, double> Weights { get; set; } = new(StringComparer.Ordinal);
    public RuleConstraint? Constraint { get; set; }
}

public sealed class RuleConstraint
{
    public double? Min { get; set; }
    public double? Max { get; set; }
}
