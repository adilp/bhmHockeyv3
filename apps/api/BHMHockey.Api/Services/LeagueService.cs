using System.Text.RegularExpressions;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// Organization types and settings, league seasons, teams, captains and season
/// payments.
///
/// Who may do what:
///  - the commissioner is any admin of the organization (OrganizationAdminService):
///    settings, seasons, teams, members, captains, payments;
///  - a team's captain or alternate captain may set or clear that team's alternate;
///  - members of the organization (subscribers and admins) may read its seasons.
///
/// Refusals: InvalidOperationException (400, the message names the problem),
/// UnauthorizedAccessException (403), null (404). Never a 401.
/// An archived season is read-only.
/// </summary>
public interface ILeagueService
{
    Task<OrganizationSettingsDto?> GetSettingsAsync(Guid organizationId);
    Task<OrganizationSettingsDto?> UpdateSettingsAsync(Guid organizationId, UpdateOrganizationSettingsRequest request, Guid callerId);

    Task<List<LeagueSeasonSummaryDto>?> GetSeasonsAsync(Guid organizationId, Guid callerId);
    Task<LeagueSeasonDto?> GetCurrentSeasonAsync(Guid organizationId, Guid callerId);
    Task<LeagueSeasonDto?> GetSeasonAsync(Guid seasonId, Guid callerId);
    Task<LeagueSeasonDto?> CreateSeasonAsync(Guid organizationId, CreateLeagueSeasonRequest request, Guid callerId);
    Task<LeagueSeasonDto?> UpdateSeasonAsync(Guid seasonId, UpdateLeagueSeasonRequest request, Guid callerId);
    Task<LeagueSeasonDto?> ArchiveSeasonAsync(Guid seasonId, Guid callerId);

    Task<LeagueSeasonDto?> CreateTeamAsync(Guid seasonId, CreateLeagueTeamRequest request, Guid callerId);
    Task<LeagueSeasonDto?> UpdateTeamAsync(Guid teamId, UpdateLeagueTeamRequest request, Guid callerId);
    Task<LeagueSeasonDto?> DeleteTeamAsync(Guid teamId, Guid callerId);
    Task<LeagueSeasonDto?> AddMemberAsync(Guid teamId, Guid userId, Guid callerId);
    Task<LeagueSeasonDto?> RemoveMemberAsync(Guid teamId, Guid userId, Guid callerId);
    Task<LeagueSeasonDto?> SetCaptainAsync(Guid teamId, Guid? userId, Guid callerId);
    Task<LeagueSeasonDto?> SetAlternateCaptainAsync(Guid teamId, Guid? userId, Guid callerId);
    Task<LeagueSeasonDto?> SetSeasonPaymentAsync(Guid teamId, Guid userId, bool paid, Guid callerId);
}

public class LeagueService : ILeagueService
{
    public const int SeasonNameMax = 100;
    public const int TeamNameMax = 50;
    public const int SeasonLengthMin = 1;
    public const int SeasonLengthMax = 52;
    public const int TeamsPerSeasonMax = 20;
    private static readonly Regex HexColor = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    private readonly AppDbContext _context;
    private readonly IOrganizationAdminService _adminService;
    private readonly ILogger<LeagueService> _logger;

    public LeagueService(AppDbContext context, IOrganizationAdminService adminService, ILogger<LeagueService> logger)
    {
        _context = context;
        _adminService = adminService;
        _logger = logger;
    }

    // =====================================================================
    // Settings
    // =====================================================================

