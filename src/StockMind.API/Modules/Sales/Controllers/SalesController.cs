using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Sales.Application;
using StockMind.Application.Common;
using StockMind.Identity.Application;
using System.Security.Claims;

namespace StockMind.Sales.Api.Controllers;

[ApiController, Route("api/ventas")]
public sealed class SalesController(ISaleUseCases useCases) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.SalesView)]
    public Task<PagedResponse<SaleResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken ct = default) => useCases.ListAsync(page, pageSize, ct);
    [HttpPost, Authorize(Policy = StockMindPermissions.SalesCreate)]
    public async Task<ActionResult<SaleResponse>> Create(CreateSaleRequest request, CancellationToken ct) =>
        Ok(await useCases.CreateAsync(request,
            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")
                ?? throw new UnauthorizedAccessException("El token no identifica al usuario."),
            Request.Headers["Idempotency-Key"].Count == 1 ? Request.Headers["Idempotency-Key"].ToString() : null, ct));
}

