using MongoDB.Driver;
using StockMind.Application.Common;
using StockMind.Reporting.Application;
using StockMind.Reporting.Domain;

namespace StockMind.Reporting.Infrastructure.Persistence;

internal sealed class MongoOperationalMeasurementStore(IMongoDatabase database) : IOperationalMeasurementStore
{
    private IMongoCollection<OperationalMeasurement> Collection => database.GetCollection<OperationalMeasurement>("mediciones_operativas");

    public Task<OperationalMeasurement?> FindAsync(string id, CancellationToken ct = default) =>
        Collection.Find(value => value.Id == id).FirstOrDefaultAsync(ct)!;

    public async Task<bool> TryInsertAsync(OperationalMeasurement value, CancellationToken ct = default)
    {
        try { await Collection.InsertOneAsync(value, cancellationToken: ct); return true; }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey) { return false; }
    }

    public async Task<PageData<OperationalMeasurement>> ListAsync(string? study, string? scope, bool? synthetic, int skip, int take, CancellationToken ct = default)
    {
        var filter = Builders<OperationalMeasurement>.Filter.Empty;
        if (!string.IsNullOrWhiteSpace(study)) filter &= Builders<OperationalMeasurement>.Filter.Eq(value => value.Study, study);
        if (!string.IsNullOrWhiteSpace(scope)) filter &= Builders<OperationalMeasurement>.Filter.Eq(value => value.Scope, scope);
        if (synthetic.HasValue) filter &= Builders<OperationalMeasurement>.Filter.Eq(value => value.Synthetic, synthetic.Value);
        var items = await Collection.Find(filter).SortByDescending(value => value.PeriodEndUtc).ThenByDescending(value => value.CreatedAtUtc)
            .Skip(skip).Limit(take).ToListAsync(ct);
        var count = await Collection.CountDocumentsAsync(filter, cancellationToken: ct);
        return new PageData<OperationalMeasurement>(items, count);
    }
}
