using System.Diagnostics;
using SmartCare.Domain.Mining;
using Xunit;

namespace SmartCare.UnitTests.Features.Recommendations;

public class FpGrowthTests
{
    // Han & Kamber's textbook database, minimum support 2 (13 frequent itemsets).
    private static readonly Guid I1 = Id(1), I2 = Id(2), I3 = Id(3), I4 = Id(4), I5 = Id(5);

    private static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    private static string Label(Guid g) => BitConverter.ToInt32(g.ToByteArray(), 0).ToString();

    private static List<IReadOnlyCollection<Guid>> Textbook() => new()
    {
        new[] { I1, I2, I5 }, new[] { I2, I4 }, new[] { I2, I3 },
        new[] { I1, I2, I4 }, new[] { I1, I3 }, new[] { I2, I3 },
        new[] { I1, I3 }, new[] { I1, I2, I3, I5 }, new[] { I1, I2, I3 }
    };

    private static Dictionary<string, int> AsMap(IEnumerable<FrequentItemset> sets) =>
        sets.ToDictionary(s => string.Join(",", s.Items.Select(Label)), s => s.Support);

    /// <summary>Counts every subset of every basket. Slow but obviously correct.</summary>
    private static Dictionary<string, int> BruteForce(IEnumerable<IReadOnlyCollection<Guid>> baskets, int minSupport, int maxSize)
    {
        var counts = new Dictionary<string, int>();
        foreach (var basket in baskets)
        {
            var items = basket.Distinct().OrderBy(g => g).ToArray();
            for (var mask = 1; mask < (1 << items.Length); mask++)
            {
                var subset = new List<Guid>();
                for (var i = 0; i < items.Length; i++)
                    if (((mask >> i) & 1) == 1) subset.Add(items[i]);
                if (subset.Count > maxSize) continue;
                var key = string.Join(",", subset.Select(Label));
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }
        return counts.Where(kv => kv.Value >= minSupport).ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    [Fact]
    public void TextbookDatabase_GivesTheKnownThirteenItemsets()
    {
        var result = AsMap(FpGrowthMiner.Mine(Textbook(), 2));

        Assert.Equal(13, result.Count);
        Assert.Equal(6, result["1"]);
        Assert.Equal(7, result["2"]);
        Assert.Equal(4, result["1,2"]);
        Assert.Equal(2, result["1,2,3"]);
        Assert.Equal(2, result["1,2,5"]);
    }

    [Fact]
    public void AgreesWithBruteForce_OnManyRandomDatabases_IncludingHeavyTies()
    {
        for (var seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            var universe = random.Next(4, 10);               // small universe: many items tie in support
            var baskets = Enumerable.Range(0, random.Next(10, 70)).Select(_ =>
                (IReadOnlyCollection<Guid>)Enumerable.Range(1, universe)
                    .Where(__ => random.NextDouble() < 0.45).Select(Id).ToArray()).ToList();
            var minSupport = random.Next(1, 5);
            var maxSize = random.Next(1, 6);

            var fast = AsMap(FpGrowthMiner.Mine(baskets, minSupport, maxSize));
            var slow = BruteForce(baskets, minSupport, maxSize);

            Assert.True(fast.Count == slow.Count && fast.All(kv => slow.TryGetValue(kv.Key, out var s) && s == kv.Value),
                $"seed {seed}: fast={fast.Count} itemsets, brute force={slow.Count}");
        }
    }

    [Fact]
    public void ItemsWithEqualSupport_AreCountedOnce_NotSplitAcrossOrderings()
    {
        // A and B tie everywhere, but appear in a different order in each basket.
        var a = Id(1); var b = Id(2);
        var baskets = new List<IReadOnlyCollection<Guid>> { new[] { a, b }, new[] { b, a }, new[] { a, b }, new[] { b, a } };

        var result = AsMap(FpGrowthMiner.Mine(baskets, 2));

        Assert.Equal(4, result["1,2"]);
        Assert.Equal(3, result.Count);
    }

    [Fact]
    public void ADuplicateInsideABasket_CountsOnce()
    {
        var baskets = new List<IReadOnlyCollection<Guid>> { new[] { I1, I1, I2 }, new[] { I1, I2 } };

        var result = AsMap(FpGrowthMiner.Mine(baskets, 1));

        Assert.Equal(2, result["1"]);
        Assert.Equal(2, result["1,2"]);
    }

    [Fact]
    public void MaxItemsetSize_BoundsTheOutput()
    {
        var result = FpGrowthMiner.Mine(Textbook(), 2, maxItemsetSize: 2);

        Assert.True(result.All(s => s.Items.Length <= 2));
        Assert.Equal(11, result.Count);
    }

    [Fact]
    public void NothingFrequent_GivesNothing() =>
        Assert.Equal(0, FpGrowthMiner.Mine(Textbook(), 100).Count);

    [Fact]
    public void EmptyInput_GivesNothing() =>
        Assert.Equal(0, FpGrowthMiner.Mine(new List<IReadOnlyCollection<Guid>>(), 2).Count);

    [Fact]
    public void ZeroSupport_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FpGrowthMiner.Mine(Textbook(), 0));

    [Fact]
    public void CancelledMining_Stops()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => FpGrowthMiner.Mine(Textbook(), 2, ct: cts.Token));
    }

    [Fact]
    public void TwentyThousandBaskets_AreMinedQuickly()
    {
        var random = new Random(7);
        var baskets = Enumerable.Range(0, 20_000).Select(_ =>
        {
            var size = random.Next(1, 8);
            // skewed popularity: low ids are bought far more often
            return (IReadOnlyCollection<Guid>)Enumerable.Range(0, size)
                .Select(__ => Id(1 + (int)(Math.Pow(random.NextDouble(), 3) * 400))).Distinct().ToArray();
        }).ToList();

        var timer = Stopwatch.StartNew();
        var result = FpGrowthMiner.Mine(baskets, minSupportCount: 20, maxItemsetSize: 3);
        timer.Stop();

        Assert.True(result.Count > 100, $"only {result.Count} itemsets");
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), $"took {timer.Elapsed}");
    }
}

