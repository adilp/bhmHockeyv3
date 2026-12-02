using System.Text.RegularExpressions;

namespace BHMHockey.Api.Services;

/// <summary>
/// Normalizes and validates a Venmo handle before it is stored. The handle is later
/// placed in a payment link (venmo://paycharge?...&amp;recipients={handle} and
/// https://venmo.com/{handle}), so nothing but a Venmo username may be kept.
///
/// Input is forgiven first: surrounding spaces, a leading "@", and a pasted profile
/// link (venmo.com/u/name, venmo.com/name, with or without https:// and www.) all
/// reduce to the username. What remains must be a Venmo username as Venmo publishes
/// it: "between 5 and 30 characters (no special characters other than - and _)"
/// (Venmo Help Center, "Check or Edit Your Username",
/// https://help.venmo.com/cs/articles/check-or-edit-your-username-vhel208).
///
/// The stored form is the bare username, without "@". Every app version strips a
/// leading "@" itself before building the link, so both forms work in the app; the
/// bare form is the one that is safe to drop into a URL as is.
/// </summary>
public static class VenmoHandleValidator
{
    public const int MinLength = 5;
    public const int MaxLength = 30;

    public const string InvalidMessage =
        "Venmo handle must be your Venmo username: 5 to 30 letters, numbers, hyphens or underscores (for example @jane-doe).";

    private static readonly Regex Username = new(
        @"\A[A-Za-z0-9_-]{5,30}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // venmo.com/u/name, venmo.com/name, account.venmo.com/u/name - scheme, "www.", a
    // trailing slash and a query or fragment are all optional
    private static readonly Regex ProfileLink = new(
        @"\A(?:https?://)?(?:www\.|account\.)?venmo\.com/(?:u/)?@?(?<name>[^/?#\s]+)/?(?:[?#]\S*)?\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// The bare username, or null when the input is null, empty or only spaces (no
    /// handle). Throws InvalidOperationException(<see cref="InvalidMessage"/>) for
    /// anything that is not a Venmo username after normalization.
    /// </summary>
    public static string? Normalize(string? input)
    {
        if (!TryNormalize(input, out var handle))
        {
            throw new InvalidOperationException(InvalidMessage);
        }
        return handle;
    }

    /// <summary>
    /// False when the input is not a Venmo username after normalization. True with a
    /// null <paramref name="handle"/> when there is no handle at all.
    /// </summary>
    public static bool TryNormalize(string? input, out string? handle)
    {
        handle = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            return true;
        }

        var candidate = input.Trim();

        var link = ProfileLink.Match(candidate);
        if (link.Success)
        {
            candidate = link.Groups["name"].Value;
        }
        else if (candidate.StartsWith('@'))
        {
            candidate = candidate[1..];
        }

        if (!Username.IsMatch(candidate))
        {
            return false;
        }

        handle = candidate;
        return true;
    }
}
