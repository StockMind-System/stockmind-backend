using StockMind.Inventory.Domain.Entities;
using StockMind.Application.Common;

namespace StockMind.Inventory.Application;

public sealed record RegisterInventoryMovementRequest(
    string ProductoId, MovementType Tipo, int Cantidad, string? Motivo);
public sealed record InventoryMovementResponse(
    string Id, string ProductId, string Type, int Quantity,
    string? Reason, DateTime CreatedAtUtc, string? CreatedBy, int? PreviousStock, int? NewStock, string Status);

public interface IInventoryRepository
{
    Task<PageData<InventoryMovement>> ListAsync(int skip, int take, CancellationToken cancellationToken = default, HistoryFilter? filters = null);
    Task CreateAsync(InventoryMovement movement, string operationId, string fingerprint, CancellationToken cancellationToken = default);
}

public interface IInventoryUseCases
{
    Task<PagedResponse<InventoryMovementResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken cancellationToken = default, HistoryFilter? filters = null);
    Task RegisterAsync(RegisterInventoryMovementRequest request, string actor, string? idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed class InventoryUseCases(IInventoryRepository repository) : IInventoryUseCases
{
    public async Task<PagedResponse<InventoryMovementResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken ct = default, HistoryFilter? filters = null)
    {
        filters?.Validate("Entrada", "Salida", "Ajuste");
        var normalized = Pagination.Normalize(page, pageSize);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, ct, filters);
        var items = data.Items.Select(x => new InventoryMovementResponse(
            x.Id, x.ProductoId, x.Tipo.ToString(), x.Cantidad, x.Motivo, x.FechaUtc,
            x.CreatedBy, x.PreviousStock, x.NewStock, x.Status)).ToArray();
        return Pagination.Create(items, normalized.Page, normalized.PageSize, data.TotalItems) with { AppliedFilters = filters };
    }

    public Task RegisterAsync(RegisterInventoryMovementRequest request, string actor, string? idempotencyKey, CancellationToken ct = default)
    {
        var operationId = OperationIdentity.Create("inventory", actor, idempotencyKey);
        var movement = InventoryMovement.Create(request.ProductoId, request.Tipo, request.Cantidad, request.Motivo);
        movement.CreatedBy = actor;
        var fingerprint = OperationIdentity.Hash(System.Text.Json.JsonSerializer.Serialize(new
        {
            movement.ProductoId, movement.Tipo, movement.Cantidad, movement.Motivo
        }));
        return repository.CreateAsync(movement, operationId, fingerprint, ct);
    }
}


