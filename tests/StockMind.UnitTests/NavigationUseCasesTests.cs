using StockMind.Identity.Application;
using StockMind.Identity.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class NavigationUseCasesTests
{
    [Fact]
    public async Task Sidebar_HidesAdminViewFromNonAdminRole()
    {
        var useCase = new NavigationUseCase(
            new FakeNavigationRepository(),
            new FakeAccessControlRepository());

        var modules = await useCase.GetSidebarAsync("user-1");

        Assert.Single(modules);
        Assert.Equal("Resumen", modules.Single().Submodules.Single().Views.Single().Name);
        Assert.DoesNotContain(modules.SelectMany(x => x.Submodules).SelectMany(x => x.Views),
            view => view.Route == "/usuarios");
    }

    [Fact]
    public async Task Sidebar_IncludesAdminViewAndActionsForAdminRole()
    {
        var useCase = new NavigationUseCase(
            new FakeNavigationRepository(),
            new FakeAccessControlRepository());

        var modules = await useCase.GetSidebarAsync("admin-1");

        var usersView = modules.SelectMany(x => x.Submodules)
            .SelectMany(x => x.Views)
            .Single(view => view.Route == "/usuarios");
        Assert.Equal("VIEW", usersView.Actions.Single().Code);
    }

    [Fact]
    public async Task Sidebar_KeepsPartiallyAuthorizedSubmoduleAndOmitsDeniedAction()
    {
        var useCase = new NavigationUseCase(
            new FakeNavigationRepository(),
            new FakeAccessControlRepository());

        var modules = await useCase.GetSidebarAsync("partial-admin");

        var adminModule = Assert.Single(modules, module => module.Id == "admin");
        var security = Assert.Single(adminModule.Submodules);
        var usersView = Assert.Single(security.Views);
        Assert.Equal(["VIEW", "UPDATE"], usersView.Actions.Select(action => action.Code).ToArray());
        Assert.DoesNotContain(usersView.Actions, action => action.Code == "STATUS");
    }

    [Fact]
    public async Task Users_NormalizesPaginationAndDoesNotExposePasswordHash()
    {
        var repository = new FakeUsersRepository();
        var useCase = new UserAdministrationUseCase(repository);

        var response = await useCase.ListAsync(0, 500, "  demo  ");

        Assert.Equal(1, response.Page);
        Assert.Equal(100, response.PageSize);
        Assert.Equal(2, response.TotalPages);
        Assert.Equal("demo", repository.Search);
        Assert.Equal(100, repository.Take);
        Assert.Equal("Usuario Demo", response.Items.Single().Name);
    }

    private sealed class FakeUsersRepository : IUserAdministrationRepository
    {
        public int Take { get; private set; }
        public string? Search { get; private set; }

        public Task<UserPageData> ListAsync(
            int skip,
            int take,
            string? search,
            CancellationToken cancellationToken = default)
        {
            Take = take;
            Search = search;
            return Task.FromResult(new UserPageData(
                [new User
                {
                    Id = "user-1",
                    Nombre = "Usuario Demo",
                    Email = "demo@stockmind.test",
                    Rol = "user",
                    Activo = true,
                    PasswordHash = "never-exposed"
                }],
                101));
        }
    }

    private sealed class FakeNavigationRepository : INavigationRepository
    {
        public Task<NavigationCatalog> GetCatalogAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new NavigationCatalog(
                [
                    new NavigationModule { Id = "general", Name = "General", Order = 1 },
                    new NavigationModule { Id = "admin", Name = "Administración", Order = 2 }
                ],
                [
                    new NavigationSubmodule { Id = "home", ModuleId = "general", Name = "Inicio", Order = 1 },
                    new NavigationSubmodule { Id = "security", ModuleId = "admin", Name = "Seguridad", Order = 1 }
                ],
                [
                    new NavigationView { Id = "dashboard", SubmoduleId = "home", Name = "Resumen", Route = "/dashboard", Order = 1 },
                    new NavigationView { Id = "users", SubmoduleId = "security", Name = "Usuarios", Route = "/usuarios", Order = 1, RequiredRoles = ["ADMIN"] }
                ],
                [
                    new NavigationAction { Id = "dashboard-view", ViewId = "dashboard", Code = "VIEW", Name = "Ver", Order = 1 },
                    new NavigationAction { Id = "users-view", ViewId = "users", Code = "VIEW", Name = "Ver", Order = 1, RequiredRoles = ["ADMIN"] },
                    new NavigationAction { Id = "users-update", ViewId = "users", Code = "UPDATE", Name = "Editar", Order = 2, RequiredRoles = ["ADMIN"] },
                    new NavigationAction { Id = "users-status", ViewId = "users", Code = "STATUS", Name = "Cambiar estado", Order = 3, RequiredRoles = ["ADMIN"] }
                ]));
    }

    private sealed class FakeAccessControlRepository : IAccessControlRepository
    {
        public Task<IReadOnlySet<string>> GetEffectiveActionIdsAsync(
            string userId,
            CancellationToken cancellationToken = default)
        {
            IReadOnlySet<string> actions = userId switch
            {
                "admin-1" => new HashSet<string> { "dashboard-view", "users-view" },
                "partial-admin" => new HashSet<string> { "dashboard-view", "users-view", "users-update" },
                _ => new HashSet<string> { "dashboard-view" }
            };
            return Task.FromResult(actions);
        }
    }
}
