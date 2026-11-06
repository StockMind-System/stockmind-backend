using StockMind.Sales.Domain.Entities;
using StockMind.Application.Common;

namespace StockMind.Sales.Application;

public sealed record SaleDetailRequest(string ProductoId, int Cantidad, decimal PrecioUnitario);
public sealed record CreateSaleRequest(IReadOnlyCollection<SaleDetailRequest> Detalles);
public sealed record SaleDetailResponse(string ProductId, int Quantity, decimal UnitPrice, decimal Subtotal);
public sealed record SaleResponse(string Id, DateTime CreatedAtUtc, IReadOnlyCollection<SaleDetailResponse> Details, decimal Total);

public interface ISaleRepository
{
    Task<PageData<Sale>> ListAsync(int skip, int take, CancellationToken cancellationToken = default);
    Task CreateAsync(Sale sale, CancellationToken cancellationToken = default);
}

public interface ISaleUseCases
{
    Task<PagedResponse<SaleResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken cancellationToken = default);
    Task<SaleResponse> CreateAsync(CreateSaleRequest request, CancellationToken cancellationToken = default);
}

public sealed class SaleUseCases(ISaleRepository repository) : ISaleUseCases
{
    public async Task<PagedResponse<SaleResponse>> ListAsync(int page = 1, int pageSize = 10, CancellationToken ct = default)
    {
        var normalized = Pagination.Normalize(page, pageSize);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, ct);
        return Pagination.Create(data.Items.Select(ToResponse).ToArray(), normalized.Page, normalized.PageSize, data.TotalItems);
    }

    public async Task<SaleResponse> CreateAsync(CreateSaleRequest request, CancellationToken ct = default)
    {
        if (request.Detalles is null)
            throw new ArgumentException("Los detalles de la venta son obligatorios.", nameof(request));

        var sale = Sale.Create(request.Detalles.Select(x =>
            SaleDetail.Create(x.ProductoId, x.Cantidad, x.PrecioUnitario)));
        await repository.CreateAsync(sale, ct);
        return ToResponse(sale);
    }

    private static SaleResponse ToResponse(Sale value) => new(
        value.Id, value.FechaUtc,
        value.Detalles.Select(x => new SaleDetailResponse(
            x.ProductoId, x.Cantidad, x.PrecioUnitario, x.Subtotal)).ToArray(),
        value.Total);
}


