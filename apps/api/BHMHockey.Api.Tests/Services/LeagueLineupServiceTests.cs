using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// League lineups and subs. Bolts (Ann captain, Ben alternate, Bea) play Comets
/// (Cal captain, Dee); Novas (Eve captain, Fay) have the bye. Gil is a goalie who is
/// on no team. Every name is invented.
/// </summary>
public class LeagueLineupServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<INotificationService> _push = new();
    private readonly LeagueLineupService _sut;
    private readonly LeagueService _leagues;
    private readonly LeagueScheduleService _schedule;
    private readonly Organization _org;
    private readonly User _commish, _ann, _ben, _bea, _cal, _dee, _eve, _fay, _gil, _outsider;
    private readonly Guid _season, _bolts, _comets, _novas, _game;

    public LeagueLineupServiceTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var admins = new OrganizationAdminService(_context);
        _sut = new LeagueLineupService(_context, admins, _push.Object, NullLogger<LeagueLineupService>.Instance);
        _leagues = new LeagueService(_context, admins, NullLogger<LeagueService>.Instance);
        _schedule = new LeagueScheduleService(_context, admins, _push.Object, Mock.Of<INotificationPersistenceService>(),
            NullLogger<LeagueScheduleService>.Instance);

        _commish = AddUser("Cora", "Commish");
        _ann = AddUser("Ann", "Alpha"); _ben = AddUser("Ben", "Bravo"); _bea = AddUser("Bea", "Bloom");
        _cal = AddUser("Cal", "Charlie"); _dee = AddUser("Dee", "Delta");
        _eve = AddUser("Eve", "Echo"); _fay = AddUser("Fay", "Fox");
        _gil = AddUser("Gil", "Goalie", goalie: true);
        _outsider = AddUser("Olly", "Out");
        _org = new Organization { Name = "Sample League", CreatorId = _commish.Id, Type = OrganizationTypes.League, SeasonLengthGames = 9 };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _commish.Id });
        foreach (var u in new[] { _ann, _ben, _bea, _cal, _dee, _eve, _fay })
            _context.OrganizationSubscriptions.Add(new OrganizationSubscription { OrganizationId = _org.Id, UserId = u.Id });
        _context.SaveChanges();

        var s = _leagues.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest("Spring 2027", new DateOnly(2027, 2, 28), null, false), _commish.Id).Result!;
        _season = s.Id;
        _bolts = Team("Bolts", "#FFD700", _ann, _ben, _bea);
        _comets = Team("Comets", "#8A2BE2", _cal, null, _dee);
        _novas = Team("Novas", "#228B22", _eve, null, _fay);
        _game = _schedule.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(new()
            { new(new DateOnly(2027, 2, 28), "14:15", "Main rink", _bolts, _comets, null) }), _commish.Id).Result![0].EventId;
        _push.Invocations.Clear();
    }

    public void Dispose() => _context.Dispose();

    private User AddUser(string first, string last, bool goalie = false)
    {
        var u = new User
        {
            Email = $"{first}.{last}@x.test".ToLowerInvariant(), FirstName = first, LastName = last,
            PushToken = $"ExponentPushToken[{first}]",
            Positions = goalie ? new Dictionary<string, string> { ["goalie"] = "Bronze" } : new Dictionary<string, string> { ["skater"] = "Bronze" },
        };
        _context.Users.Add(u);
        _context.SaveChanges();
        return u;
    }

    private Guid Team(string name, string color, User captain, User? alternate, params User[] others)
    {
        var s = _leagues.CreateTeamAsync(_season, new CreateLeagueTeamRequest(name, color), _commish.Id).Result!;
        var id = s.Teams.Single(t => t.Name == name).Id;
        foreach (var u in new[] { captain }.Concat(alternate == null ? Array.Empty<User>() : new[] { alternate }).Concat(others))
            _leagues.AddMemberAsync(id, u.Id, _commish.Id).Wait();
        _leagues.SetCaptainAsync(id, captain.Id, _commish.Id).Wait();
        if (alternate != null) _leagues.SetAlternateCaptainAsync(id, alternate.Id, _commish.Id).Wait();
        return id;
    }

    private static SetLeagueLineupRequest Lineup(params (User U, string Pos)[] players) =>
        new(players.Select(p => new LineupPlayerRequest(p.U.Id, p.Pos)).ToList());

    private Task<LeagueLineupDto?> SetBolts(Guid caller, params (User, string)[] players) => _sut.SetLineupAsync(_game, _bolts, Lineup(players), caller);

    // ---------------------------------------------------------------- lineup

    [Fact]
    public async Task ACaptainSetsTheirTeamsLineupAndItIsAnOrdinaryRegistrationOnTheGame()
    {
        var l = (await SetBolts(_ann.Id, (_bea, "Skater"), (_ann, "skater"), (_ben, "Goalie")))!;

        l.Team1.Players.Select(p => (p.FirstName, p.Position, p.Order, p.IsSub)).Should().Equal(
            ("Bea", "Skater", 1, false), ("Ann", "Skater", 2, false), ("Ben", "Goalie", 3, false));
        l.Team1.CanEdit.Should().BeTrue();
        l.Team2.CanEdit.Should().BeFalse();
        l.Bye.Single().Name.Should().Be("Novas");

        // Team1 plays as Black: the game's roster (and an older app) shows two sides
        var regs = await _context.EventRegistrations.AsNoTracking().Where(r => r.EventId == _game).ToListAsync();
        regs.Should().OnlyContain(r => r.Status == "Registered" && r.TeamAssignment == "Black" && r.PaymentStatus == null);
        regs.Single(r => r.UserId == _ben.Id).RegisteredPosition.Should().Be("Goalie");
    }

    [Fact]
    public async Task SettingTheLineupAgainDropsWhoIsLeftOutButKeepsTheSubs()
    {
        await SetBolts(_ann.Id, (_ann, "Skater"), (_bea, "Skater"));
        await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_gil.Id, "Goalie"), _ann.Id);

        var l = (await SetBolts(_ben.Id, (_ann, "Skater")))!;   // the alternate can do it too

        l.Team1.Players.Select(p => (p.FirstName, p.IsSub)).Should().Equal(("Ann", false), ("Gil", true));
    }

    [Fact]
    public async Task OnlyTheTeamsOwnPlayersOnceEachGoInItsLineup()
    {
        foreach (var (players, message) in new[]
                 {
                     (new[] { (_ann, "Skater"), (_cal, "Skater") }, "Only Bolts's players go in its lineup. Add anyone else as a sub"),
                     (new[] { (_ann, "Skater"), (_ann, "Goalie") }, "A player is in the lineup twice"),
                     (new[] { (_ann, "Defense") }, "Position must be Skater or Goalie"),
                 })
        {
            var act = () => SetBolts(_ann.Id, players);
            (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
        }
    }

    [Fact]
    public async Task OnlyTheTeamsCaptainsOrTheCommissionerSetItsLineup()
    {
        await ((Func<Task>)(() => SetBolts(_bea.Id, (_bea, "Skater")))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => SetBolts(_cal.Id, (_bea, "Skater")))).Should().ThrowAsync<UnauthorizedAccessException>();
        (await SetBolts(_commish.Id, (_bea, "Skater")))!.Team1.Players.Should().HaveCount(1);
    }

    [Fact]
    public async Task OnePlayerCanBeTakenOutAndAPickupGameHasNoLineup()
    {
        await SetBolts(_ann.Id, (_ann, "Skater"), (_bea, "Skater"));
        (await _sut.RemovePlayerAsync(_game, _bolts, _bea.Id, _ann.Id))!.Team1.Players.Select(p => p.FirstName).Should().Equal("Ann");
        (await _sut.RemovePlayerAsync(_game, _bolts, _bea.Id, _ann.Id)).Should().BeNull();

        var pickup = new Event { OrganizationId = _org.Id, CreatorId = _commish.Id, EventDate = DateTime.UtcNow.AddDays(2), Name = "Pickup" };
        _context.Events.Add(pickup);
        await _context.SaveChangesAsync();
        (await _sut.GetLineupAsync(pickup.Id, _ann.Id)).Should().BeNull();
        (await _sut.SetLineupAsync(_game, _novas, Lineup((_eve, "Skater")), _eve.Id)).Should().BeNull();   // Novas do not play this game
    }

    [Fact]
    public async Task MembersReadTheLineupAndOutsidersCannot()
    {
        await ((Func<Task>)(() => _sut.GetLineupAsync(_game, _outsider.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        var asFay = (await _sut.GetLineupAsync(_game, _fay.Id))!;
        (asFay.Team1.CanEdit, asFay.Team2.CanEdit, asFay.Team1.CanApproveSubs).Should().Be((false, false, false));
        var asCal = (await _sut.GetLineupAsync(_game, _cal.Id))!;
        (asCal.Team2.CanEdit, asCal.Team1.CanApproveSubs, asCal.Team2.CanApproveSubs).Should().Be((true, true, false));
    }

    // ------------------------------------------------------------ skater subs

    [Fact]
    public async Task ASkaterSubFromTheByeTeamWaitsForTheOtherCaptainWhoIsAskedByPush()
    {
        var l = (await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_fay.Id, "Skater"), _ann.Id))!;

        var pending = l.Team1.PendingSubs.Single();
        (pending.FirstName, pending.FromTeam, pending.RequestedBy.FirstName, pending.Position).Should().Be(("Fay", "Novas", "Ann", "Skater"));
        l.Team1.Players.Should().BeEmpty();
        (await _context.EventRegistrations.CountAsync()).Should().Be(0);
        _push.Verify(p => p.SendPushNotificationAsync("ExponentPushToken[Cal]", "Sub to approve: Bolts vs Comets",
            "Bolts wants Fay Fox as a sub on Sun Feb 28 at 2:15 PM", It.IsAny<object>(), _cal.Id, "league_sub_requested", _org.Id, _game), Times.Once);
        _push.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheOtherCaptainApprovesAndTheSubIsInTheLineupAndTold()
    {
        var subId = (await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_fay.Id, "Skater"), _ann.Id))!.Team1.PendingSubs.Single().Id;
        _push.Invocations.Clear();

        var l = (await _sut.ApproveSubAsync(subId, _cal.Id))!;

        l.Team1.PendingSubs.Should().BeEmpty();
        var fay = l.Team1.Players.Single();
        (fay.FirstName, fay.IsSub, fay.SubFromTeam).Should().Be(("Fay", true, "Novas"));
        (await _context.EventRegistrations.SingleAsync()).TeamAssignment.Should().Be("Black");
        _push.Verify(p => p.SendPushNotificationAsync("ExponentPushToken[Fay]", "You're subbing for Bolts",
            "Bolts vs Comets, Sun Feb 28 at 2:15 PM - Main rink", It.IsAny<object>(), _fay.Id, "league_sub_approved", _org.Id, _game), Times.Once);
        (await _context.LeagueSubRequests.SingleAsync()).DecidedByUserId.Should().Be(_cal.Id);
    }

    [Fact]
    public async Task TheAskingTeamCannotApproveItsOwnSub()
    {
        var subId = (await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_fay.Id, "Skater"), _ann.Id))!.Team1.PendingSubs.Single().Id;
        await ((Func<Task>)(() => _sut.ApproveSubAsync(subId, _ann.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => _sut.ApproveSubAsync(subId, _ben.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => _sut.ApproveSubAsync(subId, _dee.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        (await _sut.ApproveSubAsync(subId, _commish.Id))!.Team1.Players.Should().HaveCount(1);   // the commissioner can
    }

    [Fact]
    public async Task ASubCanBeDeclinedOrWithdrawnAndThenNotDecidedAgain()
    {
        var first = (await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_fay.Id, "Skater"), _ann.Id))!.Team1.PendingSubs.Single().Id;
        (await _sut.DeclineSubAsync(first, _cal.Id))!.Team1.PendingSubs.Should().BeEmpty();
        var act = () => _sut.ApproveSubAsync(first, _cal.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("This sub was already declined");

        var second = (await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_fay.Id, "Skater"), _ann.Id))!.Team1.PendingSubs.Single().Id;
        await ((Func<Task>)(() => _sut.WithdrawSubAsync(second, _cal.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        (await _sut.WithdrawSubAsync(second, _ben.Id))!.Team1.PendingSubs.Should().BeEmpty();
        (await _context.EventRegistrations.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ASkaterSubMustComeFromTheByeTeam()
    {
        foreach (var (who, message) in new[]
                 {
                     (_outsider, "A skater sub must come from the team on the bye (Novas)"),
                     (_dee, "Dee plays for Comets in this game"),
                     (_bea, "Bea is on Bolts: put them in the lineup instead"),
                 })
        {
            var act = () => _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(who.Id, "Skater"), _ann.Id);
            (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
        }
    }

    [Fact]
    public async Task WithNoByeTeamThereIsNoSkaterSub()
    {
        // Novas play the same day
        await _schedule.ScheduleGamesAsync(_season, new ScheduleLeagueGamesRequest(new()
            { new(new DateOnly(2027, 2, 28), "17:00", "Main rink", _novas, _bolts, null) }), _commish.Id);
        var act = () => _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_fay.Id, "Skater"), _ann.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("No team has a bye that day, so there is nobody to sub in");
    }

    [Fact]
    public async Task APlayerIsAskedOnceAndPlaysOnce()
    {
        await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_fay.Id, "Skater"), _ann.Id);
        var again = () => _sut.AddSubAsync(_game, _comets, new AddLeagueSubRequest(_fay.Id, "Skater"), _cal.Id);
        (await again.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Fay has already been asked for this game");

        await _sut.AddSubAsync(_game, _comets, new AddLeagueSubRequest(_gil.Id, "Goalie"), _cal.Id);
        var twice = () => _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_gil.Id, "Goalie"), _ann.Id);
        (await twice.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Gil is already playing in this game");
    }

    // ------------------------------------------------------------ goalie subs

    [Fact]
    public async Task AGoalieSubCanBeAnyGoalieAndGoesStraightInWithoutApproval()
    {
        var l = (await _sut.AddSubAsync(_game, _comets, new AddLeagueSubRequest(_gil.Id, "Goalie"), _cal.Id))!;

        var gil = l.Team2.Players.Single();
        (gil.FirstName, gil.Position, gil.IsSub, gil.SubFromTeam).Should().Be(("Gil", "Goalie", true, (string?)null));
        l.Team2.PendingSubs.Should().BeEmpty();
        (await _context.EventRegistrations.SingleAsync()).TeamAssignment.Should().Be("White");
        _push.Verify(p => p.SendPushNotificationAsync("ExponentPushToken[Gil]", "You're subbing for Comets", It.IsAny<string>(),
            It.IsAny<object>(), _gil.Id, "league_sub_approved", _org.Id, _game), Times.Once);
        _push.Verify(p => p.SendPushNotificationAsync(It.IsAny<string>(), It.Is<string>(t => t.StartsWith("Sub to approve")), It.IsAny<string>(),
            It.IsAny<object>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task AGoalieSubMustBeAGoalie()
    {
        var act = () => _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_outsider.Id, "Goalie"), _ann.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Olly is not a goalie in the app. A goalie sub must have goalie in their profile");
    }

    // ------------------------------------------------------------- closed

    [Fact]
    public async Task ACancelledGameOrAnArchivedSeasonIsClosed()
    {
        await _schedule.CancelGameAsync(_game, _commish.Id);
        var act = () => SetBolts(_ann.Id, (_ann, "Skater"));
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("That game is cancelled");

        await _leagues.ArchiveSeasonAsync(_season, _commish.Id);
        var sub = () => _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_gil.Id, "Goalie"), _ann.Id);
        (await sub.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Spring 2027 is archived and can no longer be changed");
    }

    [Fact]
    public async Task AGameThatIsOverIsClosedAsForPickup()
    {
        var evt = await _context.Events.SingleAsync(e => e.Id == _game);
        evt.EventDate = DateTime.UtcNow.AddHours(-3);
        await _context.SaveChangesAsync();
        foreach (var attempt in new Func<Task>[]
                 {
                     () => SetBolts(_ann.Id, (_ann, "Skater")),
                     () => _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_gil.Id, "Goalie"), _ann.Id),
                 })
            (await attempt.Should().ThrowAsync<InvalidOperationException>()).WithMessage("This game has already been played");
        (await _sut.GetLineupAsync(_game, _ann.Id)).Should().NotBeNull();   // still readable
    }

    // ------------------------------------- the rest of the app sees the lineup

    [Fact]
    public async Task TheLineupGetsTheUsualHourBeforeReminder()
    {
        await SetBolts(_ann.Id, (_ann, "Skater"), (_bea, "Skater"));
        var evt = await _context.Events.SingleAsync(e => e.Id == _game);
        evt.EventDate = DateTime.UtcNow.AddMinutes(30);
        await _context.SaveChangesAsync();
        var push = new Mock<INotificationService>();

        await new EventReminderService(_context, push.Object, NullLogger<EventReminderService>.Instance).SendPlayerRemindersAsync();

        // each player in the lineup, told their league team's name (never "Team Black")
        foreach (var who in new[] { _ann, _bea })
            push.Verify(p => p.SendPushNotificationAsync($"ExponentPushToken[{who.FirstName}]", "Game Starting Soon!",
                It.Is<string>(b => b.StartsWith("Bolts vs Comets starts at ") && b.EndsWith("You're playing for Bolts.")),
                It.IsAny<object>(), who.Id, "game_reminder", _org.Id, _game), Times.Once);
        push.VerifyNoOtherCalls();
    }

    // ------------------------------------------- finding a goalie, league game ids

    [Fact]
    public async Task CaptainsFindAnyGoalieByNameLessThoseAlreadyInTheGame()
    {
        var hal = AddUser("Hal", "Glover", goalie: true);       // no organization at all
        AddUser("Gus", "Glow");                                  // a skater: not a goalie
        var ghost = AddUser("Gia", "Glimmer", goalie: true);
        ghost.IsGhostPlayer = true;
        var gone = AddUser("Guy", "Glade", goalie: true);
        gone.IsActive = false;
        await _context.SaveChangesAsync();

        (await _sut.SearchGoaliesAsync(_game, "gl", _ann.Id))!.Select(p => p.FirstName).Should().Equal("Hal");
        (await _sut.SearchGoaliesAsync(_game, "gil go", _cal.Id))!.Select(p => p.FirstName).Should().Equal("Gil");
        (await _sut.SearchGoaliesAsync(_game, "g", _ann.Id)).Should().BeEmpty();     // two letters or more

        // once Gil is in the game he is not offered again
        await _sut.AddSubAsync(_game, _bolts, new AddLeagueSubRequest(_gil.Id, "Goalie"), _ann.Id);
        (await _sut.SearchGoaliesAsync(_game, "goalie", _commish.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyTheGamesCaptainsOrTheCommissionerSearchForGoalies()
    {
        foreach (var who in new[] { _bea, _eve, _outsider })   // a player, the bye team's captain, an outsider
            await ((Func<Task>)(() => _sut.SearchGoaliesAsync(_game, "gil", who.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        (await _sut.SearchGoaliesAsync(Guid.NewGuid(), "gil", _ann.Id)).Should().BeNull();
    }

    [Fact]
    public async Task MembersGetTheirLeaguesGamesWithTheTeamTheyPlayForAndNoPickupGames()
    {
        var pickup = new Event { OrganizationId = _org.Id, CreatorId = _commish.Id, EventDate = DateTime.UtcNow.AddDays(2), Name = "Pickup" };
        _context.Events.Add(pickup);
        await _context.SaveChangesAsync();
        await SetBolts(_ann.Id, (_bea, "Skater"));
        await _sut.AddSubAsync(_game, _comets, new AddLeagueSubRequest(_gil.Id, "Goalie"), _cal.Id);

        var asBea = (await _schedule.GetMyLeagueGamesAsync(_bea.Id)).Single();
        (asBea.EventId, asBea.Team1.Name, asBea.Team2.Name, asBea.MyTeam!.Name).Should().Be((_game, "Bolts", "Comets", "Bolts"));
        (await _schedule.GetMyLeagueGamesAsync(_fay.Id)).Single().MyTeam.Should().BeNull();        // a member not playing
        (await _schedule.GetMyLeagueGamesAsync(_commish.Id)).Single().EventId.Should().Be(_game);  // an admin, not subscribed
        (await _schedule.GetMyLeagueGamesAsync(_gil.Id)).Should().BeEmpty();                      // a sub from outside the league
        (await _schedule.GetMyLeagueGamesAsync(_outsider.Id)).Should().BeEmpty();
    }
}
