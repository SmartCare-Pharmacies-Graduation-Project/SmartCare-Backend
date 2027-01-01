using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Mining;
using SmartCare.InfraStructure.Services.Recommendations;
using Xunit;

namespace SmartCare.UnitTests.Features.Recommendations;

public class ModelProviderTests
{
    private static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Value = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Value;
    }

    private sealed class FakeSource : IPurchaseBasketSource
    {
        public int Calls;
        public bool Fail;
        public int PartnerOfOne = 2;                         // product bought with product 1
        public TaskCompletionSource? Gate;
        public DateTime? LastSince;

        public async Task<IReadOnlyList<IReadOnlyCollection<Guid>>> GetBasketsAsync(DateTime? since, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            LastSince = since;
            if (Gate is not null) await Gate.Task;
            if (Fail) throw new InvalidOperationException("db down");
            return Enumerable.Repeat((IReadOnlyCollection<Guid>)new[] { Id(1), Id(PartnerOfOne) }, 5).ToList();
        }
    }

    private static (CoPurchaseModelProvider Provider, FakeSource Source, Clock Clock) Create(Action<MiningOptions>? tune = null)
    {
        var source = new FakeSource();
        var services = new ServiceCollection().AddScoped<IPurchaseBasketSource>(_ => source).BuildServiceProvider();
        var options = new MiningOptions { MinSupportCount = 2, MinSupportRatio = 0, MinConfidence = 0, MinLift = 0, MinTransactions = 1,
            ModelTtlMinutes = 60, RetryAfterFailureMinutes = 5, LookbackDays = 30 };
        tune?.Invoke(options);
        var clock = new Clock();
        var provider = new CoPurchaseModelProvider(services.GetRequiredService<IServiceScopeFactory>(),
            new StaticMonitor(options), clock, NullLogger<CoPurchaseModelProvider>.Instance);
        return (provider, source, clock);
    }

    private sealed class StaticMonitor : IOptionsMonitor<MiningOptions>
    {
        public StaticMonitor(MiningOptions value) => CurrentValue = value;
        public MiningOptions CurrentValue { get; }
        public MiningOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<MiningOptions, string?> listener) => null;
    }

    [Fact]
    public async Task FirstRequestBuilds_LaterRequestsReuse()
    {
        var (provider, source, _) = Create();

        var first = await provider.GetAsync();
        var second = await provider.GetAsync();

        Assert.True(ReferenceEquals(first, second));
        Assert.Equal(1, source.Calls);
        Assert.Equal(Id(2), first.Recommend(new[] { Id(1) }, 1)[0].ProductId);
    }

    [Fact]
    public async Task ConcurrentFirstRequests_BuildOnlyOnce()
    {
        var (provider, source, _) = Create();
        source.Gate = new TaskCompletionSource();

        var calls = Enumerable.Range(0, 8).Select(_ => provider.GetAsync()).ToArray();
        await Task.Delay(100);
        source.Gate.SetResult();
        await Task.WhenAll(calls);

        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public async Task LookbackWindow_IsPassedToTheSource()
    {
        var (provider, source, clock) = Create();

        await provider.GetAsync();

        Assert.Equal(clock.Value.UtcDateTime.AddDays(-30), source.LastSince);
    }

    [Fact]
    public async Task StaleModel_IsServedImmediately_AndReplacedInTheBackground()
    {
        var (provider, source, clock) = Create();
        var old = await provider.GetAsync();
        clock.Value = clock.Value.AddMinutes(61);
        source.PartnerOfOne = 3;

        var served = await provider.GetAsync();                 // does not wait for the rebuild
        await provider.Background!;
        var fresh = await provider.GetAsync();

        Assert.True(ReferenceEquals(old, served));
        Assert.Equal(2, source.Calls);
        Assert.Equal(Id(3), fresh.Recommend(new[] { Id(1) }, 1)[0].ProductId);
    }

    [Fact]
    public async Task FailedRefresh_KeepsServingTheOldModel_AndRetriesLater()
    {
        var (provider, source, clock) = Create();
        var old = await provider.GetAsync();
        clock.Value = clock.Value.AddMinutes(61);
        source.Fail = true;

        await provider.GetAsync();
        await provider.Background!;
        var during = await provider.GetAsync();                 // inside the retry window: no new attempt
        var callsAfterFailure = source.Calls;
        clock.Value = clock.Value.AddMinutes(6);
        source.Fail = false;
        await provider.GetAsync();
        await provider.Background!;

        Assert.True(ReferenceEquals(old, during));
        Assert.Equal(2, callsAfterFailure);
        Assert.Equal(3, source.Calls);
    }

    [Fact]
    public async Task FailedFirstBuild_Throws_ThenReturnsEmptyUntilTheRetryWindowEnds()
    {
        var (provider, source, clock) = Create();
        source.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetAsync());
        var during = await provider.GetAsync();
        clock.Value = clock.Value.AddMinutes(6);
        source.Fail = false;
        var after = await provider.GetAsync();

        Assert.Equal(0, during.RuleCount);
        Assert.Equal(1 + 1, source.Calls);
        Assert.True(after.RuleCount > 0);
    }

    [Fact]
    public async Task Rebuild_ForcesANewModel()
    {
        var (provider, source, _) = Create();
        await provider.GetAsync();
        source.PartnerOfOne = 4;

        var rebuilt = await provider.RebuildAsync();

        Assert.Equal(Id(4), rebuilt.Recommend(new[] { Id(1) }, 1)[0].ProductId);
        Assert.Equal(2, source.Calls);
    }

    [Fact]
    public async Task FailedRebuild_PropagatesToTheCaller_ButKeepsTheModel()
    {
        var (provider, source, _) = Create();
        var current = await provider.GetAsync();
        source.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RebuildAsync());

        Assert.True(ReferenceEquals(current, await provider.GetAsync()));
    }
}
