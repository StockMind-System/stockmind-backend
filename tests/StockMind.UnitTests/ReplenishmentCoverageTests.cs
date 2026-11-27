using StockMind.Alerts.Application;
using Xunit;

namespace StockMind.UnitTests;

public sealed class ReplenishmentCoverageTests
{
    private sealed class Reader(ProductPlanningData data) : IProductStockReader
    {
        public Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyCollection<ProductPlanningData>>([data]);
    }
    private static ProductPlanningData Product() => new(
        "p", "SKU", "Producto", 2, 5, 7, 25m, 0.01m, 0.95,
        520, 5200m, Enumerable.Repeat(10d, 52).ToArray());
    private static async Task<ReplenishmentAlertResponse> Plan(ProductPlanningData p) =>
        Assert.Single((await new AlertUseCases(new Reader(p)).ListAsync()).Items);

    [Fact]
    public async Task LargeEconomicLotDoesNotForceAnExcessivePurchase()
    {
        var r = await Plan(Product());
        Assert.True(r.Eoq > 1000);
        Assert.Equal(50, r.TargetStock);
        Assert.Equal(48, r.SuggestedQuantity);
        Assert.Equal(7, r.ReviewPeriodDays);
    }
    [Fact]
    public async Task ApprovedPurchaseReducesTheNetRequirement()
    {
        var r = await Plan(Product() with { ApprovedIncoming = 5 });
        Assert.Equal(7, r.InventoryPosition);
        Assert.Equal(43, r.SuggestedQuantity);
        Assert.Equal(2, r.CurrentStock); // Incoming goods are not available to sell yet.
    }
    [Fact]
    public async Task SufficientIncomingStockPreventsAnotherPurchase()
    {
        var r = await Plan(Product() with { ApprovedIncoming = 20 });
        Assert.Equal(0, r.SuggestedQuantity);
        Assert.Equal("CompraEnCurso", r.Status);
    }
    [Fact]
    public async Task UnreviewedRequestDoesNotBecomeConfirmedStockOrAnotherSuggestion()
    {
        var r = await Plan(Product() with { PendingApproval = 8 });
        Assert.Equal(2, r.InventoryPosition);
        Assert.Equal(0, r.SuggestedQuantity);
        Assert.Equal("SolicitudPendiente", r.Status);
    }
    [Fact]
    public async Task EmptyHistoryDoesNotProduceAnArtificialQuantity()
    {
        var r = await Plan(Product() with { WeeklyDemand = [] });
        Assert.Equal("HistorialInsuficiente", r.Status);
        Assert.Equal(0, r.SuggestedQuantity);
        Assert.Null(r.TargetStock);
        Assert.Null(r.Eoq);
        Assert.Contains("weeklyDemand", r.MissingInputs);
    }
    [Fact]
    public async Task MissingCostsKeepTheCoverageProposalExplicitlyPartial()
    {
        var r = await Plan(Product() with { OrderingCost = null });
        Assert.Null(r.Eoq);
        Assert.Equal("InsumosPendientes", r.Status);
        Assert.Equal(18, r.SuggestedQuantity);
    }

    [Fact]
    public async Task IntermittentHistoryProtectsDemandBurstsAcrossDeliveryWindow()
    {
        var product = Product() with
        {
            LeadTimeDays = 14,
            WeeklyDemand = Enumerable.Repeat(40d, 4).Concat(Enumerable.Repeat(0d, 12)).ToArray(),
            AnnualDemand = 160,
            ApprovedIncoming = 5,
        };

        var alert = await Plan(product);

        Assert.Equal(20, alert.DemandDuringLeadTime);
        Assert.Equal(80, alert.ReorderPoint);
        Assert.Equal(60, alert.SafetyStock);
        Assert.Equal(130, alert.TargetStock);
        Assert.Equal(123, alert.SuggestedQuantity);
        Assert.Equal(2, alert.CurrentStock);
    }
}
