using StockMind.Forecasting.Application;
using StockMind.Forecasting.Domain.Entities;
using Xunit;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace StockMind.UnitTests;

public sealed class AutomaticEvaluationTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 12, 0, 0, DateTimeKind.Utc);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(Now); }
    private static AutomaticEvaluationInput Input(int count = 12) => new("SKU-1", "Producto", "system_with_demo_data",
        Enumerable.Range(0, count).Select(index => new WeeklyDemandInput(new DateOnly(2026, 8, 3).AddDays(7 * index), index + 10)).ToArray());

    private sealed class Store : IAutomaticEvaluationStore
    {
        public AutomaticEvaluationInput InputValue = Input();
        public List<ModelEvaluation> Values = [];
        public List<Forecast> Forecasts = [];
        public Task<IReadOnlyList<AutomaticEvaluationInput>> ReadBatchAsync(DateTime closedBeforeUtc, int skip, int take, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AutomaticEvaluationInput>>(skip == 0 ? [InputValue] : []);
        public Task<IReadOnlyList<Forecast>> ReadForecastBatchAsync(string sku, DateOnly since, DateOnly before, int skip, int take, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Forecast>>(Forecasts.Skip(skip).Take(take).ToArray());
        public Task<bool> ExistsAsync(string id, CancellationToken ct) => Task.FromResult(Values.Any(value => value.Id == id));
        public Task<bool> TryInsertAsync(ModelEvaluation evaluation, CancellationToken ct)
        {
            if (Values.Any(value => value.Id == evaluation.Id)) return Task.FromResult(false);
            Values.Add(evaluation); return Task.FromResult(true);
        }
    }
    private sealed class Client : IAnalyticsClient
    {
        public List<AnalyticsForecastRequest> Predictions = [];
        public List<AnalyticsEvaluationRequest> Evaluations = [];
        public bool Offline;
        public bool InvalidForecast;
        public AnalyticsEvaluation Metrics = new(1, 2, 3, 0.5, null);
        public Task<AnalyticsForecast> PredictAsync(AnalyticsForecastRequest request, CancellationToken ct = default)
        {
            if (Offline) throw new HttpRequestException("offline");
            Predictions.Add(request);
            var cutoff = request.History.Max(week => week.WeekStart);
            return Task.FromResult(new AnalyticsForecast(request.Sku, cutoff, request.HorizonWeeks, "units", "moving_average_4",
                "model-v1", "training-data-v1", "valid", Enumerable.Range(1, request.HorizonWeeks)
                    .Select(index => new AnalyticsWeeklyForecast(cutoff.AddDays(7 * index), InvalidForecast ? double.NaN : 10 + index)).ToArray()));
        }
        public Task<AnalyticsEvaluation> EvaluateAsync(AnalyticsEvaluationRequest request, CancellationToken ct = default)
        { Evaluations.Add(request); return Task.FromResult(Metrics); }
    }
    private static AutomaticEvaluationUseCase Runner(Store store, Client client) => new(store, client, new Clock());

    [Fact]
    public async Task HistoricalTestReservesFourWeeksAndPreservesProductPeriodAndPredictions()
    {
        var store = new Store(); var client = new Client();
        var result = await Runner(store, client).RunAsync();
        Assert.Equal(1, result.Created);
        var train = Assert.Single(client.Predictions).History.ToArray();
        Assert.Equal(8, train.Length);
        var evaluation = Assert.Single(store.Values);
        Assert.Equal("SKU-1", evaluation.Sku);
        Assert.Equal("historical_backtest", evaluation.EvaluationKind);
        Assert.Equal("system_with_demo_data", evaluation.DataOrigin);
        Assert.Equal(train[^1].WeekStart, evaluation.TrainingCutoffDate);
        Assert.All(evaluation.Weeks, week => Assert.True(week.WeekStart > train[^1].WeekStart));
        Assert.Equal(new double[] {18, 19, 20, 21}, Assert.Single(client.Evaluations).YTrue);
        Assert.Equal(new double[] {11, 12, 13, 14}, client.Evaluations[0].YPred);
        Assert.Equal("training-data-v1", evaluation.DatasetVersion);
    }

    [Fact]
    public async Task RepeatedCycleDoesNotRetrainOrDuplicateUnchangedEvaluation()
    {
        var store = new Store(); var client = new Client(); var runner = Runner(store, client);
        await runner.RunAsync(); var repeated = await runner.RunAsync();
        Assert.Equal(0, repeated.Created); Assert.Equal(1, repeated.Unchanged);
        Assert.Single(store.Values); Assert.Single(client.Predictions); Assert.Single(client.Evaluations);
    }

    [Fact]
    public async Task CorrectedSalesPreserveOldEvaluationAndProduceNewComparison()
    {
        var store = new Store(); var client = new Client(); var runner = Runner(store, client);
        await runner.RunAsync(); var original = store.Values[0].Id;
        var weeks = store.InputValue.Weeks.ToArray(); weeks[^1] = weeks[^1] with { Demand = 50 };
        store.InputValue = store.InputValue with { Weeks = weeks };
        await runner.RunAsync(); Assert.Equal(2, store.Values.Count);
        Assert.Equal(original, store.Values[0].Id); Assert.NotEqual(original, store.Values[1].Id);
    }

    [Theory]
    [InlineData(0)] [InlineData(7)]
    public async Task InsufficientHistoryDoesNotCreateMetrics(int count)
    {
        var store = new Store { InputValue = Input(count) }; var client = new Client();
        var result = await Runner(store, client).RunAsync();
        Assert.Equal(1, result.InsufficientHistory); Assert.Empty(store.Values); Assert.Empty(client.Predictions);
    }

    [Fact]
    public async Task CurrentIncompleteWeekCannotEnterEvaluation()
    {
        var store = new Store { InputValue = new("SKU-1", "Producto", "registered_sales",
            Enumerable.Range(0, 8).Select(index => new WeeklyDemandInput(new DateOnly(2026, 9, 21).AddDays(7 * index), 10)).ToArray()) };
        var client = new Client(); await Runner(store, client).RunAsync();
        Assert.Empty(client.Predictions); Assert.Empty(store.Values);
    }

    [Fact]
    public async Task MatureStoredForecastIsComparedWithoutRetrainingIt()
    {
        var store = new Store(); var client = new Client();
        var cutoff = store.InputValue.Weeks[3].WeekStart;
        store.Forecasts.Add(new Forecast
        {
            Id = "forecast-1", Sku = "SKU-1", Unit = "units", Method = "xgboost", Status = "valid", HorizonWeeks = 4,
            CutoffDate = cutoff, FechaUtc = cutoff.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(2),
            ModelVersion = "stored-model", DatasetVersion = "stored-dataset",
            Forecasts = Enumerable.Range(1, 4).Select(index => new WeeklyForecast { WeekStart = cutoff.AddDays(7 * index), PredictedDemand = index }).ToList()
        });
        var result = await Runner(store, client).RunAsync(); Assert.Equal(2, result.Created);
        var observed = Assert.Single(store.Values, value => value.EvaluationKind == "observed_forecast");
        Assert.Equal("forecast-1", observed.ForecastId); Assert.Equal("stored-model", observed.ModelVersion);
        Assert.Equal(new double[] {14, 15, 16, 17}, observed.Weeks.Select(week => week.Actual));
        Assert.Single(client.Predictions); Assert.Equal(2, client.Evaluations.Count);
    }

    [Fact]
    public async Task LateCreatedForecastIsNotPresentedAsProspectiveValidation()
    {
        var store = new Store(); var client = new Client(); var cutoff = store.InputValue.Weeks[3].WeekStart;
        store.Forecasts.Add(new Forecast
        {
            Sku = "SKU-1", Unit = "units", Method = "xgboost", Status = "valid", HorizonWeeks = 4,
            CutoffDate = cutoff, FechaUtc = Now, ModelVersion = "v1", DatasetVersion = "d1",
            Forecasts = Enumerable.Range(1,4).Select(index => new WeeklyForecast {WeekStart = cutoff.AddDays(7*index), PredictedDemand = 10}).ToList()
        });
        var result = await Runner(store, client).RunAsync();
        Assert.Equal(1, result.InvalidForecasts); Assert.Single(store.Values);
        Assert.DoesNotContain(store.Values, value => value.EvaluationKind == "observed_forecast");
    }

    [Fact]
    public async Task ForecastWithUnfinishedWeeksWaitsWithoutInventingFutureSales()
    {
        var store = new Store(); var client = new Client(); var cutoff = new DateOnly(2026, 10, 26);
        store.Forecasts.Add(new Forecast
        {
            Sku = "SKU-1", Unit = "units", Method = "moving_average_4", Status = "valid", HorizonWeeks = 4,
            CutoffDate = cutoff, FechaUtc = cutoff.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1),
            ModelVersion = "v1", DatasetVersion = "d1",
            Forecasts = Enumerable.Range(1,4).Select(index => new WeeklyForecast {WeekStart = cutoff.AddDays(7*index), PredictedDemand = 10}).ToList()
        });
        var result = await Runner(store, client).RunAsync();
        Assert.Equal(1, result.WaitingForecasts); Assert.Single(store.Values);
        Assert.Single(client.Evaluations);
    }

    [Fact]
    public async Task AutomaticComparisonRoundTripsThroughMongoSerialization()
    {
        var store = new Store(); await Runner(store, new Client()).RunAsync();
        var original = Assert.Single(store.Values);
        var restored = BsonSerializer.Deserialize<ModelEvaluation>(original.ToBson());
        Assert.Equal(original.Sku, restored.Sku); Assert.Equal(original.TrainingCutoffDate, restored.TrainingCutoffDate);
        Assert.Equal(original.Weeks, restored.Weeks); Assert.Equal(original.DataOrigin, restored.DataOrigin);
        Assert.Equal(DateTimeKind.Utc, restored.FechaUtc.Kind);
    }

    [Fact]
    public async Task NullPercentageAndReasonRemainNullRatherThanBecomingZero()
    {
        var store = new Store(); var client = new Client { Metrics = new(0, 0, null, null, "Demanda total cero") };
        await Runner(store, client).RunAsync(); var evaluation = Assert.Single(store.Values);
        Assert.Null(evaluation.Wape); Assert.Null(evaluation.R2); Assert.Equal("Demanda total cero", evaluation.Reason);
    }

    [Fact]
    public async Task OutageOrInvalidResponseDoesNotFabricateSuccessfulEvaluation()
    {
        var store = new Store(); var client = new Client { Offline = true }; var runner = Runner(store, client);
        await Assert.ThrowsAsync<HttpRequestException>(() => runner.RunAsync()); Assert.Empty(store.Values);
        client.Offline = false; client.InvalidForecast = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync()); Assert.Empty(store.Values);
        client.InvalidForecast = false; client.Metrics = new(double.NaN, 1, 1, 1, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync()); Assert.Empty(store.Values);
        client.Metrics = new(1, 1, 1, 1, null); await runner.RunAsync(); Assert.Single(store.Values);
    }
}
