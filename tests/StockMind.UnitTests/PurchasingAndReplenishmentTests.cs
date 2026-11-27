using StockMind.Alerts.Application;
using StockMind.Application.Common;
using StockMind.Purchasing.Application;
using StockMind.Purchasing.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class PurchasingAndReplenishmentTests
{
    [Fact]
    public async Task Replenishment_Calculates_Abc_Rop_SafetyStock_And_Eoq()
    {
        var reader = new PlanningReader([
            new ProductPlanningData(
                "p1", "SKU-1", "Producto", 0, 5, 7, 25m, 5m, 0.95,
                520, 5200m, Enumerable.Repeat(10d, 52).ToArray())
        ]);

        var result = await new AlertUseCases(reader).ListAsync();
        var item = Assert.Single(result.Items);

        Assert.Equal("A", item.AbcClass);
        Assert.Equal(0, item.SafetyStock);
        Assert.Equal(10, item.ReorderPoint);
        Assert.NotNull(item.Eoq);
        Assert.Equal(50, item.SuggestedQuantity);
        Assert.Equal(50, item.TargetStock);
        Assert.True(item.Eoq > item.SuggestedQuantity);
    }

    [Fact]
    public async Task Purchase_Approval_Does_Not_Receive_Stock()
    {
        var repository = new PurchaseRepositoryStub();
        var useCases = new PurchaseUseCases(repository);
        var created = await useCases.CreateAsync(
            new CreatePurchaseRequest("Proveedor", "OC-001", [new("p1", 4, 10m)]), "user-1");

        var approved = await useCases.ApproveAsync(created.Id, "admin", "Revisada");

        Assert.Equal("Approved", approved.Status);
        Assert.Equal(0, repository.ReceivedCount);

        var received = await useCases.ReceiveAsync(created.Id, "warehouse");
        Assert.Equal("Received", received.Status);
        Assert.Equal(1, repository.ReceivedCount);
    }

    private sealed class PlanningReader(IReadOnlyCollection<ProductPlanningData> data) : IProductStockReader
    {
        public Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(data);
    }

    private sealed class PurchaseRepositoryStub : IPurchaseRepository
    {
        private readonly List<Purchase> _items = [];
        public int ReceivedCount { get; private set; }
        public Task<PageData<Purchase>> ListAsync(int skip, int take, CancellationToken cancellationToken = default, HistoryFilter? filters = null) =>
            Task.FromResult(new PageData<Purchase>(_items.Skip(skip).Take(take).ToArray(), _items.Count));
        public Task<Purchase?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_items.SingleOrDefault(item => item.Id == id));
        public Task<bool> TryCreateAsync(Purchase purchase, CancellationToken cancellationToken = default)
        {
            if (_items.Any(item => item.DocumentNumber == purchase.DocumentNumber)) return Task.FromResult(false);
            _items.Add(purchase); return Task.FromResult(true);
        }
        public Task<bool> ChangeStatusAsync(string id, PurchaseStatus expected, PurchaseStatus next, string actor, string? reason, CancellationToken cancellationToken = default)
        {
            var item = _items.Single(value => value.Id == id);
            if (item.Status != expected) return Task.FromResult(false);
            item.Status = next; item.ReviewedBy = actor; item.ReviewReason = reason; item.ReviewedAtUtc = DateTime.UtcNow;
            return Task.FromResult(true);
        }
        public Task<bool> ReceiveAsync(Purchase purchase, string actor, CancellationToken cancellationToken = default)
        {
            if (purchase.Status != PurchaseStatus.Approved) return Task.FromResult(false);
            purchase.Status = PurchaseStatus.Received; purchase.ReceivedBy = actor; purchase.ReceivedAtUtc = DateTime.UtcNow;
            ReceivedCount++;
            return Task.FromResult(true);
        }
    }
}
