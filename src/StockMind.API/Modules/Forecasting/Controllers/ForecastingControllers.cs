using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Forecasting.Application;
using StockMind.Application.Common;
using StockMind.Identity.Application;

namespace StockMind.Forecasting.Api.Controllers;

[ApiController, Route("api/predicciones")]
public sealed class ForecastsController(IForecastUseCases useCases) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.ForecastView)]
    public Task<PagedResponse<ForecastResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null,
        CancellationToken ct = default) => useCases.ListAsync(page, pageSize, search, ct);
    [HttpPost, Authorize(Policy = StockMindPermissions.ForecastCreate)]
    public async Task<ActionResult<ForecastResponse>> Create(CreateForecastRequest request, CancellationToken ct) =>
        Ok(await useCases.CreateAsync(request, ct));

    [HttpPost("generate/{productId}"), Authorize(Policy = StockMindPermissions.ForecastCreate)]
    public async Task<ActionResult<ForecastResponse>> Generate(string productId, CancellationToken ct) =>
        Ok(await useCases.GenerateAsync(productId, ct));
}

[ApiController, Route("api/evaluaciones")]
public sealed class EvaluationsController(IEvaluationUseCases useCases) : ControllerBase
{
    [HttpGet("estado"), Authorize(Policy = StockMindPermissions.AnalyticsView)]
    public AutomaticEvaluationStatus Status([FromServices] IAutomaticEvaluationStatusReader status) => status.Read();

    [HttpGet, Authorize(Policy = StockMindPermissions.AnalyticsView)]
    public Task<PagedResponse<ModelEvaluationResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null,
        CancellationToken ct = default) => useCases.ListAsync(page, pageSize, search, ct);
    [HttpPost, Authorize(Policy = StockMindPermissions.AnalyticsCreate)] public async Task<ActionResult<ModelEvaluationResponse>> Create(EvaluateModelRequest request, CancellationToken ct) =>
        Ok(await useCases.CreateAsync(request, ct));
}

