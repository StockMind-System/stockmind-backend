using StockMind.Identity.Application;
using StockMind.Identity.Domain.Entities;
using StockMind.SharedKernel.Exceptions;
using Xunit;

namespace StockMind.UnitTests;

public sealed class AccessAdministrationTests
{
    [Fact]
    public async Task UserDetail_CombinesRoleGrantsAndUserDenials()
    {
        var user = new User
        {
            Id = "user-1",
            Nombre = "Usuario Demo",
            Email = "demo@stockmind.test",
            Rol = "USER",
            GrantedActionIds = ["extra"],
            DeniedActionIds = ["base-denied"]
        };
        var role = new Role
        {
            Id = "role-user",
            Code = "USER",
            Name = "Operador",
            ActionIds = ["base-allowed", "base-denied"]
        };
        var useCase = new UserAccountAdministrationUseCase(
            new FakeUserRepository(user),
            new FakeRoleRepository(role),
            new EmptyNavigationRepository(),
            new FakePasswordHasher());

        var detail = await useCase.GetAsync(user.Id);

        Assert.Contains("base-allowed", detail.EffectiveActionIds);
        Assert.Contains("extra", detail.EffectiveActionIds);
        Assert.DoesNotContain("base-denied", detail.EffectiveActionIds);
    }

    [Fact]
    public async Task ResetPassword_UsesRegisteredDni()
    {
        var user = new User { Id = "user-1", Dni = "12345678", Rol = "USER" };
        var useCase = new UserAccountAdministrationUseCase(
            new FakeUserRepository(user),
            new FakeRoleRepository(new Role { Code = "USER" }),
            new EmptyNavigationRepository(),
            new FakePasswordHasher());

        await useCase.ResetPasswordAsync(user.Id);

        Assert.Equal("hashed:12345678", user.PasswordHash);
    }

    [Fact]
    public async Task Role_CannotBeDeactivatedWhileUsersAreAssigned()
    {
        var role = new Role { Id = "role-user", Code = "USER", Name = "Operador" };
        var users = new FakeUserRepository(new User { Id = "user-1", Rol = "USER" });
        var useCase = new RoleAdministrationUseCase(
            new FakeRoleRepository(role),
            users,
            new EmptyNavigationRepository());

        await Assert.ThrowsAsync<ConflictException>(() =>
            useCase.SetStatusAsync(role.Id, false));
    }

    private sealed class FakeUserRepository(User user) : IUserAccountRepository
    {
        public Task<User?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult<User?>(id == user.Id ? user : null);
        public Task<bool> EmailExistsAsync(string email, string exceptUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
        public Task<bool> DniExistsAsync(string dni, string exceptUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
        public Task UpdateAsync(User item, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<long> CountByRoleAsync(string roleCode, CancellationToken cancellationToken = default) =>
            Task.FromResult(user.Rol == roleCode ? 1L : 0L);
    }

    private sealed class FakeRoleRepository(Role role) : IRoleRepository
    {
        public Task<IReadOnlyCollection<Role>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<Role>>([role]);
        public Task<Role?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Role?>(id == role.Id ? role : null);
        public Task<Role?> FindByCodeAsync(string code, CancellationToken cancellationToken = default) =>
            Task.FromResult<Role?>(code == role.Code ? role : null);
        public Task CreateAsync(Role item, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpdateAsync(Role item, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class EmptyNavigationRepository : INavigationRepository
    {
        public Task<NavigationCatalog> GetCatalogAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new NavigationCatalog([], [], [], []));
    }

    private sealed class FakePasswordHasher : IPasswordHasher
    {
        public string Hash(string password) => $"hashed:{password}";
        public bool Verify(string password, string hash) => hash == Hash(password);
    }
}
