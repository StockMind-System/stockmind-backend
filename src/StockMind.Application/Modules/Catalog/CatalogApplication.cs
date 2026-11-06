using StockMind.Catalog.Domain.Entities;
using StockMind.Application.Common;
using StockMind.SharedKernel.Exceptions;

namespace StockMind.Catalog.Application;

public sealed record ProductDto(
    string Id, string Sku, string Nombre, string? CategoriaId,
    decimal Precio, int StockActual, int StockMinimo, bool Activo,
    int LeadTimeDays, decimal? OrderingCost, decimal? AnnualHoldingCost,
    double ServiceLevel);

public sealed record SaveProductRequest(
    string? Sku, string Nombre, string? CategoriaId,
    decimal Precio, int StockActual, int StockMinimo,
    int LeadTimeDays = 7, decimal? OrderingCost = null,
    decimal? AnnualHoldingCost = null, double ServiceLevel = 0.95);

public interface IProductRepository
{
    Task<PageData<Product>> ListAsync(int skip, int take, string? search, CancellationToken cancellationToken = default);
    Task<Product?> GetAsync(string id, CancellationToken cancellationToken = default);
    Task<bool> TryCreateAsync(Product product, CancellationToken cancellationToken = default);
    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
}

public interface IProductUseCases
{
    Task<PagedResponse<ProductDto>> ListAsync(int page = 1, int pageSize = 10, string? search = null, CancellationToken cancellationToken = default);
    Task<ProductDto?> GetAsync(string id, CancellationToken cancellationToken = default);
    Task<ProductDto> CreateAsync(SaveProductRequest request, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
}

public sealed class ProductUseCases(IProductRepository repository) : IProductUseCases
{
    public async Task<PagedResponse<ProductDto>> ListAsync(int page = 1, int pageSize = 10, string? search = null, CancellationToken ct = default)
    {
        var normalized = Pagination.Normalize(page, pageSize, search);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, normalized.Search, ct);
        return Pagination.Create(data.Items.Select(ToDto).ToArray(), normalized.Page, normalized.PageSize, data.TotalItems);
    }

    public async Task<ProductDto?> GetAsync(string id, CancellationToken ct = default) =>
        await repository.GetAsync(id, ct) is { } product ? ToDto(product) : null;

    public async Task<ProductDto> CreateAsync(SaveProductRequest request, CancellationToken ct = default)
    {
        const int maximumAttempts = 20;
        for (var attempt = 0; attempt < maximumAttempts; attempt++)
        {
            var sku = attempt == 0
                ? ProductSku.UseSuggestedOrGenerate(request.Sku, request.Nombre, request.CategoriaId)
                : ProductSku.Generate(request.Nombre, request.CategoriaId);
            var product = Product.Create(
                sku,
                request.Nombre,
                request.CategoriaId,
                request.Precio,
                request.StockActual,
                request.StockMinimo,
                request.LeadTimeDays,
                request.OrderingCost,
                request.AnnualHoldingCost,
                request.ServiceLevel);
            if (await repository.TryCreateAsync(product, ct))
                return ToDto(product);
        }

        throw new ConflictException("No se pudo generar un SKU unico. Intenta guardar el producto nuevamente.");
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        if (await repository.GetAsync(id, ct) is null) return false;
        await repository.DeleteAsync(id, ct);
        return true;
    }

    private static ProductDto ToDto(Product value) => new(
        value.Id, value.Sku, value.Nombre, value.CategoriaId,
        value.Precio, value.StockActual, value.StockMinimo, value.Activo,
        value.LeadTimeDays, value.OrderingCost, value.AnnualHoldingCost,
        value.ServiceLevel);
}


