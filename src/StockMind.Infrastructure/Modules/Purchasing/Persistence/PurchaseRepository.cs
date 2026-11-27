using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Application.Common;
using StockMind.Catalog.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Inventory.Domain.Entities;
using StockMind.Purchasing.Application;
using StockMind.Purchasing.Domain.Entities;

namespace StockMind.Purchasing.Infrastructure.Persistence;

internal sealed class PurchaseRepository(IMongoDatabase database) : IPurchaseRepository
{
    private IMongoCollection<Purchase> Purchases => database.GetCollection<Purchase>("compras");
    private IMongoCollection<Product> Products => database.GetCollection<Product>("productos");
    private IMongoCollection<InventoryMovement> Movements => database.GetCollection<InventoryMovement>("movimientos_inventario");

    public async Task<PageData<Purchase>> ListAsync(int skip, int take, CancellationToken ct = default, HistoryFilter? filters = null)
    {
        var filter = Builders<Purchase>.Filter.Empty;
        if (filters?.ProductId is { Length: > 0 } productId)
            filter &= Builders<Purchase>.Filter.ElemMatch(x => x.Details, x => x.ProductId == productId);
        if (filters?.FromUtc is { } from) filter &= Builders<Purchase>.Filter.Gte(x => x.CreatedAtUtc, from);
        if (filters?.UntilUtc is { } until) filter &= Builders<Purchase>.Filter.Lt(x => x.CreatedAtUtc, until);
        if (!string.IsNullOrWhiteSpace(filters?.State))
            filter &= Builders<Purchase>.Filter.Eq(x => x.Status, Enum.Parse<PurchaseStatus>(filters.State));
        if (!string.IsNullOrWhiteSpace(filters?.Search))
        {
            var regex = new MongoDB.Bson.BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(filters.Search.Trim()), "i");
            var ids = await Products.Find(Builders<Product>.Filter.Regex(x => x.Nombre, regex) |
                Builders<Product>.Filter.Regex(x => x.Sku, regex)).Project(x => x.Id).ToListAsync(ct);
            filter &= Builders<Purchase>.Filter.Regex(x => x.Supplier, regex) |
                Builders<Purchase>.Filter.Regex(x => x.DocumentNumber, regex) |
                Builders<Purchase>.Filter.ElemMatch(x => x.Details, x => ids.Contains(x.ProductId));
        }
        var itemsTask = Purchases.Find(filter).SortByDescending(item => item.CreatedAtUtc).Skip(skip).Limit(take).ToListAsync(ct);
        var totalTask = Purchases.CountDocumentsAsync(filter, cancellationToken: ct);
        await Task.WhenAll(itemsTask, totalTask);
        return new PageData<Purchase>(itemsTask.Result, totalTask.Result);
    }

    public Task<Purchase?> GetAsync(string id, CancellationToken ct = default) =>
        Purchases.Find(item => item.Id == id).FirstOrDefaultAsync(ct)!;

    public async Task<bool> TryCreateAsync(Purchase purchase, CancellationToken ct = default)
    {
        try
        {
            await Purchases.InsertOneAsync(purchase, cancellationToken: ct);
            return true;
        }
        catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    public async Task<bool> ChangeStatusAsync(
        string id, PurchaseStatus expected, PurchaseStatus next, string actor,
        string? reason, CancellationToken ct = default)
    {
        var result = await Purchases.UpdateOneAsync(
            item => item.Id == id && item.Status == expected,
            Builders<Purchase>.Update
                .Set(item => item.Status, next)
                .Set(item => item.ReviewedBy, actor)
                .Set(item => item.ReviewedAtUtc, DateTime.UtcNow)
                .Set(item => item.ReviewReason, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()),
            cancellationToken: ct);
        return result.ModifiedCount == 1;
    }

    public async Task<bool> ReceiveAsync(Purchase purchase, string actor, CancellationToken ct = default)
    {
        var reserved = new List<(string ProductId, int Quantity)>();
        var movementIds = new List<string>();
        try
        {
            foreach (var detail in purchase.Details)
            {
                var productUpdate = await Products.UpdateOneAsync(
                    product => product.Id == detail.ProductId && product.Activo,
                    Builders<Product>.Update.Inc(product => product.StockActual, detail.Quantity),
                    cancellationToken: ct);
                if (productUpdate.ModifiedCount != 1)
                    throw new ArgumentException($"El producto {detail.ProductId} no existe o esta inactivo.");
                reserved.Add((detail.ProductId, detail.Quantity));
                var movement = new InventoryMovement
                {
                    ProductoId = detail.ProductId,
                    Tipo = MovementType.Entrada,
                    Cantidad = detail.Quantity,
                    Motivo = $"Recepcion de compra {purchase.DocumentNumber}",
                    Status = "Completed",
                    FechaUtc = DateTime.UtcNow
                };
                await Movements.InsertOneAsync(movement, cancellationToken: ct);
                movementIds.Add(movement.Id);
            }
            var statusUpdate = await Purchases.UpdateOneAsync(
                item => item.Id == purchase.Id && item.Status == PurchaseStatus.Approved,
                Builders<Purchase>.Update
                    .Set(item => item.Status, PurchaseStatus.Received)
                    .Set(item => item.ReceivedBy, actor)
                    .Set(item => item.ReceivedAtUtc, DateTime.UtcNow),
                cancellationToken: ct);
            if (statusUpdate.ModifiedCount != 1)
                throw new InvalidOperationException("La compra cambio de estado durante la recepcion.");
            return true;
        }
        catch
        {
            if (movementIds.Count > 0)
                await Movements.DeleteManyAsync(item => movementIds.Contains(item.Id), CancellationToken.None);
            foreach (var item in reserved)
                await Products.UpdateOneAsync(
                    product => product.Id == item.ProductId,
                    Builders<Product>.Update.Inc(product => product.StockActual, -item.Quantity),
                    cancellationToken: CancellationToken.None);
            throw;
        }
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddPurchasingInfrastructure(this IServiceCollection services) =>
        services.AddScoped<IPurchaseRepository, PurchaseRepository>();
}
