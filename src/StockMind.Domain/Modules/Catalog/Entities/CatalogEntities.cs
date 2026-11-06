using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace StockMind.Catalog.Domain.Entities;

public static class ProductSku
{
    public static string UseSuggestedOrGenerate(string? suggestedSku, string productName, string? categoryId)
    {
        var expectedPrefix = $"{CategoryPrefix(categoryId)}-{CreatePrefix(productName, 3, "PRO")}-";
        var candidate = suggestedSku?.Trim().ToUpperInvariant() ?? string.Empty;
        var suffix = candidate.StartsWith(expectedPrefix, StringComparison.Ordinal)
            ? candidate[expectedPrefix.Length..]
            : string.Empty;
        return suffix.Length == 3 && suffix.All(char.IsDigit)
            ? candidate
            : Generate(productName, categoryId);
    }

    public static string Generate(string productName, string? categoryId)
    {
        var categoryPrefix = CategoryPrefix(categoryId);
        var productPrefix = CreatePrefix(productName, 3, "PRO");
        var randomNumber = RandomNumberGenerator.GetInt32(100, 1000);
        return $"{categoryPrefix}-{productPrefix}-{randomNumber:D3}";
    }

    private static string CategoryPrefix(string? categoryId)
    {
        var categoryName = categoryId?.StartsWith("cat-", StringComparison.OrdinalIgnoreCase) == true
            ? categoryId[4..]
            : categoryId;
        return CreatePrefix(categoryName, 2, "PR");
    }

    private static string CreatePrefix(string? value, int length, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var prefix = new string(value
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .Take(length)
            .ToArray());
        return prefix.Length == 0 ? fallback : prefix.PadRight(length, 'X');
    }
}

public sealed class Product
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Sku { get; set; } = string.Empty;
    public string Nombre { get; set; } = string.Empty;
    public string? CategoriaId { get; set; }
    public decimal Precio { get; set; }
    public int StockActual { get; set; }
    public int StockMinimo { get; set; }
    public int LeadTimeDays { get; set; } = 7;
    public decimal? OrderingCost { get; set; }
    public decimal? AnnualHoldingCost { get; set; }
    public double ServiceLevel { get; set; } = 0.95;
    public bool Activo { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }

    public static Product Create(
        string sku, string nombre, string? categoriaId,
        decimal precio, int stockActual, int stockMinimo,
        int leadTimeDays = 7, decimal? orderingCost = null,
        decimal? annualHoldingCost = null, double serviceLevel = 0.95)
    {
        if (string.IsNullOrWhiteSpace(sku))
            throw new ArgumentException("El SKU es obligatorio.", nameof(sku));
        if (string.IsNullOrWhiteSpace(nombre))
            throw new ArgumentException("El nombre es obligatorio.", nameof(nombre));
        if (precio < 0)
            throw new ArgumentOutOfRangeException(nameof(precio), "El precio no puede ser negativo.");
        if (stockActual < 0)
            throw new ArgumentOutOfRangeException(nameof(stockActual), "El stock actual no puede ser negativo.");
        if (stockMinimo < 1)
            throw new ArgumentOutOfRangeException(nameof(stockMinimo), "El stock minimo debe ser al menos 1.");
        if (leadTimeDays < 1)
            throw new ArgumentOutOfRangeException(nameof(leadTimeDays), "El plazo de reposicion debe ser al menos un dia.");
        if (orderingCost is < 0)
            throw new ArgumentOutOfRangeException(nameof(orderingCost), "El costo por pedido no puede ser negativo.");
        if (annualHoldingCost is < 0)
            throw new ArgumentOutOfRangeException(nameof(annualHoldingCost), "El costo anual de mantener inventario no puede ser negativo.");
        if (serviceLevel is <= 0 or >= 1)
            throw new ArgumentOutOfRangeException(nameof(serviceLevel), "El nivel de servicio debe estar entre cero y uno.");

        return new Product
        {
            Sku = sku.Trim().ToUpperInvariant(),
            Nombre = nombre.Trim(),
            CategoriaId = string.IsNullOrWhiteSpace(categoriaId) ? null : categoriaId.Trim(),
            Precio = precio,
            StockActual = stockActual,
            StockMinimo = stockMinimo,
            LeadTimeDays = leadTimeDays,
            OrderingCost = orderingCost,
            AnnualHoldingCost = annualHoldingCost,
            ServiceLevel = serviceLevel,
            CreatedAtUtc = DateTime.UtcNow
        };
    }
}

public sealed class Category
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Nombre { get; set; } = string.Empty;
    public string? Descripcion { get; set; }
}

