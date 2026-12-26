using System.Globalization;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// A league season's schedule. The commissioner (any organization admin) enters the
/// whole season at once, adds a game later, moves one or cancels one. Members read it.
///
/// A league game is an ordinary Event, so everything that shows a game, reminds about
/// it or lists it keeps working, with the parts of pickup that do not apply switched
/// off by how it is created: free (Cost 0: no payment, no payment reminder), roster
/// already published (no publish reminders, no auto-publish), members-only, and
/// refused to every sign-up path (EventService, LeagueGames.IsLeagueGame).
///
/// Notices: posting several games at once sends members ONE notice, not one per game;
/// a single game added later sends one; a cancellation tells both teams. Each notice
/// carries a game's id, which is what an older app opens on a tap.
/// </summary>
public interface ILeagueScheduleService
{
    Task<List<LeagueGameDto>?> GetGamesAsync(Guid seasonId, Guid callerId);
    Task<List<LeagueGameDto>?> ScheduleGamesAsync(Guid seasonId, ScheduleLeagueGamesRequest request, Guid callerId);
    Task<List<LeagueGameDto>?> UpdateGameAsync(Guid eventId, UpdateLeagueGameRequest request, Guid callerId);
    Task<List<LeagueGameDto>?> CancelGameAsync(Guid eventId, Guid callerId);
    Task<List<MyLeagueGameDto>> GetMyLeagueGamesAsync(Guid callerId);
}

public class LeagueScheduleService : ILeagueScheduleService
{
    public const int GamesPerRequestMax = 100;
    public static readonly TimeZoneInfo LeagueTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private const int DefaultDurationMinutes = 60;
    private const int LeagueGameMaxPlayers = 60;   // not a sign-up limit: nobody signs up for a league game

    private readonly AppDbContext _context;
    private readonly IOrganizationAdminService _adminService;
    private readonly INotificationService _notifications;
    private readonly INotificationPersistenceService _notificationCenter;
    private readonly ILogger<LeagueScheduleService> _logger;

    public LeagueScheduleService(AppDbContext context, IOrganizationAdminService adminService,
        INotificationService notifications, INotificationPersistenceService notificationCenter,
        ILogger<LeagueScheduleService> logger)
    {
        _context = context;
        _adminService = adminService;
        _notifications = notifications;
        _notificationCenter = notificationCenter;
        _logger = logger;
    }

    // =====================================================================
    // Read
    // =====================================================================

    /// <summary>
    /// Every league game (any season, cancelled included) in the leagues the caller belongs to
    /// or runs, with its teams and the caller's own team in it. The app uses it to tell league
    /// games from pickup games in its game lists, since EventDto carries no league fields.
    /// </summary>
    public async Task<List<MyLeagueGameDto>> GetMyLeagueGamesAsync(Guid callerId)
    {
        var orgIds = await _context.OrganizationSubscriptions.Where(s => s.UserId == callerId).Select(s => s.OrganizationId)
            .Union(_context.OrganizationAdmins.Where(a => a.UserId == callerId).Select(a => a.OrganizationId))
            .ToListAsync();
        var games = await _context.Events.AsNoTracking()
            .Where(e => e.LeagueSeasonId != null && e.LeagueSeason!.Organization.IsActive && orgIds.Contains(e.LeagueSeason.OrganizationId))
            .Select(e => new
            {
                e.Id,
                T1 = new LeagueTeamRefDto(e.LeagueTeam1!.Id, e.LeagueTeam1.Name, e.LeagueTeam1.Color),
                T2 = new LeagueTeamRefDto(e.LeagueTeam2!.Id, e.LeagueTeam2.Name, e.LeagueTeam2.Color),
            })
            .ToListAsync();
        var ids = games.Select(g => g.Id).ToList();
        var mySide = await _context.EventRegistrations.AsNoTracking()
            .Where(r => r.UserId == callerId && r.Status == "Registered" && ids.Contains(r.EventId))
            .Select(r => new { r.EventId, r.TeamAssignment })
            .ToListAsync();
        var sideOf = mySide.GroupBy(r => r.EventId).ToDictionary(g => g.Key, g => g.First().TeamAssignment);
        return games.Select(g => new MyLeagueGameDto(g.Id, g.T1, g.T2,
            !sideOf.TryGetValue(g.Id, out var side) ? null
            : side == LeagueLineupService.Team1Side ? g.T1
            : side == LeagueLineupService.Team2Side ? g.T2 : null)).ToList();
    }

