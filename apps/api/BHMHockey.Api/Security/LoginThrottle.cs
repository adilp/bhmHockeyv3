using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace BHMHockey.Api.Security;

/// <summary>Whether an attempt may go ahead, and if not, how long until one may.</summary>
public readonly record struct ThrottleDecision(bool Allowed, TimeSpan RetryAfter)
{
    public static ThrottleDecision Allow => new(true, TimeSpan.Zero);
    public static ThrottleDecision Refuse(TimeSpan retryAfter) => new(false, retryAfter);
}

/// <summary>
/// Slows down password guessing. See <see cref="LoginThrottle"/> for the rules.
/// </summary>
public interface ILoginThrottle
{
    /// <summary>
    /// Call before checking a login. An allowed attempt is counted as a failure
    /// straight away; <see cref="LoginSucceeded"/> wipes the count. Counting
    /// first means a burst of simultaneous guesses cannot all slip through
    /// before the first failure is recorded.
    /// </summary>
    ThrottleDecision BeginLogin(string? email, ClientAddress? address);

    /// <summary>The password was right: forget this email's failures from this address and overall.</summary>
    void LoginSucceeded(string? email, ClientAddress? address);

    /// <summary>
    /// Forget every failure recorded for an email, from all addresses. Called
    /// when the password has just been replaced by a reset, so the owner is not
    /// kept waiting on a count built up against the old password.
    /// </summary>
    void ForgetLoginFailures(string? email);

    /// <summary>Call before checking the current password on change-password. Counted like a login attempt.</summary>
    ThrottleDecision BeginCurrentPasswordCheck(Guid userId);

    /// <summary>The current password was right: forget this account's wrong tries.</summary>
    void CurrentPasswordVerified(Guid userId);
}

/// <summary>
/// In-memory attempt counters. The app runs as one instance, and a restart
/// clearing the counters is acceptable.
///
/// Login, three layers (all defaults are in <see cref="LoginSecurityOptions"/>):
///  1. One email from one address: after 5 failures in a row, attempts are
///     refused for 1 minute; each further failure doubles that, up to 15 minutes.
///  2. One email from all addresses together: after 20 failures in a row,
///     attempts are refused for 1 minute after each further failure. This one
///     does not grow, because anyone can cause it for someone else's email.
///  3. (Elsewhere) a generous per-address cap on all sign-in requests.
///
/// The key is the email as typed (trimmed, lower-cased), whether or not an
/// account exists - so being throttled says nothing about who is registered.
///
/// What this never does: touch a session, or refuse for longer than the cap.
/// Attempts made while refused are not counted and do not extend the wait.
/// </summary>
public sealed class LoginThrottle : ILoginThrottle
{
    private sealed class Entry
    {
        public int Failures;
        public DateTimeOffset LastAttempt;
        public DateTimeOffset RefusedUntil;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _logins = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Entry> _currentPasswordChecks = new();
    private readonly IOptions<LoginSecurityOptions> _options;
    private readonly TimeProvider _clock;

    public LoginThrottle(IOptions<LoginSecurityOptions> options, TimeProvider clock)
    {
        _options = options;
        _clock = clock;
    }

    /// <summary>Entries currently held (for tests of the memory bound).</summary>
    public int TrackedLoginEntries
    {
        get { lock (_gate) return _logins.Count; }
    }

    public ThrottleDecision BeginLogin(string? email, ClientAddress? address)
    {
        var emailKey = EmailKey(email);
        if (emailKey == null)
        {
            return ThrottleDecision.Allow; // nothing to count against; the request fails validation anyway
        }

        var options = _options.Value;
        var now = _clock.GetUtcNow();
        var accountKey = AccountKey(emailKey);
        var pairKey = address == null || options.MaxFailedLoginsPerAddress <= 0 ? null : PairKey(emailKey, address);
        var countPerAccount = options.MaxFailedLoginsPerAccount > 0;

        lock (_gate)
        {
            var account = Live(_logins, accountKey, now, options);
            var pair = pairKey == null ? null : Live(_logins, pairKey, now, options);

            var refusedUntil = Later(account?.RefusedUntil, pair?.RefusedUntil);
            if (refusedUntil > now)
            {
                return ThrottleDecision.Refuse(refusedUntil - now);
            }

            if (pairKey != null)
            {
                pair ??= Add(_logins, pairKey, now, options);
                pair.Failures++;
                pair.LastAttempt = now;
                if (pair.Failures >= options.MaxFailedLoginsPerAddress)
                {
                    pair.RefusedUntil = now + GrowingWait(pair.Failures - options.MaxFailedLoginsPerAddress, options);
                }
            }

            if (countPerAccount)
            {
                account ??= Add(_logins, accountKey, now, options);
                account.Failures++;
                account.LastAttempt = now;
                if (account.Failures >= options.MaxFailedLoginsPerAccount)
                {
                    account.RefusedUntil = now + options.Lockout;
                }
            }

            return ThrottleDecision.Allow;
        }
    }

    public void LoginSucceeded(string? email, ClientAddress? address)
    {
        var emailKey = EmailKey(email);
        if (emailKey == null) return;

        lock (_gate)
        {
            _logins.Remove(AccountKey(emailKey));
            if (address != null)
            {
                _logins.Remove(PairKey(emailKey, address));
            }
        }
    }

