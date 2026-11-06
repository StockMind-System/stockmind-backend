using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using StockMind.Identity.Application;
using StockMind.Identity.Domain.Entities;

namespace StockMind.Identity.Infrastructure.Security;

internal interface IAuthenticationSessionMaintenance
{
    Task CloseExpiredAsync(DateTime nowUtc, CancellationToken cancellationToken = default);
    Task DeleteClosedSessionsAsync(DateTime nowUtc, CancellationToken cancellationToken = default);
}

internal sealed class MongoAuthenticationSessionStore(IMongoDatabase database) :
    IAuthenticationSessionStore,
    IAuthenticationSessionMaintenance
{
    private IMongoCollection<AuthenticationSession> Sessions =>
        database.GetCollection<AuthenticationSession>("sesiones_autenticacion");

    private IMongoCollection<AuthenticationAuditEntry> Audit =>
        database.GetCollection<AuthenticationAuditEntry>("auditoria_autenticacion");

    public async Task CreateAsync(
        AuthenticationSession session,
        IReadOnlyCollection<AuthenticationAuditEntry> auditEntries,
        CancellationToken cancellationToken = default)
    {
        await Sessions.InsertOneAsync(session, cancellationToken: cancellationToken);
        if (auditEntries.Count > 0)
            await Audit.InsertManyAsync(auditEntries, cancellationToken: cancellationToken);
    }

    public Task RecordAuditAsync(
        AuthenticationAuditEntry entry,
        CancellationToken cancellationToken = default) =>
        Audit.InsertOneAsync(entry, cancellationToken: cancellationToken);

    public async Task<AuthenticationSession?> FindAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var session = await Sessions.Find(item => item.Id == sessionId)
            .FirstOrDefaultAsync(cancellationToken);
        return session;
    }

    public async Task<bool> RotateTokenAsync(
        string sessionId,
        string tokenId,
        string tokenFingerprint,
        DateTime nowUtc,
        DateTime idleExpiresAtUtc,
        DateTime tokenExpiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<AuthenticationSession>.Filter.And(
            Builders<AuthenticationSession>.Filter.Eq(item => item.Id, sessionId),
            Builders<AuthenticationSession>.Filter.Eq(item => item.ClosedAtUtc, null),
            Builders<AuthenticationSession>.Filter.Gt(item => item.AbsoluteExpiresAtUtc, nowUtc));
        var update = Builders<AuthenticationSession>.Update
            .Set(item => item.TokenId, tokenId)
            .Set(item => item.TokenFingerprint, tokenFingerprint)
            .Set(item => item.LastActivityAtUtc, nowUtc)
            .Set(item => item.IdleExpiresAtUtc, idleExpiresAtUtc)
            .Set(item => item.TokenExpiresAtUtc, tokenExpiresAtUtc);
        var result = await Sessions.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        if (result.ModifiedCount != 1)
            return false;

        var session = await Sessions.Find(item => item.Id == sessionId)
            .FirstAsync(cancellationToken);
        await Audit.InsertOneAsync(new AuthenticationAuditEntry
        {
            SessionId = session.Id,
            UserId = session.UserId,
            Email = session.Email,
            EventType = AuthenticationEventTypes.TokenRenewed,
            OccurredAtUtc = nowUtc
        }, cancellationToken: cancellationToken);
        return true;
    }

    public async Task<bool> ValidateAndTouchAsync(
        string sessionId,
        DateTime nowUtc,
        TimeSpan inactivityTimeout,
        CancellationToken cancellationToken = default)
    {
        var session = await Sessions.Find(item => item.Id == sessionId)
            .FirstOrDefaultAsync(cancellationToken);
        if (session is null || session.ClosedAtUtc is not null)
            return false;

        if (nowUtc >= session.AbsoluteExpiresAtUtc)
        {
            await CloseAsync(
                sessionId,
                SessionCloseReasons.AbsoluteExpiration,
                nowUtc,
                cancellationToken);
            return false;
        }

        if (nowUtc >= session.IdleExpiresAtUtc || nowUtc >= session.TokenExpiresAtUtc)
        {
            await CloseAsync(
                sessionId,
                SessionCloseReasons.Inactivity,
                nowUtc,
                cancellationToken);
            return false;
        }

        var nextIdleExpiration = nowUtc.Add(inactivityTimeout);
        if (nextIdleExpiration > session.AbsoluteExpiresAtUtc)
            nextIdleExpiration = session.AbsoluteExpiresAtUtc;

        var filter = Builders<AuthenticationSession>.Filter.And(
            Builders<AuthenticationSession>.Filter.Eq(item => item.Id, sessionId),
            Builders<AuthenticationSession>.Filter.Eq(item => item.ClosedAtUtc, null),
            Builders<AuthenticationSession>.Filter.Gt(item => item.IdleExpiresAtUtc, nowUtc),
            Builders<AuthenticationSession>.Filter.Gt(item => item.TokenExpiresAtUtc, nowUtc),
            Builders<AuthenticationSession>.Filter.Gt(item => item.AbsoluteExpiresAtUtc, nowUtc));
        var update = Builders<AuthenticationSession>.Update
            .Set(item => item.LastActivityAtUtc, nowUtc)
            .Set(item => item.IdleExpiresAtUtc, nextIdleExpiration);
        var result = await Sessions.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.MatchedCount == 1;
    }

    public async Task<bool> CloseAsync(
        string sessionId,
        string reason,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<AuthenticationSession>.Filter.And(
            Builders<AuthenticationSession>.Filter.Eq(item => item.Id, sessionId),
            Builders<AuthenticationSession>.Filter.Eq(item => item.ClosedAtUtc, null));
        var update = Builders<AuthenticationSession>.Update
            .Set(item => item.ClosedAtUtc, nowUtc)
            .Set(item => item.CloseReason, reason);
        var result = await Sessions.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        if (result.ModifiedCount != 1)
            return false;

        var session = await Sessions.Find(item => item.Id == sessionId)
            .FirstAsync(cancellationToken);
        await Audit.InsertOneAsync(new AuthenticationAuditEntry
        {
            SessionId = session.Id,
            UserId = session.UserId,
            Email = session.Email,
            EventType = AuthenticationEventTypes.SessionClosed,
            OccurredAtUtc = nowUtc,
            CloseReason = reason
        }, cancellationToken: cancellationToken);
        return true;
    }

    public async Task CloseExpiredAsync(
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<AuthenticationSession>.Filter.And(
            Builders<AuthenticationSession>.Filter.Eq(item => item.ClosedAtUtc, null),
            Builders<AuthenticationSession>.Filter.Or(
                Builders<AuthenticationSession>.Filter.Lte(item => item.IdleExpiresAtUtc, nowUtc),
                Builders<AuthenticationSession>.Filter.Lte(item => item.TokenExpiresAtUtc, nowUtc),
                Builders<AuthenticationSession>.Filter.Lte(item => item.AbsoluteExpiresAtUtc, nowUtc)));
        var expired = await Sessions.Find(filter).ToListAsync(cancellationToken);
        foreach (var session in expired)
        {
            var reason = nowUtc >= session.AbsoluteExpiresAtUtc
                ? SessionCloseReasons.AbsoluteExpiration
                : SessionCloseReasons.Inactivity;
            await CloseAsync(session.Id, reason, nowUtc, cancellationToken);
        }
    }

    public Task DeleteClosedSessionsAsync(
        DateTime nowUtc,
        CancellationToken cancellationToken = default) =>
        Sessions.DeleteManyAsync(
            item => item.ClosedAtUtc != null && item.ClosedAtUtc <= nowUtc,
            cancellationToken);
}

internal sealed class SessionMaintenanceService(
    IServiceScopeFactory scopeFactory,
    IOptions<JwtSettings> options,
    ILogger<SessionMaintenanceService> logger) : BackgroundService
{
    private readonly TimeSpan _sweepInterval = TimeSpan.FromMinutes(
        Math.Max(1, options.Value.ExpirationSweepMinutes));
    private readonly TimeSpan _cleanupInterval = TimeSpan.FromHours(
        Math.Max(1, options.Value.TokenCleanupHours));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanupUtc = DateTime.MinValue;
        using var timer = new PeriodicTimer(_sweepInterval);

        do
        {
            try
            {
                var nowUtc = DateTime.UtcNow;
                await using var scope = scopeFactory.CreateAsyncScope();
                var maintenance = scope.ServiceProvider
                    .GetRequiredService<IAuthenticationSessionMaintenance>();
                await maintenance.CloseExpiredAsync(nowUtc, stoppingToken);
                if (nowUtc >= nextCleanupUtc)
                {
                    await maintenance.DeleteClosedSessionsAsync(nowUtc, stoppingToken);
                    nextCleanupUtc = nowUtc.Add(_cleanupInterval);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "No se pudo completar el mantenimiento de sesiones.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
