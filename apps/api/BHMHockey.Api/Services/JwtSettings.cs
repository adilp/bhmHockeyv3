using System.Globalization;

namespace BHMHockey.Api.Services;

/// <summary>
/// Reads the login token lifetime (<c>Jwt:ExpiryMinutes</c>) in one place, so
/// startup and token generation cannot disagree about it.
/// </summary>
public static class JwtSettings
{
    public const string ExpiryMinutesKey = "Jwt:ExpiryMinutes";

    /// <summary>
    /// One year. There is no refresh flow, so when a token expires the person
    /// is sent back to the login screen; anything short does that on a timer.
    /// </summary>
    public const int DefaultExpiryMinutes = 525_600;

    /// <summary>Ten years. Anything longer is a typo, and far enough out overflows the date.</summary>
    public const int MaxExpiryMinutes = 5_256_000;

    /// <summary>
    /// The configured lifetime in minutes. Throws when the setting is present
    /// but is not a whole number of minutes between 1 and <see cref="MaxExpiryMinutes"/>:
    /// better to refuse to start than to issue tokens that are already expired.
    /// </summary>
    public static int GetExpiryMinutes(IConfiguration configuration)
    {
        var raw = configuration[ExpiryMinutesKey];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultExpiryMinutes;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || minutes <= 0
            || minutes > MaxExpiryMinutes)
        {
            throw new InvalidOperationException(
                $"{ExpiryMinutesKey} (environment variable Jwt__ExpiryMinutes) is \"{raw}\". " +
                $"It must be a whole number of minutes between 1 and {MaxExpiryMinutes} " +
                $"(for example {DefaultExpiryMinutes} for one year).");
        }

        return minutes;
    }

    /// <summary>For the startup log line, e.g. "525600 minutes (365.0 days)".</summary>
    public static string Describe(int minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"{minutes} minutes ({minutes / 1440.0:F1} days)");
}
