using System.Linq.Expressions;
using EmergencyDispatch.Application.DTOs.Ai;
using EmergencyDispatch.Application.DTOs.Common;
using EmergencyDispatch.Application.DTOs.Incident;
using EmergencyDispatch.Application.DTOs.Notification;
using EmergencyDispatch.Application.DTOs.Settings;
using EmergencyDispatch.Application.Interfaces;
using EmergencyDispatch.Application.Services;
using EmergencyDispatch.Application.Validators;
using EmergencyDispatch.Domain.Entities;
using EmergencyDispatch.Domain.Enums;
using EmergencyDispatch.Domain.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace EmergencyDispatch.Tests.Application;

public class IncidentServiceTests
{
    private readonly Mock<IIncidentRepository> _incidents = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IBlockedPhoneRepository> _blocked = new();
    private readonly Mock<IAiClassificationService> _ai = new();
    private readonly Mock<IAiAnalysisQueue> _queue = new();
    private readonly Mock<IRealtimeNotifier> _rt = new();
    private readonly Mock<INotificationService> _notify = new();
    private readonly Mock<IGuestCancellationTokenService> _guest = new();
    private readonly Mock<IIncidentFollowUpService> _followUp = new();
    private readonly Mock<IStationRepository> _stations = new();
    private readonly Mock<ISystemSettingsService> _settings = new();
    private readonly Mock<ICurrentUserContext> _me = new();
    private readonly Mock<IRoutingService> _routing = new();
    private readonly ServiceAreaSettingsDto _area = new() { Enabled = false };
    private readonly Station _q7 = new() { Name = "Q7", Latitude = 10.732842, Longitude = 106.719688, CoverageRadiusKm = 10, IsActive = true };
    private readonly Guid _operatorId = Guid.NewGuid();
    private readonly IncidentService _svc;
    private readonly IAudioUploadTokenService _audioTokens = new EmergencyDispatch.API.Services.AudioUploadTokenService(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());

    public IncidentServiceTests()
    {
        var cfg = TestHelpers.Config(("Cloudinary:CloudName", "demo"));
        _stations.Setup(s => s.GetAllAsync(It.IsAny<Expression<Func<Station, bool>>?>(), It.IsAny<Func<IQueryable<Station>, IQueryable<Station>>?>()))
            .ReturnsAsync(new[] { _q7 });
        _settings.Setup(s => s.GetServiceAreaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_area);
        _guest.Setup(g => g.Create(It.IsAny<Guid>())).Returns("guest-token");
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).ReturnsAsync((Incident i) => i);
        _users.Setup(u => u.GetActiveByRolesAsync(It.IsAny<IReadOnlyCollection<UserRole>>())).ReturnsAsync(new List<User>());
        _me.SetupGet(m => m.Role).Returns(UserRole.Operator);
        _me.SetupGet(m => m.StationId).Returns(_q7.Id);
        _svc = new IncidentService(_incidents.Object, _users.Object, _blocked.Object, _ai.Object, _queue.Object, _rt.Object, _notify.Object,
            new CreateIncidentDtoValidator(cfg), new CreateOperatorIncidentDtoValidator(cfg), NullLogger<IncidentService>.Instance,
            _guest.Object, _stations.Object, _settings.Object, _me.Object, _followUp.Object, _routing.Object, audioTokens: _audioTokens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_AudioIsStoredWithClientTextAndOnlyPhotoIsQueued(bool withPhoto)
    {
        var photo = "https://res.cloudinary.com/demo/image/upload/a.jpg";
        var dto = withPhoto ? Sos(photo) : Sos();
        var media = new IncidentMediaDto { MediaUrl = "https://res.cloudinary.com/demo/video/authenticated/v1/emergency_dispatch/audio/a.webm",
            PublicId = "emergency_dispatch/audio/a", MediaType = MediaType.Audio, DurationSeconds = 10, MimeType = "audio/webm", FileSizeBytes = 1000 };
        dto.Description = "Có người bị thương";
        dto.AudioAttachments.Add(new() { UploadToken = _audioTokens.Create(media, null) });
        Incident? saved = null;
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).Callback<Incident>(i => saved = i).ReturnsAsync((Incident i) => i);
        var result = await _svc.CreateIncidentAsync(dto);
        Assert.True(result.Success);
        var audio = Assert.Single(saved!.MediaItems, m => m.MediaType == MediaType.Audio);
        Assert.Equal("Có người bị thương", saved.Description);
        Assert.Equal(saved.Description, result.Data!.Description);
        Assert.Contains(result.Data.MediaItems, m => m.Id == audio.Id && m.DurationSeconds == 10);
        if (withPhoto) _queue.Verify(q => q.EnqueueAsync(It.Is<AiAnalysisJob>(j => j.MediaUrl == photo && j.AdditionalContext == saved.Description), It.IsAny<CancellationToken>()), Times.Once);
        else { Assert.Equal(IncidentStatus.Pending, saved.Status); _queue.Verify(q => q.EnqueueAsync(It.IsAny<AiAnalysisJob>(), It.IsAny<CancellationToken>()), Times.Never); }
    }

    [Fact]
    public async Task Create_InvalidAudioReceiptDoesNotCreateAnIncident()
    {
        var dto = Sos(); dto.AudioAttachments.Add(new() { UploadToken = "invalid" });
        Assert.False((await _svc.CreateIncidentAsync(dto)).Success);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
    }

    [Fact]
    public async Task Create_IdempotentReplayDoesNotRequireReuploadingAnExpiredAudioReceipt()
    {
        var existing = Existing(IncidentStatus.Pending, i => i.ReporterPhone = "0901234567");
        var dto = Sos(); dto.IdempotencyKey = Guid.NewGuid().ToString();
        dto.AudioAttachments.Add(new() { UploadToken = "expired-receipt" });
        _incidents.Setup(i => i.GetIdByIdempotencyKeyAsync(dto.IdempotencyKey, It.IsAny<CancellationToken>())).ReturnsAsync(existing.Id);
        var result = await _svc.CreateIncidentAsync(dto);
        Assert.True(result.Success); Assert.True(result.Data!.IdempotentReplay); Assert.Equal(existing.Id, result.Data.Id);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
    }

    private static CreateIncidentDto Sos(params string[] media) => new()
    {
        Description = "Cháy",
        Latitude = 10.7335,
        Longitude = 106.7192,
        LocationAddress = " 1 Nguyễn Thị Thập ",
        ReporterPhone = "+84901234567",
        MediaUrls = media.ToList()
    };

    private Incident Existing(IncidentStatus status, Action<Incident>? tweak = null)
    {
        var inc = new Incident { Title = "Cháy", Status = status, ResponsibleStationId = _q7.Id, CreatedAt = DateTime.UtcNow.AddMinutes(-3) };
        tweak?.Invoke(inc);
        _incidents.Setup(i => i.GetIncidentWithDetailsAsync(inc.Id, It.IsAny<CancellationToken>())).ReturnsAsync(inc);
        return inc;
    }

