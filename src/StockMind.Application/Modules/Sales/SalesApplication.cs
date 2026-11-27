using StockMind.Sales.Domain.Entities;
using StockMind.Application.Common;

namespace StockMind.Sales.Application;

public sealed record SaleDetailRequest(string ProductoId, int Cantidad, decimal PrecioUnitario);
public sealed record CreateSaleRequest(IReadOnlyCollection<SaleDetailRequest> Detalles);
public sealed record SaleDetailResponse(string ProductId, int Quantity, decimal UnitPrice, decimal Subtotal);
public sealed record SaleResponse(string Id, DateTime CreatedAtUtc, IReadOnlyCollection<SaleDetailResponse> Details, decimal Total);

public interface ISaleRepository
{
    Task<PageData<Sale>> ListAsync(int skip, int take, CancellationToken cancellationToken = default, HistoryFilter? filters = null);
    Task<Sale> CreateAsync(Sale sale, string operationId, string fingerprint, CancellationToken cancellationToken = default);
}

public interface ISaleUseCases
{
    Task<PagedResponse<SaleResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken cancellationToken = default, HistoryFilter? filters = null);
    Task<SaleResponse> CreateAsync(CreateSaleRequest request, string actor, string? idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed class SaleUseCases(ISaleRepository repository) : ISaleUseCases
{
    public async Task<PagedResponse<SaleResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken ct = default, HistoryFilter? filters = null)
    {
        filters?.Validate();
        var normalized = Pagination.Normalize(page, pageSize);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, ct, filters);
        return Pagination.Create(data.Items.Select(ToResponse).ToArray(), normalized.Page, normalized.PageSize, data.TotalItems) with { AppliedFilters = filters };
    }

    public async Task<SaleResponse> CreateAsync(CreateSaleRequest request, string actor, string? idempotencyKey, CancellationToken ct = default)
    {
        var operationId = OperationIdentity.Create("sale", actor, idempotencyKey);
        if (request.Detalles is null)
            throw new ArgumentException("Los detalles de la venta son obligatorios.", nameof(request));

        var sale = Sale.Create(request.Detalles.Select(x =>
            SaleDetail.Create(x.ProductoId, x.Cantidad, x.PrecioUnitario)));
        var fingerprint = OperationIdentity.Hash(System.Text.Json.JsonSerializer.Serialize(sale.Detalles));
        return ToResponse(await repository.CreateAsync(sale, operationId, fingerprint, ct));
    }

    private static SaleResponse ToResponse(Sale value) => new(
        // The public timestamp uses the same millisecond precision before and
        // after persistence, so replay returns the identical JSON response.
        value.Id, value.FechaUtc.AddTicks(-(value.FechaUtc.Ticks % TimeSpan.TicksPerMillisecond)),
        value.Detalles.Select(x => new SaleDetailResponse(
            x.ProductoId, x.Cantidad, x.PrecioUnitario, x.Subtotal)).ToArray(),
        value.Total);
}


