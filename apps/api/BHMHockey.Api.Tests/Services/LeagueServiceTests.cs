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
/// Organization types and settings, league seasons, teams, captains and season
/// payments. Every name is invented.
/// </summary>
public class LeagueServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly LeagueService _sut;
    private readonly Organization _org;
    private readonly User _commish, _ann, _ben, _cal, _dee, _outsider, _ghost;
    private static readonly DateOnly Opening = new(2027, 2, 28);

    public LeagueServiceTests() : this(NewInMemoryContext()) { }

    /// <summary>Also used to run the same tests on PostgreSQL (a one-off check, not in CI).</summary>
    protected LeagueServiceTests(AppDbContext context)
    {
        _context = context;
        _sut = new LeagueService(_context, new OrganizationAdminService(_context), NullLogger<LeagueService>.Instance);

        _commish = AddUser("Cora", "Commish");
        _ann = AddUser("Ann", "Alpha");
        _ben = AddUser("Ben", "Bravo");
        _cal = AddUser("Cal", "Charlie");
        _dee = AddUser("Dee", "Delta");
        _outsider = AddUser("Olly", "Out");
        _ghost = AddUser("Gus", "Guest", ghost: true);
        _org = new Organization { Name = "Sample League", CreatorId = _commish.Id };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _commish.Id });
        foreach (var u in new[] { _ann, _ben, _cal, _dee, _ghost })
            _context.OrganizationSubscriptions.Add(new OrganizationSubscription { OrganizationId = _org.Id, UserId = u.Id });
        _context.SaveChanges();
    }

    private static AppDbContext NewInMemoryContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    public void Dispose() => _context.Dispose();

    private User AddUser(string first, string last, bool ghost = false)
    {
        var u = new User { Email = $"{first}.{last}.{Guid.NewGuid():N}@x.test".ToLowerInvariant(), FirstName = first, LastName = last, IsGhostPlayer = ghost };
        _context.Users.Add(u);
        _context.SaveChanges();
        return u;
    }

    private async Task MakeLeague(int? games = 9) =>
        await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest("League", games, null, null, null, null), _commish.Id);

    private async Task<LeagueSeasonDto> FirstSeason(string name = "Spring 2027") =>
        (await _sut.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest(name, Opening, null, false), _commish.Id))!;

    private async Task<LeagueSeasonDto> AddTeam(Guid seasonId, string name, string color = "#1E90FF") =>
        (await _sut.CreateTeamAsync(seasonId, new CreateLeagueTeamRequest(name, color), _commish.Id))!;

    private static LeagueTeamDto Team(LeagueSeasonDto s, string name) => s.Teams.Single(t => t.Name == name);

    /// <summary>A season with two teams: Bolts (Ann captain, Ben alternate) and Comets (Cal, Dee).</summary>
    private async Task<(LeagueSeasonDto Season, Guid Bolts, Guid Comets)> SeasonWithTeams()
    {
        await MakeLeague();
        var s = await FirstSeason();
        s = await AddTeam(s.Id, "Bolts", "#FFD700");
        s = await AddTeam(s.Id, "Comets", "#8A2BE2");
        var bolts = Team(s, "Bolts").Id;
        var comets = Team(s, "Comets").Id;
        await _sut.AddMemberAsync(bolts, _ann.Id, _commish.Id);
        await _sut.AddMemberAsync(bolts, _ben.Id, _commish.Id);
        await _sut.AddMemberAsync(comets, _cal.Id, _commish.Id);
        await _sut.AddMemberAsync(comets, _dee.Id, _commish.Id);
        await _sut.SetCaptainAsync(bolts, _ann.Id, _commish.Id);
        s = (await _sut.SetAlternateCaptainAsync(bolts, _ben.Id, _commish.Id))!;
        return (s, bolts, comets);
    }

    private Task<LeagueSeasonDto?> NextSeason(bool confirm = true, string name = "Fall 2027") =>
        _sut.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest(name, new DateOnly(2027, 9, 12), null, confirm), _commish.Id);

    // ------------------------------------------------------------- settings

    [Fact]
    public async Task EveryOrganizationStartsAsPickupWithRollOverOnAndRosterPositionsOff()
    {
        var s = (await _sut.GetSettingsAsync(_org.Id))!;
        s.Should().Be(new OrganizationSettingsDto(_org.Id, "Pickup", null, true, true, true, false));
    }

    [Fact]
    public async Task TheCommissionerSetsTheTypeAndSettingsAndOnlyWhatIsSentChanges()
    {
        await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest("league", 9, false, null, null, true), _commish.Id);
        var s = (await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest(null, null, null, false, null, null), _commish.Id))!;

        s.Should().Be(new OrganizationSettingsDto(_org.Id, "League", 9, false, false, true, true));
        (await _context.Organizations.AsNoTracking().SingleAsync(o => o.Id == _org.Id)).Type.Should().Be("League");
    }

    [Theory]
    [InlineData("Tournament", null, "Type must be Pickup, Skills or League")]
    [InlineData(null, 0, "A season is 1 to 52 games")]
    [InlineData(null, 53, "A season is 1 to 52 games")]
    public async Task BadSettingsAreRefused(string? type, int? games, string message)
    {
        var act = () => _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest(type, games, null, null, null, null), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
    }

    [Fact]
    public async Task OnlyTheCommissionerChangesSettings()
    {
        var act = () => _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest("League", null, null, null, null, null), _ann.Id);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
        (await _sut.GetSettingsAsync(_org.Id))!.Type.Should().Be("Pickup");
    }

    [Fact]
    public async Task SkillsIsALabelAndAPickupOrSkillsOrganizationCanChangeType()
    {
        (await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest("Skills", null, null, null, null, null), _commish.Id))!
            .Type.Should().Be("Skills");
        (await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest("Pickup", null, null, null, null, null), _commish.Id))!
            .Type.Should().Be("Pickup");
    }

    [Fact]
    public async Task ALeagueWithSeasonsStaysALeague()
    {
        await MakeLeague();
        await FirstSeason();
        var act = () => _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest("Pickup", null, null, null, null, null), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("This league has seasons, so it stays a league");
    }

    [Fact]
    public async Task AnUnknownOrDeactivatedOrganizationHasNoSettings()
    {
        (await _sut.GetSettingsAsync(Guid.NewGuid())).Should().BeNull();
        _org.IsActive = false;
        await _context.SaveChangesAsync();
        (await _sut.GetSettingsAsync(_org.Id)).Should().BeNull();
    }

    // -------------------------------------------------------------- seasons

    [Fact]
    public async Task OnlyALeagueHasSeasons()
    {
        var act = () => _sut.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest(null, Opening, 9, false), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Only a league organization has seasons. Set its type to League first");
    }

    [Fact]
    public async Task ASeasonTakesTheOrganizationsLengthUnlessItSaysOtherwise()
    {
        await MakeLeague(games: 9);
        var s = await FirstSeason();
        (s.Name, s.StartDate, s.LengthGames, s.Status, s.CanManage).Should().Be(("Spring 2027", Opening, 9, "Current", true));

        var other = (await _sut.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest(null, new DateOnly(2027, 9, 12), 12, true), _commish.Id))!;
        (other.LengthGames, other.Name).Should().Be((12, "Season 2"));
    }

    [Fact]
    public async Task WithNoLengthAnywhereTheSeasonIsRefused()
    {
        await MakeLeague(games: null);
        var act = () => _sut.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest(null, Opening, null, false), _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Set the number of games in a season (in the organization's settings, or for this season)");
    }

    [Fact]
    public async Task ANewSeasonMustConfirmEndingTheCurrentOne()
    {
        await MakeLeague();
        await FirstSeason();

        var act = () => NextSeason(confirm: false);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(
            "Spring 2027 is the current season. Adding a new season ends it and archives it: confirm with endCurrentSeason");
        (await _context.LeagueSeasons.CountAsync(x => x.OrganizationId == _org.Id)).Should().Be(1);
    }

    [Fact]
    public async Task ANewSeasonArchivesTheCurrentOneAndThereIsOneCurrentSeason()
    {
        await MakeLeague();
        var first = await FirstSeason();
        var next = (await NextSeason())!;

        var seasons = (await _sut.GetSeasonsAsync(_org.Id, _commish.Id))!;
        seasons.Select(s => (s.Name, s.Status)).Should().Equal(("Fall 2027", "Current"), ("Spring 2027", "Archived"));
        seasons[1].ArchivedAt.Should().NotBeNull();
        (await _sut.GetCurrentSeasonAsync(_org.Id, _ann.Id))!.Id.Should().Be(next.Id);
        (await _sut.GetSeasonAsync(first.Id, _commish.Id))!.Status.Should().Be("Archived");
    }

    [Fact]
    public async Task PastSeasonsAreForTheCommissionerAndTheCaptainsOnly()
    {
        var (first, _, _) = await SeasonWithTeams();   // Ann captains Bolts, Ben is the alternate; Cal and Dee play for Comets
        var next = (await NextSeason())!;               // captains roll over
        var newBolts = Team(next, "Bolts").Id;
        var newComets = Team(next, "Comets").Id;
        await _sut.SetAlternateCaptainAsync(newBolts, null, _commish.Id);
        await _sut.SetCaptainAsync(newBolts, null, _commish.Id);   // Ann and Ben now lead nothing
        await _sut.SetCaptainAsync(newComets, _cal.Id, _commish.Id);
        var schedule = new LeagueScheduleService(_context, new OrganizationAdminService(_context), Mock.Of<INotificationService>(),
            Mock.Of<INotificationPersistenceService>(), NullLogger<LeagueScheduleService>.Instance);

        // the commissioner; a captain now (Cal); captains of that season (Ann, Ben)
        foreach (var who in new[] { _commish, _cal, _ann, _ben })
        {
            (await _sut.GetSeasonsAsync(_org.Id, who.Id))!.Should().HaveCount(2, who.FirstName);
            (await _sut.GetSeasonAsync(first.Id, who.Id))!.Status.Should().Be("Archived");
            (await schedule.GetGamesAsync(first.Id, who.Id)).Should().NotBeNull();
        }

        // a player: the current season only
        (await _sut.GetSeasonsAsync(_org.Id, _dee.Id))!.Select(x => x.Status).Should().Equal("Current");
        (await _sut.GetSeasonAsync(next.Id, _dee.Id)).Should().NotBeNull();
        (await ((Func<Task>)(() => _sut.GetSeasonAsync(first.Id, _dee.Id))).Should().ThrowAsync<UnauthorizedAccessException>())
            .WithMessage(LeagueAccess.PastSeasonMessage);
        await ((Func<Task>)(() => schedule.GetGamesAsync(first.Id, _dee.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task AnArchivedSeasonCannotBeChanged()
    {
        var (s, bolts, _) = await SeasonWithTeams();
        await _sut.ArchiveSeasonAsync(s.Id, _commish.Id);

        var attempts = new Func<Task>[]
        {
            () => _sut.UpdateSeasonAsync(s.Id, new UpdateLeagueSeasonRequest("X", null, null), _commish.Id),
            () => _sut.CreateTeamAsync(s.Id, new CreateLeagueTeamRequest("Novas", "#000000"), _commish.Id),
            () => _sut.UpdateTeamAsync(bolts, new UpdateLeagueTeamRequest("X", null), _commish.Id),
            () => _sut.AddMemberAsync(bolts, _dee.Id, _commish.Id),
            () => _sut.RemoveMemberAsync(bolts, _ann.Id, _commish.Id),
            () => _sut.SetCaptainAsync(bolts, _ben.Id, _commish.Id),
            () => _sut.SetAlternateCaptainAsync(bolts, null, _commish.Id),
            () => _sut.SetSeasonPaymentAsync(bolts, _ann.Id, true, _commish.Id),
        };
        foreach (var attempt in attempts)
            (await attempt.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Spring 2027 is archived and can no longer be changed");
    }

    [Fact]
    public async Task TheSeasonCanBeRenamedMovedOrResizedWhileCurrent()
    {
        await MakeLeague();
        var s = await FirstSeason();
        var changed = (await _sut.UpdateSeasonAsync(s.Id, new UpdateLeagueSeasonRequest("Winter 2027", new DateOnly(2027, 3, 7), 10), _commish.Id))!;
        (changed.Name, changed.StartDate, changed.LengthGames).Should().Be(("Winter 2027", new DateOnly(2027, 3, 7), 10));
    }

    [Fact]
    public async Task SeasonsAreForMembersAndChangesForTheCommissioner()
    {
        await MakeLeague();
        var s = await FirstSeason();

        await ((Func<Task>)(() => _sut.GetSeasonsAsync(_org.Id, _outsider.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => _sut.GetSeasonAsync(s.Id, _outsider.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => NextSeasonAs(_ann.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => _sut.CreateTeamAsync(s.Id, new CreateLeagueTeamRequest("Novas", "#000000"), _ann.Id)))
            .Should().ThrowAsync<UnauthorizedAccessException>();
        (await _sut.GetSeasonAsync(s.Id, _ann.Id))!.CanManage.Should().BeFalse();
    }

    private Task<LeagueSeasonDto?> NextSeasonAs(Guid caller) =>
        _sut.CreateSeasonAsync(_org.Id, new CreateLeagueSeasonRequest(null, Opening, 9, true), caller);

    [Fact]
    public async Task NoCurrentSeasonIsNullNotAnError()
    {
        await MakeLeague();
        (await _sut.GetCurrentSeasonAsync(_org.Id, _ann.Id)).Should().BeNull();
        (await _sut.GetSeasonsAsync(_org.Id, _ann.Id))!.Should().BeEmpty();
    }

    // ----------------------------------------------------------------- teams

    [Fact]
    public async Task ATeamHasANameAndAHexColor()
    {
        await MakeLeague();
        var s = await FirstSeason();
        s = await AddTeam(s.Id, "  Bolts ", "#ffd700");
        Team(s, "Bolts").Color.Should().Be("#FFD700");

        foreach (var (name, color, message) in new[]
                 {
                     ("Comets", "purple", "A team color is a hex color like #1E90FF"),
                     ("Comets", "", "A team needs a color"),
                     ("", "#000000", "A team needs a name"),
                     ("bolts", "#000000", "There is already a team called bolts this season"),
                     (new string('x', 51), "#000000", "A team name is at most 50 characters"),
                 })
        {
            var act = () => _sut.CreateTeamAsync(s.Id, new CreateLeagueTeamRequest(name, color), _commish.Id);
            (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
        }
    }

    [Fact]
    public async Task ATeamWithPlayersCannotBeRemoved()
    {
        var (s, bolts, _) = await SeasonWithTeams();
        var act = () => _sut.DeleteTeamAsync(bolts, _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Bolts still has players. Remove them first");

        s = await AddTeam(s.Id, "Novas");
        s = (await _sut.DeleteTeamAsync(Team(s, "Novas").Id, _commish.Id))!;
        s.Teams.Select(t => t.Name).Should().Equal("Bolts", "Comets");
    }

    [Fact]
    public async Task APlayerIsOnOneTeamPerSeason()
    {
        var (_, bolts, comets) = await SeasonWithTeams();

        var act = () => _sut.AddMemberAsync(comets, _ann.Id, _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(
            "That player is already on Bolts this season. A player is on one team per season: remove them there first");
        // adding them to their own team again changes nothing
        (await _sut.AddMemberAsync(bolts, _ann.Id, _commish.Id))!.Teams.Single(t => t.Id == bolts).Members.Should().HaveCount(2);
    }

    [Fact]
    public async Task OnlyActiveMembersOfTheOrganizationCanBeOnATeam()
    {
        var (_, bolts, _) = await SeasonWithTeams();
        foreach (var (who, message) in new[]
                 {
                     (_outsider.Id, "That player is not a member of this organization. They need to join it first"),
                     (_ghost.Id, "That player has no active account"),
                     (Guid.NewGuid(), "That player has no active account"),
                 })
        {
            var act = () => _sut.AddMemberAsync(bolts, who, _commish.Id);
            (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
        }
        // the commissioner is a member by being an admin
        (await _sut.AddMemberAsync(bolts, _commish.Id, _commish.Id))!.Teams.Single(t => t.Id == bolts).Members.Should().HaveCount(3);
    }

    [Fact]
    public async Task RemovingACaptainFromTheTeamClearsTheCaptaincy()
    {
        var (_, bolts, _) = await SeasonWithTeams();
        var s = (await _sut.RemoveMemberAsync(bolts, _ann.Id, _commish.Id))!;
        Team(s, "Bolts").Captain.Should().BeNull();
        s = (await _sut.RemoveMemberAsync(bolts, _ben.Id, _commish.Id))!;
        Team(s, "Bolts").AlternateCaptain.Should().BeNull();
        (await _sut.RemoveMemberAsync(bolts, _ben.Id, _commish.Id)).Should().BeNull();   // not on the team: 404
    }

    // -------------------------------------------------------------- captains

    [Fact]
    public async Task TheRosterListsTheCaptainThenTheAlternateThenEveryoneByName()
    {
        var (s, _, _) = await SeasonWithTeams();
        var bolts = Team(s, "Bolts");
        (bolts.Captain!.FirstName, bolts.AlternateCaptain!.FirstName).Should().Be(("Ann", "Ben"));
        bolts.Members.Select(m => (m.FirstName, m.IsCaptain, m.IsAlternateCaptain))
            .Should().Equal(("Ann", true, false), ("Ben", false, true));
    }

    [Fact]
    public async Task CaptainsMustBeOnTheTeamAndAPersonHoldsOneOfTheTwo()
    {
        var (_, bolts, _) = await SeasonWithTeams();
        var act = () => _sut.SetCaptainAsync(bolts, _cal.Id, _commish.Id);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("The captain must be a player on Bolts");

        var alt = () => _sut.SetAlternateCaptainAsync(bolts, _ann.Id, _commish.Id);
        (await alt.Should().ThrowAsync<InvalidOperationException>()).WithMessage("The captain cannot also be the alternate captain");

        // making the alternate the captain moves them, and leaves no alternate
        var s = (await _sut.SetCaptainAsync(bolts, _ben.Id, _commish.Id))!;
        (Team(s, "Bolts").Captain!.FirstName, Team(s, "Bolts").AlternateCaptain).Should().Be(("Ben", (LeaguePersonDto?)null));
    }

    [Fact]
    public async Task TheCaptainOrAlternateOrCommissionerChoosesTheAlternateButOnlyTheCommissionerTheCaptain()
    {
        var (_, bolts, comets) = await SeasonWithTeams();
        await _sut.AddMemberAsync(bolts, _commish.Id, _commish.Id);

        // the captain picks a new alternate; the alternate can clear the role
        (await _sut.SetAlternateCaptainAsync(bolts, _commish.Id, _ann.Id))!.Teams.Single(t => t.Id == bolts)
            .AlternateCaptain!.UserId.Should().Be(_commish.Id);
        await _sut.SetAlternateCaptainAsync(bolts, _ben.Id, _commish.Id);
        (await _sut.SetAlternateCaptainAsync(bolts, null, _ben.Id))!.Teams.Single(t => t.Id == bolts).AlternateCaptain.Should().BeNull();

        // a player on the other team, or a captain choosing the captain: no
        await ((Func<Task>)(() => _sut.SetAlternateCaptainAsync(bolts, _ben.Id, _cal.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => _sut.SetCaptainAsync(bolts, _ben.Id, _ann.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await ((Func<Task>)(() => _sut.SetAlternateCaptainAsync(comets, _dee.Id, _ann.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // -------------------------------------------------------------- payment

    [Fact]
    public async Task TheCommissionerMarksSeasonPaymentAndOnlyThePlayerAndCommissionerSeeIt()
    {
        var (_, bolts, _) = await SeasonWithTeams();
        await _sut.SetSeasonPaymentAsync(bolts, _ann.Id, true, _commish.Id);

        bool? Paid(LeagueSeasonDto s, Guid who) => s.Teams.SelectMany(t => t.Members).Single(m => m.UserId == who).SeasonPaid;
        var asCommish = (await _sut.GetCurrentSeasonAsync(_org.Id, _commish.Id))!;
        (Paid(asCommish, _ann.Id), Paid(asCommish, _ben.Id)).Should().Be((true, false));
        var asAnn = (await _sut.GetCurrentSeasonAsync(_org.Id, _ann.Id))!;
        (Paid(asAnn, _ann.Id), Paid(asAnn, _ben.Id)).Should().Be((true, (bool?)null));
        asAnn.MyTeamId.Should().Be(bolts);
        var asCal = (await _sut.GetCurrentSeasonAsync(_org.Id, _cal.Id))!;
        Paid(asCal, _ann.Id).Should().BeNull();

        await ((Func<Task>)(() => _sut.SetSeasonPaymentAsync(bolts, _ben.Id, true, _ann.Id))).Should().ThrowAsync<UnauthorizedAccessException>();
        await _sut.SetSeasonPaymentAsync(bolts, _ann.Id, false, _commish.Id);
        Paid((await _sut.GetCurrentSeasonAsync(_org.Id, _commish.Id))!, _ann.Id).Should().Be(false);
    }

    // ------------------------------------------------------------- roll-over

    [Fact]
    public async Task ANewSeasonRollsOverTeamsRostersAndCaptainsAndEveryoneStartsUnpaid()
    {
        var (_, bolts, _) = await SeasonWithTeams();
        await _sut.SetSeasonPaymentAsync(bolts, _ann.Id, true, _commish.Id);

        var next = (await NextSeason())!;

        next.Teams.Select(t => (t.Name, t.Color)).Should().Equal(("Bolts", "#FFD700"), ("Comets", "#8A2BE2"));
        var b = Team(next, "Bolts");
        b.Id.Should().NotBe(bolts);
        (b.Captain!.UserId, b.AlternateCaptain!.UserId).Should().Be((_ann.Id, _ben.Id));
        b.Members.Select(m => m.UserId).Should().BeEquivalentTo(new[] { _ann.Id, _ben.Id });
        Team(next, "Comets").Members.Select(m => m.UserId).Should().BeEquivalentTo(new[] { _cal.Id, _dee.Id });
        next.Teams.SelectMany(t => t.Members).Should().OnlyContain(m => m.SeasonPaid == false);
        // the archive keeps its own roster and payment
        var old = (await _sut.GetSeasonsAsync(_org.Id, _commish.Id))!.Single(x => x.Status == "Archived");
        var archived = (await _sut.GetSeasonAsync(old.Id, _commish.Id))!;
        Team(archived, "Bolts").Members.Single(m => m.UserId == _ann.Id).SeasonPaid.Should().BeTrue();
    }

    [Fact]
    public async Task WithTeamsOffNothingRollsOver()
    {
        await SeasonWithTeams();
        await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest(null, null, false, true, true, null), _commish.Id);
        (await NextSeason())!.Teams.Should().BeEmpty();
    }

    [Fact]
    public async Task WithRostersOffTheTeamsComeEmptyExceptForTheirCaptains()
    {
        await SeasonWithTeams();
        await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest(null, null, null, false, null, null), _commish.Id);
        var next = (await NextSeason())!;
        Team(next, "Bolts").Members.Select(m => m.UserId).Should().BeEquivalentTo(new[] { _ann.Id, _ben.Id });
        Team(next, "Comets").Members.Should().BeEmpty();
    }

    [Fact]
    public async Task WithCaptainsOffTheRostersComeOverWithoutCaptains()
    {
        await SeasonWithTeams();
        await _sut.UpdateSettingsAsync(_org.Id, new UpdateOrganizationSettingsRequest(null, null, null, null, false, null), _commish.Id);
        var b = Team((await NextSeason())!, "Bolts");
        (b.Captain, b.AlternateCaptain).Should().Be(((LeaguePersonDto?)null, (LeaguePersonDto?)null));
        b.Members.Should().HaveCount(2);
    }

    [Fact]
    public async Task ADeactivatedAccountDoesNotRollOver()
    {
        await SeasonWithTeams();
        var ben = await _context.Users.SingleAsync(u => u.Id == _ben.Id);
        ben.IsActive = false;
        await _context.SaveChangesAsync();
        var b = Team((await NextSeason())!, "Bolts");
        b.Members.Select(m => m.UserId).Should().Equal(_ann.Id);
        b.AlternateCaptain.Should().BeNull();
    }

    // ------------------------------------------------------ account deletion

    [Fact]
    public async Task DeletingAnAccountTakesThePlayerOffTheirCurrentTeamButNotOutOfTheArchive()
    {
        var (first, _, _) = await SeasonWithTeams();
        await NextSeason();
        var users = new UserService(_context, new Moq.Mock<IAccountSessionService>().Object, new Moq.Mock<IEventService>().Object,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        await users.DeleteAccountAsync(_ann.Id);

        var current = (await _sut.GetCurrentSeasonAsync(_org.Id, _commish.Id))!;
        Team(current, "Bolts").Members.Select(m => m.UserId).Should().Equal(_ben.Id);
        Team(current, "Bolts").Captain.Should().BeNull();
        var archived = (await _sut.GetSeasonAsync(first.Id, _commish.Id))!;
        Team(archived, "Bolts").Members.Select(m => m.UserId).Should().Contain(_ann.Id);
        Team(archived, "Bolts").Captain!.UserId.Should().Be(_ann.Id);
    }
}