public class AssociationRuleTests
{
    private static readonly Guid I1 = new(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), I2 = new(2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        I3 = new(3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), I4 = new(4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), I5 = new(5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static IReadOnlyList<AssociationRule> TextbookRules(double minConfidence = 0, double minLift = 0)
    {
        var baskets = new List<IReadOnlyCollection<Guid>>
        {
            new[] { I1, I2, I5 }, new[] { I2, I4 }, new[] { I2, I3 }, new[] { I1, I2, I4 }, new[] { I1, I3 },
            new[] { I2, I3 }, new[] { I1, I3 }, new[] { I1, I2, I3, I5 }, new[] { I1, I2, I3 }
        };
        return AssociationRuleGenerator.Generate(FpGrowthMiner.Mine(baskets, 2), 9, minConfidence, minLift);
    }

    [Fact]
    public void MetricsUseTheRealBasketCount()
    {
        // I5 -> I1: both I5 baskets also contain I1. I1 is in 6 of 9 baskets.
        var rule = TextbookRules().Single(r => r.Antecedent.SequenceEqual(new[] { I5 }) && r.Consequent.SequenceEqual(new[] { I1 }));

        Assert.Equal(2, rule.Support);
        Assert.Equal(1.0, rule.Confidence);
        Assert.Equal(1.5, rule.Lift);                                // 1 / (6/9)
        Assert.Equal(2.0 / 9 - (2.0 / 9) * (6.0 / 9), rule.Leverage, 10);
    }

    [Fact]
    public void ThresholdsFilterRules()
    {
        var strict = TextbookRules(minConfidence: 0.99, minLift: 1.0);

        Assert.True(strict.Count > 0);
        Assert.True(strict.All(r => r.Confidence >= 0.99 && r.Lift >= 1.0));
    }

    [Fact]
    public void ARuleNeverRepeatsAProductOnBothSides() =>
        Assert.True(TextbookRules().All(r => !r.Antecedent.Intersect(r.Consequent).Any()));

    [Fact]
    public void ItemsetsOfOne_ProduceNoRules() =>
        Assert.Equal(0, AssociationRuleGenerator.Generate(
            new[] { new FrequentItemset(new[] { I1 }, 5) }, 10, 0, 0).Count);

    [Fact]
    public void ZeroTransactions_ProduceNoRules() =>
        Assert.Equal(0, AssociationRuleGenerator.Generate(
            new[] { new FrequentItemset(new[] { I1, I2 }, 5) }, 0, 0, 0).Count);
}

public class CoPurchaseModelTests
{
    private static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static MiningOptions Loose() => new()
    {
        MinSupportCount = 2, MinSupportRatio = 0, MinConfidence = 0, MinLift = 0, MinTransactions = 1,
        MaxItemsetSize = 3, TopPerProduct = 10
    };

    private static CoPurchaseModel Build(IEnumerable<int[]> baskets, MiningOptions? options = null) =>
        CoPurchaseModelBuilder.Build(baskets.Select(b => (IReadOnlyCollection<Guid>)b.Select(Id).ToArray()),
            options ?? Loose(), new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc));

    private static IEnumerable<int[]> Repeat(int times, params int[] basket) => Enumerable.Repeat(basket, times);

    [Fact]
    public void RecommendsTheStrongestPartnerFirst_AndNeverTheProductItself()
    {
        // Of 10 baskets with product 1: 8 also have 2, 3 also have 3.
        var baskets = Repeat(5, 1, 2).Concat(Repeat(3, 1, 2, 3)).Concat(Repeat(2, 1)).Concat(Repeat(10, 4));

        var result = Build(baskets).Recommend(new[] { Id(1) }, 5);

        Assert.Equal(new[] { Id(2), Id(3) }, result.Select(r => r.ProductId).ToArray());
        Assert.Equal(0.8, result[0].Confidence, 10);
        Assert.Equal(8, result[0].Support);
        Assert.DoesNotContain(result, r => r.ProductId == Id(1));
    }

    [Fact]
    public void RankingPrefersLiftOverRawPopularity()
    {
        // Product 9 is in almost every basket, so it is a weak signal. Product 2 is a true partner of 1.
        var baskets = Repeat(6, 1, 2, 9).Concat(Repeat(3, 1, 9)).Concat(Repeat(30, 9)).Concat(Repeat(20, 5, 9));

        var options = Loose();
        var result = Build(baskets, options).Recommend(new[] { Id(1) }, 5);

        Assert.Equal(Id(2), result[0].ProductId);
    }

    [Fact]
    public void MultiProductRules_ApplyOnlyWhenTheWholeAntecedentIsInTheBasket()
    {
        var baskets = Repeat(6, 1, 2, 3).Concat(Repeat(4, 1, 2));
        var model = Build(baskets);

        var onlyOne = model.Recommend(new[] { Id(1) }, 10).Select(r => r.ProductId).ToList();
        var both = model.Recommend(new[] { Id(1), Id(2) }, 10).Select(r => r.ProductId).ToList();

        Assert.Equal(new[] { Id(2), Id(3) }, onlyOne.OrderBy(g => g).ToArray());
        Assert.Equal(new[] { Id(3) }, both.ToArray());     // 1 and 2 are already in the basket
    }

    [Fact]
    public void TopNAndUnknownProductsAndEmptyBaskets()
    {
        var model = Build(Repeat(5, 1, 2, 3, 4));

        Assert.Equal(2, model.Recommend(new[] { Id(1) }, 2).Count);
        Assert.Equal(0, model.Recommend(new[] { Id(99) }, 5).Count);
        Assert.Equal(0, model.Recommend(Array.Empty<Guid>(), 5).Count);
        Assert.Equal(0, model.Recommend(new[] { Id(1) }, 0).Count);
    }

    [Fact]
    public void TooFewBaskets_GiveAnEmptyModel()
    {
        var options = Loose();
        options.MinTransactions = 50;

        var model = Build(Repeat(10, 1, 2), options);

        Assert.Equal(0, model.RuleCount);
        Assert.Equal(10, model.TransactionCount);
        Assert.Equal(0, model.Recommend(new[] { Id(1) }, 5).Count);
    }

    [Fact]
    public void OversizedBaskets_AreIgnored_AndDoNotCount()
    {
        var options = Loose();
        options.MaxBasketSize = 3;
        var huge = new[] { Enumerable.Range(1, 10).ToArray() };

        var model = Build(Repeat(4, 1, 2).Concat(huge).Concat(huge), options);

        Assert.Equal(4, model.TransactionCount);
        Assert.Equal(0, model.Recommend(new[] { Id(1) }, 5).Count(r => r.ProductId == Id(7)));
    }

    [Fact]
    public void TheRatioFloor_RaisesTheSupportBar()
    {
        var options = Loose();
        options.MinSupportCount = 2;
        options.MinSupportRatio = 0.25;                      // 25% of 40 baskets = 10

        var model = Build(Repeat(9, 1, 2).Concat(Repeat(31, 3)), options);

        Assert.Equal(10, model.MinSupportCountUsed);
        Assert.Equal(0, model.Recommend(new[] { Id(1) }, 5).Count);
    }

    [Fact]
    public void TopPerProduct_KeepsOnlyTheStrongestRules()
    {
        var options = Loose();
        options.TopPerProduct = 1;
        var baskets = Repeat(6, 1, 2).Concat(Repeat(4, 1, 3));

        var result = Build(baskets, options).Recommend(new[] { Id(1) }, 5);

        Assert.Equal(1, result.Count);
        Assert.Equal(Id(2), result[0].ProductId);
    }
}
