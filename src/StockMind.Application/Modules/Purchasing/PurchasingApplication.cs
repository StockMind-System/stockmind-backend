using StockMind.Application.Common;
using StockMind.Purchasing.Domain.Entities;
using StockMind.SharedKernel.Exceptions;

namespace StockMind.Purchasing.Application;

public sealed record PurchaseDetailRequest(string ProductId, int Quantity, decimal UnitCost);
public sealed record CreatePurchaseRequest(
    string Supplier, string DocumentNumber, IReadOnlyCollection<PurchaseDetailRequest> Details);
public sealed record ReviewPurchaseRequest(string? Reason);
public sealed record PurchaseDetailResponse(
    string ProductId, int Quantity, decimal UnitCost, decimal Subtotal);
public sealed record PurchaseResponse(
    string Id, string Supplier, string DocumentNumber, string Status,
    IReadOnlyCollection<PurchaseDetailResponse> Details, decimal Total,
    string CreatedBy, DateTime CreatedAtUtc, string? ReviewedBy,
    DateTime? ReviewedAtUtc, string? ReviewReason, string? ReceivedBy,
    DateTime? ReceivedAtUtc);

public interface IPurchaseRepository
{
    Task<PageData<Purchase>> ListAsync(int skip, int take, CancellationToken cancellationToken = default, HistoryFilter? filters = null);
    Task<Purchase?> GetAsync(string id, CancellationToken cancellationToken = default);
    Task<bool> TryCreateAsync(Purchase purchase, CancellationToken cancellationToken = default);
    Task<bool> ChangeStatusAsync(
        string id, PurchaseStatus expected, PurchaseStatus next, string actor,
        string? reason, CancellationToken cancellationToken = default);
    Task<bool> ReceiveAsync(Purchase purchase, string actor, CancellationToken cancellationToken = default);
}

public interface IPurchaseUseCases
{
    Task<PagedResponse<PurchaseResponse>> ListAsync(int page, int pageSize, CancellationToken cancellationToken = default, HistoryFilter? filters = null);
    Task<PurchaseResponse> CreateAsync(CreatePurchaseRequest request, string actor, CancellationToken cancellationToken = default);
    Task<PurchaseResponse> ApproveAsync(string id, string actor, string? reason, CancellationToken cancellationToken = default);
    Task<PurchaseResponse> RejectAsync(string id, string actor, string? reason, CancellationToken cancellationToken = default);
    Task<PurchaseResponse> ReceiveAsync(string id, string actor, CancellationToken cancellationToken = default);
}

public sealed class PurchaseUseCases(IPurchaseRepository repository) : IPurchaseUseCases
{
    public async Task<PagedResponse<PurchaseResponse>> ListAsync(int page, int pageSize, CancellationToken ct = default, HistoryFilter? filters = null)
    {
        filters?.Validate("Pending", "Approved", "Rejected", "Received");
        var normalized = Pagination.Normalize(page, pageSize);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, ct, filters);
        return Pagination.Create(data.Items.Select(ToResponse).ToArray(), normalized.Page, normalized.PageSize, data.TotalItems) with { AppliedFilters = filters };
    }

    public async Task<PurchaseResponse> CreateAsync(CreatePurchaseRequest request, string actor, CancellationToken ct = default)
    {
        if (request.Details is null)
            throw new ArgumentException("Los detalles son obligatorios.", nameof(request));
        var purchase = Purchase.Create(
            request.Supplier, request.DocumentNumber,
            request.Details.Select(item => PurchaseDetail.Create(item.ProductId, item.Quantity, item.UnitCost)),
            actor);
        if (!await repository.TryCreateAsync(purchase, ct))
            throw new ConflictException("Ya existe una compra con el mismo numero de documento.");
        return ToResponse(purchase);
    }

    public Task<PurchaseResponse> ApproveAsync(string id, string actor, string? reason, CancellationToken ct = default) =>
        ChangeStatusAsync(id, PurchaseStatus.Pending, PurchaseStatus.Approved, actor, reason, ct);

    public Task<PurchaseResponse> RejectAsync(string id, string actor, string? reason, CancellationToken ct = default) =>
        ChangeStatusAsync(id, PurchaseStatus.Pending, PurchaseStatus.Rejected, actor, reason, ct);

    public async Task<PurchaseResponse> ReceiveAsync(string id, string actor, CancellationToken ct = default)
    {
        var purchase = await repository.GetAsync(id, ct) ?? throw new NotFoundException("Compra no encontrada.");
        if (purchase.Status != PurchaseStatus.Approved)
            throw new ConflictException("Solo una compra aprobada puede recibirse.");
        if (!await repository.ReceiveAsync(purchase, actor, ct))
            throw new ConflictException("La compra ya fue recibida o cambio de estado.");
        return ToResponse((await repository.GetAsync(id, ct))!);
    }

    private async Task<PurchaseResponse> ChangeStatusAsync(
        string id, PurchaseStatus expected, PurchaseStatus next, string actor,
        string? reason, CancellationToken ct)
    {
        if (await repository.GetAsync(id, ct) is null)
            throw new NotFoundException("Compra no encontrada.");
        if (!await repository.ChangeStatusAsync(id, expected, next, actor, reason, ct))
            throw new ConflictException("La compra cambio de estado y no admite esta operacion.");
        return ToResponse((await repository.GetAsync(id, ct))!);
    }

    private static PurchaseResponse ToResponse(Purchase value) => new(
        value.Id, value.Supplier, value.DocumentNumber, value.Status.ToString(),
        value.Details.Select(item => new PurchaseDetailResponse(
            item.ProductId, item.Quantity, item.UnitCost, item.Subtotal)).ToArray(),
        value.Total, value.CreatedBy, value.CreatedAtUtc, value.ReviewedBy,
        value.ReviewedAtUtc, value.ReviewReason, value.ReceivedBy, value.ReceivedAtUtc);
}
