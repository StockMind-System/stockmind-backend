using StockMind.Application.Common;
using StockMind.Inventory.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class OperationIdentityTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("invalid\nkey")]
    public void RejectsMissingOrInvalidKey(string? key) =>
        Assert.Throws<ArgumentException>(() => OperationIdentity.Create("sale", "actor", key));

    [Fact]
    public void RejectsLongKey() => Assert.Throws<ArgumentException>(() =>
        OperationIdentity.Create("sale", "actor", new string('x', 129)));

    [Fact]
    public void ScopesKeyToOperationAndAuthenticatedActor()
    {
        var value = OperationIdentity.Create("sale", "actor", "key");
        Assert.Equal(value, OperationIdentity.Create("sale", "actor", "key"));
        Assert.NotEqual(value, OperationIdentity.Create("sale", "other", "key"));
        Assert.NotEqual(value, OperationIdentity.Create("inventory", "actor", "key"));
        Assert.Throws<UnauthorizedAccessException>(() => OperationIdentity.Create("sale", "", "key"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AdjustmentRequiresReason(string? reason) => Assert.Throws<ArgumentException>(() =>
        InventoryMovement.Create("product", MovementType.Ajuste, 0, reason));
}
