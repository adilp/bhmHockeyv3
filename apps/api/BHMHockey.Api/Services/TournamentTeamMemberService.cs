using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// Service for managing tournament team members with invitation workflow (TRN-011).
/// Supports organizer-driven team building with Pending/Accepted/Declined statuses.
/// </summary>
public class TournamentTeamMemberService : ITournamentTeamMemberService
{
    private readonly AppDbContext _context;
    private readonly ITournamentService _tournamentService;
    private readonly ITournamentTeamService _teamService;
    private readonly INotificationService _notificationService;
    private readonly ITournamentAuthorizationService _authService;

    public TournamentTeamMemberService(
        AppDbContext context,
        ITournamentService tournamentService,
        ITournamentTeamService teamService,
        INotificationService notificationService,
        ITournamentAuthorizationService authService)
    {
        _context = context;
        _tournamentService = tournamentService;
        _teamService = teamService;
        _notificationService = notificationService;
        _authService = authService;
    }

    public async Task<TournamentTeamMemberDto> AddPlayerAsync(
        Guid tournamentId,
        Guid teamId,
        Guid userId,
        Guid adminUserId)
    {
        // 1. Check captain OR admin permission
        var canManage = await _teamService.CanUserManageTeamAsync(tournamentId, teamId, adminUserId);
        if (!canManage)
        {
            throw new UnauthorizedAccessException("You do not have permission to add players to this team");
        }

        // 2. Validate tournament exists and get it (need MaxPlayersPerTeam)
        var tournament = await _context.Tournaments.FindAsync(tournamentId);
        if (tournament == null)
        {
            throw new InvalidOperationException("Tournament not found");
        }

        // 3. Validate team exists and belongs to tournament
        var team = await _context.TournamentTeams.FindAsync(teamId);
        if (team == null || team.TournamentId != tournamentId)
        {
            throw new InvalidOperationException("Team not found in this tournament");
        }

        // 4. Validate user exists
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        // 5. Check team isn't full: count members with Status="Accepted" AND LeftAt=null against tournament.MaxPlayersPerTeam
        if (tournament.MaxPlayersPerTeam.HasValue)
        {
            var currentAcceptedCount = await _context.TournamentTeamMembers
                .CountAsync(m => m.TeamId == teamId &&
                                 m.Status == "Accepted" &&
                                 m.LeftAt == null);

            if (currentAcceptedCount >= tournament.MaxPlayersPerTeam.Value)
            {
                throw new InvalidOperationException(
                    $"Team is full (MaxPlayersPerTeam: {tournament.MaxPlayersPerTeam.Value})");
            }
        }

        // 6. Check player isn't on another team in same tournament
        // Look for any TournamentTeamMember in a team belonging to this tournament
        // where Status != "Declined" and LeftAt = null
        var existingMembership = await _context.TournamentTeamMembers
            .Include(m => m.Team)
            .FirstOrDefaultAsync(m =>
                m.UserId == userId &&
                m.Team.TournamentId == tournamentId &&
                m.Status != "Declined" &&
                m.LeftAt == null);

        if (existingMembership != null)
        {
            throw new InvalidOperationException(
                $"Player is already on another team in this tournament (Status: {existingMembership.Status})");
        }

        // 7. Create TournamentTeamMember with Status="Pending", JoinedAt=now
        var member = new TournamentTeamMember
        {
            Id = Guid.NewGuid(),
            TeamId = teamId,
            UserId = userId,
            Role = "Player",
            Status = "Pending",
            JoinedAt = DateTime.UtcNow
        };

        _context.TournamentTeamMembers.Add(member);
        await _context.SaveChangesAsync();

        // Reload to get User navigation property
        await _context.Entry(member).Reference(m => m.User).LoadAsync();

        // 8. Send push notification to player (use user's PushToken if available)
        if (!string.IsNullOrEmpty(user.PushToken))
        {
            try
            {
                await _notificationService.SendPushNotificationAsync(
                    user.PushToken,
                    "Team Invitation",
                    $"You've been invited to join {team.Name} in {tournament.Name}",
                    new { tournamentId, teamId },
                    userId,
                    "tournament_team_invite",
                    null,
                    null);
            }
            catch
            {
                // Don't fail the add operation if notification fails
                // Notification service will log the error
            }
        }

        // 9. Return mapped DTO (the invited player has not accepted yet, so even a
        // tournament admin gets the masked form of their address here)
        var callerIsTournamentAdmin = await _authService.IsAdminAsync(tournamentId, adminUserId);
        return MapToDto(member, adminUserId, callerIsTournamentAdmin);
    }

