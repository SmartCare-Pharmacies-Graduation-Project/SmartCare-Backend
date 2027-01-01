using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartCare.Application.IServices;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Mining;

namespace SmartCare.InfraStructure.Services.Recommendations
{
    /// <summary>
    /// Keeps one model per process. Requests never mine: they read the current model, and an old one is
    /// replaced in the background (stale-while-revalidate). Only the very first request waits for a build.
    /// </summary>
    public sealed class CoPurchaseModelProvider : IRecommendationModelProvider
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IOptionsMonitor<MiningOptions> _options;
        private readonly TimeProvider _clock;
        private readonly ILogger<CoPurchaseModelProvider> _logger;

        private readonly SemaphoreSlim _build = new(1, 1);   // one build at a time
        private readonly object _backgroundLock = new();
        private volatile CoPurchaseModel? _model;
        private long _staleAtTicks;                          // after this the model is refreshed
        private long _retryAtTicks;                          // before this a failed build is not retried

        internal Task? Background { get; private set; }

        public CoPurchaseModelProvider(IServiceScopeFactory scopes, IOptionsMonitor<MiningOptions> options,
            TimeProvider clock, ILogger<CoPurchaseModelProvider> logger)
        {
            _scopes = scopes;
            _options = options;
            _clock = clock;
            _logger = logger;
        }

        private DateTime Now => _clock.GetUtcNow().UtcDateTime;

        public async Task<CoPurchaseModel> GetAsync(CancellationToken ct = default)
        {
            var model = _model;
            if (model is not null)
            {
                if (Now.Ticks >= Interlocked.Read(ref _staleAtTicks)) StartBackgroundRefresh();
                return model;
            }

            // A recent first-build failure must not make every request hit the database again.
            if (Now.Ticks < Interlocked.Read(ref _retryAtTicks)) return CoPurchaseModel.Empty;

            await _build.WaitAsync(ct);
            try
            {
                return _model ?? await BuildAsync(ct);
            }
            finally
            {
                _build.Release();
            }
        }

        public async Task<CoPurchaseModel> RebuildAsync(CancellationToken ct = default)
        {
            await _build.WaitAsync(ct);
            try
            {
                return await BuildAsync(ct);
            }
            finally
            {
                _build.Release();
            }
        }

        private void StartBackgroundRefresh()
        {
            lock (_backgroundLock)
            {
                if (Background is { IsCompleted: false }) return;
                Background = Task.Run(RefreshInBackgroundAsync);
            }
        }

        private async Task RefreshInBackgroundAsync()
        {
            if (!await _build.WaitAsync(0)) return;          // someone is already building
            try
            {
                await BuildAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Recommendation model refresh failed; the previous model stays in use");
            }
            finally
            {
                _build.Release();
            }
        }

        // Caller holds _build.
        private async Task<CoPurchaseModel> BuildAsync(CancellationToken ct)
        {
            var options = _options.CurrentValue;
            var now = Now;
            try
            {
                var since = options.LookbackDays > 0 ? now.AddDays(-options.LookbackDays) : (DateTime?)null;

                IReadOnlyList<IReadOnlyCollection<Guid>> baskets;
                using (var scope = _scopes.CreateScope())
                    baskets = await scope.ServiceProvider.GetRequiredService<IPurchaseBasketSource>().GetBasketsAsync(since, ct);

                var model = await Task.Run(() => CoPurchaseModelBuilder.Build(baskets, options, now, ct), ct);

                _model = model;
                Interlocked.Exchange(ref _staleAtTicks, now.AddMinutes(options.ModelTtlMinutes).Ticks);
                _logger.LogInformation("Recommendation model built: {Baskets} baskets, {Itemsets} itemsets, {Rules} rules",
                    model.TransactionCount, model.ItemsetCount, model.RuleCount);
                return model;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var retryAt = now.AddMinutes(options.RetryAfterFailureMinutes).Ticks;
                Interlocked.Exchange(ref _retryAtTicks, retryAt);
                if (_model is not null) Interlocked.Exchange(ref _staleAtTicks, retryAt); // keep serving the old one
                throw;
            }
        }
    }
}
