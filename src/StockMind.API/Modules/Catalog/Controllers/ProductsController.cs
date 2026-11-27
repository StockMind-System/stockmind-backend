using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Catalog.Application;
using StockMind.Application.Common;
using StockMind.Identity.Application;

namespace StockMind.Catalog.Api.Controllers;

[ApiController, Route("api/productos")]
public sealed class ProductsController(IProductUseCases useCases) : ControllerBase
{
    [HttpGet("categorias"), Authorize(Policy = StockMindPermissions.ProductsView)]
    public Task<IReadOnlyList<CategoryDto>> Categories(CancellationToken ct) => useCases.ListCategoriesAsync(ct);

    [HttpGet, Authorize(Policy = StockMindPermissions.ProductsView)]
    public Task<PagedResponse<ProductDto>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null,
        CancellationToken ct = default) => useCases.ListAsync(page, pageSize, search, ct);

    [HttpGet("{id}"), Authorize(Policy = StockMindPermissions.ProductsView)]
    public async Task<ActionResult<ProductDto>> Get(string id, CancellationToken ct) =>
        await useCases.GetAsync(id, ct) is { } item ? Ok(item) : NotFound();

    [HttpPost, Authorize(Policy = StockMindPermissions.ProductsCreate)]
    public async Task<ActionResult<ProductDto>> Create(SaveProductRequest request, CancellationToken ct)
    {
        var item = await useCases.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = item.Id }, item);
    }

    [HttpDelete("{id}"), Authorize(Policy = StockMindPermissions.ProductsDeactivate)]
    public async Task<IActionResult> Delete(string id, CancellationToken ct) =>
        await useCases.DeleteAsync(id, ct) ? NoContent() : NotFound();

    [HttpPatch("{id}/replenishment"), Authorize(Policy = StockMindPermissions.ProductsCreate)]
    public async Task<ActionResult<ProductDto>> UpdateReplenishment(string id, UpdateReplenishmentRequest request, CancellationToken ct) =>
        await useCases.UpdateReplenishmentAsync(id, request, ct) is { } item ? Ok(item) : NotFound();
}

