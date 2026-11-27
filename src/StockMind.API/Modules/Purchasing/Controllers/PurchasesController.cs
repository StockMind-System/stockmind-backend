using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Application.Common;
using StockMind.Identity.Application;
using StockMind.Purchasing.Application;

namespace StockMind.Purchasing.Api.Controllers;

[ApiController, Route("api/compras")]
public sealed class PurchasesController(IPurchaseUseCases useCases) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.PurchasesView)]
    public Task<PagedResponse<PurchaseResponse>> List(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] string? productId = null, [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null, [FromQuery] string? state = null,
        [FromQuery] string? search = null, CancellationToken ct = default) =>
        useCases.ListAsync(page, pageSize, ct, new HistoryFilter(productId, from, to, state, search));

    [HttpPost, Authorize(Policy = StockMindPermissions.PurchasesCreate)]
    public async Task<ActionResult<PurchaseResponse>> Create(CreatePurchaseRequest request, CancellationToken ct) =>
        Ok(await useCases.CreateAsync(request, UserId(), ct));

    [HttpPatch("{id}/approve"), Authorize(Policy = StockMindPermissions.PurchasesReview)]
    public async Task<ActionResult<PurchaseResponse>> Approve(string id, ReviewPurchaseRequest request, CancellationToken ct) =>
        Ok(await useCases.ApproveAsync(id, UserId(), request.Reason, ct));

    [HttpPatch("{id}/reject"), Authorize(Policy = StockMindPermissions.PurchasesReview)]
    public async Task<ActionResult<PurchaseResponse>> Reject(string id, ReviewPurchaseRequest request, CancellationToken ct) =>
        Ok(await useCases.RejectAsync(id, UserId(), request.Reason, ct));

    [HttpPatch("{id}/receive"), Authorize(Policy = StockMindPermissions.PurchasesReceive)]
    public async Task<ActionResult<PurchaseResponse>> Receive(string id, CancellationToken ct) =>
        Ok(await useCases.ReceiveAsync(id, UserId(), ct));

    private string UserId() => User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue("sub")
        ?? throw new UnauthorizedAccessException("El token no identifica al usuario.");
}
