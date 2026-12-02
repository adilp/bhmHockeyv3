namespace BHMHockey.Api.Services;

/// <summary>
/// What the server currently knows about an account that decides whether one
/// of its login tokens is still good: is the account active, what role does it
/// hold, which token version is current, and which individual tokens were
/// logged out.
/// </summary>
public sealed record AccountSessionState(
    bool IsActive,
    string Role,
    int TokenVersion,
    IReadOnlySet<string> RevokedTokenIds,
    bool EmailVerified = true);

/// <summary>The verdict on one token. Role is the account's current role when valid.</summary>
public readonly record struct SessionCheck(bool IsValid, string? Role, string? FailureReason, bool EmailVerified = true)
{
    public static SessionCheck Valid(string role, bool emailVerified = true) => new(true, role, null, emailVerified);
    public static SessionCheck Rejected(string reason) => new(false, null, reason);
}

/// <summary>
/// Decides, on every authenticated request, whether the presented token is
/// still good, and ends tokens early.
///
/// Account state is cached per user for <see cref="AccountSessionCache.Lifetime"/>.
/// Every code path that changes it calls <see cref="Evict"/> after saving, so a
/// change made through the API takes effect on the very next request; only a
/// change made straight in the database waits out the cache.
/// </summary>
public interface IAccountSessionService
{
    /// <summary>
    /// Checks a token against the account. A lookup that fails THROWS - it
    /// never returns Rejected. "The database is down" must not be mistaken for
    /// "your login is dead", because every app version deletes its saved login
    /// when it is told the latter.
    /// </summary>
    /// <param name="tokenVersion">The token's version claim; 0 when it has none.</param>
    /// <param name="tokenId">The token's jti claim, if it has one.</param>
    Task<SessionCheck> CheckAsync(Guid userId, int tokenVersion, string? tokenId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forget the cached state for a user. Call AFTER saving any change to
    /// IsActive, Role, TokenVersion or the user's revoked tokens.
    /// </summary>
    void Evict(Guid userId);

    /// <summary>Delete revoked-token rows whose token has expired anyway. Returns the number removed.</summary>
    Task<int> PurgeExpiredRevokedTokensAsync(CancellationToken cancellationToken = default);
}
