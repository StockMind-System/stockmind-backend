using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Reporting.Application;
using StockMind.Identity.Application;
using System.Security.Claims;
using StockMind.Application.Common;

namespace StockMind.Reporting.Api.Controllers;

[ApiController, Route("api/reportes")]
public sealed class ReportsController(IReportUseCases useCases, OperationalMeasurementUseCases measurements) : ControllerBase
{
    [HttpGet("resumen"), Authorize(Policy = StockMindPermissions.ReportsView)]
    public Task<ReportSummaryResponse> Summary(CancellationToken ct) => useCases.GetSummaryAsync(ct);

    [HttpGet("mediciones"), Authorize(Policy = StockMindPermissions.ReportsView)]
    public Task<PagedResponse<MeasurementResponse>> Measurements(
        [FromQuery] string? study, [FromQuery] string? scope, [FromQuery] bool? synthetic,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10, CancellationToken ct = default) =>
        measurements.ListAsync(study, scope, synthetic, page, pageSize, ct);

    [HttpPost("mediciones"), Authorize(Policy = StockMindPermissions.ReportsView)]
    [Authorize(Policy = StockMindPermissions.InventoryCreate)]
    public Task<MeasurementResponse> CreateMeasurement(MeasurementRequest request, CancellationToken ct) =>
        measurements.CreateAsync(request,
            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? string.Empty,
            Request.Headers["Idempotency-Key"].FirstOrDefault(), ct);
}

