using StockMind.Identity.Domain.Entities;
using StockMind.Application.Common;

namespace StockMind.Identity.Application;

public sealed record UserListItem(
    string Id,
    string Name,
    string Email,
    string Role,
    bool Active);

public sealed record UserPageData(IReadOnlyCollection<User> Items, long TotalItems);

public sealed record SidebarAction(string Id, string Code, string Name, int Order);
public sealed record SidebarView(
    string Id,
    string Name,
    string Route,
    int Order,
    IReadOnlyCollection<SidebarAction> Actions);
public sealed record SidebarSubmodule(
    string Id,
    string Name,
    int Order,
    IReadOnlyCollection<SidebarView> Views);
public sealed record SidebarModule(
    string Id,
    string Name,
    string Icon,
    int Order,
    IReadOnlyCollection<SidebarSubmodule> Submodules);

public sealed record NavigationCatalog(
    IReadOnlyCollection<NavigationModule> Modules,
    IReadOnlyCollection<NavigationSubmodule> Submodules,
    IReadOnlyCollection<NavigationView> Views,
    IReadOnlyCollection<NavigationAction> Actions);

public interface IUserAdministrationRepository
{
    Task<UserPageData> ListAsync(
        int skip,
        int take,
        string? search,
        CancellationToken cancellationToken = default);
}

public interface INavigationRepository
{
    Task<NavigationCatalog> GetCatalogAsync(CancellationToken cancellationToken = default);
}

public interface IUserAdministrationUseCase
{
    Task<PagedResponse<UserListItem>> ListAsync(
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken = default);
}

public interface INavigationUseCase
{
    Task<IReadOnlyCollection<SidebarModule>> GetSidebarAsync(
        string userId,
        CancellationToken cancellationToken = default);
}

public sealed class UserAdministrationUseCase(IUserAdministrationRepository users) : IUserAdministrationUseCase
{
    public async Task<PagedResponse<UserListItem>> ListAsync(
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken = default)
    {
        var normalized = Pagination.Normalize(page, pageSize, search);
        var result = await users.ListAsync(
            normalized.Skip,
            normalized.PageSize,
            normalized.Search,
            cancellationToken);
        var items = result.Items.Select(user => new UserListItem(
            user.Id,
            user.Nombre,
            user.Email,
            user.Rol.Trim().ToUpperInvariant(),
            user.Activo)).ToArray();
        return Pagination.Create(
            items,
            normalized.Page,
            normalized.PageSize,
            result.TotalItems);
    }
}

public sealed class NavigationUseCase(
    INavigationRepository navigation,
    IAccessControlRepository access) : INavigationUseCase
{
    public async Task<IReadOnlyCollection<SidebarModule>> GetSidebarAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var catalog = await navigation.GetCatalogAsync(cancellationToken);
        var effectiveActions = await access.GetEffectiveActionIdsAsync(userId, cancellationToken);
        var allowedActions = catalog.Actions
            .Where(action => action.Active && effectiveActions.Contains(action.Id))
            .ToLookup(action => action.ViewId);
        var allowedViews = catalog.Views
            .Where(view => view.Active && allowedActions[view.Id].Any(action => action.Code == "VIEW"))
            .ToLookup(view => view.SubmoduleId);
        var submodules = catalog.Submodules
            .Where(submodule => submodule.Active)
            .Select(submodule => new SidebarSubmodule(
                submodule.Id,
                submodule.Name,
                submodule.Order,
                allowedViews[submodule.Id]
                    .OrderBy(view => view.Order)
                    .Select(view => new SidebarView(
                        view.Id,
                        view.Name,
                        view.Route,
                        view.Order,
                        allowedActions[view.Id]
                            .OrderBy(action => action.Order)
                            .Select(action => new SidebarAction(
                                action.Id,
                                action.Code,
                                action.Name,
                                action.Order))
                            .ToArray()))
                    .ToArray()))
            .Where(submodule => submodule.Views.Count > 0)
            .ToLookup(submodule => catalog.Submodules
                .First(item => item.Id == submodule.Id).ModuleId);

        return catalog.Modules
            .Where(module => module.Active)
            .OrderBy(module => module.Order)
            .Select(module => new SidebarModule(
                module.Id,
                module.Name,
                module.Icon,
                module.Order,
                submodules[module.Id].OrderBy(submodule => submodule.Order).ToArray()))
            .Where(module => module.Submodules.Count > 0)
            .ToArray();
    }
}
