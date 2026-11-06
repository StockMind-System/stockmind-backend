using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Alerts.Application;
using StockMind.Catalog.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Sales.Domain.Entities;

namespace StockMind.Alerts.Infrastructure.Persistence;

internal sealed class MongoProductStockReader(IMongoDatabase database) : IProductStockReader
{
    public async Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken ct = default)
    {
        var productsTask = database.GetCollection<Product>("productos")
            .Find(product => product.Activo).ToListAsync(ct);
        var cutoff = DateTime.UtcNow.AddDays(-365);
        var salesTask = database.GetCollection<Sale>("ventas")
            .Find(sale => sale.FechaUtc >= cutoff).ToListAsync(ct);
        await Task.WhenAll(productsTask, salesTask);
        var sales = salesTask.Result;
        return productsTask.Result.Select(product =>
        {
            var details = sales
                .SelectMany(sale => sale.Detalles
                    .Where(detail => detail.ProductoId == product.Id)
                    .Select(detail => new { sale.FechaUtc, detail.Cantidad, detail.Subtotal }))
                .ToArray();
            var weekly = Enumerable.Range(0, 52).Select(offset =>
            {
                var end = DateTime.UtcNow.Date.AddDays(-(51 - offset) * 7);
                var start = end.AddDays(-7);
                return (double)details.Where(item => item.FechaUtc >= start && item.FechaUtc < end)
                    .Sum(item => item.Cantidad);
            }).ToArray();
            return new ProductPlanningData(
                product.Id, product.Sku, product.Nombre, product.StockActual, product.StockMinimo,
                product.LeadTimeDays, product.OrderingCost, product.AnnualHoldingCost,
                product.ServiceLevel, details.Sum(item => item.Cantidad),
                details.Sum(item => item.Subtotal), weekly);
        }).ToArray();
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddAlertsInfrastructure(this IServiceCollection services) =>
        services.AddScoped<IProductStockReader, MongoProductStockReader>();
}
