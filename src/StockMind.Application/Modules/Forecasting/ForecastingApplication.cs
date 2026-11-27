using StockMind.Forecasting.Domain.Entities;
using StockMind.Application.Common;
using StockMind.SharedKernel.Exceptions;

namespace StockMind.Forecasting.Application;

public sealed record WeeklyDemandInput(DateOnly WeekStart, double Demand);
public sealed record ForecastHistory(string Sku, IReadOnlyCollection<WeeklyDemandInput> Weeks);
public sealed record CreateForecastRequest(
    string Sku, string ModelName, int HorizonWeeks, string Unit,
    IReadOnlyCollection<WeeklyDemandInput> History);
public sealed record AnalyticsWeeklyDemandInput(DateOnly WeekStart, double Demand);
public sealed record AnalyticsForecastRequest(
    string Sku, string ModelName, int HorizonWeeks, string Unit,
    IReadOnlyCollection<AnalyticsWeeklyDemandInput> History);
public sealed record AnalyticsWeeklyForecast(DateOnly WeekStart, double PredictedDemand);
public sealed record AnalyticsForecast(
    string Sku, DateOnly CutoffDate, int HorizonWeeks, string Unit, string Method,
    string ModelVersion, string DatasetVersion, string Status,
    IReadOnlyCollection<AnalyticsWeeklyForecast> Forecasts, ForecastSelection? Selection = null);
public sealed record EvaluateModelRequest(
    IReadOnlyCollection<double> YTrue,
    IReadOnlyCollection<double> YPred,
    string Model = "demand_model");
public sealed record AnalyticsEvaluationRequest(
    IReadOnlyCollection<double> YTrue,
    IReadOnlyCollection<double> YPred);
public sealed record AnalyticsEvaluation(
    double Mae, double Rmse, double? Wape, double? R2, string? Reason);

public sealed record ForecastResponse(
    string Id, string Sku, DateOnly CutoffDate, int HorizonWeeks, string Unit,
    string Method, string ModelVersion, string DatasetVersion, string Status,
    IReadOnlyCollection<WeeklyForecastResponse> Forecasts, DateTime CreatedAtUtc, ForecastSelection? Selection = null);
public sealed record WeeklyForecastResponse(DateOnly WeekStart, double PredictedDemand);
public sealed record ModelEvaluationResponse(
    string Id, string Model, double Mae, double Rmse, double? Wape,
    double? R2, string? Reason, DateTime EvaluatedAtUtc,
    string? Sku = null, string? ProductName = null, string? EvaluationKind = null,
    string? DataOrigin = null, string? Method = null, string? ModelVersion = null,
    string? DatasetVersion = null, string? ForecastId = null, DateOnly? TrainingCutoffDate = null,
    IReadOnlyCollection<EvaluationWeek>? Weeks = null);

public interface IAnalyticsClient
{
    Task<AnalyticsForecast> PredictAsync(AnalyticsForecastRequest request, CancellationToken cancellationToken = default);
    Task<AnalyticsEvaluation> EvaluateAsync(AnalyticsEvaluationRequest request, CancellationToken cancellationToken = default);
}
public interface IForecastRepository
{
    Task<PageData<Forecast>> ListAsync(int skip, int take, string? search, CancellationToken cancellationToken = default);
    Task CreateAsync(Forecast forecast, CancellationToken cancellationToken = default);
}
public interface IForecastHistoryReader
{
    Task<ForecastHistory?> GetAsync(string productId, CancellationToken cancellationToken = default);
}
public interface IEvaluationRepository
{
    Task<PageData<ModelEvaluation>> ListAsync(int skip, int take, string? search, CancellationToken cancellationToken = default);
    Task CreateAsync(ModelEvaluation evaluation, CancellationToken cancellationToken = default);
}
public interface IForecastUseCases
{
    Task<PagedResponse<ForecastResponse>> ListAsync(int page = 1, int pageSize = 10, string? search = null, CancellationToken cancellationToken = default);
    Task<ForecastResponse> CreateAsync(CreateForecastRequest request, CancellationToken cancellationToken = default);
    Task<ForecastResponse> GenerateAsync(string productId, CancellationToken cancellationToken = default);
}
public interface IEvaluationUseCases
{
    Task<PagedResponse<ModelEvaluationResponse>> ListAsync(int page = 1, int pageSize = 10, string? search = null, CancellationToken cancellationToken = default);
    Task<ModelEvaluationResponse> CreateAsync(EvaluateModelRequest request, CancellationToken cancellationToken = default);
}