    public async Task<bool> RemovePlayerAsync(
        Guid tournamentId,
        Guid teamId,
        Guid userId,
        Guid adminUserId)
    {
        // 1. Check captain OR admin permission
        var canManage = await _teamService.CanUserManageTeamAsync(tournamentId, teamId, adminUserId);
        if (!canManage)
        {
            throw new UnauthorizedAccessException("You do not have permission to remove players from this team");
        }

        // 2. Find the member (by TeamId and UserId, LeftAt = null)
        var member = await _context.TournamentTeamMembers
            .FirstOrDefaultAsync(m =>
                m.TeamId == teamId &&
                m.UserId == userId &&
                m.LeftAt == null);

        if (member == null)
        {
            return false;
        }

        // 3. Check if trying to remove the captain
        var team = await _context.TournamentTeams.FindAsync(teamId);
        if (team?.CaptainUserId == userId)
        {
            throw new InvalidOperationException("Captain cannot remove themselves. Transfer captaincy first or withdraw team.");
        }

        // 4. Check registration deadline
        var tournament = await _context.Tournaments.FindAsync(tournamentId);
        if (tournament != null && DateTime.UtcNow >= tournament.RegistrationDeadline && !tournament.AllowSubstitutions)
        {
            throw new InvalidOperationException("Cannot remove players after registration deadline unless substitutions are enabled");
        }

        // 5. Set LeftAt = DateTime.UtcNow (soft delete)
        member.LeftAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return true;
    }

