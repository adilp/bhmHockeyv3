using System.Globalization;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

public interface IGameReminderService
{
    Task<GameReminderSettingsDto> GetAsync(Guid userId);
    Task<GameReminderSettingsDto> UpdateAsync(Guid userId, UpdateGameReminderRequest request, DateTime utcNow);
    /// <summary>Sends every reminder that is due; answers how many pushes went out.</summary>
    Task<int> SendDueAsync(DateTime utcNow);
}

/// <summary>
/// The personal game reminder (see UserGameReminder). Once a day, at or after the person's
/// time (Central), one push lists the games they are on the roster for that day or the next:
/// registered (not waitlisted), the game published or full and not yet started. Pickup,
/// skills and league games alike. A day with no games sends nothing.
/// </summary>
public class GameReminderService : IGameReminderService
{
    public const string NotificationType = "game_day_reminder";
    private static readonly TimeZoneInfo Central = LeagueScheduleService.LeagueTimeZone;
    private static readonly string[] PlayableStatuses = { "Published", "Full" };

    private readonly AppDbContext _context;
    private readonly INotificationService _notifications;
    private readonly ILogger<GameReminderService> _logger;

    public GameReminderService(AppDbContext context, INotificationService notifications, ILogger<GameReminderService> logger)
    {
        _context = context;
        _notifications = notifications;
        _logger = logger;
    }

    public async Task<GameReminderSettingsDto> GetAsync(Guid userId)
    {
        var r = await _context.UserGameReminders.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId);
        return r == null ? new GameReminderSettingsDto(false, true, Format(GameReminderDefaults.Time)) : Dto(r);
    }

    public async Task<GameReminderSettingsDto> UpdateAsync(Guid userId, UpdateGameReminderRequest request, DateTime utcNow)
    {
        TimeOnly? time = null;
        if (request.Time != null)
        {
            if (!TimeOnly.TryParseExact(request.Time.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                _logger.LogWarning("Game reminder refused for {UserId}: time {Time}", userId, request.Time);
                throw new InvalidOperationException("Time must be HH:mm (24-hour), for example 08:00");
            }
            time = t;
        }

        var r = await _context.UserGameReminders.FirstOrDefaultAsync(x => x.UserId == userId);
        if (r == null)
        {
            r = new UserGameReminder { UserId = userId };
            _context.UserGameReminders.Add(r);
        }
        var wasOn = r.Enabled;
        var oldTime = r.Time;
        if (request.Enabled.HasValue) r.Enabled = request.Enabled.Value;
        if (request.DayBefore.HasValue) r.DayBefore = request.DayBefore.Value;
        if (time.HasValue) r.Time = time.Value;
        r.UpdatedAt = utcNow;

        // Turned on (or moved to) a time already gone today: start tomorrow, rather than a
        // push the moment the switch is flipped
        var (today, now) = CentralNow(utcNow);
        if (r.Enabled && (!wasOn || r.Time != oldTime) && r.Time <= now) r.LastSentOn = today;

        await _context.SaveChangesAsync();
        _logger.LogInformation("Game reminder for {UserId}: {Enabled}, {When} at {Time}", userId, r.Enabled,
            r.DayBefore ? "day before" : "same day", Format(r.Time));
        return Dto(r);
    }

    public async Task<int> SendDueAsync(DateTime utcNow)
    {
        var (today, now) = CentralNow(utcNow);
        var due = await _context.UserGameReminders
            .Include(r => r.User)
            .Where(r => r.Enabled && (r.LastSentOn == null || r.LastSentOn < today) && r.Time <= now)
            .ToListAsync();
        if (due.Count == 0) return 0;

        var sent = 0;
        foreach (var r in due)
        {
            // Dealt with for today whatever happens below: one try a day
            r.LastSentOn = today;
            if (!r.User.IsActive || string.IsNullOrEmpty(r.User.PushToken)) continue;

            var day = r.DayBefore ? today.AddDays(1) : today;
            var from = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Central);
            var to = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), Central);
            if (from < utcNow) from = utcNow;   // a game earlier today has started already

            var games = await _context.EventRegistrations.AsNoTracking()
                .Where(x => x.UserId == r.UserId && x.Status == "Registered")
                .Where(x => PlayableStatuses.Contains(x.Event.Status) && x.Event.EventDate >= from && x.Event.EventDate < to)
                .OrderBy(x => x.Event.EventDate)
                .Select(x => new
                {
                    x.EventId, x.Event.Name, x.Event.EventDate, x.Event.Venue, x.Event.OrganizationId, x.TeamAssignment,
                    Team1 = x.Event.LeagueTeam1 != null ? x.Event.LeagueTeam1.Name : null,
                    Team2 = x.Event.LeagueTeam2 != null ? x.Event.LeagueTeam2.Name : null,
                })
                .ToListAsync();
            if (games.Count == 0) continue;

            string When(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, Central).ToString("h:mm tt", CultureInfo.InvariantCulture);
            string? TeamOf(string? side, string? t1, string? t2) => side == LeagueLineupService.Team1Side ? t1 : side == LeagueLineupService.Team2Side ? t2 : null;

            var title = (r.DayBefore, games.Count) switch
            {
                (true, 1) => "Game Tomorrow",
                (true, _) => $"{games.Count} Games Tomorrow",
                (false, 1) => "Game Today",
                (false, _) => $"{games.Count} Games Today",
            };
            string body;
            if (games.Count == 1)
            {
                var g = games[0];
                var team = TeamOf(g.TeamAssignment, g.Team1, g.Team2);
                body = $"{g.Name ?? "Hockey game"} at {When(g.EventDate)}"
                       + (string.IsNullOrWhiteSpace(g.Venue) ? "." : $", {g.Venue}.")
                       + (team != null ? $" You're playing for {team}." : "");
            }
            else
            {
                body = string.Join("; ", games.Select(g => $"{When(g.EventDate)} {g.Name ?? "Hockey game"}")) + ".";
            }

            var first = games[0];
            await _notifications.SendPushNotificationAsync(
                r.User.PushToken!, title, body,
                new { eventId = first.EventId.ToString(), type = NotificationType },
                userId: r.UserId, type: NotificationType, organizationId: first.OrganizationId, eventId: first.EventId);
            sent++;
        }
        await _context.SaveChangesAsync();
        if (sent > 0) _logger.LogInformation("Sent {Count} game reminders for {Day}", sent, today);
        return sent;
    }

    private static (DateOnly Today, TimeOnly Now) CentralNow(DateTime utcNow)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), Central);
        return (DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local));
    }

    private static string Format(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);
    private static GameReminderSettingsDto Dto(UserGameReminder r) => new(r.Enabled, r.DayBefore, Format(r.Time));
}
