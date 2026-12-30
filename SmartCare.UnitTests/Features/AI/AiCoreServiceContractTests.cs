using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SmartCare.Domain.Exceptions;
using SmartCare.InfraStructure.ExternalServices;
using Xunit;

namespace SmartCare.UnitTests.Features.AI;

/// <summary>Pins the wire format and error behaviour of the AI-MicroService REST API (v1.1).</summary>
public class AiCoreServiceContractTests
{
    private sealed class Stub : HttpMessageHandler
    {
        public string Body = "";
        public string Path = "";
        public HttpMethod? Method;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Reply = "{}";
        public TimeSpan? RetryAfter;
        public bool Fail;
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Fail) throw new HttpRequestException("down");
            Method = request.Method;
            Path = request.RequestUri!.AbsolutePath;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var response = new HttpResponseMessage(Status) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
            if (RetryAfter is not null) response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(RetryAfter.Value);
            return response;
        }
    }

    private static AiCoreService Sut(Stub stub) =>
        new(new HttpClient(stub) { BaseAddress = new Uri("http://ai/") }, NullLogger<AiCoreService>.Instance);

    private static IFormFile Audio() => new FormFile(new MemoryStream(new byte[] { 1 }), 0, 1, "audio", "q.wav")
    {
        Headers = new HeaderDictionary(), ContentType = "audio/wav"
    };

    // ── requests ─────────────────────────────────────────────

    [Fact]
    public async Task SemanticSearch_SendsSnakeCaseBody_AndClampsTopK()
    {
        var stub = new Stub { Reply = """{"query":"q","top_k":100,"results":[{"id":"a","score":0.9,"metadata":{"price":3}}],"total":1}""" };

        var result = await Sut(stub).SemanticSearchAsync("headache", topK: 5000, withVectors: true);

        Assert.Equal("/api/v1/semantic-search", stub.Path);
        var body = JsonDocument.Parse(stub.Body).RootElement;
        Assert.Equal("headache", body.GetProperty("query").GetString());
        Assert.Equal(100, body.GetProperty("top_k").GetInt32());
        Assert.True(body.GetProperty("with_vectors").GetBoolean());
        Assert.Equal("a", Assert.Single(result.Results).Id);
    }

    [Fact]
    public async Task Similarity_SendsProductIdAsString_AndOmitsNullThreshold()
    {
        var id = Guid.NewGuid();
        var stub = new Stub { Reply = """{"product_id":"x","top_k":25,"score_threshold":null,"results":[],"total":0}""" };

        await Sut(stub).GetSimilarProductsAsync(id);

        var body = JsonDocument.Parse(stub.Body).RootElement;
        Assert.Equal(id.ToString(), body.GetProperty("product_id").GetString());
        Assert.False(body.TryGetProperty("score_threshold", out _));
        Assert.True(body.GetProperty("exclude_self").GetBoolean());
    }

    [Fact]
    public async Task Contradictions_UsesProbabilityThreshold_AndReadsModelFields()
    {
        var stub = new Stub
        {
            Reply = """{"product_id":"p","candidates_checked":2,"probability_threshold":0.5,"total":1,"contradictions":[{"id":"c","score":-0.91,"probability":0.91,"confidence":"high"}]}"""
        };

        var result = await Sut(stub).CheckContradictionsAsync(Guid.NewGuid(), new List<Guid> { Guid.NewGuid(), Guid.NewGuid() });

        var body = JsonDocument.Parse(stub.Body).RootElement;
        Assert.Equal(0.5, body.GetProperty("probability_threshold").GetDouble());
        Assert.False(body.TryGetProperty("similarity_threshold", out _));
        Assert.Equal(2, body.GetProperty("candidate_ids").GetArrayLength());
        var item = Assert.Single(result.Contradictions);
        Assert.Equal(0.91, item.Probability);
        Assert.Equal("high", item.Confidence);
        Assert.Equal(0.5, result.ProbabilityThreshold);
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(7, 1)]
    public async Task Contradictions_ClampsThresholdToTheAllowedRange(double given, double sent)
    {
        var stub = new Stub { Reply = """{"product_id":"p","candidates_checked":0,"probability_threshold":0,"contradictions":[],"total":0}""" };

        await Sut(stub).CheckContradictionsAsync(Guid.NewGuid(), new List<Guid> { Guid.NewGuid() }, given);

        Assert.Equal(sent, JsonDocument.Parse(stub.Body).RootElement.GetProperty("probability_threshold").GetDouble());
    }

    [Fact]
    public async Task VoiceSearch_SendsFileAndSnakeCaseTopK()
    {
        var stub = new Stub { Reply = """{"top_k":7,"results":[],"total":0}""" };

        await Sut(stub).VoiceSearchAsync(Audio(), 7);

        Assert.Equal("/api/v1/voice-search", stub.Path);
        Assert.Contains("name=top_k", stub.Body);
        Assert.Contains("name=file", stub.Body);
        Assert.DoesNotContain("name=topK", stub.Body);
    }

    [Fact]
    public async Task ChatWithoutAudio_SendsJson()
    {
        var stub = new Stub { Reply = """{"question":"q","ingredients":["a"],"answer":"ok"}""" };

        var result = await Sut(stub).AskAIAsync("q", new List<string> { "a" });

        var body = JsonDocument.Parse(stub.Body).RootElement;
        Assert.Equal("q", body.GetProperty("question").GetString());
        Assert.Equal("a", body.GetProperty("ingredients")[0].GetString());
        Assert.Equal("ok", result.Answer);
    }

    [Fact]
    public async Task ChatWithAudio_SendsOneFieldPerIngredient()
    {
        var stub = new Stub { Reply = """{"answer":"ok"}""" };

        await Sut(stub).AskAIAsync("q", new List<string> { "a", "b" }, Audio());

        Assert.Equal(3, stub.Body.Split("name=ingredients").Length);
        Assert.Contains("name=audio", stub.Body);
        Assert.DoesNotContain("[", stub.Body);
    }

    [Fact]
    public async Task DrugExtraction_ReadsDetectionsAndIngredients()
    {
        var stub = new Stub { Reply = """{"detections":[{"bbox":[1,2,3,4],"confidence":0.9}],"active_ingredients":["Paracetamol"]}""" };

        var result = await Sut(stub).DrugInformationExtractorAsync(Audio());

        Assert.Equal("/api/v1/extract-drug", stub.Path);
        Assert.Equal("Paracetamol", Assert.Single(result.ActiveIngredients));
        Assert.Equal(4, Assert.Single(result.Detections).BBox[3]);
    }

    // ── sync and readiness ───────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task Sync_TreatsStartedAndAlreadyRunningAsSuccess(HttpStatusCode status)
    {
        var stub = new Stub { Status = status, Reply = """{"status":"x"}""" };

        await Sut(stub).SyncCatalogAsync(full: true);

        Assert.Contains("\"full\":true", stub.Body);
    }

    [Fact]
    public async Task Sync_WhenManualSyncIsOff_Throws() =>
        await Assert.ThrowsAsync<AiCoreFeatureDisabledException>(() =>
            Sut(new Stub { Status = HttpStatusCode.ServiceUnavailable }).SyncCatalogAsync());

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task Ready_FollowsTheHealthEndpoint(HttpStatusCode status, bool expected)
    {
        var stub = new Stub { Status = status };

        Assert.Equal(expected, await Sut(stub).IsReadyAsync());
        Assert.Equal("/api/v1/health/ready", stub.Path);
        Assert.Equal(HttpMethod.Get, stub.Method);
    }

    [Fact]
    public async Task Ready_IsFalseWhenTheServiceIsUnreachable() =>
        Assert.False(await Sut(new Stub { Fail = true }).IsReadyAsync());

    // ── errors ───────────────────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(AiCoreFeatureDisabledException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(AiCoreValidationException))]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, typeof(AiCoreValidationException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(AiCoreRateLimitedException))]
    [InlineData(HttpStatusCode.Conflict, typeof(AiCoreConflictException))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(AiCoreException))]
    [InlineData(HttpStatusCode.Forbidden, typeof(AiCoreException))]
    [InlineData(HttpStatusCode.InternalServerError, typeof(AiCoreException))]
    public async Task ErrorStatuses_MapToTypedExceptions_ForJsonAndUploads(HttpStatusCode status, Type expected)
    {
        await Assert.ThrowsAsync(expected, () => Sut(new Stub { Status = status }).SemanticSearchAsync("x"));
        await Assert.ThrowsAsync(expected, () => Sut(new Stub { Status = status }).VoiceSearchAsync(Audio()));
    }

    [Fact]
    public async Task RateLimit_ExposesRetryAfter()
    {
        var stub = new Stub { Status = HttpStatusCode.TooManyRequests, RetryAfter = TimeSpan.FromSeconds(12) };

        var error = await Assert.ThrowsAsync<AiCoreRateLimitedException>(() => Sut(stub).SemanticSearchAsync("x"));

        Assert.Equal(TimeSpan.FromSeconds(12), error.RetryAfter);
    }

    [Fact]
    public async Task AuthFailure_DoesNotLeakTheResponseBody()
    {
        var stub = new Stub { Status = HttpStatusCode.Unauthorized, Reply = "secret-detail" };

        var error = await Assert.ThrowsAsync<AiCoreException>(() => Sut(stub).SemanticSearchAsync("x"));

        Assert.DoesNotContain("secret-detail", error.Message);
    }

    [Fact]
    public async Task NetworkFailure_BecomesAiCoreException() =>
        await Assert.ThrowsAsync<AiCoreException>(() => Sut(new Stub { Fail = true }).SemanticSearchAsync("x"));

    [Fact]
    public async Task MalformedBody_BecomesAiCoreException() =>
        await Assert.ThrowsAsync<AiCoreException>(() => Sut(new Stub { Reply = "not json" }).SemanticSearchAsync("x"));

    [Fact]
    public async Task CancelledCall_IsNotWrapped()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sut(new Stub()).SemanticSearchAsync("x", ct: cts.Token));
    }
}
