using System.Text.Json.Serialization;

namespace BHMHockey.Api.Models.DTOs;

// The attribute lets a UserDto-typed property (AuthResponse.User) carry an
// AccountUserDto's extra field when that is what it holds. No type tag is written.
[JsonDerivedType(typeof(AccountUserDto))]
public record UserDto(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    Dictionary<string, string>? Positions,  // {"goalie": "Gold", "skater": "Silver"}
    string? VenmoHandle,
    string Role,
    DateTime CreatedAt,
    // Badge fields (for roster display)
    List<UserBadgeDto>? Badges = null,      // Top 3 badges by displayOrder
    int TotalBadgeCount = 0,                 // Total badges user has earned
    bool IsGhostPlayer = false,              // True if this is a placeholder account
    string? DLeagueTeam = null               // Only set for D-League/Bronze players
);

/// <summary>
/// A user's own account, as returned by login and GET /users/me: everything in
/// <see cref="UserDto"/> plus fields that are nobody else's business. Kept as a
/// separate type so UserDto - which also describes OTHER players in rosters -
/// does not change shape, and so nobody's roster entry says whether they are
/// on a temporary password.
/// </summary>
public record AccountUserDto : UserDto
{
    public AccountUserDto(UserDto user, bool mustChangePassword, bool emailVerified = true) : base(user)
    {
        MustChangePassword = mustChangePassword;
        EmailVerified = emailVerified;
    }

    /// <summary>True while the password is an admin-issued temporary one. Older app versions ignore it.</summary>
    public bool MustChangePassword { get; init; }

    /// <summary>
    /// False while the account still has to confirm its email address (see
    /// EmailVerificationGate). True when it has, or when confirmation is switched
    /// off. Older app versions ignore it.
    /// </summary>
    public bool EmailVerified { get; init; }
}

public record UpdateUserProfileRequest(
    string? FirstName,
    string? LastName,
    string? PhoneNumber,
    Dictionary<string, string>? Positions,  // {"goalie": "Gold", "skater": "Silver"}
    string? VenmoHandle,
    string? DLeagueTeam = null              // Ignored unless a position is D-League or Bronze
);

public record UpdatePushTokenRequest(
    string PushToken
);
