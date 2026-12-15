using System.Globalization;
using System.Text;
using System.Text.Json;
using EmergencyDispatch.Application.DTOs.Dispatch;
using EmergencyDispatch.Application.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EmergencyDispatch.Infrastructure.Services;

/// <summary>
/// Chỉ đường theo đường bộ bằng OSRM (API /route và /table).
/// Dùng được với máy chủ demo công cộng hoặc OSRM tự host (Docker, bản đồ Việt Nam) — chỉ cần đổi Routing:OsrmBaseUrl.
/// Tránh ùn tắc: khi có điểm ùn tắc đã được Điều phối viên xác nhận nằm trên tuyến ngắn nhất, xin thêm tuyến thay thế
/// (alternatives) rồi thử đi vòng qua một điểm trung gian lệch sang hai bên điểm ùn tắc; chọn tuyến nhanh nhất không đi qua điểm nào.
/// Điểm ùn tắc ngay cạnh điểm xuất phát / đích (thường chính là sự cố xe đang tới) không tránh.
/// </summary>
public class OsrmRoutingService : IRoutingService
{
    public const string HttpClientName = "Routing";
    public const string DefaultBaseUrl = "https://router.project-osrm.org";

    // Vận tốc trung bình nội khu khi phải ước lượng theo chim bay
    private const double FallbackSpeedKmh = 35.0;
    private static readonly TimeSpan RouteCacheDuration = TimeSpan.FromSeconds(60);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<OsrmRoutingService> _logger;
    private readonly string _baseUrl;
    private readonly ITrafficAvoidanceProvider? _avoidance;
    private readonly double _avoidRadiusMeters;
    private readonly double _endpointClearanceMeters;
    private readonly double _detourOffsetMeters;

