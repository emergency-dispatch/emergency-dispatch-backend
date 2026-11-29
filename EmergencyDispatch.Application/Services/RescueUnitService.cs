using Microsoft.Extensions.Logging;
using EmergencyDispatch.Application.Localization;
using EmergencyDispatch.Application.DTOs.Audit;
using EmergencyDispatch.Application.DTOs.RescueUnit;
using EmergencyDispatch.Application.Interfaces;
using EmergencyDispatch.Domain.Entities;
using EmergencyDispatch.Domain.Enums;
using EmergencyDispatch.Domain.Interfaces;

namespace EmergencyDispatch.Application.Services;

public class RescueUnitService : IRescueUnitService
{
    private readonly IRescueUnitRepository _rescueUnitRepository;
    private readonly IStationRepository _stationRepository;
    private readonly IDispatchAssignmentRepository _assignmentRepository;
    private readonly ISystemAuditService _auditService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IRealtimeNotifier _realtimeNotifier;
    private readonly ITypeCatalogRepository? _typeCatalog;

    public const string UnknownUnitTypeMessage = "Loại phương tiện '{0}' không có trong danh mục hoặc đã bị ẩn.";

    private readonly ITrafficHotspotRepository? _hotspotRepository;
    private readonly IUserRepository? _userRepository;
    private readonly UnitGpsSourceTracker _gpsSources;
    private readonly ILogger<RescueUnitService>? _logger;

    public const string NotCrewLocationMessage = "Bạn không thuộc tổ đang phụ trách xe này nên không được gửi vị trí của xe.";

    public const string OnHotspotMessage = "Xe đang được giao giải tỏa điểm nghẽn giao thông. Hãy hủy giao hoặc đóng điểm nghẽn trước.";

    /// <summary>
    /// Xe đang được giao giải tỏa điểm nghẽn (trạng thái Dispatched nhưng không có lượt điều phối)
    /// </summary>
    private async Task<bool> IsOnHotspotAsync(Guid unitId)
        => _hotspotRepository != null && await _hotspotRepository.IsUnitOnHotspotAsync(unitId);

    public RescueUnitService(
        IRescueUnitRepository rescueUnitRepository,
        IStationRepository stationRepository,
        IDispatchAssignmentRepository assignmentRepository,
        ISystemAuditService auditService,
        ICurrentUserContext currentUser,
        IRealtimeNotifier realtimeNotifier,
        ITypeCatalogRepository? typeCatalog = null,
        ITrafficHotspotRepository? hotspotRepository = null,
        IUserRepository? userRepository = null,
        UnitGpsSourceTracker? gpsSources = null,
        ILogger<RescueUnitService>? logger = null)
    {
        _userRepository = userRepository;
        _gpsSources = gpsSources ?? new UnitGpsSourceTracker();
        _logger = logger;
        _hotspotRepository = hotspotRepository;
        _typeCatalog = typeCatalog;
        _currentUser = currentUser;
        _realtimeNotifier = realtimeNotifier;
        _rescueUnitRepository = rescueUnitRepository;
        _stationRepository = stationRepository;
        _assignmentRepository = assignmentRepository;
        _auditService = auditService;
    }

    /// <summary>
    /// Loại xe phải có trong danh mục và đang dùng; giữ nguyên loại hiện tại của xe thì cho phép kể cả khi loại đó đã bị ẩn
    /// </summary>
    private async Task<string> EnsureUnitTypeAsync(string? code, string? currentCode)
    {
        var trimmed = code?.Trim() ?? string.Empty;
        if (_typeCatalog == null || trimmed == currentCode) return trimmed;
        var type = await _typeCatalog.GetUnitTypeAsync(trimmed);
        if (type is not { IsActive: true })
        {
            throw new InvalidOperationException(LocalizationHelper.Localize(UnknownUnitTypeMessage, trimmed));
        }
        return trimmed;
    }

    public async Task<IReadOnlyList<RescueUnitResponseDto>> GetAllAsync()
    {
        var units = await _rescueUnitRepository.GetAllWithStationAsync();
        return units.Select(MapToDto).ToList();
    }

