using StockMind.Inventory.Domain.Entities;
using StockMind.Application.Common;

namespace StockMind.Inventory.Application;

public sealed record RegisterInventoryMovementRequest(
    string ProductoId, MovementType Tipo, int Cantidad, string? Motivo);
public sealed record InventoryMovementResponse(
    string Id, string ProductId, string Type, int Quantity,
    string? Reason, DateTime CreatedAtUtc);

public interface IInventoryRepository
{
    Task<PageData<InventoryMovement>> ListAsync(int skip, int take, CancellationToken cancellationToken = default);
    Task CreateAsync(InventoryMovement movement, CancellationToken cancellationToken = default);
}

public interface IInventoryUseCases
{
    Task<PagedResponse<InventoryMovementResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken cancellationToken = default);
    Task RegisterAsync(RegisterInventoryMovementRequest request, CancellationToken cancellationToken = default);
}

public sealed class InventoryUseCases(IInventoryRepository repository) : IInventoryUseCases
{
    public async Task<PagedResponse<InventoryMovementResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken ct = default)
    {
        var normalized = Pagination.Normalize(page, pageSize);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, ct);
        var items = data.Items.Select(x => new InventoryMovementResponse(
            x.Id, x.ProductoId, x.Tipo.ToString(), x.Cantidad, x.Motivo, x.FechaUtc)).ToArray();
        return Pagination.Create(items, normalized.Page, normalized.PageSize, data.TotalItems);
    }

    public Task RegisterAsync(RegisterInventoryMovementRequest request, CancellationToken ct = default) =>
        repository.CreateAsync(
            InventoryMovement.Create(request.ProductoId, request.Tipo, request.Cantidad, request.Motivo),
            ct);
}


