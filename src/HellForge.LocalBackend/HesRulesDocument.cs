using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HellForge.LocalBackend;

internal sealed record HesRulesCompiled(string Id, int Version, EconomyRules Rules, string NormalizedOverlay);

internal sealed class HesRulesException(string code) : Exception(code)
{
    internal string Code { get; } = code;
}

// Versioned local rules overlay on Hmo5. Unknown, duplicate, negative, fractional or oversized input is refused whole.
internal static class HesRulesDocument
{
    internal const int Version = 1;
    internal const int MaxBytes = 16384;
    internal const int MaxRows = 64;
    internal const int MaxSteps = 64;
    internal const int MaxXp = 1_000_000;
    internal const int MaxR = 1_000_000;
    internal const int MaxPenalty = 10_000;
    internal const int MaxMedals = 100;

    internal static HesRulesCompiled Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new HesRulesException("empty");
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new HesRulesException("too_large");
        using var document = ParseJson(json);
        var fields = UniqueFields(document.RootElement, "invalid_shape");
        RejectUnknownRootFields(fields);
        ReadVersion(fields);
        int? penalty = null;
        if (fields.TryGetValue("civilianPenalty", out var penaltyElement))
            penalty = ReadInteger(penaltyElement, 0, MaxPenalty);
        var rows = fields.TryGetValue("rows", out var rowsElement) ? ParseRows(rowsElement) : [];
        var steps = fields.TryGetValue("steps", out var stepsElement) ? ParseSteps(stepsElement) : [];
        var compiled = EconomyRules.Hmo5.WithHesOverrides(rows, steps, penalty);
        var canonical = CanonicalRules(compiled);
        var rulesId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        var overlay = CanonicalOverlay(rows, steps, penalty);
        return new HesRulesCompiled(rulesId, Version, compiled, overlay);
    }

    static JsonDocument ParseJson(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { throw new HesRulesException("invalid_json"); }
    }

    static void RejectUnknownRootFields(Dictionary<string, JsonElement> fields)
    {
        foreach (var name in fields.Keys)
            if (name is not ("version" or "civilianPenalty" or "rows" or "steps"))
                throw new HesRulesException("unknown_field");
    }

    static void ReadVersion(Dictionary<string, JsonElement> fields)
    {
        if (!fields.TryGetValue("version", out var versionElement)) throw new HesRulesException("missing_field");
        if (versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out var version))
            throw new HesRulesException("unsupported_version");
        if (version != Version) throw new HesRulesException("unsupported_version");
    }

    static Dictionary<long, (int X, int R)> ParseRows(JsonElement rowsElement)
    {
        var rowFields = UniqueFields(rowsElement, "invalid_shape");
        if (rowFields.Count > MaxRows) throw new HesRulesException("too_many");
        var rows = new Dictionary<long, (int X, int R)>();
        foreach (var (key, value) in rowFields)
        {
            var rowId = ParseId(key);
            if (!EconomyRules.Hmo5.Rows.TryGetValue(rowId, out var rule) || rule.M > 0)
                throw new HesRulesException("unknown_id");
            rows.Add(rowId, ParseRowValue(value));
        }
        return rows;
    }

    static (int X, int R) ParseRowValue(JsonElement value)
    {
        var item = UniqueFields(value, "invalid_shape");
        foreach (var field in item.Keys)
            if (field is not ("xp" or "r")) throw new HesRulesException("unknown_field");
        if (!item.TryGetValue("xp", out var xpElement) || !item.TryGetValue("r", out var rElement))
            throw new HesRulesException("missing_field");
        return (ReadInteger(xpElement, 0, MaxXp), ReadInteger(rElement, 0, MaxR));
    }

    static Dictionary<long, int> ParseSteps(JsonElement stepsElement)
    {
        var stepFields = UniqueFields(stepsElement, "invalid_shape");
        if (stepFields.Count > MaxSteps) throw new HesRulesException("too_many");
        var steps = new Dictionary<long, int>();
        foreach (var (key, value) in stepFields)
        {
            var stepId = ParseId(key);
            if (!EconomyRules.Hmo5.Rows.TryGetValue(stepId, out var rule) || rule.M == 0 || rule.D is < 1 or > 10)
                throw new HesRulesException("unknown_id");
            steps.Add(stepId, ReadInteger(value, 0, MaxMedals));
        }
        return steps;
    }

    static Dictionary<string, JsonElement> UniqueFields(JsonElement element, string shapeError)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new HesRulesException(shapeError);
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!fields.TryAdd(property.Name, property.Value)) throw new HesRulesException("duplicate_key");
        return fields;
    }

    static long ParseId(string key)
    {
        if (!long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            id.ToString(CultureInfo.InvariantCulture) != key) throw new HesRulesException("unknown_id");
        return id;
    }

    static int ReadInteger(JsonElement element, int minimum, int maximum)
    {
        if (element.ValueKind != JsonValueKind.Number) throw new HesRulesException("not_integer");
        if (!element.TryGetInt64(out var value))
        {
            if (element.TryGetDecimal(out var number) && number != decimal.Truncate(number))
                throw new HesRulesException("not_integer");
            throw new HesRulesException("overflow");
        }
        if (value < minimum)
        {
            if (value < 0) throw new HesRulesException("negative");
            throw new HesRulesException("overflow");
        }
        if (value > maximum || value > int.MaxValue) throw new HesRulesException("overflow");
        return (int)value;
    }

    static string CanonicalOverlay(Dictionary<long, (int X, int R)> rows, Dictionary<long, int> steps, int? penalty)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            if (penalty is { } p) writer.WriteNumber("civilianPenalty", p);
            if (rows.Count > 0)
            {
                writer.WriteStartObject("rows");
                foreach (var (id, value) in rows.OrderBy(pair => pair.Key))
                {
                    writer.WriteStartObject(id.ToString(CultureInfo.InvariantCulture));
                    writer.WriteNumber("r", value.R);
                    writer.WriteNumber("xp", value.X);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
            }
            if (steps.Count > 0)
            {
                writer.WriteStartObject("steps");
                foreach (var (id, medals) in steps.OrderBy(pair => pair.Key))
                    writer.WriteNumber(id.ToString(CultureInfo.InvariantCulture), medals);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    static string CanonicalRules(EconomyRules rules)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("algorithm", "hes-rules-eval/1");
            writer.WriteNumber("version", Version);
            writer.WriteNumber("civilianPenalty", rules.CivilianPenalty);
            writer.WriteNumber("objectiveXp", rules.ObjectiveXP);
            writer.WriteNumber("requisitionPerLevel", rules.RequisitionPerLevel);
            WriteNumbers(writer, "factors", rules.Factors.Select(value => value.ToString(CultureInfo.InvariantCulture)));
            WriteNumbers(writer, "difficultyExperience", rules.DifficultyExperience.Select(value => value.ToString(CultureInfo.InvariantCulture)));
            WriteNumbers(writer, "difficultyMedals", rules.DifficultyMedals.Select(value => value.ToString(CultureInfo.InvariantCulture)));
            writer.WriteStartArray("rows");
            foreach (var (id, rule) in rules.Rows.OrderBy(pair => pair.Key))
            {
                writer.WriteStartArray();
                writer.WriteNumberValue(id);
                writer.WriteNumberValue(rule.X);
                writer.WriteNumberValue(rule.R);
                writer.WriteNumberValue(rule.D);
                writer.WriteNumberValue(rule.M);
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    static void WriteNumbers(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values) writer.WriteRawValue(value, skipInputValidation: true);
        writer.WriteEndArray();
    }
}
