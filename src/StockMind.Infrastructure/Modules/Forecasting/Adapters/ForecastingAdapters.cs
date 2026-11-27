using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using StockMind.Forecasting.Application;
using StockMind.Forecasting.Domain.Entities;
using StockMind.Infrastructure.Persistence;
using StockMind.Application.Common;
using MongoDB.Bson;
using System.Text.RegularExpressions;
using StockMind.Catalog.Domain.Entities;
using StockMind.Sales.Domain.Entities;

namespace StockMind.Forecasting.Infrastructure.Adapters;

internal sealed class AnalyticsClient(HttpClient httpClient) : IAnalyticsClient
{
    private static readonly JsonSerializerOptions AnalyticsJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public async Task<AnalyticsForecast> PredictAsync(AnalyticsForecastRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "api/v1/prediction/predict", request, AnalyticsJson, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AnalyticsForecast>(AnalyticsJson, ct)
            ?? throw new InvalidOperationException("Analytics devolvio una respuesta vacia.");
    }

    public async Task<AnalyticsEvaluation> EvaluateAsync(AnalyticsEvaluationRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "api/v1/evaluation/evaluate", request, AnalyticsJson, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AnalyticsEvaluation>(AnalyticsJson, ct)
            ?? throw new InvalidOperationException("Analytics devolvio una respuesta vacia.");
    }
}

internal sealed class ForecastHistoryReader(IMongoDatabase database) : IForecastHistoryReader
{
    public async Task<ForecastHistory?> GetAsync(string productId, CancellationToken ct = default)
    {
        var product = await database.GetCollection<Product>("productos")
            .Find(item => item.Id == productId && item.Activo).FirstOrDefaultAsync(ct);
        if (product is null) return null;
        var cutoff = DateTime.UtcNow.Date;
        var currentWeek = StartOfWeek(cutoff);
        var start = currentWeek.AddDays(-7 * 52);
        var sales = await database.GetCollection<Sale>("ventas")
            .Find(sale => sale.FechaUtc >= start && sale.FechaUtc < currentWeek).ToListAsync(ct);
        var demandByWeek = sales.SelectMany(sale => sale.Detalles
                .Where(detail => detail.ProductoId == productId)
                .Select(detail => new { sale.FechaUtc, detail.Cantidad }))
            .GroupBy(item => StartOfWeek(item.FechaUtc))
            .ToDictionary(group => group.Key, group => (double)group.Sum(item => item.Cantidad));
        var firstWeek = demandByWeek.Count == 0 ? currentWeek : demandByWeek.Keys.Min().AddDays(7);
        var weeks = Enumerable.Range(0, Math.Max(0, (currentWeek - firstWeek).Days / 7))
            .Select(offset => firstWeek.AddDays(7 * offset))
            .Select(week => new WeeklyDemandInput(
                DateOnly.FromDateTime(week), demandByWeek.GetValueOrDefault(week)))
            .ToArray();
        return new ForecastHistory(product.Sku, weeks);
    }

    private static DateTime StartOfWeek(DateTime value)
    {
        var difference = (7 + (value.DayOfWeek - DayOfWeek.Monday)) % 7;
        return value.Date.AddDays(-difference);
    }
}

internal sealed class ForecastRepository(IMongoDatabase database) : IForecastRepository
{
    private IMongoCollection<Forecast> Collection => database.GetCollection<Forecast>("predicciones");
    public async Task<PageData<Forecast>> ListAsync(int skip, int take, string? search, CancellationToken ct = default)
    {
        var filter = Builders<Forecast>.Filter.Empty;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var regex = new BsonRegularExpression(Regex.Escape(search), "i");
            filter = Builders<Forecast>.Filter.Or(
                Builders<Forecast>.Filter.Regex(x => x.Sku, regex),
                Builders<Forecast>.Filter.Regex(x => x.Method, regex),
                Builders<Forecast>.Filter.Regex(x => x.Status, regex));
        }
        var itemsTask = Collection.Find(filter).SortByDescending(x => x.FechaUtc).Skip(skip).Limit(take).ToListAsync(ct);
        var totalTask = Collection.CountDocumentsAsync(filter, cancellationToken: ct);
        await Task.WhenAll(itemsTask, totalTask);
        return new PageData<Forecast>(itemsTask.Result, totalTask.Result);
    }
    public Task CreateAsync(Forecast forecast, CancellationToken ct = default) =>
        Collection.InsertOneAsync(forecast, cancellationToken: ct);
}

internal sealed class EvaluationRepository(IMongoDatabase database) : IEvaluationRepository
{
    private IMongoCollection<ModelEvaluation> Collection => database.GetCollection<ModelEvaluation>("evaluaciones_modelo");
    public async Task<PageData<ModelEvaluation>> ListAsync(int skip, int take, string? search, CancellationToken ct = default)
    {
        var filter = Builders<ModelEvaluation>.Filter.Empty;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var regex = new BsonRegularExpression(Regex.Escape(search), "i");
            filter = Builders<ModelEvaluation>.Filter.Or(
                Builders<ModelEvaluation>.Filter.Regex(x => x.Modelo, regex),
                Builders<ModelEvaluation>.Filter.Regex(x => x.Sku, regex));
        }
        var itemsTask = Collection.Find(filter).SortByDescending(x => x.FechaUtc).ThenBy(x => x.Sku).ThenBy(x => x.Id).Skip(skip).Limit(take).ToListAsync(ct);
        var totalTask = Collection.CountDocumentsAsync(filter, cancellationToken: ct);
        await Task.WhenAll(itemsTask, totalTask);
        return new PageData<ModelEvaluation>(itemsTask.Result, totalTask.Result);
    }
    public Task CreateAsync(ModelEvaluation evaluation, CancellationToken ct = default) =>
        Collection.InsertOneAsync(evaluation, cancellationToken: ct);
}

public static class DependencyInjection
{
    public static IServiceCollection AddForecastingInfrastructure(
        this IServiceCollection services, IConfiguration configuration)
    {
        var baseUrl = configuration["Analytics:BaseUrl"] ?? "http://localhost:8000";
        services.AddHttpClient<IAnalyticsClient, AnalyticsClient>(client =>
        {
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddScoped<IForecastRepository, ForecastRepository>();
        services.AddScoped<IEvaluationRepository, EvaluationRepository>();
        services.AddScoped<IForecastHistoryReader, ForecastHistoryReader>();
        services.AddScoped<IAutomaticEvaluationStore, AutomaticEvaluationStore>();
        services.AddScoped<AutomaticEvaluationUseCase>();
        services.Configure<AutomaticEvaluationOptions>(configuration.GetSection("AutomaticEvaluation"));
        services.AddSingleton<AutomaticEvaluationStatusState>();
        services.AddSingleton<IAutomaticEvaluationStatusReader>(provider => provider.GetRequiredService<AutomaticEvaluationStatusState>());
        services.AddHostedService<AutomaticEvaluationWorker>();
        return services;
    }
}

