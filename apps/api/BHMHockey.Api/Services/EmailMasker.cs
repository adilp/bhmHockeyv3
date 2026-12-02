using System.Globalization;

namespace BHMHockey.Api.Services;

/// <summary>
/// Masks an email address for lists where one user looks up another (the
/// organizer's add-player search). Enough of the address stays to tell two
/// people with the same name apart - the first character and the domain - and
/// no more: "jane.doe@gmail.com" reads "j•••@gmail.com".
///
/// Kept in a file of its own, with no dependencies, so the tournament player
/// search can share it (or be merged with its own copy) afterwards.
/// </summary>
public static class EmailMasker
{
    /// <summary>Stands in for the hidden part of the address, whatever its real length.</summary>
    public const string Mask = "•••";

    /// <summary>
    /// "jane.doe@gmail.com" -> "j•••@gmail.com". An address with nothing before
    /// the "@" keeps only its domain; text with no "@" keeps only its first
    /// character; null or blank reads as empty. Never throws.
    /// </summary>
    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        var trimmed = email.Trim();
        var at = trimmed.LastIndexOf('@');
        var local = at >= 0 ? trimmed[..at] : trimmed;
        var domain = at >= 0 ? trimmed[at..] : string.Empty;

        // First text element, so a surrogate pair or combining sequence is not cut in half
        var first = local.Length == 0 ? string.Empty : StringInfo.GetNextTextElement(local);

        return first + Mask + domain;
    }
}
