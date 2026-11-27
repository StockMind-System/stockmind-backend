using StockMind.Application.Common;
using StockMind.Forecasting.Domain.Entities;

namespace StockMind.Alerts.Application;

public sealed record ProductPlanningData(
    string Id, string Sku, string Name, int CurrentStock, int MinimumStock,
    int LeadTimeDays, decimal? OrderingCost, decimal? AnnualHoldingCost,
    double ServiceLevel, int AnnualDemand, decimal AnnualRevenue,
    IReadOnlyCollection<double> WeeklyDemand, Forecast? Forecast = null,
    int ApprovedIncoming = 0, int PendingApproval = 0);

public sealed record ReplenishmentAlertResponse(
    string Id, string ProductId, string Sku, string ProductName,
    string AbcClass, int CurrentStock, int MinimumStock, int AnnualDemand,
    double MeanWeeklyDemand, int SafetyStock, int ReorderPoint, double? Eoq,
    int SuggestedQuantity, string Status, IReadOnlyCollection<string> MissingInputs,
    int LeadTimeDays, double ServiceLevel, DateTime CreatedAtUtc,
    string DemandSource, double DemandDuringLeadTime, string? ForecastId,
    string? ForecastMethod, DateOnly? ForecastCutoffDate,
    string? ForecastModelVersion, string? ForecastDatasetVersion, string? ForecastReason,
    int ApprovedIncoming = 0, int PendingApproval = 0, long InventoryPosition = 0,
    int? TargetStock = null, int ReviewPeriodDays = 7, int HistoryWeeks = 0,
    string? PlanningReason = null);

public interface IProductStockReader
{
    Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken cancellationToken = default);
}

public interface IAlertUseCases
{
    Task<PagedResponse<ReplenishmentAlertResponse>> ListAsync(
        int page = 1, int pageSize = 10, CancellationToken cancellationToken = default, string? search = null);
}

