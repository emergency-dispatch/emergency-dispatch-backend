using EmergencyDispatch.Application.DTOs.Traffic;
using EmergencyDispatch.Application.Interfaces;
using EmergencyDispatch.Domain.Enums;
using EmergencyDispatch.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace EmergencyDispatch.Infrastructure.Services;

/// <summary>
/// Điểm ùn tắc đã xác nhận: sự cố còn mở (chưa xong / hủy / gom) có TrafficJamStatus = Confirmed.
/// Singleton (dùng chung với OsrmRoutingService), mỗi lần đọc DB tạo scope riêng; cache 20 giây.
/// </summary>
public class TrafficAvoidanceProvider : ITrafficAvoidanceProvider
{
    private const string CacheKey = "traffic-avoid-points";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(20);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMemoryCache _cache;

    public TrafficAvoidanceProvider(IServiceScopeFactory scopeFactory, IMemoryCache cache)
    {
        _scopeFactory = scopeFactory;
        _cache = cache;
    }

    public async Task<IReadOnlyList<TrafficAvoidPointDto>> GetAvoidPointsAsync(CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(CacheKey, out IReadOnlyList<TrafficAvoidPointDto>? cached) && cached != null)
        {
            return cached;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var points = await db.Incidents.AsNoTracking()
            .Where(i => i.AiClassification != null
                        && i.AiClassification.TrafficJamStatus == TrafficJamStatus.Confirmed
                        && i.Status != IncidentStatus.Completed
                        && i.Status != IncidentStatus.Cancelled
                        && i.Status != IncidentStatus.Linked)
            .OrderByDescending(i => i.AiClassification!.TrafficJamVerifiedAt)
            .Take(50)
            .Select(i => new TrafficAvoidPointDto
            {
                IncidentId = i.Id,
                Latitude = i.Latitude,
                Longitude = i.Longitude,
                LocationAddress = i.LocationAddress,
                ConfirmedAt = i.AiClassification!.TrafficJamVerifiedAt
            })
            .ToListAsync(cancellationToken);

        _cache.Set(CacheKey, (IReadOnlyList<TrafficAvoidPointDto>)points, CacheDuration);
        return points;
    }
}
