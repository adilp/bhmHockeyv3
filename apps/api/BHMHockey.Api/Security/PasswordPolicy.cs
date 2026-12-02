using System.Text;
using BHMHockey.Api.Models.Entities;

namespace BHMHockey.Api.Security;

/// <summary>
/// What is known about the person choosing a password, so the obvious choices
/// (their own name, their email address) can be refused.
/// </summary>
public sealed record PasswordContext(
    string? Email = null,
    string? FirstName = null,
    string? LastName = null,
    string? CurrentPassword = null)
{
    public static PasswordContext For(User user, string? currentPassword = null) =>
        new(user.Email, user.FirstName, user.LastName, currentPassword);
}

/// <summary>
/// The rules for a NEW password - sign-up, change password, and both kinds of
/// reset. One place, so the three paths cannot drift apart.
///
/// It is never applied at login: a password chosen under the old rules (as
/// short as 6 characters) keeps working until its owner changes it.
///
/// The rules, in the order they are checked:
///  1. At least 8 characters.
///  2. At most 72 bytes. bcrypt ignores everything past 72 bytes, so a longer
///     password would silently be only as strong as its first 72.
///  3. Not the same as the current password (change password only).
///  4. Not built from the user's own name or email, or the app's name.
///  5. Not a very common password or a trivial pattern.
/// There are deliberately no "must contain a digit/symbol" rules: length and
/// not being guessable matter, forced character classes mostly produce
/// "Password1!".
///
/// Every message says what is wrong, because the installed app shows the
/// server's message as-is.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxBytes = 72;

    public const string TooShortMessage = "Password must be at least 8 characters.";
    public const string TooLongMessage =
        "Password is too long. Use 72 characters or fewer (accented letters and emoji count as more than one).";
    public const string SameAsCurrentMessage = "New password must be different from your current password.";
    public const string PersonalMessage =
        "That password is too easy to guess. Don't base it on your name, your email address or the app's name.";
    public const string CommonMessage =
        "That password is too common and easy to guess. Please choose a different one.";

    private static readonly string[] AppNameParts = { "bhmhockey", "birmingham", "hockey", "bhm" };

    // A password that is a slice of one of these is a walk along the keyboard or
    // the alphabet. Checked forwards and backwards.
    private static readonly string[] Runs = BuildRuns(
        "01234567890",
        "1234567890qwertyuiop",
        "qwertyuiopasdfghjklzxcvbnm",
        "abcdefghijklmnopqrstuvwxyz",
        "1qaz2wsx3edc4rfv5tgb6yhn7ujm8ik9ol0p",
        "qazwsxedcrfvtgbyhnujmikolp",
        "1q2w3e4r5t6y7u8i9o0p",
        "q1w2e3r4t5y6u7i8o9p0");

    /// <summary>
    /// The first thing wrong with a new password, as a sentence for the user, or
    /// null when it is acceptable.
    /// </summary>
    public static string? Check(string? password, PasswordContext? context = null)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinLength)
        {
            return TooShortMessage;
        }

        if (Encoding.UTF8.GetByteCount(password) > MaxBytes)
        {
            return TooLongMessage;
        }

        if (context?.CurrentPassword != null && password == context.CurrentPassword)
        {
            return SameAsCurrentMessage;
        }

        var lower = password.ToLowerInvariant();

        if (IsBuiltFromPersonalDetails(lower, context))
        {
            return PersonalMessage;
        }

        if (IsCommon(lower))
        {
            return CommonMessage;
        }

        return null;
    }

    /// <summary>Throws the message from <see cref="Check"/> as an InvalidOperationException (a 400 in the controllers).</summary>
    public static void EnsureAcceptable(string? password, PasswordContext? context = null)
    {
        var problem = Check(password, context);
        if (problem != null)
        {
            throw new InvalidOperationException(problem);
        }
    }

    // ---- personal details -------------------------------------------------

    /// <summary>
    /// True when, once the user's name, the parts of their email address and the
    /// app's name are taken out, fewer than four letters are left - "jsmith2024",
    /// "JaneDoe!!", "bhmhockey1". A password that merely contains a name among
    /// other words ("johnlovespizza") is fine.
    /// </summary>
    private static bool IsBuiltFromPersonalDetails(string lower, PasswordContext? context)
    {
        var parts = new HashSet<string>(AppNameParts, StringComparer.Ordinal);

        if (context != null)
        {
            AddPart(parts, LettersAndDigits(context.FirstName));
            AddPart(parts, LettersAndDigits(context.LastName));

            var email = (context.Email ?? string.Empty).Trim().ToLowerInvariant();
            if (email.Length > 0)
            {
                AddPart(parts, email);
                var local = email.Split('@')[0];
                AddPart(parts, local);
                AddPart(parts, LettersAndDigits(local));
                AddPart(parts, new string(local.Where(char.IsLetter).ToArray()));
                foreach (var piece in local.Split(new[] { '.', '_', '-', '+' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    AddPart(parts, piece);
                    AddPart(parts, new string(piece.Where(char.IsLetter).ToArray()));
                }
            }
        }

        var remainder = lower;
        foreach (var part in parts.OrderByDescending(p => p.Length))
        {
            remainder = remainder.Replace(part, string.Empty, StringComparison.Ordinal);
        }

        return remainder.Length != lower.Length && remainder.Count(char.IsLetter) < 4;
    }

    private static void AddPart(HashSet<string> parts, string? part)
    {
        // Two-letter names and initials would match by accident all over the place
        if (!string.IsNullOrEmpty(part) && part.Length >= 3)
        {
            parts.Add(part);
        }
    }

    private static string LettersAndDigits(string? value) =>
        new((value ?? string.Empty).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    // ---- common and trivial ----------------------------------------------

    private static bool IsCommon(string lower)
    {
        if (CommonPasswords.Exact.Contains(lower))
        {
            return true;
        }

        // "Summer2024!" -> "summer"; "123qwerty" -> "qwerty"
        var core = lower.Trim(lower.Where(c => !char.IsLetter(c)).Distinct().ToArray());
        if (core.Length > 0 && CommonPasswords.BaseWords.Contains(core))
        {
            return true;
        }

        return IsTrivialPattern(lower);
    }

    private static bool IsTrivialPattern(string lower)
    {
        // "aaaaaaaa", "abababab", "11223311"
        if (lower.Distinct().Count() <= 3)
        {
            return true;
        }

        // "12345678", "abcdefgh", "qwertyui", "87654321"
        if (Runs.Any(run => run.Contains(lower, StringComparison.Ordinal)))
        {
            return true;
        }

        // One or two letters around a run of digits: "a1234567", "q987654321"
        if (lower.Count(char.IsLetter) <= 2)
        {
            var digits = new string(lower.Where(char.IsDigit).ToArray());
            if (digits.Length >= 6 && lower.Count(c => !char.IsLetterOrDigit(c)) <= 1
                && (digits.Distinct().Count() <= 2 || Runs.Any(run => run.Contains(digits, StringComparison.Ordinal))))
            {
                return true;
            }
        }

        // The same thing over and over: "abc1abc1", "hockeyhockey", "passwordpassword"
        for (var size = 1; size <= lower.Length / 2; size++)
        {
            if (lower.Length % size != 0) continue;

            var block = lower[..size];
            if (!IsRepetitionOf(lower, block)) continue;

            if (size <= 4 || IsCommon(block) || IsBuiltFromPersonalDetails(block, null))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRepetitionOf(string value, string block)
    {
        for (var i = 0; i < value.Length; i += block.Length)
        {
            if (string.CompareOrdinal(value, i, block, 0, block.Length) != 0) return false;
        }

        return true;
    }

    private static string[] BuildRuns(params string[] forward) =>
        forward.Concat(forward.Select(run => new string(run.Reverse().ToArray()))).ToArray();
}