    public async Task<OrganizationSettingsDto?> GetSettingsAsync(Guid organizationId)
    {
        var org = await _context.Organizations.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == organizationId && o.IsActive);
        return org == null ? null : SettingsOf(org);
    }

    public async Task<OrganizationSettingsDto?> UpdateSettingsAsync(Guid organizationId, UpdateOrganizationSettingsRequest r, Guid callerId)
    {
        var org = await _context.Organizations.FirstOrDefaultAsync(o => o.Id == organizationId && o.IsActive);
        if (org == null) return null;
        await RequireCommissionerAsync(organizationId, callerId, "change the organization's settings");

        if (r.Type != null)
        {
            var type = NormalizeType(r.Type)
                ?? Refuse<string>(organizationId, "Type must be Pickup, Skills or League");
            if (type != org.Type && org.Type == OrganizationTypes.League
                && await _context.LeagueSeasons.AnyAsync(s => s.OrganizationId == organizationId))
            {
                Refuse<string>(organizationId, "This league has seasons, so it stays a league");
            }
            org.Type = type;
        }
        if (r.SeasonLengthGames.HasValue)
        {
            CheckLength(organizationId, r.SeasonLengthGames.Value);
            org.SeasonLengthGames = r.SeasonLengthGames;
        }
        if (r.RollOverTeams.HasValue) org.RollOverTeams = r.RollOverTeams.Value;
        if (r.RollOverRosters.HasValue) org.RollOverRosters = r.RollOverRosters.Value;
        if (r.RollOverCaptains.HasValue) org.RollOverCaptains = r.RollOverCaptains.Value;
        if (r.EnableRosterPositions.HasValue) org.EnableRosterPositions = r.EnableRosterPositions.Value;

        org.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        _logger.LogInformation("Settings of organization {OrganizationId} changed by {UserId}: type {Type}", organizationId, callerId, org.Type);
        return SettingsOf(org);
    }

    private static OrganizationSettingsDto SettingsOf(Organization o) => new(
        o.Id, o.Type, o.SeasonLengthGames, o.RollOverTeams, o.RollOverRosters, o.RollOverCaptains, o.EnableRosterPositions);

    private static string? NormalizeType(string t) =>
        OrganizationTypes.All.FirstOrDefault(x => x.Equals(t.Trim(), StringComparison.OrdinalIgnoreCase));

    // =====================================================================
    // Seasons
    // =====================================================================

    public async Task<List<LeagueSeasonSummaryDto>?> GetSeasonsAsync(Guid organizationId, Guid callerId)
    {
        if (!await _context.Organizations.AnyAsync(o => o.Id == organizationId && o.IsActive)) return null;
        await RequireMemberAsync(organizationId, callerId);

        // Past seasons only for the commissioner and captains (see LeagueAccess)
        var seesAll = await LeagueAccess.SeesAllPastSeasonsAsync(_context, _adminService, organizationId, callerId);
        return await _context.LeagueSeasons.AsNoTracking()
            .Where(s => s.OrganizationId == organizationId)
            .Where(s => seesAll || s.Status == LeagueSeasonStatus.Current ||
                        s.Teams.Any(t => t.CaptainUserId == callerId || t.AlternateCaptainUserId == callerId))
            .OrderByDescending(s => s.Status == LeagueSeasonStatus.Current).ThenByDescending(s => s.StartDate)
            .Select(s => new LeagueSeasonSummaryDto(s.Id, s.Name, s.StartDate, s.LengthGames, s.Status,
                s.Teams.Count, s.CreatedAt, s.ArchivedAt))
            .ToListAsync();
    }

    public async Task<LeagueSeasonDto?> GetCurrentSeasonAsync(Guid organizationId, Guid callerId)
    {
        if (!await _context.Organizations.AnyAsync(o => o.Id == organizationId && o.IsActive)) return null;
        await RequireMemberAsync(organizationId, callerId);
        var id = await _context.LeagueSeasons
            .Where(s => s.OrganizationId == organizationId && s.Status == LeagueSeasonStatus.Current)
            .Select(s => (Guid?)s.Id).FirstOrDefaultAsync();
        return id == null ? null : await ReadSeasonAsync(id.Value, callerId);
    }

    public async Task<LeagueSeasonDto?> GetSeasonAsync(Guid seasonId, Guid callerId)
    {
        var season = await _context.LeagueSeasons.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == seasonId && s.Organization.IsActive);
        if (season == null) return null;
        await RequireMemberAsync(season.OrganizationId, callerId);
        if (!await LeagueAccess.CanSeeSeasonAsync(_context, _adminService, season, callerId))
        {
            _logger.LogWarning("Past season {SeasonId} read denied: {UserId} is not the commissioner or a captain", seasonId, callerId);
            throw new UnauthorizedAccessException(LeagueAccess.PastSeasonMessage);
        }
        return await ReadSeasonAsync(seasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> CreateSeasonAsync(Guid organizationId, CreateLeagueSeasonRequest r, Guid callerId)
    {
        var org = await _context.Organizations.FirstOrDefaultAsync(o => o.Id == organizationId && o.IsActive);
        if (org == null) return null;
        await RequireCommissionerAsync(organizationId, callerId, "add a season");
        if (org.Type != OrganizationTypes.League)
            Refuse<bool>(organizationId, "Only a league organization has seasons. Set its type to League first");

        var length = r.LengthGames ?? org.SeasonLengthGames
            ?? Refuse<int>(organizationId, "Set the number of games in a season (in the organization's settings, or for this season)");
        CheckLength(organizationId, length);
        CheckDate(organizationId, r.StartDate);
        var name = CleanName(r.Name, SeasonNameMax, "season")
                   ?? $"Season {await _context.LeagueSeasons.CountAsync(s => s.OrganizationId == organizationId) + 1}";

        var previous = await _context.LeagueSeasons
            .Include(s => s.Teams).ThenInclude(t => t.Members).ThenInclude(m => m.User)
            .FirstOrDefaultAsync(s => s.OrganizationId == organizationId && s.Status == LeagueSeasonStatus.Current);
        if (previous != null && !r.EndCurrentSeason)
        {
            Refuse<bool>(organizationId,
                $"{previous.Name} is the current season. Adding a new season ends it and archives it: confirm with endCurrentSeason");
        }
        if (previous != null) await RequireNoGamesLeftAsync(previous);

        var now = DateTime.UtcNow;
        var isRelational = _context.Database.IsRelational();
        await using var transaction = isRelational ? await _context.Database.BeginTransactionAsync() : null;

        if (previous != null)
        {
            previous.Status = LeagueSeasonStatus.Archived;
            previous.ArchivedAt = now;
            previous.UpdatedAt = now;
            // The archive is saved before the new season exists: one current season per organization
            await _context.SaveChangesAsync();
        }

        var season = new LeagueSeason
        {
            OrganizationId = organizationId, Name = name, StartDate = r.StartDate, LengthGames = length,
            Status = LeagueSeasonStatus.Current, CreatedByUserId = callerId, CreatedAt = now, UpdatedAt = now,
        };
        _context.LeagueSeasons.Add(season);
        await _context.SaveChangesAsync();

        if (previous != null) await RollOverAsync(org, previous, season, callerId, now);

        if (transaction != null) await transaction.CommitAsync();
        _logger.LogInformation("Season {SeasonId} ({Name}, {Games} games from {Start}) added to {OrganizationId} by {UserId}; archived {Previous}",
            season.Id, name, length, r.StartDate, organizationId, callerId, previous?.Id);
        return await ReadSeasonAsync(season.Id, callerId);
    }

    /// <summary>
    /// Copies what the organization's switches say from the season just archived:
    /// teams (name and color); their rosters; their captain and alternate. A captain
    /// carried over without the roster is added to their team, since a captain is
    /// always a member. Deactivated accounts and guests are left behind. Everyone
    /// starts the new season unpaid.
    /// </summary>
    private async Task RollOverAsync(Organization org, LeagueSeason from, LeagueSeason to, Guid callerId, DateTime now)
    {
        if (!org.RollOverTeams) return;
        foreach (var old in from.Teams.OrderBy(t => t.Name))
        {
            var team = new LeagueTeam { SeasonId = to.Id, Name = old.Name, Color = old.Color, CreatedAt = now, UpdatedAt = now };
            _context.LeagueTeams.Add(team);

            var keep = new HashSet<Guid>();
            if (org.RollOverRosters)
                foreach (var m in old.Members.Where(m => m.User.IsActive && !m.User.IsGhostPlayer)) keep.Add(m.UserId);
            if (org.RollOverCaptains)
            {
                var active = old.Members.Where(m => m.User.IsActive && !m.User.IsGhostPlayer).Select(m => m.UserId).ToHashSet();
                if (old.CaptainUserId is { } c && active.Contains(c)) { keep.Add(c); team.CaptainUserId = c; }
                if (old.AlternateCaptainUserId is { } a && active.Contains(a)) { keep.Add(a); team.AlternateCaptainUserId = a; }
            }
            foreach (var userId in keep)
                _context.LeagueTeamMembers.Add(new LeagueTeamMember
                {
                    TeamId = team.Id, SeasonId = to.Id, UserId = userId, AddedByUserId = callerId, AddedAt = now,
                });
        }
        await _context.SaveChangesAsync();
    }

    public async Task<LeagueSeasonDto?> UpdateSeasonAsync(Guid seasonId, UpdateLeagueSeasonRequest r, Guid callerId)
    {
        var season = await _context.LeagueSeasons.FirstOrDefaultAsync(s => s.Id == seasonId && s.Organization.IsActive);
        if (season == null) return null;
        await RequireCommissionerAsync(season.OrganizationId, callerId, "change a season");
        RequireCurrent(season);

        if (r.Name != null)
            season.Name = CleanName(r.Name, SeasonNameMax, "season") ?? Refuse<string>(season.OrganizationId, "A season needs a name");
        if (r.StartDate.HasValue) { CheckDate(season.OrganizationId, r.StartDate.Value); season.StartDate = r.StartDate.Value; }
        if (r.LengthGames.HasValue) { CheckLength(season.OrganizationId, r.LengthGames.Value); season.LengthGames = r.LengthGames.Value; }
        season.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return await ReadSeasonAsync(seasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> ArchiveSeasonAsync(Guid seasonId, Guid callerId)
    {
        var season = await _context.LeagueSeasons.FirstOrDefaultAsync(s => s.Id == seasonId && s.Organization.IsActive);
        if (season == null) return null;
        await RequireCommissionerAsync(season.OrganizationId, callerId, "end a season");
        if (season.Status == LeagueSeasonStatus.Current)
        {
            await RequireNoGamesLeftAsync(season);
            season.Status = LeagueSeasonStatus.Archived;
            season.ArchivedAt = season.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Season {SeasonId} archived by {UserId}", seasonId, callerId);
        }
        return await ReadSeasonAsync(seasonId, callerId);
    }

    // =====================================================================
    // Teams
    // =====================================================================

    public async Task<LeagueSeasonDto?> CreateTeamAsync(Guid seasonId, CreateLeagueTeamRequest r, Guid callerId)
    {
        var season = await _context.LeagueSeasons.Include(s => s.Teams)
            .FirstOrDefaultAsync(s => s.Id == seasonId && s.Organization.IsActive);
        if (season == null) return null;
        await RequireCommissionerAsync(season.OrganizationId, callerId, "add a team");
        RequireCurrent(season);
        if (season.Teams.Count >= TeamsPerSeasonMax) Refuse<bool>(season.OrganizationId, $"A season has at most {TeamsPerSeasonMax} teams");

        var name = CleanName(r.Name, TeamNameMax, "team") ?? Refuse<string>(season.OrganizationId, "A team needs a name");
        var color = CleanColor(season.OrganizationId, r.Color) ?? Refuse<string>(season.OrganizationId, "A team needs a color");
        RequireUniqueTeamName(season, name, null);

        _context.LeagueTeams.Add(new LeagueTeam { SeasonId = seasonId, Name = name, Color = color });
        await _context.SaveChangesAsync();
        return await ReadSeasonAsync(seasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> UpdateTeamAsync(Guid teamId, UpdateLeagueTeamRequest r, Guid callerId)
    {
        var team = await LoadTeamAsync(teamId);
        if (team == null) return null;
        await RequireCommissionerAsync(team.Season.OrganizationId, callerId, "change a team");
        RequireCurrent(team.Season);

        if (r.Name != null)
        {
            var name = CleanName(r.Name, TeamNameMax, "team") ?? Refuse<string>(team.Season.OrganizationId, "A team needs a name");
            RequireUniqueTeamName(team.Season, name, team.Id);
            team.Name = name;
        }
        if (r.Color != null)
            team.Color = CleanColor(team.Season.OrganizationId, r.Color) ?? Refuse<string>(team.Season.OrganizationId, "A team needs a color");
        team.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return await ReadSeasonAsync(team.SeasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> DeleteTeamAsync(Guid teamId, Guid callerId)
    {
        var team = await LoadTeamAsync(teamId);
        if (team == null) return null;
        await RequireCommissionerAsync(team.Season.OrganizationId, callerId, "remove a team");
        RequireCurrent(team.Season);
        if (team.Members.Count > 0)
            Refuse<bool>(team.Season.OrganizationId, $"{team.Name} still has players. Remove them first");
        if (await _context.Events.AnyAsync(e => e.LeagueTeam1Id == teamId || e.LeagueTeam2Id == teamId))
            Refuse<bool>(team.Season.OrganizationId, $"{team.Name} is on the schedule. Move or cancel its games first");

        _context.LeagueTeams.Remove(team);
        await _context.SaveChangesAsync();
        return await ReadSeasonAsync(team.SeasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> AddMemberAsync(Guid teamId, Guid userId, Guid callerId)
    {
        var team = await LoadTeamAsync(teamId);
        if (team == null) return null;
        var orgId = team.Season.OrganizationId;
        await RequireCommissionerAsync(orgId, callerId, "change a team's players");
        RequireCurrent(team.Season);

        var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null || !user.IsActive || user.IsGhostPlayer)
            Refuse<bool>(orgId, "That player has no active account");
        var isMember = await _context.OrganizationSubscriptions.AnyAsync(s => s.OrganizationId == orgId && s.UserId == userId)
                       || await _adminService.IsUserAdminAsync(orgId, userId);
        if (!isMember) Refuse<bool>(orgId, "That player is not a member of this organization. They need to join it first");

        var other = await _context.LeagueTeamMembers.Where(m => m.SeasonId == team.SeasonId && m.UserId == userId)
            .Select(m => m.Team.Name).FirstOrDefaultAsync();
        if (other != null)
        {
            if (other == team.Name) return await ReadSeasonAsync(team.SeasonId, callerId);   // already here: nothing to do
            Refuse<bool>(orgId, $"That player is already on {other} this season. A player is on one team per season: remove them there first");
        }

        _context.LeagueTeamMembers.Add(new LeagueTeamMember
        {
            TeamId = team.Id, SeasonId = team.SeasonId, UserId = userId, AddedByUserId = callerId,
        });
        await _context.SaveChangesAsync();
        _logger.LogInformation("User {UserId} added to league team {TeamId} by {CallerId}", userId, teamId, callerId);
        return await ReadSeasonAsync(team.SeasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> RemoveMemberAsync(Guid teamId, Guid userId, Guid callerId)
    {
        var team = await LoadTeamAsync(teamId);
        if (team == null) return null;
        await RequireCommissionerAsync(team.Season.OrganizationId, callerId, "change a team's players");
        RequireCurrent(team.Season);

        var member = team.Members.FirstOrDefault(m => m.UserId == userId);
        if (member == null) return null;
        if (team.CaptainUserId == userId) team.CaptainUserId = null;
        if (team.AlternateCaptainUserId == userId) team.AlternateCaptainUserId = null;
        _context.LeagueTeamMembers.Remove(member);
        team.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        _logger.LogInformation("User {UserId} removed from league team {TeamId} by {CallerId}", userId, teamId, callerId);
        return await ReadSeasonAsync(team.SeasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> SetCaptainAsync(Guid teamId, Guid? userId, Guid callerId)
    {
        var team = await LoadTeamAsync(teamId);
        if (team == null) return null;
        await RequireCommissionerAsync(team.Season.OrganizationId, callerId, "choose a team's captain");
        RequireCurrent(team.Season);
        if (userId.HasValue)
        {
            RequireOnTeam(team, userId.Value, "captain");
            if (team.AlternateCaptainUserId == userId) team.AlternateCaptainUserId = null;   // a person holds one of the two
        }
        team.CaptainUserId = userId;
        team.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        _logger.LogInformation("Captain of league team {TeamId} set to {UserId} by {CallerId}", teamId, userId, callerId);
        return await ReadSeasonAsync(team.SeasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> SetAlternateCaptainAsync(Guid teamId, Guid? userId, Guid callerId)
    {
        var team = await LoadTeamAsync(teamId);
        if (team == null) return null;
        var orgId = team.Season.OrganizationId;
        var isCaptain = team.CaptainUserId == callerId || team.AlternateCaptainUserId == callerId;
        if (!isCaptain && !await _adminService.IsUserAdminAsync(orgId, callerId))
        {
            _logger.LogWarning("Alternate captain change denied for team {TeamId}: {UserId} is neither its captain nor the commissioner", teamId, callerId);
            throw new UnauthorizedAccessException("Only the team's captains or the commissioner can choose the alternate captain");
        }
        RequireCurrent(team.Season);
        if (userId.HasValue)
        {
            RequireOnTeam(team, userId.Value, "alternate captain");
            if (team.CaptainUserId == userId) Refuse<bool>(orgId, "The captain cannot also be the alternate captain");
        }
        team.AlternateCaptainUserId = userId;
        team.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        _logger.LogInformation("Alternate captain of league team {TeamId} set to {UserId} by {CallerId}", teamId, userId, callerId);
        return await ReadSeasonAsync(team.SeasonId, callerId);
    }

    public async Task<LeagueSeasonDto?> SetSeasonPaymentAsync(Guid teamId, Guid userId, bool paid, Guid callerId)
    {
        var team = await LoadTeamAsync(teamId);
        if (team == null) return null;
        await RequireCommissionerAsync(team.Season.OrganizationId, callerId, "mark season payments");
        RequireCurrent(team.Season);
        var member = team.Members.FirstOrDefault(m => m.UserId == userId);
        if (member == null) return null;

        if (paid && member.SeasonPaidAt == null)
        {
            member.SeasonPaidAt = DateTime.UtcNow;
            member.SeasonPaidMarkedByUserId = callerId;
        }
        else if (!paid)
        {
            member.SeasonPaidAt = null;
            member.SeasonPaidMarkedByUserId = null;
        }
        await _context.SaveChangesAsync();
        _logger.LogInformation("Season payment for {UserId} on team {TeamId} marked {Paid} by {CallerId}", userId, teamId, paid, callerId);
        return await ReadSeasonAsync(team.SeasonId, callerId);
    }

    // =====================================================================
    // Reading
    // =====================================================================

    private async Task<LeagueSeasonDto?> ReadSeasonAsync(Guid seasonId, Guid callerId)
    {
        var season = await _context.LeagueSeasons.AsNoTracking()
            .Include(s => s.Teams).ThenInclude(t => t.Members).ThenInclude(m => m.User)
            .Include(s => s.Teams).ThenInclude(t => t.Captain)
            .Include(s => s.Teams).ThenInclude(t => t.AlternateCaptain)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == seasonId);
        if (season == null) return null;

        var canManage = await _adminService.IsUserAdminAsync(season.OrganizationId, callerId);
        var current = season.Status == LeagueSeasonStatus.Current;
        LeaguePersonDto? Person(User? u) => u == null ? null : new LeaguePersonDto(u.Id, u.FirstName, u.LastName);

        var teams = season.Teams.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => new LeagueTeamDto(
            t.Id, t.Name, t.Color, Person(t.Captain), Person(t.AlternateCaptain),
            t.Members
                // the current roster leaves out accounts deleted since; an archive keeps its history
                .Where(m => !current || m.User.IsActive)
                .OrderBy(m => m.UserId == t.CaptainUserId ? 0 : m.UserId == t.AlternateCaptainUserId ? 1 : 2)
                .ThenBy(m => m.User.LastName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.User.FirstName, StringComparer.OrdinalIgnoreCase)
                .Select(m => new LeagueTeamMemberDto(
                    m.UserId, m.User.FirstName, m.User.LastName, m.User.Positions,
                    m.UserId == t.CaptainUserId, m.UserId == t.AlternateCaptainUserId,
                    canManage || m.UserId == callerId ? m.SeasonPaidAt != null : null))
                .ToList()))
            .ToList();
        var myTeam = season.Teams.FirstOrDefault(t => t.Members.Any(m => m.UserId == callerId))?.Id;

        return new LeagueSeasonDto(season.Id, season.OrganizationId, season.Name, season.StartDate, season.LengthGames,
            season.Status, season.CreatedAt, season.ArchivedAt, canManage, myTeam, teams);
    }

    // =====================================================================
    // Rules
    // =====================================================================

    private Task<LeagueTeam?> LoadTeamAsync(Guid teamId) =>
        _context.LeagueTeams.Include(t => t.Season).Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.Id == teamId && t.Season.Organization.IsActive);

    private async Task RequireCommissionerAsync(Guid organizationId, Guid callerId, string what)
    {
        if (!await _adminService.IsUserAdminAsync(organizationId, callerId))
        {
            _logger.LogWarning("League change denied in {OrganizationId}: {UserId} is not an admin ({What})", organizationId, callerId, what);
            throw new UnauthorizedAccessException($"Only the commissioner can {what}");
        }
    }

    private async Task RequireMemberAsync(Guid organizationId, Guid callerId)
    {
        var member = await _context.OrganizationSubscriptions.AnyAsync(s => s.OrganizationId == organizationId && s.UserId == callerId)
                     || await _adminService.IsUserAdminAsync(organizationId, callerId);
        if (!member)
        {
            _logger.LogWarning("League read denied in {OrganizationId}: {UserId} is not a member", organizationId, callerId);
            throw new UnauthorizedAccessException("Only members of the organization can see its seasons and teams");
        }
    }

    /// <summary>
    /// A season ends (archived, or replaced by the next one) only once every game is played or
    /// cancelled. Remaining games are cancelled by the commissioner one at a time, never in bulk,
    /// so no game is cancelled by mistake.
    /// </summary>
    private async Task RequireNoGamesLeftAsync(LeagueSeason season)
    {
        var now = DateTime.UtcNow;
        var games = await _context.Events.AsNoTracking()
            .Where(e => e.LeagueSeasonId == season.Id && e.Status != "Cancelled")
            .ToListAsync();
        var left = games.Count(e => !EventService.HasEnded(e, now));
        if (left > 0) Refuse<bool>(season.OrganizationId, GamesLeftMessage(season.Name, left));
    }

    public static string GamesLeftMessage(string seasonName, int left) =>
        $"{seasonName} still has {left} {(left == 1 ? "game" : "games")} to play. " +
        "Cancel each remaining game on the schedule before ending the season";

    private void RequireCurrent(LeagueSeason season)
    {
        if (season.Status != LeagueSeasonStatus.Current)
            Refuse<bool>(season.OrganizationId, $"{season.Name} is archived and can no longer be changed");
    }

    private void RequireOnTeam(LeagueTeam team, Guid userId, string role)
    {
        if (team.Members.All(m => m.UserId != userId))
            Refuse<bool>(team.Season.OrganizationId, $"The {role} must be a player on {team.Name}");
    }

    private void RequireUniqueTeamName(LeagueSeason season, string name, Guid? except)
    {
        if (season.Teams.Any(t => t.Id != except && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            Refuse<bool>(season.OrganizationId, $"There is already a team called {name} this season");
    }

    private void CheckLength(Guid organizationId, int games)
    {
        if (games is < SeasonLengthMin or > SeasonLengthMax)
            Refuse<bool>(organizationId, $"A season is {SeasonLengthMin} to {SeasonLengthMax} games");
    }

    private void CheckDate(Guid organizationId, DateOnly date)
    {
        var earliest = DateOnly.FromDateTime(RequestLimits.EarliestDate);
        var latest = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(RequestLimits.LatestDateYearsAhead);
        if (date < earliest || date > latest)
            Refuse<bool>(organizationId, $"A season's start date must be between {earliest:yyyy} and {latest:yyyy}");
    }

    private string? CleanName(string? name, int max, string what)
    {
        if (name == null) return null;
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > max) throw new InvalidOperationException($"A {what} name is at most {max} characters");
        return trimmed;
    }

    private string? CleanColor(Guid organizationId, string? color)
    {
        if (color == null) return null;
        var c = color.Trim();
        if (c.Length == 0) return null;
        if (!HexColor.IsMatch(c)) Refuse<bool>(organizationId, "A team color is a hex color like #1E90FF");
        return c.ToUpperInvariant();
    }

    private T Refuse<T>(Guid organizationId, string message)
    {
        _logger.LogWarning("League request refused in {OrganizationId}: {Message}", organizationId, message);
        throw new InvalidOperationException(message);
    }
}
