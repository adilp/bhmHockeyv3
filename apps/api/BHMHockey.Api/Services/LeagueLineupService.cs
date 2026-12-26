using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// Lineups and subs for league games.
///
/// Each team's captain or alternate captain (or the commissioner) sets their team's
/// lineup for a game from the team's own players. They can add a sub:
///  - a SKATER sub comes from a team on the bye that day and stays pending until the
///    OTHER team's captain or alternate (or the commissioner) approves it;
///  - a GOALIE sub can be any goalie in the app and needs no approval.
/// An approved sub is told by push. A lineup entry is an ordinary registration
/// (Status Registered, Team1 as "Black", Team2 as "White"), so the game's roster,
/// the hour-before reminder and older apps all see it.
///
/// Refusals: InvalidOperationException (400), UnauthorizedAccessException (403),
/// null (404). Archived seasons and cancelled games are closed.
/// </summary>
public interface ILeagueLineupService
{
    Task<LeagueLineupDto?> GetLineupAsync(Guid eventId, Guid callerId);
    Task<LeagueLineupDto?> SetLineupAsync(Guid eventId, Guid teamId, SetLeagueLineupRequest request, Guid callerId);
    Task<LeagueLineupDto?> RemovePlayerAsync(Guid eventId, Guid teamId, Guid userId, Guid callerId);
    Task<LeagueLineupDto?> AddSubAsync(Guid eventId, Guid teamId, AddLeagueSubRequest request, Guid callerId);
    Task<LeagueLineupDto?> ApproveSubAsync(Guid subRequestId, Guid callerId);
    Task<LeagueLineupDto?> DeclineSubAsync(Guid subRequestId, Guid callerId);
    Task<LeagueLineupDto?> WithdrawSubAsync(Guid subRequestId, Guid callerId);
    Task<List<LeaguePersonDto>?> SearchGoaliesAsync(Guid eventId, string? query, Guid callerId);
}

public class LeagueLineupService : ILeagueLineupService
{
    public const string Team1Side = "Black";
    public const string Team2Side = "White";
    public const int LineupMax = 40;
    public const int GoalieSearchMax = 20;

    private readonly AppDbContext _context;
    private readonly IOrganizationAdminService _adminService;
    private readonly INotificationService _notifications;
    private readonly ILogger<LeagueLineupService> _logger;

    public LeagueLineupService(AppDbContext context, IOrganizationAdminService adminService,
        INotificationService notifications, ILogger<LeagueLineupService> logger)
    {
        _context = context;
        _adminService = adminService;
        _notifications = notifications;
        _logger = logger;
    }

    private sealed record Game(Event Event, LeagueSeason Season, LeagueTeam Team1, LeagueTeam Team2)
    {
        public LeagueTeam? TeamOf(Guid teamId) => teamId == Team1.Id ? Team1 : teamId == Team2.Id ? Team2 : null;
        public LeagueTeam Other(LeagueTeam t) => t.Id == Team1.Id ? Team2 : Team1;
        public string SideOf(LeagueTeam t) => t.Id == Team1.Id ? Team1Side : Team2Side;
    }

    // =====================================================================
    // Read
    // =====================================================================

    public async Task<LeagueLineupDto?> GetLineupAsync(Guid eventId, Guid callerId)
    {
        var game = await LoadAsync(eventId);
        if (game == null) return null;
        var member = await _context.OrganizationSubscriptions.AnyAsync(s => s.OrganizationId == game.Season.OrganizationId && s.UserId == callerId)
                     || await _adminService.IsUserAdminAsync(game.Season.OrganizationId, callerId);
        if (!member)
        {
            _logger.LogWarning("Lineup read denied for {EventId}: {UserId} is not a member", eventId, callerId);
            throw new UnauthorizedAccessException("Only members of the organization can see a league game's lineups");
        }
        return await ReadAsync(game, callerId);
    }

