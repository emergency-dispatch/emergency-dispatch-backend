using EmergencyDispatch.Application.DTOs.Settings;
using System.Globalization;
using System.Text.Json;
using EmergencyDispatch.Application.Localization;
using EmergencyDispatch.Application.DTOs.Ai;
using EmergencyDispatch.Application.DTOs.Common;
using EmergencyDispatch.Application.DTOs.Incident;
using EmergencyDispatch.Application.DTOs.Notification;
using EmergencyDispatch.Application.DTOs.Security;
using EmergencyDispatch.Application.Interfaces;
using EmergencyDispatch.Domain.Entities;
using EmergencyDispatch.Domain.Enums;
using EmergencyDispatch.Domain.Interfaces;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace EmergencyDispatch.Application.Services;

public class IncidentService : IIncidentService
{
    private const string AiWorkerRole = "AI_Worker";
    private const string GuestRole = "Guest";
    private const int MinOverrideReasonLength = 5;
    private static readonly TimeSpan SoftLockDuration = TimeSpan.FromMinutes(2);

    private readonly IIncidentRepository _incidentRepository;
    private readonly IUserRepository _userRepository;
    private readonly IBlockedPhoneRepository _blockedPhoneRepository;
    private readonly IAiClassificationService _aiService;
    private readonly IAiAnalysisQueue _aiQueue;
    private readonly IIncidentFollowUpService _followUpService;
    private readonly IRealtimeNotifier _realtimeNotifier;
    private readonly INotificationService _notificationService;
    private readonly IValidator<CreateIncidentDto> _validator;
    private readonly IValidator<CreateOperatorIncidentDto> _operatorIncidentValidator;
    private readonly ILogger<IncidentService> _logger;
    private readonly IGuestCancellationTokenService _guestTokens;
    private readonly IStationRepository _stationRepository;
    private readonly ISystemSettingsService _settingsService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IRoutingService _routingService;

    // Đội cứu hộ vẫn xem được sự cố trong 30 phút sau khi hoàn tất để nộp báo cáo nghiệm thu
    private static readonly TimeSpan StaffAccessAfterCompletion = TimeSpan.FromMinutes(30);

    private readonly ITypeCatalogRepository? _typeCatalog;
    private readonly ISpatialQueryService? _spatial;
    private readonly IEscalationRepository? _escalationRepository;
    private readonly IFieldRequestService? _fieldRequestService;
    private readonly IAudioUploadTokenService? _audioTokens;

    /// <summary>
    /// Geofencing: có ranh giới đa giác → PostGIS ST_Distance tới đa giác; không có / lỗi → hình tròn tâm + bán kính
    /// </summary>
    private async Task<double> DistanceOutsideAreaAsync(ServiceAreaSettingsDto area, double lat, double lng, CancellationToken cancellationToken)
    {
        if (area.Enabled && !string.IsNullOrWhiteSpace(area.BoundaryGeoJson) && _spatial != null
            && await _spatial.DistanceOutsideBoundaryKmAsync(area.BoundaryGeoJson, lat, lng, cancellationToken) is { } km)
        {
            return km;
        }
        return StationAssignment.DistanceOutsideArea(area, lat, lng);
    }

    public const string InvalidIncidentTypeMessage = "Loại sự cố '{0}' không có trong danh mục hoặc đã bị ẩn.";

