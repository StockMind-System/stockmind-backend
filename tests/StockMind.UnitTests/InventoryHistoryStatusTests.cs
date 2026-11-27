using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using StockMind.Inventory.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class InventoryHistoryStatusTests
{
    [Fact]
    public void MissingHistoricalStatusIsNotInventedAsCompleted()
    {
        var historical = InventoryMovement.Create("p", MovementType.Entrada, 4, "registro anterior").ToBsonDocument();
        historical.Remove("Status");
        var restored = BsonSerializer.Deserialize<InventoryMovement>(historical);
        Assert.Equal("Legacy", restored.Status);
        Assert.Null(restored.CreatedBy);
        Assert.Null(restored.PreviousStock);
        Assert.Null(restored.NewStock);
    }

    [Theory]
    [InlineData("Processing")]
    [InlineData("Rejected")]
    [InlineData("Completed")]
    public void RecordedStatusSurvivesPersistence(string status)
    {
        var movement = InventoryMovement.Create("p", MovementType.Salida, 2, "prueba");
        movement.Status = status;
        Assert.Equal(status, BsonSerializer.Deserialize<InventoryMovement>(movement.ToBson()).Status);
    }
}