    public OsrmRoutingService(IHttpClientFactory httpClientFactory, IMemoryCache cache, IConfiguration configuration, ILogger<OsrmRoutingService> logger,
        ITrafficAvoidanceProvider? avoidance = null)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
        _baseUrl = (configuration["Routing:OsrmBaseUrl"] ?? DefaultBaseUrl).TrimEnd('/');
        _avoidance = avoidance;
        // Tuyến đi cách điểm ùn tắc dưới bán kính này coi là đi qua
        _avoidRadiusMeters = PositiveOr(configuration["Routing:AvoidRadiusMeters"], 150);
        // Điểm ùn tắc cách điểm xuất phát / đích dưới khoảng này không tránh (xe phải tới đó)
        _endpointClearanceMeters = PositiveOr(configuration["Routing:AvoidEndpointClearanceMeters"], 300);
        // Điểm trung gian để đi vòng: lệch sang hai bên điểm ùn tắc một khoảng này
        _detourOffsetMeters = PositiveOr(configuration["Routing:AvoidDetourOffsetMeters"], 500);
    }

    private static double PositiveOr(string? value, double fallback)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;

    private static string Coord(double lat, double lng) => string.Create(CultureInfo.InvariantCulture, $"{lng:F6},{lat:F6}");

    public Task<RouteResult> GetRouteAsync(double fromLat, double fromLng, double toLat, double toLng, CancellationToken cancellationToken = default)
        => FetchRouteAsync(fromLat, fromLng, toLat, toLng, includeSteps: false, cancellationToken);

    public Task<RouteResult> GetNavigationRouteAsync(double fromLat, double fromLng, double toLat, double toLng, CancellationToken cancellationToken = default)
        => FetchRouteAsync(fromLat, fromLng, toLat, toLng, includeSteps: true, cancellationToken);

    private async Task<RouteResult> FetchRouteAsync(double fromLat, double fromLng, double toLat, double toLng, bool includeSteps, CancellationToken cancellationToken)
    {
        var avoid = await RelevantAvoidPointsAsync(fromLat, fromLng, toLat, toLng, cancellationToken);

        // Làm tròn 4 chữ số (~11 m) để các lần gọi liên tiếp khi xe đứng yên dùng lại kết quả; đổi danh sách điểm ùn tắc thì tính lại
        var key = string.Create(CultureInfo.InvariantCulture, $"route{(includeSteps ? "+steps" : "")}:{fromLat:F4},{fromLng:F4}:{toLat:F4},{toLng:F4}")
                  + (avoid.Count == 0 ? "" : ":avoid=" + string.Join('|', avoid.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Lat:F4},{p.Lng:F4}"))));
        if (_cache.TryGetValue(key, out RouteResult? cached) && cached != null)
        {
            return cached;
        }

        var steps = includeSteps ? "&steps=true" : "";
        var direct = $"{Coord(fromLat, fromLng)};{Coord(toLat, toLng)}";
        var candidates = await RequestRoutesAsync(direct + "?overview=full&geometries=geojson" + steps + (avoid.Count > 0 ? "&alternatives=3" : ""),
            includeSteps, cancellationToken);
        if (candidates == null)
        {
            return Approximate(fromLat, fromLng, toLat, toLng);
        }

        RouteResult result;
        if (avoid.Count == 0)
        {
            result = candidates[0];
        }
        else
        {
            var scored = candidates.Select(r => (Route: r, Hits: HitPoints(r.Points, avoid))).ToList();
            var primaryHits = scored[0].Hits;

            // Mọi tuyến OSRM gợi ý đều đi qua ùn tắc → thử đi vòng qua điểm trung gian lệch hai bên điểm ùn tắc đầu tiên
            if (primaryHits.Count > 0 && scored.All(c => c.Hits.Count > 0))
            {
                foreach (var via in DetourVias(fromLat, fromLng, toLat, toLng, primaryHits[0]))
                {
                    var detour = await RequestRoutesAsync(
                        $"{Coord(fromLat, fromLng)};{Coord(via.Lat, via.Lng)};{Coord(toLat, toLng)}?overview=full&geometries=geojson" + steps,
                        includeSteps, cancellationToken);
                    if (detour != null) scored.Add((detour[0], HitPoints(detour[0].Points, avoid)));
                }
            }

            var best = scored.OrderBy(c => c.Hits.Count).ThenBy(c => c.Route.DurationMinutes).First();
            var rerouted = primaryHits.Count > 0 && best.Hits.Count < primaryHits.Count;
            if (primaryHits.Count > 0)
            {
                _logger.LogInformation("Tuyến ngắn nhất đi qua {Hits} điểm ùn tắc đã xác nhận; chọn tuyến còn {Left} điểm ({Minutes} phút).",
                    primaryHits.Count, best.Hits.Count, best.Route.DurationMinutes);
            }

            result = new RouteResult
            {
                Points = best.Route.Points,
                DistanceKm = best.Route.DistanceKm,
                DurationMinutes = best.Route.DurationMinutes,
                IsApproximate = false,
                Steps = best.Route.Steps,
                ReroutedAroundTrafficJam = rerouted,
                TrafficJamsOnRoute = best.Hits.Count
            };
        }

        _cache.Set(key, result, RouteCacheDuration);
        return result;
    }

    /// <summary>
    /// Gọi OSRM /route; trả các tuyến (tuyến chính đứng đầu) hoặc null nếu máy chủ lỗi / không có tuyến
    /// </summary>
    private async Task<List<RouteResult>?> RequestRoutesAsync(string pathAndQuery, bool includeSteps, CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync($"{_baseUrl}/route/v1/driving/{pathAndQuery}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("OSRM /route trả về {Status}", (int)response.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (!doc.RootElement.TryGetProperty("routes", out var routes) || routes.GetArrayLength() == 0)
            {
                return null;
            }

            return routes.EnumerateArray().Select(route => new RouteResult
            {
                Points = route.GetProperty("geometry").GetProperty("coordinates").EnumerateArray()
                    .Select(c => new RoutePointDto(Math.Round(c[1].GetDouble(), 6), Math.Round(c[0].GetDouble(), 6)))
                    .ToList(),
                DistanceKm = Math.Round(route.GetProperty("distance").GetDouble() / 1000.0, 3),
                DurationMinutes = Math.Round(route.GetProperty("duration").GetDouble() / 60.0, 1),
                IsApproximate = false,
                Steps = includeSteps ? ParseSteps(route) : new List<RouteStepDto>()
            }).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Không gọi được máy chủ chỉ đường {Url}: {Message}", _baseUrl, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Điểm ùn tắc cần tránh cho chặng này: bỏ các điểm sát điểm xuất phát / đích. Lỗi đọc danh sách → không tránh (vẫn chỉ đường được)
    /// </summary>
    private async Task<List<(double Lat, double Lng)>> RelevantAvoidPointsAsync(double fromLat, double fromLng, double toLat, double toLng, CancellationToken cancellationToken)
    {
        if (_avoidance == null) return new();
        try
        {
            var points = await _avoidance.GetAvoidPointsAsync(cancellationToken);
            return points
                .Where(p => HaversineKm(p.Latitude, p.Longitude, fromLat, fromLng) * 1000 > _endpointClearanceMeters
                            && HaversineKm(p.Latitude, p.Longitude, toLat, toLng) * 1000 > _endpointClearanceMeters)
                .Select(p => (p.Latitude, p.Longitude))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Không đọc được danh sách điểm ùn tắc, chỉ đường không tránh: {Message}", ex.Message);
            return new();
        }
    }

    /// <summary>
    /// Các điểm ùn tắc mà tuyến đi qua (cách đường gấp khúc dưới bán kính tránh), theo thứ tự trong danh sách
    /// </summary>
    private List<(double Lat, double Lng)> HitPoints(List<RoutePointDto> line, List<(double Lat, double Lng)> avoid)
        => avoid.Where(p => DistanceToPolylineMeters(p.Lat, p.Lng, line) <= _avoidRadiusMeters).ToList();

    /// <summary>
    /// Hai điểm trung gian lệch vuông góc với hướng đi, hai bên điểm ùn tắc
    /// </summary>
    private IEnumerable<(double Lat, double Lng)> DetourVias(double fromLat, double fromLng, double toLat, double toLng, (double Lat, double Lng) jam)
    {
        var (dx, dy) = ToLocalMeters(jam.Lat, toLat, toLng, fromLat, fromLng);
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1) yield break;
        var (nx, ny) = (-dy / len, dx / len);
        foreach (var side in new[] { 1.0, -1.0 })
        {
            yield return FromLocalMeters(jam.Lat, jam.Lng, nx * _detourOffsetMeters * side, ny * _detourOffsetMeters * side);
        }
    }

    public static double DistanceToPolylineMeters(double lat, double lng, IReadOnlyList<RoutePointDto> line)
    {
        if (line.Count == 0) return double.MaxValue;
        if (line.Count == 1) return HaversineKm(lat, lng, line[0].Latitude, line[0].Longitude) * 1000;

        var min = double.MaxValue;
        for (var i = 0; i < line.Count - 1; i++)
        {
            // Phép chiếu phẳng quanh điểm cần đo: sai số không đáng kể ở cự ly vài km
            var (ax, ay) = ToLocalMeters(lat, line[i].Latitude, line[i].Longitude, lat, lng);
            var (bx, by) = ToLocalMeters(lat, line[i + 1].Latitude, line[i + 1].Longitude, lat, lng);
            var (abx, aby) = (bx - ax, by - ay);
            var lenSq = abx * abx + aby * aby;
            var t = lenSq < 1e-9 ? 0 : Math.Clamp(-(ax * abx + ay * aby) / lenSq, 0, 1);
            var (px, py) = (ax + t * abx, ay + t * aby);
            min = Math.Min(min, Math.Sqrt(px * px + py * py));
        }
        return min;
    }

    private const double MetersPerDegreeLat = 111_320.0;

    /// <summary>
    /// Tọa độ (lat, lng) đổi sang mét (x đông, y bắc) so với gốc (originLat, originLng); refLat dùng cho hệ số kinh độ
    /// </summary>
    private static (double X, double Y) ToLocalMeters(double refLat, double lat, double lng, double originLat, double originLng)
        => ((lng - originLng) * MetersPerDegreeLat * Math.Cos(refLat * Math.PI / 180.0), (lat - originLat) * MetersPerDegreeLat);

    private static (double Lat, double Lng) FromLocalMeters(double originLat, double originLng, double x, double y)
        => (originLat + y / MetersPerDegreeLat, originLng + x / (MetersPerDegreeLat * Math.Cos(originLat * Math.PI / 180.0)));

    public async Task<IReadOnlyList<RoadLeg?>?> GetLegsToAsync(IReadOnlyList<(double Lat, double Lng)> origins, double toLat, double toLng, CancellationToken cancellationToken = default)
    {
        if (origins.Count == 0)
        {
            return Array.Empty<RoadLeg?>();
        }

        try
        {
            var coords = new StringBuilder();
            foreach (var (lat, lng) in origins)
            {
                coords.Append(Coord(lat, lng)).Append(';');
            }
            coords.Append(Coord(toLat, toLng));

            var sources = string.Join(';', Enumerable.Range(0, origins.Count));
            var url = $"{_baseUrl}/table/v1/driving/{coords}?sources={sources}&destinations={origins.Count}&annotations=duration,distance";

            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("OSRM /table trả về {Status}", (int)response.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var durations = doc.RootElement.GetProperty("durations");
            var distances = doc.RootElement.TryGetProperty("distances", out var d) ? d : default;

            var legs = new List<RoadLeg?>(origins.Count);
            for (var i = 0; i < origins.Count; i++)
            {
                var dur = durations[i][0];
                var dist = distances.ValueKind == JsonValueKind.Array ? distances[i][0] : default;
                legs.Add(dur.ValueKind == JsonValueKind.Number && dist.ValueKind == JsonValueKind.Number
                    ? new RoadLeg(Math.Round(dist.GetDouble() / 1000.0, 3), Math.Round(dur.GetDouble() / 60.0, 1))
                    : null);
            }
            return legs;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Không gọi được OSRM /table tại {Url}: {Message}", _baseUrl, ex.Message);
            return null;
        }
    }

    private static List<RouteStepDto> ParseSteps(JsonElement route)
    {
        var steps = new List<RouteStepDto>();
        if (!route.TryGetProperty("legs", out var legs) || legs.ValueKind != JsonValueKind.Array) return steps;
        var legCount = legs.GetArrayLength();
        var legIndex = -1;
        foreach (var leg in legs.EnumerateArray())
        {
            legIndex++;
            if (!leg.TryGetProperty("steps", out var legSteps) || legSteps.ValueKind != JsonValueKind.Array) continue;
            foreach (var s in legSteps.EnumerateArray())
            {
                var maneuver = s.TryGetProperty("maneuver", out var m) ? m : default;
                // Tuyến đi vòng qua điểm trung gian: bỏ "arrive" / "depart" ở điểm trung gian (không phải đích thật)
                var stepType = maneuver.ValueKind == JsonValueKind.Object && maneuver.TryGetProperty("type", out var st) ? st.GetString() : null;
                if ((stepType == "arrive" && legIndex < legCount - 1) || (stepType == "depart" && legIndex > 0)) continue;
                var location = maneuver.ValueKind == JsonValueKind.Object && maneuver.TryGetProperty("location", out var loc) ? loc : default;
                steps.Add(new RouteStepDto
                {
                    Type = maneuver.ValueKind == JsonValueKind.Object && maneuver.TryGetProperty("type", out var t) ? t.GetString() ?? string.Empty : string.Empty,
                    Modifier = maneuver.ValueKind == JsonValueKind.Object && maneuver.TryGetProperty("modifier", out var mod) ? mod.GetString() : null,
                    RoadName = s.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty,
                    DistanceMeters = s.TryGetProperty("distance", out var d) ? Math.Round(d.GetDouble(), 1) : 0,
                    DurationSeconds = s.TryGetProperty("duration", out var du) ? Math.Round(du.GetDouble(), 1) : 0,
                    Latitude = location.ValueKind == JsonValueKind.Array ? Math.Round(location[1].GetDouble(), 6) : 0,
                    Longitude = location.ValueKind == JsonValueKind.Array ? Math.Round(location[0].GetDouble(), 6) : 0
                });
            }
        }
        return steps;
    }

    /// <summary>
    /// Máy chủ chỉ đường lỗi: đoạn thẳng 2 điểm (không vẽ đường cong giả), quãng đường chim bay
    /// </summary>
    private static RouteResult Approximate(double fromLat, double fromLng, double toLat, double toLng)
    {
        var km = HaversineKm(fromLat, fromLng, toLat, toLng);
        return new RouteResult
        {
            Points = new List<RoutePointDto> { new(fromLat, fromLng), new(toLat, toLng) },
            DistanceKm = Math.Round(km, 3),
            DurationMinutes = Math.Round(km / FallbackSpeedKmh * 60.0, 1),
            IsApproximate = true
        };
    }

    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double r = 6371.0;
        static double Rad(double deg) => deg * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return r * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }
}
