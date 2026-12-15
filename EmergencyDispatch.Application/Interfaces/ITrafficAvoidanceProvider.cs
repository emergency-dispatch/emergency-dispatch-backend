using EmergencyDispatch.Application.DTOs.Traffic;

namespace EmergencyDispatch.Application.Interfaces;

/// <summary>
/// Danh sách điểm ùn tắc đã được Điều phối viên xác nhận, dùng để chỉ đường tránh (cache ngắn hạn)
/// </summary>
public interface ITrafficAvoidanceProvider
{
    Task<IReadOnlyList<TrafficAvoidPointDto>> GetAvoidPointsAsync(CancellationToken cancellationToken = default);
}
