using StockMind.Alerts.Application;
using StockMind.Application.Common;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Reporting.Application;
using StockMind.Reporting.Domain;
using StockMind.SharedKernel.Exceptions;
using Xunit;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace StockMind.UnitTests;

public sealed class OperationalPlanningTests
{
    private static readonly DateTime Now = new(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(Now); }
    private static Forecast Forecast(string method = "xgboost") => new()
    {
        Id = "forecast-1", Sku = "SKU-1", Unit = "units", Status = "valid", Method = method,
        CutoffDate = new(2026, 11, 2), HorizonWeeks = 4, ModelVersion = "model-1", DatasetVersion = "data-1",
        FechaUtc = Now.AddHours(-1),
        Forecasts = Enumerable.Range(0, 4).Select(index => new WeeklyForecast
        {
            WeekStart = new DateOnly(2026, 11, 9).AddDays(7 * index), PredictedDemand = 70 * (index + 1)
        }).ToList()
    };
    private static ProductPlanningData Product(Forecast? forecast, int lead = 10) => new(
        "p1", "SKU-1", "Producto", 0, 5, lead, 25m, 5m, 0.95,
        520, 5200m, Enumerable.Repeat(10d, 52).ToArray(), forecast);
    private sealed class Reader(ProductPlanningData value) : IProductStockReader
    {
        public Task<IReadOnlyCollection<ProductPlanningData>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<ProductPlanningData>>([value]);
    }
    private static async Task<ReplenishmentAlertResponse> Plan(ProductPlanningData value) =>
        Assert.Single((await new AlertUseCases(new Reader(value), new Clock()).ListAsync()).Items);

    [Theory]
    [InlineData("xgboost")]
    [InlineData("moving_average_4")]
    public async Task ForecastChangesLeadDemandAndReorderPointWithTraceability(string method)
    {
        var response = await Plan(Product(Forecast(method)));
        Assert.Equal("Forecast", response.DemandSource);
        Assert.Equal(130, response.DemandDuringLeadTime);
        Assert.Equal(130, response.ReorderPoint);
        Assert.Equal(130, response.SuggestedQuantity); // At least delivery demand; economic lot is bounded.
        Assert.Equal("forecast-1", response.ForecastId);
        Assert.Equal("data-1", response.ForecastDatasetVersion);
        Assert.Equal(520, response.AnnualDemand); // Four forecast weeks do not redefine annual EOQ demand.
        Assert.Null(response.ForecastReason);
    }

    [Fact]
    public async Task UncoveredLeadTimeDoesNotExtrapolateForecast()
    {
        var response = await Plan(Product(Forecast(), 35));
        Assert.Equal("Historical", response.DemandSource);
        Assert.Equal(50, response.DemandDuringLeadTime);
        Assert.Null(response.ForecastId);
        Assert.NotNull(response.ForecastReason);
    }

    [Theory]
    [InlineData("unit")]
    [InlineData("future")]
    [InlineData("nan")]
    [InlineData("gap")]
    [InlineData("stale")]
    public async Task IncompatibleFutureInvalidAndExpiredForecastsUseExplicitFallback(string problem)
    {
        var value = Forecast();
        if (problem == "unit") value.Unit = "kg";
        if (problem == "future") value.FechaUtc = Now.AddDays(1);
        if (problem == "nan") value.Forecasts[0].PredictedDemand = double.NaN;
        if (problem == "gap") value.Forecasts[1].WeekStart = value.Forecasts[1].WeekStart.AddDays(1);
        if (problem == "stale")
        {
            value.CutoffDate = value.CutoffDate.AddDays(-35);
            value.Forecasts.ForEach(week => week.WeekStart = week.WeekStart.AddDays(-35));
        }
        var response = await Plan(Product(value));
        Assert.Equal("Historical", response.DemandSource);
        Assert.Equal(Math.Round(100d / 7d, 4), response.DemandDuringLeadTime);
        Assert.NotNull(response.ForecastReason);
    }

    private static MeasurementRequest Request() => new(
        "TC", "SKU-1 / protocolo-1", "Before", "acta-001", true,
        Now.AddDays(-2), Now.AddDays(-1), 100, 5, 1000m, 150m, 20, 19,
        Now.AddDays(-2).AddHours(1), Now.AddDays(-2).AddHours(1).AddMinutes(12));

