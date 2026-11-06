using StockMind.Identity.Application;
using StockMind.Identity.Domain.Entities;
using Xunit;

namespace StockMind.UnitTests;

public sealed class AuthenticationUseCasesTests
{
    [Fact]
    public async Task Login_CreatesSessionAndAuditsLoginAndToken()
    {
        var user = new User
        {
            Id = "user-1",
            Nombre = "Usuario Demo",
            Email = "demo@stockmind.test",
            PasswordHash = "valid",
            Rol = "ADMIN",
            Activo = true
        };
        var store = new FakeSessionStore();
        var useCase = new LoginUseCase(
            new FakeUserRepository(user),
            new FakePasswordHasher(),
            new FakeJwtTokenService(),
            store,
            new SessionPolicy
            {
                InactivityTimeout = TimeSpan.FromMinutes(30),
                TokenLifetime = TimeSpan.FromMinutes(30),
                WarningLeadTime = TimeSpan.FromMinutes(2),
                AbsoluteLifetime = TimeSpan.FromHours(12)
            });

        var response = await useCase.LoginAsync(new LoginRequest(user.Email, "secret"));

        Assert.NotNull(store.CreatedSession);
        Assert.Equal(user.Id, store.CreatedSession.UserId);
        Assert.Equal(TimeSpan.FromMinutes(30),
            store.CreatedSession.IdleExpiresAtUtc - store.CreatedSession.CreatedAtUtc);
        Assert.Equal(TimeSpan.FromHours(12),
            store.CreatedSession.AbsoluteExpiresAtUtc - store.CreatedSession.CreatedAtUtc);
        Assert.Equal(2, store.CreatedAudit.Count);
        Assert.Contains(store.CreatedAudit, item => item.EventType == AuthenticationEventTypes.LoginSucceeded);
        Assert.Contains(store.CreatedAudit, item => item.EventType == AuthenticationEventTypes.TokenIssued);
        Assert.Equal(TimeSpan.FromMinutes(30),
            response.ExpiresAtUtc - store.CreatedSession.CreatedAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(2),
            response.IdleExpiresAtUtc - response.InactivityWarningAtUtc);
        Assert.Equal(store.CreatedSession.AbsoluteExpiresAtUtc, response.AbsoluteExpiresAtUtc);
    }

    [Fact]
    public async Task Login_WithInvalidPassword_AuditsFailedAttempt()
    {
        var store = new FakeSessionStore();
        var useCase = new LoginUseCase(
            new FakeUserRepository(new User
            {
                Email = "demo@stockmind.test",
                PasswordHash = "valid",
                Activo = true
            }),
            new FakePasswordHasher(),
            new FakeJwtTokenService(),
            store,
            new SessionPolicy());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            useCase.LoginAsync(new LoginRequest("demo@stockmind.test", "wrong")));

        Assert.Single(store.IndividualAudit);
        Assert.Equal(AuthenticationEventTypes.LoginFailed, store.IndividualAudit[0].EventType);
        Assert.Null(store.CreatedSession);
    }

    [Fact]
    public async Task Logout_RejectsUnknownReason()
    {
        var useCase = new LogoutUseCase(new FakeSessionStore());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            useCase.LogoutAsync("session-1", "Unknown"));
    }

    [Fact]
    public async Task Activity_RenewsJwtWithoutExtendingAbsoluteSessionLimit()
    {
        var store = new FakeSessionStore
        {
            ExistingSession = new AuthenticationSession
            {
                Id = "session-1",
                UserId = "user-1",
                UserName = "Usuario Demo",
                Email = "demo@stockmind.test",
                Role = "ADMIN",
                AbsoluteExpiresAtUtc = DateTime.UtcNow.AddHours(12)
            }
        };
        var useCase = new RenewSessionUseCase(
            store,
            new FakeJwtTokenService(),
            new SessionPolicy());

        var response = await useCase.RenewAsync("session-1");

        Assert.True(store.TokenRotated);
        Assert.True(response.ExpiresAtUtc <= response.AbsoluteExpiresAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(2),
            response.IdleExpiresAtUtc - response.InactivityWarningAtUtc);
    }

    private sealed class FakeUserRepository(User? user) : IUserRepository
    {
        public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default) =>
            Task.FromResult(user);
    }

    private sealed class FakePasswordHasher : IPasswordHasher
    {
        public string Hash(string password) => password;
        public bool Verify(string password, string hash) => password == "secret" && hash == "valid";
    }

    private sealed class FakeJwtTokenService : IJwtTokenService
    {
        public IssuedToken CreateToken(
            AuthUser user,
            string sessionId,
            DateTime issuedAtUtc,
            DateTime expiresAtUtc) =>
            new(
                "signed-token",
                expiresAtUtc,
                "token-id",
                "token-fingerprint");
    }

    private sealed class FakeSessionStore : IAuthenticationSessionStore
    {
        public AuthenticationSession? CreatedSession { get; private set; }
        public IReadOnlyCollection<AuthenticationAuditEntry> CreatedAudit { get; private set; } = [];
        public List<AuthenticationAuditEntry> IndividualAudit { get; } = [];
        public AuthenticationSession? ExistingSession { get; init; }
        public bool TokenRotated { get; private set; }

        public Task CreateAsync(
            AuthenticationSession session,
            IReadOnlyCollection<AuthenticationAuditEntry> auditEntries,
            CancellationToken cancellationToken = default)
        {
            CreatedSession = session;
            CreatedAudit = auditEntries;
            return Task.CompletedTask;
        }

        public Task RecordAuditAsync(
            AuthenticationAuditEntry entry,
            CancellationToken cancellationToken = default)
        {
            IndividualAudit.Add(entry);
            return Task.CompletedTask;
        }

        public Task<bool> ValidateAndTouchAsync(
            string sessionId,
            DateTime nowUtc,
            TimeSpan inactivityTimeout,
            CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<AuthenticationSession?> FindAsync(
            string sessionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ExistingSession);

        public Task<bool> RotateTokenAsync(
            string sessionId,
            string tokenId,
            string tokenFingerprint,
            DateTime nowUtc,
            DateTime idleExpiresAtUtc,
            DateTime tokenExpiresAtUtc,
            CancellationToken cancellationToken = default)
        {
            TokenRotated = true;
            return Task.FromResult(true);
        }

        public Task<bool> CloseAsync(
            string sessionId,
            string reason,
            DateTime nowUtc,
            CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