    public async Task<RescueUnitResponseDto> GetByIdAsync(Guid id)
    {
        var unit = await _rescueUnitRepository.GetByIdWithDetailsAsync(id);
        if (unit == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy phương tiện cứu hộ với ID: {0}", id));
        }

        return MapToDto(unit);
    }

    public async Task<IReadOnlyList<RescueUnitResponseDto>> GetByStationIdAsync(Guid stationId)
    {
        var station = await _stationRepository.GetByIdAsync(stationId);
        if (station == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy trạm cứu hộ với ID: {0}", stationId));
        }

        var units = await _rescueUnitRepository.GetByStationIdAsync(stationId);
        return units.Select(MapToDto).ToList();
    }

    public async Task<IReadOnlyList<RescueUnitResponseDto>> GetAvailableUnitsAsync(string? unitType = null)
    {
        var units = await _rescueUnitRepository.GetAvailableUnitsAsync(unitType);
        return units.Select(MapToDto).ToList();
    }

    public async Task<RescueUnitResponseDto> CreateAsync(CreateRescueUnitDto dto)
    {
        EnsureOwnStation(dto.StationId);
        var station = await _stationRepository.GetByIdAsync(dto.StationId);
        if (station == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy trạm cứu hộ với ID: {0}", dto.StationId));
        }

        if (await _rescueUnitRepository.PlateNumberExistsAsync(dto.PlateNumber))
        {
            throw new InvalidOperationException(LocalizationHelper.Localize("Biển số / Mã hiệu xe '{0}' đã tồn tại trong hệ thống.", dto.PlateNumber));
        }

        dto.UnitType = await EnsureUnitTypeAsync(dto.UnitType, currentCode: null);

        // Nếu không cung cấp tọa độ ban đầu, mặc định lấy tọa độ của trạm
        var lat = dto.InitialLat ?? station.Latitude;
        var lng = dto.InitialLng ?? station.Longitude;

        var unit = new RescueUnit
        {
            PlateNumber = dto.PlateNumber.Trim().ToUpperInvariant(),
            UnitType = dto.UnitType,
            Status = RescueUnitStatus.Available,
            CurrentLat = lat,
            CurrentLng = lng,
            LastLocationUpdateAt = DateTime.UtcNow,
            StationId = dto.StationId,
            CreatedAt = DateTime.UtcNow
        };

        await _rescueUnitRepository.AddAsync(unit);

        // Nạp lại dữ liệu kèm Station name
        unit.Station = station;
        await PublishStatusAsync(unit, null, "Thêm xe mới");
        await _auditService.LogAsync(SystemAuditAction.Created, AuditEntityTypes.RescueUnit, unit.Id, unit.PlateNumber,
            $"Thêm xe {unit.PlateNumber} ({unit.UnitType}) vào trạm \"{station.Name}\"", newValue: Snapshot(unit));
        return MapToDto(unit);
    }

