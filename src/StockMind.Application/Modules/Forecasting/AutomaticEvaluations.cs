using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockMind.Forecasting.Domain.Entities;

namespace StockMind.Forecasting.Application;

public sealed record AutomaticEvaluationInput(string Sku, string ProductName, string DataOrigin,
    IReadOnlyList<WeeklyDemandInput> Weeks);
public sealed record AutomaticEvaluationRun(int Created, int Unchanged, int InsufficientHistory, int WaitingForecasts, int InvalidForecasts);
public sealed record AutomaticEvaluationStatus(string State, DateTime? StartedAtUtc = null,
    DateTime? FinishedAtUtc = null, AutomaticEvaluationRun? Result = null, string? Message = null);
public interface IAutomaticEvaluationStatusReader { AutomaticEvaluationStatus Read(); }
public interface IAutomaticEvaluationStore
{
    Task<IReadOnlyList<AutomaticEvaluationInput>> ReadBatchAsync(DateTime closedBeforeUtc, int skip, int take, CancellationToken ct);
    Task<IReadOnlyList<Forecast>> ReadForecastBatchAsync(string sku, DateOnly since, DateOnly before, int skip, int take, CancellationToken ct);
    Task<bool> ExistsAsync(string id, CancellationToken ct);
    Task<bool> TryInsertAsync(ModelEvaluation evaluation, CancellationToken ct);
}

// Python trains and calculates metrics. This case only selects closed periods,
// coordinates the existing contracts and records reproducible comparisons.
public sealed class AutomaticEvaluationUseCase(IAutomaticEvaluationStore store, IAnalyticsClient client, TimeProvider? clock = null)
{
    public const string ProtocolVersion = "automatic-sales-v1";
    private const int Horizon = 4;
    private const int BatchSize = 25;

    public async Task<AutomaticEvaluationRun> RunAsync(CancellationToken ct = default)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var closedBefore = now.Date.AddDays(-((7 + (now.DayOfWeek - DayOfWeek.Monday)) % 7));
        var created = 0; var unchanged = 0; var insufficient = 0; var waiting = 0; var invalid = 0;
        for (var skip = 0; ; skip += BatchSize)
        {
            var inputs = await store.ReadBatchAsync(closedBefore, skip, BatchSize, ct);
            foreach (var input in inputs)
            {
                ct.ThrowIfCancellationRequested();
                var weeks = input.Weeks.OrderBy(week => week.WeekStart).ToArray();
                if (!ValidHistory(weeks, closedBefore)) { insufficient++; continue; }
                if (weeks.Length >= Horizon + 4)
                {
                    var id = Identity(new { ProtocolVersion, input.Sku, input.DataOrigin, weeks });
                    if (await store.ExistsAsync(id, ct)) unchanged++;
                    else
                    {
                        var train = weeks[..^Horizon];
                        var test = weeks[^Horizon..];
                        var prediction = await client.PredictAsync(new AnalyticsForecastRequest(
                            input.Sku, "demand_model", Horizon, "units",
                            train.Select(week => new AnalyticsWeeklyDemandInput(week.WeekStart, week.Demand)).ToArray()), ct);
                        ValidatePrediction(prediction, input.Sku, train[^1].WeekStart, test.Select(week => week.WeekStart).ToArray());
                        var evaluation = await EvaluateAsync(id, input, "historical_backtest", prediction.Method,
                            prediction.ModelVersion, prediction.DatasetVersion, null, prediction.CutoffDate,
                            test.Select((week, index) => new EvaluationWeek(week.WeekStart, week.Demand,
                                prediction.Forecasts.ElementAt(index).PredictedDemand)).ToArray(), now, ct);
                        if (await store.TryInsertAsync(evaluation, ct)) created++; else unchanged++;
                    }
                }
                else insufficient++;

                for (var forecastSkip = 0; ; forecastSkip += BatchSize)
                {
                    var forecasts = await store.ReadForecastBatchAsync(input.Sku, weeks[0].WeekStart,
                        DateOnly.FromDateTime(closedBefore), forecastSkip, BatchSize, ct);
                    foreach (var forecast in forecasts)
                    {
                        var expected = Enumerable.Range(1, forecast.HorizonWeeks is > 0 and <= 52 ? forecast.HorizonWeeks : 0)
                            .Select(index => forecast.CutoffDate.AddDays(7 * index)).ToArray();
                        var series = forecast.Forecasts.OrderBy(week => week.WeekStart).ToArray();
                        if (expected.Length == 0 || forecast.Status != "valid" || forecast.Unit != "units" ||
                            forecast.Method is not ("xgboost" or "moving_average_4") ||
                            string.IsNullOrWhiteSpace(forecast.ModelVersion) || string.IsNullOrWhiteSpace(forecast.DatasetVersion) ||
                            !series.Select(week => week.WeekStart).SequenceEqual(expected) ||
                            series.Any(week => !double.IsFinite(week.PredictedDemand) || week.PredictedDemand < 0) ||
                            forecast.FechaUtc > expected[0].ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
                        { invalid++; continue; }
                        if (expected[^1].AddDays(7) > DateOnly.FromDateTime(closedBefore)) { waiting++; continue; }
                        var actual = weeks.ToDictionary(week => week.WeekStart, week => week.Demand);
                        if (expected.Any(week => !actual.ContainsKey(week))) { invalid++; continue; }
                        var pairs = series.Select(week => new EvaluationWeek(week.WeekStart, actual[week.WeekStart], week.PredictedDemand)).ToArray();
                        var id = Identity(new { ProtocolVersion, input.Sku, forecast.Id, forecast.ModelVersion, forecast.DatasetVersion, pairs });
                        if (await store.ExistsAsync(id, ct)) { unchanged++; continue; }
                        var evaluation = await EvaluateAsync(id, input, "observed_forecast", forecast.Method,
                            forecast.ModelVersion, forecast.DatasetVersion, forecast.Id, forecast.CutoffDate, pairs, now, ct);
                        if (await store.TryInsertAsync(evaluation, ct)) created++; else unchanged++;
                    }
                    if (forecasts.Count < BatchSize) break;
                }
            }
            if (inputs.Count < BatchSize) break;
        }
        return new(created, unchanged, insufficient, waiting, invalid);
    }

