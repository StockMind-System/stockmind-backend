using StockMind.Identity.Domain.Entities;
using StockMind.SharedKernel.Exceptions;

namespace StockMind.Identity.Application;

public static class StockMindPermissions
{
    public const string DashboardView = "action-dashboard-view";
    public const string SalesView = "action-sales-view";
    public const string SalesCreate = "action-sales-create";
    public const string ProductsView = "action-products-view";
    public const string ProductsCreate = "action-products-create";
    public const string ProductsDeactivate = "action-products-deactivate";
    public const string InventoryView = "action-inventory-view";
    public const string InventoryCreate = "action-inventory-create";
    public const string PurchasesView = "action-purchases-view";
    public const string PurchasesCreate = "action-purchases-create";
    public const string PurchasesReview = "action-purchases-review";
    public const string PurchasesReceive = "action-purchases-receive";
    public const string AlertsView = "action-alerts-view";
    public const string ReportsView = "action-reports-view";
    public const string ForecastView = "action-forecast-view";
    public const string ForecastCreate = "action-forecast-create";
    public const string AnalyticsView = "action-analytics-view";
    public const string AnalyticsCreate = "action-analytics-create";
    public const string UsersView = "action-users-view";
    public const string UsersCreate = "action-users-create";
    public const string UsersUpdate = "action-users-update";
    public const string UsersStatus = "action-users-status";
    public const string UsersPasswordReset = "action-users-password-reset";
    public const string RolesView = "action-roles-view";
    public const string RolesCreate = "action-roles-create";
    public const string RolesUpdate = "action-roles-update";
    public const string RolesStatus = "action-roles-status";

    public static readonly IReadOnlyCollection<string> All =
    [
        DashboardView, SalesView, SalesCreate, ProductsView, ProductsCreate,
        ProductsDeactivate, InventoryView, InventoryCreate, PurchasesView, PurchasesCreate,
        PurchasesReview, PurchasesReceive, AlertsView, ReportsView,
        ForecastView, ForecastCreate, AnalyticsView, AnalyticsCreate, UsersView, UsersCreate,
        UsersUpdate, UsersStatus, UsersPasswordReset, RolesView, RolesCreate, RolesUpdate, RolesStatus
    ];
}

public sealed record UpdateUserRequest(
    string Name,
    string Email,
    string Dni,
    string RoleCode,
    IReadOnlyCollection<string> GrantedActionIds,
    IReadOnlyCollection<string> DeniedActionIds);

public sealed record UpdateStatusRequest(bool Active);

public sealed record UserDetail(
    string Id,
    string Name,
    string Email,
    string Dni,
    string RoleCode,
    string RoleName,
    bool Active,
    IReadOnlyCollection<string> RoleActionIds,
    IReadOnlyCollection<string> GrantedActionIds,
    IReadOnlyCollection<string> DeniedActionIds,
    IReadOnlyCollection<string> EffectiveActionIds);

public sealed record SaveRoleRequest(
    string Code,
    string Name,
    string Description,
    IReadOnlyCollection<string> ActionIds);

public sealed record RoleListItem(
    string Id,
    string Code,
    string Name,
    string Description,
    bool Active,
    long UserCount,
    IReadOnlyCollection<string> ActionIds);

public sealed record PermissionAction(string Id, string Code, string Name, int Order);
public sealed record PermissionView(
    string Id,
    string Name,
    string Route,
    int Order,
    IReadOnlyCollection<PermissionAction> Actions);
public sealed record PermissionSubmodule(
    string Id,
    string Name,
    int Order,
    IReadOnlyCollection<PermissionView> Views);
public sealed record PermissionModule(
    string Id,
    string Name,
    int Order,
    IReadOnlyCollection<PermissionSubmodule> Submodules);

public interface IUserAccountRepository
{
    Task<User?> FindByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<bool> EmailExistsAsync(string email, string exceptUserId, CancellationToken cancellationToken = default);
    Task<bool> DniExistsAsync(string dni, string exceptUserId, CancellationToken cancellationToken = default);
    Task UpdateAsync(User user, CancellationToken cancellationToken = default);
    Task<long> CountByRoleAsync(string roleCode, CancellationToken cancellationToken = default);
}