    private async Task<LeagueLineupDto> ReadAsync(Game game, Guid callerId)
    {
        var isCommissioner = await _adminService.IsUserAdminAsync(game.Season.OrganizationId, callerId);
        var regs = await _context.EventRegistrations.AsNoTracking().Include(r => r.User)
            .Where(r => r.EventId == game.Event.Id && r.Status == "Registered")
            .ToListAsync();
        var pending = await _context.LeagueSubRequests.AsNoTracking().Include(s => s.User)
            .Where(s => s.EventId == game.Event.Id && s.Status == LeagueSubStatus.Pending)
            .OrderBy(s => s.RequestedAt).ToListAsync();
        var approved = await _context.LeagueSubRequests.AsNoTracking()
            .Where(s => s.EventId == game.Event.Id && s.Status == LeagueSubStatus.Approved)
            .ToListAsync();
        var requesterIds = pending.Select(p => p.RequestedByUserId).Distinct().ToList();
        var requesters = await _context.Users.AsNoTracking().Where(u => requesterIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new LeaguePersonDto(u.Id, u.FirstName, u.LastName));
        // which team each person is on this season, to say where a sub came from
        var teamNameOfUser = await _context.LeagueTeamMembers.AsNoTracking()
            .Where(m => m.SeasonId == game.Season.Id)
            .Select(m => new { m.UserId, m.Team.Name }).ToDictionaryAsync(m => m.UserId, m => m.Name);
        var bye = await ByeTeamsAsync(game);

        LeagueLineupSideDto Side(LeagueTeam team)
        {
            var side = game.SideOf(team);
            var onRoster = team.Members.Select(m => m.UserId).ToHashSet();
            var isCaptain = team.CaptainUserId == callerId || team.AlternateCaptainUserId == callerId;
            var other = game.Other(team);
            var decidesForOther = other.CaptainUserId == callerId || other.AlternateCaptainUserId == callerId;
            var players = regs.Where(r => r.TeamAssignment == side)
                .OrderBy(r => r.RosterOrder ?? int.MaxValue).ThenBy(r => r.RegisteredAt)
                .Select((r, i) => new LeagueLineupPlayerDto(
                    r.UserId, r.User.FirstName, r.User.LastName,
                    r.RegisteredPosition == "Goalie" ? "Goalie" : "Skater",
                    !onRoster.Contains(r.UserId),
                    onRoster.Contains(r.UserId) ? null : teamNameOfUser.GetValueOrDefault(r.UserId),
                    i + 1))
                .ToList();
            var subs = pending.Where(p => p.TeamId == team.Id).Select(p => new LeagueSubRequestDto(
                p.Id, p.UserId, p.User.FirstName, p.User.LastName, p.Position,
                teamNameOfUser.GetValueOrDefault(p.UserId),
                requesters.GetValueOrDefault(p.RequestedByUserId) ?? new LeaguePersonDto(p.RequestedByUserId, "", ""),
                p.RequestedAt)).ToList();
            return new LeagueLineupSideDto(new LeagueTeamRefDto(team.Id, team.Name, team.Color),
                isCommissioner || isCaptain, isCommissioner || decidesForOther, players, subs);
        }

        return new LeagueLineupDto(game.Event.Id, game.Season.Id, game.Event.Status,
            bye.Select(t => new LeagueTeamRefDto(t.Id, t.Name, t.Color)).ToList(),
            Side(game.Team1), Side(game.Team2));
    }

    /// <summary>The season's teams with no game that (Central) day.</summary>
    private async Task<List<LeagueTeam>> ByeTeamsAsync(Game game)
    {
        var day = LocalDay(game.Event.EventDate);
        var sameDay = await _context.Events.AsNoTracking()
            .Where(e => e.LeagueSeasonId == game.Season.Id && e.Status != "Cancelled")
            .Select(e => new { e.EventDate, e.LeagueTeam1Id, e.LeagueTeam2Id }).ToListAsync();
        var playing = sameDay.Where(e => LocalDay(e.EventDate) == day)
            .SelectMany(e => new[] { e.LeagueTeam1Id!.Value, e.LeagueTeam2Id!.Value }).ToHashSet();
        return game.Season.Teams.Where(t => !playing.Contains(t.Id)).OrderBy(t => t.Name).ToList();
    }