    public async Task<TournamentTeamMemberDto> RespondAsync(
        Guid tournamentId,
        Guid teamId,
        Guid userId,
        bool accept,
        string? position,
        string? customResponses)
    {
        // 1. Find the member (by TeamId and UserId, LeftAt = null)
        var member = await _context.TournamentTeamMembers
            .Include(m => m.User)
            .Include(m => m.Team)
            .FirstOrDefaultAsync(m =>
                m.TeamId == teamId &&
                m.UserId == userId &&
                m.LeftAt == null);

        if (member == null)
        {
            throw new InvalidOperationException("Team member invitation not found");
        }

        // 2. Check Status == "Pending" (can't respond twice)
        if (member.Status != "Pending")
        {
            throw new InvalidOperationException(
                $"You have already responded to this invitation (Status: {member.Status})");
        }

        // 3. If accept
        if (accept)
        {
            // Validate position is provided
            if (string.IsNullOrEmpty(position))
            {
                throw new InvalidOperationException("Position is required when accepting invitation");
            }

            // Validate position value
            if (position != "Goalie" && position != "Skater")
            {
                throw new InvalidOperationException("Position must be 'Goalie' or 'Skater'");
            }

            // Set Status = "Accepted", RespondedAt = now, Position = position
            member.Status = "Accepted";
            member.RespondedAt = DateTime.UtcNow;
            member.Position = position;

            // Create TournamentRegistration with Status="Assigned", Position=position,
            // CustomResponses=customResponses, AssignedTeamId=teamId
            var registration = new TournamentRegistration
            {
                Id = Guid.NewGuid(),
                TournamentId = tournamentId,
                UserId = userId,
                Status = "Assigned",
                Position = position,
                AssignedTeamId = teamId,
                CustomResponses = customResponses,
                RegisteredAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _context.TournamentRegistrations.Add(registration);
        }
        else
        {
            // 4. If decline: Set Status = "Declined", RespondedAt = now
            member.Status = "Declined";
            member.RespondedAt = DateTime.UtcNow;
        }

        // 5. Save and return DTO (the caller's own row)
        await _context.SaveChangesAsync();

        return MapToDto(member, userId, viewerIsTournamentAdmin: false);
    }

    public async Task<List<TournamentTeamMemberDto>> GetTeamMembersAsync(
        Guid tournamentId,
        Guid teamId,
        Guid? viewerUserId)
    {
        // 1. Query members where TeamId matches and LeftAt = null
        var members = await _context.TournamentTeamMembers
            .Include(m => m.User)
            .Where(m => m.TeamId == teamId && m.LeftAt == null)
            .OrderBy(m => m.JoinedAt)
            .ToListAsync();

        // 2. Who is asking decides whether addresses are filled in. The admin check runs
        // against the tournament the team really belongs to, never just the id in the URL.
        var viewerIsTournamentAdmin = false;
        if (viewerUserId.HasValue)
        {
            var team = await _context.TournamentTeams.FindAsync(teamId);
            viewerIsTournamentAdmin = team != null
                && team.TournamentId == tournamentId
                && await _authService.IsAdminAsync(team.TournamentId, viewerUserId.Value);
        }

        // 3. Map to DTOs and return
        return members.Select(m => MapToDto(m, viewerUserId, viewerIsTournamentAdmin)).ToList();
    }

    public async Task<TransferCaptainResponse> TransferCaptainAsync(
        Guid tournamentId,
        Guid teamId,
        Guid newCaptainUserId,
        Guid currentUserId)
    {
        // 1. Get team and validate captain
        var team = await _context.TournamentTeams
            .Include(t => t.Tournament)
            .FirstOrDefaultAsync(t => t.Id == teamId && t.TournamentId == tournamentId);

        if (team == null)
            throw new InvalidOperationException("Team not found");

        if (team.CaptainUserId != currentUserId)
            throw new UnauthorizedAccessException("Only the current captain can transfer captaincy");

        if (newCaptainUserId == currentUserId)
            throw new InvalidOperationException("Cannot transfer captaincy to yourself");

        // 2. Validate new captain is accepted team member
        var newCaptainMember = await _context.TournamentTeamMembers
            .Include(m => m.User)
            .FirstOrDefaultAsync(m =>
                m.TeamId == teamId &&
                m.UserId == newCaptainUserId &&
                m.LeftAt == null);

        if (newCaptainMember == null)
            throw new InvalidOperationException("New captain must be a team member");

        if (newCaptainMember.Status != "Accepted")
            throw new InvalidOperationException("New captain must have accepted their team invitation");

        // 3. Get old captain member record
        var oldCaptainMember = await _context.TournamentTeamMembers
            .FirstOrDefaultAsync(m =>
                m.TeamId == teamId &&
                m.UserId == currentUserId &&
                m.LeftAt == null);

        // 4. Atomic update
        var oldCaptainUserId = team.CaptainUserId;
        team.CaptainUserId = newCaptainUserId;
        team.UpdatedAt = DateTime.UtcNow;

        if (oldCaptainMember != null)
            oldCaptainMember.Role = "Player";

        newCaptainMember.Role = "Captain";

        // 5. Create audit log
        var auditLog = new TournamentAuditLog
        {
            Id = Guid.NewGuid(),
            TournamentId = tournamentId,
            UserId = currentUserId,
            Action = "TransferCaptain",
            EntityType = "Team",
            EntityId = teamId,
            OldValue = System.Text.Json.JsonSerializer.Serialize(new { CaptainUserId = oldCaptainUserId }),
            NewValue = System.Text.Json.JsonSerializer.Serialize(new { CaptainUserId = newCaptainUserId }),
            Timestamp = DateTime.UtcNow
        };
        _context.TournamentAuditLogs.Add(auditLog);

        await _context.SaveChangesAsync();

        // 6. Send notification to new captain
        if (!string.IsNullOrEmpty(newCaptainMember.User.PushToken))
        {
            try
            {
                await _notificationService.SendPushNotificationAsync(
                    newCaptainMember.User.PushToken,
                    "You're Now Team Captain!",
                    $"You are now the captain of {team.Name}",
                    new { tournamentId, teamId },
                    newCaptainUserId,
                    "captain_transferred",
                    null,
                    null);
            }
            catch { /* Don't fail if notification fails */ }
        }

        // 7. Return response
        return new TransferCaptainResponse
        {
            TeamId = teamId,
            OldCaptainUserId = oldCaptainUserId!.Value,
            NewCaptainUserId = newCaptainUserId,
            TransferredAt = DateTime.UtcNow
        };
    }

    public async Task<List<PendingTeamInvitationDto>> GetUserPendingInvitationsAsync(Guid userId)
    {
        // Query TournamentTeamMembers for the user where Status = "Pending" and LeftAt = null
        // Include Team, Tournament, and Captain (User) for the response
        var pendingInvitations = await _context.TournamentTeamMembers
            .Include(m => m.Team)
                .ThenInclude(t => t.Tournament)
            .Include(m => m.Team)
                .ThenInclude(t => t.Captain)
            .Where(m =>
                m.UserId == userId &&
                m.Status == "Pending" &&
                m.LeftAt == null)
            .OrderByDescending(m => m.JoinedAt) // Most recent invitations first
            .ToListAsync();

        // Map to PendingTeamInvitationDto
        return pendingInvitations.Select(m => new PendingTeamInvitationDto
        {
            MemberId = m.Id,
            TeamId = m.TeamId,
            TeamName = m.Team.Name,
            TournamentId = m.Team.TournamentId,
            TournamentName = m.Team.Tournament.Name,
            CaptainName = m.Team.Captain != null
                ? $"{m.Team.Captain.FirstName} {m.Team.Captain.LastName}"
                : "TBD",
            InvitedAt = m.JoinedAt
        }).ToList();
    }

    public async Task<List<UserSearchResultDto>> SearchUsersAsync(
        Guid tournamentId,
        Guid teamId,
        string query,
        Guid userId)
    {
        // 1. Verify the user is captain or admin
        var canManage = await _teamService.CanUserManageTeamAsync(tournamentId, teamId, userId);
        if (!canManage)
        {
            throw new UnauthorizedAccessException("You do not have permission to search users for this team");
        }

        // 2. Get user IDs already on this team (any status, LeftAt = null)
        var existingMemberUserIds = await _context.TournamentTeamMembers
            .Where(m => m.TeamId == teamId && m.LeftAt == null)
            .Select(m => m.UserId)
            .ToListAsync();

        // 3. Search users by name (case-insensitive, partial match) or by a complete
        // email address (case-insensitive, exact). Part of an address never matches, and
        // the address comes back masked - enough for the picker to tell two people with
        // the same name apart, not enough to collect addresses.
        // Deleted accounts can't log in, so they must not be addable to a team; guest
        // (ghost) players are placeholders, not accounts.
        var queryLower = query.Trim().ToLower();
        var users = await _context.Users
            .Where(u =>
                u.IsActive &&
                !u.IsGhostPlayer &&
                (u.Email.ToLower() == queryLower ||
                 u.FirstName.ToLower().Contains(queryLower) ||
                 u.LastName.ToLower().Contains(queryLower)) &&
                !existingMemberUserIds.Contains(u.Id))
            .OrderBy(u => u.LastName)
            .ThenBy(u => u.FirstName)
            .ThenBy(u => u.Id)
            .Take(20)
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email })
            .ToListAsync();