public interface IRoleRepository
{
    Task<IReadOnlyCollection<Role>> ListAsync(CancellationToken cancellationToken = default);
    Task<Role?> FindByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<Role?> FindByCodeAsync(string code, CancellationToken cancellationToken = default);
    Task CreateAsync(Role role, CancellationToken cancellationToken = default);
    Task UpdateAsync(Role role, CancellationToken cancellationToken = default);
}

public interface IAccessControlRepository
{
    Task<IReadOnlySet<string>> GetEffectiveActionIdsAsync(
        string userId,
        CancellationToken cancellationToken = default);
}

public interface IUserAccountAdministrationUseCase
{
    Task<UserDetail> GetAsync(string id, CancellationToken cancellationToken = default);
    Task<UserDetail> UpdateAsync(string id, UpdateUserRequest request, CancellationToken cancellationToken = default);
    Task<UserDetail> SetStatusAsync(
        string id,
        bool active,
        string currentUserId,
        CancellationToken cancellationToken = default);
    Task ResetPasswordAsync(string id, CancellationToken cancellationToken = default);
}

public interface IRoleAdministrationUseCase
{
    Task<IReadOnlyCollection<RoleListItem>> ListAsync(CancellationToken cancellationToken = default);
    Task<RoleListItem> CreateAsync(SaveRoleRequest request, CancellationToken cancellationToken = default);
    Task<RoleListItem> UpdateAsync(string id, SaveRoleRequest request, CancellationToken cancellationToken = default);
    Task<RoleListItem> SetStatusAsync(string id, bool active, CancellationToken cancellationToken = default);
}

public interface IAccessCatalogUseCase
{
    Task<IReadOnlyCollection<PermissionModule>> GetAsync(CancellationToken cancellationToken = default);
}

