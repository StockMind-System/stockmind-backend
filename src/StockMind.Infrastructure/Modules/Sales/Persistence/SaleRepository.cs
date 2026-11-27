using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Catalog.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Inventory.Domain.Entities;
using StockMind.Sales.Application;
using StockMind.Sales.Domain.Entities;
using StockMind.Application.Common;

namespace StockMind.Sales.Infrastructure.Persistence;

internal sealed class SaleRepository(IMongoDatabase database) : ISaleRepository
{
    private IMongoCollection<Sale> Sales => database.GetCollection<Sale>("ventas");
    private IMongoCollection<Product> Products => database.GetCollection<Product>("productos");
    private IMongoCollection<InventoryMovement> Movements =>
        database.GetCollection<InventoryMovement>("movimientos_inventario");

    public async Task<PageData<Sale>> ListAsync(int skip, int take, CancellationToken ct = default, HistoryFilter? filters = null)
    {
        var filter = Builders<Sale>.Filter.Empty;
        if (filters?.ProductId is { Length: > 0 } productId)
            filter &= Builders<Sale>.Filter.ElemMatch(x => x.Detalles, x => x.ProductoId == productId);
        if (filters?.FromUtc is { } from) filter &= Builders<Sale>.Filter.Gte(x => x.FechaUtc, from);
        if (filters?.UntilUtc is { } until) filter &= Builders<Sale>.Filter.Lt(x => x.FechaUtc, until);
        if (!string.IsNullOrWhiteSpace(filters?.Search))
        {
            var regex = new MongoDB.Bson.BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(filters.Search.Trim()), "i");
            var ids = await Products.Find(Builders<Product>.Filter.Regex(x => x.Nombre, regex) |
                Builders<Product>.Filter.Regex(x => x.Sku, regex)).Project(x => x.Id).ToListAsync(ct);
            filter &= Builders<Sale>.Filter.Regex(x => x.Id, regex) |
                Builders<Sale>.Filter.ElemMatch(x => x.Detalles, x => ids.Contains(x.ProductoId));
        }
        var itemsTask = Sales.Find(filter).SortByDescending(x => x.FechaUtc).Skip(skip).Limit(take).ToListAsync(ct);
        var totalTask = Sales.CountDocumentsAsync(filter, cancellationToken: ct);
        await Task.WhenAll(itemsTask, totalTask);
        return new PageData<Sale>(itemsTask.Result, totalTask.Result);
    }

    public async Task<Sale> CreateAsync(Sale sale, string operationId, string fingerprint, CancellationToken ct = default)
    {
        var receipts = new OperationReceipts(database);
        var replay = await receipts.BeginAsync(operationId, fingerprint, sale.Id, ct);
        if (replay is not null)
            return await Sales.Find(x => x.Id == replay.ResourceId).SingleAsync(ct);
        var reserved = new List<(string ProductId, int Quantity)>();
        var saleInserted = false;
        var writesCompleted = false;

        try
        {
            foreach (var group in sale.Detalles.GroupBy(x => x.ProductoId))
            {
                var quantity = group.Sum(x => x.Cantidad);
                var filter = Builders<Product>.Filter.Eq(x => x.Id, group.Key) &
                             Builders<Product>.Filter.Eq(x => x.Activo, true) &
                             Builders<Product>.Filter.Gte(x => x.StockActual, quantity);
                var product = await Products.FindOneAndUpdateAsync(
                    filter,
                    Builders<Product>.Update.Inc(x => x.StockActual, -quantity),
                    new FindOneAndUpdateOptions<Product> { ReturnDocument = ReturnDocument.Before },
                    ct);
                if (product is null)
                    throw new ArgumentException(
                        $"El producto {group.Key} no existe o no tiene stock suficiente.",
                        nameof(sale));

                foreach (var detail in group)
                    detail.PrecioUnitario = product.Precio;
                reserved.Add((group.Key, quantity));
            }

            await Sales.InsertOneAsync(sale, cancellationToken: ct);
            saleInserted = true;
            var movements = reserved.Select(item => new InventoryMovement
            {
                ProductoId = item.ProductId,
                Tipo = MovementType.Salida,
                Cantidad = item.Quantity,
                Motivo = $"Venta {sale.Id}",
                Status = "Completed",
                FechaUtc = sale.FechaUtc
            });
            await Movements.InsertManyAsync(movements, cancellationToken: ct);
            writesCompleted = true;
            await receipts.CompleteAsync(operationId, ct);
            return sale;
        }
        catch
        {
            // Keep the durable admission record even if compensation fails.
            await receipts.RequireReviewAsync(operationId);
            // Receipt acknowledgement may be lost after all business writes. Never
            // remove the committed sale in that case; reconciliation retains its ID.
            if (writesCompleted) throw;
            if (saleInserted)
                await Sales.DeleteOneAsync(x => x.Id == sale.Id, CancellationToken.None);
            await Movements.DeleteManyAsync(
                x => x.Motivo == $"Venta {sale.Id}",
                CancellationToken.None);
            foreach (var item in reserved)
            {
                await Products.UpdateOneAsync(
                    x => x.Id == item.ProductId,
                    Builders<Product>.Update.Inc(x => x.StockActual, item.Quantity),
                    cancellationToken: CancellationToken.None);
            }
            throw;
        }
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddSalesInfrastructure(this IServiceCollection services) =>
        services.AddScoped<ISaleRepository, SaleRepository>();
}

