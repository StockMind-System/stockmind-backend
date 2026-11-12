using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using StockMind.Application.Common;
using StockMind.Catalog.Domain.Entities;
using StockMind.Inventory.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Sales.Domain.Entities;
using Xunit;

namespace StockMind.IntegrationTests;

// Explicitly isolated database. Uses the local MongoDB service on 27017,
// or STOCKMIND_TEST_MONGO supplied by CI. Never uses the operational database.
public sealed class SalesAndInventoryTests : IAsyncLifetime
{
    private readonly string _name = "stockmind_regression_" + Guid.NewGuid().ToString("N");
    private static readonly string Connection = Environment.GetEnvironmentVariable("STOCKMIND_TEST_MONGO")
        ?? "mongodb://127.0.0.1:27017/?serverSelectionTimeoutMS=5000";
    private readonly MongoClient _mongo = new(Connection);
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _http = null!;
    private bool _databaseVerified;
    private IMongoDatabase Database => _mongo.GetDatabase(_name);

    public async Task InitializeAsync()
    {
        var testDatabase = Database;
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = Connection,
                ["MongoDb:DatabaseName"] = _name,
                ["MongoDb:InitializeOnStartup"] = "true",
                ["SeedData:Enabled"] = "true"
            }));
            // The application registers Mongo before the test configuration is
            // applied. Replace both services, so its repositories and initializer
            // cannot retain the operational database captured during registration.
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IMongoClient>();
                services.RemoveAll<IMongoDatabase>();
                services.AddSingleton<IMongoClient>(_mongo);
                services.AddSingleton<IMongoDatabase>(testDatabase);
                services.PostConfigure<SeedDataSettings>(settings =>
                {
                    settings.Enabled = true;
                    settings.DefaultPassword = "StockMind-123";
                });
            });
            builder.ConfigureLogging(logging => logging.ClearProviders());
        });
        _http = _factory.CreateClient();
        Assert.Same(testDatabase, _factory.Services.GetRequiredService<IMongoDatabase>());
        Assert.Equal(_name, _factory.Services.GetRequiredService<IMongoDatabase>().DatabaseNamespace.DatabaseName);
        _databaseVerified = true;
        using var login = await _http.PostAsJsonAsync("/api/auth/login", new
        {
            email = "dayana@stockmind.demo", password = "StockMind-123"
        });
        login.EnsureSuccessStatusCode();
        var session = await login.Content.ReadFromJsonAsync<JsonElement>();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
    }

    public async Task DisposeAsync()
    {
        _http?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        // Only the exact randomly named database created by this fixture.
        if (!_name.StartsWith("stockmind_regression_", StringComparison.Ordinal)) throw new InvalidOperationException();
        if (_databaseVerified) await _mongo.DropDatabaseAsync(_name);
    }

    private async Task<Product> ProductAsync(int stock)
    {
        var product = Product.Create("TEST-" + Guid.NewGuid().ToString("N"), "Producto sintetico", null, 25m, stock, 1);
        await Database.GetCollection<Product>("productos").InsertOneAsync(product);
        return product;
    }

    private async Task<int> StockAsync(Product product) =>
        (await Database.GetCollection<Product>("productos").Find(x => x.Id == product.Id).SingleAsync()).StockActual;

    private Task<HttpResponseMessage> PostAsync(string path, object body, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return _http.SendAsync(request);
    }

    private static async Task ExpectStatusAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected,
            $"Expected HTTP {(int)expected}, received {(int)response.StatusCode}: {body}");
    }

    private static object SaleBody(Product product, int quantity = 1, decimal price = 0.01m) =>
        new { detalles = new[] { new { productoId = product.Id, cantidad = quantity, precioUnitario = price } } };

    [Fact]
    public async Task RetryReturnsOriginalSaleAfterStockRunsOutAndPriceChanges()
    {
        var product = await ProductAsync(1);
        var body = SaleBody(product);
        using var first = await PostAsync("/api/ventas", body, "retry");
        await ExpectStatusAsync(first, HttpStatusCode.OK);
        await Database.GetCollection<Product>("productos").UpdateOneAsync(x => x.Id == product.Id,
            Builders<Product>.Update.Set(x => x.Precio, 99m));
        using var second = await PostAsync("/api/ventas", body, "retry");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        var result = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(25m, result.GetProperty("total").GetDecimal());
        Assert.Equal(0, await StockAsync(product));
        Assert.Equal(1, await Database.GetCollection<Sale>("ventas").CountDocumentsAsync(x => x.Id == result.GetProperty("id").GetString()));
        Assert.Equal(1, await Database.GetCollection<InventoryMovement>("movimientos_inventario").CountDocumentsAsync(x => x.ProductoId == product.Id));
    }

    [Fact]
    public async Task ConcurrentSameKeyAppliesExactlyOnceAndChangedPayloadConflicts()
    {
        var product = await ProductAsync(10);
        var body = SaleBody(product, 2);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync("/api/ventas", body, "concurrent")));
        var descriptions = await Task.WhenAll(responses.Select(async response =>
            $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}"));
        Assert.True(responses.Any(x => x.StatusCode == HttpStatusCode.OK), string.Join(Environment.NewLine, descriptions));
        Assert.All(responses, x => Assert.Contains(x.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        Assert.Equal(8, await StockAsync(product));
        using var replay = await PostAsync("/api/ventas", body, "concurrent");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var changed = await PostAsync("/api/ventas", SaleBody(product, 3), "concurrent");
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var changedPrice = await PostAsync("/api/ventas", SaleBody(product, 2, 12m), "concurrent");
        Assert.Equal(HttpStatusCode.Conflict, changedPrice.StatusCode);
        Assert.Equal(8, await StockAsync(product));
        Assert.Equal(1, await Database.GetCollection<InventoryMovement>("movimientos_inventario").CountDocumentsAsync(x => x.ProductoId == product.Id));
        foreach (var response in responses) response.Dispose();
    }

    [Fact]
    public async Task DifferentKeysCannotOversellAndMissingKeyDoesNotWrite()
    {
        var product = await ProductAsync(3);
        using var missing = await PostAsync("/api/ventas", SaleBody(product), null);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(3, await StockAsync(product));
        var responses = await Task.WhenAll(PostAsync("/api/ventas", SaleBody(product, 2), "a"), PostAsync("/api/ventas", SaleBody(product, 2), "b"));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.BadRequest);
        Assert.Equal(1, await StockAsync(product));
        foreach (var response in responses) response.Dispose();
    }

    [Fact]
    public async Task AdjustmentAuditsJwtActorBalancesReasonAndUtcAndReplaysOnce()
    {
        var product = await ProductAsync(10);
        var body = new { productoId = product.Id, tipo = "Ajuste", cantidad = 0, motivo = " Conteo fisico ", createdBy = "forged-actor" };
        using var first = await PostAsync("/api/inventario", body, "adjustment");
        await ExpectStatusAsync(first, HttpStatusCode.Accepted);
        using var retry = await PostAsync("/api/inventario", body, "adjustment");
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var movement = await Database.GetCollection<InventoryMovement>("movimientos_inventario").Find(x => x.ProductoId == product.Id).SingleAsync();
        Assert.Equal("user-admin", movement.CreatedBy);
        Assert.Equal(10, movement.PreviousStock);
        Assert.Equal(0, movement.NewStock);
        Assert.Equal("Conteo fisico", movement.Motivo);
        Assert.Equal(DateTimeKind.Utc, movement.FechaUtc.Kind);
        Assert.Equal("Completed", movement.Status);
        Assert.Equal(0, await StockAsync(product));
        var page = await _http.GetFromJsonAsync<JsonElement>("/api/inventario?page=1&pageSize=100");
        var row = page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetString() == movement.Id);
        Assert.Equal("user-admin", row.GetProperty("createdBy").GetString());
        Assert.Equal(10, row.GetProperty("previousStock").GetInt32());
        Assert.Equal(0, row.GetProperty("newStock").GetInt32());
    }

    [Fact]
    public async Task AdjustmentWithoutReasonDoesNotChangeStock()
    {
        var product = await ProductAsync(10);
        using var response = await PostAsync("/api/inventario", new { productoId = product.Id, tipo = "Ajuste", cantidad = 5, motivo = "  " }, "no-reason");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(10, await StockAsync(product));
    }

    [Fact]
    public async Task AdjustmentPersistenceFailureKeepsAuditIntentAndBlocksReplay()
    {
        var product = await ProductAsync(10);
        await Database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            ["collMod"] = "productos", ["validator"] = new BsonDocument("StockActual", new BsonDocument("$ne", 7)),
            ["validationLevel"] = "strict", ["validationAction"] = "error"
        });
        var body = new { productoId = product.Id, tipo = "Ajuste", cantidad = 7, motivo = "Fallo controlado" };
        using var failed = await PostAsync("/api/inventario", body, "failed-adjustment");
        await ExpectStatusAsync(failed, HttpStatusCode.InternalServerError);
        Assert.Equal(10, await StockAsync(product));
        var audit = await Database.GetCollection<InventoryMovement>("movimientos_inventario").Find(x => x.ProductoId == product.Id).SingleAsync();
        Assert.Equal("Processing", audit.Status);
        Assert.Equal(10, audit.PreviousStock);
        Assert.Equal(7, audit.NewStock);
        Assert.Equal("user-admin", audit.CreatedBy);
        using var retry = await PostAsync("/api/inventario", body, "failed-adjustment");
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(10, await StockAsync(product));
    }

    [Fact]
    public async Task SaleMovementFailureCompensatesAndBlocksUncertainRetry()
    {
        var product = await ProductAsync(10);
        await Database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            ["collMod"] = "movimientos_inventario", ["validator"] = new BsonDocument("ProductoId", new BsonDocument("$ne", product.Id)),
            ["validationLevel"] = "strict", ["validationAction"] = "error"
        });
        var body = SaleBody(product, 2);
        using var failed = await PostAsync("/api/ventas", body, "failed-sale");
        await ExpectStatusAsync(failed, HttpStatusCode.InternalServerError);
        Assert.Equal(10, await StockAsync(product));
        Assert.Equal(0, await Database.GetCollection<Sale>("ventas").CountDocumentsAsync(
            Builders<Sale>.Filter.ElemMatch(x => x.Detalles, x => x.ProductoId == product.Id)));
        using var retry = await PostAsync("/api/ventas", body, "failed-sale");
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(10, await StockAsync(product));
    }

    [Fact]
    public async Task InterruptedReceiptIsNotReadmittedAfterRepositoryRestart()
    {
        var product = await ProductAsync(10);
        // Simulate a process interruption after durable admission, before a result.
        await Database.GetCollection<BsonDocument>("operaciones_idempotentes").InsertOneAsync(new BsonDocument
        {
            ["_id"] = OperationIdentity.Create("sale", "user-admin", "interrupted"),
            ["Fingerprint"] = OperationIdentity.Hash(JsonSerializer.Serialize(Sale.Create([SaleDetail.Create(product.Id, 1, 0.01m)]).Detalles)),
            ["ResourceId"] = "interrupted-sale", ["Status"] = "Processing", ["CreatedAtUtc"] = DateTime.UtcNow
        });
        using var response = await PostAsync("/api/ventas", SaleBody(product), "interrupted");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(10, await StockAsync(product));
    }
}
