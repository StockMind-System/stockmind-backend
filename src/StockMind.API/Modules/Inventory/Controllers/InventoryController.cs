using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Inventory.Application;
using StockMind.Application.Common;
using StockMind.Identity.Application;

namespace StockMind.Inventory.Api.Controllers;

[ApiController, Route("api/inventario")]
public sealed class InventoryController(IInventoryUseCases useCases) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.InventoryView)]
    public Task<PagedResponse<InventoryMovementResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken ct = default) => useCases.ListAsync(page, pageSize, ct);

    [HttpPost, Authorize(Policy = StockMindPermissions.InventoryCreate)]
    public async Task<IActionResult> Register(RegisterInventoryMovementRequest request, CancellationToken ct)
    {
        await useCases.RegisterAsync(request, ct);
        return Accepted();
    }
}

