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
using StockMind.Purchasing.Domain.Entities;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Forecasting.Application;
using StockMind.Reporting.Application;
using StockMind.Reporting.Domain;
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
                ["SeedData:Enabled"] = "true",
                ["AutomaticEvaluation:Enabled"] = "false"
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

    [Fact]
    public async Task DemoStatusRepairConfirmsOnlyExactSeedRecordsWithoutChangingStock()
    {
        var raw = Database.GetCollection<BsonDocument>("movimientos_inventario");
        var id = Builders<BsonDocument>.Filter;
        var defaults = await raw.Find(id.In("_id", new[] { "seed-movement-001", "seed-movement-002", "seed-movement-003" }))
            .Sort(Builders<BsonDocument>.Sort.Ascending("_id")).ToListAsync();
        Assert.Equal(3, defaults.Count);
        await raw.UpdateOneAsync(id.Eq("_id", "seed-movement-001"), Builders<BsonDocument>.Update.Unset("Status"));
        await raw.UpdateOneAsync(id.Eq("_id", "seed-movement-002"),
            Builders<BsonDocument>.Update.Unset("Status").Inc("Cantidad", 1));
        await raw.UpdateOneAsync(id.Eq("_id", "seed-movement-003"), Builders<BsonDocument>.Update.Set("Status", "Processing"));
        var foreign = defaults[0].DeepClone().AsBsonDocument;
        foreign["_id"] = "unrecognized-legacy-record"; foreign.Remove("Status");
        await raw.InsertOneAsync(foreign);
        var products = Database.GetCollection<Product>("productos");
        var stockBefore = (await products.Find(_ => true).ToListAsync()).ToDictionary(p => p.Id, p => p.StockActual);
        using var scope = _factory.Services.CreateScope();
        var initializer = scope.ServiceProvider.GetRequiredService<IMongoDbInitializer>();
        await initializer.InitializeAsync();
        var repaired = await raw.Find(id.Eq("_id", "seed-movement-001")).SingleAsync();
        Assert.Equal("Completed", repaired["Status"].AsString);
        Assert.False((await raw.Find(id.Eq("_id", "seed-movement-002")).SingleAsync()).Contains("Status"));
        Assert.Equal("Processing", (await raw.Find(id.Eq("_id", "seed-movement-003")).SingleAsync())["Status"].AsString);
        Assert.False((await raw.Find(id.Eq("_id", "unrecognized-legacy-record")).SingleAsync()).Contains("Status"));
        var audit = Database.GetCollection<BsonDocument>("metadata_sistema");
        var auditFilter = id.Eq("_id", "synthetic-movement-status-v1:seed-movement-001");
        var receipt = await audit.Find(auditFilter).SingleAsync();
        Assert.True(receipt["applied"].AsBoolean);
        Assert.False(receipt["before"].AsBsonDocument.Contains("Status"));
        await initializer.InitializeAsync();
        Assert.Equal(1, await audit.CountDocumentsAsync(auditFilter));
        foreach (var product in await products.Find(_ => true).ToListAsync())
            Assert.Equal(stockBefore[product.Id], product.StockActual);
        var history = await _http.GetFromJsonAsync<PagedResponse<StockMind.Inventory.Application.InventoryMovementResponse>>(
            "/api/inventario?pageSize=100&search=Saldo%20inicial%20sintetico");
        Assert.Equal("Legacy", history!.Items.Single(m => m.Id == "seed-movement-002").Status);
        var summary = (await _http.GetFromJsonAsync<ReportSummaryResponse>("/api/reportes/resumen"))!;
        Assert.Equal(3, summary.Activity!.PendingMovements);
    }

    [Fact]
    public async Task ProductFormUsesPersistedCategoriesAndRejectsInventedCategory()
    {
        var categories = (await _http.GetFromJsonAsync<StockMind.Catalog.Application.CategoryDto[]>("/api/productos/categorias"))!;
        Assert.Contains(categories, value => value.Id == "cat-herramientas" && value.Nombre == "Herramientas");
        var count = await Database.GetCollection<Product>("productos").CountDocumentsAsync(FilterDefinition<Product>.Empty);
        using var rejected = await _http.PostAsJsonAsync("/api/productos", new StockMind.Catalog.Application.SaveProductRequest(
            null, "Producto de prueba", "cat-inventada", 10m, 0, 1, OrderingCost: 25m, AnnualHoldingCost: 5m));
        await ExpectStatusAsync(rejected, HttpStatusCode.BadRequest);
        Assert.Equal(count, await Database.GetCollection<Product>("productos").CountDocumentsAsync(FilterDefinition<Product>.Empty));
        using var created = await _http.PostAsJsonAsync("/api/productos", new StockMind.Catalog.Application.SaveProductRequest(
            null, "Producto sintético de formulario", categories[0].Id, 10m, 0, 1, OrderingCost: 12m, AnnualHoldingCost: 2m));
        await ExpectStatusAsync(created, HttpStatusCode.Created);
        var product = (await created.Content.ReadFromJsonAsync<StockMind.Catalog.Application.ProductDto>())!;
        Assert.Equal(categories[0].Id, product.CategoriaId);
        Assert.Equal(12m, product.OrderingCost);
        Assert.Equal(2m, product.AnnualHoldingCost);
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

    [Fact]
    public async Task SalesHistoryFiltersCountTheFullPeruDayBeforePagination()
    {
        var product=await ProductAsync(100);
        var start=new DateTime(2026,11,11,5,0,0,DateTimeKind.Utc);
        var dates=new[]{start.AddTicks(-TimeSpan.TicksPerMillisecond),start,start.AddDays(1).AddTicks(-TimeSpan.TicksPerMillisecond),start.AddDays(1)};
        var sales=dates.Select(date=>{var sale=Sale.Create([SaleDetail.Create(product.Id,1,25m)]);sale.FechaUtc=date;return sale;}).ToArray();
        await Database.GetCollection<Sale>("ventas").InsertManyAsync(sales);
        var page=await _http.GetFromJsonAsync<JsonElement>($"/api/ventas?pageSize=1&productId={product.Id}&from=2026-11-11&to=2026-11-11&search={Uri.EscapeDataString(product.Sku)}");
        Assert.Equal(2,page.GetProperty("totalItems").GetInt32());
        Assert.Equal(2,page.GetProperty("totalPages").GetInt32());
        Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal("2026-11-11",page.GetProperty("appliedFilters").GetProperty("from").GetString());
        Assert.Equal(sales[2].Id,page.GetProperty("items")[0].GetProperty("id").GetString());
        using var invalid=await _http.GetAsync("/api/ventas?from=2026-11-12&to=2026-11-11");
        Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
    }

    [Fact]
    public async Task PurchasingAndInventoryFiltersUseTheSelectedStateOrMovementType()
    {
        var product=await ProductAsync(100);
        var date=new DateTime(2026,11,11,6,0,0,DateTimeKind.Utc);
        var purchases=new[]{PurchaseStatus.Pending,PurchaseStatus.Approved,PurchaseStatus.Received}.Select(status=>{
            var purchase=Purchase.Create("Proveedor filtros","FILTER-"+status,[PurchaseDetail.Create(product.Id,1,1m)],"test-actor");
            purchase.Status=status;purchase.CreatedAtUtc=date;return purchase;
        }).ToArray();
        await Database.GetCollection<Purchase>("compras").InsertManyAsync(purchases);
        var purchasePage=await _http.GetFromJsonAsync<JsonElement>($"/api/compras?productId={product.Id}&from=2026-11-11&to=2026-11-11&state=Approved&search=Proveedor");
        Assert.Equal(1,purchasePage.GetProperty("totalItems").GetInt32());
        Assert.Equal("Approved",purchasePage.GetProperty("items")[0].GetProperty("status").GetString());
        var movements=new[]{MovementType.Entrada,MovementType.Salida,MovementType.Ajuste}.Select(type=>{
            var movement=InventoryMovement.Create(product.Id,type,1,"Filtro de consulta");movement.FechaUtc=date;movement.Status="Completed";return movement;
        }).ToArray();
        await Database.GetCollection<InventoryMovement>("movimientos_inventario").InsertManyAsync(movements);
        var inventoryPage=await _http.GetFromJsonAsync<JsonElement>($"/api/inventario?productId={product.Id}&from=2026-11-11&to=2026-11-11&state=Salida&search=Filtro");
        Assert.Equal(1,inventoryPage.GetProperty("totalItems").GetInt32());
        Assert.Equal("Salida",inventoryPage.GetProperty("items")[0].GetProperty("type").GetString());
    }

    [Fact]
    public async Task PersistedForecastChangesReplenishmentAndPreservesItsVersions()
    {
        var product = await ProductAsync(0);
        var today = DateTime.UtcNow.Date;
        var monday = today.AddDays(-((7 + (today.DayOfWeek - DayOfWeek.Monday)) % 7));
        await AddPlanningHistory(product, monday);
        var forecast = new Forecast
        {
            Sku = product.Sku, Status = "valid", Unit = "units", Method = "xgboost", HorizonWeeks = 4,
            CutoffDate = DateOnly.FromDateTime(monday.AddDays(-7)), ModelVersion = "integration-model", DatasetVersion = "integration-data",
            Forecasts = Enumerable.Range(0,4).Select(i => new WeeklyForecast
            {
                WeekStart = DateOnly.FromDateTime(monday.AddDays(7*i)), PredictedDemand = 70
            }).ToList()
        };
        await Database.GetCollection<Forecast>("predicciones").InsertOneAsync(forecast);
        using var response = await _http.GetAsync("/api/alertas?pageSize=100");
        await ExpectStatusAsync(response, HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var item = json.GetProperty("items").EnumerateArray().Single(value => value.GetProperty("productId").GetString() == product.Id);
        Assert.Equal("Forecast", item.GetProperty("demandSource").GetString());
        Assert.Equal(forecast.Id, item.GetProperty("forecastId").GetString());
        Assert.Equal("integration-data", item.GetProperty("forecastDatasetVersion").GetString());
        Assert.True(item.GetProperty("demandDuringLeadTime").GetDouble() > 0);
    }

    private async Task AddPlanningHistory(Product product, DateTime currentWeek)
    {
        await Database.GetCollection<Sale>("ventas").InsertManyAsync(Enumerable.Range(1, 6).Select(i =>
            new Sale { FechaUtc = currentWeek.AddDays(-7 * i), Detalles = [SaleDetail.Create(product.Id, 10, 5m)] }));
    }

    [Fact]
    public async Task ReplenishmentReadsOnlyApprovedIncomingAndBlocksDuplicatePendingRequests()
    {
        var product = await ProductAsync(0);
        var today = DateTime.UtcNow.Date;
        var monday = today.AddDays(-((7 + (today.DayOfWeek - DayOfWeek.Monday)) % 7));
        await AddPlanningHistory(product, monday);
        var collection = Database.GetCollection<Purchase>("compras");
        var approved = Purchase.Create("Proveedor", "APPROVED", [PurchaseDetail.Create(product.Id, 100, 5m)], "test");
        approved.Status = PurchaseStatus.Approved;
        var pending = Purchase.Create("Proveedor", "PENDING", [PurchaseDetail.Create(product.Id, 8, 5m)], "test");
        var rejected = Purchase.Create("Proveedor", "REJECTED", [PurchaseDetail.Create(product.Id, 900, 5m)], "test");
        rejected.Status = PurchaseStatus.Rejected;
        await collection.InsertManyAsync([approved, pending, rejected]);
        var page = await _http.GetFromJsonAsync<JsonElement>("/api/alertas?pageSize=100");
        var alert = page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("productId").GetString() == product.Id);
        Assert.Equal(100, alert.GetProperty("approvedIncoming").GetInt32());
        Assert.Equal(8, alert.GetProperty("pendingApproval").GetInt32());
        Assert.Equal(100, alert.GetProperty("inventoryPosition").GetInt64());
        Assert.Equal(0, alert.GetProperty("suggestedQuantity").GetInt32());
        Assert.Equal("SolicitudPendiente", alert.GetProperty("status").GetString());
        Assert.Equal(0, await StockAsync(product));
    }

    [Fact]
    public async Task MeasurementPersistsComputedRatesAndIdempotentAuditedResponse()
    {
        var start = DateTime.UtcNow.Date.AddDays(-2);
        var body = new MeasurementRequest("synthetic-study", "SKU-test / protocol-v1", "Before", "synthetic-act-1", true,
            start, start.AddDays(1), 100, 5, 1000m, 150m, 20, 19, start.AddHours(1), start.AddHours(1).AddMinutes(12));
        using var first = await PostAsync("/api/reportes/mediciones", body, "measurement-key");
        await ExpectStatusAsync(first, HttpStatusCode.OK);
        using var replay = await PostAsync("/api/reportes/mediciones", body, "measurement-key");
        await ExpectStatusAsync(replay, HttpStatusCode.OK);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        var json = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5d, json.GetProperty("stockoutRate").GetDouble());
        Assert.Equal(15d, json.GetProperty("excessRate").GetDouble());
        Assert.Equal(95d, json.GetProperty("inventoryAccuracy").GetDouble());
        Assert.Equal(12d, json.GetProperty("planningMinutes").GetDouble());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("createdBy").GetString()));
        Assert.Equal(1, await Database.GetCollection<OperationalMeasurement>("mediciones_operativas").CountDocumentsAsync(FilterDefinition<OperationalMeasurement>.Empty));
        using var conflict = await PostAsync("/api/reportes/mediciones", body with { MatchingSkus = 18 }, "measurement-key");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var invalid = await PostAsync("/api/reportes/mediciones", body with { UnservedDemand = 101 }, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var list = await _http.GetAsync("/api/reportes/mediciones?study=synthetic-study&synthetic=true");
        await ExpectStatusAsync(list, HttpStatusCode.OK);
        var page = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, page.GetProperty("totalItems").GetInt32());
    }

    [Fact]
    public async Task SummaryUpdatesFromSalesAndConfirmedMovementsWithoutManualMeasurements()
    {
        var product = await ProductAsync(10);
        var before = (await _http.GetFromJsonAsync<ReportSummaryResponse>("/api/reportes/resumen"))!;
        Assert.NotNull(before.Activity);

        using var sale = await PostAsync("/api/ventas", SaleBody(product, 2), "report-sale");
        await ExpectStatusAsync(sale, HttpStatusCode.OK);
        using var entry = await PostAsync("/api/inventario", new
        {
            productoId = product.Id, tipo = "Entrada", cantidad = 5, motivo = "Ingreso de prueba"
        }, "report-entry");
        await ExpectStatusAsync(entry, HttpStatusCode.Accepted);
        using var exit = await PostAsync("/api/inventario", new
        {
            productoId = product.Id, tipo = "Salida", cantidad = 3, motivo = "Salida de prueba"
        }, "report-exit");
        await ExpectStatusAsync(exit, HttpStatusCode.Accepted);
        using var adjustment = await PostAsync("/api/inventario", new
        {
            productoId = product.Id, tipo = "Ajuste", cantidad = 7, motivo = "Conteo de prueba"
        }, "report-adjustment");
        await ExpectStatusAsync(adjustment, HttpStatusCode.Accepted);
        var movements = Database.GetCollection<InventoryMovement>("movimientos_inventario");
        await movements.InsertManyAsync(new[]
        {
            new InventoryMovement { ProductoId = product.Id, Tipo = MovementType.Entrada, Cantidad = 500, Status = "Processing" },
            new InventoryMovement { ProductoId = product.Id, Tipo = MovementType.Salida, Cantidad = 400, Status = "Rejected" }
        });
        // Legacy records without status must not be treated as confirmed entries.
        await Database.GetCollection<BsonDocument>("movimientos_inventario").InsertOneAsync(new BsonDocument
        {
            ["_id"] = "legacy-report-movement", ["ProductoId"] = product.Id,
            ["Tipo"] = (int)MovementType.Entrada, ["Cantidad"] = 900
        });

        var after = (await _http.GetFromJsonAsync<ReportSummaryResponse>("/api/reportes/resumen"))!;
        Assert.NotNull(after.Activity);
        Assert.Equal(before.Sales + 1, after.Sales);
        Assert.Equal(before.Revenue + 50m, after.Revenue);
        Assert.Equal(before.Activity.StockUnits - 3, after.Activity.StockUnits);
        Assert.Equal(before.Activity.SoldUnits + 2, after.Activity.SoldUnits);
        Assert.Equal(before.Activity.IncomingUnits + 5, after.Activity.IncomingUnits);
        Assert.Equal(before.Activity.OutgoingUnits + 5, after.Activity.OutgoingUnits);
        Assert.Equal(before.Activity.CompletedAdjustments + 1, after.Activity.CompletedAdjustments);
        Assert.Equal(before.Activity.PendingMovements + 2, after.Activity.PendingMovements);
        Assert.Equal(7, await StockAsync(product));
        Assert.Equal(0, await Database.GetCollection<OperationalMeasurement>("mediciones_operativas")
            .CountDocumentsAsync(FilterDefinition<OperationalMeasurement>.Empty));
    }

    private sealed class AutomaticMetricsClient : IAnalyticsClient
    {
        public int Calls;
        public Task<AnalyticsForecast> PredictAsync(AnalyticsForecastRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            var cutoff = request.History.Max(week => week.WeekStart);
            return Task.FromResult(new AnalyticsForecast(request.Sku, cutoff, request.HorizonWeeks, "units", "moving_average_4",
                "test-model", "test-data", "valid", Enumerable.Range(1, request.HorizonWeeks)
                    .Select(index => new AnalyticsWeeklyForecast(cutoff.AddDays(7 * index), 10)).ToArray()));
        }
        public Task<AnalyticsEvaluation> EvaluateAsync(AnalyticsEvaluationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalyticsEvaluation(1, 1, 1, 0.5, null));
    }

    [Fact]
    public async Task AutomaticEvaluationsReadClosedSalesAndPersistTraceableIdempotentResults()
    {
        var product = await ProductAsync(1000);
        var today = DateTime.UtcNow.Date;
        var currentWeek = today.AddDays(-((7 + (today.DayOfWeek - DayOfWeek.Monday)) % 7));
        await Database.GetCollection<Sale>("ventas").InsertManyAsync(Enumerable.Range(0, 13).Select(index =>
        {
            var sale = Sale.Create([SaleDetail.Create(product.Id, index + 1, 25m)]);
            sale.FechaUtc = currentWeek.AddDays(-7 * (13 - index) + 2);
            return sale;
        }));
        // The open week must never contaminate the reserved test weeks.
        var openWeekSale = Sale.Create([SaleDetail.Create(product.Id, 999, 25m)]);
        openWeekSale.FechaUtc = currentWeek;
        await Database.GetCollection<Sale>("ventas").InsertOneAsync(openWeekSale);
        using var scope = _factory.Services.CreateScope();
        var client = new AutomaticMetricsClient();
        var runner = new AutomaticEvaluationUseCase(scope.ServiceProvider.GetRequiredService<IAutomaticEvaluationStore>(), client);
        await runner.RunAsync();
        var evaluations = Database.GetCollection<ModelEvaluation>("evaluaciones_modelo");
        var result = await evaluations.Find(value => value.Sku == product.Sku).SingleAsync();
        Assert.Equal("historical_backtest", result.EvaluationKind);
        Assert.Equal(new double[] {10, 11, 12, 13}, result.Weeks.Select(week => week.Actual));
        Assert.All(result.Weeks, week => Assert.True(week.WeekStart.AddDays(7) <= DateOnly.FromDateTime(currentWeek)));
        Assert.DoesNotContain(result.Weeks, week => week.Actual == 999);
        var calls = client.Calls; await runner.RunAsync();
        Assert.Equal(calls, client.Calls);
        Assert.Equal(1, await evaluations.CountDocumentsAsync(value => value.Sku == product.Sku));
        var response = (await _http.GetFromJsonAsync<PagedResponse<ModelEvaluationResponse>>($"/api/evaluaciones?search={product.Sku}"))!;
        var listed = Assert.Single(response.Items);
        Assert.Equal(product.Sku, listed.Sku); Assert.Equal(result.Weeks, listed.Weeks);
        var status = (await _http.GetFromJsonAsync<AutomaticEvaluationStatus>("/api/evaluaciones/estado"))!;
        Assert.Equal("disabled", status.State);
    }

    [Fact]
    public async Task MeasurementWriteRequiresAuthentication()
    {
        using var anonymous = _factory.CreateClient();
        using var response = await anonymous.PostAsJsonAsync("/api/reportes/mediciones", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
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
    public async Task LegacySyntheticCostsAreRepairedOnceWithoutChangingStockOrValidValues()
    {
        var products = Database.GetCollection<Product>("productos");
        var original = await products.Find(p => p.Id == "prod-broca-6").SingleAsync();
        await products.UpdateOneAsync(p => p.Id == original.Id, Builders<Product>.Update
            .Unset(p => p.OrderingCost).Set(p => p.AnnualHoldingCost, 7.77m));
        var custom = await ProductAsync(17);
        using var scope = _factory.Services.CreateScope();
        var initializer = scope.ServiceProvider.GetRequiredService<IMongoDbInitializer>();
        await initializer.InitializeAsync();
        await initializer.InitializeAsync();
        var repaired = await products.Find(p => p.Id == original.Id).SingleAsync();
        Assert.Equal(25m, repaired.OrderingCost);
        Assert.Equal(7.77m, repaired.AnnualHoldingCost);
        Assert.Equal(original.StockActual, repaired.StockActual);
        Assert.Equal(original.Precio, repaired.Precio);
        var untouched = await products.Find(p => p.Id == custom.Id).SingleAsync();
        Assert.Equal(custom.OrderingCost, untouched.OrderingCost);
        Assert.Equal(custom.AnnualHoldingCost, untouched.AnnualHoldingCost);
        Assert.Equal(17, untouched.StockActual);
        var audit = await Database.GetCollection<BsonDocument>("metadata_sistema")
            .Find(new BsonDocument("_id", "synthetic-replenishment-repair-v1")).SingleAsync();
        Assert.Single(audit["changes"].AsBsonArray);
        Assert.True(audit["isSynthetic"].AsBoolean);
        var page = await _http.GetFromJsonAsync<JsonElement>("/api/alertas?pageSize=100");
        var alert = page.GetProperty("items").EnumerateArray().Single(a => a.GetProperty("productId").GetString() == original.Id);
        Assert.Equal("Calculable", alert.GetProperty("status").GetString());
        Assert.Empty(alert.GetProperty("missingInputs").EnumerateArray());
        Assert.True(alert.GetProperty("eoq").GetDouble() > 0);
    }

    [Fact]
    public async Task ProductPlanningCanBeConfiguredWithoutChangingStockOrAllowingInvalidCosts()
    {
        var product = await ProductAsync(17);
        using var saved = await _http.PatchAsJsonAsync($"/api/productos/{product.Id}/replenishment",
            new { leadTimeDays = 10, orderingCost = 18.25m, annualHoldingCost = 3.10m, serviceLevel = 0.99 });
        await ExpectStatusAsync(saved, HttpStatusCode.OK);
        var current = await Database.GetCollection<Product>("productos").Find(p => p.Id == product.Id).SingleAsync();
        Assert.Equal(18.25m, current.OrderingCost);
        Assert.Equal(3.10m, current.AnnualHoldingCost);
        Assert.Equal(10, current.LeadTimeDays);
        Assert.Equal(0.99, current.ServiceLevel);
        Assert.Equal(17, current.StockActual);
        Assert.Equal(product.Sku, current.Sku);
        Assert.Equal(product.Precio, current.Precio);
        using var invalid = await _http.PatchAsJsonAsync($"/api/productos/{product.Id}/replenishment",
            new { leadTimeDays = 10, orderingCost = 0, annualHoldingCost = 3.10m, serviceLevel = 0.99 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var unauthenticated = _factory.CreateClient();
        using var denied = await unauthenticated.PatchAsJsonAsync($"/api/productos/{product.Id}/replenishment",
            new { leadTimeDays = 10, orderingCost = 1, annualHoldingCost = 1, serviceLevel = 0.95 });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        current = await Database.GetCollection<Product>("productos").Find(p => p.Id == product.Id).SingleAsync();
        Assert.Equal(18.25m, current.OrderingCost);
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
