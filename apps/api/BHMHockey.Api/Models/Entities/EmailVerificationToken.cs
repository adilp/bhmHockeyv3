namespace BHMHockey.Api.Models.Entities;

/// <summary>
/// One "confirm your email" email. Like a password reset it carries a link token
/// and a 6-digit code, and only their hashes are stored.
///
/// A row is live until it is used, expires, is superseded by a newer email
/// (InvalidatedAt), or burns through its code attempts.
/// </summary>
public class EmailVerificationToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    /// SHA-256 of the link token. The token itself only ever exists in the email.
    public string TokenHash { get; set; } = string.Empty;

    /// SHA-256 of "{Id}:{code}" - salted with the row id, as for password resets.
    public string CodeHash { get; set; } = string.Empty;

    /// Code guesses taken so far; the code dies after a handful.
    public int FailedAttempts { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public DateTime? InvalidatedAt { get; set; }
}
