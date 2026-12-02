namespace BHMHockey.Api.Models.Entities;

/// <summary>
/// One login token that was ended early by logging out. Only that token stops
/// working; the account's other devices keep theirs.
///
/// The row is only needed until the token would have expired anyway
/// (ExpiresAt), after which it is purged.
/// </summary>
public class RevokedToken
{
    /// The token's "jti" claim.
    public string Jti { get; set; } = string.Empty;

    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    /// When the token itself expires. Past this the row does nothing.
    public DateTime ExpiresAt { get; set; }

    public DateTime RevokedAt { get; set; } = DateTime.UtcNow;
}
