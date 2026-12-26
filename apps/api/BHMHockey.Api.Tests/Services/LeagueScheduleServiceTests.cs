using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// A league season's schedule, and that a league game takes no sign-ups and none of
/// pickup's roster tools or reminder jobs. Every name is invented.
/// </summary>
public class LeagueScheduleServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<INotificationService> _push = new();
    private readonly Mock<INotificationPersistenceService> _center = new();
    private readonly LeagueScheduleService _sut;
    private readonly LeagueService _leagues;
    private readonly Organization _org;
    private readonly User _commish, _ann, _cal, _eve, _outsider;
    private readonly Guid _season, _bolts, _comets, _novas;

    public LeagueScheduleServiceTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var admins = new OrganizationAdminService(_context);
        _sut = new LeagueScheduleService(_context, admins, _push.Object, _center.Object, NullLogger<LeagueScheduleService>.Instance);
        _leagues = new LeagueService(_context, admins, NullLogger<LeagueService>.Instance);

        _commish = AddUser("Cora", "Commish");
        _ann = AddUser("Ann", "Alpha");
        _cal = AddUser("Cal", "Charlie");
        _eve = AddUser("Eve", "Echo");
        _outsider = AddUser("Olly", "Out");
        _org = new Organization { Name = "Sample League", CreatorId = _commish.Id, Type = OrganizationTypes.League, SeasonLengthGames = 9 };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _commish.Id });
        foreach (var u in new[] { _ann, _cal, _eve })
            _context.OrganizationSubscriptions.Add(new OrganizationSubscription { OrganizationId = _org.Id, UserId = u.Id });
        _context.SaveChanges();

        var s = _leagues.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest("Spring 2027", new DateOnly(2027, 2, 28), null, false), _commish.Id).Result!;
        _leagues.CreateTeamAsync(s.Id, new CreateLeagueTeamRequest("Bolts", "#FFD700"), _commish.Id).Wait();
        _leagues.CreateTeamAsync(s.Id, new CreateLeagueTeamRequest("Comets", "#8A2BE2"), _commish.Id).Wait();
        s = _leagues.CreateTeamAsync(s.Id, new CreateLeagueTeamRequest("Novas", "#228B22"), _commish.Id).Result!;
        _season = s.Id;
        _bolts = s.Teams.Single(t => t.Name == "Bolts").Id;
        _comets = s.Teams.Single(t => t.Name == "Comets").Id;
        _novas = s.Teams.Single(t => t.Name == "Novas").Id;
        _leagues.AddMemberAsync(_bolts, _ann.Id, _commish.Id).Wait();
        _leagues.AddMemberAsync(_comets, _cal.Id, _commish.Id).Wait();
        _leagues.AddMemberAsync(_novas, _eve.Id, _commish.Id).Wait();
    }

    public void Dispose() => _context.Dispose();

    private User AddUser(string first, string last)
    {
        var u = new User { Email = $"{first}.{last}@x.test".ToLowerInvariant(), FirstName = first, LastName = last, PushToken = $"ExponentPushToken[{first}]" };
        _context.Users.Add(u);
        _context.SaveChanges();
        return u;
    }

    private ScheduleLeagueGameRequest Game(DateOnly date, string time, Guid a, Guid b, string rink = "Main rink") =>
        new(date, time, rink, a, b, null);

    /// <summary>Three Sundays, one game each, the third team on a bye; the second Sunday is after the clocks change.</summary>
    private Task<List<LeagueGameDto>?> ThreeWeeks() => _sut.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(new()
    {
        Game(new DateOnly(2027, 2, 28), "14:15", _bolts, _comets),
        Game(new DateOnly(2027, 3, 21), "13:00", _comets, _novas),
        Game(new DateOnly(2027, 3, 7), "18:45", _novas, _bolts),   // out of order on purpose
    }), _commish.Id);

    // ---------------------------------------------------------------- batch

    [Fact]
    public async Task AWholeSeasonGoesInAtOnceInDateOrderWithEachDaysByeTeam()
    {
        var games = (await ThreeWeeks())!;

        games.Select(g => (g.GameNumber, g.LocalDate, g.LocalTime, g.Team1.Name, g.Team2.Name, g.Bye.Single().Name)).Should().Equal(
            (1, new DateOnly(2027, 2, 28), "14:15", "Bolts", "Comets", "Novas"),
            (2, new DateOnly(2027, 3, 7), "18:45", "Novas", "Bolts", "Comets"),
            (3, new DateOnly(2027, 3, 21), "13:00", "Comets", "Novas", "Bolts"));
        // Central time to UTC on both sides of the change to daylight time (2027-03-14)
        games[0].StartsAt.Should().Be(new DateTime(2027, 2, 28, 20, 15, 0, DateTimeKind.Utc));
        games[2].StartsAt.Should().Be(new DateTime(2027, 3, 21, 18, 0, 0, DateTimeKind.Utc));
        games.Should().OnlyContain(g => g.Rink == "Main rink" && g.DurationMinutes == 60 && g.Status == "Published");
    }

    [Fact]
    public async Task ALeagueGameIsAFreePublishedMembersOnlyGameNamedForItsTeams()
    {
        await ThreeWeeks();
        var evt = await _context.Events.AsNoTracking().OrderBy(e => e.EventDate).FirstAsync();

        (evt.Name, evt.OrganizationId, evt.LeagueSeasonId, evt.LeagueTeam1Id, evt.LeagueTeam2Id)
            .Should().Be(("Bolts vs Comets", (Guid?)_org.Id, (Guid?)_season, (Guid?)_bolts, (Guid?)_comets));
        (evt.Cost, evt.Status, evt.Visibility, evt.IsRosterPublished, evt.Venue, evt.CreatorId)
            .Should().Be((0m, "Published", "OrganizationMembers", true, "Main rink", _commish.Id));
    }

    [Fact]
    public async Task PostingSeveralGamesSendsMembersOneNoticeThatOpensTheFirstGame()
    {
        var games = (await ThreeWeeks())!;

        _push.Verify(p => p.NotifyOrganizationSubscribersAsync(_org.Id, "Spring 2027 schedule posted",
            "Sample League posted 3 games, starting Feb 28", It.IsAny<object>(), "league_schedule", games[0].EventId), Times.Once);
        _push.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OneGameAddedLaterSendsOneNewGameNotice()
    {
        await ThreeWeeks();
        _push.Invocations.Clear();

        var games = (await _sut.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(new()
            { Game(new DateOnly(2027, 4, 4), "15:30", _bolts, _novas, "Practice rink") }), _commish.Id))!;

        var added = games.Single(g => g.LocalDate == new DateOnly(2027, 4, 4));
        added.GameNumber.Should().Be(4);
        _push.Verify(p => p.NotifyOrganizationSubscribersAsync(_org.Id, "New Game: Bolts vs Novas",
            "Sample League added a Spring 2027 game on Apr 4 at 3:30 PM - Practice rink", It.IsAny<object>(), "league_schedule", added.EventId), Times.Once);
    }

    [Fact]
    public async Task AFailedNoticeDoesNotUndoTheSchedule()
    {
        _push.Setup(p => p.NotifyOrganizationSubscribersAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<object>(), It.IsAny<string>(), It.IsAny<Guid?>())).ThrowsAsync(new HttpRequestException("down"));
        (await ThreeWeeks())!.Should().HaveCount(3);
    }

    [Fact]
    public async Task TheLengthFallsBackToTheOrganizationsDefault()
    {
        _org.DefaultDurationMinutes = 75;
        await _context.SaveChangesAsync();
        (await ThreeWeeks())!.Should().OnlyContain(g => g.DurationMinutes == 75);
    }

    [Theory]
    [InlineData("2:15 pm", "Main rink", "The time must be like 14:15")]
    [InlineData("25:00", "Main rink", "The time must be like 14:15")]
    [InlineData("14:15", " ", "A game needs a rink")]
    public async Task ABadFieldIsRefusedNamingIt(string time, string rink, string message)
    {
        var act = () => _sut.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(new()
            { Game(new DateOnly(2027, 2, 28), time, _bolts, _comets, rink) }), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
        (await _context.Events.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task InABatchTheRefusalNamesTheGameAndNothingIsSaved()
    {
        var act = () => _sut.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(new()
        {
            Game(new DateOnly(2027, 2, 28), "14:15", _bolts, _comets),
            Game(new DateOnly(2027, 3, 7), "14:15", _novas, _novas),
        }), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Game 2: a team cannot play itself");
        (await _context.Events.CountAsync()).Should().Be(0);
        _push.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OtherRefusals()
    {
        var otherTeam = Guid.NewGuid();
        foreach (var (games, message) in new (List<ScheduleLeagueGameRequest>?, string)[]
                 {
                     (null, "Send at least one game"),
                     (new(), "Send at least one game"),
                     (Enumerable.Range(0, 101).Select(i => Game(new DateOnly(2027, 3, 1).AddDays(i), "14:15", _bolts, _comets)).ToList(),
                         "At most 100 games at a time"),
                     (new() { Game(new DateOnly(2027, 2, 28), "14:15", _bolts, otherTeam) }, "Both teams must be teams of Spring 2027"),
                     (new() { Game(new DateOnly(2027, 2, 28), "14:15", _bolts, _comets), Game(new DateOnly(2027, 2, 28), "14:15", _novas, _bolts, "main RINK") },
                         "Two games are at Main rink at the same time"),
                 })
        {
            var act = () => _sut.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(games), _commish.Id);
            (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
        }
    }

    [Fact]
    public async Task OnlyTheCommissionerSchedulesMembersReadAndAnArchivedSeasonIsClosed()
    {
        var three = (await ThreeWeeks())!;
        await ((Func<Task>)(() => _sut.ScheduleGamesAsync(_season, new(new() { Game(new DateOnly(2027, 4, 4), "14:00", _bolts, _comets) }), _ann.Id)))
            .Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => _sut.GetGamesAsync(_season, _outsider.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        (await _sut.GetGamesAsync(_season, _ann.Id))!.Should().HaveCount(3);
        (await _sut.GetGamesAsync(Guid.NewGuid(), _ann.Id)).Should().BeNull();

        foreach (var g in three) await _sut.CancelGameAsync(g.EventId, _commish.Id);   // a season ends only with no games left
        await _leagues.ArchiveSeasonAsync(_season, _commish.Id);
        var act = () => _sut.ScheduleGamesAsync(_season, new(new() { Game(new DateOnly(2027, 4, 4), "14:00", _bolts, _comets) }), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Spring 2027 is archived and can no longer be changed");
    }

    [Fact]
    public async Task ASeasonEndsOnlyOnceEveryGameIsPlayedOrCancelledOneAtATime()
    {
        var games = (await ThreeWeeks())!;
        var archive = () => _leagues.ArchiveSeasonAsync(_season, _commish.Id);
        var next = () => _leagues.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest("Fall 2027", new DateOnly(2027, 9, 12), null, true), _commish.Id);

        // neither way of ending the season works while games are left
        (await archive.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Spring 2027 still has 3 games to play. Cancel each remaining game on the schedule before ending the season");
        (await next.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Spring 2027 still has 3 games to play. Cancel each remaining game on the schedule before ending the season");
        (await _context.LeagueSeasons.SingleAsync(x => x.Id == _season)).Status.Should().Be("Current");
        (await _context.Events.CountAsync(e => e.LeagueSeasonId == _season && e.Status == "Cancelled")).Should().Be(0);

        await _sut.CancelGameAsync(games[0].EventId, _commish.Id);
        await _sut.CancelGameAsync(games[1].EventId, _commish.Id);
        (await archive.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Spring 2027 still has 1 game to play*");

        // a game that has been played counts as done
        var last = await _context.Events.SingleAsync(e => e.Id == games[2].EventId);
        last.EventDate = DateTime.UtcNow.AddDays(-1);
        await _context.SaveChangesAsync();
        (await next())!.Name.Should().Be("Fall 2027");
        (await _context.LeagueSeasons.SingleAsync(x => x.Id == _season)).Status.Should().Be("Archived");
    }

    // ------------------------------------------------------- move, cancel

    [Fact]
    public async Task AGameCanBeMovedAndOnlyWhatIsSentChanges()
    {
        var first = (await ThreeWeeks())![0];
        var games = (await _sut.UpdateGameAsync(first.EventId, new UpdateLeagueGameRequest(new DateOnly(2027, 4, 11), null, null, null, _novas, null), _commish.Id))!;

        var moved = games.Single(g => g.EventId == first.EventId);
        (moved.LocalDate, moved.LocalTime, moved.Rink, moved.Team1.Name, moved.Team2.Name, moved.GameNumber)
            .Should().Be((new DateOnly(2027, 4, 11), "14:15", "Main rink", "Bolts", "Novas", 3));
        (await _context.Events.FindAsync(first.EventId))!.Name.Should().Be("Bolts vs Novas");
    }

    [Fact]
    public async Task ACancelledGameTellsBothTeamsAndLeavesTheCount()
    {
        var first = (await ThreeWeeks())![0];

        var games = (await _sut.CancelGameAsync(first.EventId, _commish.Id))!;

        var cancelled = games.Single(g => g.EventId == first.EventId);
        (cancelled.Status, cancelled.GameNumber).Should().Be(("Cancelled", 0));
        games.Where(g => g.Status != "Cancelled").Select(g => g.GameNumber).Should().Equal(1, 2);
        _push.Verify(p => p.SendBatchPushNotificationsAsync(
            It.Is<List<string>>(t => t.Count == 2 && t.Contains("ExponentPushToken[Ann]") && t.Contains("ExponentPushToken[Cal]")),
            "Game cancelled: Bolts vs Comets", "The Spring 2027 game on Feb 28 at 2:15 PM is cancelled", It.IsAny<object>()), Times.Once);
        _center.Verify(c => c.CreateBatchAsync(It.Is<IEnumerable<Guid>>(ids => ids.Count() == 2), "league_game_cancelled",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, string>>(), _org.Id, first.EventId), Times.Once);

        // cancelling again tells nobody again; a cancelled game cannot be moved
        _push.Invocations.Clear();
        await _sut.CancelGameAsync(first.EventId, _commish.Id);
        _push.VerifyNoOtherCalls();
        var act = () => _sut.UpdateGameAsync(first.EventId, new UpdateLeagueGameRequest(null, "15:00", null, null, null, null), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("That game is cancelled");
    }

    [Fact]
    public async Task APickupGameIsNotALeagueGame()
    {
        var pickup = new Event { OrganizationId = _org.Id, CreatorId = _commish.Id, EventDate = DateTime.UtcNow.AddDays(3), Name = "Pickup" };
        _context.Events.Add(pickup);
        await _context.SaveChangesAsync();
        (await _sut.UpdateGameAsync(pickup.Id, new UpdateLeagueGameRequest(null, "15:00", null, null, null, null), _commish.Id)).Should().BeNull();
        (await _sut.CancelGameAsync(pickup.Id, _commish.Id)).Should().BeNull();
    }

    [Fact]
    public async Task AScheduledTeamCannotBeRemoved()
    {
        await _leagues.RemoveMemberAsync(_novas, _eve.Id, _commish.Id);
        await ThreeWeeks();
        var act = () => _leagues.DeleteTeamAsync(_novas, _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Novas is on the schedule. Move or cancel its games first");
    }

    // ------------------------------------------- no sign-ups, no pickup tools

    private EventService Events() => new(_context, _push.Object, new OrganizationAdminService(_context),
        new WaitlistService(_context, _push.Object, Mock.Of<ILogger<WaitlistService>>()),
        new OrganizationWaiverService(_context, new OrganizationAdminService(_context), Mock.Of<ILogger<OrganizationWaiverService>>()),
        Mock.Of<ILogger<EventService>>());

    [Fact]
    public async Task NobodySignsUpForALeagueGameInAnyAppVersion()
    {
        var game = (await ThreeWeeks())![0].EventId;

        foreach (var position in new[] { "Skater", "Goalie", null })
        {
            var act = () => Events().RegisterAsync(game, _ann.Id, position);
            (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("This is a league game. Your team's captain sets the lineup.");
        }
        (await _context.EventRegistrations.CountAsync()).Should().Be(0);

        // someone who cannot see the game still reads "Event not found", as for any game
        var hidden = () => Events().RegisterAsync(game, _outsider.Id, "Skater");
        (await hidden.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Event not found");
    }

    [Fact]
    public async Task ThePickupRosterToolsAreRefusedOnALeagueGame()
    {
        var game = (await ThreeWeeks())![0].EventId;
        var events = Events();
        const string message = "This is a league game. Its lineups are set by the team captains in the league screens.";

        foreach (var attempt in new Func<Task>[]
                 {
                     () => events.AddUserToWaitlistAsync(game, _ann.Id, _commish.Id, "Skater"),
                     () => events.CreateGhostPlayerAsync(game, _commish.Id, "Gus", "Guest", "Skater", null),
                     () => events.UpdateTeamAssignmentAsync(game, Guid.NewGuid(), "White", _commish.Id),
                     () => events.UpdateRosterOrderAsync(game, new List<RosterOrderItem>(), _commish.Id, null),
                 })
            (await attempt.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);

        (await events.MoveToRosterAsync(game, Guid.NewGuid(), _commish.Id)).Should().Be(new MoveResultDto(false, message, null));
        (await events.MoveToWaitlistAsync(game, Guid.NewGuid(), _commish.Id)).Should().Be(new MoveResultDto(false, message, null));
    }

    [Fact]
    public async Task NoReminderJobMessagesAnyoneAboutALeagueGame()
    {
        // a game in 30 minutes, nobody in it, members with notifications on: a pickup
        // game like this would get "spots available" and publish reminders
        await _sut.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(new() { Game(new DateOnly(2027, 2, 28), "14:15", _bolts, _comets) }), _commish.Id);
        var evt = await _context.Events.SingleAsync();
        evt.EventDate = DateTime.UtcNow.AddMinutes(30);
        await _context.SaveChangesAsync();

        var push = new Mock<INotificationService>(MockBehavior.Strict);
        await new EventReminderService(_context, push.Object, NullLogger<EventReminderService>.Instance).SendPlayerRemindersAsync();
        await new EventReminderService(_context, push.Object, NullLogger<EventReminderService>.Instance).SendOrganizerPaymentRemindersAsync();
        await new NotFullGameReminderService(_context, push.Object, NullLogger<NotFullGameReminderService>.Instance).SendNotFullRemindersAsync();
        await new RosterPublishService(_context, push.Object, NullLogger<RosterPublishService>.Instance).SendOrganizerPublishRemindersAsync();
        await new RosterPublishService(_context, push.Object, NullLogger<RosterPublishService>.Instance).ProcessAutoPublishAsync();
        await new WaitlistService(_context, push.Object, NullLogger<WaitlistService>.Instance).ProcessExpiredPaymentDeadlinesAsync();
    }
}