        return users
            .Select(u => new UserSearchResultDto
            {
                Id = u.Id,
                FirstName = u.FirstName,
                LastName = u.LastName,
                Email = EmailMasker.MaskEmail(u.Email)
            })
            .ToList();
    }

    #region Helper Methods

    /// <summary>
    /// Maps a TournamentTeamMember entity to TournamentTeamMemberDto.
    /// Includes user information from the User navigation property.
    /// The email field is always present but only filled in for the right viewer:
    /// - the member themselves: their own address;
    /// - someone who administers the tournament: the address of a member who has
    ///   accepted their place, and the masked form for one who has only been invited
    ///   (an invitation needs nothing from the invited person, so it must not be a way
    ///   to look an address up);
    /// - anyone else: an empty string.
    /// </summary>
    private static TournamentTeamMemberDto MapToDto(
        TournamentTeamMember member,
        Guid? viewerUserId,
        bool viewerIsTournamentAdmin)
    {
        string email;
        if (viewerUserId.HasValue && member.UserId == viewerUserId.Value)
        {
            email = member.User.Email;
        }
        else if (viewerIsTournamentAdmin)
        {
            email = member.Status == "Accepted" ? member.User.Email : EmailMasker.MaskEmail(member.User.Email);
        }
        else
        {
            email = string.Empty;
        }

        return new TournamentTeamMemberDto
        {
            Id = member.Id,
            TeamId = member.TeamId,
            UserId = member.UserId,
            UserFirstName = member.User.FirstName,
            UserLastName = member.User.LastName,
            UserEmail = email,
            Role = member.Role,
            Status = member.Status,
            Position = member.Position,
            JoinedAt = member.JoinedAt,
            RespondedAt = member.RespondedAt,
            LeftAt = member.LeftAt
        };
    }

    #endregion
}
