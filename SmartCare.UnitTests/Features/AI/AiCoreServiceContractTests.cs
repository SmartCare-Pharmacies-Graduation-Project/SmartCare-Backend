using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SmartCare.Domain.Exceptions;
using SmartCare.InfraStructure.ExternalServices;
using Xunit;

namespace SmartCare.UnitTests.Features.AI;

/// <summary>Pins the wire format the Python service expects.</summary>
public class AiCoreServiceContractTests
{
    private sealed class Stub : HttpMessageHandler
    {
        public string Body = "";
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Reply = "{}";
        public bool Fail;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Fail) throw new HttpRequestException("down");
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(Status) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
        }
    }

    private static AiCoreService Sut(Stub stub) =>
        new(new HttpClient(stub) { BaseAddress = new Uri("http://ai/") }, NullLogger<AiCoreService>.Instance);

    private static IFormFile Audio() => new FormFile(new MemoryStream(new byte[] { 1 }), 0, 1, "audio", "q.wav")
    {
        Headers = new HeaderDictionary(), ContentType = "audio/wav"
    };

    [Fact]
    public async Task VoiceSearch_SendsSnakeCaseTopK()
    {
        var stub = new Stub();
        await Sut(stub).VoiceSearchAsync(Audio(), 7);

        Assert.Contains("name=top_k", stub.Body);
        Assert.DoesNotContain("name=topK", stub.Body);
    }

    [Fact]
    public async Task ChatWithAudio_SendsOneFieldPerIngredient()
    {
        var stub = new Stub();
        await Sut(stub).AskAIAsync("q", new List<string> { "a", "b" }, Audio());

        Assert.Equal(3, stub.Body.Split("name=ingredients").Length);
        Assert.DoesNotContain("[", stub.Body);
    }

    [Fact]
    public async Task Contradictions_UsesTheServiceFieldNames()
    {
        var stub = new Stub
        {
            Reply = """{"product_id":"p","candidates_checked":1,"similarity_threshold":0.65,"contradictions":[],"total":0,"unverified":["x"]}"""
        };

        var result = await Sut(stub).CheckContradictionsAsync(Guid.NewGuid(), new List<Guid> { Guid.NewGuid() });

        Assert.Contains("\"similarity_threshold\":0.65", stub.Body);
        Assert.Contains("\"candidate_ids\"", stub.Body);
        Assert.Equal(0.65, result.SimilarityThreshold);
        Assert.Single(result.Unverified!);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(AiCoreFeatureDisabledException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(AiCoreValidationException))]
    [InlineData(HttpStatusCode.InternalServerError, typeof(AiCoreException))]
    public async Task ErrorStatuses_MapToTypedExceptions_ForUploadsToo(HttpStatusCode status, Type expected)
    {
        var stub = new Stub { Status = status };

        await Assert.ThrowsAsync(expected, () => Sut(stub).VoiceSearchAsync(Audio()));
    }

    [Fact]
    public async Task NetworkFailure_BecomesAiCoreException() =>
        await Assert.ThrowsAsync<AiCoreException>(() => Sut(new Stub { Fail = true }).SemanticSearchAsync("x"));
}
