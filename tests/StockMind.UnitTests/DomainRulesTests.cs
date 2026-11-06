using StockMind.Catalog.Domain.Entities;
using StockMind.Inventory.Domain.Entities;
using StockMind.Sales.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class DomainRulesTests
{
    [Fact]
    public void Product_NormalizesSkuAndRejectsNegativeStock()
    {
        var product = Product.Create(" sku-01 ", "Producto", null, 10m, 2, 1);

        Assert.Equal("SKU-01", product.Sku);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Product.Create("SKU-02", "Producto", null, 10m, -1, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Product_RequiresPositiveMinimumStock(int minimumStock)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Product.Create("SKU-03", "Producto", null, 10m, 0, minimumStock));
    }

    [Fact]
    public void ProductSku_UsesCategoryAndProductPrefixesWithRandomNumber()
    {
        var sku = ProductSku.Generate("Martillo de una", "cat-herramientas");

        Assert.Matches("^HE-MAR-[0-9]{3}$", sku);
    }

    [Fact]
    public void ProductSku_KeepsValidRealtimeSuggestion()
    {
        var sku = ProductSku.UseSuggestedOrGenerate(
            "he-mar-482",
            "Martillo de una",
            "cat-herramientas");

        Assert.Equal("HE-MAR-482", sku);
    }

    [Fact]
    public void InventoryMovement_RequiresPositiveQuantity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            InventoryMovement.Create("product-1", MovementType.Entrada, 0, null));

        var adjustment = InventoryMovement.Create(
            "product-1", MovementType.Ajuste, 0, "Conteo sin existencias");

        Assert.Equal(0, adjustment.Cantidad);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            InventoryMovement.Create("product-1", MovementType.Ajuste, -1, null));
    }

    [Fact]
    public void Sale_RequiresDetailsAndCalculatesTotal()
    {
        Assert.Throws<ArgumentException>(() => Sale.Create([]));

        var sale = Sale.Create([SaleDetail.Create("product-1", 2, 12.5m)]);

        Assert.Equal(25m, sale.Total);
    }
}
