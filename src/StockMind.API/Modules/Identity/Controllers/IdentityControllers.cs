using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockMind.Identity.Application;
using StockMind.Application.Common;

namespace StockMind.Identity.Api.Controllers;

[ApiController, Route("api/auth")]
public sealed class AuthController(
    ILoginUseCase login,
    ILogoutUseCase logout,
    IRenewSessionUseCase renewSession) : ControllerBase
{
    [HttpPost("login"), AllowAnonymous]
    public Task<AuthResponse> Login(LoginRequest request, CancellationToken ct) => login.LoginAsync(request, ct);

    [HttpPost("activity")]
    public async Task<ActionResult<AuthResponse>> Activity(CancellationToken ct)
    {
        var sessionId = User.FindFirstValue("sid");
        if (string.IsNullOrWhiteSpace(sessionId))
            return Unauthorized();

        return Ok(await renewSession.RenewAsync(sessionId, ct));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout(LogoutRequest request, CancellationToken ct)
    {
        var sessionId = User.FindFirstValue("sid");
        if (string.IsNullOrWhiteSpace(sessionId))
            return Unauthorized();

        await logout.LogoutAsync(sessionId, request.Reason, ct);
        return NoContent();
    }
}

[ApiController, Route("api/usuarios"), Authorize]
public sealed class UsersController(
    IUserAdministrationUseCase users,
    IUserAccountAdministrationUseCase accounts) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.UsersView)]
    public Task<PagedResponse<UserListItem>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null,
        CancellationToken ct = default) => users.ListAsync(page, pageSize, search, ct);

    [HttpGet("{id}"), Authorize(Policy = StockMindPermissions.UsersView)]
    public Task<UserDetail> Get(string id, CancellationToken ct) => accounts.GetAsync(id, ct);

    [HttpPut("{id}"), Authorize(Policy = StockMindPermissions.UsersUpdate)]
    public Task<UserDetail> Update(string id, UpdateUserRequest request, CancellationToken ct) =>
        accounts.UpdateAsync(id, request, ct);

    [HttpPatch("{id}/status"), Authorize(Policy = StockMindPermissions.UsersStatus)]
    public async Task<ActionResult<UserDetail>> SetStatus(
        string id,
        UpdateStatusRequest request,
        CancellationToken ct)
    {
        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(currentUserId))
            return Unauthorized();
        return Ok(await accounts.SetStatusAsync(id, request.Active, currentUserId, ct));
    }

    [HttpPost("{id}/reset-password"), Authorize(Policy = StockMindPermissions.UsersPasswordReset)]
    public async Task<IActionResult> ResetPassword(string id, CancellationToken ct)
    {
        await accounts.ResetPasswordAsync(id, ct);
        return NoContent();
    }

    [HttpGet("me")]
    public IActionResult Current() => Ok(new
    {
        Id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"),
        Email = User.FindFirstValue(ClaimTypes.Email)
    });
}

[ApiController, Route("api/roles"), Authorize]
public sealed class RolesController(IRoleAdministrationUseCase roles) : ControllerBase
{
    [HttpGet, Authorize(Policy = StockMindPermissions.RolesView)]
    public Task<IReadOnlyCollection<RoleListItem>> List(CancellationToken ct) => roles.ListAsync(ct);

    [HttpPost, Authorize(Policy = StockMindPermissions.RolesCreate)]
    public async Task<ActionResult<RoleListItem>> Create(SaveRoleRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await roles.CreateAsync(request, ct));

    [HttpPut("{id}"), Authorize(Policy = StockMindPermissions.RolesUpdate)]
    public Task<RoleListItem> Update(string id, SaveRoleRequest request, CancellationToken ct) =>
        roles.UpdateAsync(id, request, ct);

    [HttpPatch("{id}/status"), Authorize(Policy = StockMindPermissions.RolesStatus)]
    public Task<RoleListItem> SetStatus(string id, UpdateStatusRequest request, CancellationToken ct) =>
        roles.SetStatusAsync(id, request.Active, ct);
}

[ApiController, Route("api/access"), Authorize]
public sealed class AccessController(IAccessCatalogUseCase catalog) : ControllerBase
{
    [HttpGet("catalog")]
    public Task<IReadOnlyCollection<PermissionModule>> Catalog(CancellationToken ct) => catalog.GetAsync(ct);
}

[ApiController, Route("api/navigation"), Authorize]
public sealed class NavigationController(INavigationUseCase navigation) : ControllerBase
{
    [HttpGet("sidebar")]
    public async Task<ActionResult<IReadOnlyCollection<SidebarModule>>> Sidebar(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userId))
            return Unauthorized();
        return Ok(await navigation.GetSidebarAsync(userId, ct));
    }
}

