namespace EmergencyDispatch.Application.DTOs.Ai;

/// <summary>Per-model class scores for display; not consensus or auto-dispatch confidence.</summary>
public class AiModelProbabilityDto
{
    public string Model { get; set; } = string.Empty;
    public string ProbabilitySource { get; set; } = "softmax";

    /// <summary>Original 3/7 class scores in [0,1]. Null when unavailable; never reconstruct from top-1.</summary>
    public Dictionary<string, double>? AllProbabilities { get; set; }

    /// <summary>fire / accident / none; seven-class levels are summed and reject maps to none.</summary>
    public Dictionary<string, double>? IncidentTypeProbabilities
        => AiProbabilityDistribution.GroupByIncidentType(AllProbabilities);
}
