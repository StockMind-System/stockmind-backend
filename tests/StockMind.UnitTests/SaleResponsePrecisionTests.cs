using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using StockMind.Application.Common;
using StockMind.Sales.Application;
using StockMind.Sales.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class SaleResponsePrecisionTests
{
    [Fact]
    public async Task CreateReplayAndListUseIdenticalUtcTimestampAcrossBsonRoundTrip()
    {
        var repository = new PrecisionRepository();
        var useCases = new SaleUseCases(repository);
        var request = new CreateSaleRequest([new SaleDetailRequest("product-1", 1, 25m)]);

        var created = await useCases.CreateAsync(request, "user-1", "same-key");
        var replayed = await useCases.CreateAsync(request, "user-1", "same-key");
        var listed = await useCases.ListAsync();

        Assert.Equal(new DateTime(2026, 11, 11, 23, 40, 42, 859, DateTimeKind.Utc), created.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, replayed.CreatedAtUtc.Kind);
        Assert.Equal(JsonSerializer.Serialize(created), JsonSerializer.Serialize(replayed));
        Assert.Equal(JsonSerializer.Serialize(created), JsonSerializer.Serialize(Assert.Single(listed.Items)));
    }

    // Simulates the precision boundary using the real BSON serializer, without
    // depending on MongoDB availability. Admission/concurrency belong to the
    // repository integration tests, whose full JSON assertion is unchanged.
    private sealed class PrecisionRepository : ISaleRepository
    {
        private Sale? _persisted;

        public Task<Sale> CreateAsync(Sale sale, string operationId, string fingerprint, CancellationToken cancellationToken = default)
        {
            if (_persisted is not null) return Task.FromResult(_persisted);
            sale.FechaUtc = new DateTime(2026, 11, 11, 23, 40, 42, DateTimeKind.Utc).AddTicks(8591063);
            _persisted = BsonSerializer.Deserialize<Sale>(sale.ToBson());
            return Task.FromResult(sale);
        }

        public Task<PageData<Sale>> ListAsync(int skip, int take, CancellationToken cancellationToken = default, HistoryFilter? filters = null) =>
            Task.FromResult(new PageData<Sale>([_persisted!], 1));
    }
}
