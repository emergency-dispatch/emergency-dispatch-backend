namespace EmergencyDispatch.Application.DTOs.Ai;

/// <summary>Phan bo rieng cua mot classifier / Per-class scores from one classifier, not consensus confidence.</summary>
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
