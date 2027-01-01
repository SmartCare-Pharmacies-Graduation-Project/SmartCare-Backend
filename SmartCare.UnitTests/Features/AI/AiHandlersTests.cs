using System.Linq.Expressions;
using SmartCare.Application.DTOs.Contradictions.Response;
using SmartCare.Application.DTOs.Product.Responses;
using SmartCare.Application.ExternalServiceInterfaces.AI;
using SmartCare.Application.ExternalServiceInterfaces.AI.Response;
using SmartCare.Application.Features.Product.Queries.GetContradictionsFromUserHistory;
using SmartCare.Application.Features.Product.Queries.RecommendSimilarProducts;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.Projection_Models;
using MediatR;
using E = SmartCare.Domain.Entities;

namespace SmartCare.UnitTests.Features.AI;

public class ContradictionHandlerTests : TestBase
{
    private static readonly Guid Requested = Guid.NewGuid();
    private readonly Mock<IAiServices> _ai = new();
    private readonly Mock<IClientRepository> _clients = new();
    private readonly Mock<IProductRepository> _products = new();
    private readonly Mock<IContradictionRepository> _rules = new();
    private readonly Mock<IMapper> _mapper = new();
    private readonly Dictionary<Guid, E.Product> _catalogue = new();

    public ContradictionHandlerTests()
    {
        Add(Requested, "warfarin");
        _products.Setup(p => p.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<bool>()))
            .ReturnsAsync((Guid id, bool _) => _catalogue.GetValueOrDefault(id));
        _mapper.Setup(m => m.Map<ContradictionDetail>(It.IsAny<object>()))
            .Returns((object o) => new ContradictionDetail { ProductId = ((E.Product)o).ProductId });
        _rules.Setup(r => r.ContradictionExistsAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((E.Contradiction?)null);
        _ai.Setup(a => a.CheckContradictionsAsync(It.IsAny<Guid>(), It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result());
    }

    private Guid Add(string ingredients = "x") => Add(Guid.NewGuid(), ingredients);

    private Guid Add(Guid id, string ingredients)
    {
        _catalogue[id] = new E.Product { ProductId = id, ActiveIngredients = ingredients };
        return id;
    }

    private static ContradictionResult Result(params ContradictionResultItem[] items) =>
        new(Requested.ToString(), items.Length, 0.5, items.ToList(), items.Length);

    private void History(params Guid[] ids) =>
        _clients.Setup(c => c.GetClientPurchasesHistoryWithDatesAsync("u1"))
            .ReturnsAsync(ids.Select(i => new ClientPurchaseItem { ProductId = i, PurchaseDate = new DateTime(2026, 1, 1) }).ToList());

    private GetContradictionsFromUserHistoryQueryHandler Sut()
    {
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(u => u.Clients).Returns(_clients.Object);
        uow.SetupGet(u => u.Products).Returns(_products.Object);
        uow.SetupGet(u => u.Contradictions).Returns(_rules.Object);
        return new GetContradictionsFromUserHistoryQueryHandler(ResponseHandler, Mock.Of<IMediator>(),
            Mock.Of<ILogger<GetContradictionsFromUserHistoryQueryHandler>>(), uow.Object, _mapper.Object, _ai.Object);
    }

    private Task<SmartCare.Application.Handlers.ResponseHandler.Response<List<ContradictionDetail>>> Run() =>
        Sut().Handle(new GetContradictionsFromUserHistoryQuery("u1", Requested), CT);

    [Fact]
    public async Task NoHistory_ReturnsEmpty_WithoutCallingAi()
    {
        History();

        var result = await Run();

        result.Succeeded.Should().BeTrue();
        result.Data.Should().BeEmpty();
        _ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnknownProduct_IsNotFound()
    {
        _catalogue.Remove(Requested);
        History(Add());

        (await Run()).Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task AiPrediction_IsReported_WithSourceProbabilityAndLevel()
    {
        var aspirin = Add();
        History(aspirin);
        _ai.Setup(a => a.CheckContradictionsAsync(Requested, It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(new ContradictionResultItem(aspirin.ToString(), -0.91, 0.91, "high")));

        var result = await Run();

        var detail = result.Data.Should().ContainSingle().Subject;
        detail.Source.Should().Be("AI");
        detail.Probability.Should().Be(0.91);
        detail.SeverityLevel.Should().Be(3);
        detail.PurchaseDate.Should().Be(new DateTime(2026, 1, 1));
    }

    [Theory]
    [InlineData(0.90, 3)]
    [InlineData(0.85, 3)]
    [InlineData(0.75, 2)]
    [InlineData(0.55, 1)]
    public async Task SeverityComesFromTheProbability_NotFromModelConfidence(double probability, int level)
    {
        var other = Add();
        History(other);
        _ai.Setup(a => a.CheckContradictionsAsync(It.IsAny<Guid>(), It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(new ContradictionResultItem(other.ToString(), -probability, probability, "low")));

        (await Run()).Data.Single().SeverityLevel.Should().Be(level);
    }

    [Fact]
    public async Task CuratedRule_WinsAndTheProductIsNotSentToTheModelAgain()
    {
        var aspirin = Add(ingredients: "aspirin");
        History(aspirin);
        _rules.Setup(r => r.ContradictionExistsAsync("warfarin", "aspirin"))
            .ReturnsAsync(new E.Contradiction { Ingredient_A = "warfarin", Ingredient_B = "aspirin", Severity = "high", Reason = "bleeding" });

        var result = await Run();

        result.Data.Single().Source.Should().Be("Database");
        _ai.Verify(a => a.CheckContradictionsAsync(It.IsAny<Guid>(), It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AiOutage_KeepsCuratedResults_AndWarns()
    {
        var aspirin = Add(ingredients: "aspirin");
        var other = Add();
        History(aspirin, other);
        _rules.Setup(r => r.ContradictionExistsAsync("warfarin", "aspirin"))
            .ReturnsAsync(new E.Contradiction { Severity = "high", Reason = "bleeding" });
        _ai.Setup(a => a.CheckContradictionsAsync(It.IsAny<Guid>(), It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AiCoreException("down"));

        var result = await Run();

        result.Succeeded.Should().BeTrue();
        result.Data.Should().ContainSingle(d => d.Source == "Database");
        result.Message.Should().Contain("unavailable");
    }

    [Theory]
    [InlineData(typeof(AiCoreFeatureDisabledException))]
    [InlineData(typeof(AiCoreRateLimitedException))]
    public async Task AiModelUnavailableOrBusy_DoesNotFailTheRequest(Type kind)
    {
        History(Add());
        Exception error = kind == typeof(AiCoreRateLimitedException)
            ? new AiCoreRateLimitedException("e", null)
            : new AiCoreFeatureDisabledException("e", "model not loaded");
        _ai.Setup(a => a.CheckContradictionsAsync(It.IsAny<Guid>(), It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(error);

        var result = await Run();

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("unavailable");
    }

    [Fact]
    public async Task NothingPredicted_SaysNoneKnown_NotSafe()
    {
        History(Add());

        var result = await Run();

        result.Data.Should().BeEmpty();
        result.Message.Should().Contain("No known contradictions").And.Contain("pharmacist");
        result.Message.Should().NotContain("safe");
    }

    [Fact]
    public async Task LargeHistory_IsSentInBatchesOf200_WithoutDuplicates()
    {
        var ids = Enumerable.Range(0, 250).Select(_ => Add()).ToArray();
        History(ids.Concat(ids.Take(10)).ToArray());
        var sizes = new List<int>();
        _ai.Setup(a => a.CheckContradictionsAsync(It.IsAny<Guid>(), It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, List<Guid> batch, double _, bool _, CancellationToken _) => sizes.Add(batch.Count))
            .ReturnsAsync(Result());

        await Run();

        sizes.Should().Equal(200, 50);
    }

    [Fact]
    public async Task MalformedOrUnknownIdsFromTheModel_AreIgnored()
    {
        History(Add());
        _ai.Setup(a => a.CheckContradictionsAsync(It.IsAny<Guid>(), It.IsAny<List<Guid>>(), It.IsAny<double>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(
                new ContradictionResultItem("not-a-guid", -0.9, 0.9, "high"),
                new ContradictionResultItem(Guid.NewGuid().ToString(), -0.9, 0.9, "high")));

        (await Run()).Data.Should().BeEmpty();
    }
}

public class RecommendSimilarProductsHandlerTests : TestBase
{
    private readonly Mock<IAiServices> _ai = new();
    private readonly Mock<IProductRepository> _products = new();
    private readonly Mock<IMapper> _mapper = new();

    private RecommendSimilarProductsQueryHandler Sut()
    {
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(u => u.Products).Returns(_products.Object);
        _mapper.Setup(m => m.Map<ProductResponseDtoForClient>(It.IsAny<object>()))
            .Returns((object o) => new ProductResponseDtoForClient { ProductId = ((E.Product)o).ProductId });
        return new RecommendSimilarProductsQueryHandler(ResponseHandler,
            Mock.Of<ILogger<RecommendSimilarProductsQueryHandler>>(), uow.Object, _mapper.Object, _ai.Object);
    }

    private void AiReturns(params string[] ids) =>
        _ai.Setup(a => a.GetSimilarProductsAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<double?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SimilarProductsResult("p", 25, null, ids.Select(i => new SearchResultItem(i, 0.9)).ToList(), ids.Length));

    private void DbHas(params Guid[] ids) =>
        _products.Setup(p => p.FilterListAsync(It.IsAny<Expression<Func<E.Product, bool>>>()))
            .ReturnsAsync(ids.Select(i => new E.Product { ProductId = i }).ToList());

    private Task<SmartCare.Application.Handlers.ResponseHandler.Response<List<ProductResponseDtoForClient>>> Run() =>
        Sut().Handle(new RecommendSimilarProductsQuery(Guid.NewGuid()), CT);

    [Fact]
    public async Task KeepsTheAiRanking_EvenWhenTheDatabaseReturnsADifferentOrder()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        AiReturns(a.ToString(), b.ToString(), c.ToString());
        DbHas(c, a, b);

        (await Run()).Data.Select(d => d.ProductId).Should().Equal(a, b, c);
    }

    [Fact]
    public async Task MatchesIdsRegardlessOfLetterCase()
    {
        var a = Guid.NewGuid();
        AiReturns(a.ToString().ToUpperInvariant());
        DbHas(a);

        (await Run()).Data.Should().ContainSingle();
    }

    [Fact]
    public async Task AiOutage_ReturnsAnEmptySuccess()
    {
        _ai.Setup(x => x.GetSimilarProductsAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<double?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AiCoreException("down"));

        var result = await Run();

        result.Succeeded.Should().BeTrue();
        result.Data.Should().BeEmpty();
    }

    [Fact]
    public async Task EmptyAiResult_ReturnsEmpty()
    {
        AiReturns();

        (await Run()).Data.Should().BeEmpty();
    }

    [Fact]
    public async Task MalformedIdsAndMissingProducts_AreSkipped()
    {
        AiReturns("garbage", Guid.NewGuid().ToString());
        DbHas();

        var result = await Run();

        result.Succeeded.Should().BeTrue();
        result.Data.Should().BeEmpty();
    }
}
