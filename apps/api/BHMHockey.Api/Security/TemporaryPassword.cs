using System.Security.Cryptography;
using BHMHockey.Api.Models.Entities;

namespace BHMHockey.Api.Security;

/// <summary>
/// The password an app admin hands a user after a manual reset.
///
/// Form: three groups of four, like "k7qm-3fxt-9rwb" - easy to read out or text.
/// Each of the 12 characters is drawn from 28 with a cryptographic generator,
/// so there are 28^12 possibilities (about 57.7 bits). The 28 leave out the
/// vowels (so no words appear by accident) and anything easily confused when
/// read aloud or copied by hand: l/1, o/0. The hyphens are part of the password.
///
/// It is temporary in two ways: it stops working for login after a set time
/// (72 hours by default), and the account is marked as needing a new password,
/// which the app enforces by sending the user to Change Password. App versions
/// that predate the mark ignore it; for them the expiry is the protection.
/// </summary>
public static class TemporaryPassword
{
    public const string Alphabet = "bcdfghjkmnpqrstvwxyz23456789";
    public const int GroupCount = 3;
    public const int GroupLength = 4;

    public const string ExpiredMessage =
        "This temporary password has expired. Ask an admin for a new one, or tap \"Forgot Password?\" to reset it.";

    public static string Generate()
    {
        var chars = new char[GroupCount * GroupLength + (GroupCount - 1)];
        var position = 0;
        for (var group = 0; group < GroupCount; group++)
        {
            if (group > 0) chars[position++] = '-';
            for (var i = 0; i < GroupLength; i++)
            {
                // GetInt32 is uniform over the range - no modulo bias
                chars[position++] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }
        }

        return new string(chars);
    }

    /// <summary>Record that the account's password is now a temporary one.</summary>
    public static void MarkIssued(User user, DateTime nowUtc, TimeSpan lifetime)
    {
        user.MustChangePassword = true;
        user.TemporaryPasswordExpiresAt = nowUtc + lifetime;
    }

    /// <summary>The user chose their own password: nothing temporary remains.</summary>
    public static void Clear(User user)
    {
        user.MustChangePassword = false;
        user.TemporaryPasswordExpiresAt = null;
    }

    public static bool IsExpired(User user, DateTime nowUtc) =>
        user.TemporaryPasswordExpiresAt is { } expiresAt && nowUtc >= expiresAt;

    /// <summary>What the admin is told alongside the password.</summary>
    public static string IssuedMessage(TimeSpan lifetime)
    {
        var hours = (int)Math.Round(lifetime.TotalHours);
        return "Password reset successful. Share this temporary password with the user securely. " +
               $"It works for {hours} hours, and they will be asked to choose a new password when they log in.";
    }
}
