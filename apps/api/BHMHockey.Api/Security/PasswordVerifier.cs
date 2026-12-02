using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using BHMHockey.Api.Models.Entities;

namespace BHMHockey.Api.Security;

/// <summary>
/// Checks a typed password against an account, taking the same time and giving
/// the same answer whether or not there is an account to check.
///
/// Without this, an unknown email returns at once while a known one spends a
/// bcrypt hash's worth of time - enough to tell from outside which emails are
/// registered. Guest ("ghost") players have an empty hash, which bcrypt rejects
/// with an exception; here that is simply "no", after the same amount of work.
/// </summary>
public static class PasswordVerifier
{
    // A real bcrypt hash of a random value nobody knows, at the library's default
    // cost - the cost every stored password hash was made with
    private static readonly Lazy<string> DummyHash = new(() =>
        BCrypt.Net.BCrypt.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));

    /// <summary>
    /// True only when the user exists, can have a password, and it matches.
    /// </summary>
    public static bool Matches(string? password, [NotNullWhen(true)] User? user)
    {
        var typed = password ?? string.Empty;

        if (user == null || user.IsGhostPlayer || string.IsNullOrEmpty(user.PasswordHash))
        {
            BurnTime(typed);
            return false;
        }

        try
        {
            return BCrypt.Net.BCrypt.Verify(typed, user.PasswordHash);
        }
        catch (Exception)
        {
            // A stored hash bcrypt cannot read is not a password anyone can match
            BurnTime(typed);
            return false;
        }
    }

    private static void BurnTime(string typed)
    {
        try
        {
            BCrypt.Net.BCrypt.Verify(typed, DummyHash.Value);
        }
        catch (Exception)
        {
            // Only here for its running time
        }
    }
}
