using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// The personal game reminder: one push a day at the person's time (Central) for the games
/// they are on the roster for, the next day's or the same day's. January: Central is UTC-6.
/// Every name is invented.
/// </summary>
public class GameReminderServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<INotificationService> _push = new();
    private readonly GameReminderService _sut;
    private readonly User _pat;
    private readonly Organization _org;

    // Thursday 2027-01-14
    private static DateTime Central(int day, int hour, int minute = 0) => new DateTime(2027, 1, day, hour, minute, 0, DateTimeKind.Utc).AddHours(6);

    public GameReminderServiceTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        _sut = new GameReminderService(_context, _push.Object, NullLogger<GameReminderService>.Instance);
        _pat = new User { Email = "pat@x.test", FirstName = "Pat", LastName = "Puck", PushToken = "ExponentPushToken[pat]" };
        _context.Users.Add(_pat);
        _org = new Organization { Name = "Sample Pickup", CreatorId = _pat.Id };
        _context.Organizations.Add(_org);
        _context.SaveChanges();
    }

    public void Dispose() => _context.Dispose();

    private Event Game(DateTime startsUtc, string name = "Thursday pickup", string status = "Published", string regStatus = "Registered", string? side = "Black")
    {
        var e = new Event { OrganizationId = _org.Id, CreatorId = _pat.Id, EventDate = startsUtc, Name = name, Venue = "Main rink", Status = status };
        _context.Events.Add(e);
        _context.EventRegistrations.Add(new EventRegistration { EventId = e.Id, UserId = _pat.Id, Status = regStatus, RegisteredPosition = "Skater", TeamAssignment = side });
        _context.SaveChanges();
        return e;
    }

    private Task Set(bool enabled, bool dayBefore = true, string time = "08:00", DateTime? at = null) =>
        _sut.UpdateAsync(_pat.Id, new UpdateGameReminderRequest(enabled, dayBefore, time), at ?? Central(13, 20));

    private void VerifyPush(string title, string body, Guid eventId) =>
        _push.Verify(p => p.SendPushNotificationAsync("ExponentPushToken[pat]", title, body, It.IsAny<object>(),
            _pat.Id, GameReminderService.NotificationType, _org.Id, eventId), Times.Once);

    [Fact]
    public async Task ItIsOffUntilTheyTurnItOn()
    {
        (await _sut.GetAsync(_pat.Id)).Should().Be(new GameReminderSettingsDto(false, true, "08:00"));
        Game(Central(15, 19));
        (await _sut.SendDueAsync(Central(14, 9))).Should().Be(0);
        _push.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheDayBeforeAtTheirTimeOnePushNamesTomorrowsGameThenNothingMoreThatDay()
    {
        var game = Game(Central(15, 19, 30));
        await Set(true, dayBefore: true, time: "08:00");

        (await _sut.SendDueAsync(Central(14, 7, 55))).Should().Be(0);   // not yet
        (await _sut.SendDueAsync(Central(14, 8, 2))).Should().Be(1);
        VerifyPush("Game Tomorrow", "Thursday pickup at 7:30 PM, Main rink.", game.Id);
        (await _sut.SendDueAsync(Central(14, 12))).Should().Be(0);      // once a day
        _push.Invocations.Clear();

        // the day of the game: the day-before reminder has nothing for the 16th
        (await _sut.SendDueAsync(Central(15, 8, 5))).Should().Be(0);
        _push.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheSameDayOnlyGamesNotStartedAndSeveralGamesInOnePush()
    {
        Game(Central(14, 7), name: "Early skate");                 // already over at 9 AM
        var noon = Game(Central(14, 12), name: "Noon pickup");
        Game(Central(14, 21), name: "Late pickup");
        Game(Central(14, 18), name: "Waitlisted game", regStatus: "Waitlisted", side: null);
        Game(Central(14, 17), name: "Cancelled game", status: "Cancelled");
        await Set(true, dayBefore: false, time: "09:00");

        (await _sut.SendDueAsync(Central(14, 9))).Should().Be(1);
        VerifyPush("2 Games Today", "12:00 PM Noon pickup; 9:00 PM Late pickup.", noon.Id);
    }

    [Fact]
    public async Task ALeagueGameNamesTheTeamTheyPlayFor()
    {
        var season = new LeagueSeason { OrganizationId = _org.Id, Name = "Spring 2027", LengthGames = 9, StartDate = new DateOnly(2027, 1, 1) };
        var bolts = new LeagueTeam { Season = season, Name = "Bolts", Color = "#FFD700" };
        var comets = new LeagueTeam { Season = season, Name = "Comets", Color = "#8A2BE2" };
        _context.AddRange(season, bolts, comets);
        var game = Game(Central(15, 14, 15), name: "Bolts vs Comets", side: "White");
        game.LeagueSeasonId = season.Id; game.LeagueTeam1Id = bolts.Id; game.LeagueTeam2Id = comets.Id;
        await _context.SaveChangesAsync();
        await Set(true);

        await _sut.SendDueAsync(Central(14, 8));
        VerifyPush("Game Tomorrow", "Bolts vs Comets at 2:15 PM, Main rink. You're playing for Comets.", game.Id);
    }

    [Fact]
    public async Task TurningItOnAfterTodaysTimeStartsTomorrowInsteadOfAPushRightAway()
    {
        Game(Central(15, 19));
        Game(Central(16, 19), name: "Saturday pickup");
        await Set(true, time: "08:00", at: Central(14, 15));   // 3 PM: 8 AM has passed

        (await _sut.SendDueAsync(Central(14, 15, 5))).Should().Be(0);
        (await _sut.SendDueAsync(Central(15, 8))).Should().Be(1);   // the next morning: Saturday's game
    }

    [Fact]
    public async Task NoPushTokenOrADeletedAccountGetsNothingAndATimeMustBeHHmm()
    {
        Game(Central(15, 19));
        await Set(true);
        _pat.PushToken = null;
        await _context.SaveChangesAsync();
        (await _sut.SendDueAsync(Central(14, 8))).Should().Be(0);

        var act = () => _sut.UpdateAsync(_pat.Id, new UpdateGameReminderRequest(null, null, "8am"), Central(14, 9));
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Time must be HH:mm (24-hour), for example 08:00");
        (await _sut.GetAsync(_pat.Id)).Time.Should().Be("08:00");

        // a field left out keeps its value
        (await _sut.UpdateAsync(_pat.Id, new UpdateGameReminderRequest(null, false, null), Central(14, 9)))
            .Should().Be(new GameReminderSettingsDto(true, false, "08:00"));
    }
}