    // =============== CreateIncident (SOS) ===============
    [Fact]
    public async Task Create_UsesShortestRoadStation_AndNotifiesThatStation()
    {
        var roadNearest = new Station { Name = "Road nearest", Latitude = 10.75, Longitude = 106.72,
            CoverageRadiusKm = 0, IsActive = true };
        _stations.Setup(s => s.GetAllAsync(It.IsAny<Expression<Func<Station, bool>>?>(), It.IsAny<Func<IQueryable<Station>, IQueryable<Station>>?>()))
            .ReturnsAsync(new[] { _q7, roadNearest });
        _routing.Setup(r => r.GetLegsToAsync(It.IsAny<IReadOnlyList<(double Lat, double Lng)>>(),
                It.IsAny<double>(), It.IsAny<double>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RoadLeg?[] { new(8, 16), new(4, 8) });
        Incident? saved = null;
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).Callback<Incident>(i => saved = i).ReturnsAsync((Incident i) => i);

        var result = await _svc.CreateIncidentAsync(Sos());

        Assert.True(result.Success);
        Assert.Equal(roadNearest.Id, saved!.ResponsibleStationId);
        Assert.Equal(roadNearest.Id, result.Data!.ResponsibleStationId);
        _rt.Verify(n => n.IncidentCreatedAsync(It.Is<IncidentResponseDto>(i => i.ResponsibleStationId == roadNearest.Id),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_InvalidDto_ReturnsValidationErrors()
    {
        var dto = Sos();
        dto.Latitude = 200;

        var r = await _svc.CreateIncidentAsync(dto);

        Assert.False(r.Success);
        Assert.NotEmpty(r.Errors!);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
    }

    [Fact]
    public async Task Create_BlockedPhone_IsForbidden()
    {
        _blocked.Setup(b => b.GetActiveBlockAsync("0901234567", It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(new BlockedPhoneNumber());

        var r = await _svc.CreateIncidentAsync(Sos());

        Assert.False(r.Success);
        Assert.Equal(ApiErrorCodes.Forbidden, r.ErrorCode);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
    }

    [Fact]
    public async Task Create_RecentActiveIncidentWithin3Minutes_IsTooManyRequests()
    {
        DateTime since = default;
        _incidents.Setup(i => i.HasRecentActiveIncidentAsync(null, "0901234567", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback<Guid?, string?, DateTime, CancellationToken>((_, _, s, _) => since = s).ReturnsAsync(true);

        var r = await _svc.CreateIncidentAsync(Sos());

        Assert.False(r.Success);
        Assert.InRange((DateTime.UtcNow - since).TotalMinutes, 2.9, 3.1);
    }

    // =============== Idempotency-Key (FR-CIT-02) ===============
    private const string IdemKey = "3f2b8c1e-0a4d-4f7e-9b6a-1c2d3e4f5a6b";

    [Fact]
    public async Task Create_WithIdempotencyKey_StoresKeyOnNewIncident()
    {
        Incident? saved = null;
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).Callback<Incident>(i => saved = i).ReturnsAsync((Incident i) => i);
        var dto = Sos();
        dto.IdempotencyKey = $"  {IdemKey} ";

        var r = await _svc.CreateIncidentAsync(dto);

        Assert.True(r.Success);
        Assert.Equal(IdemKey, saved!.IdempotencyKey);
        Assert.False(r.Data!.IdempotentReplay);
    }

    [Fact]
    public async Task Create_SameKeySameGuest_ReturnsExistingIncident_EvenWithin3MinuteBlock()
    {
        var existing = Existing(IncidentStatus.AiProcessing, i => { i.ReporterPhone = "0901234567"; i.IdempotencyKey = IdemKey; });
        _incidents.Setup(i => i.GetIdByIdempotencyKeyAsync(IdemKey, It.IsAny<CancellationToken>())).ReturnsAsync(existing.Id);
        _incidents.Setup(i => i.HasRecentActiveIncidentAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var dto = Sos();
        dto.IdempotencyKey = IdemKey;

        var r = await _svc.CreateIncidentAsync(dto);

        Assert.True(r.Success, r.Message);
        Assert.Equal(existing.Id, r.Data!.Id);
        Assert.True(r.Data.IdempotentReplay);
        Assert.False(string.IsNullOrEmpty(r.Data.GuestCancellationToken));
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
        _rt.Verify(n => n.IncidentCreatedAsync(It.IsAny<IncidentResponseDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_SameKeyOtherReporter_IsConflict()
    {
        var existing = Existing(IncidentStatus.AiProcessing, i => { i.ReportedByUserId = Guid.NewGuid(); i.IdempotencyKey = IdemKey; });
        _incidents.Setup(i => i.GetIdByIdempotencyKeyAsync(IdemKey, It.IsAny<CancellationToken>())).ReturnsAsync(existing.Id);
        var dto = Sos();
        dto.IdempotencyKey = IdemKey;

        var r = await _svc.CreateIncidentAsync(dto);

        Assert.Equal(ApiErrorCodes.Conflict, r.ErrorCode);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("has space inside key")]
    [InlineData("khóa-có-dấu-tiếng-việt")]
    public async Task Create_InvalidIdempotencyKey_IsRejected(string key)
    {
        var dto = Sos();
        dto.IdempotencyKey = key;

        var r = await _svc.CreateIncidentAsync(dto);

        Assert.False(r.Success);
        Assert.Contains("Idempotency-Key", r.Message);   // bản VI hoặc EN tùy culture khi chạy test
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
    }

    [Fact]
    public async Task Create_WithoutMedia_IsPendingUnclassified_NotQueuedForAi()
    {
        Incident? saved = null;
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).Callback<Incident>(i => saved = i).ReturnsAsync((Incident i) => i);

        var r = await _svc.CreateIncidentAsync(Sos());

        Assert.True(r.Success);
        Assert.Equal(IncidentStatus.Pending, saved!.Status);
        Assert.Equal(SeverityLevel.Unclassified, saved.Severity);
        Assert.Equal("0901234567", saved.ReporterPhone);
        Assert.Equal("1 Nguyễn Thị Thập", saved.LocationAddress);
        Assert.Equal("Sự cố tại  1 Nguyễn Thị Thập ", saved.Title);
        Assert.Equal(_q7.Id, saved.ResponsibleStationId);
        Assert.Contains(saved.AuditTrails, a => a.Action == AuditAction.Created);
        _queue.Verify(q => q.EnqueueAsync(It.IsAny<AiAnalysisJob>(), It.IsAny<CancellationToken>()), Times.Never);
        _rt.Verify(n => n.IncidentCreatedAsync(It.IsAny<IncidentResponseDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_WithPhoto_QueuesFirstPhotoForAi()
    {
        Incident? saved = null;
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).Callback<Incident>(i => saved = i).ReturnsAsync((Incident i) => i);
        var video = "https://res.cloudinary.com/demo/video/upload/a.mp4";
        var photo = "https://res.cloudinary.com/demo/image/upload/b.jpg";

        await _svc.CreateIncidentAsync(Sos(video, photo));

        Assert.Equal(IncidentStatus.AiProcessing, saved!.Status);
        Assert.Contains(saved.MediaItems, m => m.MediaUrl == video && m.MediaType == MediaType.Video);
        _queue.Verify(q => q.EnqueueAsync(It.Is<AiAnalysisJob>(j => j.IncidentId == saved.Id && j.MediaUrl == photo), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_VideoOnly_IsNotQueuedForAi()
    {
        await _svc.CreateIncidentAsync(Sos("https://res.cloudinary.com/demo/video/upload/a.mov"));

        _queue.Verify(q => q.EnqueueAsync(It.IsAny<AiAnalysisJob>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_Guest_ReceivesCancellationToken_LoggedInUserDoesNot()
    {
        var citizen = new User { FullName = "Dân", PhoneNumber = "0912345678", Role = UserRole.Citizen };
        _users.Setup(u => u.GetByIdWithDetailsAsync(citizen.Id)).ReturnsAsync(citizen);

        var guest = await _svc.CreateIncidentAsync(Sos());
        var dto = Sos();
        dto.ReporterPhone = null;
        var user = await _svc.CreateIncidentAsync(dto, citizen.Id);

        Assert.Equal("guest-token", guest.Data!.GuestCancellationToken);
        Assert.Null(user.Data!.GuestCancellationToken);
        Assert.Equal("Dân", user.Data.ReporterName);
    }

    private void EnableAreaFarFromSos(bool rejectOutside)
    {
        _area.Enabled = true;
        _area.RejectOutside = rejectOutside;
        _area.Name = "HCM";
        _area.CenterLat = 10.0;
        _area.CenterLng = 106.0;
        _area.RadiusKm = 5;
    }

    [Fact]
    public async Task Create_OutsideServiceArea_RejectEnabled_IsRejectedWithoutSaving()
    {
        EnableAreaFarFromSos(rejectOutside: true);

        var r = await _svc.CreateIncidentAsync(Sos());

        Assert.False(r.Success);
        Assert.Equal(ApiErrorCodes.OutOfServiceArea, r.ErrorCode);
        Assert.Contains("\"HCM\"", r.Message);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
        _rt.Verify(n => n.IncidentCreatedAsync(It.IsAny<IncidentResponseDto>(), It.IsAny<CancellationToken>()), Times.Never);
        _queue.Verify(q => q.EnqueueAsync(It.IsAny<AiAnalysisJob>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_InsideServiceArea_RejectEnabled_IsAccepted()
    {
        _area.Enabled = true;
        _area.Name = "Q7";
        _area.CenterLat = 10.7335;
        _area.CenterLng = 106.7192;
        _area.RadiusKm = 5;

        var r = await _svc.CreateIncidentAsync(Sos());

        Assert.True(r.Success);
        Assert.False(r.Data!.IsOutOfServiceArea);
    }

    [Fact]
    public async Task Create_OutsideServiceArea_RejectDisabled_IsAcceptedButFlaggedAndAlerted()
    {
        EnableAreaFarFromSos(rejectOutside: false);
        Incident? saved = null;
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).Callback<Incident>(i => saved = i).ReturnsAsync((Incident i) => i);

        var r = await _svc.CreateIncidentAsync(Sos());

        Assert.True(r.Success);
        Assert.True(saved!.IsOutOfServiceArea);
        Assert.True(saved.DistanceOutsideAreaKm > 0);
        Assert.Contains(saved.AuditTrails, a => a.Action == AuditAction.OutOfServiceArea);
        _rt.Verify(n => n.OutOfAreaAlertAsync(It.IsAny<OutOfAreaAlertDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Detail_RestoresPerModelProbabilitiesFromExistingJsonColumns()
    {
        var vote = new AiModelVoteDto
        {
            Model = "YOLO11n-cls (7 levels)", IsAvailable = true, IncidentType = "fire", Severity = 1, Confidence = 0.4,
            AllProbabilities = new()
            {
                ["fire_L1"] = 0.4, ["fire_L2"] = 0.2, ["fire_L3"] = 0.12,
                ["accident_L1"] = 0.1, ["accident_L2"] = 0.1, ["accident_L3"] = 0.05, ["none"] = 0.03
            }
        };
        var incident = new Incident
        {
            Title = "Probability persistence", Status = IncidentStatus.AiProcessed,
            AiClassification = new AiClassification
            {
                ModelName = "TriageVL-3B", EventType = IncidentEventType.FireExplosion, SeverityScore = SeverityLevel.Level2,
                IsSuccess = true, ConfidenceScore = 0.95,
                EnsembleVotesJson = System.Text.Json.JsonSerializer.Serialize(new[] { vote })
            }
        };
        _incidents.Setup(i => i.GetIncidentWithDetailsAsync(incident.Id, It.IsAny<CancellationToken>())).ReturnsAsync(incident);

        var result = await _svc.GetIncidentByIdAsync(incident.Id);

        Assert.True(result.Success);
        var ai = result.Data!.AiClassification!;
        var distribution = Assert.Single(ai.ModelProbabilities);
        Assert.Equal(0.72, distribution.IncidentTypeProbabilities!["fire"], 6);
        Assert.Equal(0.95, ai.ConfidenceScore);
        Assert.Equal(2, ai.SeverityScore);
        Assert.Equal(0.4, Assert.Single(ai.EnsembleVotes!).Confidence);
    }

    // =============== ProcessAiAnalysis ===============
    private static AiClassificationResultDto AiResult(int severity = 2, string type = "fire", bool ok = true)
        => new() { SeverityScore = severity, IncidentType = type, IsSuccess = ok, ModelName = "TriageVL-3B", HazardTags = new() { "fire" }, ConfidenceScore = 0.9 };

    [Fact]
    public async Task Ai_AppliesResultWhenStillProcessing()
    {
        var inc = Existing(IncidentStatus.AiProcessing);
        _ai.Setup(a => a.AnalyzeAsync("u", null, It.IsAny<CancellationToken>())).ReturnsAsync(AiResult());

        await _svc.ProcessAiAnalysisAsync(new AiAnalysisJob(inc.Id, "u", null, DateTime.UtcNow));

        Assert.Equal(IncidentStatus.AiProcessed, inc.Status);
        Assert.Equal(SeverityLevel.Level2, inc.Severity);
        Assert.Equal(IncidentEventType.FireExplosion, inc.EventType);
        Assert.Equal("TriageVL-3B", inc.AiClassification!.ModelName);
        _incidents.Verify(i => i.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _rt.Verify(n => n.IncidentUpdatedAsync(It.IsAny<IncidentResponseDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Ai_DoesNotOverrideOperatorDecision()
    {
        var inc = Existing(IncidentStatus.Verified, i => i.Severity = SeverityLevel.Level3);
        _ai.Setup(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(AiResult(1));

        await _svc.ProcessAiAnalysisAsync(new AiAnalysisJob(inc.Id, "u", null, DateTime.UtcNow));

        Assert.Equal(IncidentStatus.Verified, inc.Status);
        Assert.Equal(SeverityLevel.Level3, inc.Severity);
        Assert.Equal(SeverityLevel.Level1, inc.AiClassification!.SeverityScore);
    }

    [Fact]
    public async Task Ai_CancelledOrMissingIncident_IsSkipped()
    {
        var inc = Existing(IncidentStatus.Cancelled);
        _ai.Setup(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(AiResult());

        await _svc.ProcessAiAnalysisAsync(new AiAnalysisJob(inc.Id, "u", null, DateTime.UtcNow));
        await _svc.ProcessAiAnalysisAsync(new AiAnalysisJob(Guid.NewGuid(), "u", null, DateTime.UtcNow));

        _incidents.Verify(i => i.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Ai_AlreadyAnalyzed_IsNotDuplicated()
    {
        var inc = Existing(IncidentStatus.AiProcessed, i => i.AiClassification = new AiClassification { ModelName = "x" });
        _ai.Setup(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(AiResult());

        await _svc.ProcessAiAnalysisAsync(new AiAnalysisJob(inc.Id, "u", null, DateTime.UtcNow));

        _incidents.Verify(i => i.AddAuditTrailAsync(It.IsAny<IncidentAuditTrail>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Ai_FailedResult_FallsBackToUnclassified()
    {
        var inc = Existing(IncidentStatus.AiProcessing);
        _ai.Setup(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiClassificationResultDto.CreateFallback("timeout"));

        await _svc.ProcessAiAnalysisAsync(new AiAnalysisJob(inc.Id, "u", null, DateTime.UtcNow));

        Assert.Equal(IncidentStatus.AiProcessed, inc.Status);
        Assert.Equal(SeverityLevel.Unclassified, inc.Severity);
        Assert.False(inc.AiClassification!.IsSuccess);
    }

    [Fact]
    public async Task Ai_SaveConflict_RetriesOnceWithoutCallingModelAgain()
    {
        // After ClearChangeTracker the repository reloads a fresh copy from the database
        var inc = new Incident { Status = IncidentStatus.AiProcessing };
        var reloaded = new Incident { Id = inc.Id, Status = IncidentStatus.AiProcessing };
        _incidents.SetupSequence(i => i.GetIncidentWithDetailsAsync(inc.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inc)
            .ReturnsAsync(reloaded);
        _ai.Setup(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(AiResult());
        _incidents.SetupSequence(i => i.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("concurrency"))
            .Returns(Task.CompletedTask);

        await _svc.ProcessAiAnalysisAsync(new AiAnalysisJob(inc.Id, "u", null, DateTime.UtcNow));

        _ai.Verify(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _incidents.Verify(i => i.ClearChangeTracker(), Times.Once);
        _incidents.Verify(i => i.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Equal(IncidentStatus.AiProcessed, reloaded.Status);
    }

    // =============== Verify ===============
    private static VerifyIncidentDto Verify(SeverityLevel s, string? notes = null, IncidentEventType? type = null)
        => new() { ConfirmedSeverity = s, OperatorNotes = notes, ConfirmedEventType = type };

    [Fact]
    public async Task Verify_AcceptingAiResult_SetsVerified()
    {
        var inc = Existing(IncidentStatus.AiProcessed, i =>
        {
            i.Severity = SeverityLevel.Level2;
            i.EventType = IncidentEventType.FireExplosion;
            i.AiClassification = new AiClassification { SeverityScore = SeverityLevel.Level2, EventType = IncidentEventType.FireExplosion };
            i.ReportedByUserId = Guid.NewGuid();
        });

        var r = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level2), _operatorId);

        Assert.True(r.Success);
        Assert.Equal(IncidentStatus.Verified, inc.Status);
        Assert.Equal(_operatorId, inc.VerifiedByUserId);
        Assert.NotNull(inc.ResponseTimeMs);
        _incidents.Verify(i => i.AddAuditTrailAsync(It.Is<IncidentAuditTrail>(a => a.Action == AuditAction.Verified), It.IsAny<CancellationToken>()), Times.Once);
        _notify.Verify(n => n.NotifyUsersAsync(It.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(inc.ReportedByUserId!.Value)), It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Verify_OverrideWithoutReason_IsRejected_WithReason_IsAudited()
    {
        var inc = Existing(IncidentStatus.AiProcessed, i =>
        {
            i.Severity = SeverityLevel.Level1;
            i.AiClassification = new AiClassification { SeverityScore = SeverityLevel.Level1, EventType = IncidentEventType.FireExplosion };
        });

        var noReason = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level3, "abc"), _operatorId);
        var withReason = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level3, "Lửa lan sang nhà bên"), _operatorId);

        Assert.False(noReason.Success);
        Assert.True(withReason.Success);
        _incidents.Verify(i => i.AddAuditTrailAsync(It.Is<IncidentAuditTrail>(a => a.Action == AuditAction.SeverityOverridden), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Verify_UnclassifiedIncident_RequiresNotesAndEventType()
    {
        var inc = Existing(IncidentStatus.Pending);

        var noNotes = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level2), _operatorId);
        var noType = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level2, "Đã gọi xác minh"), _operatorId);
        var ok = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level2, "Đã gọi xác minh", IncidentEventType.TrafficAccident), _operatorId);

        Assert.False(noNotes.Success);
        Assert.False(noType.Success);
        Assert.True(ok.Success);
        Assert.Equal(IncidentEventType.TrafficAccident, inc.EventType);
    }

    [Theory]
    [InlineData(IncidentStatus.Verified)]
    [InlineData(IncidentStatus.Dispatched)]
    [InlineData(IncidentStatus.Completed)]
    [InlineData(IncidentStatus.Cancelled)]
    public async Task Verify_WrongStatus_IsRejected(IncidentStatus status)
    {
        var inc = Existing(status);

        Assert.False((await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level2, "notes ok", IncidentEventType.FireExplosion), _operatorId)).Success);
    }

    [Fact]
    public async Task Verify_EscalatedButNotYetVerified_IsAllowed()
    {
        var inc = Existing(IncidentStatus.Escalated, i => i.EventType = IncidentEventType.FireExplosion);

        Assert.True((await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level3, "Đã xác minh"), _operatorId)).Success);
    }

    [Fact]
    public async Task Verify_LockedByAnotherOperator_IsConflict()
    {
        var inc = Existing(IncidentStatus.AiProcessed, i => { i.LockedByOperatorId = Guid.NewGuid(); i.LockExpiresAt = DateTime.UtcNow.AddMinutes(1); });

        var r = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level2, "notes ok", IncidentEventType.FireExplosion), _operatorId);

        Assert.Equal(ApiErrorCodes.Conflict, r.ErrorCode);
    }

    [Fact]
    public async Task Verify_OtherStationIncident_IsForbidden()
    {
        var inc = Existing(IncidentStatus.AiProcessed, i => i.ResponsibleStationId = Guid.NewGuid());

        var r = await _svc.VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level2), _operatorId);

        Assert.Equal(ApiErrorCodes.Forbidden, r.ErrorCode);
    }

    [Fact]
    public async Task Verify_InvalidTrafficJamDecision_IsRejected()
    {
        var inc = Existing(IncidentStatus.AiProcessed, i => i.EventType = IncidentEventType.TrafficAccident);
        var dto = Verify(SeverityLevel.Level1, "Đã xác minh");
        dto.ConfirmedTrafficJamStatus = TrafficJamStatus.NoEvidence;

        Assert.False((await _svc.VerifyIncidentAsync(inc.Id, dto, _operatorId)).Success);
        _incidents.Verify(i => i.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // =============== Cancel ===============
    private User UserWith(UserRole role)
    {
        var u = new User { FullName = role.ToString(), Role = role };
        _users.Setup(x => x.GetByIdAsync(u.Id)).ReturnsAsync(u);
        return u;
    }

    [Fact]
    public async Task Cancel_ByReporterBeforeDispatch_Succeeds()
    {
        var citizen = UserWith(UserRole.Citizen);
        var inc = Existing(IncidentStatus.AiProcessed, i => i.ReportedByUserId = citizen.Id);

        var r = await _svc.CancelIncidentAsync(inc.Id, "Báo nhầm", citizen.Id);

        Assert.True(r.Success);
        Assert.Equal(IncidentStatus.Cancelled, inc.Status);
        Assert.Equal(CancellationReason.CitizenCancelled, inc.CancellationReason);
    }

    [Fact]
    public async Task Cancel_ByOtherCitizen_IsRejected()
    {
        var other = UserWith(UserRole.Citizen);
        var inc = Existing(IncidentStatus.Pending, i => i.ReportedByUserId = Guid.NewGuid());

        Assert.False((await _svc.CancelIncidentAsync(inc.Id, "x", other.Id)).Success);
        Assert.Equal(IncidentStatus.Pending, inc.Status);
    }

    [Fact]
    public async Task Cancel_ByReporterAfterDispatch_IsRejected()
    {
        var citizen = UserWith(UserRole.Citizen);
        var inc = Existing(IncidentStatus.Dispatched, i => i.ReportedByUserId = citizen.Id);

        Assert.False((await _svc.CancelIncidentAsync(inc.Id, "x", citizen.Id)).Success);
    }

    [Fact]
    public async Task Cancel_ByOperator_RecallsActiveUnits()
    {
        var op = UserWith(UserRole.Operator);
        var unit = new RescueUnit { PlateNumber = "51A-1", Status = RescueUnitStatus.Dispatched };
        var inc = Existing(IncidentStatus.Dispatched, i =>
            i.DispatchAssignments.Add(new DispatchAssignment { RescueUnit = unit, Status = DispatchAssignmentStatus.Dispatched }));

        var r = await _svc.CancelIncidentAsync(inc.Id, "Báo giả", op.Id, reasonCode: CancellationReason.FalseReport);

        Assert.True(r.Success);
        Assert.Equal(RescueUnitStatus.Available, unit.Status);
        Assert.Equal(DispatchAssignmentStatus.Cancelled, inc.DispatchAssignments.Single().Status);
        Assert.Equal(CancellationReason.FalseReport, inc.CancellationReason);
        _rt.Verify(n => n.RescueUnitStatusChangedAsync(It.IsAny<RescueUnitStatusEventDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private IncidentService ServiceWithCleanup(Mock<IEscalationRepository> esc, Mock<IFieldRequestService> requests)
        => new(_incidents.Object, _users.Object, _blocked.Object, _ai.Object, _queue.Object, _rt.Object, _notify.Object,
            new CreateIncidentDtoValidator(TestHelpers.Config(("Cloudinary:CloudName", "demo"))), new CreateOperatorIncidentDtoValidator(TestHelpers.Config(("Cloudinary:CloudName", "demo"))), NullLogger<IncidentService>.Instance,
            _guest.Object, _stations.Object, _settings.Object, _me.Object, _followUp.Object, _routing.Object,
            escalationRepository: esc.Object, fieldRequestService: requests.Object);

    [Fact]
    public async Task Cancel_WithRunningTeam_LocksNotifiesCrewRecordsHistory_ClosesEscalation_CancelsRequests()
    {
        var op = UserWith(UserRole.Operator);
        var teamId = Guid.NewGuid();
        var crew = new List<Guid> { Guid.NewGuid() };
        var unit = new RescueUnit { PlateNumber = "51A-1", Status = RescueUnitStatus.Dispatched, StationId = _q7.Id, StationTeamId = teamId };
        var assignment = new DispatchAssignment { RescueUnit = unit, RescueUnitId = unit.Id, StationTeamId = teamId, Status = DispatchAssignmentStatus.EnRoute };
        var inc = Existing(IncidentStatus.Escalated, i => { i.Code = "SC-261118-0007"; i.DispatchAssignments.Add(assignment); });
        var lockScope = new Mock<IIncidentLockScope>();
        _incidents.Setup(i => i.BeginLockedTransactionAsync(inc.Id, It.IsAny<CancellationToken>())).ReturnsAsync(lockScope.Object);
        _notify.Setup(n => n.GetCrewUserIdsAsync(_q7.Id, teamId, It.IsAny<CancellationToken>())).ReturnsAsync(crew);
        var esc = new Mock<IEscalationRepository>();
        var requests = new Mock<IFieldRequestService>();
        NotificationRequest? push = null;
        _notify.Setup(n => n.NotifyCrewAsync(_q7.Id, teamId, It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid?, NotificationRequest, CancellationToken>((_, _, n, _) => push = n);

        var r = await ServiceWithCleanup(esc, requests).CancelIncidentAsync(inc.Id, "Báo giả", op.Id, reasonCode: CancellationReason.FalseReport);

        Assert.True(r.Success, r.Message);
        Assert.Equal(DispatchAssignmentStatus.Cancelled, assignment.Status);
        var h = Assert.Single(assignment.StatusHistories);
        Assert.Equal(DispatchAssignmentStatus.EnRoute, h.OldStatus);
        Assert.Equal(DispatchAssignmentStatus.Cancelled, h.NewStatus);
        lockScope.Verify(l => l.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        _rt.Verify(n => n.AssignmentStatusChangedAsync(It.Is<EmergencyDispatch.Application.DTOs.Dispatch.DispatchAssignmentResponseDto>(d => d.Status == DispatchAssignmentStatus.Cancelled),
            crew, It.IsAny<CancellationToken>()), Times.Once);
        Assert.NotNull(push);
        Assert.True(push!.HighPriority);
        Assert.StartsWith("[SC-261118-0007]", push.Message.Vi);
        esc.Verify(e => e.ResolveOpenLogsAsync(inc.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        requests.Verify(f => f.CancelOpenAsync(inc.Id, null, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancel_IncidentClosedWhileWaitingForLock_IsConflict_NothingChanged()
    {
        var op = UserWith(UserRole.Operator);
        var unit = new RescueUnit { PlateNumber = "51A-1", Status = RescueUnitStatus.OnScene };
        var assignment = new DispatchAssignment { RescueUnit = unit, Status = DispatchAssignmentStatus.OnScene };
        var inc = Existing(IncidentStatus.InProgress, i => i.DispatchAssignments.Add(assignment));
        _incidents.Setup(i => i.ReloadAsync(inc, It.IsAny<CancellationToken>()))
            .Callback(() => inc.Status = IncidentStatus.Completed).Returns(Task.CompletedTask); // tổ vừa nghiệm thu xong

        var r = await _svc.CancelIncidentAsync(inc.Id, "Báo giả", op.Id, reasonCode: CancellationReason.FalseReport);

        Assert.Equal(ApiErrorCodes.Conflict, r.ErrorCode);
        Assert.Equal(DispatchAssignmentStatus.OnScene, assignment.Status);
        Assert.Equal(RescueUnitStatus.OnScene, unit.Status);
    }

    [Fact]
    public async Task Cancel_ByReporter_DispatchedWhileWaitingForLock_IsRejected()
    {
        var reporter = UserWith(UserRole.Citizen);
        var inc = Existing(IncidentStatus.Verified, i => i.ReportedByUserId = reporter.Id);
        _incidents.Setup(i => i.ReloadAsync(inc, It.IsAny<CancellationToken>()))
            .Callback(() => inc.Status = IncidentStatus.Dispatched).Returns(Task.CompletedTask); // Operator vừa điều xe

        var r = await _svc.CancelIncidentAsync(inc.Id, "Không cần nữa", reporter.Id);

        Assert.False(r.Success);
        Assert.Equal(IncidentStatus.Dispatched, inc.Status);
        _incidents.Verify(i => i.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Verify_EscalatedUnverified_ClosesEscalationLogs()
    {
        var inc = Existing(IncidentStatus.Escalated, i =>
        {
            i.Severity = SeverityLevel.Level3;
            i.EventType = IncidentEventType.FireExplosion;
            i.AiClassification = new AiClassification { SeverityScore = SeverityLevel.Level3, EventType = IncidentEventType.FireExplosion };
        });
        var esc = new Mock<IEscalationRepository>();
        esc.Setup(e => e.ResolveOpenLogsAsync(inc.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(2);

        var r = await ServiceWithCleanup(esc, new Mock<IFieldRequestService>()).VerifyIncidentAsync(inc.Id, Verify(SeverityLevel.Level3, "Lửa lan sang nhà bên"), _operatorId);

        Assert.True(r.Success, r.Message);
        Assert.Equal(IncidentStatus.Verified, inc.Status);
        esc.Verify(e => e.ResolveOpenLogsAsync(inc.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        _incidents.Verify(i => i.AddAuditTrailAsync(It.Is<IncidentAuditTrail>(a => a.Action == AuditAction.DeEscalated), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancel_OperatorCannotUseSystemReasonCodes()
    {
        var op = UserWith(UserRole.Operator);
        var inc = Existing(IncidentStatus.Pending);

        await _svc.CancelIncidentAsync(inc.Id, "x", op.Id, reasonCode: CancellationReason.AutoExpired);

        Assert.Equal(CancellationReason.Other, inc.CancellationReason);
    }

    [Theory]
    [InlineData(IncidentStatus.Completed)]
    [InlineData(IncidentStatus.Cancelled)]
    public async Task Cancel_FinishedIncident_IsRejected(IncidentStatus status)
    {
        var op = UserWith(UserRole.Operator);
        var inc = Existing(status);

        Assert.False((await _svc.CancelIncidentAsync(inc.Id, "x", op.Id)).Success);
    }

    [Fact]
    public async Task Cancel_Anonymous_IsRejected()
    {
        var inc = Existing(IncidentStatus.Pending);

        Assert.False((await _svc.CancelIncidentAsync(inc.Id, "x")).Success);
    }

    [Fact(Skip = "Known gap: guest cancellation token is issued on SOS creation but never validated; guests cannot cancel (SRS allows session-only guest cancel).")]
    public async Task Cancel_GuestWithValidCancellationToken_Succeeds()
    {
        var inc = Existing(IncidentStatus.Pending);
        _guest.Setup(g => g.Validate(inc.Id, "guest-token")).Returns(true);

        Assert.True((await _svc.CancelIncidentAsync(inc.Id, "Báo nhầm", null, default, "guest-token")).Success);
    }

    [Fact]
    public async Task FlagStale_MarksUnverifiedIncident_AuditsAndWarnsCommandCenter_WithoutCancelling()
    {
        var stale = Existing(IncidentStatus.AiProcessed, i => i.CreatedAt = DateTime.UtcNow.AddHours(-30));
        var op = new User { FullName = "Op Q7", Role = UserRole.Operator, StationId = _q7.Id };
        var admin = new User { FullName = "Admin", Role = UserRole.Admin };
        _users.Setup(u => u.GetActiveByRolesAsync(It.IsAny<IReadOnlyCollection<UserRole>>())).ReturnsAsync(new List<User> { op, admin });
        _incidents.Setup(i => i.GetStaleUnverifiedIdsAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { stale.Id });

        var n = await _svc.FlagStaleIncidentsAsync(TimeSpan.FromHours(24));

        Assert.Equal(1, n);
        Assert.NotNull(stale.StaleFlaggedAt);
        Assert.Equal(IncidentStatus.AiProcessed, stale.Status);
        Assert.Null(stale.CancellationReason);
        _incidents.Verify(i => i.AddAuditTrailAsync(It.Is<IncidentAuditTrail>(a =>
            a.Action == AuditAction.StaleFlagged && a.ActorRole == "System" && a.IncidentId == stale.Id), It.IsAny<CancellationToken>()), Times.Once);
        _notify.Verify(x => x.NotifyUsersAsync(
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(op.Id) && ids.Contains(admin.Id)),
            It.Is<NotificationRequest>(r => r.IncidentId == stale.Id && r.HighPriority && r.Type == NotificationType.Escalation),
            It.IsAny<CancellationToken>()), Times.Once);
        _rt.Verify(r => r.IncidentUpdatedAsync(It.Is<IncidentResponseDto>(d => d.IsStale), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(IncidentStatus.Verified)]
    [InlineData(IncidentStatus.Dispatched)]
    [InlineData(IncidentStatus.Completed)]
    [InlineData(IncidentStatus.Cancelled)]
    public async Task FlagStale_SkipsIncidentsThatAreNoLongerAwaitingVerification(IncidentStatus status)
    {
        var inc = Existing(status);
        _incidents.Setup(i => i.GetStaleUnverifiedIdsAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { inc.Id });

        var n = await _svc.FlagStaleIncidentsAsync(TimeSpan.FromHours(24));

        Assert.Equal(0, n);
        Assert.Null(inc.StaleFlaggedAt);
        Assert.Equal(status, inc.Status);
        _notify.Verify(x => x.NotifyUsersAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FlagStale_AlreadyFlagged_IsNotFlaggedOrNotifiedAgain()
    {
        var flaggedAt = DateTime.UtcNow.AddHours(-2);
        var inc = Existing(IncidentStatus.Pending, i => i.StaleFlaggedAt = flaggedAt);
        _incidents.Setup(i => i.GetStaleUnverifiedIdsAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { inc.Id });

        var n = await _svc.FlagStaleIncidentsAsync(TimeSpan.FromHours(24));

        Assert.Equal(0, n);
        Assert.Equal(flaggedAt, inc.StaleFlaggedAt);
        _notify.Verify(x => x.NotifyUsersAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // =============== Lock ===============
    [Fact]
    public async Task Lock_Acquired_ReturnsTwoMinuteLockAndBroadcasts()
    {
        var inc = Existing(IncidentStatus.AiProcessed);
        DateTime expires = default;
        _incidents.Setup(i => i.TryAcquireLockAsync(inc.Id, _operatorId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid, DateTime, DateTime, CancellationToken>((_, _, e, _, _) => expires = e).ReturnsAsync(true);

        var r = await _svc.LockIncidentAsync(inc.Id, _operatorId);

        Assert.True(r.Success);
        Assert.InRange((expires - DateTime.UtcNow).TotalSeconds, 115, 121);
        _rt.Verify(n => n.IncidentLockChangedAsync(It.Is<IncidentLockEventDto>(e => e.LockedByOperatorId == _operatorId), _q7.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Lock_HeldByOther_IsConflict()
    {
        var inc = Existing(IncidentStatus.AiProcessed);

        var r = await _svc.LockIncidentAsync(inc.Id, _operatorId);

        Assert.Equal(ApiErrorCodes.Conflict, r.ErrorCode);
    }

    [Fact]
    public async Task Lock_UnknownOrFinished_IsRejected()
    {
        var done = Existing(IncidentStatus.Completed);

        Assert.Equal(ApiErrorCodes.NotFound, (await _svc.LockIncidentAsync(Guid.NewGuid(), _operatorId)).ErrorCode);
        Assert.False((await _svc.LockIncidentAsync(done.Id, _operatorId)).Success);
    }

    [Fact]
    public async Task Unlock_OnlyBroadcastsWhenReleased()
    {
        var id = Guid.NewGuid();

        var r = await _svc.UnlockIncidentAsync(id, _operatorId, force: false);

        Assert.False(r.Data);
        _rt.Verify(n => n.IncidentLockChangedAsync(It.IsAny<IncidentLockEventDto>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // =============== Access ===============
    [Fact]
    public async Task CanAccess_RulesPerRole()
    {
        var citizen = UserWith(UserRole.Citizen);
        var stranger = UserWith(UserRole.Citizen);
        var admin = UserWith(UserRole.Admin);
        var op = UserWith(UserRole.Operator);
        op.StationId = _q7.Id;
        var opOther = UserWith(UserRole.Operator);
        opOther.StationId = Guid.NewGuid();
        var inc = Existing(IncidentStatus.Pending, i => i.ReportedByUserId = citizen.Id);

        Assert.True(await _svc.CanAccessIncidentAsync(inc.Id, citizen.Id));
        Assert.False(await _svc.CanAccessIncidentAsync(inc.Id, stranger.Id));
        Assert.True(await _svc.CanAccessIncidentAsync(inc.Id, admin.Id));
        Assert.True(await _svc.CanAccessIncidentAsync(inc.Id, op.Id));
        Assert.False(await _svc.CanAccessIncidentAsync(inc.Id, opOther.Id));
        Assert.False(await _svc.CanAccessIncidentAsync(inc.Id, Guid.NewGuid()));
    }

    // Người có báo cáo đã được Operator xác nhận trùng xem được sự cố gốc, nhưng không thấy thông tin cá nhân người báo gốc
    [Fact]
    public async Task ConfirmedDuplicateReporter_CanViewParent_WithoutOriginalReporterData()
    {
        var owner = UserWith(UserRole.Citizen);
        owner.FullName = "Người báo gốc";
        var duplicateReporter = UserWith(UserRole.Citizen);
        var stranger = UserWith(UserRole.Citizen);
        var parent = Existing(IncidentStatus.Dispatched, i =>
        {
            i.ReportedByUserId = owner.Id;
            i.ReportedByUser = owner;
            i.ReporterName = "Người báo gốc";
            i.ReporterPhone = "0901234567";
            i.OperatorNotes = "ghi chú nội bộ";
            i.MediaItems.Add(new IncidentMedia { MediaUrl = "https://res.cloudinary.com/demo/image/upload/owner.jpg" });
        });
        _incidents.Setup(r => r.GetConfirmedDuplicateReporterIdsAsync(parent.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { duplicateReporter.Id });

        Assert.True(await _svc.CanAccessIncidentAsync(parent.Id, duplicateReporter.Id));
        Assert.False(await _svc.CanAccessIncidentAsync(parent.Id, stranger.Id));

        parent.Description = "Nội dung giọng nói riêng tư";
        var view = await _svc.GetIncidentByIdAsync(parent.Id, duplicateReporter.Id);
        Assert.True(view.Success);
        var dto = view.Data!;
        Assert.True(dto.ViewedAsDuplicateReporter);
        Assert.Empty(dto.Description);
        Assert.Equal(parent.Code, dto.Code);
        Assert.Equal(IncidentStatus.Dispatched, dto.Status);
        Assert.Null(dto.ReportedByUserId);
        Assert.Null(dto.ReporterName);
        Assert.Null(dto.ReporterPhone);
        Assert.Null(dto.ReporterMedicalProfile);
        Assert.Null(dto.OperatorNotes);
        Assert.Empty(dto.MediaItems);

        var own = await _svc.GetIncidentByIdAsync(parent.Id, owner.Id);
        Assert.False(own.Data!.ViewedAsDuplicateReporter);
        Assert.Equal(parent.Description, own.Data.Description);
        Assert.Equal("0901234567", own.Data.ReporterPhone);

        Assert.False((await _svc.GetIncidentByIdAsync(parent.Id, stranger.Id)).Success);
    }

    // =============== BR-07 hooks: linking on SOS, quick check, parent cancel ===============
    private Incident LinkParent(double distance = 40)
    {
        var parent = new Incident { Title = "Cháy", Status = IncidentStatus.Dispatched, ResponsibleStationId = Guid.NewGuid(), EventType = IncidentEventType.FireExplosion };
        _followUp.Setup(f => f.FindLinkParentAsync(It.IsAny<Incident>(), It.IsAny<CancellationToken>())).ReturnsAsync((parent, distance));
        _followUp.Setup(f => f.OnReportLinkedAsync(It.IsAny<Incident>(), parent, distance, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LinkedToIncidentDto { IncidentId = parent.Id, AssignedUnitPlates = new() { "51B-001" } });
        return parent;
    }

    [Fact]
    public async Task Create_NearOpenIncident_IsLinked_SkipsTriageAndOperatorQueue()
    {
        Incident? saved = null;
        _incidents.Setup(i => i.AddAsync(It.IsAny<Incident>())).Callback<Incident>(i => saved = i).ReturnsAsync((Incident i) => i);
        var parent = LinkParent();
        var dto = Sos();
        dto.ReportedEventType = IncidentEventType.FireExplosion;

        var r = await _svc.CreateIncidentAsync(dto);

        Assert.True(r.Success);
        Assert.Equal(IncidentStatus.Linked, saved!.Status);
        Assert.Equal(parent.Id, saved.DuplicateOfIncidentId);
        Assert.Equal(parent.ResponsibleStationId, saved.ResponsibleStationId);
        Assert.Equal(40, saved.LinkDistanceMeters);
        Assert.Equal(IncidentEventType.FireExplosion, saved.ReportedEventType);
        Assert.NotNull(saved.LatestReportAt);
        Assert.Equal(parent.Id, r.Data!.LinkedTo!.IncidentId);
        Assert.Equal(parent.Id, r.Data.LinkedToIncidentId);
        Assert.Equal("guest-token", r.Data.GuestCancellationToken);
        Assert.Contains("51B-001", r.Message);
        _queue.Verify(q => q.EnqueueAsync(It.IsAny<AiAnalysisJob>(), It.IsAny<CancellationToken>()), Times.Never);
        _rt.Verify(n => n.IncidentCreatedAsync(It.IsAny<IncidentResponseDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_LinkedWithPhoto_QueuesQuickCheckOnly()
    {
        LinkParent();
        await _svc.CreateIncidentAsync(Sos("https://res.cloudinary.com/demo/image/upload/b.jpg"));
        _queue.Verify(q => q.EnqueueAsync(It.Is<AiAnalysisJob>(j => j.QuickCheckOnly), It.IsAny<CancellationToken>()), Times.Once);
        _queue.Verify(q => q.EnqueueAsync(It.Is<AiAnalysisJob>(j => !j.QuickCheckOnly), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessAi_QuickCheckJob_DelegatesToFollowUp()
    {
        var job = new AiAnalysisJob(Guid.NewGuid(), "u", null, DateTime.UtcNow, QuickCheckOnly: true);
        await _svc.ProcessAiAnalysisAsync(job);
        _followUp.Verify(f => f.HandleQuickCheckAsync(job, It.IsAny<CancellationToken>()), Times.Once);
        _ai.Verify(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Cancel_ParentWithLinkedReports_RestoresThem()
    {
        var op = UserWith(UserRole.Operator);
        op.StationId = _q7.Id;
        var inc = Existing(IncidentStatus.Verified, i => i.LinkedReportCount = 2);

        await _svc.CancelIncidentAsync(inc.Id, "Báo sai", op.Id);

        _followUp.Verify(f => f.RestoreLinkedReportsAsync(inc.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancel_LinkedReport_DecrementsParentCounter()
    {
        var citizen = UserWith(UserRole.Citizen);
        var parentId = Guid.NewGuid();
        var inc = Existing(IncidentStatus.Linked, i => { i.ReportedByUserId = citizen.Id; i.DuplicateOfIncidentId = parentId; });

        await _svc.CancelIncidentAsync(inc.Id, "Báo nhầm", citizen.Id);

        _incidents.Verify(i => i.AdjustLinkedReportCountAsync(parentId, -1, null, It.IsAny<CancellationToken>()), Times.Once);
        _followUp.Verify(f => f.RestoreLinkedReportsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(IncidentStatus.Pending)]
    [InlineData(IncidentStatus.Linked)]
    [InlineData(IncidentStatus.Cancelled)]
    public async Task MyReports_MediaUrlsAreVisualOnly_MetadataRetainsOwnAudio_NotParentOrDeletedMedia(IncidentStatus status)
    {
        var userId = Guid.NewGuid();
        var parent = new Incident { ReportedByUserId = Guid.NewGuid() };
        var parentAudio = new IncidentMedia { MediaType = MediaType.Audio, MediaUrl = "https://private.example/parent.m4a" };
        parent.MediaItems.Add(parentAudio);
        var report = new Incident
        {
            ReportedByUserId = userId, Status = status,
            CancellationReason = status == IncidentStatus.Cancelled ? CancellationReason.Duplicate : null,
            DuplicateOfIncidentId = parent.Id, DuplicateOfIncident = parent
        };
        var photo = new IncidentMedia { MediaType = MediaType.Photo, MediaUrl = "https://media.example/photo.jpg" };
        var video = new IncidentMedia { MediaType = MediaType.Video, MediaUrl = "https://media.example/video.mp4" };
        var audio = new IncidentMedia
        {
            MediaType = MediaType.Audio,
            MediaUrl = "https://res.cloudinary.com/demo/video/authenticated/v1/emergency_dispatch/audio/own.webm",
            PublicId = "emergency_dispatch/audio/own", MimeType = "audio/webm", FileSizeBytes = 1234, DurationSeconds = 8.5
        };
        var deletedPhoto = new IncidentMedia { MediaType = MediaType.Photo, MediaUrl = "https://media.example/deleted.jpg", IsDeleted = true };
        var deletedAudio = new IncidentMedia { MediaType = MediaType.Audio, MediaUrl = "https://private.example/deleted.m4a", IsDeleted = true };
        foreach (var media in new[] { photo, video, audio, deletedPhoto, deletedAudio }) report.MediaItems.Add(media);
        _incidents.Setup(i => i.GetByReporterAsync(userId, null, 1, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new List<Incident> { report }, 1));

        var result = await _svc.GetMyReportsAsync(userId, MyReportFilter.All, 1, 20);

        Assert.True(result.Success);
        var dto = Assert.Single(result.Data!.Items);
        Assert.Equal(report.Id, dto.Id);
        Assert.Equal(new[] { photo.MediaUrl, video.MediaUrl }, dto.MediaUrls);
        Assert.Equal(new[] { photo.Id, video.Id, audio.Id }, dto.MediaItems.Select(m => m.Id));
        var audioDto = Assert.Single(dto.MediaItems, m => m.MediaType == MediaType.Audio);
        Assert.Equal(audio.Id, audioDto.Id);
        Assert.Equal(audio.MediaUrl, audioDto.MediaUrl);
        Assert.Equal(audio.PublicId, audioDto.PublicId);
        Assert.Equal(audio.MimeType, audioDto.MimeType);
        Assert.Equal(audio.FileSizeBytes, audioDto.FileSizeBytes);
        Assert.Equal(audio.DurationSeconds, audioDto.DurationSeconds);
        Assert.DoesNotContain(dto.MediaItems, m => m.Id == parentAudio.Id);
        _incidents.Verify(i => i.GetByReporterAsync(userId, null, 1, 20, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MyReports_NoActiveMedia_ReturnsEmptyMediaCollections(bool withDeletedMedia)
    {
        var userId = Guid.NewGuid();
        var report = new Incident { ReportedByUserId = userId };
        if (withDeletedMedia) report.MediaItems.Add(new IncidentMedia { MediaType = MediaType.Audio, IsDeleted = true });
        _incidents.Setup(i => i.GetByReporterAsync(userId, null, 1, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new List<Incident> { report }, 1));

        var dto = Assert.Single((await _svc.GetMyReportsAsync(userId, MyReportFilter.All, 1, 20)).Data!.Items);

        Assert.Empty(dto.MediaUrls);
        Assert.Empty(dto.MediaItems);
    }

    [Fact]
    public async Task MyReports_LinkedAndDuplicate_CarryParentIncident_OthersDoNot()
    {
        var userId = Guid.NewGuid();
        var parent = new Incident { Title = "Cháy kho Tân Thuận", LocationAddress = "KCX Tân Thuận", Status = IncidentStatus.InProgress };
        var linked = new Incident { ReportedByUserId = userId, Status = IncidentStatus.Linked, DuplicateOfIncidentId = parent.Id, DuplicateOfIncident = parent };
        var duplicate = new Incident { ReportedByUserId = userId, Status = IncidentStatus.Cancelled, CancellationReason = CancellationReason.Duplicate, DuplicateOfIncidentId = parent.Id, DuplicateOfIncident = parent };
        // Đã tách khỏi sự cố gốc (FK còn sót) → không coi là gom
        var unlinked = new Incident { ReportedByUserId = userId, Status = IncidentStatus.Verified, DuplicateOfIncidentId = parent.Id, DuplicateOfIncident = parent };
        _incidents.Setup(i => i.GetByReporterAsync(userId, null, 1, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new List<Incident> { linked, duplicate, unlinked }, 3));

        var items = (await _svc.GetMyReportsAsync(userId, MyReportFilter.All, 1, 20)).Data!.Items.ToList();

        foreach (var dto in items.Take(2))
        {
            Assert.Equal(parent.Id, dto.LinkedToIncidentId);
            Assert.Equal("Cháy kho Tân Thuận", dto.LinkedToIncidentTitle);
            Assert.Equal("KCX Tân Thuận", dto.LinkedToIncidentAddress);
            Assert.Equal(IncidentStatus.InProgress, dto.LinkedToIncidentStatus);
        }
        Assert.Null(items[2].LinkedToIncidentId);
        Assert.Null(items[2].LinkedToIncidentTitle);
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(10, false, false)]
    [InlineData(60, true, true)]
    public async Task Create_ConfiguredCooldownControlsWindow_ForGuestAndCitizen_IndependentOfAlerts(int minutes, bool alertsEnabled, bool authenticated)
    {
        Guid? userId = authenticated ? Guid.NewGuid() : null;
        _settings.Setup(s => s.GetCitizenIncidentAlertSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CitizenIncidentAlertSettingsDto { Enabled = alertsEnabled, ReportCooldownMinutes = minutes });
        var before = DateTime.UtcNow;
        DateTime cutoff = default;
        _incidents.Setup(i => i.HasRecentActiveIncidentAsync(userId, "0901234567", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback<Guid?, string?, DateTime, CancellationToken>((_, _, since, _) => cutoff = since).ReturnsAsync(true);

        var response = await _svc.CreateIncidentAsync(Sos(), userId);

        Assert.False(response.Success);
        Assert.Equal(ApiErrorCodes.TooManyRequests, response.ErrorCode);
        Assert.InRange(cutoff, before.AddMinutes(-minutes), DateTime.UtcNow.AddMinutes(-minutes));
        Assert.Contains(minutes.ToString(), response.Message);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_ZeroCooldownSkipsRecentIncidentCheck_AndCreatesReport(bool alertsEnabled)
    {
        _settings.Setup(s => s.GetCitizenIncidentAlertSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CitizenIncidentAlertSettingsDto { Enabled = alertsEnabled, ReportCooldownMinutes = 0 });
        _incidents.Setup(i => i.HasRecentActiveIncidentAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _svc.CreateIncidentAsync(Sos());

        Assert.True(result.Success, result.Message);
        _incidents.Verify(i => i.HasRecentActiveIncidentAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _incidents.Verify(i => i.AddAsync(It.IsAny<Incident>()), Times.Once);
    }

}
