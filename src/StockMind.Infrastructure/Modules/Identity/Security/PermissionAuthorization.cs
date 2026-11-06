using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using StockMind.Identity.Application;

namespace StockMind.Identity.Infrastructure.Security;

internal sealed record PermissionRequirement(string ActionId) : IAuthorizationRequirement;

internal sealed class PermissionAuthorizationHandler(IAccessControlRepository access) :
    AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userId))
            return;
        var permissions = await access.GetEffectiveActionIdsAsync(userId);
        if (permissions.Contains(requirement.ActionId))
            context.Succeed(requirement);
    }
}
