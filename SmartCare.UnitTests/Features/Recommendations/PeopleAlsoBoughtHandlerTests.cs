using SmartCare.Application.DTOs.Product.Responses;
using SmartCare.Application.Features.Product.Queries.PeopleAlsoBought;
using SmartCare.Application.IServices;
using SmartCare.Domain.Mining;
using E = SmartCare.Domain.Entities;

namespace SmartCare.UnitTests.Features.Recommendations;

public class PeopleAlsoBoughtHandlerTests : TestBase
{
    private static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private readonly Mock<IRecommendationModelProvider> _models = new();
    private readonly Mock<IProductRepository> _products = new();
    private readonly Mock<IMapper> _mapper = new();

    private static CoPurchaseModel ModelWith(params int[][] baskets) => CoPurchaseModelBuilder.Build(
        baskets.Select(b => (IReadOnlyCollection<Guid>)b.Select(Id).ToArray()),
        new MiningOptions { MinSupportCount = 2, MinSupportRatio = 0, MinConfidence = 0, MinLift = 0, MinTransactions = 1 }, DateTime.UtcNow);

    private PeopleAlsoBoughtQueryHandler Sut()
    {
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(u => u.Products).Returns(_products.Object);
        _mapper.Setup(m => m.Map<ProductResponseDtoForClient>(It.IsAny<object>()))
            .Returns((object o) => new ProductResponseDtoForClient { ProductId = ((E.Product)o).ProductId });
        return new PeopleAlsoBoughtQueryHandler(uow.Object, ResponseHandler, _mapper.Object,
            Mock.Of<ILogger<PeopleAlsoBoughtQueryHandler>>(), _models.Object);
    }

    private void CatalogueHas(params int[] ids) =>
        _products.Setup(p => p.GetProductsByIds(It.IsAny<List<Guid>>()))
            .ReturnsAsync((List<Guid> wanted) => ids.Select(Id).Where(wanted.Contains).Reverse()   // database order is not ranking order
                .Select(i => new E.Product { ProductId = i }).ToList());

    [Fact]
    public async Task ReturnsTheModelsRanking_WithMetrics()
    {
        _models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ModelWith(new[] { 1, 2 }, new[] { 1, 2 }, new[] { 1, 2 }, new[] { 1, 3 }, new[] { 1, 3 }, new[] { 5 }, new[] { 6 }));
        CatalogueHas(2, 3);

        var result = await Sut().Handle(new PeopleAlsoBoughtQuery(Id(1), 5), CT);

        result.Data.Select(d => d.Product.ProductId).Should().Equal(Id(2), Id(3));
        result.Data[0].Confidence.Should().Be(0.6);
        result.Data[0].TimesBoughtTogether.Should().Be(3);
    }

    [Fact]
    public async Task SkipsProductsThatAreNoLongerAvailable_AndStillFillsTopN()
    {
        _models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ModelWith(new[] { 1, 2 }, new[] { 1, 2 }, new[] { 1, 3 }, new[] { 1, 3 }, new[] { 1, 4 }, new[] { 1, 4 }));
        CatalogueHas(3, 4);                                      // 2 is deleted or sold out

        var result = await Sut().Handle(new PeopleAlsoBoughtQuery(Id(1), 2), CT);

        result.Data.Should().HaveCount(2);
        result.Data.Select(d => d.Product.ProductId).Should().NotContain(Id(2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(500)]
    public async Task TopN_IsClamped(int requested)
    {
        _models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CoPurchaseModel.Empty);

        var result = await Sut().Handle(new PeopleAlsoBoughtQuery(Id(1), requested), CT);

        result.Succeeded.Should().BeTrue();
        result.Data.Should().BeEmpty();
    }

    [Fact]
    public async Task ModelFailure_GivesAnEmptySuccess_NotAnError()
    {
        _models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("db down"));

        var result = await Sut().Handle(new PeopleAlsoBoughtQuery(Id(1), 5), CT);

        result.Succeeded.Should().BeTrue();
        result.Data.Should().BeEmpty();
        _products.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnknownProduct_GivesAnEmptyList_WithoutTouchingTheDatabase()
    {
        _models.Setup(m => m.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ModelWith(new[] { 1, 2 }, new[] { 1, 2 }));

        var result = await Sut().Handle(new PeopleAlsoBoughtQuery(Id(99), 5), CT);

        result.Data.Should().BeEmpty();
        _products.VerifyNoOtherCalls();
    }
}
