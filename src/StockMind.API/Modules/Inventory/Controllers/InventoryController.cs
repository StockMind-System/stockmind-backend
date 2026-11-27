using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Inventory.Application;
using StockMind.Application.Common;
using StockMind.Identity.Application;
using System.Security.Claims;

namespace StockMind.Inventory.Api.Controllers;

[ApiController, Route("api/inventario")]
public sealed class InventoryController(IInventoryUseCases useCases) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.InventoryView)]
    public Task<PagedResponse<InventoryMovementResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? productId = null, [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null, [FromQuery] string? state = null,
        [FromQuery] string? search = null, CancellationToken ct = default) =>
        useCases.ListAsync(page, pageSize, ct, new HistoryFilter(productId, from, to, state, search));

    [HttpPost, Authorize(Policy = StockMindPermissions.InventoryCreate)]
    public async Task<IActionResult> Register(RegisterInventoryMovementRequest request, CancellationToken ct)
    {
        await useCases.RegisterAsync(request,
            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")
                ?? throw new UnauthorizedAccessException("El token no identifica al usuario."),
            Request.Headers["Idempotency-Key"].Count == 1 ? Request.Headers["Idempotency-Key"].ToString() : null, ct);
        return Accepted();
    }
}

