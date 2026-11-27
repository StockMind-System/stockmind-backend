using StockMind.Application.Common;
using StockMind.Catalog.Application;
using StockMind.Catalog.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class ProductPlanningValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("cat-inexistente")]
    public async Task CreateRejectsUnknownOrMissingCategoryBeforeWriting(string? category)
    {
        var repository = new Repository();
        await Assert.ThrowsAsync<ArgumentException>(() => new ProductUseCases(repository).CreateAsync(
            new SaveProductRequest(null, "Producto", category, 10m, 0, 1, OrderingCost: 25m, AnnualHoldingCost: 5m)));
        Assert.Null(repository.Created);
    }

    [Fact]
    public async Task CategoryOptionsPreserveDatabaseIdentityAndReadableName()
    {
        var category = Assert.Single(await new ProductUseCases(new Repository()).ListCategoriesAsync());
        Assert.Equal("cat-test", category.Id);
        Assert.Equal("Herramientas de prueba", category.Nombre);
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData(25, null)]
    [InlineData(0, 5)]
    [InlineData(25, 0)]
    [InlineData(-1, 5)]
    [InlineData(25, -1)]
    public async Task CreateRejectsMissingOrNonPositiveCostsBeforeWriting(int? ordering, int? holding)
    {
        var repository = new Repository();
        var useCases = new ProductUseCases(repository);
        await Assert.ThrowsAsync<ArgumentException>(() => useCases.CreateAsync(
            new SaveProductRequest(null, "Producto", "cat-test", 10m, 10, 2,
                OrderingCost: ordering, AnnualHoldingCost: holding)));
        Assert.Null(repository.Created);
    }

    [Fact]
    public async Task CreatePersistsExplicitCostsWithoutReplacingThemWithDefaults()
    {
        var repository = new Repository();
        var product = await new ProductUseCases(repository).CreateAsync(
            new SaveProductRequest(null, "Producto", "cat-test", 10m, 10, 2,
                LeadTimeDays: 9, OrderingCost: 13.25m, AnnualHoldingCost: 1.75m, ServiceLevel: 0.99));
        Assert.Equal(13.25m, product.OrderingCost);
        Assert.Equal(1.75m, product.AnnualHoldingCost);
        Assert.Equal(9, product.LeadTimeDays);
        Assert.Equal(0.99, product.ServiceLevel);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(25, 0)]
    [InlineData(-1, 5)]
    [InlineData(25, -1)]
    public async Task UpdateRejectsInvalidCostsBeforeWriting(int ordering, int holding)
    {
        var repository = new Repository();
        await Assert.ThrowsAsync<ArgumentException>(() => new ProductUseCases(repository).UpdateReplenishmentAsync(
            "p1", new UpdateReplenishmentRequest(7, ordering, holding, 0.95)));
        Assert.False(repository.UpdateCalled);
    }

    [Fact]
    public async Task UpdatingMissingProductReturnsNotFoundResult()
    {
        var repository = new Repository();
        Assert.Null(await new ProductUseCases(repository).UpdateReplenishmentAsync(
            "missing", new UpdateReplenishmentRequest(7, 25m, 5m, 0.95)));
        Assert.True(repository.UpdateCalled);
    }

    private sealed class Repository : IProductRepository
    {
        public Task<IReadOnlyList<Category>> ListCategoriesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Category>>([new Category { Id = "cat-test", Nombre = "Herramientas de prueba" }]);
        public Product? Created { get; private set; }
        public bool UpdateCalled { get; private set; }
        public Task<bool> TryCreateAsync(Product product, CancellationToken ct = default)
        { Created = product; return Task.FromResult(true); }
        public Task<Product?> UpdateReplenishmentAsync(string id, UpdateReplenishmentRequest request, CancellationToken ct = default)
        { UpdateCalled = true; return Task.FromResult<Product?>(null); }
        public Task<Product?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult<Product?>(null);
        public Task<PageData<Product>> ListAsync(int skip, int take, string? search, CancellationToken ct = default) =>
            Task.FromResult(new PageData<Product>([], 0));
        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
    }
}
