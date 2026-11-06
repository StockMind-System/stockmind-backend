using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Sales.Application;
using StockMind.Application.Common;
using StockMind.Identity.Application;

namespace StockMind.Sales.Api.Controllers;

[ApiController, Route("api/ventas")]
public sealed class SalesController(ISaleUseCases useCases) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.SalesView)]
    public Task<PagedResponse<SaleResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken ct = default) => useCases.ListAsync(page, pageSize, ct);
    [HttpPost, Authorize(Policy = StockMindPermissions.SalesCreate)] public async Task<ActionResult<SaleResponse>> Create(CreateSaleRequest request, CancellationToken ct) =>
        Ok(await useCases.CreateAsync(request, ct));
}