public sealed class AlertUseCases(IProductStockReader products, TimeProvider? clock = null) : IAlertUseCases
{
    public async Task<PagedResponse<ReplenishmentAlertResponse>> ListAsync(
        int page = 1, int pageSize = 10, CancellationToken ct = default, string? search = null)
    {
        var normalized = Pagination.Normalize(page, pageSize, search);
        var data = await products.ListAsync(ct);
        var abc = ClassifyAbc(data);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var calculated = data.Select(product => Calculate(product, abc[product.Id], now))
            .Where(item => item.CurrentStock <= Math.Max(item.MinimumStock, item.ReorderPoint))
            .Where(item => string.IsNullOrWhiteSpace(normalized.Search) ||
                item.ProductName.Contains(normalized.Search, StringComparison.OrdinalIgnoreCase) ||
                item.Sku.Contains(normalized.Search, StringComparison.OrdinalIgnoreCase))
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

    private static ReplenishmentAlertResponse Calculate(ProductPlanningData product, string abcClass, DateTimeOffset now)
    {
        var demand = product.WeeklyDemand.ToArray();
        if (product.ApprovedIncoming < 0 || product.PendingApproval < 0 || product.CurrentStock < 0 ||
            product.LeadTimeDays <= 0 || demand.Any(value => !double.IsFinite(value) || value < 0))
            throw new ArgumentException("Los datos de planificación son inválidos.");
        var sufficientHistory = demand.Length >= 4;
        var inventoryPosition = (long)product.CurrentStock + product.ApprovedIncoming;
        if (!sufficientHistory)
            return new ReplenishmentAlertResponse(
                $"replenishment-{product.Id}", product.Id, product.Sku, product.Name,
                abcClass, product.CurrentStock, product.MinimumStock, product.AnnualDemand,
                0, 0, 0, null, 0, "HistorialInsuficiente", ["weeklyDemand"],
                product.LeadTimeDays, product.ServiceLevel, now.UtcDateTime,
                "Unavailable", 0, null, null, null, null, null, null,
                product.ApprovedIncoming, product.PendingApproval, inventoryPosition,
                null, 7, demand.Length,
                "Se requieren al menos cuatro semanas completas registradas para proponer una cantidad. Revisa el stock y las compras en curso manualmente.");
        var mean = demand.Average();
        const int recentWeeks = 12;
        var intermittent = mean > 0 && demand.Length >= recentWeeks &&
            demand.Count(value => value == 0) * 2 >= demand.Length;
        var reserveHistory = !intermittent && demand.Length > recentWeeks ? demand[^recentWeeks..] : demand;
        var reserveMean = reserveHistory.Average();
        var variance = reserveHistory.Sum(value => Math.Pow(value - reserveMean, 2)) / (reserveHistory.Length - 1);
        var leadWeeks = product.LeadTimeDays / 7d;
        var safetyStock = (int)Math.Ceiling(
            ServiceFactor(product.ServiceLevel) * Math.Sqrt(variance) * Math.Sqrt(leadWeeks));
        var forecastDemand = ForecastDemand(product, now, out var forecastReason);
        var demandDuringLeadTime = forecastDemand ?? mean * leadWeeks;
        var reorderPoint = checked((int)Math.Ceiling(demandDuringLeadTime + safetyStock));
        var observedLeadDemand = intermittent ? IntermittentLeadDemand(demand, leadWeeks, product.ServiceLevel) : null;
        if (observedLeadDemand is int peak && peak > reorderPoint)
        {
            reorderPoint = peak;
            safetyStock = checked((int)Math.Ceiling(reorderPoint - demandDuringLeadTime));
        }
        var missing = new List<string>();
        if (product.OrderingCost is null or <= 0) missing.Add("orderingCost");
        if (product.AnnualHoldingCost is null or <= 0) missing.Add("annualHoldingCost");
        if (product.AnnualDemand <= 0) missing.Add("annualDemand");
        double? eoq = missing.Count == 0
            ? Math.Sqrt(2d * product.AnnualDemand * (double)product.OrderingCost!.Value /
                        (double)product.AnnualHoldingCost!.Value)
            : null;
        const int reviewDays = 7;
        var maximumCoverageWeeks = observedLeadDemand.HasValue ? 5 : 4;
        var target = Math.Max(product.MinimumStock,
            checked((int)Math.Ceiling(reorderPoint + mean * maximumCoverageWeeks)));
        var minimumTarget = Math.Max(product.MinimumStock,
            checked((int)Math.Ceiling(demandDuringLeadTime + safetyStock + mean * reviewDays / 7d)));
        var trigger = Math.Max(product.MinimumStock, reorderPoint);
        var cap = Math.Max(0L, target - inventoryPosition);
        var coverageGap = Math.Min(cap, Math.Max(0L,
            (eoq.HasValue ? trigger : minimumTarget) - inventoryPosition));
        var lotFactor = observedLeadDemand.HasValue ? 1.5 : 1;
        var economicLot = eoq.HasValue
            ? Math.Min(cap, Math.Ceiling(Math.Ceiling(eoq.Value) * lotFactor))
            : coverageGap;
        var needed = inventoryPosition <= trigger ? Math.Max(coverageGap, economicLot) : 0;
        var suggested = product.PendingApproval > 0 ? 0 : checked((int)needed);
        var status = product.PendingApproval > 0 ? "SolicitudPendiente"
            : suggested == 0 ? "CompraEnCurso"
            : missing.Count == 0 ? "Calculable" : "InsumosPendientes";
        var explanation = product.PendingApproval > 0
            ? "Ya existe una solicitud sin aprobar. Revísala antes de registrar otra; sus unidades todavía no se cuentan como entrada confirmada."
            : suggested == 0
                ? "Las unidades disponibles y las compras aprobadas cubren el nivel de revisión. Confirma el plazo de llegada antes de comprar nuevamente."
                : eoq.HasValue
                    ? $"La compra cubre al menos el nivel de reposición con un límite de {maximumCoverageWeeks} semanas adicionales. Las compras aprobadas reducen la necesidad. Confirma sus fechas de llegada."
                    : "La cantidad provisional cubre la entrega, la reserva y siete días adicionales, considerando las compras aprobadas.";
        if (observedLeadDemand.HasValue)
            explanation += " El historial tiene muchas semanas sin ventas. La regla considera los picos observados durante el plazo y admite un lote mayor para evitar pedidos repetidos.";
        return new ReplenishmentAlertResponse(
            $"replenishment-{product.Id}", product.Id, product.Sku, product.Name,
            abcClass, product.CurrentStock, product.MinimumStock, product.AnnualDemand,
            Math.Round(mean, 4), safetyStock, reorderPoint,
            eoq is null ? null : Math.Round(eoq.Value, 4), suggested,
            status, missing,
            product.LeadTimeDays, product.ServiceLevel, now.UtcDateTime,
            forecastDemand.HasValue ? "Forecast" : "Historical",
            Math.Round(demandDuringLeadTime, 4),
            forecastDemand.HasValue ? product.Forecast!.Id : null,
            forecastDemand.HasValue ? product.Forecast!.Method : null,
            forecastDemand.HasValue ? product.Forecast!.CutoffDate : null,
            forecastDemand.HasValue ? product.Forecast!.ModelVersion : null,
            forecastDemand.HasValue ? product.Forecast!.DatasetVersion : null,
            forecastReason, product.ApprovedIncoming, product.PendingApproval, inventoryPosition,
            target, reviewDays, demand.Length, explanation);
    }

    private static int? IntermittentLeadDemand(double[] demand, double leadWeeks, double serviceLevel)
    {
        // Whole weeks preserve bursts when the source has no daily demand distribution.
        var window = (int)Math.Ceiling(leadWeeks);
        var samples = demand.Length - window + 1;
        if (samples < 12) return null;
        var totals = new double[samples];
        totals[0] = demand.Take(window).Sum();
        for (var i = 1; i < samples; i++)
            totals[i] = totals[i - 1] - demand[i - 1] + demand[i + window - 1];
        Array.Sort(totals);
        var percentile = Math.Clamp(serviceLevel, 0.975, 1);
        return checked((int)Math.Ceiling(totals[(int)Math.Ceiling(samples * percentile) - 1]));
    }

    private static double? ForecastDemand(ProductPlanningData product, DateTimeOffset now, out string? reason)
    {
        reason = "Sin pronóstico vigente que cubra todo el plazo; se utiliza demanda histórica.";
        var forecast = product.Forecast;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (forecast is null) return null;
        if (forecast.Status != "valid" || forecast.Sku != product.Sku ||
            !string.Equals(forecast.Unit, "units", StringComparison.OrdinalIgnoreCase) ||
            forecast.CutoffDate > today || forecast.FechaUtc > now.UtcDateTime ||
            forecast.Method is not ("xgboost" or "moving_average_4") ||
            string.IsNullOrWhiteSpace(forecast.ModelVersion) ||
            string.IsNullOrWhiteSpace(forecast.DatasetVersion))
        {
            reason = "Pronóstico incompatible o sin trazabilidad; se utiliza demanda histórica.";
            return null;
        }
        var weeks = forecast.Forecasts.OrderBy(item => item.WeekStart).ToArray();
        if (weeks.Length == 0 || weeks.Length != forecast.HorizonWeeks ||
            weeks.Where((week, index) => week.WeekStart != forecast.CutoffDate.AddDays(7 * (index + 1)) ||
                !double.IsFinite(week.PredictedDemand) || week.PredictedDemand < 0).Any()) return null;
        var end = today.AddDays(product.LeadTimeDays);
        if (weeks[0].WeekStart > today || weeks[^1].WeekStart.AddDays(7) < end) return null;
        // Uniform demand within each forecast week. Never extrapolate an uncovered lead time.
        var total = weeks.Sum(week =>
        {
            var startDay = Math.Max(today.DayNumber, week.WeekStart.DayNumber);
            var endDay = Math.Min(end.DayNumber, week.WeekStart.AddDays(7).DayNumber);
            return Math.Max(0, endDay - startDay) / 7d * week.PredictedDemand;
        });
        if (!double.IsFinite(total) || total > int.MaxValue / 2d) return null;
        reason = null;
        return total;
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
