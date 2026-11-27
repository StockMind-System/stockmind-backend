namespace StockMind.Inventory.Domain.Entities;

public enum MovementType { Entrada, Salida, Ajuste }

public sealed class InventoryMovement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProductoId { get; set; } = string.Empty;
    public MovementType Tipo { get; set; }
    public int Cantidad { get; set; }
    public string? Motivo { get; set; }
    public DateTime FechaUtc { get; set; } = DateTime.UtcNow;
    public string? CreatedBy { get; set; }
    public int? PreviousStock { get; set; }
    public int? NewStock { get; set; }
    // A historical document without this field has no recorded confirmation.
    // New operations explicitly set their status; deserialization must not invent it.
    public string Status { get; set; } = "Legacy";

    public static InventoryMovement Create(
        string productoId, MovementType tipo, int cantidad, string? motivo)
    {
        if (string.IsNullOrWhiteSpace(productoId))
            throw new ArgumentException("El producto es obligatorio.", nameof(productoId));
        if (!Enum.IsDefined(tipo))
            throw new ArgumentOutOfRangeException(nameof(tipo), "El tipo de movimiento no es valido.");
        if (tipo == MovementType.Ajuste ? cantidad < 0 : cantidad <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(cantidad),
                tipo == MovementType.Ajuste
                    ? "El nuevo saldo no puede ser negativo."
                    : "La cantidad debe ser mayor que cero.");
        if (tipo == MovementType.Ajuste && string.IsNullOrWhiteSpace(motivo))
            throw new ArgumentException("El motivo del ajuste es obligatorio.", nameof(motivo));

        return new InventoryMovement
        {
            ProductoId = productoId.Trim(),
            Tipo = tipo,
            Cantidad = cantidad,
            Motivo = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim(),
            Status = "Completed"
        };
    }
}

