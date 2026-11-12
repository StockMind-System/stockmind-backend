using MongoDB.Driver;
using StockMind.SharedKernel.Exceptions;

namespace StockMind.Infrastructure.Persistence;

// Durable admission control on standalone MongoDB as well as replica sets.
// An interrupted operation is never automatically admitted a second time.
internal sealed class OperationReceipt
{
    public string Id { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public string ResourceId { get; set; } = string.Empty;
    public string Status { get; set; } = "Processing";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
}

internal sealed class OperationReceipts(IMongoDatabase database)
{
    private IMongoCollection<OperationReceipt> Collection =>
        database.GetCollection<OperationReceipt>("operaciones_idempotentes");

    public async Task<OperationReceipt?> BeginAsync(string id, string fingerprint, string resourceId, CancellationToken ct)
    {
        try
        {
            await Collection.InsertOneAsync(new OperationReceipt
            {
                Id = id, Fingerprint = fingerprint, ResourceId = resourceId
            }, cancellationToken: ct);
            return null;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var existing = await Collection.Find(x => x.Id == id).SingleAsync(ct);
            if (existing.Fingerprint != fingerprint)
                throw new ConflictException("La clave de idempotencia ya fue usada con otros datos.");
            if (existing.Status != "Completed")
                throw new ConflictException("La operacion esta en proceso o requiere conciliacion. Conserve la misma clave y no registre otra operacion.");
            return existing;
        }
    }

    public Task CompleteAsync(string id, CancellationToken ct) => Collection.UpdateOneAsync(
        x => x.Id == id && x.Status == "Processing",
        Builders<OperationReceipt>.Update.Set(x => x.Status, "Completed")
            .Set(x => x.CompletedAtUtc, DateTime.UtcNow), cancellationToken: ct);

    public Task RequireReviewAsync(string id) => Collection.UpdateOneAsync(
        x => x.Id == id && x.Status == "Processing",
        Builders<OperationReceipt>.Update.Set(x => x.Status, "NeedsReview"), cancellationToken: CancellationToken.None);
}