    public async Task<RescueUnitResponseDto> UpdateAsync(Guid id, UpdateRescueUnitDto dto)
    {
        var unit = await _rescueUnitRepository.GetByIdWithDetailsAsync(id);
        if (unit == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy phương tiện cứu hộ với ID: {0}", id));
        }

        // Operator chỉ sửa xe trạm mình; chuyển xe sang trạm khác chỉ Admin
        EnsureOwnStation(unit.StationId);
        if (_currentUser.IsStationScoped() && dto.StationId != unit.StationId)
        {
            throw new UnauthorizedAccessException("Chỉ Admin được chuyển xe sang trạm khác.");
        }

        var station = await _stationRepository.GetByIdAsync(dto.StationId);
        if (station == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy trạm cứu hộ với ID: {0}", dto.StationId));
        }

        if (await _rescueUnitRepository.PlateNumberExistsAsync(dto.PlateNumber, id))
        {
            throw new InvalidOperationException(LocalizationHelper.Localize("Biển số / Mã hiệu xe '{0}' đã được sử dụng bởi phương tiện khác.", dto.PlateNumber));
        }

        // BR-AD-03: xe đang làm nhiệm vụ không được đổi trạm, đổi trạng thái tay hay đưa đi bảo trì
        var onMission = IsOnMission(unit.Status) || await _assignmentRepository.GetActiveAssignmentByUnitIdAsync(unit.Id) != null;
        if (onMission && (dto.StationId != unit.StationId || dto.Status != unit.Status))
        {
            throw new InvalidOperationException("Không thể đổi trạm hoặc trạng thái của xe đang thực hiện nhiệm vụ cứu nạn.");
        }
        if ((dto.StationId != unit.StationId || dto.Status != unit.Status) && await IsOnHotspotAsync(unit.Id))
        {
            throw new InvalidOperationException(OnHotspotMessage);
        }
        EnsureManualStatusAllowed(dto.Status, unit.Status);

        dto.UnitType = await EnsureUnitTypeAsync(dto.UnitType, currentCode: unit.UnitType);

        var before = Snapshot(unit);
        // Chuyển trạm: xe về đỗ tại trạm mới → cập nhật vị trí để gợi ý xe / ETA tính đúng (xe đang làm nhiệm vụ đã bị chặn ở trên)
        if (dto.StationId != unit.StationId)
        {
            unit.CurrentLat = station.Latitude;
            unit.CurrentLng = station.Longitude;
            unit.LastLocationUpdateAt = DateTime.UtcNow;
        }

        unit.PlateNumber = dto.PlateNumber.Trim().ToUpperInvariant();
        unit.UnitType = dto.UnitType;
        unit.Status = dto.Status;
        unit.StationId = dto.StationId;
        unit.Station = station;
        unit.UpdatedAt = DateTime.UtcNow;

        await _rescueUnitRepository.UpdateAsync(unit);
        await _auditService.LogAsync(SystemAuditAction.Updated, AuditEntityTypes.RescueUnit, unit.Id, unit.PlateNumber,
            $"Cập nhật xe {unit.PlateNumber}", before, Snapshot(unit));
        await PublishStatusAsync(unit, null, "Cập nhật thông tin xe");
        return MapToDto(unit);
    }

    public Task<RescueUnitResponseDto> UpdateLocationAsync(Guid id, UpdateRescueUnitLocationDto dto)
        => UpdateLocationAsync(id, dto, new GpsSender(_currentUser.UserId, _currentUser.Role));

    public async Task<RescueUnitResponseDto> UpdateLocationAsync(Guid id, UpdateRescueUnitLocationDto dto, GpsSender sender)
    {
        var unit = await _rescueUnitRepository.GetByIdAsync(id);
        if (unit == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy phương tiện cứu hộ với ID: {0}", id));
        }

        // Sự cố lấy từ lượt phân công đang chạy của xe (không tin incidentId do client gửi)
        var activeAssignment = await _assignmentRepository.GetActiveAssignmentByUnitIdAsync(unit.Id);

        if (sender.Role == UserRole.RescueStaff)
        {
            if (!await IsCrewOfUnitAsync(sender.UserId, unit, activeAssignment))
            {
                throw new UnauthorizedAccessException(LocalizationHelper.Localize(NotCrewLocationMessage));
            }

            if (activeAssignment != null && sender.UserId is Guid senderId)
            {
                var acceptedBy = await _assignmentRepository.GetAcceptedByUserIdAsync(activeAssignment.Id);
                var decision = _gpsSources.Evaluate(unit.Id, activeAssignment.Id, senderId, acceptedBy,
                    dto.Latitude, dto.Longitude, DateTime.UtcNow);
                if (decision != GpsSampleDecision.Accepted)
                {
                    // Không báo lỗi: client gửi đều 4–15 giây, mẫu bị bỏ chỉ đơn giản không ghi
                    if (decision == GpsSampleDecision.ImplausibleJump)
                    {
                        _logger?.LogWarning("Bỏ mẫu GPS bất thường của xe {Plate} từ {UserId}: ({Lat}, {Lng}) nhảy quá xa so với vị trí trước",
                            unit.PlateNumber, senderId, dto.Latitude, dto.Longitude);
                    }
                    return MapToDto(unit);
                }
            }
        }

        // Chỉ ghi cột vị trí: không lưu cả dòng (sẽ ghi ngược trạng thái đọc từ trước khi nghiệm thu / đổi trạng thái chen giữa)
        unit.UpdateLocation(dto.Latitude, dto.Longitude);
        await _rescueUnitRepository.SaveLocationAsync(unit.Id, unit.CurrentLat, unit.CurrentLng, unit.LastLocationUpdateAt ?? DateTime.UtcNow);
        await _realtimeNotifier.RescueUnitLocationAsync(new EmergencyDispatch.Application.DTOs.Incident.RescueUnitLocationEventDto
        {
            RescueUnitId = unit.Id,
            PlateNumber = unit.PlateNumber,
            StationId = unit.StationId,
            IncidentId = activeAssignment?.IncidentId,
            Latitude = unit.CurrentLat,
            Longitude = unit.CurrentLng,
            HeadingDegrees = dto.HeadingDegrees,
            SpeedKmh = dto.SpeedKmh,
            TimestampUtc = unit.LastLocationUpdateAt ?? DateTime.UtcNow
        });

        return MapToDto(unit);
    }

