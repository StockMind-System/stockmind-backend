using StockMind.Reporting.Domain;

namespace StockMind.Reporting.Application;

public interface IReportReader
{
    Task<ReportSummary> GetSummaryAsync(CancellationToken cancellationToken = default);
}
public interface IReportUseCases
{
    Task<ReportSummaryResponse> GetSummaryAsync(CancellationToken cancellationToken = default);
}
public sealed record ReportSummaryResponse(
    long Products, long Sales, decimal Revenue, long Stockouts,
    long ExcessUnits, double? ForecastAccuracy, double? PlanningMinutes,
    string? PlanningReason, DateTime? PeriodStartUtc, DateTime? PeriodEndUtc, double? ForecastWape = null,
    InventoryActivityResponse? Activity = null);
public sealed record InventoryActivityResponse(
    long StockUnits, long LowStockProducts, long SoldUnits, long IncomingUnits,
    long OutgoingUnits, long CompletedAdjustments, long PendingMovements, DateTime CalculatedAtUtc);
public sealed class ReportUseCases(IReportReader reader) : IReportUseCases
{
    public async Task<ReportSummaryResponse> GetSummaryAsync(CancellationToken ct = default)
    {
        var summary = await reader.GetSummaryAsync(ct);
        return new ReportSummaryResponse(
            summary.Productos, summary.Ventas, summary.Ingresos, summary.Quiebres,
            summary.UnidadesExcedentes, summary.ExactitudPronostico,
            summary.MinutosPlanificacion, summary.PlanningReason,
            summary.PeriodStartUtc, summary.PeriodEndUtc, summary.ForecastWape,
            summary.Activity is { } activity ? new InventoryActivityResponse(
                activity.StockUnits, activity.LowStockProducts, activity.SoldUnits,
                activity.IncomingUnits, activity.OutgoingUnits, activity.CompletedAdjustments,
                activity.PendingMovements, activity.CalculatedAtUtc) : null);
    }
}

