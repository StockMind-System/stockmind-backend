namespace StockMind.Reporting.Domain;

public sealed record ReportSummary(
    long Productos, long Ventas, decimal Ingresos, long Quiebres,
    long UnidadesExcedentes, double? ExactitudPronostico,
    double? MinutosPlanificacion, string? PlanningReason,
    DateTime? PeriodStartUtc, DateTime? PeriodEndUtc, double? ForecastWape = null,
    InventoryActivity? Activity = null);

public sealed record InventoryActivity(
    long StockUnits, long LowStockProducts, long SoldUnits, long IncomingUnits,
    long OutgoingUnits, long CompletedAdjustments, long PendingMovements, DateTime CalculatedAtUtc);

