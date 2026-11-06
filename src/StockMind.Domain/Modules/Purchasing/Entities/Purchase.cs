namespace StockMind.Purchasing.Domain.Entities;

public enum PurchaseStatus { Pending, Approved, Rejected, Received }

public sealed class Purchase
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Supplier { get; set; } = string.Empty;
    public string DocumentNumber { get; set; } = string.Empty;
    public PurchaseStatus Status { get; set; } = PurchaseStatus.Pending;
    public List<PurchaseDetail> Details { get; set; } = [];
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? ReviewReason { get; set; }
    public string? ReceivedBy { get; set; }
    public DateTime? ReceivedAtUtc { get; set; }
    public decimal Total => Details.Sum(detail => detail.Subtotal);

    public static Purchase Create(
        string supplier, string documentNumber, IEnumerable<PurchaseDetail> details, string createdBy)
    {
        var materialized = details?.ToList() ?? throw new ArgumentNullException(nameof(details));
        if (string.IsNullOrWhiteSpace(supplier))
            throw new ArgumentException("El proveedor es obligatorio.", nameof(supplier));
        if (string.IsNullOrWhiteSpace(documentNumber))
            throw new ArgumentException("El numero de documento es obligatorio.", nameof(documentNumber));
        if (string.IsNullOrWhiteSpace(createdBy))
            throw new ArgumentException("El responsable es obligatorio.", nameof(createdBy));
        if (materialized.Count == 0)
            throw new ArgumentException("La compra debe incluir al menos un producto.", nameof(details));
        return new Purchase
        {
            Supplier = supplier.Trim(),
            DocumentNumber = documentNumber.Trim().ToUpperInvariant(),
            Details = materialized,
            CreatedBy = createdBy.Trim()
        };
    }
}

public sealed class PurchaseDetail
{
    public string ProductId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal Subtotal => Quantity * UnitCost;

    public static PurchaseDetail Create(string productId, int quantity, decimal unitCost)
    {
        if (string.IsNullOrWhiteSpace(productId))
            throw new ArgumentException("El producto es obligatorio.", nameof(productId));
        if (quantity <= 0)
            throw new ArgumentOutOfRangeException(nameof(quantity), "La cantidad debe ser mayor que cero.");
        if (unitCost < 0)
            throw new ArgumentOutOfRangeException(nameof(unitCost), "El costo unitario no puede ser negativo.");
        return new PurchaseDetail { ProductId = productId.Trim(), Quantity = quantity, UnitCost = unitCost };
    }
}