    public void ForgetLoginFailures(string? email)
    {
        var emailKey = EmailKey(email);
        if (emailKey == null) return;

        var accountKey = AccountKey(emailKey);
        var pairPrefix = PairPrefix(emailKey);
        lock (_gate)
        {
            _logins.Remove(accountKey);
            var pairs = _logins.Keys.Where(k => k.StartsWith(pairPrefix, StringComparison.Ordinal)).ToList();
            foreach (var key in pairs)
            {
                _logins.Remove(key);
            }
        }
    }

    public ThrottleDecision BeginCurrentPasswordCheck(Guid userId)
    {
        var options = _options.Value;
        if (options.MaxWrongCurrentPasswords <= 0)
        {
            return ThrottleDecision.Allow;
        }

        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            var entry = Live(_currentPasswordChecks, userId, now, options);
            if (entry != null && entry.RefusedUntil > now)
            {
                return ThrottleDecision.Refuse(entry.RefusedUntil - now);
            }

            entry ??= Add(_currentPasswordChecks, userId, now, options);
            entry.Failures++;
            entry.LastAttempt = now;
            if (entry.Failures >= options.MaxWrongCurrentPasswords)
            {
                entry.RefusedUntil = now + GrowingWait(entry.Failures - options.MaxWrongCurrentPasswords, options);
            }

            return ThrottleDecision.Allow;
        }
    }

    public void CurrentPasswordVerified(Guid userId)
    {
        lock (_gate)
        {
            _currentPasswordChecks.Remove(userId);
        }
    }

    // ---- helpers ---------------------------------------------------------

    /// <summary>The first wait, doubled once per failure past the limit, never beyond the cap.</summary>
    private static TimeSpan GrowingWait(int failuresPastLimit, LoginSecurityOptions options)
    {
        var doublings = Math.Clamp(failuresPastLimit, 0, 30);
        var seconds = options.Lockout.TotalSeconds * Math.Pow(2, doublings);
        return TimeSpan.FromSeconds(Math.Min(seconds, options.MaxLockout.TotalSeconds));
    }

    private static DateTimeOffset Later(DateTimeOffset? a, DateTimeOffset? b)
    {
        var first = a ?? DateTimeOffset.MinValue;
        var second = b ?? DateTimeOffset.MinValue;
        return first > second ? first : second;
    }

    private static bool IsForgotten(Entry entry, DateTimeOffset now, LoginSecurityOptions options) =>
        entry.RefusedUntil <= now && now - entry.LastAttempt > options.FailureMemory;

    /// <summary>The entry for a key, unless there is none or it is old enough to forget.</summary>
    private static Entry? Live<TKey>(Dictionary<TKey, Entry> entries, TKey key, DateTimeOffset now, LoginSecurityOptions options)
        where TKey : notnull
    {
        if (!entries.TryGetValue(key, out var entry)) return null;
        if (!IsForgotten(entry, now, options)) return entry;

        entries.Remove(key);
        return null;
    }

    private static Entry Add<TKey>(Dictionary<TKey, Entry> entries, TKey key, DateTimeOffset now, LoginSecurityOptions options)
        where TKey : notnull
    {
        var capacity = Math.Max(100, options.MaxTrackedEntries);
        if (entries.Count >= capacity)
        {
            MakeRoom(entries, now, options, capacity);
        }

        var entry = new Entry { LastAttempt = now };
        entries[key] = entry;
        return entry;
    }

    /// <summary>
    /// Keeps memory bounded when someone sends endless made-up emails. Forgotten
    /// entries go first. If that is not enough, a tenth of the table is dropped,
    /// least valuable first: entries not currently refusing, with the fewest
    /// failures, oldest first - so a flood of one-off emails pushes out its own
    /// entries long before it reaches an account that is really being guessed at.
    /// </summary>
    private static void MakeRoom<TKey>(Dictionary<TKey, Entry> entries, DateTimeOffset now, LoginSecurityOptions options, int capacity)
        where TKey : notnull
    {
        foreach (var key in entries.Where(e => IsForgotten(e.Value, now, options)).Select(e => e.Key).ToList())
        {
            entries.Remove(key);
        }

        if (entries.Count < capacity) return;

        var drop = Math.Max(1, capacity / 10);
        var victims = entries
            .OrderBy(e => e.Value.RefusedUntil > now ? 1 : 0)
            .ThenBy(e => e.Value.Failures)
            .ThenBy(e => e.Value.LastAttempt)
            .Take(drop)
            .Select(e => e.Key)
            .ToList();
        foreach (var key in victims)
        {
            entries.Remove(key);
        }
    }

    /// <summary>
    /// A fixed-size stand-in for the email: the throttle key only, never used to
    /// find an account. Hashing bounds the memory per entry whatever is sent,
    /// and keeps typed emails out of the process's memory.
    /// </summary>
    private static string? EmailKey(string? email)
    {
        var normalized = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0) return null;

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToBase64String(hash, 0, 16);
    }

    private static string AccountKey(string emailKey) => "a:" + emailKey;
    private static string PairPrefix(string emailKey) => "p:" + emailKey + "|";
    private static string PairKey(string emailKey, ClientAddress address) => PairPrefix(emailKey) + address.Key;
}
