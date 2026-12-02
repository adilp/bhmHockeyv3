namespace BHMHockey.Api.Models.Entities;

/// <summary>
/// One device an account receives push notifications on. An account can be
/// signed in on several devices; each has its own row, so signing out of one
/// stops only that device's notifications.
/// </summary>
public class DevicePushToken
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    // The Expo push token. It names a device, so it is unique: a token saved by
    // a second account moves to that account.
    public string Token { get; set; } = string.Empty;

    // The id ("jti") of the login token the device used when it saved this row.
    // Logging out presents the same login token, which is how the right row is
    // found without the app having to say which device it is. Null for rows
    // copied from the old single-token column, until that device next opens the app.
    public string? SessionId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