    /// <summary>
    /// Tra loại sự cố chi tiết trong danh mục (phải đang dùng). Không gửi mã → (null, null, null)
    /// </summary>
    internal static async Task<(string? Code, IncidentEventType? Category, string? Error)> ResolveIncidentTypeAsync(
        ITypeCatalogRepository? catalog, string? code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code)) return (null, null, null);
        var trimmed = code.Trim();
        var type = catalog == null ? null : await catalog.GetIncidentTypeAsync(trimmed, cancellationToken);
        return type is { IsActive: true }
            ? (type.Code, type.Category, null)
            : (null, null, LocalizationHelper.Localize(InvalidIncidentTypeMessage, trimmed));
    }

    public IncidentService(
        IIncidentRepository incidentRepository,
        IUserRepository userRepository,
        IBlockedPhoneRepository blockedPhoneRepository,
        IAiClassificationService aiService,
        IAiAnalysisQueue aiQueue,
        IRealtimeNotifier realtimeNotifier,
        INotificationService notificationService,
        IValidator<CreateIncidentDto> validator,
        IValidator<CreateOperatorIncidentDto> operatorIncidentValidator,
        ILogger<IncidentService> logger,
        IGuestCancellationTokenService guestTokens,
        IStationRepository stationRepository,
        ISystemSettingsService settingsService,
        ICurrentUserContext currentUser,
        IIncidentFollowUpService followUpService,
        IRoutingService routingService,
        ITypeCatalogRepository? typeCatalog = null,
        ISpatialQueryService? spatial = null,
        IEscalationRepository? escalationRepository = null,
        IFieldRequestService? fieldRequestService = null,
        IAudioUploadTokenService? audioTokens = null)
    {
        _escalationRepository = escalationRepository;
        _fieldRequestService = fieldRequestService;
        _audioTokens = audioTokens;
        _spatial = spatial;
        _typeCatalog = typeCatalog;
        _followUpService = followUpService;
        _stationRepository = stationRepository;
        _settingsService = settingsService;
        _currentUser = currentUser;
        _routingService = routingService;
        _incidentRepository = incidentRepository;
        _userRepository = userRepository;
        _blockedPhoneRepository = blockedPhoneRepository;
        _aiService = aiService;
        _aiQueue = aiQueue;
        _realtimeNotifier = realtimeNotifier;
        _notificationService = notificationService;
        _validator = validator;
        _operatorIncidentValidator = operatorIncidentValidator;
        _logger = logger;
        _guestTokens = guestTokens;
    }

    public const string InvalidIdempotencyKeyMessage = "Idempotency-Key không hợp lệ: cần 8–64 ký tự gồm chữ, số, '-' hoặc '_'.";
    public const string IdempotencyKeyConflictMessage = "Idempotency-Key này đã được dùng cho một yêu cầu SOS khác.";
    public const string IdempotentReplayMessage = "Yêu cầu SOS này đã được tiếp nhận trước đó.";
    private static readonly System.Text.RegularExpressions.Regex IdempotencyKeyPattern =
        new("^[A-Za-z0-9_-]{8,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Sự cố đã tạo với khóa này → trả lại cho đúng người gửi (cùng tài khoản; khách: cùng số điện thoại nếu có);
    /// khóa thuộc người khác → 409. null = chưa có sự cố với khóa này
    /// </summary>
    private async Task<ApiResponseDto<IncidentResponseDto>?> TryReplayIdempotentAsync(
        string idempotencyKey, Guid? userId, string? normalizedPhone, CancellationToken cancellationToken)
    {
        var existingId = await _incidentRepository.GetIdByIdempotencyKeyAsync(idempotencyKey, cancellationToken);
        if (existingId == null) return null;

        var existing = await _incidentRepository.GetIncidentWithDetailsAsync(existingId.Value, cancellationToken);
        var sameReporter = existing != null
                           && existing.ReportedByUserId == userId
                           && (userId.HasValue || normalizedPhone == null || existing.ReporterPhone == null
                               || existing.ReporterPhone == normalizedPhone);
        if (!sameReporter)
        {
            return ApiResponseDto<IncidentResponseDto>.ConflictResult(IdempotencyKeyConflictMessage);
        }

        var dto = MapToResponseDto(existing!, revealPhone: true);
        dto.IdempotentReplay = true;
        if (!userId.HasValue) dto.GuestCancellationToken = _guestTokens.Create(existing!.Id);
        return ApiResponseDto<IncidentResponseDto>.SuccessResult(dto, IdempotentReplayMessage);
    }

    public async Task<ApiResponseDto<IncidentResponseDto>> CreateIncidentAsync(
        CreateIncidentDto dto,
        Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        // 1. Validation Logic
        var validationResult = await _validator.ValidateAsync(dto, cancellationToken);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.Select(e => e.ErrorMessage).ToList();
            return ApiResponseDto<IncidentResponseDto>.FailureResult(errors, "Dữ liệu báo cáo sự cố không hợp lệ.");
        }

        // 2. Khởi tạo thực thể Incident
        var title = !string.IsNullOrWhiteSpace(dto.Title)
            ? dto.Title.Trim()
            : $"Sự cố tại {dto.LocationAddress}";

        User? reportingUser = null;

        if (userId.HasValue)
        {
            reportingUser = await _userRepository.GetByIdWithDetailsAsync(userId.Value);
            if (reportingUser != null)
            {
                if (string.IsNullOrWhiteSpace(dto.ReporterName))
                {
                    dto.ReporterName = reportingUser.FullName;
                }
                if (string.IsNullOrWhiteSpace(dto.ReporterPhone))
                {
                    dto.ReporterPhone = reportingUser.PhoneNumber;
                }
            }
        }

        // FR-CIT-02: gửi lại cùng khóa (mạng chập chờn, client tự gửi lại) → trả sự cố đã tạo, không tạo sự cố mới.
        // Xét trước giới hạn 3 phút / danh sách đen để lần gửi lại không bị báo lỗi "vừa gửi SOS"
        var normalizedPhone = PhoneMasking.Normalize(dto.ReporterPhone);
        string? idempotencyKey = null;
        if (!string.IsNullOrWhiteSpace(dto.IdempotencyKey))
        {
            idempotencyKey = dto.IdempotencyKey.Trim();
            if (!IdempotencyKeyPattern.IsMatch(idempotencyKey))
            {
                return ApiResponseDto<IncidentResponseDto>.FailureResult(InvalidIdempotencyKeyMessage);
            }
            var replay = await TryReplayIdempotentAsync(idempotencyKey, userId, normalizedPhone, cancellationToken);
            if (replay != null) return replay;
        }

        if (!AudioEvidence.TryResolve(dto.AudioAttachments, dto.MediaUrls?.Count ?? 0,
                _audioTokens, userId, out var audioMedia, out var audioError))
            return ApiResponseDto<IncidentResponseDto>.FailureResult(audioError!);

        // FR-OP-03 / BR-05: chặn SOS từ số điện thoại đang trong danh sách đen
        var now = DateTime.UtcNow;
        if (normalizedPhone != null)
        {
            var activeBlock = await _blockedPhoneRepository.GetActiveBlockAsync(normalizedPhone, now, cancellationToken);
            if (activeBlock != null)
            {
                return ApiResponseDto<IncidentResponseDto>.ForbiddenResult(
                    "Số điện thoại này đang bị tạm khóa chức năng gửi SOS do báo tin không đúng sự thật. Nếu khẩn cấp, vui lòng gọi trực tiếp 114 / 115.");
            }
        }

        // BR-CIT-01: cooldown cấu hình theo tài khoản/số điện thoại; 0 chỉ tắt bước này, không bỏ blacklist/rate limit/idempotency.
        var cooldownMinutes = (await _settingsService.GetCitizenIncidentAlertSettingsAsync(cancellationToken))?.ReportCooldownMinutes ?? 3;
        if (cooldownMinutes > 0
            && await _incidentRepository.HasRecentActiveIncidentAsync(userId, normalizedPhone, now.AddMinutes(-cooldownMinutes), cancellationToken))
        {
            return ApiResponseDto<IncidentResponseDto>.TooManyRequestsResult(LocalizationHelper.Localize(
                "Bạn vừa gửi một yêu cầu cứu hộ đang được xử lý. Vui lòng chờ {0} phút hoặc gọi trực tiếp đường dây nóng nếu cần hỗ trợ thêm.",
                cooldownMinutes));
        }

        // Kiểm tra khu vực phục vụ ở server (client có thể bị bỏ qua khi gọi thẳng API)
        var serviceArea = await _settingsService.GetServiceAreaAsync(cancellationToken);
        var outsideKm = await DistanceOutsideAreaAsync(serviceArea, dto.Latitude, dto.Longitude, cancellationToken);
        if (outsideKm > 0 && serviceArea.RejectOutside)
        {
            _logger.LogWarning("Từ chối SOS ngoài khu vực phục vụ \"{Area}\" {OutsideKm} km (user={UserId}).",
                serviceArea.Name, outsideKm, userId);
            return ApiResponseDto<IncidentResponseDto>.OutOfServiceAreaResult(LocalizationHelper.Localize(
                "Vị trí của bạn nằm ngoài khu vực phục vụ \"{0}\" khoảng {1} km nên không thể gửi SOS qua ứng dụng. Nếu khẩn cấp, vui lòng gọi trực tiếp 114 / 115.",
                serviceArea.Name, outsideKm.ToString("0.#", CultureInfo.InvariantCulture)));
        }

        // Loại sự cố người báo chọn: mã chi tiết trong danh mục → nhóm theo danh mục; chỉ chọn nhóm → mã nhóm (loại hệ thống)
        var reportedCategory = dto.ReportedEventType is { } chosenGroup && chosenGroup != IncidentEventType.None ? chosenGroup : (IncidentEventType?)null;
        var reportedCode = reportedCategory?.ToString();
        if (!string.IsNullOrWhiteSpace(dto.IncidentTypeCode))
        {
            var resolved = await ResolveIncidentTypeAsync(_typeCatalog, dto.IncidentTypeCode, cancellationToken);
            if (resolved.Error != null)
            {
                return ApiResponseDto<IncidentResponseDto>.FailureResult(resolved.Error);
            }
            reportedCode = resolved.Code;
            reportedCategory = resolved.Category;
        }

        // Trạm phụ trách theo vị trí (mỗi Operator xử lý sự cố của trạm mình)
        var responsibleStation = await StationAssignment.PickResponsibleStationAsync(
            await _stationRepository.GetAllAsync(s => s.IsActive), dto.Latitude, dto.Longitude,
            _routingService, _logger, cancellationToken);

        var incident = new Incident
        {
            ResponsibleStationId = responsibleStation?.Id,
            ResponsibleStation = responsibleStation,
            IsOutOfServiceArea = outsideKm > 0,
            DistanceOutsideAreaKm = outsideKm > 0 ? outsideKm : null,
            Title = title,
            Description = dto.Description?.Trim() ?? string.Empty,
            Latitude = dto.Latitude,
            Longitude = dto.Longitude,
            LocationAddress = dto.LocationAddress.Trim(),
            ReporterName = dto.ReporterName?.Trim(),
            ReporterPhone = normalizedPhone ?? dto.ReporterPhone?.Trim(),
            ReportedByUserId = userId,
            ReportedByUser = reportingUser,
            Status = IncidentStatus.Pending,
            Severity = SeverityLevel.Unclassified,
            ReportedEventType = reportedCategory,
            ReportedIncidentTypeCode = reportedCode,
            IdempotencyKey = idempotencyKey,
            CreatedAt = DateTime.UtcNow
        };
        incident.LatestReportAt = incident.CreatedAt;

        // 3. Thêm các tệp tin hình ảnh/video đính kèm
        if (dto.MediaUrls != null && dto.MediaUrls.Any())
        {
            foreach (var url in dto.MediaUrls)
            {
                if (string.IsNullOrWhiteSpace(url)) continue;

                var isVideo = AudioEvidence.LegacyType(url) == MediaType.Video;

                incident.MediaItems.Add(new IncidentMedia
                {
                    MediaUrl = url.Trim(),
                    MediaType = isVideo ? MediaType.Video : MediaType.Photo,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        foreach (var audio in audioMedia) incident.MediaItems.Add(audio);

        // 4. Xác định ảnh hiện trường cho AI (VLM chỉ nhận ảnh, ưu tiên Photo)
        var mediaToAnalyze = incident.MediaItems.FirstOrDefault(m => m.MediaType == MediaType.Photo)?.MediaUrl;
        var hasPhoto = !string.IsNullOrWhiteSpace(mediaToAnalyze);

        // 4b. BR-07: gần sự cố đang mở, cùng khung thời gian, cùng loại (nếu biết) → gom vào sự cố gốc.
        // Báo cáo gom không chạy TriageVL, không vào hàng đợi Operator; ảnh chỉ kiểm tra nhanh YOLO để tự tách nếu khác loại.
        // Khóa khu vực tới khi lưu xong: hai SOS gần nhau gửi cùng lúc chạy tuần tự, SOS sau thấy SOS trước để gom (BR-07)
        var duplicateSettings = await _settingsService.GetDuplicateDetectionAsync(cancellationToken);
        await using var areaLock = await _incidentRepository.BeginAreaLockAsync(incident.Latitude, incident.Longitude,
            Math.Max(duplicateSettings?.RadiusMeters ?? 0, 100), cancellationToken);
        // Hai lần gửi cùng khóa gần như đồng thời: cùng vị trí → cùng khóa khu vực → lần sau chờ lần trước lưu xong rồi xét lại tại đây
        if (idempotencyKey != null)
        {
            var replay = await TryReplayIdempotentAsync(idempotencyKey, userId, normalizedPhone, cancellationToken);
            if (replay != null) return replay;
        }
        var link = await _followUpService.FindLinkParentAsync(incident, cancellationToken);
        var isLinked = link.HasValue;
        var willAnalyze = hasPhoto && !isLinked;

        incident.Status = isLinked ? IncidentStatus.Linked : willAnalyze ? IncidentStatus.AiProcessing : IncidentStatus.Pending;
        incident.Severity = SeverityLevel.Unclassified;
        if (link is { } l)
        {
            incident.DuplicateOfIncidentId = l.Parent.Id;
            incident.ResponsibleStationId = l.Parent.ResponsibleStationId;
            incident.ResponsibleStation = null;
            incident.LinkedAt = incident.CreatedAt;
            incident.LinkDistanceMeters = Math.Round(l.DistanceMeters, 1);
        }

        var actorRole = reportingUser?.Role.ToString() ?? GuestRole;

        incident.StatusHistories.Add(new IncidentStatusHistory
        {
            IncidentId = incident.Id,
            OldStatus = IncidentStatus.Pending,
            NewStatus = incident.Status,
            ChangedByUserId = userId,
            ChangedByRole = actorRole,
            Notes = isLinked
                ? $"Tiếp nhận SOS, tự gom vào sự cố đang xử lý gần đó (cách {incident.LinkDistanceMeters:F0} m)."
                : willAnalyze ? "Tiếp nhận SOS, chuyển AI phân tích nền." : "Tiếp nhận SOS không kèm ảnh, chờ Operator đánh giá thủ công.",
            ChangedAt = incident.CreatedAt
        });

        incident.AuditTrails.Add(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = userId,
            ActorRole = actorRole,
            Action = AuditAction.Created,
            Description = "Tiếp nhận báo cáo SOS",
            NewStateJson = JsonSerializer.Serialize(new
            {
                status = incident.Status.ToString(),
                mediaCount = incident.MediaItems.Count,
                queuedForAi = willAnalyze,
                linkedToIncidentId = incident.DuplicateOfIncidentId,
                linkDistanceMeters = incident.LinkDistanceMeters,
                reportedEventType = incident.ReportedEventType?.ToString(),
                reportedIncidentTypeCode = incident.ReportedIncidentTypeCode
            }),
            Timestamp = incident.CreatedAt
        });

        if (incident.IsOutOfServiceArea)
        {
            incident.AuditTrails.Add(new IncidentAuditTrail
            {
                IncidentId = incident.Id,
                ActorRole = "System",
                Action = AuditAction.OutOfServiceArea,
                Description = $"Vị trí báo cáo nằm ngoài khu vực phục vụ \"{serviceArea.Name}\" {outsideKm:F1} km. Vẫn tiếp nhận, giao trạm gần nhất {responsibleStation?.Name ?? "(chưa có trạm)"}.",
                Timestamp = incident.CreatedAt
            });
        }

        // 5. Lưu vào cơ sở dữ liệu (không chờ AI → phản hồi nhanh cho người báo)
        await _incidentRepository.AddAsync(incident);
        if (areaLock != null) await areaLock.CommitAsync(cancellationToken);

        // 6. Đẩy công việc AI vào hàng đợi nền (System.Threading.Channels)
        if (isLinked)
        {
            if (hasPhoto)
            {
                await _aiQueue.EnqueueAsync(
                    new AiAnalysisJob(incident.Id, mediaToAnalyze!, incident.Description, DateTime.UtcNow, QuickCheckOnly: true),
                    cancellationToken);
            }

            var linkedTo = await _followUpService.OnReportLinkedAsync(incident, link!.Value.Parent, link.Value.DistanceMeters, cancellationToken);
            var linkedDto = MapToResponseDto(incident, revealPhone: true);
            linkedDto.LinkedTo = linkedTo;
            if (!userId.HasValue) linkedDto.GuestCancellationToken = _guestTokens.Create(incident.Id);
            return ApiResponseDto<IncidentResponseDto>.SuccessResult(
                linkedDto,
                linkedTo.AssignedUnitPlates.Count > 0
                    ? LocalizationHelper.Localize("Đã tiếp nhận SOS. Sự cố này đã được báo và đội cứu hộ {0} đang xử lý. Nếu đây là sự cố khác, hãy chọn \"Đây là sự cố khác\".", string.Join(", ", linkedTo.AssignedUnitPlates))
                    : "Đã tiếp nhận SOS. Sự cố này đã được báo và đang được điều phối. Nếu đây là sự cố khác, hãy chọn \"Đây là sự cố khác\".");
        }

        if (willAnalyze)
        {
            await _aiQueue.EnqueueAsync(
                new AiAnalysisJob(incident.Id, mediaToAnalyze!, incident.Description, DateTime.UtcNow),
                cancellationToken);

            _logger.LogInformation("Sự cố {IncidentId} đã vào hàng đợi phân tích AI.", incident.Id);
        }
        else
        {
            _logger.LogInformation("Sự cố {IncidentId} không có ảnh hiện trường. Giữ mức Unclassified (Level 0).", incident.Id);
        }

        // 7. Map kết quả trả về + đẩy realtime tới Operator
        // Operator nhận bản đã che số (BR-32); người báo nhận bản đầy đủ của chính mình
        await _realtimeNotifier.IncidentCreatedAsync(MapToResponseDto(incident), cancellationToken);

        if (incident.IsOutOfServiceArea)
        {
            await _realtimeNotifier.OutOfAreaAlertAsync(new OutOfAreaAlertDto
            {
                IncidentId = incident.Id,
                IncidentTitle = incident.Title,
                LocationAddress = incident.LocationAddress,
                Latitude = incident.Latitude,
                Longitude = incident.Longitude,
                DistanceOutsideAreaKm = outsideKm,
                ServiceAreaName = serviceArea.Name,
                ResponsibleStationId = responsibleStation?.Id,
                ResponsibleStationName = responsibleStation?.Name,
                CreatedAt = incident.CreatedAt
            }, cancellationToken);

            await NotifyCommandCenterAsync(responsibleStation?.Id, new NotificationRequest
            {
                Type = NotificationType.System,
                Title = "SOS NGOÀI KHU VỰC PHỤC VỤ",
                Message = new LocalizedText("{0} — {1} nằm ngoài \"{2}\" {3:F1} km. Cần xác minh và phối hợp đơn vị ngoài khu vực nếu cần.",
                    incident.Title, incident.LocationAddress, serviceArea.Name, outsideKm),
                IncidentId = incident.Id,
                HighPriority = true
            }, cancellationToken);
        }
        var responseDto = MapToResponseDto(incident, revealPhone: true);

        // Return the secret only to the creator, after publishing the realtime event.
        if (!userId.HasValue) responseDto.GuestCancellationToken = _guestTokens.Create(incident.Id);
        return ApiResponseDto<IncidentResponseDto>.SuccessResult(
            responseDto,
            willAnalyze
                ? "Đã tiếp nhận SOS. AI đang phân tích mức độ nguy hiểm, kết quả sẽ được cập nhật realtime."
                : "Đã tiếp nhận SOS. Điều phối viên sẽ đánh giá sự cố ngay.");
    }

    public async Task<ApiResponseDto<IncidentResponseDto>> CreateByOperatorAsync(
        CreateOperatorIncidentDto dto,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var validationResult = await _operatorIncidentValidator.ValidateAsync(dto, cancellationToken);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.Select(e => e.ErrorMessage).ToList();
            return ApiResponseDto<IncidentResponseDto>.FailureResult(errors, "Dữ liệu sự cố không hợp lệ.");
        }

        // Operator tạo sự cố cho trạm mình để điều được xe ngay (phạm vi theo trạm); Admin gán trạm theo vị trí như SOS
        Station? responsibleStation;
        if (_currentUser.IsStationScoped())
        {
            if (!_currentUser.StationId.HasValue)
            {
                return ApiResponseDto<IncidentResponseDto>.ForbiddenResult(OperatorScope.NoStationMessage);
            }
            responsibleStation = await _stationRepository.GetByIdAsync(_currentUser.StationId.Value);
        }
        else
        {
            responsibleStation = await StationAssignment.PickResponsibleStationAsync(
                await _stationRepository.GetAllAsync(s => s.IsActive), dto.Latitude, dto.Longitude,
                _routingService, _logger, cancellationToken);
        }

        var serviceArea = await _settingsService.GetServiceAreaAsync(cancellationToken);
        var outsideKm = await DistanceOutsideAreaAsync(serviceArea, dto.Latitude, dto.Longitude, cancellationToken);
        var now = DateTime.UtcNow;
        var notes = dto.OperatorNotes.Trim();
        var normalizedPhone = PhoneMasking.Normalize(dto.ReporterPhone);
        var actorRole = _currentUser.Role?.ToString() ?? UserRole.Operator.ToString();

        var operatorCategory = dto.EventType;
        var operatorTypeCode = dto.EventType.ToString();
        if (!string.IsNullOrWhiteSpace(dto.IncidentTypeCode))
        {
            var resolved = await ResolveIncidentTypeAsync(_typeCatalog, dto.IncidentTypeCode, cancellationToken);
            if (resolved.Error != null)
            {
                return ApiResponseDto<IncidentResponseDto>.FailureResult(resolved.Error);
            }
            operatorCategory = resolved.Category!.Value;
            operatorTypeCode = resolved.Code;
        }

        // Không qua AI: Operator đã đánh giá loại và mức độ. Không tính T_Operator (ResponseTimeMs) vì xác minh tức thì
        var incident = new Incident
        {
            ResponsibleStationId = responsibleStation?.Id,
            ResponsibleStation = responsibleStation,
            IsOutOfServiceArea = outsideKm > 0,
            DistanceOutsideAreaKm = outsideKm > 0 ? outsideKm : null,
            Title = !string.IsNullOrWhiteSpace(dto.Title) ? dto.Title.Trim() : $"Sự cố tại {dto.LocationAddress.Trim()}",
            Description = dto.Description?.Trim() ?? string.Empty,
            Latitude = dto.Latitude,
            Longitude = dto.Longitude,
            LocationAddress = dto.LocationAddress.Trim(),
            ReporterName = dto.ReporterName?.Trim(),
            ReporterPhone = normalizedPhone ?? dto.ReporterPhone?.Trim(),
            Source = dto.Source,
            EventType = operatorCategory,
            IncidentTypeCode = operatorTypeCode,
            Severity = dto.Severity,
            Status = IncidentStatus.Verified,
            VerifiedByUserId = operatorId,
            VerifiedAt = now,
            OperatorNotes = notes,
            CreatedAt = now
        };

        foreach (var url in dto.MediaUrls.Where(u => !string.IsNullOrWhiteSpace(u)))
        {
            var isVideo = AudioEvidence.LegacyType(url) == MediaType.Video;
            incident.MediaItems.Add(new IncidentMedia
            {
                MediaUrl = url.Trim(),
                MediaType = isVideo ? MediaType.Video : MediaType.Photo,
                CreatedAt = now
            });
        }

        incident.StatusHistories.Add(new IncidentStatusHistory
        {
            IncidentId = incident.Id,
            OldStatus = IncidentStatus.Pending,
            NewStatus = IncidentStatus.Verified,
            ChangedByUserId = operatorId,
            ChangedByRole = actorRole,
            Notes = $"Operator tạo sự cố từ kênh {dto.Source}: {notes}",
            ChangedAt = now
        });

        incident.AuditTrails.Add(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = operatorId,
            ActorRole = actorRole,
            Action = AuditAction.CreatedByOperator,
            Description = $"Operator tạo sự cố khi chưa có báo cáo qua ứng dụng (kênh {dto.Source}) và xác minh {dto.Severity}, {dto.EventType}",
            NewStateJson = JsonSerializer.Serialize(new
            {
                status = IncidentStatus.Verified.ToString(),
                source = dto.Source.ToString(),
                severity = dto.Severity.ToString(),
                eventType = dto.EventType.ToString(),
                mediaCount = incident.MediaItems.Count
            }),
            Timestamp = now
        });

        if (incident.IsOutOfServiceArea)
        {
            incident.AuditTrails.Add(new IncidentAuditTrail
            {
                IncidentId = incident.Id,
                ActorRole = "System",
                Action = AuditAction.OutOfServiceArea,
                Description = $"Vị trí sự cố nằm ngoài khu vực phục vụ \"{serviceArea.Name}\" {outsideKm:F1} km.",
                Timestamp = now
            });
        }

        await _incidentRepository.AddAsync(incident);

        _logger.LogInformation("Operator {OperatorId} tạo sự cố {IncidentId} từ kênh {Source} ({Severity}, {EventType})",
            operatorId, incident.Id, dto.Source, dto.Severity, dto.EventType);

        await _realtimeNotifier.IncidentCreatedAsync(MapToResponseDto(incident), cancellationToken);

        return ApiResponseDto<IncidentResponseDto>.SuccessResult(
            MapToResponseDto(incident, revealPhone: true),
            "Đã tạo và xác minh sự cố. Có thể điều phối đội cứu hộ ngay.");
    }

    public async Task ProcessAiAnalysisAsync(AiAnalysisJob job, CancellationToken cancellationToken = default)
    {
        if (job.QuickCheckOnly)
        {
            await _followUpService.HandleQuickCheckAsync(job, cancellationToken);
            return;
        }

        var startedAt = DateTime.UtcNow;
        var queueWaitMs = (long)(startedAt - job.EnqueuedAtUtc).TotalMilliseconds;

        // Suy luận một lần; khi lưu bị xung đột chỉ tải và ghép lại dữ liệu, không gọi AI lại.
        var aiResult = await _aiService.AnalyzeAsync(job.MediaUrl, job.AdditionalContext, cancellationToken);
        const int maxSaveAttempts = 2;

        for (var attempt = 0; attempt < maxSaveAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var incident = await _incidentRepository.GetIncidentWithDetailsAsync(job.IncidentId, cancellationToken);
            if (incident == null)
            {
                _logger.LogWarning("AI Worker: không tìm thấy sự cố {IncidentId}, bỏ qua.", job.IncidentId);
                return;
            }

            if (incident.Status == IncidentStatus.Cancelled)
            {
                _logger.LogInformation("AI Worker: sự cố {IncidentId} đã bị hủy, bỏ qua cập nhật kết quả AI.", job.IncidentId);
                return;
            }

            // Bản ghi thẩm định thủ công chưa có ModelName vẫn cần được bổ sung phân tích ảnh.
            // Nếu worker khác đã lưu kết quả trong lúc chờ/retry, không tạo audit hoặc lịch sử trùng.
            if (incident.AiClassification != null && !string.IsNullOrWhiteSpace(incident.AiClassification.ModelName))
            {
                _logger.LogInformation("AI Worker: sự cố {IncidentId} đã có kết quả phân tích AI ({ModelName}), bỏ qua.",
                    job.IncidentId, incident.AiClassification.ModelName);
                return;
            }

            var aiEntity = incident.AiClassification;
            var operatorAlreadyReviewedJam = aiEntity?.TrafficJamVerifiedByUserId != null ||
                aiEntity?.TrafficJamStatus is TrafficJamStatus.Confirmed or TrafficJamStatus.Dismissed;

            if (aiEntity == null)
            {
                aiEntity = new AiClassification
                {
                    IncidentId = incident.Id,
                    CreatedAt = DateTime.UtcNow
                };
                await _incidentRepository.AddAiClassificationAsync(aiEntity, cancellationToken);
                incident.AiClassification = aiEntity;
            }

            // Dùng chung một đường cập nhật ở lần đầu và retry để không bỏ sót trường AI.
            aiEntity.SeverityScore = aiResult.SeverityLevel;
            aiEntity.EventType = aiResult.EventType;
            aiEntity.HazardTags = aiResult.HazardTags;
            aiEntity.Summary = aiResult.GetSummary("vi");
            aiEntity.ConfidenceScore = aiResult.ConfidenceScore;
            aiEntity.ConfidenceSource = aiResult.ConfidenceSource;
            aiEntity.ModelName = aiResult.ModelName;
            aiEntity.RawResponse = AiTextLocalization.Capture(aiResult);
            aiEntity.IsSuccess = aiResult.IsSuccess;
            aiEntity.ErrorMessage = aiResult.GetErrorMessage("vi");
            aiEntity.ProcessingDurationMs = aiResult.ProcessingDurationMs;
            aiEntity.UpdatedAt = DateTime.UtcNow;

            if (!operatorAlreadyReviewedJam)
            {
                aiEntity.IsTrafficJam = false;
                aiEntity.TrafficJamStatus = aiResult.TrafficJamStatus;
                aiEntity.TrafficJamEvidence = aiResult.GetTrafficJamEvidence("vi");
            }

            // Quyết định về mức độ/trạng thái của Operator luôn được giữ nguyên.
            var appliedToIncident = incident.Status == IncidentStatus.AiProcessing;
            if (appliedToIncident)
            {
                var oldStatus = incident.Status;
                incident.Severity = aiResult.SeverityLevel;
                incident.Status = IncidentStatus.AiProcessed;
                if (incident.EventType == IncidentEventType.None)
                {
                    // AI chỉ biết cháy nổ / tai nạn: người báo chọn loại Khác mà AI không nhận ra thì giữ Other để Operator thẩm định
                    incident.EventType = aiResult.EventType != IncidentEventType.None
                        ? aiResult.EventType
                        : incident.ReportedEventType == IncidentEventType.Other ? IncidentEventType.Other : IncidentEventType.None;
                }
                incident.IncidentTypeCode = DispatchScoring.IncidentTypeCodeFor(incident);
                incident.UpdatedAt = DateTime.UtcNow;

                await _incidentRepository.AddStatusHistoryAsync(new IncidentStatusHistory
                {
                    IncidentId = incident.Id,
                    OldStatus = oldStatus,
                    NewStatus = incident.Status,
                    ChangedByRole = AiWorkerRole,
                    Notes = aiResult.IsSuccess
                        ? $"AI đánh giá mức độ {aiResult.SeverityLevel}."
                        : "AI lỗi → Fallback Unclassified, cần Operator đánh giá thủ công."
                }, cancellationToken);
            }

            // Tạo lại audit và lịch sử từ trạng thái vừa đọc trong mỗi lần thử.
            // ClearChangeTracker sau lỗi lưu cũng loại bỏ toàn bộ nhật ký chưa commit.
            var tAiTotalMs = (long)(DateTime.UtcNow - incident.CreatedAt).TotalMilliseconds;
            await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
            {
                IncidentId = incident.Id,
                ActorRole = AiWorkerRole,
                Action = AuditAction.AiAnalyzed,
                Description = appliedToIncident
                    ? "AI phân tích hoàn tất"
                    : $"AI phân tích hoàn tất nhưng sự cố đã ở trạng thái {incident.Status}, lưu kết quả đối chiếu mà không ghi đè quyết định của Điều phối viên",
                NewStateJson = JsonSerializer.Serialize(new
                {
                    severity = aiResult.SeverityLevel.ToString(),
                    isSuccess = aiResult.IsSuccess,
                    model = aiResult.ModelName,
                    modelLatencyMs = aiResult.ProcessingDurationMs,
                    queueWaitMs,
                    tAiTotalMs,
                    trafficJamStatus = aiEntity.TrafficJamStatus.ToString(),
                    operatorReviewedJam = operatorAlreadyReviewedJam
                })
            }, cancellationToken);

            try
            {
                // Kết quả AI, audit và lịch sử trạng thái được lưu cùng một lần.
                await _incidentRepository.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt + 1 < maxSaveAttempts)
            {
                _logger.LogWarning(ex,
                    "Không lưu được kết quả AI cho sự cố {IncidentId}. Xóa ChangeTracker, tải lại và thử ghép kết quả một lần nữa.",
                    job.IncidentId);
                _incidentRepository.ClearChangeTracker();
                continue;
            }

            _logger.LogInformation(
                "AI Worker: sự cố {IncidentId} → {Severity} (success={IsSuccess}, model={ModelMs}ms, queue={QueueMs}ms, T_AI={TotalMs}ms)",
                incident.Id, aiResult.SeverityLevel, aiResult.IsSuccess, aiResult.ProcessingDurationMs, queueWaitMs, tAiTotalMs);

            // Chỉ gửi trạng thái đã commit, bao gồm quyết định jam của Operator nếu có.
            await _realtimeNotifier.IncidentUpdatedAsync(MapToResponseDto(incident), cancellationToken);
            return;
        }
    }

    public async Task<ApiResponseDto<IncidentResponseDto>> GetIncidentByIdAsync(
        Guid id,
        Guid? viewerUserId = null,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<IncidentResponseDto>.NotFoundResult("Không tìm thấy sự cố với mã yêu cầu.");
        }

        var viewedAsDuplicateReporter = false;
        if (viewerUserId.HasValue)
        {
            var viewer = await _userRepository.GetByIdAsync(viewerUserId.Value);
            if (viewer == null)
            {
                return ApiResponseDto<IncidentResponseDto>.ForbiddenResult("Bạn không có quyền xem sự cố này.");
            }
            if (!await CanAccessAsync(incident, viewer, _userRepository, cancellationToken))
            {
                viewedAsDuplicateReporter = await IsConfirmedDuplicateReporterAsync(incident, viewer, _incidentRepository, cancellationToken);
                if (!viewedAsDuplicateReporter)
                {
                    return ApiResponseDto<IncidentResponseDto>.ForbiddenResult("Bạn không có quyền xem sự cố này.");
                }
            }
        }

        // Người báo luôn thấy số của chính mình; người khác thấy số đã che (BR-32)
        var isReporter = viewerUserId.HasValue && incident.ReportedByUserId == viewerUserId;
        var dto = MapToResponseDto(incident, revealPhone: isReporter);
        return ApiResponseDto<IncidentResponseDto>.SuccessResult(viewedAsDuplicateReporter ? RedactForDuplicateReporter(dto) : dto);
    }

    /// <summary>
    /// Bản xem sự cố gốc cho người có báo cáo đã xác nhận trùng: giữ tiến độ xử lý (trạng thái, mức độ, vị trí, tóm tắt AI),
    /// bỏ thông tin cá nhân của người báo gốc (tên, số điện thoại, hồ sơ y tế / người thân, ảnh / video họ gửi)
    /// và ghi chú nội bộ của trung tâm
    /// </summary>
    internal static IncidentResponseDto RedactForDuplicateReporter(IncidentResponseDto dto)
    {
        dto.ViewedAsDuplicateReporter = true;
        dto.ReportedByUserId = null;
        dto.ReporterName = null;
        dto.ReporterPhone = null;
        dto.ReporterMedicalProfile = null;
        dto.GuestCancellationToken = null;
        dto.MediaItems = new List<IncidentMediaDto>();
        dto.Description = string.Empty; // Scene text may contain private speech-to-text content.
        dto.OperatorNotes = null;
        dto.LockedByOperatorId = null;
        dto.LockedByOperatorName = null;
        dto.LockExpiresAt = null;
        dto.CancelledByUserId = null;
        dto.CancelledByName = null;
        dto.VerifiedByUserId = null;
        dto.SuspectedDuplicateOfIncidentId = null;
        if (dto.AiClassification != null)
        {
            dto.AiClassification.RawResponse = null;
            dto.AiClassification.TrafficJamVerifiedByUserId = null;
        }
        return dto;
    }

    public async Task<ApiResponseDto<PaginatedResultDto<IncidentResponseDto>>> GetIncidentsAsync(
        IncidentFilterDto filter,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<IncidentStatus>? statuses;
        try
        {
            statuses = filter.ParseStatuses();
        }
        catch (ArgumentException ex)
        {
            return ApiResponseDto<PaginatedResultDto<IncidentResponseDto>>.FailureResult(ex.Message);
        }

        var (items, totalCount) = await _incidentRepository.GetFilteredIncidentsAsync(
            filter.Status,
            filter.Severity,
            filter.SearchTerm,
            filter.FromDate,
            filter.ToDate,
            filter.PageIndex,
            filter.PageSize,
            cancellationToken,
            _currentUser.FilterStationId(),
            statuses);

        var dtoList = items.Select(i => MapToResponseDto(i)).ToList();
        var paginated = new PaginatedResultDto<IncidentResponseDto>(dtoList, totalCount, filter.PageIndex, filter.PageSize);

        return ApiResponseDto<PaginatedResultDto<IncidentResponseDto>>.SuccessResult(paginated);
    }

    /// <summary>
    /// Số mục tối đa trả về trong một lần lấy hàng đợi Operator (tổng số thật trả qua header X-Total-Count)
    /// </summary>
    public const int QueueMaxItems = 200;

    public async Task<(ApiResponseDto<List<IncidentResponseDto>> Response, int TotalCount)> GetQueueAsync(CancellationToken cancellationToken = default)
    {
        var (queueItems, total) = await _incidentRepository.GetPendingQueueAsync(QueueMaxItems, _currentUser.FilterStationId(), cancellationToken);
        var dtos = queueItems.Select(i => MapToResponseDto(i)).ToList();
        return (ApiResponseDto<List<IncidentResponseDto>>.SuccessResult(dtos, "Lấy danh sách hàng đợi sự cố thành công."), total);
    }

    public async Task<ApiResponseDto<IncidentResponseDto>> VerifyIncidentAsync(
        Guid id,
        VerifyIncidentDto dto,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Không tìm thấy sự cố cần xác minh.");
        }

        var scopeError = _currentUser.CheckIncident(incident.ResponsibleStationId);
        if (scopeError != null)
        {
            return ApiResponseDto<IncidentResponseDto>.ForbiddenResult(scopeError);
        }

        // Cho phép Operator xác minh ngay cả khi AI chưa xong (Human-in-the-loop luôn được ưu tiên),
        // kể cả sự cố đã bị leo thang khi chưa ai duyệt
        var awaitingVerification = incident.Status is IncidentStatus.Pending or IncidentStatus.AiProcessing or IncidentStatus.AiProcessed
            || (incident.Status == IncidentStatus.Escalated && incident.VerifiedAt == null);
        if (!awaitingVerification)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult(LocalizationHelper.Localize("Sự cố đang ở trạng thái '{0}', không thể xác minh lại.", incident.Status));
        }

        // BR-15: không được thao tác khi Operator khác đang giữ khóa
        if (incident.IsLockedByOther(operatorId, DateTime.UtcNow))
        {
            return ApiResponseDto<IncidentResponseDto>.ConflictResult(
                LocalizationHelper.Localize("Sự cố đang được xử lý bởi {0}. Vui lòng chờ khóa hết hạn.",
                    incident.LockedByOperator?.FullName ?? LocalizationHelper.Localize("điều phối viên khác")));
        }

        var oldStatus = incident.Status;
        var aiSeverity = incident.AiClassification?.SeverityScore;

        // BR-03 (MSG25): ghi đè mức độ AI đề xuất, hoặc tự đánh giá ca chưa phân loại (Level 0 / không có AI), bắt buộc kèm lý do
        var isOverride = aiSeverity.HasValue && aiSeverity.Value != dto.ConfirmedSeverity;
        var manualAssessment = incident.Severity == SeverityLevel.Unclassified;
        if ((isOverride || manualAssessment) && (dto.OperatorNotes?.Trim().Length ?? 0) < MinOverrideReasonLength)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult(isOverride
                ? LocalizationHelper.Localize("Bạn đang thay đổi mức độ AI đề xuất ({0} → {1}). Vui lòng nhập lý do ghi đè (tối thiểu {2} ký tự) vào operatorNotes.", aiSeverity.GetValueOrDefault(), dto.ConfirmedSeverity, MinOverrideReasonLength)
                : LocalizationHelper.Localize("Sự cố chưa được AI phân loại. Vui lòng nhập căn cứ đánh giá mức độ (tối thiểu {0} ký tự) vào operatorNotes.", MinOverrideReasonLength));
        }

        // BR-13: loại sự cố quyết định chủng loại xe; AI chưa xác định thì Operator phải chọn
        var aiEventType = incident.AiClassification?.EventType ?? IncidentEventType.None;
        var currentEventType = incident.EventType != IncidentEventType.None ? incident.EventType : aiEventType;
        var confirmedEventType = dto.ConfirmedEventType is { } chosen && chosen != IncidentEventType.None ? chosen : currentEventType;
        string? confirmedTypeCode = null;
        if (!string.IsNullOrWhiteSpace(dto.ConfirmedIncidentTypeCode))
        {
            var resolved = await ResolveIncidentTypeAsync(_typeCatalog, dto.ConfirmedIncidentTypeCode, cancellationToken);
            if (resolved.Error != null)
            {
                return ApiResponseDto<IncidentResponseDto>.FailureResult(resolved.Error);
            }
            confirmedTypeCode = resolved.Code;
            confirmedEventType = resolved.Category!.Value;
        }
        if (confirmedEventType == IncidentEventType.None)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult(
                "AI chưa xác định được loại sự cố. Vui lòng chọn confirmedIncidentTypeCode hoặc confirmedEventType: FireExplosion (cháy nổ), TrafficAccident (tai nạn) hoặc Other (khác).");
        }
        var eventTypeOverridden = aiEventType != IncidentEventType.None && aiEventType != confirmedEventType;

        // Cập nhật thông tin xác minh bởi Operator (Human-in-the-loop)
        incident.Severity = dto.ConfirmedSeverity;
        incident.EventType = confirmedEventType;
        incident.IncidentTypeCode = confirmedTypeCode ?? DispatchScoring.IncidentTypeCodeFor(incident);
        incident.Status = IncidentStatus.Verified;
        incident.VerifiedByUserId = operatorId;
        incident.VerifiedAt = DateTime.UtcNow;
        incident.OperatorNotes = dto.OperatorNotes?.Trim();
        incident.UpdatedAt = DateTime.UtcNow;

        // Telemetry RQ3: T_Operator = thời gian từ lúc tạo sự cố đến khi Operator xác minh
        incident.ResponseTimeMs = (long)(incident.VerifiedAt.Value - incident.CreatedAt).TotalMilliseconds;

        if (!string.IsNullOrWhiteSpace(dto.AdjustedTitle))
        {
            incident.Title = dto.AdjustedTitle.Trim();
        }

        // Thẩm định tình trạng ùn tắc giao thông từ Operator nếu có chọn
        if (dto.ConfirmedTrafficJamStatus.HasValue)
        {
            var chosenStatus = dto.ConfirmedTrafficJamStatus.Value;
            if (chosenStatus is not (TrafficJamStatus.Confirmed or TrafficJamStatus.Dismissed))
            {
                return ApiResponseDto<IncidentResponseDto>.FailureResult(
                    "Trạng thái thẩm định ùn tắc giao thông không hợp lệ. Điều phối viên chỉ có thể chọn Confirmed (3) hoặc Dismissed (4).");
            }

            var isJam = chosenStatus == TrafficJamStatus.Confirmed;
            if (incident.AiClassification == null)
            {
                incident.AiClassification = new AiClassification
                {
                    IncidentId = incident.Id,
                    SeverityScore = dto.ConfirmedSeverity,
                    EventType = confirmedEventType,
                    IsTrafficJam = isJam,
                    TrafficJamStatus = chosenStatus,
                    TrafficJamEvidence = isJam
                        ? $"[Điều phối viên xác nhận] Xác nhận có ùn tắc giao thông. Ghi chú: {dto.OperatorNotes}"
                        : $"[Điều phối viên bác bỏ] Bác bỏ ùn tắc, đường lưu thông bình thường. Ghi chú: {dto.OperatorNotes}",
                    TrafficJamVerifiedByUserId = operatorId,
                    TrafficJamVerifiedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow
                };
                await _incidentRepository.AddAiClassificationAsync(incident.AiClassification, cancellationToken);
            }
            else
            {
                incident.AiClassification.TrafficJamStatus = chosenStatus;
                incident.AiClassification.IsTrafficJam = isJam;
                incident.AiClassification.TrafficJamVerifiedByUserId = operatorId;
                incident.AiClassification.TrafficJamVerifiedAt = DateTime.UtcNow;
                incident.AiClassification.TrafficJamEvidence = isJam
                    ? $"[Điều phối viên xác nhận] Xác nhận có ùn tắc giao thông. Ghi chú: {dto.OperatorNotes}"
                    : $"[Điều phối viên bác bỏ] Bác bỏ ùn tắc, đường lưu thông bình thường. Ghi chú: {dto.OperatorNotes}";
                incident.AiClassification.UpdatedAt = DateTime.UtcNow;
            }
        }

        var severityOverridden = isOverride || eventTypeOverridden;

        await _incidentRepository.AddStatusHistoryAsync(new IncidentStatusHistory
        {
            IncidentId = incident.Id,
            OldStatus = oldStatus,
            NewStatus = IncidentStatus.Verified,
            ChangedByUserId = operatorId,
            ChangedByRole = UserRole.Operator.ToString(),
            Notes = incident.OperatorNotes
        }, cancellationToken);

        await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = operatorId,
            ActorRole = UserRole.Operator.ToString(),
            Action = severityOverridden ? AuditAction.SeverityOverridden : AuditAction.Verified,
            Description = severityOverridden
                ? $"Operator ghi đè đánh giá AI: mức độ {aiSeverity?.ToString() ?? "—"} → {dto.ConfirmedSeverity}, loại {aiEventType} → {confirmedEventType}"
                : manualAssessment ? $"Operator tự đánh giá sự cố chưa phân loại: {dto.ConfirmedSeverity}, {confirmedEventType}" : "Operator xác minh sự cố",
            OldStateJson = JsonSerializer.Serialize(new { status = oldStatus.ToString(), aiSeverity = aiSeverity?.ToString(), aiEventType = aiEventType.ToString() }),
            NewStateJson = JsonSerializer.Serialize(new
            {
                status = IncidentStatus.Verified.ToString(),
                severity = dto.ConfirmedSeverity.ToString(),
                eventType = confirmedEventType.ToString(),
                tOperatorMs = incident.ResponseTimeMs
            })
        }, cancellationToken);

        // Sự cố leo thang vì chưa ai duyệt → Operator đã duyệt = hạ thang, đóng log. Nếu sau đó vẫn chưa điều xe,
        // worker leo thang sẽ mở log mới sau ngưỡng chờ
        if (oldStatus == IncidentStatus.Escalated && _escalationRepository != null)
        {
            var resolvedLogs = await _escalationRepository.ResolveOpenLogsAsync(incident.Id, DateTime.UtcNow, cancellationToken);
            await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
            {
                IncidentId = incident.Id,
                ActorId = operatorId,
                ActorRole = UserRole.Operator.ToString(),
                Action = AuditAction.DeEscalated,
                Description = $"Hạ thang: Operator đã xác minh sự cố. Đóng {resolvedLogs} lượt cảnh báo leo thang.",
                OldStateJson = JsonSerializer.Serialize(new { status = IncidentStatus.Escalated.ToString() }),
                NewStateJson = JsonSerializer.Serialize(new { status = IncidentStatus.Verified.ToString() })
            }, cancellationToken);
        }

        // Sự cố đang được theo dõi bởi DbContext → chỉ cần SaveChanges
        await _incidentRepository.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Operator {OperatorId} đã xác minh sự cố {IncidentId} với mức độ {Severity} (T_Operator={Ms}ms)",
            operatorId, id, dto.ConfirmedSeverity, incident.ResponseTimeMs);

        var responseDto = MapToResponseDto(incident);
        await _realtimeNotifier.IncidentUpdatedAsync(responseDto, cancellationToken);

        // FR-CIT-04: "Emergency report verified. Units are being mobilized."
        if (incident.ReportedByUserId.HasValue)
        {
            await _notificationService.NotifyUsersAsync(new[] { incident.ReportedByUserId.Value }, new NotificationRequest
            {
                Type = NotificationType.StatusUpdate,
                Title = "Sự cố đã được xác minh",
                Message = new LocalizedText("[{0}] Trung tâm đã xác minh báo cáo của bạn và đang điều động lực lượng cứu hộ.", incident.Code),
                IncidentId = incident.Id
            }, cancellationToken);
        }

        return ApiResponseDto<IncidentResponseDto>.SuccessResult(
            responseDto,
            "Xác minh sự cố thành công. Sự cố sẵn sàng để điều phối đội cứu hộ.");
    }

    public async Task<ApiResponseDto<IncidentResponseDto>> UpdateTrafficJamStatusAsync(
        Guid id,
        UpdateTrafficJamStatusDto dto,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Không tìm thấy sự cố cần thẩm định ùn tắc.");
        }

        var scopeError = _currentUser.CheckIncident(incident.ResponsibleStationId);
        if (scopeError != null)
        {
            return ApiResponseDto<IncidentResponseDto>.ForbiddenResult(scopeError);
        }

        if (dto.Status is not (TrafficJamStatus.Confirmed or TrafficJamStatus.Dismissed))
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult(
                "Trạng thái thẩm định của Điều phối viên chỉ có thể là Confirmed (3: xác nhận kẹt xe) hoặc Dismissed (4: bác bỏ kẹt xe).");
        }

        var isJam = dto.Status == TrafficJamStatus.Confirmed;
        var now = DateTime.UtcNow;

        if (incident.AiClassification == null)
        {
            incident.AiClassification = new AiClassification
            {
                IncidentId = incident.Id,
                SeverityScore = SeverityLevel.Unclassified,
                EventType = incident.EventType,
                IsTrafficJam = isJam,
                TrafficJamStatus = dto.Status,
                TrafficJamEvidence = isJam
                    ? $"[Điều phối viên xác nhận] Đã thẩm định và xác nhận có ùn tắc giao thông. Ghi chú: {dto.Notes}"
                    : $"[Điều phối viên bác bỏ] Đã thẩm định và xác nhận đường lưu thông bình thường, không có ùn tắc. Ghi chú: {dto.Notes}",
                TrafficJamVerifiedByUserId = operatorId,
                TrafficJamVerifiedAt = now,
                CreatedAt = now
            };
            await _incidentRepository.AddAiClassificationAsync(incident.AiClassification, cancellationToken);
        }
        else
        {
            incident.AiClassification.TrafficJamStatus = dto.Status;
            incident.AiClassification.IsTrafficJam = isJam;
            incident.AiClassification.TrafficJamVerifiedByUserId = operatorId;
            incident.AiClassification.TrafficJamVerifiedAt = now;
            incident.AiClassification.TrafficJamEvidence = isJam
                ? $"[Điều phối viên xác nhận] Đã thẩm định và xác nhận có ùn tắc giao thông. Ghi chú: {dto.Notes}"
                : $"[Điều phối viên bác bỏ] Đã thẩm định và xác nhận đường lưu thông bình thường, không có ùn tắc. Ghi chú: {dto.Notes}";
            incident.AiClassification.UpdatedAt = now;
        }

        incident.UpdatedAt = now;

        // Lưu Audit Trail cùng trong một transaction với cập nhật trạng thái
        await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = operatorId,
            ActorRole = UserRole.Operator.ToString(),
            Action = AuditAction.StatusChanged,
            Description = isJam
                ? $"Điều phối viên XÁC NHẬN có ùn tắc giao thông tại hiện trường. Ghi chú: {dto.Notes}"
                : $"Điều phối viên BÁC BỎ cảnh báo ùn tắc (đường lưu thông bình thường). Ghi chú: {dto.Notes}",
            NewStateJson = JsonSerializer.Serialize(new
            {
                trafficJamStatus = dto.Status.ToString(),
                isTrafficJam = isJam,
                verifiedBy = operatorId,
                verifiedAt = now
            }),
            Timestamp = now
        }, cancellationToken);

        await _incidentRepository.SaveChangesAsync(cancellationToken);

        var responseDto = MapToResponseDto(incident, null, revealPhone: true);
        await _realtimeNotifier.IncidentUpdatedAsync(responseDto, cancellationToken);

        return ApiResponseDto<IncidentResponseDto>.SuccessResult(
            responseDto,
            isJam ? "Đã xác nhận tình trạng ùn tắc giao thông thành công." : "Đã bác bỏ cảnh báo ùn tắc giao thông thành công.");
    }

    public async Task<ApiResponseDto<IncidentResponseDto>> CancelIncidentAsync(
        Guid id,
        string reason,
        Guid? cancelledByUserId = null,
        CancellationToken cancellationToken = default,
        string? guestCancellationToken = null,
        CancellationReason? reasonCode = null)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Không tìm thấy sự cố cần hủy.");
        }

        var cancelScopeError = _currentUser.CheckIncident(incident.ResponsibleStationId);
        if (cancelScopeError != null)
        {
            return ApiResponseDto<IncidentResponseDto>.ForbiddenResult(cancelScopeError);
        }

        // Kiểm tra trạng thái: Không được hủy sự cố đã hoàn tất hoặc đã bị hủy trước đó
        if (incident.Status == IncidentStatus.Completed)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Không thể hủy sự cố đã hoàn tất xử lý hiện trường.");
        }
        if (incident.Status == IncidentStatus.Cancelled)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Sự cố này đã được hủy trước đó.");
        }

        var cancellingUser = cancelledByUserId.HasValue
            ? await _userRepository.GetByIdAsync(cancelledByUserId.Value)
            : null;
        if (cancellingUser == null)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Bạn cần đăng nhập để hủy sự cố.");
        }

        var isCommandCenter = cancellingUser.Role is UserRole.Operator or UserRole.Admin;
        if (isCommandCenter && incident.IsLockedByOther(cancellingUser.Id, DateTime.UtcNow))
        {
            return ApiResponseDto<IncidentResponseDto>.ConflictResult(
                LocalizationHelper.Localize("Sự cố đang được xử lý bởi {0}. Vui lòng chờ khóa hết hạn.",
                    incident.LockedByOperator?.FullName ?? LocalizationHelper.Localize("điều phối viên khác")));
        }

        if (!isCommandCenter)
        {
            // Người dân chỉ được hủy sự cố do chính mình báo cáo
            if (incident.ReportedByUserId != cancellingUser.Id)
            {
                return ApiResponseDto<IncidentResponseDto>.FailureResult("Bạn không có quyền hủy sự cố được báo cáo bởi người khác.");
            }

            // BR-08 / BR-CIT-03 (MSG20): khóa tự hủy khi đội cứu hộ đã được điều động
            var unitsMobilized = incident.Status is IncidentStatus.Dispatched or IncidentStatus.InProgress
                || (incident.DispatchAssignments != null && incident.DispatchAssignments.Any(a => a.IsActive));
            if (unitsMobilized)
            {
                return ApiResponseDto<IncidentResponseDto>.FailureResult(
                    "Đội cứu hộ đang trên đường tới vị trí của bạn. Bạn không thể tự hủy sự cố, vui lòng liên hệ Trung tâm điều phối qua số 115.");
            }
        }

        var code = isCommandCenter
            ? reasonCode is { } rc && rc is not (CancellationReason.CitizenCancelled or CancellationReason.AutoExpired) ? rc : CancellationReason.Other
            : CancellationReason.CitizenCancelled;
        return await CancelCoreAsync(incident, reason, code, cancellingUser, cancellationToken);
    }

    public const string StaleFlagTitle = "SỰ CỐ QUÁ HẠN – CẦN RÀ SOÁT";

    /// <summary>
    /// BR-09: sự cố chưa được xác minh sau maxAge → đánh dấu "Quá hạn – cần rà soát" và cảnh báo trung tâm chỉ huy.
    /// Không tự hủy: sự cố vẫn ở hàng đợi, chỉ Operator / Admin mới hủy được (một sự cố khẩn cấp thật không được biến mất âm thầm)
    /// </summary>
    public async Task<int> FlagStaleIncidentsAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        var ids = await _incidentRepository.GetStaleUnverifiedIdsAsync(DateTime.UtcNow - maxAge, cancellationToken);
        var hoursText = maxAge.TotalHours.ToString("0.#", CultureInfo.InvariantCulture);
        var count = 0;
        foreach (var id in ids)
        {
            var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
            if (incident == null) continue;

            // Khóa + đọc lại: Operator có thể vừa xác minh / hủy kể từ lúc lấy danh sách
            await using var staleLock = await _incidentRepository.BeginLockedTransactionAsync(incident.Id, cancellationToken);
            await _incidentRepository.ReloadAsync(incident, cancellationToken);
            if (incident.VerifiedAt != null
                || incident.StaleFlaggedAt != null
                || incident.Status is IncidentStatus.Completed or IncidentStatus.Cancelled
                    or IncidentStatus.Verified or IncidentStatus.Dispatched or IncidentStatus.InProgress)
            {
                continue;
            }

            var now = DateTime.UtcNow;
            incident.StaleFlaggedAt = now;
            incident.UpdatedAt = now;
            await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
            {
                IncidentId = incident.Id,
                ActorRole = DispatchService.SystemActorRole,
                Action = AuditAction.StaleFlagged,
                Description = $"Hệ thống đánh dấu quá hạn: chưa được xác minh sau {hoursText} giờ, cần Operator rà soát (không tự hủy)",
                OldStateJson = JsonSerializer.Serialize(new { status = incident.Status.ToString(), staleFlaggedAt = (DateTime?)null }),
                NewStateJson = JsonSerializer.Serialize(new { status = incident.Status.ToString(), staleFlaggedAt = now, staleAfterHours = maxAge.TotalHours })
            }, cancellationToken);
            await _incidentRepository.SaveChangesAsync(cancellationToken);
            if (staleLock != null) await staleLock.CommitAsync(cancellationToken);
            count++;

            await NotifyCommandCenterAsync(incident.ResponsibleStationId, new NotificationRequest
            {
                Type = NotificationType.Escalation,
                Title = StaleFlagTitle,
                Message = new LocalizedText("[{0}] Sự cố chưa được xác minh sau {1} giờ. Hệ thống không tự hủy; vui lòng rà soát: xác minh và điều xe, hoặc hủy kèm lý do.",
                    incident.Code, hoursText),
                IncidentId = incident.Id,
                Data = new { staleFlaggedAt = now, staleAfterHours = maxAge.TotalHours, status = incident.Status.ToString() },
                HighPriority = true
            }, cancellationToken);
            await _realtimeNotifier.IncidentUpdatedAsync(MapToResponseDto(incident), cancellationToken);
        }
        return count;
    }

    /// <summary>
    /// Hủy sự cố: thu hồi xe đang làm nhiệm vụ, ghi lịch sử + audit bất biến, phát realtime.
    /// Không đụng VerifiedAt / VerifiedByUserId / OperatorNotes để giữ đúng số liệu RQ3.
    /// </summary>
    private async Task<ApiResponseDto<IncidentResponseDto>> CancelCoreAsync(
        Incident incident,
        string reason,
        CancellationReason code,
        User? actor,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var actorRole = actor?.Role.ToString() ?? "System";
        var actorName = actor != null ? $"{actor.Role} {actor.FullName}" : "Hệ thống";
        var note = reason.Trim();
        if (note.Length > 500) note = note[..500];

        // Khóa sự cố như thu hồi / nghiệm thu: hủy không chạy song song với tổ đang nghiệm thu hoặc Operator đang thu hồi
        await using var cancelLock = await _incidentRepository.BeginLockedTransactionAsync(incident.Id, cancellationToken);
        await _incidentRepository.ReloadAsync(incident, cancellationToken);
        if (incident.Status is IncidentStatus.Completed or IncidentStatus.Cancelled)
        {
            return ApiResponseDto<IncidentResponseDto>.ConflictResult(
                LocalizationHelper.Localize("Sự cố vừa chuyển sang trạng thái '{0}', không thể hủy.", incident.Status));
        }
        // Kiểm tra lại sau khi khóa (đọc lại từ DB): Operator có thể vừa điều xe / vừa xác minh trong lúc chờ
        if (code == CancellationReason.CitizenCancelled && incident.Status is IncidentStatus.Dispatched or IncidentStatus.InProgress)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult(
                "Đội cứu hộ đang trên đường tới vị trí của bạn. Bạn không thể tự hủy sự cố, vui lòng liên hệ Trung tâm điều phối qua số 115.");
        }
        if (code == CancellationReason.AutoExpired && incident.VerifiedAt != null)
        {
            return ApiResponseDto<IncidentResponseDto>.ConflictResult("Sự cố vừa được xác minh, không tự hủy.");
        }

        // Chỉ thu hồi các lượt đang hoạt động (lượt đã từ chối / hoàn tất giữ nguyên, không đụng tới xe của chúng)
        var recalledUnits = new List<RescueUnit>();
        var recalledAssignments = new List<DispatchAssignment>();
        foreach (var assignment in incident.DispatchAssignments.Where(a => a.IsActive).ToList())
        {
            var oldAssignmentStatus = assignment.Status;
            assignment.Status = DispatchAssignmentStatus.Cancelled;
            assignment.Notes = LocalizationHelper.Localize("[THU HỒI XE]: Sự cố bị hủy bởi {0}. Lý do: {1}", actorName, note);
            assignment.UpdatedAt = now;
            assignment.StatusHistories.Add(new AssignmentStatusHistory
            {
                AssignmentId = assignment.Id,
                OldStatus = oldAssignmentStatus,
                NewStatus = DispatchAssignmentStatus.Cancelled,
                ChangedByUserId = actor?.Id,
                Notes = $"Sự cố bị hủy ({code}): {note}",
                ChangedAt = now
            });
            recalledAssignments.Add(assignment);

            if (assignment.RescueUnit is { } unit
                && unit.Status is RescueUnitStatus.Dispatched or RescueUnitStatus.OnScene or RescueUnitStatus.Returning)
            {
                unit.Status = RescueUnitStatus.Available;
                unit.UpdatedAt = now;
                recalledUnits.Add(unit);
                // Xe đã rời trạm bị thu hồi → quay về trạm (xe được theo dõi, SaveChanges bên dưới ghi luôn tọa độ)
                if (oldAssignmentStatus is DispatchAssignmentStatus.EnRoute or DispatchAssignmentStatus.OnScene
                    && (unit.Station ?? await _stationRepository.GetByIdAsync(unit.StationId)) is { } homeStation)
                {
                    unit.CurrentLat = homeStation.Latitude;
                    unit.CurrentLng = homeStation.Longitude;
                    unit.LastLocationUpdateAt = now;
                }
            }
        }

        var oldStatus = incident.Status;
        incident.Status = IncidentStatus.Cancelled;
        incident.CancellationReason = code;
        incident.CancelledByUserId = actor?.Id;
        incident.CancelledAt = now;
        incident.CancellationNote = note;
        incident.LockedByOperatorId = null;
        incident.LockExpiresAt = null;
        incident.UpdatedAt = now;

        await _incidentRepository.AddStatusHistoryAsync(new IncidentStatusHistory
        {
            IncidentId = incident.Id,
            OldStatus = oldStatus,
            NewStatus = IncidentStatus.Cancelled,
            ChangedByUserId = actor?.Id,
            ChangedByRole = actorRole,
            Notes = $"[{code}] {note}",
            ChangedAt = now
        }, cancellationToken);

        await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = actor?.Id,
            ActorRole = actorRole,
            Action = AuditAction.Cancelled,
            Description = $"Hủy sự cố ({code}) bởi {actorName}. Lý do: {note}" +
                          (recalledUnits.Count > 0 ? $". Thu hồi {recalledUnits.Count} xe: {string.Join(", ", recalledUnits.Select(u => u.PlateNumber))}" : string.Empty),
            OldStateJson = JsonSerializer.Serialize(new { status = oldStatus.ToString() }),
            NewStateJson = JsonSerializer.Serialize(new
            {
                status = IncidentStatus.Cancelled.ToString(),
                cancellationReason = code.ToString(),
                recalledUnits = recalledUnits.Select(u => u.PlateNumber)
            }),
            Timestamp = now
        }, cancellationToken);

        // Sự cố đang leo thang bị hủy → đóng log leo thang (không còn gì để xử lý)
        if (oldStatus == IncidentStatus.Escalated && _escalationRepository != null)
        {
            await _escalationRepository.ResolveOpenLogsAsync(incident.Id, now, cancellationToken);
        }

        await _incidentRepository.SaveChangesAsync(cancellationToken);
        if (cancelLock != null)
        {
            await cancelLock.CommitAsync(cancellationToken);
        }

        // Yêu cầu hiện trường (chi viện…) còn mở không còn ý nghĩa
        if (_fieldRequestService != null)
        {
            await _fieldRequestService.CancelOpenAsync(incident.Id, null, "Tự hủy: sự cố đã bị hủy.", cancellationToken);
        }

        // Báo cáo đang gom bị hủy → giảm bộ đếm của sự cố gốc; sự cố gốc bị hủy → trả các báo cáo gom về hàng đợi
        if (oldStatus == IncidentStatus.Linked && incident.DuplicateOfIncidentId is { } parentId)
        {
            await _incidentRepository.AdjustLinkedReportCountAsync(parentId, -1, null, cancellationToken);
        }
        else if (incident.LinkedReportCount > 0)
        {
            await _followUpService.RestoreLinkedReportsAsync(incident.Id,
                $"Sự cố gốc {incident.Code} bị hủy ({code}) — trả báo cáo về hàng đợi để đánh giá riêng", cancellationToken);
        }

        _logger.LogInformation("Sự cố {IncidentId} đã bị hủy ({Code}) bởi {Actor}. Thu hồi {Count} xe. Lý do: {Reason}",
            incident.Id, code, actorName, recalledUnits.Count, note);

        var responseDto = MapToResponseDto(incident);
        await _realtimeNotifier.IncidentUpdatedAsync(responseDto, cancellationToken);
        await _realtimeNotifier.IncidentLockChangedAsync(new IncidentLockEventDto { IncidentId = incident.Id, ChangedAt = now },
            incident.ResponsibleStationId, cancellationToken);
        foreach (var unit in recalledUnits)
        {
            await _realtimeNotifier.RescueUnitStatusChangedAsync(new RescueUnitStatusEventDto
            {
                UnitType = unit.UnitType,
                Latitude = unit.CurrentLat,
                Longitude = unit.CurrentLng,
                RescueUnitId = unit.Id,
                PlateNumber = unit.PlateNumber,
                StationId = unit.StationId,
                Status = unit.Status,
                Reason = "Thu hồi do sự cố bị hủy",
                ChangedAt = now
            }, cancellationToken);
        }

        // Báo tổ đang chạy: app nhân viên đóng nhiệm vụ ngay (realtime) + push ưu tiên cao để tổ quay về trạm
        foreach (var crewGroup in recalledAssignments
                     .Where(a => a.RescueUnit != null)
                     .GroupBy(a => (a.RescueUnit!.StationId, TeamId: a.StationTeamId ?? a.RescueUnit.StationTeamId)))
        {
            var crewIds = await _notificationService.GetCrewUserIdsAsync(crewGroup.Key.StationId, crewGroup.Key.TeamId, cancellationToken)
                          ?? (IReadOnlyList<Guid>)Array.Empty<Guid>();
            foreach (var assignment in crewGroup)
            {
                await _realtimeNotifier.AssignmentStatusChangedAsync(
                    DispatchService.MapToAssignmentDto(assignment, incident, assignment.RescueUnit), crewIds, cancellationToken);
            }
            await _notificationService.NotifyCrewAsync(crewGroup.Key.StationId, crewGroup.Key.TeamId, new NotificationRequest
            {
                Type = NotificationType.StatusUpdate,
                Title = "LỆNH ĐIỀU PHỐI ĐÃ HỦY",
                Message = new LocalizedText("[{0}] Sự cố \"{1}\" đã bị hủy ({2}). Xe {3} dừng nhiệm vụ và quay về trạm.", incident.Code, incident.Title, note,
                    string.Join(", ", crewGroup.Select(a => a.RescueUnit!.PlateNumber))),
                IncidentId = incident.Id,
                Data = new { assignmentIds = crewGroup.Select(a => a.Id), cancelled = true },
                HighPriority = true
            }, cancellationToken);
        }

        var successMessage = recalledUnits.Count > 0
            ? LocalizationHelper.Localize("Đã hủy sự cố thành công và tự động phát lệnh thu hồi {0} xe cứu hộ quay về trạm.", recalledUnits.Count)
            : "Đã hủy sự cố thành công.";
        return ApiResponseDto<IncidentResponseDto>.SuccessResult(responseDto, successMessage);
    }

    public async Task<ApiResponseDto<IncidentLockDto>> LockIncidentAsync(
        Guid id,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<IncidentLockDto>.NotFoundResult("Không tìm thấy sự cố.");
        }

        var lockScopeError = _currentUser.CheckIncident(incident.ResponsibleStationId);
        if (lockScopeError != null)
        {
            return ApiResponseDto<IncidentLockDto>.ForbiddenResult(lockScopeError);
        }

        if (incident.Status is IncidentStatus.Completed or IncidentStatus.Cancelled)
        {
            return ApiResponseDto<IncidentLockDto>.FailureResult(LocalizationHelper.Localize("Sự cố đã ở trạng thái '{0}', không cần khóa.", incident.Status));
        }

        var now = DateTime.UtcNow;
        var expiresAt = now.Add(SoftLockDuration);
        var acquired = await _incidentRepository.TryAcquireLockAsync(id, operatorId, expiresAt, now, cancellationToken);
        if (!acquired)
        {
            return ApiResponseDto<IncidentLockDto>.ConflictResult(
                LocalizationHelper.Localize("Sự cố đang được xử lý bởi {0}.", incident.LockedByOperator?.FullName ?? LocalizationHelper.Localize("điều phối viên khác")));
        }

        var operatorUser = await _userRepository.GetByIdAsync(operatorId);
        await _realtimeNotifier.IncidentLockChangedAsync(new IncidentLockEventDto
        {
            IncidentId = id,
            LockedByOperatorId = operatorId,
            LockedByOperatorName = operatorUser?.FullName,
            LockExpiresAt = expiresAt,
            ChangedAt = now
        }, incident.ResponsibleStationId, cancellationToken);
        return ApiResponseDto<IncidentLockDto>.SuccessResult(new IncidentLockDto
        {
            IncidentId = id,
            LockedByOperatorId = operatorId,
            LockedByOperatorName = operatorUser?.FullName ?? string.Empty,
            LockExpiresAt = expiresAt
        }, "Đã giữ quyền xử lý sự cố trong 2 phút.");
    }

    public async Task<ApiResponseDto<bool>> UnlockIncidentAsync(
        Guid id,
        Guid operatorId,
        bool force,
        CancellationToken cancellationToken = default)
    {
        var released = await _incidentRepository.ReleaseLockAsync(id, operatorId, force, cancellationToken);
        if (released)
        {
            var incident = await _incidentRepository.GetByIdAsync(id);
            await _realtimeNotifier.IncidentLockChangedAsync(new IncidentLockEventDto { IncidentId = id },
                incident?.ResponsibleStationId, cancellationToken);
        }
        return ApiResponseDto<bool>.SuccessResult(released,
            released ? "Đã nhả quyền xử lý sự cố." : "Sự cố không bị khóa bởi bạn.");
    }

    public async Task<ApiResponseDto<RevealPhoneDto>> RevealReporterPhoneAsync(
        Guid id,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<RevealPhoneDto>.NotFoundResult("Không tìm thấy sự cố.");
        }

        var revealScopeError = _currentUser.CheckIncident(incident.ResponsibleStationId);
        if (revealScopeError != null)
        {
            return ApiResponseDto<RevealPhoneDto>.ForbiddenResult(revealScopeError);
        }

        var actor = await _userRepository.GetByIdAsync(actorUserId);
        if (actor == null || !await CanSeeFullPhoneAsync(incident, actor))
        {
            return ApiResponseDto<RevealPhoneDto>.ForbiddenResult("Bạn không có quyền xem số điện thoại của người báo sự cố này.");
        }

        var phone = incident.ReporterPhone ?? incident.ReportedByUser?.PhoneNumber;

        // BR-32: ghi vết bất biến mỗi lần xem số đầy đủ
        await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = actor.Id,
            ActorRole = actor.Role.ToString(),
            Action = AuditAction.PhoneRevealed,
            Description = $"{actor.FullName} xem số điện thoại đầy đủ của người báo",
            NewStateJson = JsonSerializer.Serialize(new { maskedPhone = PhoneMasking.Mask(phone) })
        }, cancellationToken);
        await _incidentRepository.SaveChangesAsync(cancellationToken);

        return ApiResponseDto<RevealPhoneDto>.SuccessResult(new RevealPhoneDto
        {
            IncidentId = incident.Id,
            PhoneNumber = phone
        }, "Đã ghi nhận lượt xem số điện thoại.");
    }

    public async Task<ApiResponseDto<BlockedNumberDto>> BlockReporterAsync(
        Guid id,
        BlockReporterDto dto,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<BlockedNumberDto>.NotFoundResult("Không tìm thấy sự cố.");
        }

        var blockScopeError = _currentUser.CheckIncident(incident.ResponsibleStationId);
        if (blockScopeError != null)
        {
            return ApiResponseDto<BlockedNumberDto>.ForbiddenResult(blockScopeError);
        }

        var phone = PhoneMasking.Normalize(incident.ReporterPhone ?? incident.ReportedByUser?.PhoneNumber);
        if (phone == null)
        {
            return ApiResponseDto<BlockedNumberDto>.FailureResult("Sự cố không có số điện thoại người báo để chặn.");
        }

        var now = DateTime.UtcNow;
        var existing = await _blockedPhoneRepository.GetActiveBlockAsync(phone, now, cancellationToken);
        if (existing != null)
        {
            return ApiResponseDto<BlockedNumberDto>.ConflictResult("Số điện thoại này đang trong danh sách chặn. Admin có thể gia hạn tại trang quản lý số bị chặn.");
        }

        var block = new BlockedPhoneNumber
        {
            PhoneNumber = phone,
            Duration = dto.Duration,
            BlockedAt = now,
            ExpiresAt = BlockedPhoneNumber.CalculateExpiry(dto.Duration, now),
            Reason = dto.Reason.Trim(),
            IncidentId = incident.Id,
            BlockedByUserId = operatorId
        };
        await _blockedPhoneRepository.AddAsync(block);

        var actor = await _userRepository.GetByIdAsync(operatorId);
        await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = operatorId,
            ActorRole = actor?.Role.ToString() ?? UserRole.Operator.ToString(),
            Action = AuditAction.ReporterBlocked,
            Description = $"Chặn số điện thoại người báo ({dto.Duration}): {dto.Reason.Trim()}",
            NewStateJson = JsonSerializer.Serialize(new { blockId = block.Id, maskedPhone = PhoneMasking.Mask(phone), duration = dto.Duration.ToString(), block.ExpiresAt })
        }, cancellationToken);
        await _incidentRepository.SaveChangesAsync(cancellationToken);

        return ApiResponseDto<BlockedNumberDto>.SuccessResult(new BlockedNumberDto
        {
            Id = block.Id,
            MaskedPhone = PhoneMasking.Mask(phone) ?? string.Empty,
            Duration = block.Duration,
            Status = block.GetStatus(now),
            BlockedAt = block.BlockedAt,
            ExpiresAt = block.ExpiresAt,
            Reason = block.Reason,
            IncidentId = block.IncidentId,
            IncidentCode = incident.Code,
            BlockedByName = actor?.FullName
        }, "Đã chặn số điện thoại báo khống.");
    }

    public async Task<bool> CanAccessIncidentAsync(Guid id, Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId);
        if (user == null) return false;
        if (user.Role == UserRole.Admin) return true;

        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        return incident != null && await CanAccessAsync(incident, user, _userRepository, cancellationToken, _incidentRepository);
    }

    /// <summary>
    /// Người dân có báo cáo đã được Operator xác nhận trùng vào sự cố này (không phải người báo gốc)
    /// </summary>
    internal static async Task<bool> IsConfirmedDuplicateReporterAsync(Incident incident, User user, IIncidentRepository incidentRepository, CancellationToken cancellationToken)
        => user.Role == UserRole.Citizen
           && incident.ReportedByUserId != user.Id
           && (await incidentRepository.GetConfirmedDuplicateReporterIdsAsync(incident.Id, cancellationToken) ?? Array.Empty<Guid>()).Contains(user.Id);

    /// <summary>
    /// Admin: mọi sự cố. Operator: sự cố trạm mình phụ trách (hoặc chưa xác định trạm), hoặc có xe trạm mình đang hỗ trợ.
    /// Citizen: sự cố mình báo. RescueStaff: chỉ khi xe thuộc tổ mình (xe chưa gán tổ: xe trạm mình) đang làm nhiệm vụ
    /// (hoặc vừa hoàn tất ≤ 30 phút) — tổ khác cùng trạm không xem được (CrewScope).
    /// </summary>
    internal static bool CanAccess(Incident incident, User user, Guid? staffTeamId = null)
    {
        var now = DateTime.UtcNow;
        return user.Role switch
        {
            UserRole.Admin => true,
            UserRole.Operator => incident.ResponsibleStationId == null
                                 || incident.ResponsibleStationId == user.StationId
                                 || incident.DispatchAssignments.Any(a => a.IsActive && a.RescueUnit?.StationId == user.StationId),
            UserRole.Citizen => incident.ReportedByUserId == user.Id,
            UserRole.RescueStaff => incident.DispatchAssignments.Any(a => CrewScope.CanWorkOn(user.StationId, staffTeamId, a.RescueUnit)
                                        && (a.IsActive || (a.Status == DispatchAssignmentStatus.Completed
                                                           && a.CompletedAt >= now - StaffAccessAfterCompletion))),
            _ => false
        };
    }

    /// <summary>
    /// CanAccess kèm tra tổ làm việc của nhân viên cứu hộ.
    /// Truyền incidentRepository → người dân có báo cáo đã xác nhận trùng vào sự cố này cũng được xem (bản ẩn thông tin người báo gốc)
    /// </summary>
    internal static async Task<bool> CanAccessAsync(Incident incident, User user, IUserRepository userRepository, CancellationToken cancellationToken = default,
        IIncidentRepository? incidentRepository = null)
    {
        var teamId = user.Role == UserRole.RescueStaff ? await userRepository.GetTeamIdAsync(user.Id, cancellationToken) : null;
        return CanAccess(incident, user, teamId)
               || (incidentRepository != null && await IsConfirmedDuplicateReporterAsync(incident, user, incidentRepository, cancellationToken));
    }

    /// <summary>
    /// Gửi thông báo khẩn tới trung tâm chỉ huy của sự cố: Operator trạm phụ trách + Admin
    /// (trạm chưa có Operator → mọi Operator)
    /// </summary>
    private async Task NotifyCommandCenterAsync(Guid? stationId, NotificationRequest request, CancellationToken cancellationToken)
    {
        var staffRoles = await _userRepository.GetActiveByRolesAsync(new[] { UserRole.Operator, UserRole.Admin });
        var stationOperators = staffRoles.Where(u => u.Role == UserRole.Operator && stationId.HasValue && u.StationId == stationId).ToList();
        var recipients = stationOperators.Count > 0
            ? stationOperators.Concat(staffRoles.Where(u => u.Role == UserRole.Admin))
            : staffRoles;

        await _notificationService.NotifyUsersAsync(recipients.Select(u => u.Id).Distinct().ToList(), request, cancellationToken);
    }

    public async Task<ApiResponseDto<IncidentResponseDto>> TransferIncidentAsync(
        Guid id,
        TransferIncidentDto dto,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetIncidentWithDetailsAsync(id, cancellationToken);
        if (incident == null)
        {
            return ApiResponseDto<IncidentResponseDto>.NotFoundResult("Không tìm thấy sự cố.");
        }

        var scopeError = _currentUser.CheckIncident(incident.ResponsibleStationId);
        if (scopeError != null)
        {
            return ApiResponseDto<IncidentResponseDto>.ForbiddenResult(scopeError);
        }
        if (incident.Status is IncidentStatus.Completed or IncidentStatus.Cancelled)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Không thể chuyển trạm cho sự cố đã đóng.");
        }
        var reason = dto.Reason?.Trim() ?? string.Empty;
        if (reason.Length < 5)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Lý do chuyển trạm tối thiểu 5 ký tự.");
        }
        if (dto.StationId == incident.ResponsibleStationId)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Sự cố đã thuộc trạm này.");
        }

        var target = await _stationRepository.GetByIdAsync(dto.StationId);
        if (target == null || target.IsDeleted)
        {
            return ApiResponseDto<IncidentResponseDto>.NotFoundResult("Không tìm thấy trạm nhận.");
        }
        if (!target.IsActive)
        {
            return ApiResponseDto<IncidentResponseDto>.FailureResult("Trạm nhận đang tạm ngưng hoạt động.");
        }

        var actor = await _userRepository.GetByIdAsync(actorUserId);
        var from = incident.ResponsibleStation;
        var now = DateTime.UtcNow;

        incident.ResponsibleStationId = target.Id;
        incident.ResponsibleStation = target;
        // Nhả khóa mềm để Operator trạm nhận xử lý ngay
        incident.LockedByOperatorId = null;
        incident.LockExpiresAt = null;
        incident.UpdatedAt = now;

        await _incidentRepository.AddAuditTrailAsync(new IncidentAuditTrail
        {
            IncidentId = incident.Id,
            ActorId = actorUserId,
            ActorRole = actor?.Role.ToString(),
            Action = AuditAction.TransferredStation,
            Description = $"Chuyển trạm phụ trách: {from?.Name ?? "(chưa có)"} → {target.Name}. Lý do: {reason}",
            OldStateJson = JsonSerializer.Serialize(new { responsibleStationId = from?.Id }),
            NewStateJson = JsonSerializer.Serialize(new { responsibleStationId = target.Id }),
            Timestamp = now
        }, cancellationToken);
        await _incidentRepository.SaveChangesAsync(cancellationToken);

        var incidentDto = MapToResponseDto(incident);
        if (from != null)
        {
            await _realtimeNotifier.IncidentLockChangedAsync(new IncidentLockEventDto { IncidentId = incident.Id, ChangedAt = now },
                from.Id, cancellationToken);
        }
        await _realtimeNotifier.IncidentTransferredAsync(new IncidentTransferredDto
        {
            IncidentId = incident.Id,
            IncidentTitle = incident.Title,
            FromStationId = from?.Id,
            FromStationName = from?.Name,
            ToStationId = target.Id,
            ToStationName = target.Name,
            Reason = reason,
            TransferredByName = actor?.FullName,
            TransferredAt = now
        }, incidentDto, cancellationToken);

        await NotifyCommandCenterAsync(target.Id, new NotificationRequest
        {
            Type = NotificationType.NewIncident,
            Title = "SỰ CỐ ĐƯỢC CHUYỂN TỚI TRẠM BẠN",
            Message = new LocalizedText("{0} — {1} (từ {2}). Lý do: {3}", incident.Title, incident.LocationAddress, from?.Name ?? "trạm khác", reason),
            IncidentId = incident.Id,
            HighPriority = incident.Severity is SeverityLevel.Level3 or SeverityLevel.Unclassified
        }, cancellationToken);

        return ApiResponseDto<IncidentResponseDto>.SuccessResult(incidentDto, LocalizationHelper.Localize("Đã chuyển sự cố sang {0}.", target.Name));
    }

    /// <summary>
    /// BR-31 / BR-32: Operator, Admin và đội cứu hộ đang làm nhiệm vụ của sự cố được xem số đầy đủ (có ghi vết)
    /// </summary>
    private async Task<bool> CanSeeFullPhoneAsync(Incident incident, User actor)
    {
        var staffTeamId = actor.Role == UserRole.RescueStaff ? await _userRepository.GetTeamIdAsync(actor.Id) : null;
        return actor.Role switch
        {
            UserRole.Admin => true,
            UserRole.Operator => CanAccess(incident, actor),
            UserRole.RescueStaff => incident.DispatchAssignments.Any(a => a.IsActive && CrewScope.CanWorkOn(actor.StationId, staffTeamId, a.RescueUnit)),
            UserRole.Citizen => incident.ReportedByUserId == actor.Id,
            _ => false
        };
    }

    public async Task<ApiResponseDto<PaginatedResultDto<MyReportDto>>> GetMyReportsAsync(
        Guid userId,
        MyReportFilter filter,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 50);
        IncidentStatus? status = filter switch
        {
            MyReportFilter.Completed => IncidentStatus.Completed,
            MyReportFilter.Cancelled => IncidentStatus.Cancelled,
            _ => null
        };

        var (items, total) = await _incidentRepository.GetByReporterAsync(userId, status, pageIndex, pageSize, cancellationToken);
        var dtos = items.Select(i =>
        {
            var assignments = i.DispatchAssignments.Where(a => a.Status != DispatchAssignmentStatus.Cancelled && a.Status != DispatchAssignmentStatus.Rejected).ToList();
            // Cùng quy tắc với IncidentResponseDto.LinkedToIncidentId
            var linked = i.Status == IncidentStatus.Linked || i.CancellationReason == CancellationReason.Duplicate;
            var parent = linked ? i.DuplicateOfIncident : null;
            return new MyReportDto
            {
                Code = i.Code,
                LinkedToIncidentId = linked ? i.DuplicateOfIncidentId : null,
                LinkedToIncidentCode = parent?.Code,
                LinkedToIncidentTitle = parent?.Title,
                LinkedToIncidentAddress = parent?.LocationAddress,
                LinkedToIncidentStatus = parent?.Status,
                Id = i.Id,
                Title = i.Title,
                Description = i.Description,
                LocationAddress = i.LocationAddress,
                Status = i.Status,
                Severity = i.Severity,
                ResolutionSummary = i.ResolutionSummary,
                CancellationReason = i.CancellationReason,
                MediaUrls = i.MediaItems.Where(m => !m.IsDeleted && m.MediaType != MediaType.Audio).Select(m => m.MediaUrl).ToList(),
                MediaItems = i.MediaItems.Where(m => !m.IsDeleted).Select(AudioEvidence.ToDto).ToList(),
                ReportedAt = i.CreatedAt,
                VerifiedAt = i.VerifiedAt,
                DispatchedAt = assignments.Select(a => (DateTime?)a.DispatchedAt).Min(),
                OnSceneAt = assignments.Select(a => a.ArrivedAt).Where(t => t.HasValue).Min(),
                CompletedAt = i.ClosedAt,
                // Chỉ xe tổ đã nhận lệnh (lượt chờ nhận / từ chối / bị hủy không phải xe tới chỗ người dân)
                DispatchedUnits = assignments.Where(a => a.Status is DispatchAssignmentStatus.Accepted or DispatchAssignmentStatus.EnRoute
                        or DispatchAssignmentStatus.OnScene or DispatchAssignmentStatus.Completed)
                    .Select(a => new MyReportUnitDto
                {
                    PlateNumber = a.RescueUnit?.PlateNumber ?? string.Empty,
                    UnitType = a.RescueUnit?.UnitType ?? RescueUnitType.Ambulance,
                    StationName = a.RescueUnit?.Station?.Name,
                    Status = a.Status
                }).ToList()
            };
        }).ToList();

        return ApiResponseDto<PaginatedResultDto<MyReportDto>>.SuccessResult(
            new PaginatedResultDto<MyReportDto>(dtos, total, pageIndex, pageSize));
    }

    public async Task<ApiResponseDto<PaginatedResultDto<AuditTrailEntryDto>>> GetAuditTrailAsync(
        AuditTrailFilterDto filter,
        CancellationToken cancellationToken = default)
    {
        if (filter.From.HasValue && filter.To.HasValue && filter.From > filter.To)
        {
            return ApiResponseDto<PaginatedResultDto<AuditTrailEntryDto>>.FailureResult("Ngày bắt đầu phải trước hoặc bằng ngày kết thúc.");
        }

        // Mã đủ (SC-yyMMdd-NNNN) → đúng một sự cố; một phần mã (VD "0042", "261117") → lọc theo mã chứa chuỗi đó
        string? codeFragment = null;
        if (!filter.IncidentId.HasValue && !string.IsNullOrWhiteSpace(filter.IncidentCode))
        {
            var byCode = await _incidentRepository.GetIdByCodeAsync(filter.IncidentCode, cancellationToken);
            if (byCode != null)
            {
                filter.IncidentId = byCode;
            }
            else
            {
                codeFragment = filter.IncidentCode.Trim();
            }
        }

        Guid? scopeStationId = null;
        if (codeFragment != null && _currentUser.IsStationScoped())
        {
            // Operator tìm theo một phần mã: chỉ sự cố trạm mình (hoặc chưa gán trạm)
            if (!_currentUser.StationId.HasValue)
            {
                return ApiResponseDto<PaginatedResultDto<AuditTrailEntryDto>>.ForbiddenResult(OperatorScope.NoStationMessage);
            }
            scopeStationId = _currentUser.StationId;
        }
        else if (_currentUser.IsStationScoped())
        {
            var scoped = filter.IncidentId.HasValue ? await _incidentRepository.GetByIdAsync(filter.IncidentId.Value) : null;
            var auditScopeError = scoped == null
                ? OperatorScope.OtherStationMessage
                : _currentUser.CheckIncident(scoped.ResponsibleStationId);
            if (auditScopeError != null)
            {
                return ApiResponseDto<PaginatedResultDto<AuditTrailEntryDto>>.ForbiddenResult(auditScopeError);
            }
        }

        var pageSize = Math.Clamp(filter.PageSize, 1, 100);
        var (items, total) = await _incidentRepository.GetAuditTrailsAsync(
            filter.IncidentId, filter.ActorId, filter.Action, filter.From, filter.To,
            filter.PageIndex, pageSize, cancellationToken, codeFragment, scopeStationId);

        var dtos = items.Select(a => new AuditTrailEntryDto
        {
            Id = a.Id,
            IncidentId = a.IncidentId,
            IncidentCode = a.Incident?.Code,
            IncidentTitle = a.Incident?.Title,
            ActorId = a.ActorId,
            ActorName = a.Actor?.FullName ?? (a.ActorRole == "AI_Worker" ? "AI Worker" : a.ActorRole),
            ActorRole = a.ActorRole,
            Action = a.Action,
            Description = a.Description,
            OldStateJson = a.OldStateJson,
            NewStateJson = a.NewStateJson,
            Timestamp = a.Timestamp
        }).ToList();

        return ApiResponseDto<PaginatedResultDto<AuditTrailEntryDto>>.SuccessResult(
            new PaginatedResultDto<AuditTrailEntryDto>(dtos, total, filter.PageIndex, pageSize));
    }

    internal static IncidentResponseDto MapToResponseDto(
        Incident incident,
        AiClassificationResultDto? directAiResult = null,
        bool revealPhone = false)
    {
        string? Phone(string? raw) => revealPhone ? raw : PhoneMasking.Mask(raw);

        AiClassificationResultDto? aiDto = directAiResult;

        if (aiDto == null && incident.AiClassification != null)
        {
            aiDto = new AiClassificationResultDto
            {
                SeverityScore = (int)incident.AiClassification.SeverityScore,
                IncidentType = AiClassificationResultDto.ToIncidentTypeLabel(incident.AiClassification.EventType),
                IsTrafficJam = incident.AiClassification.IsTrafficJam,
                TrafficJamStatus = incident.AiClassification.TrafficJamStatus,
                TrafficJamEvidence = incident.AiClassification.TrafficJamEvidence,
                TrafficJamVerifiedByUserId = incident.AiClassification.TrafficJamVerifiedByUserId,
                TrafficJamVerifiedAt = incident.AiClassification.TrafficJamVerifiedAt,
                HazardTags = incident.AiClassification.HazardTags,
                Summary = incident.AiClassification.Summary,
                ConfidenceScore = incident.AiClassification.ConfidenceScore,
                ConfidenceSource = incident.AiClassification.ConfidenceSource,
                EnsembleVotes = AutoDispatchService.ParseVotes(incident.AiClassification.EnsembleVotesJson),
                ModelName = incident.AiClassification.ModelName,
                RawResponse = incident.AiClassification.RawResponse,
                IsSuccess = incident.AiClassification.IsSuccess,
                ErrorMessage = incident.AiClassification.ErrorMessage,
                ProcessingDurationMs = incident.AiClassification.ProcessingDurationMs ?? 0
            };
        }
        else if (aiDto != null && incident.AiClassification != null)
        {
            // Bảo toàn thông tin xác nhận của người dùng nếu có
            if (incident.AiClassification.TrafficJamVerifiedByUserId != null)
            {
                aiDto.TrafficJamStatus = incident.AiClassification.TrafficJamStatus;
                aiDto.TrafficJamEvidence = incident.AiClassification.TrafficJamEvidence;
                aiDto.TrafficJamVerifiedByUserId = incident.AiClassification.TrafficJamVerifiedByUserId;
                aiDto.TrafficJamVerifiedAt = incident.AiClassification.TrafficJamVerifiedAt;
                aiDto.IsTrafficJam = incident.AiClassification.IsTrafficJam;
            }
        }

        if (aiDto != null)
        {
            AiTextLocalization.Restore(aiDto);
            // Existing JSON columns preserve full scores: RawResponse (YOLO) and EnsembleVotesJson (CNN).
            var distributions = AiProbabilityDistribution.Collect(aiDto.RawResponse, aiDto.EnsembleVotes);
            if (distributions.Count > 0) aiDto.ModelProbabilities = distributions;
        }

        // Map hồ sơ y tế chuyên sâu & người liên hệ khẩn cấp nếu sự cố gắn với tài khoản người dùng
        IncidentReporterMedicalDto? medicalProfile = null;
        if (incident.ReportedByUser != null)
        {
            medicalProfile = new IncidentReporterMedicalDto
            {
                UserId = incident.ReportedByUser.Id,
                FullName = incident.ReportedByUser.FullName,
                PhoneNumber = Phone(incident.ReportedByUser.PhoneNumber) ?? string.Empty,
                BloodType = incident.ReportedByUser.BloodType?.ToString(),
                MedicalNotes = incident.ReportedByUser.MedicalNotes,
                ChronicConditions = incident.ReportedByUser.ChronicConditions ?? new(),
                Allergies = incident.ReportedByUser.Allergies ?? new(),
                CurrentMedications = incident.ReportedByUser.CurrentMedications ?? new(),
                MobilityLimitations = incident.ReportedByUser.MobilityLimitations ?? new(),
                PreferredLanguage = incident.ReportedByUser.PreferredLanguage,
                DependentsNote = incident.ReportedByUser.DependentsNote,
                HouseholdMembersCount = incident.ReportedByUser.HouseholdMembersCount ?? 1,
                EmergencyContactName = incident.ReportedByUser.EmergencyContactName,
                EmergencyContactPhone = Phone(incident.ReportedByUser.EmergencyContactPhone),
                EmergencyContactRelationship = incident.ReportedByUser.EmergencyContactRelationship
            };
        }

        var hasActiveLock = incident.LockedByOperatorId.HasValue
                            && incident.LockExpiresAt.HasValue
                            && incident.LockExpiresAt.Value > DateTime.UtcNow;

        return new IncidentResponseDto
        {
            Id = incident.Id,
            Code = incident.Code,
            Title = incident.Title,
            Description = incident.Description,
            Latitude = incident.Latitude,
            Longitude = incident.Longitude,
            LocationAddress = incident.LocationAddress,
            Status = incident.Status,
            Severity = incident.Severity,
            ReportedByUserId = incident.ReportedByUserId,
            ReporterName = incident.ReporterName ?? incident.ReportedByUser?.FullName,
            ReporterPhone = Phone(incident.ReporterPhone ?? incident.ReportedByUser?.PhoneNumber),
            VerifiedByUserId = incident.VerifiedByUserId,
            VerifiedByUserName = incident.VerifiedByUser?.FullName,
            VerifiedAt = incident.VerifiedAt,
            OperatorNotes = incident.OperatorNotes,
            CreatedAt = incident.CreatedAt,
            UpdatedAt = incident.UpdatedAt,
            LockedByOperatorId = hasActiveLock ? incident.LockedByOperatorId : null,
            LockedByOperatorName = hasActiveLock ? incident.LockedByOperator?.FullName : null,
            LockExpiresAt = hasActiveLock ? incident.LockExpiresAt : null,
            ResponsibleStationId = incident.ResponsibleStationId,
            ResponsibleStationName = incident.ResponsibleStation?.Name,
            IsOutOfServiceArea = incident.IsOutOfServiceArea,
            DistanceOutsideAreaKm = incident.DistanceOutsideAreaKm,
            StaleFlaggedAt = incident.StaleFlaggedAt,
            EventType = incident.EventType != IncidentEventType.None
                ? incident.EventType
                : incident.AiClassification?.EventType ?? IncidentEventType.None,
            ReportedEventType = incident.ReportedEventType,
            ReportedIncidentTypeCode = incident.ReportedIncidentTypeCode,
            IncidentTypeCode = incident.IncidentTypeCode ?? DispatchScoring.IncidentTypeCodeFor(incident),
            AutoDispatchState = incident.AutoDispatchState,
            AutoDispatchNote = string.IsNullOrWhiteSpace(incident.AutoDispatchNote) ? null : LocalizationHelper.Localize(incident.AutoDispatchNote),
            AutoDispatchReasonCode = incident.AutoDispatchReasonCode,
            SuspectedDuplicateOfIncidentId = incident.SuspectedDuplicateOfIncidentId,
            LinkedReportCount = incident.LinkedReportCount,
            LinkedToIncidentId = incident.Status == IncidentStatus.Linked || incident.CancellationReason == CancellationReason.Duplicate
                ? incident.DuplicateOfIncidentId : null,
            Source = incident.Source,
            CancellationReason = incident.CancellationReason,
            CancelledAt = incident.CancelledAt,
            CancelledByUserId = incident.CancelledByUserId,
            CancelledByName = incident.CancelledByUser?.FullName,
            CancellationNote = incident.CancellationNote,
            MediaItems = incident.MediaItems.Where(m => !m.IsDeleted).Select(AudioEvidence.ToDto).ToList(),
            AiClassification = aiDto,
            ReporterMedicalProfile = medicalProfile
        };
    }
}
