using StockMind.Identity.Domain.Entities;

namespace StockMind.Identity.Application;

public sealed record LoginRequest(string Email, string Password);
public sealed record LogoutRequest(string Reason = SessionCloseReasons.Voluntary);
public sealed record AuthUser(string Id, string Name, string Email, IReadOnlyCollection<string> Roles);
public sealed record AuthResponse(
    string AccessToken,
    DateTime ExpiresAtUtc,
    DateTime IdleExpiresAtUtc,
    DateTime AbsoluteExpiresAtUtc,
    DateTime InactivityWarningAtUtc,
    AuthUser User);

public sealed record IssuedToken(
    string AccessToken,
    DateTime ExpiresAtUtc,
    string TokenId,
    string TokenFingerprint);

public interface ILoginUseCase
{
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);
}
public interface ILogoutUseCase
{
    Task LogoutAsync(string sessionId, string reason, CancellationToken cancellationToken = default);
}
public interface IRenewSessionUseCase
{
    Task<AuthResponse> RenewAsync(string sessionId, CancellationToken cancellationToken = default);
}
public interface IJwtTokenService
{
    IssuedToken CreateToken(
        AuthUser user,
        string sessionId,
        DateTime issuedAtUtc,
        DateTime expiresAtUtc);
}
public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}
public interface IUserRepository
{
    Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default);
}
public interface IAuthenticationSessionStore
{
    Task CreateAsync(
        AuthenticationSession session,
        IReadOnlyCollection<AuthenticationAuditEntry> auditEntries,
        CancellationToken cancellationToken = default);
    Task RecordAuditAsync(
        AuthenticationAuditEntry entry,
        CancellationToken cancellationToken = default);
    Task<bool> ValidateAndTouchAsync(
        string sessionId,
        DateTime nowUtc,
        TimeSpan inactivityTimeout,
        CancellationToken cancellationToken = default);
    Task<AuthenticationSession?> FindAsync(
        string sessionId,
        CancellationToken cancellationToken = default);
    Task<bool> RotateTokenAsync(
        string sessionId,
        string tokenId,
        string tokenFingerprint,
        DateTime nowUtc,
        DateTime idleExpiresAtUtc,
        DateTime tokenExpiresAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> CloseAsync(
        string sessionId,
        string reason,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);
}

public sealed class SessionPolicy
{
    public TimeSpan InactivityTimeout { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan TokenLifetime { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan WarningLeadTime { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan AbsoluteLifetime { get; init; } = TimeSpan.FromHours(12);
}

public sealed class LoginUseCase(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IJwtTokenService tokens,
    IAuthenticationSessionStore sessions,
    SessionPolicy policy) : ILoginUseCase
{
    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            await sessions.RecordAuditAsync(new AuthenticationAuditEntry
            {
                Email = request.Email?.Trim().ToLowerInvariant() ?? string.Empty,
                EventType = AuthenticationEventTypes.LoginFailed,
                OccurredAtUtc = DateTime.UtcNow
            }, cancellationToken);
            throw new UnauthorizedAccessException("Credenciales invalidas.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var user = await users.FindByEmailAsync(email, cancellationToken);
        if (user is null || !user.Activo || !passwordHasher.Verify(request.Password, user.PasswordHash))
        {
            await sessions.RecordAuditAsync(new AuthenticationAuditEntry
            {
                Email = email,
                EventType = AuthenticationEventTypes.LoginFailed,
                OccurredAtUtc = DateTime.UtcNow
            }, cancellationToken);
            throw new UnauthorizedAccessException("Credenciales invalidas.");
        }

        var now = DateTime.UtcNow;
        var idleExpires = now.Add(policy.InactivityTimeout);
        var absoluteExpires = now.Add(policy.AbsoluteLifetime);
        var tokenExpires = Min(now.Add(policy.TokenLifetime), absoluteExpires);
        var sessionId = Guid.NewGuid().ToString("N");
        var authUser = new AuthUser(
            user.Id,
            user.Nombre,
            user.Email,
            [user.Rol.Trim().ToUpperInvariant()]);
        var issued = tokens.CreateToken(authUser, sessionId, now, tokenExpires);
        var session = new AuthenticationSession
        {
            Id = sessionId,
            UserId = user.Id,
            UserName = user.Nombre,
            Email = user.Email,
            Role = user.Rol.Trim().ToUpperInvariant(),
            TokenId = issued.TokenId,
            TokenFingerprint = issued.TokenFingerprint,
            CreatedAtUtc = now,
            LastActivityAtUtc = now,
            IdleExpiresAtUtc = idleExpires,
            TokenExpiresAtUtc = tokenExpires,
            AbsoluteExpiresAtUtc = absoluteExpires
        };
        await sessions.CreateAsync(session,
        [
            new AuthenticationAuditEntry
            {
                SessionId = sessionId,
                UserId = user.Id,
                Email = user.Email,
                EventType = AuthenticationEventTypes.LoginSucceeded,
                OccurredAtUtc = now
            },
            new AuthenticationAuditEntry
            {
                SessionId = sessionId,
                UserId = user.Id,
                Email = user.Email,
                EventType = AuthenticationEventTypes.TokenIssued,
                OccurredAtUtc = now
            }
        ], cancellationToken);

        return CreateResponse(issued, authUser, idleExpires, absoluteExpires, policy.WarningLeadTime);
    }

    internal static AuthResponse CreateResponse(
        IssuedToken token,
        AuthUser user,
        DateTime idleExpiresAtUtc,
        DateTime absoluteExpiresAtUtc,
        TimeSpan warningLeadTime) =>
        new(
            token.AccessToken,
            token.ExpiresAtUtc,
            idleExpiresAtUtc,
            absoluteExpiresAtUtc,
            Min(idleExpiresAtUtc, absoluteExpiresAtUtc).Subtract(warningLeadTime),
            user);

    internal static DateTime Min(DateTime left, DateTime right) => left <= right ? left : right;
}

public sealed class RenewSessionUseCase(
    IAuthenticationSessionStore sessions,
    IJwtTokenService tokens,
    SessionPolicy policy) : IRenewSessionUseCase
{
    public async Task<AuthResponse> RenewAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var session = await sessions.FindAsync(sessionId, cancellationToken);
        var now = DateTime.UtcNow;
        if (session is null || session.ClosedAtUtc is not null)
            throw new UnauthorizedAccessException("La sesion no esta activa.");
        if (now >= session.AbsoluteExpiresAtUtc)
        {
            await sessions.CloseAsync(
                sessionId,
                SessionCloseReasons.AbsoluteExpiration,
                now,
                cancellationToken);
            throw new UnauthorizedAccessException("La sesion alcanzo su duracion maxima.");
        }

        var idleExpires = LoginUseCase.Min(
            now.Add(policy.InactivityTimeout),
            session.AbsoluteExpiresAtUtc);
        var tokenExpires = LoginUseCase.Min(
            now.Add(policy.TokenLifetime),
            session.AbsoluteExpiresAtUtc);
        var user = new AuthUser(
            session.UserId,
            session.UserName,
            session.Email,
            [session.Role]);
        var issued = tokens.CreateToken(user, sessionId, now, tokenExpires);
        var rotated = await sessions.RotateTokenAsync(
            sessionId,
            issued.TokenId,
            issued.TokenFingerprint,
            now,
            idleExpires,
            tokenExpires,
            cancellationToken);
        if (!rotated)
            throw new UnauthorizedAccessException("No fue posible renovar la sesion.");

        return LoginUseCase.CreateResponse(
            issued,
            user,
            idleExpires,
            session.AbsoluteExpiresAtUtc,
            policy.WarningLeadTime);
    }
}

public sealed class LogoutUseCase(IAuthenticationSessionStore sessions) : ILogoutUseCase
{
    public async Task LogoutAsync(
        string sessionId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (reason is not (SessionCloseReasons.Voluntary or SessionCloseReasons.Inactivity))
            throw new ArgumentException("Motivo de cierre de sesion no valido.", nameof(reason));

        await sessions.CloseAsync(sessionId, reason, DateTime.UtcNow, cancellationToken);
    }
}


