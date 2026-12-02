using System.Collections.Concurrent;
using BHMHockey.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BHMHockey.Api.Services;

/// <summary>
/// Process-wide cache of <see cref="AccountSessionState"/>, one entry per user.
/// The API runs as a single instance, so an in-memory cache plus eviction on
/// every write is enough to make changes take effect immediately.
/// </summary>
public sealed class AccountSessionCache
{
    /// <summary>
    /// How long an entry may be served before the database is asked again.
    /// This only bounds how long a change made OUTSIDE the API (straight in the
    /// database) takes to be noticed; changes made through the API evict.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly IMemoryCache _cache;

    // Counts evictions per user. A lookup that started before an eviction read
    // the old state, and must not put it back after the eviction removed it.
    private readonly ConcurrentDictionary<Guid, long> _generations = new();
    private readonly object _gate = new();

    public AccountSessionCache(IMemoryCache cache)
    {
        _cache = cache;
    }

    private static string Key(Guid userId) => $"account-session:{userId:N}";

    public bool TryGet(Guid userId, out AccountSessionState? state) =>
        _cache.TryGetValue(Key(userId), out state) && state != null;

    /// <summary>Take this BEFORE reading the database, and hand it to <see cref="Set"/>.</summary>
    public long Generation(Guid userId) => _generations.GetValueOrDefault(userId);

    /// <summary>Stores the state unless the user was evicted since <paramref name="generationAtLoadStart"/>.</summary>
    public void Set(Guid userId, AccountSessionState state, long generationAtLoadStart)
    {
        lock (_gate)
        {
            if (Generation(userId) != generationAtLoadStart)
            {
                return;
            }

            _cache.Set(Key(userId), state, Lifetime);
        }
    }

    public void Evict(Guid userId)
    {
        lock (_gate)
        {
            _generations.AddOrUpdate(userId, 1, (_, generation) => generation + 1);
            _cache.Remove(Key(userId));
        }
    }
}

public class AccountSessionService : IAccountSessionService
{
    private readonly AppDbContext _context;
    private readonly AccountSessionCache _cache;
    private readonly ILogger<AccountSessionService> _logger;

    public AccountSessionService(
        AppDbContext context,
        AccountSessionCache cache,
        ILogger<AccountSessionService> logger)
    {
        _context = context;
        _cache = cache;
        _logger = logger;
    }

    public async Task<SessionCheck> CheckAsync(
        Guid userId, int tokenVersion, string? tokenId, CancellationToken cancellationToken = default)
    {
        if (_cache.TryGet(userId, out var cached))
        {
            var verdict = Evaluate(cached, tokenVersion, tokenId);
            if (verdict.IsValid)
            {
                return verdict;
            }

            // Never turn a token away on the strength of a cached copy. A wrong
            // rejection signs the person out for good on every app version, so
            // it is only ever issued from what the database says right now.
        }

        var current = await LoadAndCacheAsync(userId, cancellationToken);
        return Evaluate(current, tokenVersion, tokenId);
    }

    public void Evict(Guid userId) => _cache.Evict(userId);

    public async Task<int> PurgeExpiredRevokedTokensAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var expired = await _context.RevokedTokens
            .Where(r => r.ExpiresAt <= now)
            .ToListAsync(cancellationToken);

        if (expired.Count == 0)
        {
            return 0;
        }

        // An expired token is refused on its expiry alone, so these rows change
        // nothing and no cache entry needs evicting.
        _context.RevokedTokens.RemoveRange(expired);
        await _context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Purged {Count} revoked-token rows whose tokens had expired", expired.Count);
        return expired.Count;
    }

    /// <summary>
    /// Reads the account's state from the database. Returns null when there is
    /// no such account; throws when the database could not answer.
    /// </summary>
    protected virtual async Task<AccountSessionState?> LoadFromDatabaseAsync(
        Guid userId, CancellationToken cancellationToken)
    {
        var account = await _context.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.Role, u.TokenVersion, EmailVerified = u.EmailVerifiedAt != null })
            .FirstOrDefaultAsync(cancellationToken);

        if (account == null)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        var revoked = await _context.RevokedTokens
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.ExpiresAt > now)
            .Select(r => r.Jti)
            .ToListAsync(cancellationToken);

        return new AccountSessionState(
            account.IsActive,
            account.Role,
            account.TokenVersion,
            revoked.ToHashSet(StringComparer.Ordinal),
            account.EmailVerified);
    }

    private async Task<AccountSessionState?> LoadAndCacheAsync(Guid userId, CancellationToken cancellationToken)
    {
        var generation = _cache.Generation(userId);
        var state = await LoadFromDatabaseAsync(userId, cancellationToken);

        if (state != null)
        {
            _cache.Set(userId, state, generation);
        }

        return state;
    }

    private static SessionCheck Evaluate(AccountSessionState? state, int tokenVersion, string? tokenId)
    {
        if (state == null)
        {
            return SessionCheck.Rejected("the account does not exist");
        }

        if (!state.IsActive)
        {
            return SessionCheck.Rejected("the account is deactivated");
        }

        if (state.TokenVersion != tokenVersion)
        {
            return SessionCheck.Rejected("the token was issued before the account's sessions were ended");
        }

        if (tokenId != null && state.RevokedTokenIds.Contains(tokenId))
        {
            return SessionCheck.Rejected("the token was logged out");
        }

        return SessionCheck.Valid(state.Role, state.EmailVerified);
    }
}