    /// <summary>
    /// Nhân viên gửi GPS phải thuộc tổ giữ lượt đang chạy của xe (tổ lưu trên lượt, nếu trống thì tổ của xe);
    /// xe/lượt chưa gán tổ thì nhân viên cùng trạm với xe
    /// </summary>
    private async Task<bool> IsCrewOfUnitAsync(Guid? userId, RescueUnit unit, DispatchAssignment? activeAssignment)
    {
        if (userId is not Guid id) return false;
        var crewTeamId = activeAssignment?.StationTeamId ?? unit.StationTeamId;
        if (crewTeamId is not Guid teamId || _userRepository == null) return true;
        return await _userRepository.GetTeamIdAsync(id) == teamId;
    }

    public async Task<RescueUnitResponseDto> UpdateStatusAsync(Guid id, UpdateRescueUnitStatusDto dto)
    {
        var unit = await _rescueUnitRepository.GetByIdWithDetailsAsync(id);
        if (unit == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy phương tiện cứu hộ với ID: {0}", id));
        }

        EnsureOwnStation(unit.StationId);
        // Xe ở trạng thái nhiệm vụ mà không còn lượt điều phối nào đang chạy = xe bị kẹt (dữ liệu lệch): cho phép gỡ thủ công
        var stuck = false;
        if (dto.Status != unit.Status)
        {
            var hasActiveAssignment = await _assignmentRepository.GetActiveAssignmentByUnitIdAsync(unit.Id) != null;
            if (hasActiveAssignment)
            {
                throw new InvalidOperationException("Xe đang thực hiện nhiệm vụ: trạng thái được cập nhật tự động theo tiến độ nhiệm vụ.");
            }
            // Xe giải tỏa điểm nghẽn không có lượt điều phối nhưng không phải xe "kẹt": không cho gỡ
            if (await IsOnHotspotAsync(unit.Id))
            {
                throw new InvalidOperationException(OnHotspotMessage);
            }
            stuck = IsOnMission(unit.Status);
            EnsureManualStatusAllowed(dto.Status, unit.Status);
        }

        var oldStatus = unit.Status;
        unit.UpdateStatus(dto.Status);
        if (dto.Status != RescueUnitStatus.CoolDown)
        {
            unit.CoolDownUntil = null;
        }
        await _rescueUnitRepository.SaveStatusAsync(unit);

        if (oldStatus != dto.Status)
        {
            await PublishStatusAsync(unit, oldStatus, stuck ? "Gỡ kẹt trạng thái thủ công" : "Đổi trạng thái thủ công");
            await _auditService.LogAsync(SystemAuditAction.StatusChanged, AuditEntityTypes.RescueUnit, unit.Id, unit.PlateNumber,
                stuck
                    ? $"Gỡ kẹt xe {unit.PlateNumber}: {oldStatus} → {dto.Status} (không còn lượt điều phối đang chạy)"
                    : $"Đổi trạng thái xe {unit.PlateNumber}: {oldStatus} → {dto.Status}",
                new { status = oldStatus }, new { status = dto.Status, unstuck = stuck });
        }

        return MapToDto(unit);
    }

