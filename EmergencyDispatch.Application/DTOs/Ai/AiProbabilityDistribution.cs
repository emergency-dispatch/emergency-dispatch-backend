using System.Text.Json;

namespace EmergencyDispatch.Application.DTOs.Ai;

/// <summary>Validates complete classifier distributions; vehicle counts and heuristic scores are not probabilities.</summary>
public static class AiProbabilityDistribution
{
    private static readonly HashSet<string> ThreeClasses = new(StringComparer.Ordinal)
        { "fire", "accident", "none" };
    private static readonly HashSet<string> SevenClasses = new(StringComparer.Ordinal)
        { "fire_l1", "fire_l2", "fire_l3", "accident_l1", "accident_l2", "accident_l3", "none" };

    public static Dictionary<string, double>? Validate(IReadOnlyDictionary<string, double>? values)
    {
        if (values == null || values.Count is not (3 or 7)) return null;
        var labels = values.Keys.Select(CanonicalLabel).ToArray();
        var expected = values.Count == 3 ? ThreeClasses : SevenClasses;
        if (labels.Distinct(StringComparer.Ordinal).Count() != values.Count || !expected.SetEquals(labels)) return null;
        if (values.Values.Any(v => !double.IsFinite(v) || v < 0 || v > 1)) return null;
        // Allow numeric/serialization rounding, without rescaling or inventing missing classes.
        if (Math.Abs(values.Values.Sum() - 1) > 0.001) return null;
        return values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
    }

    public static Dictionary<string, double>? Read(JsonElement model)
    {
        if (!model.TryGetProperty("all_probabilities", out var raw) || raw.ValueKind != JsonValueKind.Object) return null;
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var p in raw.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out var score) || !values.TryAdd(p.Name, score))
                return null;
        }
        return Validate(values);
    }

    public static Dictionary<string, double>? GroupByIncidentType(IReadOnlyDictionary<string, double>? values)
    {
        var valid = Validate(values);
        if (valid == null) return null;
        var grouped = new Dictionary<string, double> { ["fire"] = 0, ["accident"] = 0, ["none"] = 0 };
        foreach (var (label, score) in valid)
        {
            var key = CanonicalLabel(label);
            grouped[key.StartsWith("fire", StringComparison.Ordinal) ? "fire"
                : key.StartsWith("accident", StringComparison.Ordinal) ? "accident" : "none"] += score;
        }
        return grouped;
    }

    /// <summary>Compatibility entry point for existing YOLO clients.</summary>
    public static List<AiModelProbabilityDto> ReadYoloModels(string? rawResponse) => ReadModels(rawResponse);

    /// <summary>Reads classifier/VLM scores from stored raw JSON and Dual-Engine envelopes.</summary>
    public static List<AiModelProbabilityDto> ReadModels(string? rawResponse)
    {
        var results = new List<AiModelProbabilityDto>();
        if (string.IsNullOrWhiteSpace(rawResponse)) return results;
        try
        {
            using var doc = JsonDocument.Parse(rawResponse);
            ReadEnvelope(doc.RootElement, results, 0);
        }
        catch (JsonException) { /* Old reports can contain non-JSON diagnostics. */ }
        return results;
    }

    public static List<AiModelProbabilityDto> Collect(string? rawResponse, IEnumerable<AiModelVoteDto>? votes)
    {
        var results = ReadModels(rawResponse);
        foreach (var vote in votes ?? Enumerable.Empty<AiModelVoteDto>())
        {
            if (!vote.IsAvailable || Validate(vote.AllProbabilities) is not { } scores) continue;
            results.Add(new AiModelProbabilityDto
            {
                Model = vote.Model,
                ProbabilitySource = vote.ProbabilitySource ?? vote.ConfidenceSource ?? "softmax",
                AllProbabilities = scores
            });
        }
        return results.GroupBy(p => p.Model, StringComparer.Ordinal).Select(g => g.First()).ToList();
    }

    private static void ReadEnvelope(JsonElement root, List<AiModelProbabilityDto> results, int depth)
    {
        if (depth > 2 || root.ValueKind != JsonValueKind.Object) return;
        // Only measured local VLM scores, never self-reported cloud percentages.
        if (root.TryGetProperty("probability_source", out var source)
            && source.ValueKind == JsonValueKind.String && source.GetString() == "logprob-label-sequence"
            && Read(root) is { } triageScores)
        {
            results.Add(new AiModelProbabilityDto
            {
                Model = "TriageVL-3B", ProbabilitySource = "logprob-label-sequence", AllProbabilities = triageScores
            });
        }
        if (root.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
        {
            foreach (var model in models.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object
                    || !model.TryGetProperty("is_available", out var available) || available.ValueKind != JsonValueKind.True
                    || (model.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(error.GetString()))
                    || (model.TryGetProperty("model_task", out var task) && task.ValueKind == JsonValueKind.String
                        && task.GetString() != "classify")
                    || Read(model) is not { } scores) continue;
                results.Add(new AiModelProbabilityDto
                {
                    Model = model.TryGetProperty("model_name", out var name) && name.ValueKind == JsonValueKind.String
                        ? name.GetString() ?? "YOLO" : "YOLO",
                    AllProbabilities = scores
                });
            }
        }
        foreach (var engine in new[] { "yolo", "qwen" })
        {
            if (!root.TryGetProperty(engine, out var value) || value.ValueKind != JsonValueKind.Object
                || !value.TryGetProperty("rawResponse", out var nested)) continue;
            if (nested.ValueKind == JsonValueKind.Object) ReadEnvelope(nested, results, depth + 1);
            else if (nested.ValueKind == JsonValueKind.String)
            {
                try
                {
                    using var doc = JsonDocument.Parse(nested.GetString() ?? "{}");
                    ReadEnvelope(doc.RootElement, results, depth + 1);
                }
                catch (JsonException) { }
            }
        }
    }

    private static string CanonicalLabel(string label)
        => label.Trim().ToLowerInvariant() is "reject" ? "none" : label.Trim().ToLowerInvariant();
}