    private async Task<ModelEvaluation> EvaluateAsync(string id, AutomaticEvaluationInput input, string kind,
        string method, string modelVersion, string datasetVersion, string? forecastId, DateOnly cutoff,
        EvaluationWeek[] pairs, DateTime now, CancellationToken ct)
    {
        var result = await client.EvaluateAsync(new AnalyticsEvaluationRequest(
            pairs.Select(pair => pair.Actual).ToArray(), pairs.Select(pair => pair.Predicted).ToArray()), ct);
        if (!double.IsFinite(result.Mae) || result.Mae < 0 || !double.IsFinite(result.Rmse) || result.Rmse < 0 ||
            result.Wape is { } wape && (!double.IsFinite(wape) || wape < 0) || result.R2 is { } r2 && !double.IsFinite(r2))
            throw new InvalidOperationException("El servicio analítico devolvió métricas inválidas.");
        return new ModelEvaluation
        {
            Id = id, Modelo = "demand_model", Mae = result.Mae, Rmse = result.Rmse, Wape = result.Wape,
            R2 = result.R2, Reason = result.Reason, FechaUtc = now,
            Sku = input.Sku, ProductName = input.ProductName, EvaluationKind = kind, DataOrigin = input.DataOrigin,
            Method = method, ModelVersion = modelVersion, DatasetVersion = datasetVersion,
            ForecastId = forecastId, TrainingCutoffDate = cutoff, Weeks = pairs.ToList()
        };
    }

    private static bool ValidHistory(WeeklyDemandInput[] weeks, DateTime closedBefore) => weeks.Length > 0 &&
        weeks.All(week => double.IsFinite(week.Demand) && week.Demand >= 0 &&
            week.WeekStart.DayOfWeek == DayOfWeek.Monday && week.WeekStart.AddDays(7) <= DateOnly.FromDateTime(closedBefore)) &&
        weeks.Select((week, index) => week.WeekStart == weeks[0].WeekStart.AddDays(7 * index)).All(value => value);

    private static void ValidatePrediction(AnalyticsForecast prediction, string sku, DateOnly cutoff, DateOnly[] expected)
    {
        if (prediction.Sku != sku || prediction.CutoffDate != cutoff || prediction.Unit != "units" ||
            prediction.Status != "valid" || prediction.HorizonWeeks != expected.Length ||
            prediction.Method is not ("xgboost" or "moving_average_4") ||
            string.IsNullOrWhiteSpace(prediction.ModelVersion) || string.IsNullOrWhiteSpace(prediction.DatasetVersion) ||
            !prediction.Forecasts.Select(week => week.WeekStart).SequenceEqual(expected) ||
            prediction.Forecasts.Any(week => !double.IsFinite(week.PredictedDemand) || week.PredictedDemand < 0))
            throw new InvalidOperationException("El servicio analítico devolvió un pronóstico incompatible con el periodo de prueba.");
    }

    private static string Identity(object input) => "auto-eval-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(input)))).ToLower(CultureInfo.InvariantCulture);
}
