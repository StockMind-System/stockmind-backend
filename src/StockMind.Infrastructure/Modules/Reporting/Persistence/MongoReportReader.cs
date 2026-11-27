using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Catalog.Domain.Entities;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Inventory.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Reporting.Application;
using StockMind.Reporting.Domain;
using StockMind.Sales.Domain.Entities;

namespace StockMind.Reporting.Infrastructure.Persistence;

internal sealed class MongoReportReader(IMongoDatabase database) : IReportReader
{
    public async Task<ReportSummary> GetSummaryAsync(CancellationToken ct = default)
    {
        var productsTask = database.GetCollection<Product>("productos")
            .Find(product => product.Activo).ToListAsync(ct);
        var salesTask = database.GetCollection<Sale>("ventas")
            .Find(Builders<Sale>.Filter.Empty).ToListAsync(ct);
        var latestEvaluationTask = database.GetCollection<ModelEvaluation>("evaluaciones_modelo")
            .Find(Builders<ModelEvaluation>.Filter.Empty)
            .SortByDescending(value => value.FechaUtc).Limit(1).FirstOrDefaultAsync(ct);
        var movements = database.GetCollection<InventoryMovement>("movimientos_inventario");
        // Sales already create an outgoing movement. Never add sales again to this total.
        // An adjustment's quantity is the new balance, not an incoming/outgoing quantity.
        var movementTotalsTask = movements.Aggregate()
            .Match(movement => movement.Status == "Completed")
            .Group(_ => 1, group => new
            {
                IncomingUnits = group.Sum(movement => movement.Tipo == MovementType.Entrada ? (long)movement.Cantidad : 0L),
                OutgoingUnits = group.Sum(movement => movement.Tipo == MovementType.Salida ? (long)movement.Cantidad : 0L),
                CompletedAdjustments = group.Sum(movement => movement.Tipo == MovementType.Ajuste ? 1L : 0L)
            }).FirstOrDefaultAsync(ct);
        // Missing historical status also requires review rather than assuming completion.
        var pendingMovementsTask = movements.CountDocumentsAsync(
            Builders<InventoryMovement>.Filter.Nin(movement => movement.Status, ["Completed", "Rejected"]),
            cancellationToken: ct);
        await Task.WhenAll(productsTask, salesTask, latestEvaluationTask, movementTotalsTask, pendingMovementsTask);

        var products = productsTask.Result;
        var sales = salesTask.Result;
        var latestEvaluation = latestEvaluationTask.Result;
        double? accuracy = latestEvaluation?.Wape is { } wape
            ? Math.Round(Math.Clamp(100 - wape, 0, 100), 2)
            : null;
        return new ReportSummary(
            products.LongCount(),
            sales.LongCount(),
            sales.Sum(sale => sale.Total),
            products.LongCount(product => product.StockActual == 0),
            products.Sum(product => Math.Max(product.StockActual - product.StockMinimo * 2, 0)),
            accuracy,
            null,
            "Sin mediciones de inicio y fin de la sesión de planificación.",
            sales.Count == 0 ? null : sales.Min(sale => sale.FechaUtc),
            sales.Count == 0 ? null : sales.Max(sale => sale.FechaUtc), latestEvaluation?.Wape,
            new InventoryActivity(
                products.Sum(product => (long)product.StockActual),
                products.LongCount(product => product.StockActual > 0 && product.StockActual <= product.StockMinimo),
                sales.SelectMany(sale => sale.Detalles).Sum(detail => (long)detail.Cantidad),
                movementTotalsTask.Result?.IncomingUnits ?? 0,
                movementTotalsTask.Result?.OutgoingUnits ?? 0,
                movementTotalsTask.Result?.CompletedAdjustments ?? 0,
                pendingMovementsTask.Result, DateTime.UtcNow));
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddReportingInfrastructure(this IServiceCollection services) =>
        services.AddScoped<IReportReader, MongoReportReader>()
            .AddScoped<IOperationalMeasurementStore, MongoOperationalMeasurementStore>();
}