public sealed class UserAccountAdministrationUseCase(
    IUserAccountRepository users,
    IRoleRepository roles,
    INavigationRepository navigation,
    IPasswordHasher passwordHasher) : IUserAccountAdministrationUseCase
{
    public async Task<UserDetail> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var user = await users.FindByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("El usuario no existe.");
        var role = await roles.FindByCodeAsync(user.Rol, cancellationToken)
            ?? throw new NotFoundException("El rol asignado al usuario no existe.");
        return Map(user, role);
    }

    public async Task<UserDetail> UpdateAsync(
        string id,
        UpdateUserRequest request,
        CancellationToken cancellationToken = default)
    {
        var user = await users.FindByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("El usuario no existe.");
        var name = RequireText(request.Name, "El nombre es obligatorio.", 120);
        var email = new Email(request.Email).Value;
        if (await users.EmailExistsAsync(email, id, cancellationToken))
            throw new ConflictException("El correo ya pertenece a otro usuario.");
        var dni = NormalizeDni(request.Dni);
        if (dni.Length > 0 && await users.DniExistsAsync(dni, id, cancellationToken))
            throw new ConflictException("El DNI ya pertenece a otro usuario.");

        var roleCode = NormalizeCode(request.RoleCode);
        var role = await roles.FindByCodeAsync(roleCode, cancellationToken)
            ?? throw new NotFoundException("El rol seleccionado no existe.");
        if (!role.Active)
            throw new ConflictException("No se puede asignar un rol inactivo.");

        var catalog = await navigation.GetCatalogAsync(cancellationToken);
        var knownActions = catalog.Actions.Where(action => action.Active).Select(action => action.Id).ToHashSet();
        var granted = NormalizeActions(request.GrantedActionIds, knownActions);
        var denied = NormalizeActions(request.DeniedActionIds, knownActions);
        if (granted.Intersect(denied).Any())
            throw new ArgumentException("Una acción no puede estar permitida y bloqueada al mismo tiempo.");

        user.Nombre = name;
        user.Email = email;
        user.Dni = dni;
        user.Rol = role.Code;
        user.GrantedActionIds = granted;
        user.DeniedActionIds = denied;
        await users.UpdateAsync(user, cancellationToken);
        return Map(user, role);
    }

    public async Task ResetPasswordAsync(string id, CancellationToken cancellationToken = default)
    {
        var user = await users.FindByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("El usuario no existe.");
        var dni = NormalizeDni(user.Dni);
        if (dni.Length == 0)
            throw new ConflictException("Registra un DNI válido antes de restablecer la contraseña.");
        user.PasswordHash = passwordHasher.Hash(dni);
        await users.UpdateAsync(user, cancellationToken);
    }

    public async Task<UserDetail> SetStatusAsync(
        string id,
        bool active,
        string currentUserId,
        CancellationToken cancellationToken = default)
    {
        if (!active && id == currentUserId)
            throw new ConflictException("No puedes inactivar tu propia cuenta.");
        var user = await users.FindByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("El usuario no existe.");
        var role = await roles.FindByCodeAsync(user.Rol, cancellationToken)
            ?? throw new NotFoundException("El rol asignado al usuario no existe.");
        user.Activo = active;
        await users.UpdateAsync(user, cancellationToken);
        return Map(user, role);
    }

    private static UserDetail Map(User user, Role role)
    {
        var effective = role.ActionIds
            .Concat(user.GrantedActionIds)
            .Except(user.DeniedActionIds)
            .Distinct()
            .Order()
            .ToArray();
        return new UserDetail(
            user.Id,
            user.Nombre,
            user.Email,
            user.Dni,
            role.Code,
            role.Name,
            user.Activo,
            role.ActionIds.Order().ToArray(),
            user.GrantedActionIds.Order().ToArray(),
            user.DeniedActionIds.Order().ToArray(),
            effective);
    }

    internal static string NormalizeCode(string value)
    {
        var code = RequireText(value, "El código del rol es obligatorio.", 40).ToUpperInvariant();
        if (code.Any(character => !char.IsLetterOrDigit(character) && character != '_'))
            throw new ArgumentException("El código del rol solo admite letras, números y guion bajo.");
        return code;
    }

    internal static string NormalizeDni(string? value)
    {
        var dni = value?.Trim() ?? string.Empty;
        if (dni.Length == 0) return string.Empty;
        if (dni.Length != 8 || dni.Any(character => !char.IsDigit(character)))
            throw new ArgumentException("El DNI debe contener exactamente 8 dígitos.");
        return dni;
    }

    internal static string RequireText(string value, string message, int maximumLength)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0) throw new ArgumentException(message);
        if (text.Length > maximumLength) throw new ArgumentException($"El valor no puede superar {maximumLength} caracteres.");
        return text;
    }

    internal static List<string> NormalizeActions(
        IReadOnlyCollection<string>? actionIds,
        HashSet<string> knownActions)
    {
        var normalized = (actionIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct()
            .ToList();
        if (normalized.Any(id => !knownActions.Contains(id)))
            throw new ArgumentException("La configuración contiene una acción que no existe o está inactiva.");
        return normalized;
    }
}