    private static DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), LeagueScheduleService.LeagueTimeZone));

    // =====================================================================
    // Lineup
    // =====================================================================

    public async Task<LeagueLineupDto?> SetLineupAsync(Guid eventId, Guid teamId, SetLeagueLineupRequest request, Guid callerId)
    {
        var game = await LoadAsync(eventId);
        var team = game?.TeamOf(teamId);
        if (game == null || team == null) return null;
        await RequireCaptainAsync(game, team, callerId);
        RequireOpen(game);

        var wanted = request.Players ?? new List<LineupPlayerRequest>();
        if (wanted.Count > LineupMax) Refuse(eventId, $"A lineup has at most {LineupMax} players");
        if (wanted.Select(p => p.UserId).Distinct().Count() != wanted.Count) Refuse(eventId, "A player is in the lineup twice");
        var roster = team.Members.Select(m => m.UserId).ToHashSet();
        foreach (var p in wanted)
            if (!roster.Contains(p.UserId)) Refuse(eventId, $"Only {team.Name}'s players go in its lineup. Add anyone else as a sub");

        var side = game.SideOf(team);
        await using var rosterLock = await EventRosterLock.AcquireAsync(_context, eventId);
        var regs = await _context.EventRegistrations.Where(r => r.EventId == eventId).ToListAsync();

        // A player already playing for the other side cannot be put here too
        foreach (var p in wanted)
        {
            var existing = regs.FirstOrDefault(r => r.UserId == p.UserId && r.Status == "Registered");
            if (existing != null && existing.TeamAssignment != side)
                Refuse(eventId, "That player is already in the other team's lineup for this game");
        }

        // The team's own players not in the new list leave the lineup; its subs stay
        foreach (var r in regs.Where(r => r.TeamAssignment == side && r.Status == "Registered" && roster.Contains(r.UserId)
                                          && wanted.All(w => w.UserId != r.UserId)))
            _context.EventRegistrations.Remove(r);

        for (var i = 0; i < wanted.Count; i++)
        {
            var p = wanted[i];
            var position = NormalizePosition(eventId, p.Position);
            var reg = regs.FirstOrDefault(r => r.UserId == p.UserId);
            if (reg == null)
            {
                reg = new EventRegistration { EventId = eventId, UserId = p.UserId };
                _context.EventRegistrations.Add(reg);
            }
            reg.Status = "Registered";
            reg.TeamAssignment = side;
            reg.RegisteredPosition = position;
            reg.RosterOrder = i;
            reg.WaitlistPosition = null;
            reg.PaymentStatus = null;   // league fees are per season, not per game
        }
        await _context.SaveChangesAsync();
        await rosterLock.CommitAsync();
        _logger.LogInformation("Lineup for {Team} in league game {EventId} set by {UserId}: {Count} players", team.Name, eventId, callerId, wanted.Count);
        return await ReadAsync(game, callerId);
    }

    public async Task<LeagueLineupDto?> RemovePlayerAsync(Guid eventId, Guid teamId, Guid userId, Guid callerId)
    {
        var game = await LoadAsync(eventId);
        var team = game?.TeamOf(teamId);
        if (game == null || team == null) return null;
        await RequireCaptainAsync(game, team, callerId);
        RequireOpen(game);

        var reg = await _context.EventRegistrations.FirstOrDefaultAsync(r =>
            r.EventId == eventId && r.UserId == userId && r.Status == "Registered" && r.TeamAssignment == game.SideOf(team));
        if (reg == null) return null;
        _context.EventRegistrations.Remove(reg);
        await _context.SaveChangesAsync();
        _logger.LogInformation("{UserId} taken out of {Team}'s lineup for league game {EventId} by {CallerId}", userId, team.Name, eventId, callerId);
        return await ReadAsync(game, callerId);
    }

    // =====================================================================
    // Subs
    // =====================================================================

    /// <summary>
    /// Goalies a captain can sub in: any active account with goalie in its profile, matched by
    /// name (two letters or more), less anyone already in this game or on either playing team.
    /// Names only - never an email. The game's captains and the commissioner may search.
    /// </summary>
    public async Task<List<LeaguePersonDto>?> SearchGoaliesAsync(Guid eventId, string? query, Guid callerId)
    {
        var game = await LoadAsync(eventId);
        if (game == null) return null;
        var isCaptain = new[] { game.Team1, game.Team2 }.Any(t => t.CaptainUserId == callerId || t.AlternateCaptainUserId == callerId);
        if (!isCaptain && !await _adminService.IsUserAdminAsync(game.Season.OrganizationId, callerId))
        {
            _logger.LogWarning("Goalie search denied for {EventId}: {UserId} is not a captain in the game", eventId, callerId);
            throw new UnauthorizedAccessException("Only the captains of the two teams or the commissioner can look for a goalie sub");
        }

        var q = (query ?? "").Trim().ToLower();
        if (q.Length < 2) return new List<LeaguePersonDto>();

        var excluded = game.Team1.Members.Select(m => m.UserId).Concat(game.Team2.Members.Select(m => m.UserId)).ToHashSet();
        var playing = await _context.EventRegistrations.AsNoTracking()
            .Where(r => r.EventId == eventId && r.Status == "Registered").Select(r => r.UserId).ToListAsync();
        excluded.UnionWith(playing);

        // Names are matched in the database; the goalie test (a JSON column) on the matches
        var matches = await _context.Users.AsNoTracking()
            .Where(u => u.IsActive && !u.IsGhostPlayer &&
                        (u.FirstName.ToLower().Contains(q) || u.LastName.ToLower().Contains(q) ||
                         (u.FirstName + " " + u.LastName).ToLower().Contains(q)))
            .OrderBy(u => u.FirstName).ThenBy(u => u.LastName)
            .Take(200)
            .ToListAsync();
        return matches
            .Where(u => !excluded.Contains(u.Id) && u.Positions != null &&
                        u.Positions.Keys.Any(k => k.Equals("goalie", StringComparison.OrdinalIgnoreCase)))
            .Take(GoalieSearchMax)
            .Select(u => new LeaguePersonDto(u.Id, u.FirstName, u.LastName))
            .ToList();
    }

    public async Task<LeagueLineupDto?> AddSubAsync(Guid eventId, Guid teamId, AddLeagueSubRequest request, Guid callerId)
    {
        var game = await LoadAsync(eventId);
        var team = game?.TeamOf(teamId);
        if (game == null || team == null) return null;
        await RequireCaptainAsync(game, team, callerId);
        RequireOpen(game);

        var position = NormalizePosition(eventId, request.Position);
        var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.UserId);
        if (user == null || !user.IsActive || user.IsGhostPlayer) Refuse(eventId, "That player has no active account");
        if (team.Members.Any(m => m.UserId == request.UserId))
            Refuse(eventId, $"{user!.FirstName} is on {team.Name}: put them in the lineup instead");
        if (game.Other(team).Members.Any(m => m.UserId == request.UserId))
            Refuse(eventId, $"{user!.FirstName} plays for {game.Other(team).Name} in this game");
        if (await _context.EventRegistrations.AnyAsync(r => r.EventId == eventId && r.UserId == request.UserId && r.Status == "Registered"))
            Refuse(eventId, $"{user!.FirstName} is already playing in this game");
        if (await _context.LeagueSubRequests.AnyAsync(s => s.EventId == eventId && s.UserId == request.UserId && s.Status == LeagueSubStatus.Pending))
            Refuse(eventId, $"{user!.FirstName} has already been asked for this game");

        var sub = new LeagueSubRequest
        {
            EventId = eventId, TeamId = team.Id, UserId = request.UserId, Position = position, RequestedByUserId = callerId,
        };

        if (position == "Goalie")
        {
            // A goalie sub can be any goalie, and needs no approval
            if (user!.Positions == null || !user.Positions.Keys.Any(k => k.Equals("goalie", StringComparison.OrdinalIgnoreCase)))
                Refuse(eventId, $"{user.FirstName} is not a goalie in the app. A goalie sub must have goalie in their profile");
            sub.Status = LeagueSubStatus.Approved;
            sub.DecidedByUserId = callerId;
            sub.DecidedAt = DateTime.UtcNow;
            _context.LeagueSubRequests.Add(sub);
            await PutSubInLineupAsync(game, team, sub);
            _logger.LogInformation("Goalie sub {UserId} added to {Team} for league game {EventId} by {CallerId}", sub.UserId, team.Name, eventId, callerId);
            await TellSubAsync(game, team, sub.UserId);
        }
        else
        {
            // A skater sub comes from a team on the bye that day, and waits for the other captain
            var bye = await ByeTeamsAsync(game);
            if (bye.Count == 0) Refuse(eventId, "No team has a bye that day, so there is nobody to sub in");
            if (!bye.Any(t => t.Members.Any(m => m.UserId == request.UserId)))
                Refuse(eventId, $"A skater sub must come from the team on the bye ({string.Join(" or ", bye.Select(t => t.Name))})");
            _context.LeagueSubRequests.Add(sub);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Skater sub {UserId} asked for {Team} in league game {EventId} by {CallerId}", sub.UserId, team.Name, eventId, callerId);
            await AskOtherCaptainsAsync(game, team, user!);
        }
        return await ReadAsync(game, callerId);
    }

    public async Task<LeagueLineupDto?> ApproveSubAsync(Guid subRequestId, Guid callerId) =>
        await DecideAsync(subRequestId, callerId, approve: true);

    public async Task<LeagueLineupDto?> DeclineSubAsync(Guid subRequestId, Guid callerId) =>
        await DecideAsync(subRequestId, callerId, approve: false);

    private async Task<LeagueLineupDto?> DecideAsync(Guid subRequestId, Guid callerId, bool approve)
    {
        var sub = await _context.LeagueSubRequests.FirstOrDefaultAsync(s => s.Id == subRequestId);
        if (sub == null) return null;
        var game = await LoadAsync(sub.EventId);
        var team = game?.TeamOf(sub.TeamId);
        if (game == null || team == null) return null;

        // The OTHER team's captain or alternate decides (or the commissioner)
        var other = game.Other(team);
        var decides = other.CaptainUserId == callerId || other.AlternateCaptainUserId == callerId
                      || await _adminService.IsUserAdminAsync(game.Season.OrganizationId, callerId);
        if (!decides)
        {
            _logger.LogWarning("Sub decision denied for {SubId}: {UserId} is not {Team}'s captain", subRequestId, callerId, other.Name);
            throw new UnauthorizedAccessException($"Only {other.Name}'s captains or the commissioner can decide this sub");
        }
        RequireOpen(game);
        if (sub.Status != LeagueSubStatus.Pending) Refuse(sub.EventId, $"This sub was already {sub.Status.ToLowerInvariant()}");

        sub.Status = approve ? LeagueSubStatus.Approved : LeagueSubStatus.Declined;
        sub.DecidedByUserId = callerId;
        sub.DecidedAt = DateTime.UtcNow;
        if (approve)
        {
            if (await _context.EventRegistrations.AnyAsync(r => r.EventId == sub.EventId && r.UserId == sub.UserId && r.Status == "Registered"))
                Refuse(sub.EventId, "That player is already playing in this game");
            await PutSubInLineupAsync(game, team, sub);
            await TellSubAsync(game, team, sub.UserId);
        }
        else
        {
            await _context.SaveChangesAsync();
        }
        _logger.LogInformation("Sub {SubId} for league game {EventId} {Outcome} by {UserId}", subRequestId, sub.EventId, sub.Status, callerId);
        return await ReadAsync(game, callerId);
    }

    public async Task<LeagueLineupDto?> WithdrawSubAsync(Guid subRequestId, Guid callerId)
    {
        var sub = await _context.LeagueSubRequests.FirstOrDefaultAsync(s => s.Id == subRequestId);
        if (sub == null) return null;
        var game = await LoadAsync(sub.EventId);
        var team = game?.TeamOf(sub.TeamId);
        if (game == null || team == null) return null;
        await RequireCaptainAsync(game, team, callerId);
        if (sub.Status != LeagueSubStatus.Pending) Refuse(sub.EventId, $"This sub was already {sub.Status.ToLowerInvariant()}");
        sub.Status = LeagueSubStatus.Withdrawn;
        sub.DecidedByUserId = callerId;
        sub.DecidedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return await ReadAsync(game, callerId);
    }

    /// <summary>Adds the sub at the end of the team's lineup (reusing a cancelled registration row if there is one).</summary>
    private async Task PutSubInLineupAsync(Game game, LeagueTeam team, LeagueSubRequest sub)
    {
        await using var rosterLock = await EventRosterLock.AcquireAsync(_context, game.Event.Id);
        var side = game.SideOf(team);
        var next = (await _context.EventRegistrations
            .Where(r => r.EventId == game.Event.Id && r.TeamAssignment == side && r.Status == "Registered")
            .MaxAsync(r => (int?)r.RosterOrder) ?? -1) + 1;
        var reg = await _context.EventRegistrations.FirstOrDefaultAsync(r => r.EventId == game.Event.Id && r.UserId == sub.UserId);
        if (reg == null)
        {
            reg = new EventRegistration { EventId = game.Event.Id, UserId = sub.UserId };
            _context.EventRegistrations.Add(reg);
        }
        reg.Status = "Registered";
        reg.TeamAssignment = side;
        reg.RegisteredPosition = sub.Position;
        reg.RosterOrder = next;
        reg.WaitlistPosition = null;
        reg.PaymentStatus = null;
        await _context.SaveChangesAsync();
        await rosterLock.CommitAsync();
    }

    // =====================================================================
    // Rules and notices
    // =====================================================================

    private async Task<Game?> LoadAsync(Guid eventId)
    {
        var evt = await _context.Events
            .Include(e => e.LeagueSeason!).ThenInclude(s => s.Teams).ThenInclude(t => t.Members)
            .Include(e => e.LeagueSeason!).ThenInclude(s => s.Organization)
            .AsSplitQuery()
            .FirstOrDefaultAsync(e => e.Id == eventId && e.LeagueSeasonId != null && e.LeagueSeason!.Organization.IsActive);
        if (evt == null) return null;
        var teams = evt.LeagueSeason!.Teams;
        return new Game(evt, evt.LeagueSeason, teams.Single(t => t.Id == evt.LeagueTeam1Id), teams.Single(t => t.Id == evt.LeagueTeam2Id));
    }

    private async Task RequireCaptainAsync(Game game, LeagueTeam team, Guid callerId)
    {
        if (team.CaptainUserId == callerId || team.AlternateCaptainUserId == callerId) return;
        if (await _adminService.IsUserAdminAsync(game.Season.OrganizationId, callerId)) return;
        _logger.LogWarning("Lineup change denied for {EventId}: {UserId} is not {Team}'s captain", game.Event.Id, callerId, team.Name);
        throw new UnauthorizedAccessException($"Only {team.Name}'s captains or the commissioner can change its lineup");
    }

    private void RequireOpen(Game game)
    {
        if (game.Season.Status != LeagueSeasonStatus.Current) Refuse(game.Event.Id, $"{game.Season.Name} is archived and can no longer be changed");
        if (game.Event.Status == "Cancelled") Refuse(game.Event.Id, "That game is cancelled");
        // As for pickup: nobody is put on (or taken off) a game that is over
        if (EventService.HasEnded(game.Event, DateTime.UtcNow)) Refuse(game.Event.Id, EventService.GameOverMessage);
    }

    private string NormalizePosition(Guid eventId, string? position)
    {
        var p = (position ?? "Skater").Trim();
        if (p.Equals("goalie", StringComparison.OrdinalIgnoreCase)) return "Goalie";
        if (p.Equals("skater", StringComparison.OrdinalIgnoreCase)) return "Skater";
        Refuse(eventId, "Position must be Skater or Goalie");
        return "";
    }

    private void Refuse(Guid eventId, string message)
    {
        _logger.LogWarning("Lineup request refused for league game {EventId}: {Message}", eventId, message);
        throw new InvalidOperationException(message);
    }

    private string When(Game game)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(game.Event.EventDate, DateTimeKind.Utc), LeagueScheduleService.LeagueTimeZone);
        return $"{local:ddd MMM d} at {local:h:mm tt}";
    }

    /// <summary>The approved sub is told (push and notification center).</summary>
    private async Task TellSubAsync(Game game, LeagueTeam team, Guid userId)
    {
        try
        {
            var token = await _context.Users.Where(u => u.Id == userId && u.IsActive).Select(u => u.PushToken).FirstOrDefaultAsync();
            await _notifications.SendPushNotificationAsync(token ?? "",
                $"You're subbing for {team.Name}",
                $"{game.Event.Name}, {When(game)} - {game.Event.Venue}",
                new { eventId = game.Event.Id.ToString(), type = "league_sub_approved" },
                userId, "league_sub_approved", game.Season.OrganizationId, game.Event.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Sub notice for {EventId} could not be sent: {Error}", game.Event.Id, ex.GetType().Name);
        }
    }

    /// <summary>The other team's captain and alternate are asked to approve a skater sub.</summary>
    private async Task AskOtherCaptainsAsync(Game game, LeagueTeam team, User sub)
    {
        var other = game.Other(team);
        foreach (var captainId in new[] { other.CaptainUserId, other.AlternateCaptainUserId }.Where(id => id.HasValue).Select(id => id!.Value))
        {
            try
            {
                var token = await _context.Users.Where(u => u.Id == captainId && u.IsActive).Select(u => u.PushToken).FirstOrDefaultAsync();
                await _notifications.SendPushNotificationAsync(token ?? "",
                    $"Sub to approve: {game.Event.Name}",
                    $"{team.Name} wants {sub.FirstName} {sub.LastName} as a sub on {When(game)}",
                    new { eventId = game.Event.Id.ToString(), type = "league_sub_requested" },
                    captainId, "league_sub_requested", game.Season.OrganizationId, game.Event.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Sub request notice for {EventId} could not be sent: {Error}", game.Event.Id, ex.GetType().Name);
            }
        }
    }
}
