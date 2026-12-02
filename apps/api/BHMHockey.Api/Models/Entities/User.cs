namespace BHMHockey.Api.Models.Entities;

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public string? PushToken { get; set; }

    // Hockey profile fields - Multi-position support
    // Keys: "goalie", "skater" (lowercase)
    // Values: "Gold", "Silver", "Bronze", "D-League"
    public Dictionary<string, string>? Positions { get; set; }
    public string? VenmoHandle { get; set; }

    public string Role { get; set; } = "Player"; // Player, Organizer, Admin
    public bool IsActive { get; set; } = true;

    // Session revocation. Every login token carries the value this had when it
    // was issued, and a token is only honoured while the two still match, so
    // adding one here signs the account out everywhere (password change or
    // reset, account deletion). Tokens issued before the column existed carry
    // no value and count as 0, the column's default.
    public int TokenVersion { get; set; } = 0;

    // D-League team (optional, and only meaningful for D-League players).
    // Cleared automatically when no position is D-League.
    public string? DLeagueTeam { get; set; }

    public bool IsGhostPlayer { get; set; } = false;

    // The player's own switch: hide their game stats from other players (their
    // profile stats and their leaderboard row). Read and written only through
    // the game-results endpoints; deliberately NOT on UserDto, so no existing
    // response changes shape. The column has a database default of false.
    public bool HideGameStats { get; set; } = false;

    // Set when an app admin issues a temporary password; cleared when the user
    // chooses their own (change password or email reset). The app sends a
    // flagged user to Change Password. Database default false.
    public bool MustChangePassword { get; set; } = false;
    // When the admin-issued temporary password stops working for login.
    // Null whenever the current password is one the user chose.
    public DateTime? TemporaryPasswordExpiresAt { get; set; }

    // When the person proved the email address is theirs (the link or code from
    // the sign-up email, or a completed email password reset). Null = not yet.
    // Accounts that existed before this was introduced were marked verified by
    // the migration. See Security/EmailVerificationGate.cs for what an
    // unverified account may do.
    public DateTime? EmailVerifiedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
