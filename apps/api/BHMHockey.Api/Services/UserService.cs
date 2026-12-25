using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

public class UserService : IUserService
{
    private readonly AppDbContext _context;
    private readonly IAccountSessionService _sessions;
    private readonly IEventService _eventService;
    private readonly IConfiguration _configuration;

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

    public UserService(AppDbContext context, IAccountSessionService sessions, IEventService eventService, IConfiguration configuration)
    {
        _configuration = configuration;
        _context = context;
        _sessions = sessions;
        _eventService = eventService;
    }

    public async Task<UserDto?> GetUserByIdAsync(Guid userId)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null) return null;

        // The caller's own account: includes MustChangePassword and EmailVerified (see AccountUserDto)
        return new AccountUserDto(new UserDto(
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
        ), user.MustChangePassword, EmailVerificationSettings.IsVerified(_configuration, user));
    }

    public async Task<UserDto> UpdateProfileAsync(Guid userId, UpdateUserProfileRequest request)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        RequestLimits.ValidateProfileUpdate(request, user); // sizes only, and only of fields that changed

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

        // A handle that differs from the stored one is normalized (spaces, a leading "@",
        // a pasted venmo.com link) and must then be a Venmo username - it ends up in a
        // payment link. One sent back unchanged is left exactly as stored, so a handle
        // that predates this rule never blocks saving the rest of the profile.
        if (request.VenmoHandle != null && request.VenmoHandle != user.VenmoHandle)
            user.VenmoHandle = VenmoHandleValidator.Normalize(request.VenmoHandle);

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

    public async Task UpdatePushTokenAsync(Guid userId, string pushToken, string? sessionId = null)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        if (pushToken != null && pushToken.Length > DevicePushTokens.MaxTokenLength)
        {
            throw new InvalidOperationException("Push token is too long");
        }

        var now = DateTime.UtcNow;

        if (string.IsNullOrWhiteSpace(pushToken))
        {
            // No token: this device no longer wants the account's notifications
            await DevicePushTokens.RemoveForSessionAsync(_context, user, sessionId, now);
        }
        else
        {
            // A push token names a device, and a device has one signed-in account.
            // Whoever saves the token now is the one using the phone, so any other
            // account that still holds it (the person who was signed in before)
            // gives it up - otherwise their notifications keep arriving on this
            // device. The account's other devices keep their own rows. Saved
            // together: one SaveChanges, one transaction.
            await DevicePushTokens.SaveAsync(_context, user, pushToken, sessionId, now);
        }

        await _context.SaveChangesAsync();
    }

    /// <summary>The refusal an organization's only admin gets when deleting their account.</summary>
    public static string OnlyAdminMessage(string organizationName) =>
        $"You are the only admin of {organizationName}. Make someone else an admin, or delete the organization, before deleting your account.";

    /// <summary>
    /// Deletes the caller's account. The account is deactivated, not erased: its
    /// name, email, organization memberships, game history, stats and badges
    /// stay, so past games still add up, and signing up again with the same
    /// email brings it back (AuthService.RegisterAsync). What goes: every login,
    /// its devices, phone number, Venmo handle, its sign-ups for games not yet
    /// played, and anything an admin granted it (admin roles, auto-roster spots)
    /// - a returning account starts as an ordinary member.
    /// </summary>
    public async Task DeleteAccountAsync(Guid userId)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        // An organization must not be left with nobody able to run it
        var adminRoles = await _context.OrganizationAdmins
            .Include(a => a.Organization)
            .Where(a => a.UserId == userId)
            .ToListAsync();
        foreach (var role in adminRoles.Where(a => a.Organization.IsActive))
        {
            var hasAnotherAdmin = await _context.OrganizationAdmins
                .AnyAsync(a => a.OrganizationId == role.OrganizationId && a.UserId != userId && a.User.IsActive);
            if (!hasAnotherAdmin)
            {
                throw new InvalidOperationException(OnlyAdminMessage(role.Organization.Name));
            }
        }

        // Give up spots in games that have not been played, the same way the
        // player dropping out would: the next verified player is promoted and
        // the organizers are told. Games already played keep their rosters.
        var now = DateTime.UtcNow;
        var upcoming = await _context.EventRegistrations
            .Where(r => r.UserId == userId
                && (r.Status == "Registered" || r.Status == "Waitlisted")
                && r.Event.Status != "Cancelled")
            .Select(r => new { r.EventId, r.Event.EventDate, r.Event.Duration })
            .ToListAsync();
        foreach (var registration in upcoming.Where(r => r.EventDate.AddMinutes(Math.Max(r.Duration, 0)) >= now))
        {
            await _eventService.CancelRegistrationAsync(registration.EventId, userId);
        }

        _context.OrganizationAdmins.RemoveRange(adminRoles);
        _context.OrganizationAutoRosterMembers.RemoveRange(
            await _context.OrganizationAutoRosterMembers.Where(m => m.UserId == userId).ToListAsync());
        // Off their team in any current league season, and out of its captaincy. Archived
        // seasons keep them: that is history, like their past games.
        _context.LeagueTeamMembers.RemoveRange(await _context.LeagueTeamMembers
            .Where(m => m.UserId == userId && _context.LeagueSeasons.Any(s => s.Id == m.SeasonId && s.Status == LeagueSeasonStatus.Current))
            .ToListAsync());
        foreach (var team in await _context.LeagueTeams
                     .Where(t => (t.CaptainUserId == userId || t.AlternateCaptainUserId == userId)
                                 && t.Season.Status == LeagueSeasonStatus.Current)
                     .ToListAsync())
        {
            if (team.CaptainUserId == userId) team.CaptainUserId = null;
            if (team.AlternateCaptainUserId == userId) team.AlternateCaptainUserId = null;
        }

        // Soft delete - deactivate the account instead of hard deleting
        user.IsActive = false;
        user.Role = "Player";
        user.PhoneNumber = null;
        user.VenmoHandle = null;
        TemporaryPassword.Clear(user);

        // Sign the account out everywhere. Being inactive already fails the
        // session check; the version bump keeps its old tokens dead when the
        // account is reactivated. Its devices go too: the app's own logout call
        // comes after this and is refused, so it cannot remove them.
        user.TokenVersion++;
        await DevicePushTokens.RemoveAllAsync(_context, user, now);
        user.UpdatedAt = now;

        await _context.SaveChangesAsync();
        _sessions.Evict(user.Id);
    }
}
