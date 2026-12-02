namespace BHMHockey.Api.Security;

/// <summary>
/// Limits for password login, bound from the optional "LoginSecurity"
/// configuration section (environment variables: LoginSecurity__Name). Every
/// value has a default, so nothing has to be configured for these to apply.
///
/// These limits slow guessing down; none of them ends a session or locks an
/// account for good. A refused attempt always becomes possible again on its own.
/// </summary>
public class LoginSecurityOptions
{
    public const string SectionName = "LoginSecurity";

    // ---- Who is calling -------------------------------------------------

    /// <summary>
    /// Request header the hosting proxy puts the caller's address in.
    /// DigitalOcean App Platform uses "do-connecting-ip". Empty means there is
    /// no proxy and the connection's own address is the caller's.
    /// </summary>
    public string ClientAddressHeader { get; set; } = "do-connecting-ip";

    /// <summary>
    /// How many trusted proxies write to that header. The caller's address is
    /// read this many entries from the END of the header's values, so anything
    /// a caller sends in the header themselves lands in front of it and is ignored.
    /// </summary>
    public int ClientAddressProxyHops { get; set; } = 1;

    // ---- Wrong passwords at login ---------------------------------------

    /// <summary>Failed logins in a row for one email from one address before attempts are refused for a while.</summary>
    public int MaxFailedLoginsPerAddress { get; set; } = 5;

    /// <summary>Failed logins in a row for one email from ALL addresses before attempts are refused for a while.</summary>
    public int MaxFailedLoginsPerAccount { get; set; } = 20;

    /// <summary>First refusal period. For one email + address it doubles with every further failure.</summary>
    public int LockoutSeconds { get; set; } = 60;

    /// <summary>The longest a refusal period can grow to.</summary>
    public int MaxLockoutSeconds { get; set; } = 900;

    /// <summary>Failures are forgotten after this long without another attempt.</summary>
    public int FailureMemoryMinutes { get; set; } = 60;

    /// <summary>Upper bound on remembered email/address pairs, so made-up emails cannot use up memory.</summary>
    public int MaxTrackedEntries { get; set; } = 20000;

    // ---- Wrong "current password" on change-password --------------------

    /// <summary>Wrong current passwords in a row for one account before change-password is refused for a while.</summary>
    public int MaxWrongCurrentPasswords { get; set; } = 5;

    // ---- All sign-in requests from one address --------------------------

    /// <summary>
    /// Requests one address may send to the sign-in endpoints (login, register,
    /// forgot/reset password) per window. Many players share an address (rink
    /// wifi, a mobile carrier), so this is deliberately far above normal use.
    /// Zero or less turns this limit off.
    /// </summary>
    public int AuthRequestsPerAddress { get; set; } = 60;

    public int AuthRequestWindowSeconds { get; set; } = 60;

    // ---- Admin-issued temporary passwords --------------------------------

    /// <summary>How long an admin-issued temporary password can be used to log in.</summary>
    public int TemporaryPasswordHours { get; set; } = 72;

    public TimeSpan Lockout => TimeSpan.FromSeconds(Math.Max(1, LockoutSeconds));
    public TimeSpan MaxLockout => TimeSpan.FromSeconds(Math.Max(Math.Max(1, LockoutSeconds), MaxLockoutSeconds));
    public TimeSpan FailureMemory => TimeSpan.FromMinutes(Math.Max(1, FailureMemoryMinutes));
    public TimeSpan AuthRequestWindow => TimeSpan.FromSeconds(Math.Max(1, AuthRequestWindowSeconds));

    /// <summary>
    /// The temporary-password lifetime, for services that only hold an
    /// <see cref="IConfiguration"/>. Falls back to the default when unset or invalid.
    /// </summary>
    public static TimeSpan TemporaryPasswordLifetime(IConfiguration configuration)
    {
        var configured = configuration[$"{SectionName}:{nameof(TemporaryPasswordHours)}"];
        var hours = int.TryParse(configured, out var parsed) && parsed > 0
            ? parsed
            : new LoginSecurityOptions().TemporaryPasswordHours;
        return TimeSpan.FromHours(hours);
    }
}