public sealed class ForecastUseCases(
    IAnalyticsClient client,
    IForecastRepository repository,
    IForecastHistoryReader historyReader) : IForecastUseCases
{
    public async Task<PagedResponse<ForecastResponse>> ListAsync(int page = 1, int pageSize = 10, string? search = null, CancellationToken ct = default)
    {
        var normalized = Pagination.Normalize(page, pageSize, search);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, normalized.Search, ct);
        return Pagination.Create(data.Items.Select(ToResponse).ToArray(), normalized.Page, normalized.PageSize, data.TotalItems);
    }
    public async Task<ForecastResponse> CreateAsync(CreateForecastRequest request, CancellationToken ct = default)
    {
        if (request.History is null || request.History.Count == 0)
            throw new ArgumentException("El historial semanal es obligatorio.", nameof(request));

        var analyticsRequest = new AnalyticsForecastRequest(
            request.Sku, request.ModelName, request.HorizonWeeks, request.Unit,
            request.History.Select(x => new AnalyticsWeeklyDemandInput(x.WeekStart, x.Demand)).ToArray());
        var response = await client.PredictAsync(analyticsRequest, ct);
        var forecast = new Forecast
        {
            Sku = response.Sku,
            CutoffDate = response.CutoffDate,
            HorizonWeeks = response.HorizonWeeks,
            Unit = response.Unit,
            Method = response.Method,
            ModelVersion = response.ModelVersion,
            DatasetVersion = response.DatasetVersion,
            Status = response.Status,
            Selection = response.Selection,
            Forecasts = response.Forecasts.Select(x => new WeeklyForecast
            {
                WeekStart = x.WeekStart,
                PredictedDemand = x.PredictedDemand
            }).ToList()
        };
        await repository.CreateAsync(forecast, ct);
        return ToResponse(forecast);
    }

    public async Task<ForecastResponse> GenerateAsync(string productId, CancellationToken ct = default)
    {
        var history = await historyReader.GetAsync(productId, ct)
            ?? throw new NotFoundException("Producto no encontrado.");
        if (history.Weeks.Count < 4)
            throw new ArgumentException("Se requieren al menos cuatro semanas completas de ventas registradas para calcular un pronóstico.");
        return await CreateAsync(new CreateForecastRequest(
            history.Sku, "demand_model", 4, "units", history.Weeks), ct);
    }

    private static ForecastResponse ToResponse(Forecast value) => new(
        value.Id, value.Sku, value.CutoffDate, value.HorizonWeeks, value.Unit,
        value.Method, value.ModelVersion, value.DatasetVersion, value.Status,
        value.Forecasts.Select(x => new WeeklyForecastResponse(x.WeekStart, x.PredictedDemand)).ToArray(),
        value.FechaUtc, value.Selection);
}

public sealed class EvaluationUseCases(IAnalyticsClient client, IEvaluationRepository repository) : IEvaluationUseCases
{
    public async Task<PagedResponse<ModelEvaluationResponse>> ListAsync(int page = 1, int pageSize = 10, string? search = null, CancellationToken ct = default)
    {
        var normalized = Pagination.Normalize(page, pageSize, search);
        var data = await repository.ListAsync(normalized.Skip, normalized.PageSize, normalized.Search, ct);
        return Pagination.Create(data.Items.Select(ToResponse).ToArray(), normalized.Page, normalized.PageSize, data.TotalItems);
    }
    public async Task<ModelEvaluationResponse> CreateAsync(EvaluateModelRequest request, CancellationToken ct = default)
    {
        if (request.YTrue is null || request.YPred is null ||
            request.YTrue.Count == 0 || request.YTrue.Count != request.YPred.Count)
            throw new ArgumentException("Los valores reales y predichos deben tener la misma longitud no vacia.", nameof(request));

        var response = await client.EvaluateAsync(
            new AnalyticsEvaluationRequest(request.YTrue, request.YPred), ct);
        var evaluation = new ModelEvaluation
        {
            Modelo = request.Model,
            Mae = response.Mae, Rmse = response.Rmse, Wape = response.Wape,
            R2 = response.R2, Reason = response.Reason
        };
        await repository.CreateAsync(evaluation, ct);
        return ToResponse(evaluation);
    }

    private static ModelEvaluationResponse ToResponse(ModelEvaluation value) => new(
        value.Id, value.Modelo, value.Mae, value.Rmse, value.Wape,
        value.R2, value.Reason, value.FechaUtc, value.Sku, value.ProductName, value.EvaluationKind,
        value.DataOrigin, value.Method, value.ModelVersion, value.DatasetVersion, value.ForecastId,
        value.TrainingCutoffDate, value.Weeks);
}


