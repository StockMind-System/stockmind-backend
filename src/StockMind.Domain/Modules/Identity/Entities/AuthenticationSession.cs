namespace StockMind.Identity.Domain.Entities;

public static class SessionCloseReasons
{
    public const string Voluntary = "Voluntary";
    public const string Inactivity = "Inactivity";
    public const string AbsoluteExpiration = "AbsoluteExpiration";
}

public static class AuthenticationEventTypes
{
    public const string LoginSucceeded = "LoginSucceeded";
    public const string LoginFailed = "LoginFailed";
    public const string TokenIssued = "TokenIssued";
    public const string TokenRenewed = "TokenRenewed";
    public const string SessionClosed = "SessionClosed";
}

public sealed class AuthenticationSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string TokenId { get; set; } = string.Empty;
    public string TokenFingerprint { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime LastActivityAtUtc { get; set; }
    public DateTime IdleExpiresAtUtc { get; set; }
    public DateTime TokenExpiresAtUtc { get; set; }
    public DateTime AbsoluteExpiresAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public string? CloseReason { get; set; }
}

public sealed class AuthenticationAuditEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? SessionId { get; set; }
    public string? UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public DateTime OccurredAtUtc { get; set; }
    public string? CloseReason { get; set; }
}
