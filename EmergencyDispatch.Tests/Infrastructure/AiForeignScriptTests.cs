using System.Text.Json;
using EmergencyDispatch.Application.DTOs.Ai;
using EmergencyDispatch.Application.Localization;
using EmergencyDispatch.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace EmergencyDispatch.Tests.Infrastructure;

/// <summary>
/// Qwen-VL chêm tiếng Trung giữa mô tả tiếng Việt (SC-261129-0085 / 0086): backend bỏ đoạn chữ ngoài bảng Latin
/// </summary>
public class AiForeignScriptTests
{
    private const string Img = "https://res.cloudinary.com/demo/image/upload/a.jpg";

    // Mô tả thật lưu trong DB ngày 29/11/2026
    private const string Real0086 = "Một đám khói đen lớn bốc lên từ một tòa nhà công nghiệp trong một khu vực đô thị, cho thấy một vụ hỏa hoạn结构性重大。火灾正在吞噬多个楼层，并对生命和财产构成重大威胁。";
    private const string Real0085 = "Công trình cao tầng bị bao phủ trong biển lửa và khói đen lớn bốc lên trời, cho thấy một vụ hỏa hoạn结构性重大。 lửa đang lan rộng đến nhiều tầng và gây nguy hiểm trực tiếp đối với người dân trong khu vực nhà ở xung quanh.";

    [Fact]
    public void Clean_RealCodeSwitchedDescriptions()
    {
        Assert.Equal("Một đám khói đen lớn bốc lên từ một tòa nhà công nghiệp trong một khu vực đô thị, cho thấy một vụ hỏa hoạn.",
            AiForeignScriptFilter.Clean(Real0086));
        Assert.Equal("Công trình cao tầng bị bao phủ trong biển lửa và khói đen lớn bốc lên trời, cho thấy một vụ hỏa hoạn. Lửa đang lan rộng đến nhiều tầng và gây nguy hiểm trực tiếp đối với người dân trong khu vực nhà ở xung quanh.",
            AiForeignScriptFilter.Clean(Real0085));
    }

    [Theory]
    [InlineData("火灾正在吞噬多个楼层，并对生命和财产构成重大威胁。")]
    [InlineData("Cháy 火灾正在吞噬多个楼层并对生命和财产构成重大威胁")]
    [InlineData("화재가 발생했습니다")]
    [InlineData("Пожар в здании")]
    public void Clean_MostlyForeign_ReturnsNull(string text) => Assert.Null(AiForeignScriptFilter.Clean(text));

    [Theory]
    [InlineData("Cháy nhà dân, khói đen dày đặc; nhiệt độ 45℃ — “nguy hiểm”… → 3–5 phút.")]
    [InlineData("A multi-vehicle collision on the highway, two cars overturned.")]
    [InlineData("ĐỒNG THÁP, KHÁNH HÒA, Quỳnh, Thừa Thiên Huế, ư ơ ă đ ạ ả ấ ầ ẩ ẫ ậ ệ ở ự ỹ.")]
    public void Clean_VietnameseAndEnglish_Untouched(string text)
    {
        Assert.False(AiForeignScriptFilter.HasForeignScript(text));
        Assert.Same(text, AiForeignScriptFilter.Clean(text));
    }

    [Fact]
    public void HasForeignScript_DetectsJapaneseThaiEmojiFullwidth()
    {
        foreach (var s in new[] { "カタカナ", "เกิดไฟไหม้", "🔥", "，", "Φωτιά", "حريق", "𠀀" })
            Assert.True(AiForeignScriptFilter.HasForeignScript(s), s);
    }

    private static AiClassificationService Local(string json)
    {
        var factory = new FakeHttpClientFactory().With(string.Empty, FakeHttpHandler.Json(json));
        var cfg = TestHelpers.Config(("AiService:UseLocalModel", "true"),
            ("AiService:LocalServiceUrl", "https://triage.test/api/analyze-incident"), ("OpenRouter:ApiKey", ""));
        return new AiClassificationService(factory, cfg, NullLogger<AiClassificationService>.Instance);
    }

