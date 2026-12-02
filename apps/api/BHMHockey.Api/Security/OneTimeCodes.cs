using System.Security.Cryptography;
using System.Text;

namespace BHMHockey.Api.Security;

/// <summary>
/// The link token and 6-digit code that an email carries (password reset,
/// email confirmation). Only hashes are ever stored.
/// </summary>
public static class OneTimeCodes
{
    /// URL-safe base64 of 32 random bytes (256 bits)
    public static string NewLinkToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// A 6-digit code has a million values, so its hash is salted with the row id
    public static string HashCode(Guid rowId, string code) => Sha256($"{rowId:N}:{code}");

    public static bool CodeMatches(Guid rowId, string code, string storedHash) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(HashCode(rowId, code)),
            Encoding.UTF8.GetBytes(storedHash));
}
