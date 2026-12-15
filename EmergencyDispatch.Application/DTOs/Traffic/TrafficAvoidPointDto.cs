namespace EmergencyDispatch.Application.DTOs.Traffic;

/// <summary>
/// Điểm ùn tắc mà xe cứu hộ nên tránh khi chỉ đường: vị trí sự cố đang mở có ùn tắc đã được Điều phối viên xác nhận
/// (AiClassification.TrafficJamStatus = Confirmed). GET /api/traffic/avoid-points
/// </summary>
public class TrafficAvoidPointDto
{
    public Guid IncidentId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string LocationAddress { get; set; } = string.Empty;

    /// <summary>
    /// Thời điểm Điều phối viên xác nhận ùn tắc (UTC)
    /// </summary>
    public DateTime? ConfirmedAt { get; set; }
}
