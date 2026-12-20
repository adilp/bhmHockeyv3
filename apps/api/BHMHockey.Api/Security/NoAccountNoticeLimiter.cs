using System.Security.Cryptography;
using System.Text;

namespace BHMHockey.Api.Security;

/// <summary>
/// The two limits on the "no account uses this address" email, read from the
/// "PasswordReset" section (environment: PasswordReset__Name). A value that is
/// missing or not a whole number takes its default rather than stopping anything.
/// </summary>
public static class NoAccountNoticeSettings
{
    public const int DefaultHoursBetweenNoticesPerAddress = 24;
    public const int DefaultMaxNoticesPerHour = 5;

    /// <summary>One address gets at most one notice in this many hours. Below 1 means the default.</summary>
    public static TimeSpan IntervalPerAddress(IConfiguration configuration) =>
        TimeSpan.FromHours(
            int.TryParse(configuration["PasswordReset:NoAccountNoticeHoursPerAddress"], out var hours) && hours >= 1
                ? hours
                : DefaultHoursBetweenNoticesPerAddress);

    /// <summary>
    /// Notices sent to all addresses together in any one hour. Zero or less
    /// sends none at all - the off switch. (Unlike the LoginSecurity limits,
    /// zero does NOT mean "unlimited": this limit protects other people's inboxes.)
    /// </summary>
    public static int MaxPerHour(IConfiguration configuration) =>
        int.TryParse(configuration["PasswordReset:MaxNoAccountNoticesPerHour"], out var max)
            ? max
            : DefaultMaxNoticesPerHour;
}

/// <summary>
/// The first value is a refusal on purpose: an unset decision (or a loose mock
/// of the limiter) must never read as "send".
/// </summary>
public enum NoAccountNoticeDecision
{
    /// <summary>The cap is set to zero: no notices are sent.</summary>
    SwitchedOff,
    /// <summary>This address already got one inside the per-address interval.</summary>
    AlreadySentToAddress,
    /// <summary>The cap across all addresses for the past hour is used up.</summary>
    HourlyCapReached,
    /// <summary>Too many addresses are being remembered to take on another.</summary>
    TooManyAddresses,
    /// <summary>Go ahead; the notice has been counted against both limits.</summary>
    Send
}

/// <summary>
/// Decides whether a "no account uses this address" email may be sent. See
/// <see cref="NoAccountNoticeLimiter"/> for the rules.
/// </summary>
public interface INoAccountNoticeLimiter
{
    /// <summary>The per-address interval in effect (for log lines).</summary>
    TimeSpan IntervalPerAddress { get; }

    /// <summary>The hourly cap in effect (for log lines).</summary>
    int MaxPerHour { get; }

    /// <summary>
    /// Call before sending. <see cref="NoAccountNoticeDecision.Send"/> counts the
    /// notice straight away, so requests arriving together cannot all get through.
    /// </summary>
    NoAccountNoticeDecision Begin(string? email);

    /// <summary>
    /// The send failed: let this address be tried again. The attempt still counts
    /// against the hourly cap, so a mail outage cannot turn into endless retries.
    /// </summary>
    void SendFailed(string? email);
}

/// <summary>
/// Limits the email that tells an address nobody has an account with it
/// (PasswordResetService). Anyone can type any address into "Forgot Password",
/// so without limits this would let a stranger make the server write to people
/// who have never heard of BHM Hockey.
///
///  1. One address: one notice per 24 hours.
///  2. All addresses together: 5 notices in any one hour. Real need is a
///     handful a week; the cap is what a stranger with a list of addresses
///     could make the server send, and bounces count against the sender.
///
/// In memory and per process, like <see cref="LoginThrottle"/>: the app runs as
/// one instance, and a restart forgetting the counts is acceptable. Nothing
/// about a non-user is written anywhere durable, and the key is a hash of the
/// address (trimmed, lower-cased), never the address.
/// </summary>
public sealed class NoAccountNoticeLimiter : INoAccountNoticeLimiter
{
    /// <summary>
    /// Memory bound. The two limits together keep the table far below this
    /// (5 an hour for 24 hours is 120); it only matters if they are configured
    /// much looser, and then a full table refuses rather than forgets.
    /// </summary>
    public const int MaxTrackedAddresses = 10000;

    private static readonly TimeSpan CapWindow = TimeSpan.FromHours(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastNotice = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _recentNotices = new();
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;

    public NoAccountNoticeLimiter(IConfiguration configuration, TimeProvider clock)
    {
        _configuration = configuration;
        _clock = clock;
    }

    public TimeSpan IntervalPerAddress => NoAccountNoticeSettings.IntervalPerAddress(_configuration);

    public int MaxPerHour => NoAccountNoticeSettings.MaxPerHour(_configuration);

    /// <summary>Addresses currently remembered (for tests of the memory bound).</summary>
    public int TrackedAddresses
    {
        get { lock (_gate) return _lastNotice.Count; }
    }

    public NoAccountNoticeDecision Begin(string? email)
    {
        var key = AddressKey(email);
        var maxPerHour = MaxPerHour;
        if (key == null || maxPerHour <= 0)
        {
            return NoAccountNoticeDecision.SwitchedOff;
        }

        var interval = IntervalPerAddress;
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            if (_lastNotice.TryGetValue(key, out var last))
            {
                if (now - last < interval)
                {
                    return NoAccountNoticeDecision.AlreadySentToAddress;
                }
                _lastNotice.Remove(key);
            }

            while (_recentNotices.Count > 0 && now - _recentNotices.Peek() >= CapWindow)
            {
                _recentNotices.Dequeue();
            }
            if (_recentNotices.Count >= maxPerHour)
            {
                return NoAccountNoticeDecision.HourlyCapReached;
            }

            if (_lastNotice.Count >= MaxTrackedAddresses)
            {
                foreach (var old in _lastNotice.Where(e => now - e.Value >= interval).Select(e => e.Key).ToList())
                {
                    _lastNotice.Remove(old);
                }
                // Dropping an address that is still inside its interval would let it
                // be written to again, so a full table sends nothing instead
                if (_lastNotice.Count >= MaxTrackedAddresses)
                {
                    return NoAccountNoticeDecision.TooManyAddresses;
                }
            }

            _lastNotice[key] = now;
            _recentNotices.Enqueue(now);
            return NoAccountNoticeDecision.Send;
        }
    }

    public void SendFailed(string? email)
    {
        var key = AddressKey(email);
        if (key == null) return;

        lock (_gate)
        {
            _lastNotice.Remove(key);
        }
    }

    /// <summary>
    /// A fixed-size stand-in for the address, so that neither the table's size
    /// per entry nor its contents depend on what was typed.
    /// </summary>
    private static string? AddressKey(string? email)
    {
        var normalized = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0) return null;

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToBase64String(hash, 0, 16);
    }
}
