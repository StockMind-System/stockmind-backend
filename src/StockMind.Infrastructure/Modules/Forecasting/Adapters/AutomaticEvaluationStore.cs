using MongoDB.Bson;
using MongoDB.Driver;
using StockMind.Catalog.Domain.Entities;
using StockMind.Forecasting.Application;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Sales.Domain.Entities;

namespace StockMind.Forecasting.Infrastructure.Adapters;

internal sealed class AutomaticEvaluationStore(IMongoDatabase database) : IAutomaticEvaluationStore
{
    private IMongoCollection<ModelEvaluation> Evaluations => database.GetCollection<ModelEvaluation>("evaluaciones_modelo");

    public async Task<IReadOnlyList<AutomaticEvaluationInput>> ReadBatchAsync(DateTime closedBeforeUtc, int skip, int take, CancellationToken ct)
    {
        var products = await database.GetCollection<Product>("productos").Find(product => product.Activo)
            .SortBy(product => product.Id).Skip(skip).Limit(take).ToListAsync(ct);
        var metadata = await database.GetCollection<BsonDocument>("metadata_sistema")
            .Find(Builders<BsonDocument>.Filter.Eq("_id", "synthetic-seed")).FirstOrDefaultAsync(ct);
        var origin = metadata?.GetValue("isSynthetic", false).ToBoolean() == true
            ? "system_with_demo_data" : "registered_sales";
        var start = closedBeforeUtc.AddDays(-7 * 52);
        var inputs = new List<AutomaticEvaluationInput>();
        foreach (var product in products)
        {
            var sales = await database.GetCollection<Sale>("ventas")
                .Find(sale => sale.FechaUtc >= start && sale.FechaUtc < closedBeforeUtc &&
                    sale.Detalles.Any(detail => detail.ProductoId == product.Id)).ToListAsync(ct);
            var weeks = Array.Empty<WeeklyDemandInput>();
            if (sales.Count > 0)
            {
                // The first recorded week can be partial. Do not invent history
                // before recording began, or use that partial week for testing.
                var firstSale = sales.Min(sale => sale.FechaUtc).Date;
                var firstMonday = firstSale.AddDays(-((7 + (firstSale.DayOfWeek - DayOfWeek.Monday)) % 7)).AddDays(7);
                var totals = sales.GroupBy(sale => sale.FechaUtc.Date.AddDays(
                        -((7 + (sale.FechaUtc.DayOfWeek - DayOfWeek.Monday)) % 7)))
                    .ToDictionary(group => group.Key, group => group.Sum(sale => sale.Detalles
                        .Where(detail => detail.ProductoId == product.Id).Sum(detail => (double)detail.Cantidad)));
                weeks = Enumerable.Range(0, Math.Max(0, (closedBeforeUtc - firstMonday).Days / 7))
                    .Select(index => firstMonday.AddDays(index * 7))
                    .Select(week => new WeeklyDemandInput(DateOnly.FromDateTime(week), totals.GetValueOrDefault(week))).ToArray();
            }
            inputs.Add(new(product.Sku, product.Nombre, origin, weeks));
        }
        return inputs;
    }

    public async Task<IReadOnlyList<Forecast>> ReadForecastBatchAsync(string sku, DateOnly since, DateOnly before, int skip, int take, CancellationToken ct) =>
        await database.GetCollection<Forecast>("predicciones")
            .Find(forecast => forecast.Sku == sku && forecast.Status == "valid" &&
                forecast.CutoffDate >= since.AddDays(-7) && forecast.CutoffDate < before)
            .SortBy(forecast => forecast.FechaUtc).ThenBy(forecast => forecast.Id).Skip(skip).Limit(take).ToListAsync(ct);

    public Task<bool> ExistsAsync(string id, CancellationToken ct) => Evaluations.Find(value => value.Id == id).AnyAsync(ct);

    public async Task<bool> TryInsertAsync(ModelEvaluation evaluation, CancellationToken ct)
    {
        try { await Evaluations.InsertOneAsync(evaluation, cancellationToken: ct); return true; }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey) { return false; }
    }
}
