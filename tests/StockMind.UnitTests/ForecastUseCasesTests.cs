using StockMind.Forecasting.Application;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Application.Common;
using Xunit;

namespace StockMind.UnitTests;

public sealed class ForecastUseCasesTests
{
    [Fact]
    public async Task Create_PreservesAnalyticsTraceability()
    {
        var repository = new InMemoryForecastRepository();
        var useCases = new ForecastUseCases(
            new StubAnalyticsClient(), repository, new StubForecastHistoryReader());
        var request = new CreateForecastRequest(
            "SKU-001", "sku_001", 4, "units",
            [new WeeklyDemandInput(new DateOnly(2026, 9, 28), 10)]);

        var result = await useCases.CreateAsync(request);

        Assert.Equal("SKU-001", result.Sku);
        Assert.Equal(4, result.HorizonWeeks);
        Assert.Equal("xgboost", result.Method);
        Assert.Equal("xgb-dataset-1", result.ModelVersion);
        Assert.Equal("dataset-1", result.DatasetVersion);
        Assert.Equal(4, result.Forecasts.Count);
        Assert.Single(repository.Items);
        Assert.NotNull(result.Selection);
        Assert.Equal(3, result.Selection.ValidationFolds);
        Assert.Equal(15, result.Selection.CandidateWape);
        var stored = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<Forecast>(MongoDB.Bson.BsonExtensionMethods.ToBson(repository.Items[0]));
        Assert.Equal(result.Selection.Reason, stored.Selection!.Reason);
    }

    [Fact]
    public async Task GenerateRejectsInsufficientRegisteredHistoryBeforeCallingAnalytics()
    {
        var repository = new InMemoryForecastRepository();
        var useCases = new ForecastUseCases(new StubAnalyticsClient(), repository, new StubForecastHistoryReader());
        var error = await Assert.ThrowsAsync<ArgumentException>(() => useCases.GenerateAsync("p1"));
        Assert.Contains("cuatro semanas", error.Message);
        Assert.Empty(repository.Items);
    }

    private sealed class StubAnalyticsClient : IAnalyticsClient
    {
        public Task<AnalyticsForecast> PredictAsync(AnalyticsForecastRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalyticsForecast(
                request.Sku, new DateOnly(2026, 9, 28), 4, "units", "xgboost",
                "xgb-dataset-1", "dataset-1", "ready",
                Enumerable.Range(1, 4)
                    .Select(index => new AnalyticsWeeklyForecast(
                        new DateOnly(2026, 9, 28).AddDays(index * 7), 10 + index))
                    .ToArray(), new ForecastSelection { HistoryWeeks = 40, ValidationFolds = 3,
                        CandidateWins = 2, BaselineWape = 20, CandidateWape = 15,
                        RelativeWapeImprovement = 0.25, Reason = "Comparación temporal." }));

        public Task<AnalyticsEvaluation> EvaluateAsync(AnalyticsEvaluationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class InMemoryForecastRepository : IForecastRepository
    {
        public List<Forecast> Items { get; } = [];
        public Task<PageData<Forecast>> ListAsync(int skip, int take, string? search, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PageData<Forecast>(Items.Skip(skip).Take(take).ToArray(), Items.Count));
        public Task CreateAsync(Forecast forecast, CancellationToken cancellationToken = default)
        {
            Items.Add(forecast);
            return Task.CompletedTask;
        }
    }

    private sealed class StubForecastHistoryReader : IForecastHistoryReader
    {
        public Task<ForecastHistory?> GetAsync(string productId, CancellationToken cancellationToken = default) =>
            Task.FromResult<ForecastHistory?>(new ForecastHistory(
                "SKU-001",
                [new WeeklyDemandInput(new DateOnly(2026, 9, 28), 10)]));
    }
}
