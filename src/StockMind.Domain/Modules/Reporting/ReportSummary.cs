namespace StockMind.Reporting.Domain;

public sealed record ReportSummary(
    long Productos, long Ventas, decimal Ingresos, long Quiebres,
    long UnidadesExcedentes, double? ExactitudPronostico,
    double? MinutosPlanificacion, string? PlanningReason,
    DateTime? PeriodStartUtc, DateTime? PeriodEndUtc);