    public async Task DeleteAsync(Guid id)
    {
        var unit = await _rescueUnitRepository.GetByIdAsync(id);
        if (unit == null)
        {
            throw new KeyNotFoundException(LocalizationHelper.Localize("Không tìm thấy phương tiện cứu hộ với ID: {0}", id));
        }

        if (IsOnMission(unit.Status) || await _assignmentRepository.GetActiveAssignmentByUnitIdAsync(unit.Id) != null)
        {
            throw new InvalidOperationException("Không thể xóa xe đang trong nhiệm vụ cứu hộ khẩn cấp.");
        }
        if (await IsOnHotspotAsync(unit.Id))
        {
            throw new InvalidOperationException(OnHotspotMessage);
        }

        await _rescueUnitRepository.DeleteAsync(unit);
        await PublishStatusAsync(unit, null, "Xóa xe", isDeleted: true);
        await _auditService.LogAsync(SystemAuditAction.Deleted, AuditEntityTypes.RescueUnit, unit.Id, unit.PlateNumber,
            $"Xóa xe {unit.PlateNumber}", Snapshot(unit));
    }

    /// <summary>
    /// Operator chỉ quản lý xe trạm mình (Admin không giới hạn)
    /// </summary>
    private void EnsureOwnStation(Guid stationId)
    {
        var error = _currentUser.CheckStation(stationId);
        if (error != null)
        {
            throw new UnauthorizedAccessException(error);
        }
    }

    private Task PublishStatusAsync(RescueUnit unit, RescueUnitStatus? previous, string reason, bool isDeleted = false)
        => _realtimeNotifier.RescueUnitStatusChangedAsync(new EmergencyDispatch.Application.DTOs.Incident.RescueUnitStatusEventDto
        {
            IsDeleted = isDeleted,
            UnitType = unit.UnitType,
            Latitude = unit.CurrentLat,
            Longitude = unit.CurrentLng,
            RescueUnitId = unit.Id,
            PlateNumber = unit.PlateNumber,
            StationId = unit.StationId,
            Status = unit.Status,
            PreviousStatus = previous,
            CoolDownUntil = unit.CoolDownUntil,
            Reason = reason,
            ChangedAt = DateTime.UtcNow
        });

    private static object Snapshot(RescueUnit u) => new
    {
        u.PlateNumber,
        u.UnitType,
        u.Status,
        u.StationId,
        StationName = u.Station?.Name
    };

    /// <summary>
    /// Xe đang trong vòng đời nhiệm vụ (đã nhận lệnh, tại hiện trường, đang quay về)
    /// </summary>
    public static bool IsOnMission(RescueUnitStatus status)
        => status is RescueUnitStatus.Dispatched or RescueUnitStatus.OnScene or RescueUnitStatus.Returning;

    /// <summary>
    /// Trạng thái nhiệm vụ do hệ thống tự chuyển; quản trị viên chỉ được đặt Available / Maintenance / OutOfService
    /// </summary>
    private static void EnsureManualStatusAllowed(RescueUnitStatus newStatus, RescueUnitStatus currentStatus)
    {
        if (newStatus == currentStatus) return;
        if (newStatus is RescueUnitStatus.Dispatched or RescueUnitStatus.OnScene or RescueUnitStatus.CoolDown)
        {
            throw new InvalidOperationException(LocalizationHelper.Localize("Trạng thái '{0}' do hệ thống tự cập nhật theo nhiệm vụ, không đặt thủ công được.", newStatus));
        }
    }

    private static RescueUnitResponseDto MapToDto(RescueUnit unit)
    {
        return new RescueUnitResponseDto
        {
            Id = unit.Id,
            PlateNumber = unit.PlateNumber,
            UnitType = unit.UnitType,
            Status = unit.Status,
            CurrentLat = unit.CurrentLat,
            CurrentLng = unit.CurrentLng,
            LastLocationUpdateAt = unit.LastLocationUpdateAt,
            StationId = unit.StationId,
            StationName = unit.Station?.Name ?? string.Empty,
            CreatedAt = unit.CreatedAt,
            UpdatedAt = unit.UpdatedAt,
            CoolDownUntil = unit.CoolDownUntil
        };
    }
}
