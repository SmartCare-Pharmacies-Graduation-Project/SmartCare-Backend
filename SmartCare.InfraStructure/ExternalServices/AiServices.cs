using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SmartCare.Application.ExternalServiceInterfaces.AI;
using SmartCare.Application.ExternalServiceInterfaces.AI.Request;
using SmartCare.Application.ExternalServiceInterfaces.AI.Response;
using SmartCare.Domain.Exceptions;

namespace SmartCare.InfraStructure.ExternalServices;

public class AiCoreService : IAiServices
{
    private const int MaxTopK = 100;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly ILogger<AiCoreService> _logger;

    public AiCoreService(HttpClient httpClient, ILogger<AiCoreService> logger)
    {
        _http = httpClient;
        _logger = logger;
    }

    // Never log queries, questions or ingredients: they are health data.

    public Task<SemanticSearchResult> SemanticSearchAsync(string query, int topK = 25, bool withVectors = false, CancellationToken ct = default) =>
        PostJsonAsync<SemanticSearchResult>("api/v1/semantic-search",
            new SemanticSearchRequest(query, Math.Clamp(topK, 1, MaxTopK), withVectors), ct);

    public Task<VoiceSearchResponse> VoiceSearchAsync(IFormFile audioFile, int topK = 25, CancellationToken ct = default)
    {
        var content = new MultipartFormDataContent
        {
            { new StringContent(Math.Clamp(topK, 1, MaxTopK).ToString()), "top_k" }
        };
        AddFile(content, "file", audioFile);
        return SendAsync<VoiceSearchResponse>("api/v1/voice-search", content, ct);
    }

    public Task<SimilarProductsResult> GetSimilarProductsAsync(Guid productId, int topK = 25, double? scoreThreshold = null, bool excludeSelf = true, CancellationToken ct = default) =>
        PostJsonAsync<SimilarProductsResult>("api/v1/similarity/find",
            new SimilarityRequest(productId.ToString(), Math.Clamp(topK, 1, MaxTopK), scoreThreshold, excludeSelf), ct);

    public Task<ContradictionResult> CheckContradictionsAsync(Guid productId, List<Guid> candidateIds, double probabilityThreshold = 0.5, bool excludeSelf = true, CancellationToken ct = default) =>
        PostJsonAsync<ContradictionResult>("api/v1/contradictions/check",
            new ContradictionRequest(productId, candidateIds, Math.Clamp(probabilityThreshold, 0, 1), excludeSelf), ct);

    public Task<AiAnswerResult> AskAIAsync(string? question, List<string>? ingredients = null, IFormFile? audio = null, CancellationToken ct = default)
    {
        if (audio is null)
            return PostJsonAsync<AiAnswerResult>("api/v1/chat", new { question, ingredients }, ct);

        var content = new MultipartFormDataContent();
        if (!string.IsNullOrWhiteSpace(question))
            content.Add(new StringContent(question), "question");
        // one form field per ingredient, which is what Flask's getlist() reads
        foreach (var ingredient in ingredients ?? [])
            content.Add(new StringContent(ingredient), "ingredients");
        AddFile(content, "audio", audio);
        return SendAsync<AiAnswerResult>("api/v1/chat", content, ct);
    }

    public Task<DrugExtractionResponse> DrugInformationExtractorAsync(IFormFile image, CancellationToken ct = default)
    {
        var content = new MultipartFormDataContent();
        AddFile(content, "file", image);
        return SendAsync<DrugExtractionResponse>("api/v1/extract-drug", content, ct);
    }

    /// <summary>409 (a sync is already running) counts as success: the catalogue is being refreshed either way.</summary>
    public async Task SyncCatalogAsync(bool full = false, CancellationToken ct = default)
    {
        try
        {
            await PostJsonAsync<JsonElement>("api/v1/sync", new { full }, ct);
        }
        catch (AiCoreConflictException)
        {
            _logger.LogInformation("AI catalogue sync already running");
        }
    }

    public async Task<bool> IsReadyAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync("api/v1/health/ready", ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "AI Core readiness check failed");
            return false;
        }
    }

    private Task<T> PostJsonAsync<T>(string endpoint, object payload, CancellationToken ct) =>
        SendAsync<T>(endpoint, JsonContent.Create(payload, payload.GetType(), options: JsonOptions), ct);

    private static void AddFile(MultipartFormDataContent content, string field, IFormFile file)
    {
        var part = new StreamContent(file.OpenReadStream());
        part.Headers.ContentType = MediaTypeHeaderValue.TryParse(file.ContentType, out var type)
            ? type
            : new MediaTypeHeaderValue("application/octet-stream");
        content.Add(part, field, file.FileName);
    }

    private async Task<T> SendAsync<T>(string endpoint, HttpContent content, CancellationToken ct)
    {
        using (content)
        {
            try
            {
                using var response = await _http.PostAsync(endpoint, content, ct);

                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(ct);
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                        _logger.LogCritical("AI Core rejected the configured API key ({Endpoint}). Check AiCore:ApiKey.", endpoint);
                    else
                        _logger.LogWarning("AI Core returned {Status} for {Endpoint}", (int)response.StatusCode, endpoint);
                    throw response.StatusCode switch
                    {
                        // Also used when a model is not loaded, e.g. interaction checking without a checkpoint.
                        HttpStatusCode.ServiceUnavailable => new AiCoreFeatureDisabledException(endpoint, body),
                        HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge
                            => new AiCoreValidationException(endpoint, body),
                        HttpStatusCode.TooManyRequests
                            => new AiCoreRateLimitedException(endpoint, response.Headers.RetryAfter?.Delta),
                        HttpStatusCode.Conflict => new AiCoreConflictException(endpoint),
                        // Our key is wrong or missing. A configuration problem, not the caller's fault.
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                            => new AiCoreException($"AI Core rejected our API key ({endpoint})"),
                        _ => new AiCoreException($"AI Core error {(int)response.StatusCode} at {endpoint}")
                    };
                }

                return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct)
                       ?? throw new AiCoreException($"Empty response body from {endpoint}");
            }
            catch (Exception ex) when (ex is not AiCoreException && !ct.IsCancellationRequested)
            {
                // network failure, timeout, open circuit or an unreadable body
                _logger.LogError(ex, "AI Core call failed for {Endpoint}", endpoint);
                throw new AiCoreException($"AI Core is unavailable ({endpoint})", ex);
            }
        }
    }
}
