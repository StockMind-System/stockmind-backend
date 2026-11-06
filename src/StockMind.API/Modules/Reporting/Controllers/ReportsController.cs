using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Reporting.Application;
using StockMind.Identity.Application;

namespace StockMind.Reporting.Api.Controllers;

[ApiController, Route("api/reportes")]
public sealed class ReportsController(IReportUseCases useCases) : ControllerBase
{
    [HttpGet("resumen"), Authorize(Policy = StockMindPermissions.ReportsView)]
    public Task<ReportSummaryResponse> Summary(CancellationToken ct) => useCases.GetSummaryAsync(ct);
}

