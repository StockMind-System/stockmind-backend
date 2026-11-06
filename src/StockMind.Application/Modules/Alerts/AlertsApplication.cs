using StockMind.Application.Common;

namespace StockMind.Alerts.Application;

public sealed record ProductPlanningData(
    string Id, string Sku, string Name, int CurrentStock, int MinimumStock,
    int LeadTimeDays, decimal? OrderingCost, decimal? AnnualHoldingCost,
    double ServiceLevel, int AnnualDemand, decimal AnnualRevenue,
    IReadOnlyCollection<double> WeeklyDemand);

public sealed record ReplenishmentAlertResponse(
    string Id, string ProductId, string Sku, string ProductName,
    string AbcClass, int CurrentStock, int MinimumStock, int AnnualDemand,
    double MeanWeeklyDemand, int SafetyStock, int ReorderPoint, double? Eoq,
    int SuggestedQuantity, string Status, IReadOnlyCollection<string> MissingInputs,
    int LeadTimeDays, double ServiceLevel, DateTime CreatedAtUtc);

public interface IProductStockReader
{
    Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken cancellationToken = default);
}

public interface IAlertUseCases
{
    Task<PagedResponse<ReplenishmentAlertResponse>> ListAsync(
        int page = 1, int pageSize = 10, CancellationToken cancellationToken = default);
}

public sealed class AlertUseCases(IProductStockReader products) : IAlertUseCases
{
    public async Task<PagedResponse<ReplenishmentAlertResponse>> ListAsync(
        int page = 1, int pageSize = 10, CancellationToken ct = default)
    {
        var normalized = Pagination.Normalize(page, pageSize);
        var data = await products.ListAsync(ct);
        var abc = ClassifyAbc(data);
        var calculated = data.Select(product => Calculate(product, abc[product.Id]))
            .Where(item => item.CurrentStock <= Math.Max(item.MinimumStock, item.ReorderPoint))
            .OrderBy(item => item.AbcClass)
            .ThenBy(item => item.CurrentStock)
            .ToArray();
        return Pagination.Create(
            calculated.Skip(normalized.Skip).Take(normalized.PageSize).ToArray(),
            normalized.Page, normalized.PageSize, calculated.LongLength);
    }

    private static Dictionary<string, string> ClassifyAbc(IReadOnlyCollection<ProductPlanningData> products)
    {
        var total = products.Sum(item => item.AnnualRevenue);
        decimal cumulative = 0;
        var result = new Dictionary<string, string>();
        foreach (var product in products.OrderByDescending(item => item.AnnualRevenue))
        {
            var shareBeforeItem = total > 0 ? cumulative / total : 1;
            result[product.Id] = shareBeforeItem < 0.80m ? "A" : shareBeforeItem < 0.95m ? "B" : "C";
            cumulative += product.AnnualRevenue;
        }
        return result;
    }

    private static ReplenishmentAlertResponse Calculate(ProductPlanningData product, string abcClass)
    {
        var demand = product.WeeklyDemand.Count == 0 ? [0d] : product.WeeklyDemand.ToArray();
        var mean = demand.Average();
        var variance = demand.Length > 1
            ? demand.Sum(value => Math.Pow(value - mean, 2)) / (demand.Length - 1)
            : 0;
        var leadWeeks = product.LeadTimeDays / 7d;
        var safetyStock = (int)Math.Ceiling(
            ServiceFactor(product.ServiceLevel) * Math.Sqrt(variance) * Math.Sqrt(leadWeeks));
        var reorderPoint = (int)Math.Ceiling(mean * leadWeeks + safetyStock);
        var missing = new List<string>();
        if (product.OrderingCost is null or <= 0) missing.Add("orderingCost");
        if (product.AnnualHoldingCost is null or <= 0) missing.Add("annualHoldingCost");
        if (product.AnnualDemand <= 0) missing.Add("annualDemand");
        double? eoq = missing.Count == 0
            ? Math.Sqrt(2d * product.AnnualDemand * (double)product.OrderingCost!.Value /
                        (double)product.AnnualHoldingCost!.Value)
            : null;
        var coverageGap = Math.Max(reorderPoint - product.CurrentStock, 1);
        var suggested = eoq is null
            ? Math.Max(coverageGap, Math.Max(product.MinimumStock * 2 - product.CurrentStock, 1))
            : Math.Max(coverageGap, (int)Math.Ceiling(eoq.Value));
        return new ReplenishmentAlertResponse(
            $"replenishment-{product.Id}", product.Id, product.Sku, product.Name,
            abcClass, product.CurrentStock, product.MinimumStock, product.AnnualDemand,
            Math.Round(mean, 4), safetyStock, reorderPoint,
            eoq is null ? null : Math.Round(eoq.Value, 4), suggested,
            missing.Count == 0 ? "Calculable" : "InsumosPendientes", missing,
            product.LeadTimeDays, product.ServiceLevel, DateTime.UtcNow);
    }

    private static double ServiceFactor(double serviceLevel) => serviceLevel switch
    {
        >= 0.995 => 2.576,
        >= 0.99 => 2.326,
        >= 0.975 => 1.960,
        >= 0.95 => 1.645,
        >= 0.90 => 1.282,
        _ => 1.0
    };
}
