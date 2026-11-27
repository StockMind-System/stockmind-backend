using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Alerts.Application;
using StockMind.Catalog.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Sales.Domain.Entities;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Purchasing.Domain.Entities;

namespace StockMind.Alerts.Infrastructure.Persistence;

internal sealed class MongoProductStockReader(IMongoDatabase database) : IProductStockReader
{
    public async Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken ct = default)
    {
        var productsTask = database.GetCollection<Product>("productos")
            .Find(product => product.Activo).ToListAsync(ct);
        var now = DateTime.UtcNow;
        var cutoff = now.AddDays(-365);
        var currentWeek = StartOfWeek(now);
        var salesTask = database.GetCollection<Sale>("ventas")
            .Find(sale => sale.FechaUtc >= cutoff && sale.FechaUtc < currentWeek).ToListAsync(ct);
        var purchasesTask = database.GetCollection<Purchase>("compras")
            .Find(purchase => purchase.Status == PurchaseStatus.Approved || purchase.Status == PurchaseStatus.Pending).ToListAsync(ct);
        await Task.WhenAll(productsTask, salesTask, purchasesTask);
        var sales = salesTask.Result;
        var skus = productsTask.Result.Select(product => product.Sku).ToArray();
        var forecasts = await database.GetCollection<Forecast>("predicciones").Aggregate()
            .Match(forecast => skus.Contains(forecast.Sku) && forecast.Status == "valid" && forecast.FechaUtc <= now)
            .SortByDescending(forecast => forecast.FechaUtc)
            .Group(forecast => forecast.Sku, group => group.First())
            .ToListAsync(ct);
        var latestForecasts = forecasts.ToDictionary(forecast => forecast.Sku);
        return productsTask.Result.Select(product =>
        {
            var details = sales
                .SelectMany(sale => sale.Detalles
                    .Where(detail => detail.ProductoId == product.Id)
                    .Select(detail => new { sale.FechaUtc, detail.Cantidad, detail.Subtotal }))
                .ToArray();
            // Exclude the first possibly partial week, and never prepend invented zero weeks.
            var firstWeek = details.Length == 0 ? currentWeek
                : StartOfWeek(details.Min(item => item.FechaUtc)).AddDays(7);
            if (firstWeek < currentWeek.AddDays(-364)) firstWeek = currentWeek.AddDays(-364);
            var weekly = Enumerable.Range(0, Math.Max(0, (currentWeek - firstWeek).Days / 7)).Select(offset =>
            {
                var start = firstWeek.AddDays(offset * 7);
                var end = start.AddDays(7);
                return (double)details.Where(item => item.FechaUtc >= start && item.FechaUtc < end)
                    .Sum(item => item.Cantidad);
            }).ToArray();
            return new ProductPlanningData(
                product.Id, product.Sku, product.Nombre, product.StockActual, product.StockMinimo,
                product.LeadTimeDays, product.OrderingCost, product.AnnualHoldingCost,
                product.ServiceLevel, details.Sum(item => item.Cantidad),
                details.Sum(item => item.Subtotal), weekly,
                latestForecasts.GetValueOrDefault(product.Sku),
                purchasesTask.Result.Where(purchase => purchase.Status == PurchaseStatus.Approved)
                    .SelectMany(purchase => purchase.Details).Where(detail => detail.ProductId == product.Id).Sum(detail => detail.Quantity),
                purchasesTask.Result.Where(purchase => purchase.Status == PurchaseStatus.Pending)
                    .SelectMany(purchase => purchase.Details).Where(detail => detail.ProductId == product.Id).Sum(detail => detail.Quantity));
        }).ToArray();
    }
    private static DateTime StartOfWeek(DateTime value) => value.Date.AddDays(-((7 + (value.DayOfWeek - DayOfWeek.Monday)) % 7));
}

public static class DependencyInjection
{
    public static IServiceCollection AddAlertsInfrastructure(this IServiceCollection services) =>
        services.AddScoped<IProductStockReader, MongoProductStockReader>();
}
