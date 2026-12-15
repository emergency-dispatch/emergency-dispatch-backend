using System.Net;
using System.Text;
using System.Text.Json;
using EmergencyDispatch.Application.DTOs.Ai;
using EmergencyDispatch.Application.Localization;
using EmergencyDispatch.Application.Services;
using EmergencyDispatch.Domain.Entities;
using EmergencyDispatch.Domain.Enums;
using EmergencyDispatch.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace EmergencyDispatch.Tests.Infrastructure;

public class AiProbabilityDistributionTests
{
    private const string Classes = """
        {"fire_L1":0.40,"fire_L2":0.20,"fire_L3":0.12,
         "accident_L1":0.10,"accident_L2":0.10,"accident_L3":0.05,"none":0.03}
        """;

    [Fact]
    public void HttpVotes_PreserveSevenClasses_AndSumTypesWithoutChangingTopOne()
    {
        var body = """
            {"models":[{"model_name":"YOLO11n-cls (7 levels)","predicted_class":"fire_L1",
             "confidence":0.4,"is_available":true,"all_probabilities":
            """ + Classes + "}]}";
        var vote = Assert.Single(CnnTriageService.Parse(body));
        Assert.True(vote.IsAvailable);
        Assert.Equal(0.4, vote.Confidence);
        Assert.Equal(7, vote.AllProbabilities!.Count);
        Assert.Equal(0.72, vote.IncidentTypeProbabilities!["fire"], 6);
        Assert.Equal(0.25, vote.IncidentTypeProbabilities["accident"], 6);
        Assert.Equal(0.03, vote.IncidentTypeProbabilities["none"], 6);

        var saved = JsonSerializer.Serialize(new[] { vote });
        var restored = Assert.Single(AutoDispatchService.ParseVotes(saved)!);
        var distribution = Assert.Single(AiProbabilityDistribution.Collect(null, new[] { restored }));
        Assert.Equal(0.72, distribution.IncidentTypeProbabilities!["fire"], 6);
        Assert.Equal(0.4, restored.Confidence);
    }

    [Theory]
    [InlineData("{\"fire\":0.72,\"accident\":0.25,\"reject\":0.03}", true)]
    [InlineData("{\"fire\":72,\"accident\":25,\"reject\":3}", false)]
    [InlineData("{\"fire\":0.72,\"accident\":0.25}", false)]
    [InlineData("{\"fire\":-0.1,\"accident\":0.8,\"reject\":0.3}", false)]
    [InlineData("{\"fire\":0.1,\"accident\":0.1,\"reject\":0.1}", false)]
    [InlineData("{\"vehicle_count\":15}", false)]
    [InlineData("{\"fire\":0.7,\"fire\":0.1,\"accident\":0.2,\"none\":0.1}", false)]
    public void YoloScores_OnlyExposeCompleteValidClassifierDistributions(string scores, bool valid)
    {
        var raw = "{\"models\":[{\"model_name\":\"yolo3\",\"model_task\":\"classify\",\"is_available\":true,\"all_probabilities\":" + scores + "}]}";
        var result = AiProbabilityDistribution.ReadYoloModels(raw);
        Assert.Equal(valid ? 1 : 0, result.Count);
        if (valid)
        {
            Assert.Equal(0.03, result[0].IncidentTypeProbabilities!["none"], 6);
            Assert.Equal(0.72, result[0].IncidentTypeProbabilities!["fire"], 6);
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void LegacyReports_NoDistributionIsInvented(string raw)
        => Assert.Empty(AiProbabilityDistribution.ReadYoloModels(raw));

    [Fact]
    public void LegacyEnsembleVote_WithoutScoresRemainsUsableAndHasNoDistribution()
    {
        var vote = Assert.Single(AutoDispatchService.ParseVotes("""
            [{"Model":"YOLO11n-cls (7 levels)","IsAvailable":true,"IncidentType":"fire","Severity":3,"Confidence":0.97}]
            """)!);
        Assert.True(vote.IsAvailable);
        Assert.Null(vote.AllProbabilities);
        Assert.Null(vote.IncidentTypeProbabilities);
        Assert.Empty(AiProbabilityDistribution.Collect(null, new[] { vote }));
    }

    [Fact]
    public async Task YoloClient_ReturnsScores_AndStoredDualEnvelopePreservesThem()
    {
        const string raw = """
            {"is_error":false,"is_accident_fire_evaluated":true,"incident_type":"fire","incident_confidence":0.72,
             "models":[
              {"model_name":"yolo3","model_task":"classify","is_available":true,"all_probabilities":{"fire":0.72,"accident":0.25,"reject":0.03}},
              {"model_name":"jam","model_task":"detect","is_available":true,"all_probabilities":{"vehicle_count":15}},
              {"model_name":"broken","model_task":"classify","is_available":true,"error":"cannot read image","all_probabilities":{"fire":0.72,"accident":0.25,"reject":0.03}}
             ]}
            """;
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(raw, Encoding.UTF8, "application/json") });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["YoloService:Enabled"] = "true" }).Build();
        var client = new YoloClassificationService(new FakeHttpClientFactory(handler), config, NullLogger<YoloClassificationService>.Instance);
        var result = await client.ClassifyAsync("https://example.com/photo.jpg");
        Assert.NotNull(result);
        Assert.Equal(0.72, Assert.Single(result.ModelProbabilities).IncidentTypeProbabilities!["fire"], 6);
        var dual = new AiClassificationResultDto
        {
            IncidentType = "fire", SeverityScore = 2,
            RawResponse = JsonSerializer.Serialize(new { yolo = new { rawResponse = result.RawResponse } })
        };
        var stored = AiTextLocalization.Capture(dual);
        var restored = Assert.Single(AiProbabilityDistribution.ReadYoloModels(stored));
        Assert.Equal("yolo3", restored.Model);
        Assert.Equal(0.03, restored.IncidentTypeProbabilities!["none"], 6);
    }

    [Fact]
    public void NonFiniteScoresAreRejected()
        => Assert.Null(AiProbabilityDistribution.Validate(new Dictionary<string, double>
            { ["fire"] = double.NaN, ["accident"] = 0.25, ["none"] = 0.03 }));
}