    [Fact]
    public async Task Local_ChineseInDescriptionAndTags_IsRemoved()
    {
        var json = JsonSerializer.Serialize(new
        {
            incident_type = "fire", severity_level = 3, traffic_jam = false, tags = new[] { "building_fire", "火灾" },
            description = Real0086, description_vi = Real0086,
            description_en = "A large plume of black smoke rises from an industrial building 火灾正在吞噬多个楼层 in an urban area.",
            confidence = 0.9, confidence_source = "logprob"
        });

        var r = await Local(json).AnalyzeAsync(Img);

        Assert.Equal("Một đám khói đen lớn bốc lên từ một tòa nhà công nghiệp trong một khu vực đô thị, cho thấy một vụ hỏa hoạn.", r.SummaryVi);
        Assert.Equal("A large plume of black smoke rises from an industrial building in an urban area.", r.SummaryEn);
        Assert.Equal(new[] { "building_fire" }, r.HazardTags);
        Assert.False(AiForeignScriptFilter.HasForeignScript(r.GetSummary("vi")));
        Assert.False(AiForeignScriptFilter.HasForeignScript(r.GetSummary("en")));
    }

    [Fact]
    public async Task Local_DescriptionAllChinese_UsesBilingualFallback()
    {
        var json = JsonSerializer.Serialize(new
        {
            incident_type = "fire", severity_level = 2, traffic_jam = false, tags = new[] { "fire" },
            description = "火灾正在吞噬多个楼层，并对生命和财产构成重大威胁。", confidence = 0.8, confidence_source = "logprob"
        });

        var r = await Local(json).AnalyzeAsync(Img);

        Assert.StartsWith("Mô tả của AI không đúng ngôn ngữ", r.SummaryVi);
        Assert.StartsWith("The AI description was in the wrong language", r.SummaryEn);
        Assert.True(r.SummaryEnIsFallback);
        Assert.Equal(2, r.SeverityScore); // phân loại giữ nguyên, chỉ bỏ phần chữ
    }

    [Fact]
    public async Task OpenRouter_ChineseSummary_IsCleaned()
    {
        var content = "{\"incidentType\":\"fire\",\"isTrafficJam\":false,\"hazardTags\":[\"fire\"],\"severityScore\":3," +
                      "\"summary\":" + JsonSerializer.Serialize(Real0085) + ",\"summaryEn\":\"A high-rise is engulfed in flames.\",\"confidenceScore\":0.9}";
        var reply = JsonSerializer.Serialize(new { model = "qwen/qwen3-vl-32b-instruct", choices = new[] { new { message = new { content } } } });
        var factory = new FakeHttpClientFactory().With("OpenRouterClient", FakeHttpHandler.Json(reply));
        var cfg = TestHelpers.Config(("AiService:UseLocalModel", "false"), ("OpenRouter:ApiKey", "or-key"),
            ("OpenRouter:BaseUrl", "https://openrouter.test/api/v1"));

        var r = await new AiClassificationService(factory, cfg, NullLogger<AiClassificationService>.Instance).AnalyzeAsync(Img);

        Assert.True(r.IsSuccess);
        Assert.StartsWith("Công trình cao tầng", r.SummaryVi);
        Assert.Contains("vụ hỏa hoạn. Lửa đang lan rộng", r.SummaryVi);
        Assert.Equal("A high-rise is engulfed in flames.", r.SummaryEn);
    }

    [Fact]
    public void Restore_StoredResultWithChinese_IsCleanedOnRead()
    {
        // Bản ghi cũ (trước khi có bộ lọc): cột Summary và metadata đều còn tiếng Trung
        var raw = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["_localizedAiText"] = new { SummaryVi = Real0086, SummaryEn = "A fire 火灾 is engulfing a factory building.", SummaryEnIsFallback = false }
        });
        var dto = new AiClassificationResultDto { IncidentType = "fire", SeverityScore = 3, Summary = Real0086, RawResponse = raw };

        AiTextLocalization.Restore(dto);

        Assert.Equal("Một đám khói đen lớn bốc lên từ một tòa nhà công nghiệp trong một khu vực đô thị, cho thấy một vụ hỏa hoạn.", dto.GetSummary("vi"));
        Assert.Equal("A fire is engulfing a factory building.", dto.GetSummary("en"));
    }
}
