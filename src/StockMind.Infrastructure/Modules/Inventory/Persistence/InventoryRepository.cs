using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Catalog.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Inventory.Application;
using StockMind.Inventory.Domain.Entities;
using StockMind.Application.Common;
using StockMind.SharedKernel.Exceptions;

namespace StockMind.Inventory.Infrastructure.Persistence;

internal sealed class InventoryRepository(IMongoDatabase database) : IInventoryRepository
{
    private IMongoCollection<InventoryMovement> Movements =>
        database.GetCollection<InventoryMovement>("movimientos_inventario");
    private IMongoCollection<Product> Products => database.GetCollection<Product>("productos");

    public async Task<PageData<InventoryMovement>> ListAsync(int skip, int take, CancellationToken ct = default)
    {
        var filter = Builders<InventoryMovement>.Filter.Empty;
        var itemsTask = Movements.Find(filter).SortByDescending(x => x.FechaUtc).Skip(skip).Limit(take).ToListAsync(ct);
        var totalTask = Movements.CountDocumentsAsync(filter, cancellationToken: ct);
        await Task.WhenAll(itemsTask, totalTask);
        return new PageData<InventoryMovement>(itemsTask.Result, totalTask.Result);
    }
    public async Task CreateAsync(InventoryMovement movement, string operationId, string fingerprint, CancellationToken ct = default)
    {
        var receipts = new OperationReceipts(database);
        if (await receipts.BeginAsync(operationId, fingerprint, movement.Id, ct) is not null)
            return;
        try
        {
            var previous = await Products.Find(x => x.Id == movement.ProductoId && x.Activo).FirstOrDefaultAsync(ct)
                ?? throw new ArgumentException("El producto no existe o esta inactivo.");
            movement.PreviousStock = previous.StockActual;
            movement.NewStock = movement.Tipo switch
            {
                MovementType.Entrada => checked(previous.StockActual + movement.Cantidad),
                MovementType.Salida => checked(previous.StockActual - movement.Cantidad),
                MovementType.Ajuste => movement.Cantidad,
                _ => throw new ArgumentOutOfRangeException(nameof(movement))
            };
            if (movement.NewStock < 0)
                throw new ArgumentException("El producto no tiene stock suficiente.");
            // Persist the complete audit intent BEFORE changing stock. Do not erase
            // this record or speculate a rollback after an ambiguous network error.
            movement.Status = "Processing";
            await Movements.InsertOneAsync(movement, cancellationToken: ct);
            var result = await Products.UpdateOneAsync(
                x => x.Id == previous.Id && x.Activo && x.StockActual == previous.StockActual,
                Builders<Product>.Update.Set(x => x.StockActual, movement.NewStock.Value), cancellationToken: ct);
            if (result.MatchedCount != 1)
            {
                await Movements.UpdateOneAsync(x => x.Id == movement.Id,
                    Builders<InventoryMovement>.Update.Set(x => x.Status, "Rejected"), cancellationToken: ct);
                throw new ConflictException("El saldo cambio durante el registro. Actualice el inventario y revise el conteo.");
            }
            await Movements.UpdateOneAsync(x => x.Id == movement.Id,
                Builders<InventoryMovement>.Update.Set(x => x.Status, "Completed"), cancellationToken: ct);
            await receipts.CompleteAsync(operationId, ct);
        }
        catch
        {
            await receipts.RequireReviewAsync(operationId);
            throw;
        }
    }
}

public static class DependencyInjection
{
    public static IServiceCollection AddInventoryInfrastructure(this IServiceCollection services) =>
        services.AddScoped<IInventoryRepository, InventoryRepository>();
}

