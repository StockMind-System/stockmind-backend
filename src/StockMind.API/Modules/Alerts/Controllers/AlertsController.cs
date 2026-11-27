using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Alerts.Application;
using StockMind.Application.Common;
using StockMind.Identity.Application;

namespace StockMind.Alerts.Api.Controllers;

[ApiController, Route("api/alertas")]
public sealed class AlertsController(IAlertUseCases useCases) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.AlertsView)]
    public Task<PagedResponse<ReplenishmentAlertResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null, CancellationToken ct = default) => useCases.ListAsync(page, pageSize, ct, search);
}