    private sealed class Store : IOperationalMeasurementStore
    {
        public readonly List<OperationalMeasurement> Values = [];
        public Task<OperationalMeasurement?> FindAsync(string id, CancellationToken ct = default) => Task.FromResult(Values.SingleOrDefault(v => v.Id == id));
        public Task<bool> TryInsertAsync(OperationalMeasurement value, CancellationToken ct = default)
        {
            if (Values.Any(v => v.Id == value.Id)) return Task.FromResult(false);
            Values.Add(BsonSerializer.Deserialize<OperationalMeasurement>(value.ToBson()));
            return Task.FromResult(true);
        }
        public Task<PageData<OperationalMeasurement>> ListAsync(string? study, string? scope, bool? synthetic, int skip, int take, CancellationToken ct = default)
        {
            var filtered = Values.Where(v => (string.IsNullOrEmpty(study) || v.Study == study) &&
                (string.IsNullOrEmpty(scope) || v.Scope == scope) && (!synthetic.HasValue || v.Synthetic == synthetic)).ToArray();
            return Task.FromResult(new PageData<OperationalMeasurement>(filtered.Skip(skip).Take(take).ToArray(), filtered.Length));
        }
    }

    [Fact]
    public async Task MeasurementsComputeRatesAndPreserveEvidenceOriginActorAndRetry()
    {
        var store = new Store(); var service = new OperationalMeasurementUseCases(store, new Clock());
        var request = Request() with
        {
            PlanningStartedUtc = Request().PlanningStartedUtc!.Value.AddTicks(123),
            PlanningEndedUtc = Request().PlanningEndedUtc!.Value.AddTicks(456)
        };
        var first = await service.CreateAsync(request, "user-1", "key-1");
        Assert.Equal(5d, first.StockoutRate);
        Assert.Equal(15d, first.ExcessRate);
        Assert.Equal(95d, first.InventoryAccuracy);
        Assert.Equal(12d, first.PlanningMinutes);
        Assert.Equal("user-1", first.CreatedBy);
        Assert.Equal("acta-001", first.Evidence);
        Assert.True(first.Synthetic);
        Assert.Equal(first, await service.CreateAsync(request, "user-1", "key-1"));
        Assert.Single(store.Values);
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateAsync(request with { MatchingSkus = 18 }, "user-1", "key-1"));
    }

    [Fact]
    public async Task MissingAndZeroDenominatorsDoNotBecomeSuccessfulRates()
    {
        var service = new OperationalMeasurementUseCases(new Store(), new Clock());
        var value = await service.CreateAsync(Request() with
        {
            DemandOpportunities = 0, UnservedDemand = 0, InventoryValue = null, ExcessValue = null,
            CountedSkus = 0, MatchingSkus = 0, PlanningStartedUtc = null, PlanningEndedUtc = null
        }, "user-1", "zero");
        Assert.Null(value.StockoutRate); Assert.Null(value.ExcessRate);
        Assert.Null(value.InventoryAccuracy); Assert.Null(value.PlanningMinutes);
    }

    [Theory]
    [InlineData("numerator")]
    [InlineData("missing")]
    [InlineData("negative")]
    [InlineData("future")]
    [InlineData("reversed")]
    [InlineData("utc")]
    public async Task InvalidObservationsAreRejectedBeforeAnyWrite(string problem)
    {
        var request = Request();
        request = problem switch
        {
            "numerator" => request with { UnservedDemand = 101 },
            "missing" => request with { InventoryValue = null },
            "negative" => request with { MatchingSkus = -1 },
            "future" => request with { PeriodEndUtc = Now.AddDays(1) },
            "reversed" => request with { PlanningEndedUtc = request.PlanningStartedUtc!.Value.AddMinutes(-1) },
            _ => request with { PeriodStartUtc = DateTime.SpecifyKind(request.PeriodStartUtc, DateTimeKind.Unspecified) }
        };
        var store = new Store();
        await Assert.ThrowsAsync<ArgumentException>(() => new OperationalMeasurementUseCases(store, new Clock()).CreateAsync(request, "actor", "key"));
        Assert.Empty(store.Values);
    }
}
