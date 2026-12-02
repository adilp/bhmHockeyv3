using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

public class UserService : IUserService
{
    private readonly AppDbContext _context;

    // Valid position keys and skill levels
    private static readonly HashSet<string> ValidPositionKeys = new() { "goalie", "skater" };
    private static readonly HashSet<string> ValidSkillLevels = new() { "Gold", "Silver", "Bronze", "D-League" };

    // Optional D-League team affiliations
    private static readonly HashSet<string> ValidDLeagueTeams = new()
    {
        "Bombers", "Knuckleheads", "Killer Bees", "Molar Bears", "Lawdog", "Bandits"
    };

    // Skill levels allowed a D-League team. Bronze counts because many Bronze
    // players skate in both leagues; Silver and Gold are not allowed in
    // D-League, so a team affiliation is meaningless for them.
    // Mirrored client-side in DLEAGUE_ELIGIBLE_SKILL_LEVELS (@bhmhockey/shared).
    private static readonly HashSet<string> DLeagueEligibleSkillLevels = new()
    {
        "D-League", "Bronze"
    };

    public UserService(AppDbContext context)
    {
        _context = context;
    }

    public async Task<UserDto?> GetUserByIdAsync(Guid userId)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null) return null;

        return new UserDto(
            user.Id,
            user.Email,
            user.FirstName,
            user.LastName,
            user.PhoneNumber,
            user.Positions,
            user.VenmoHandle,
            user.Role,
            user.CreatedAt,
            null, // Badges
            0,    // TotalBadgeCount
            user.IsGhostPlayer,
            user.DLeagueTeam
        );
    }

    public async Task<UserDto> UpdateProfileAsync(Guid userId, UpdateUserProfileRequest request)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        // Update fields if provided
        if (request.FirstName != null)
            user.FirstName = request.FirstName;

        if (request.LastName != null)
            user.LastName = request.LastName;

        if (request.PhoneNumber != null)
            user.PhoneNumber = request.PhoneNumber;

        // Validate and update positions
        if (request.Positions != null)
        {
            ValidatePositions(request.Positions);
            user.Positions = NormalizePositions(request.Positions);
        }

        if (request.VenmoHandle != null)
            user.VenmoHandle = request.VenmoHandle;

        if (request.DLeagueTeam != null)
        {
            var team = request.DLeagueTeam.Trim();
            if (team.Length == 0)
            {
                user.DLeagueTeam = null;
            }
            else
            {
                if (!ValidDLeagueTeams.Contains(team))
                {
                    throw new InvalidOperationException(
                        $"Invalid D-League team: '{team}'. Valid values: {string.Join(", ", ValidDLeagueTeams)}");
                }
                user.DLeagueTeam = team;
            }
        }

        // A team only means something for someone eligible to play D-League -
        // drop it when they move to a level that isn't (Silver/Gold) so stale
        // affiliations don't linger
        if (!IsDLeagueTeamEligible(user.Positions))
        {
            user.DLeagueTeam = null;
        }

        user.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        return new UserDto(
            user.Id,
            user.Email,
            user.FirstName,
            user.LastName,
            user.PhoneNumber,
            user.Positions,
            user.VenmoHandle,
            user.Role,
            user.CreatedAt,
            null, // Badges
            0,    // TotalBadgeCount
            user.IsGhostPlayer,
            user.DLeagueTeam
        );
    }

    /// <summary>
    /// True when any position is at a level allowed a D-League team (D-League or Bronze).
    /// </summary>
    private static bool IsDLeagueTeamEligible(Dictionary<string, string>? positions)
    {
        return positions != null && positions.Values.Any(DLeagueEligibleSkillLevels.Contains);
    }

    /// <summary>
    /// Validates position dictionary: keys must be "goalie" or "skater", values must be valid skill levels.
    /// </summary>
    private void ValidatePositions(Dictionary<string, string> positions)
    {
        if (positions.Count == 0)
        {
            throw new InvalidOperationException("At least one position is required");
        }

        foreach (var (key, value) in positions)
        {
            var normalizedKey = key.ToLowerInvariant();
            if (!ValidPositionKeys.Contains(normalizedKey))
            {
                throw new InvalidOperationException($"Invalid position key: '{key}'. Must be 'goalie' or 'skater'");
            }

            if (!ValidSkillLevels.Contains(value))
            {
                throw new InvalidOperationException($"Invalid skill level: '{value}'. Must be Gold, Silver, Bronze, or D-League");
            }
        }
    }

    /// <summary>
    /// Normalizes position keys to lowercase.
    /// </summary>
    private Dictionary<string, string> NormalizePositions(Dictionary<string, string> positions)
    {
        return positions.ToDictionary(
            kvp => kvp.Key.ToLowerInvariant(),
            kvp => kvp.Value
        );
    }

    public async Task UpdatePushTokenAsync(Guid userId, string pushToken)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        var now = DateTime.UtcNow;

        // A push token names a device, and a device has one signed-in account.
        // Whoever saves the token now is the one using the phone, so every other
        // account that still holds it (the person who was signed in before) gives
        // it up - otherwise their notifications keep arriving on this device.
        // Saved together with the caller's token: one SaveChanges, one transaction.
        if (!string.IsNullOrEmpty(pushToken))
        {
            var previousHolders = await _context.Users
                .Where(u => u.Id != userId && u.PushToken == pushToken)
                .ToListAsync();

            foreach (var previousHolder in previousHolders)
            {
                previousHolder.PushToken = null;
                previousHolder.UpdatedAt = now;
            }
        }

        user.PushToken = pushToken;
        user.UpdatedAt = now;

        await _context.SaveChangesAsync();
    }

    public async Task DeleteAccountAsync(Guid userId)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        // Soft delete - deactivate the account instead of hard deleting
        // This preserves all associated data (events, organizations, registrations)
        user.IsActive = false;
        user.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();
    }
}