    public async Task<List<LeagueGameDto>?> GetGamesAsync(Guid seasonId, Guid callerId)
    {
        var season = await _context.LeagueSeasons.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == seasonId && s.Organization.IsActive);
        if (season == null) return null;
        var member = await _context.OrganizationSubscriptions.AnyAsync(s => s.OrganizationId == season.OrganizationId && s.UserId == callerId)
                     || await _adminService.IsUserAdminAsync(season.OrganizationId, callerId);
        if (!member)
        {
            _logger.LogWarning("Schedule read denied for season {SeasonId}: {UserId} is not a member", seasonId, callerId);
            throw new UnauthorizedAccessException("Only members of the organization can see its schedule");
        }
        if (!await LeagueAccess.CanSeeSeasonAsync(_context, _adminService, season, callerId))
        {
            _logger.LogWarning("Past season {SeasonId} schedule read denied: {UserId} is not the commissioner or a captain", seasonId, callerId);
            throw new UnauthorizedAccessException(LeagueAccess.PastSeasonMessage);
        }
        return await ScheduleOfAsync(seasonId);
    }

    private async Task<List<LeagueGameDto>> ScheduleOfAsync(Guid seasonId)
    {
        var teams = await _context.LeagueTeams.AsNoTracking().Where(t => t.SeasonId == seasonId)
            .OrderBy(t => t.Name).Select(t => new LeagueTeamRefDto(t.Id, t.Name, t.Color)).ToListAsync();
        var byId = teams.ToDictionary(t => t.Id);
        var games = await _context.Events.AsNoTracking()
            .Where(e => e.LeagueSeasonId == seasonId)
            .OrderBy(e => e.EventDate)
            .Select(e => new { e.Id, e.EventDate, e.Duration, e.Venue, e.Status, e.LeagueTeam1Id, e.LeagueTeam2Id })
            .ToListAsync();

        var playingOn = games.Where(g => g.Status != "Cancelled")
            .GroupBy(g => LocalDateOf(g.EventDate))
            .ToDictionary(d => d.Key, d => d.SelectMany(g => new[] { g.LeagueTeam1Id!.Value, g.LeagueTeam2Id!.Value }).ToHashSet());

        var number = 0;
        var list = new List<LeagueGameDto>();
        foreach (var g in games)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(g.EventDate, DateTimeKind.Utc), LeagueTimeZone);
            var date = DateOnly.FromDateTime(local);
            var playing = playingOn.GetValueOrDefault(date) ?? new HashSet<Guid> { g.LeagueTeam1Id!.Value, g.LeagueTeam2Id!.Value };
            list.Add(new LeagueGameDto(
                g.Id, seasonId,
                g.Status == "Cancelled" ? 0 : ++number,
                DateTime.SpecifyKind(g.EventDate, DateTimeKind.Utc), date, local.ToString("HH:mm", CultureInfo.InvariantCulture),
                g.Duration, g.Venue ?? "",
                byId[g.LeagueTeam1Id!.Value], byId[g.LeagueTeam2Id!.Value],
                teams.Where(t => !playing.Contains(t.Id)).ToList(),
                g.Status));
        }
        return list;
    }

    // =====================================================================
    // Write
    // =====================================================================

    public async Task<List<LeagueGameDto>?> ScheduleGamesAsync(Guid seasonId, ScheduleLeagueGamesRequest request, Guid callerId)
    {
        var season = await LoadSeasonAsync(seasonId);
        if (season == null) return null;
        await RequireCommissionerAsync(season.OrganizationId, callerId);
        RequireCurrent(season);

        var rows = request.Games ?? new List<ScheduleLeagueGameRequest>();
        if (rows.Count == 0) Refuse(seasonId, "Send at least one game");
        if (rows.Count > GamesPerRequestMax) Refuse(seasonId, $"At most {GamesPerRequestMax} games at a time");

        var defaultDuration = season.Organization.DefaultDurationMinutes ?? DefaultDurationMinutes;
        var now = DateTime.UtcNow;
        var created = new List<Event>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var where = rows.Count > 1 ? $"Game {i + 1}: " : "";
            var evt = new Event
            {
                OrganizationId = season.OrganizationId,
                CreatorId = callerId,
                LeagueSeasonId = seasonId,
                Status = "Published",
                Visibility = "OrganizationMembers",
                Cost = 0,
                MaxPlayers = LeagueGameMaxPlayers,
                IsRosterPublished = true,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            };
            Apply(season, evt, where, row.Date, row.Time, row.Rink, row.Team1Id, row.Team2Id, row.DurationMinutes ?? defaultDuration);
            created.Add(evt);
        }
        // Two games in one request at the same time and rink are a typo, not a schedule
        var clash = created.GroupBy(e => (When: e.EventDate, Rink: e.Venue!.ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
        if (clash != null) Refuse(seasonId, $"Two games are at {clash.First().Venue} at the same time");

        _context.Events.AddRange(created);
        await _context.SaveChangesAsync();
        _logger.LogInformation("{Count} league games added to season {SeasonId} by {UserId}", created.Count, seasonId, callerId);

        var first = created.OrderBy(e => e.EventDate).First();
        var org = season.Organization.Name;
        if (created.Count == 1)
        {
            var when = Local(first.EventDate);
            await NotifyMembersAsync(season.OrganizationId, first.Id,
                $"New Game: {first.Name}", $"{org} added a {season.Name} game on {when:MMM d} at {when:h:mm tt} - {first.Venue}");
        }
        else
        {
            await NotifyMembersAsync(season.OrganizationId, first.Id,
                $"{season.Name} schedule posted",
                $"{org} posted {created.Count} games, starting {Local(first.EventDate):MMM d}");
        }
        return await ScheduleOfAsync(seasonId);
    }

    public async Task<List<LeagueGameDto>?> UpdateGameAsync(Guid eventId, UpdateLeagueGameRequest r, Guid callerId)
    {
        var evt = await LoadGameAsync(eventId);
        if (evt == null) return null;
        var season = evt.LeagueSeason!;
        await RequireCommissionerAsync(season.OrganizationId, callerId);
        RequireCurrent(season);
        if (evt.Status == "Cancelled") Refuse(season.Id, "That game is cancelled");

        var local = Local(evt.EventDate);
        Apply(season, evt, "",
            r.Date ?? DateOnly.FromDateTime(local),
            r.Time ?? local.ToString("HH:mm", CultureInfo.InvariantCulture),
            r.Rink ?? evt.Venue,
            r.Team1Id ?? evt.LeagueTeam1Id!.Value,
            r.Team2Id ?? evt.LeagueTeam2Id!.Value,
            r.DurationMinutes ?? evt.Duration);
        evt.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        _logger.LogInformation("League game {EventId} changed by {UserId}", eventId, callerId);
        return await ScheduleOfAsync(season.Id);
    }

    public async Task<List<LeagueGameDto>?> CancelGameAsync(Guid eventId, Guid callerId)
    {
        var evt = await LoadGameAsync(eventId);
        if (evt == null) return null;
        var season = evt.LeagueSeason!;
        await RequireCommissionerAsync(season.OrganizationId, callerId);
        RequireCurrent(season);
        if (evt.Status != "Cancelled")
        {
            evt.Status = "Cancelled";
            evt.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _logger.LogInformation("League game {EventId} cancelled by {UserId}", eventId, callerId);

            var players = await _context.LeagueTeamMembers
                .Where(m => m.TeamId == evt.LeagueTeam1Id || m.TeamId == evt.LeagueTeam2Id)
                .Select(m => m.UserId).ToListAsync();
            var when = Local(evt.EventDate);
            await NotifyUsersAsync(players, season.OrganizationId, evt.Id,
                $"Game cancelled: {evt.Name}", $"The {season.Name} game on {when:MMM d} at {when:h:mm tt} is cancelled");
        }
        return await ScheduleOfAsync(season.Id);
    }

    // =====================================================================
    // Rules
    // =====================================================================

    /// <summary>Validates one game's fields and writes them onto the Event (refuses with a message naming the field).</summary>
    private void Apply(LeagueSeason season, Event evt, string where,
        DateOnly date, string? time, string? rink, Guid team1Id, Guid team2Id, int duration)
    {
        if (!TimeOnly.TryParseExact(time?.Trim() ?? "", new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            Refuse(season.Id, $"{where}the time must be like 14:15");
        var venue = rink?.Trim();
        if (string.IsNullOrEmpty(venue)) Refuse(season.Id, $"{where}a game needs a rink");
        if (venue!.Length > RequestLimits.VenueMax) Refuse(season.Id, $"{where}the rink is at most {RequestLimits.VenueMax} characters");
        if (duration is < RequestLimits.DurationMinutesMin or > RequestLimits.DurationMinutesMax)
            Refuse(season.Id, $"{where}a game lasts {RequestLimits.DurationMinutesMin} to {RequestLimits.DurationMinutesMax} minutes");
        if (team1Id == team2Id) Refuse(season.Id, $"{where}a team cannot play itself");
        var team1 = season.Teams.FirstOrDefault(t => t.Id == team1Id);
        var team2 = season.Teams.FirstOrDefault(t => t.Id == team2Id);
        if (team1 == null || team2 == null) Refuse(season.Id, $"{where}both teams must be teams of {season.Name}");

        var local = date.ToDateTime(at, DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, LeagueTimeZone);
        if (utc < RequestLimits.EarliestDate || utc > DateTime.UtcNow.AddYears(RequestLimits.LatestDateYearsAhead))
            Refuse(season.Id, $"{where}the date must be between {RequestLimits.EarliestDate:yyyy} and {DateTime.UtcNow.AddYears(RequestLimits.LatestDateYearsAhead):yyyy}");

        evt.EventDate = utc;
        evt.Duration = duration;
        evt.Venue = venue;
        evt.LeagueTeam1Id = team1!.Id;
        evt.LeagueTeam2Id = team2!.Id;
        evt.Name = $"{team1.Name} vs {team2.Name}";
    }

    private Task<LeagueSeason?> LoadSeasonAsync(Guid seasonId) =>
        _context.LeagueSeasons.Include(s => s.Teams).Include(s => s.Organization)
            .FirstOrDefaultAsync(s => s.Id == seasonId && s.Organization.IsActive);

    private Task<Event?> LoadGameAsync(Guid eventId) =>
        _context.Events
            .Include(e => e.LeagueSeason!).ThenInclude(s => s.Teams)
            .Include(e => e.LeagueSeason!).ThenInclude(s => s.Organization)
            .FirstOrDefaultAsync(e => e.Id == eventId && e.LeagueSeasonId != null && e.LeagueSeason!.Organization.IsActive);

    private async Task RequireCommissionerAsync(Guid organizationId, Guid callerId)
    {
        if (!await _adminService.IsUserAdminAsync(organizationId, callerId))
        {
            _logger.LogWarning("Schedule change denied in {OrganizationId}: {UserId} is not an admin", organizationId, callerId);
            throw new UnauthorizedAccessException("Only the commissioner can change the schedule");
        }
    }

    private void RequireCurrent(LeagueSeason season)
    {
        if (season.Status != LeagueSeasonStatus.Current) Refuse(season.Id, $"{season.Name} is archived and can no longer be changed");
    }

    private void Refuse(Guid seasonId, string message)
    {
        _logger.LogWarning("Schedule request refused for season {SeasonId}: {Message}", seasonId, message);
        throw new InvalidOperationException(char.ToUpperInvariant(message[0]) + message[1..]);
    }

    private static DateTime Local(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), LeagueTimeZone);

    private static DateOnly LocalDateOf(DateTime utc) => DateOnly.FromDateTime(Local(utc));

    // =====================================================================
    // Notices
    // =====================================================================

    private async Task NotifyMembersAsync(Guid organizationId, Guid eventId, string title, string body)
    {
        try
        {
            await _notifications.NotifyOrganizationSubscribersAsync(organizationId, title, body,
                new { eventId = eventId.ToString(), type = "league_schedule" }, type: "league_schedule", eventId: eventId);
        }
        catch (Exception ex)
        {
            // The schedule is saved; a failed notice must not turn that into an error
            _logger.LogWarning("League schedule notice for {OrganizationId} could not be sent: {Error}", organizationId, ex.GetType().Name);
        }
    }

    private async Task NotifyUsersAsync(List<Guid> userIds, Guid organizationId, Guid eventId, string title, string body)
    {
        try
        {
            var users = await _context.Users.Where(u => userIds.Contains(u.Id) && u.IsActive)
                .Select(u => new { u.Id, u.PushToken }).ToListAsync();
            var tokens = users.Where(u => !string.IsNullOrEmpty(u.PushToken)).Select(u => u.PushToken!).ToList();
            var data = new { eventId = eventId.ToString(), type = "league_game_cancelled" };
            if (tokens.Count > 0) await _notifications.SendBatchPushNotificationsAsync(tokens, title, body, data);
            if (users.Count > 0)
                await _notificationCenter.CreateBatchAsync(users.Select(u => u.Id), "league_game_cancelled", title, body,
                    new Dictionary<string, string> { ["eventId"] = eventId.ToString() }, organizationId, eventId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("League game notice for {EventId} could not be sent: {Error}", eventId, ex.GetType().Name);
        }
    }
}
