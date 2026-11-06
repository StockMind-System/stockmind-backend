using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Catalog.Domain.Entities;
using StockMind.Forecasting.Domain.Entities;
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
        await Task.WhenAll(productsTask, salesTask, latestEvaluationTask);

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
            sales.Count == 0 ? null : sales.Max(sale => sale.FechaUtc));
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddReportingInfrastructure(this IServiceCollection services) =>
        services.AddScoped<IReportReader, MongoReportReader>();
}