public sealed class RoleAdministrationUseCase(
    IRoleRepository roles,
    IUserAccountRepository users,
    INavigationRepository navigation) : IRoleAdministrationUseCase
{
    public async Task<IReadOnlyCollection<RoleListItem>> ListAsync(CancellationToken cancellationToken = default)
    {
        var items = await roles.ListAsync(cancellationToken);
        var result = new List<RoleListItem>(items.Count);
        foreach (var role in items.OrderBy(role => role.Name))
            result.Add(await MapAsync(role, cancellationToken));
        return result;
    }

    public async Task<RoleListItem> CreateAsync(
        SaveRoleRequest request,
        CancellationToken cancellationToken = default)
    {
        var code = UserAccountAdministrationUseCase.NormalizeCode(request.Code);
        if (await roles.FindByCodeAsync(code, cancellationToken) is not null)
            throw new ConflictException("Ya existe un rol con ese código.");
        var role = new Role { Code = code, Active = true };
        await ApplyAsync(role, request, cancellationToken);
        await roles.CreateAsync(role, cancellationToken);
        return await MapAsync(role, cancellationToken);
    }

    public async Task<RoleListItem> UpdateAsync(
        string id,
        SaveRoleRequest request,
        CancellationToken cancellationToken = default)
    {
        var role = await roles.FindByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("El rol no existe.");
        var requestedCode = UserAccountAdministrationUseCase.NormalizeCode(request.Code);
        if (!string.Equals(requestedCode, role.Code, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("El código de un rol existente no se puede cambiar.");
        await ApplyAsync(role, request, cancellationToken);
        await roles.UpdateAsync(role, cancellationToken);
        return await MapAsync(role, cancellationToken);
    }

    public async Task<RoleListItem> SetStatusAsync(
        string id,
        bool active,
        CancellationToken cancellationToken = default)
    {
        var role = await roles.FindByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("El rol no existe.");
        var userCount = await users.CountByRoleAsync(role.Code, cancellationToken);
        if (!active && userCount > 0)
            throw new ConflictException("No se puede inactivar el rol porque tiene usuarios asociados.");
        role.Active = active;
        await roles.UpdateAsync(role, cancellationToken);
        return new RoleListItem(
            role.Id, role.Code, role.Name, role.Description, role.Active, userCount, role.ActionIds.Order().ToArray());
    }

    private async Task ApplyAsync(Role role, SaveRoleRequest request, CancellationToken cancellationToken)
    {
        role.Name = UserAccountAdministrationUseCase.RequireText(request.Name, "El nombre del rol es obligatorio.", 100);
        role.Description = (request.Description ?? string.Empty).Trim();
        if (role.Description.Length > 300)
            throw new ArgumentException("La descripción no puede superar 300 caracteres.");
        var catalog = await navigation.GetCatalogAsync(cancellationToken);
        var knownActions = catalog.Actions.Where(action => action.Active).Select(action => action.Id).ToHashSet();
        role.ActionIds = UserAccountAdministrationUseCase.NormalizeActions(request.ActionIds, knownActions);
    }

    private async Task<RoleListItem> MapAsync(Role role, CancellationToken cancellationToken)
    {
        var count = await users.CountByRoleAsync(role.Code, cancellationToken);
        return new RoleListItem(
            role.Id, role.Code, role.Name, role.Description, role.Active, count, role.ActionIds.Order().ToArray());
    }
}

public sealed class AccessCatalogUseCase(INavigationRepository navigation) : IAccessCatalogUseCase
{
    public async Task<IReadOnlyCollection<PermissionModule>> GetAsync(CancellationToken cancellationToken = default)
    {
        var catalog = await navigation.GetCatalogAsync(cancellationToken);
        var actions = catalog.Actions.Where(action => action.Active).ToLookup(action => action.ViewId);
        var views = catalog.Views.Where(view => view.Active).ToLookup(view => view.SubmoduleId);
        var submodules = catalog.Submodules.Where(submodule => submodule.Active).ToLookup(submodule => submodule.ModuleId);
        return catalog.Modules.Where(module => module.Active).OrderBy(module => module.Order)
            .Select(module => new PermissionModule(
                module.Id,
                module.Name,
                module.Order,
                submodules[module.Id].OrderBy(submodule => submodule.Order)
                    .Select(submodule => new PermissionSubmodule(
                        submodule.Id,
                        submodule.Name,
                        submodule.Order,
                        views[submodule.Id].OrderBy(view => view.Order)
                            .Select(view => new PermissionView(
                                view.Id,
                                view.Name,
                                view.Route,
                                view.Order,
                                actions[view.Id].OrderBy(action => action.Order)
                                    .Select(action => new PermissionAction(action.Id, action.Code, action.Name, action.Order))
                                    .ToArray()))
                            .Where(view => view.Actions.Count > 0)
                            .ToArray()))
                    .Where(submodule => submodule.Views.Count > 0)
                    .ToArray()))
            .Where(module => module.Submodules.Count > 0)
            .ToArray();
    }
}
