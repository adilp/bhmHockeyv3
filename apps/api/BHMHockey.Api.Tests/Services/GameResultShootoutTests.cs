using System.Runtime.CompilerServices;
using System.Text.Json;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// A game decided in a shootout. The rule being pinned: the winner's one
/// shootout goal is in the FINAL score and nowhere else. It is not a row of the
/// goals list, no player is credited with it and no goalie is charged with it.
///
/// The body is a second SYNTHETIC fixture (invented names, ids and numbers): the
/// periods end 3-3, white wins the shootout, the final score is 4-3.
/// </summary>
public class GameResultShootoutTests : IDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private const string Shooter = "amp:911";          // white, linked to an app account
    private const string BlackSkater = "amp:901";
    private const string Season = "2026";

    private static string FixturePath(string name, [CallerFilePath] string path = "") =>
        Path.Combine(Path.GetDirectoryName(path)!, "..", "Fixtures", name);

    /// <summary>The shootout body, exactly as ASP.NET binds it.</summary>
    private static GameResultUpsertRequest ShootoutBody(int revision = 1)
    {
        var body = JsonSerializer.Deserialize<GameResultUpsertRequest>(
            File.ReadAllText(FixturePath("synthetic_shootout.game_result.json")), Web)!;
        return body with { Source = body.Source with { Revision = revision } };
    }

    /// <summary>The same game with no shootout: the periods' 3-3, sent as a tie.</summary>
    private static GameResultUpsertRequest SameGameAsATie(int revision = 1)
    {
        var body = ShootoutBody(revision);
        return body with
        {
            Shootout = null,
            Teams = new GameResultTeamsDto(body.Teams.Black, body.Teams.White with { Score = 3 }),
        };
    }

    private static GameResultUpsertRequest WithShootout(GameResultUpsertRequest body,
        Func<GameShootoutUpsertDto, GameShootoutUpsertDto> change) =>
        body with { Shootout = change(body.Shootout!) };

    private readonly AppDbContext _context;
    private readonly GameResultService _sut;
    private readonly User _admin;
    private readonly Organization _org;
    private readonly Guid _eventId;
    private readonly List<Guid> _linkedUserIds;

    public GameResultShootoutTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

        var body = ShootoutBody();
        _eventId = body.EventId;
        _admin = new User { Email = "pub@x.test", FirstName = "Pub", LastName = "Lisher" };
        _context.Users.Add(_admin);
        _org = new Organization { Name = "Sample League", CreatorId = _admin.Id };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _admin.Id });

        _linkedUserIds = body.Players.Where(p => p.UserId.HasValue).Select(p => p.UserId!.Value).ToList();
        foreach (var p in body.Players.Where(p => p.UserId.HasValue))
        {
            _context.Users.Add(new User
            {
                Id = p.UserId!.Value, Email = $"{p.UserId}@x.test",
                FirstName = "Sample", LastName = p.PlayerKey,
            });
            _context.OrganizationSubscriptions.Add(new OrganizationSubscription { OrganizationId = _org.Id, UserId = p.UserId.Value });
        }
        _context.Events.Add(new Event
        {
            Id = _eventId, OrganizationId = _org.Id, CreatorId = _admin.Id, Name = "Sample game",
            EventDate = new DateTime(2026, 11, 25, 1, 0, 0, DateTimeKind.Utc),
        });
        _context.SaveChanges();

        var visible = new Mock<IEventVisibility>();
        visible.Setup(v => v.CanSeeAsync(It.IsAny<Guid>(), It.IsAny<Guid?>())).ReturnsAsync(true);
        _sut = new GameResultService(_context, new OrganizationAdminService(_context), visible.Object,
            Options.Create(new GameResultOptions()), NullLogger<GameResultService>.Instance);
    }

    public void Dispose() => _context.Dispose();

    private Guid UserOf(string playerKey) => ShootoutBody().Players.Single(p => p.PlayerKey == playerKey).UserId!.Value;

    // ------------------------------------------------------------------ the body

    [Fact]
    public void TheFixtureIsATiedGoalsListAShootoutAndAScoreOneHigherForTheWinner()
    {
        var body = ShootoutBody();

        body.Shootout.Should().NotBeNull();
        body.Shootout!.Winner.Should().Be("white");
        body.Shootout.Scorer!.PlayerKey.Should().Be(Shooter);
        body.Goals.Count(g => g.Team == "black").Should().Be(3);
        body.Goals.Count(g => g.Team == "white").Should().Be(3);
        body.Goals.OrderBy(g => g.Sequence).Last().ScoreAfter.Should().Equal(
            new Dictionary<string, int> { ["black"] = 3, ["white"] = 3 });
        (body.Teams.Black.Score, body.Teams.White.Score).Should().Be((3, 4));
        // the shooter's line is his numbers from the periods: the one goal row he has
        body.Players.Single(p => p.PlayerKey == Shooter).Goals.Should().Be(1);
    }

    [Fact]
    public void ATiedGoalsListAShootoutAndAScoreOneHigherForTheWinnerIsAccepted()
    {
        var body = ShootoutBody();
        GameResultService.Validate(body, body.EventId).Should().BeNull();
    }

    [Fact]
    public void AShootoutWithNoIdentifiedShooterIsAccepted()
    {
        var body = WithShootout(ShootoutBody(), s => s with { Scorer = null, ScorerSource = null });
        GameResultService.Validate(body, body.EventId).Should().BeNull();
    }

    [Fact]
    public void AShootoutMayCarryWhereItIsInTheVideo()
    {
        var body = WithShootout(ShootoutBody(), s => s with { VideoOffsetSec = 0 });
        GameResultService.Validate(body, body.EventId).Should().BeNull();
    }

    // -------------------------------------------------------------- the refusals

    [Theory]
    [InlineData("blue")]
    [InlineData("")]
    [InlineData(null)]
    public void AWinnerThatIsNotBlackOrWhiteIsRefused(string? winner)
    {
        var body = WithShootout(ShootoutBody(), s => s with { Winner = winner });
        GameResultService.Validate(body, body.EventId).Should().Be("shootout.winner must be black or white");
    }

    [Fact]
    public void AShootoutAfterAGoalsListThatIsNotTiedIsRefused()
    {
        // one more white goal in the periods: 3-4 before the shootout
        var body = ShootoutBody();
        var goals = body.Goals.Append(new GameGoalUpsertDto(7, "white", 3, 600,
            new Dictionary<string, int> { ["black"] = 3, ["white"] = 4 }, null, null, new(), "not_ruled", null)).ToList();
        body = body with { Goals = goals, Teams = new GameResultTeamsDto(body.Teams.Black, body.Teams.White with { Score = 5 }) };

        GameResultService.Validate(body, body.EventId)
            .Should().Be("A shootout decides a tied game, but the goals list is not tied (3-4)");
    }

    [Fact]
    public void AShooterWhoIsNotAPlayerLineIsRefused()
    {
        var body = WithShootout(ShootoutBody(), s => s with { Scorer = new PlayerKeyRef("amp:999") });
        GameResultService.Validate(body, body.EventId).Should().Be("shootout.scorer is not a player line");
    }

    [Fact]
    public void AShooterOnTheLosingSideIsRefused()
    {
        var body = WithShootout(ShootoutBody(), s => s with { Scorer = new PlayerKeyRef(BlackSkater) });
        GameResultService.Validate(body, body.EventId).Should().Be("shootout.scorer is on the other side");
    }

    [Theory]
    [InlineData("tracker")]
    [InlineData("")]
    [InlineData("Person_Click")]
    public void AScorerSourceOtherThanPersonClickOrNullIsRefused(string source)
    {
        var body = WithShootout(ShootoutBody(), s => s with { ScorerSource = source });
        GameResultService.Validate(body, body.EventId).Should().Be("shootout.scorerSource must be person_click or null");
    }

    [Fact]
    public void ANegativeVideoOffsetIsRefused()
    {
        var body = WithShootout(ShootoutBody(), s => s with { VideoOffsetSec = -1 });
        GameResultService.Validate(body, body.EventId).Should().Be("shootout.videoOffsetSec cannot be negative");
    }

    [Theory]
    [InlineData(3, 3, "The score (3-3) does not equal the goals per side (3-3) plus one shootout goal for white")] // goal left out
    [InlineData(4, 3, "The score (4-3) does not equal the goals per side (3-3) plus one shootout goal for white")] // given to the loser
    [InlineData(3, 5, "The score (3-5) does not equal the goals per side (3-3) plus one shootout goal for white")] // counted twice
    [InlineData(4, 4, "The score (4-4) does not equal the goals per side (3-3) plus one shootout goal for white")]
    public void WithAShootoutTheScoreMustBeTheGoalsListPlusExactlyOneForTheWinner(int black, int white, string problem)
    {
        var body = ShootoutBody();
        body = body with
        {
            Teams = new GameResultTeamsDto(body.Teams.Black with { Score = black }, body.Teams.White with { Score = white }),
        };
        GameResultService.Validate(body, body.EventId).Should().Be(problem);
    }

    [Fact]
    public void AScoreOneHigherThanTheGoalsListWithNoShootoutIsStillRefused()
    {
        var body = ShootoutBody() with { Shootout = null };
        GameResultService.Validate(body, body.EventId)
            .Should().Be("The score (3-4) does not equal the goals per side (3-3)");
    }

    [Fact]
    public void AShooterCreditedWithTheShootoutGoalIsStillRefused()
    {
        var body = ShootoutBody();
        var players = body.Players
            .Select(p => p.PlayerKey == Shooter ? p with { Goals = p.Goals + 1, Points = p.Points + 1 } : p).ToList();
        body = body with { Players = players };

        GameResultService.Validate(body, body.EventId).Should().Be($"Player '{Shooter}': goals do not match the goals list");
    }

    [Fact]
    public void TheShootoutGoalSentAsAGoalRowIsStillRefused()
    {
        // The other wrong shape: a 7th row for the shootout. The list is then not tied.
        var body = ShootoutBody();
        var goals = body.Goals.Append(new GameGoalUpsertDto(7, "white", 3, 1020,
            new Dictionary<string, int> { ["black"] = 3, ["white"] = 4 }, null, null, new(), "not_ruled", null)).ToList();
        body = body with { Goals = goals };

        GameResultService.Validate(body, body.EventId)
            .Should().Be("A shootout decides a tied game, but the goals list is not tied (3-4)");
    }

    // ------------------------------------------------------------- store and read

    [Fact]
    public async Task APublishedShootoutStoresTheFinalScoreAndTheSixPeriodGoals()
    {
        var res = await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id);

        res!.Outcome.Should().Be("created");
        var stored = await _context.GameResults.Include(r => r.Goals).Include(r => r.PlayerLines).SingleAsync();
        (stored.BlackScore, stored.WhiteScore).Should().Be((3, 4));
        stored.Goals.Should().HaveCount(6);
        stored.ShootoutWinner.Should().Be("White");
        stored.ShootoutScorerPlayerKey.Should().Be(Shooter);
        stored.ShootoutScorerSource.Should().Be("person_click");
        stored.ShootoutVideoOffsetSec.Should().BeNull();
        stored.PlayerLines.Single(l => l.SourcePlayerKey == Shooter).Goals.Should().Be(1);
        stored.PlayerLines.Single(l => l.Team == "Black" && l.Position == "Goalie").GoalsAgainst.Should().Be(3);
    }

    [Fact]
    public async Task TheRecapCarriesTheShootoutBlock()
    {
        await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id);

        var recap = await _sut.GetResultAsync(_eventId, _admin.Id);

        recap!.Shootout.Should().NotBeNull();
        recap.Shootout!.Winner.Should().Be("White");
        recap.Shootout.Scorer.Should().Be(new GamePlayerRefDto(UserOf(Shooter), "Sample Player 11", "11", false));
        recap.Shootout.VideoOffsetSec.Should().BeNull();
        // the final score, and "Winner" following it
        (recap.Black.Score, recap.White.Score).Should().Be((3, 4));
        recap.Winner.Should().Be("White");
        // the goals of the periods only, ending tied
        recap.Goals.Should().HaveCount(6);
        (recap.Goals.Last().BlackScoreAfter, recap.Goals.Last().WhiteScoreAfter).Should().Be((3, 3));
        // no line counts the shootout goal
        recap.WhiteLines.Single(l => l.Player.DisplayName == "Sample Player 11").Goals.Should().Be(1);
        recap.BlackLines.Single(l => l.Position == "Goalie").GoalsAgainst.Should().Be(3);
    }

    [Fact]
    public async Task TheRecapsJsonNamesTheBlockAndItsMembersExactly()
    {
        await _sut.PutResultAsync(_eventId, WithShootout(ShootoutBody(), s => s with { VideoOffsetSec = 2710 }), _admin.Id);

        var json = JsonSerializer.Serialize(await _sut.GetResultAsync(_eventId, _admin.Id), Web);

        using var doc = JsonDocument.Parse(json);
        var shootout = doc.RootElement.GetProperty("shootout");
        shootout.EnumerateObject().Select(p => p.Name).Should().Equal("winner", "scorer", "videoOffsetSec");
        shootout.GetProperty("winner").GetString().Should().Be("White");
        shootout.GetProperty("videoOffsetSec").GetInt32().Should().Be(2710);
        shootout.GetProperty("scorer").EnumerateObject().Select(p => p.Name)
            .Should().Equal("userId", "displayName", "jersey", "isLoaner");
    }

    [Fact]
    public async Task AShootoutWithNoIdentifiedShooterReadsBackWithANullScorer()
    {
        await _sut.PutResultAsync(_eventId,
            WithShootout(ShootoutBody(), s => s with { Scorer = null, ScorerSource = null }), _admin.Id);

        var stored = await _context.GameResults.SingleAsync();
        stored.ShootoutScorerPlayerKey.Should().BeNull();
        stored.ShootoutScorerSource.Should().BeNull();
        var recap = await _sut.GetResultAsync(_eventId, _admin.Id);
        recap!.Shootout.Should().Be(new GameShootoutDto("White", null, null));
    }

    [Fact]
    public async Task AShooterWhoHidTheirStatsIsNamedExactlyAsOnTheirGoals()
    {
        var hidden = await _context.Users.SingleAsync(u => u.Id == UserOf(Shooter));
        hidden.HideGameStats = true;
        await _context.SaveChangesAsync();
        await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id);

        var recap = await _sut.GetResultAsync(_eventId, _admin.Id);

        var onTheirGoal = recap!.Goals.Single(g => g.Sequence == 2).Scorer;   // the shooter's goal in the periods
        onTheirGoal.Should().NotBeNull();
        recap.Shootout!.Scorer.Should().Be(onTheirGoal);
        // and the hide switch still covers what it covered: no box-score line
        recap.WhiteLines.Should().NotContain(l => l.Player.UserId == hidden.Id);
    }

    [Fact]
    public async Task AResultWithoutAShootoutReadsBackWithANullBlock()
    {
        await _sut.PutResultAsync(_eventId, SameGameAsATie(), _admin.Id);

        var stored = await _context.GameResults.SingleAsync();
        stored.ShootoutWinner.Should().BeNull();
        stored.ShootoutScorerPlayerKey.Should().BeNull();
        var recap = await _sut.GetResultAsync(_eventId, _admin.Id);
        recap!.Shootout.Should().BeNull();
        recap.Winner.Should().BeNull();
        JsonSerializer.Serialize(recap, Web).Should().Contain("\"shootout\":null");
    }

    // ----------------------------------------------------------- re-send, correct

    [Fact]
    public async Task AShootoutBodySentAgainUnchangedIsUnchanged()
    {
        (await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id))!.Outcome.Should().Be("created");
        var updatedAt = (await _context.GameResults.SingleAsync()).UpdatedAt;

        (await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id))!.Outcome.Should().Be("unchanged");

        (await _context.GameResults.SingleAsync()).UpdatedAt.Should().Be(updatedAt);
    }

    [Fact]
    public async Task TheSameRevisionWithADifferentShootoutIsAConflictNotUnchanged()
    {
        await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id);

        var other = WithShootout(ShootoutBody(), s => s with { Scorer = new PlayerKeyRef("amp:912") });
        var act = () => _sut.PutResultAsync(_eventId, other, _admin.Id);

        await act.Should().ThrowAsync<BHMHockey.Api.Models.Exceptions.StaleRevisionException>();
    }

    [Fact]
    public async Task AHigherRevisionWithoutAShootoutClearsIt()
    {
        await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id);

        (await _sut.PutResultAsync(_eventId, SameGameAsATie(revision: 2), _admin.Id))!.Outcome.Should().Be("updated");

        var stored = await _context.GameResults.SingleAsync();
        stored.ShootoutWinner.Should().BeNull();
        stored.ShootoutScorerPlayerKey.Should().BeNull();
        stored.ShootoutScorerSource.Should().BeNull();
        (await _sut.GetResultAsync(_eventId, _admin.Id))!.Shootout.Should().BeNull();
    }

    [Fact]
    public void AnExplicitNullShootoutIsTheSameBodyAsNoShootoutAtAll()
    {
        var json = File.ReadAllText(FixturePath("synthetic.game_result.json"));
        var absent = JsonSerializer.Deserialize<GameResultUpsertRequest>(json, Web)!;
        var explicitNull = JsonSerializer.Deserialize<GameResultUpsertRequest>(
            json.Insert(json.LastIndexOf('}'), ", \"shootout\": null"), Web)!;

        explicitNull.Shootout.Should().BeNull();
        GameResultService.PayloadHash(explicitNull).Should().Be(GameResultService.PayloadHash(absent));
        JsonSerializer.Serialize(absent, Web).Should().NotContain("shootout");
    }

    // ----------------------------------------------------- the lists say "SO"

    [Fact]
    public async Task RecentResultsAndTheGameLogSayWhichGamesWereDecidedInAShootout()
    {
        await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id);
        // a second, ordinary game: the first synthetic fixture (4-3 in the periods)
        var ordinary = JsonSerializer.Deserialize<GameResultUpsertRequest>(
            File.ReadAllText(FixturePath("synthetic.game_result.json")), Web)!;
        _context.Events.Add(new Event
        {
            Id = ordinary.EventId, OrganizationId = _org.Id, CreatorId = _admin.Id, Name = "Ordinary game",
            EventDate = new DateTime(2026, 12, 2, 1, 0, 0, DateTimeKind.Utc),
        });
        await _context.SaveChangesAsync();
        await _sut.PutResultAsync(ordinary.EventId, ordinary, _admin.Id);

        var recent = await _sut.GetRecentResultsAsync(_org.Id, 5, _admin.Id);
        recent!.Single(r => r.EventId == _eventId).DecidedInShootout.Should().BeTrue();
        recent.Single(r => r.EventId == ordinary.EventId).DecidedInShootout.Should().BeFalse();
        JsonSerializer.Serialize(recent, Web).Should().Contain("\"decidedInShootout\":true")
            .And.Contain("\"decidedInShootout\":false");

        var shooter = UserOf(Shooter);
        var log = (await _sut.GetPlayerStatsAsync(shooter, Season, shooter))!.GameLog;
        var so = log.Single(g => g.EventId == _eventId);
        (so.Result, so.TeamScore, so.OpponentScore, so.DecidedInShootout).Should().Be(("W", 4, 3, true));
        log.Single(g => g.EventId == ordinary.EventId).DecidedInShootout.Should().BeFalse();

        var loser = UserOf("amp:903");
        var lost = (await _sut.GetPlayerStatsAsync(loser, Season, loser))!.GameLog.Single(g => g.EventId == _eventId);
        (lost.Result, lost.TeamScore, lost.OpponentScore, lost.DecidedInShootout).Should().Be(("L", 3, 4, true));
    }

    // ------------------------------------ nobody's numbers come from the score

    private record Numbers(
        Dictionary<Guid, PlayerSeasonLineDto?> Season,
        Dictionary<Guid, PlayerSeasonLineDto?> Career,
        Dictionary<Guid, (int? Goals, int? Assists, int? Points, int? Star)> GameLine,
        Dictionary<string, List<LeaderboardRowDto>> Leaders,
        List<(Guid? UserId, int? Goals, int? Assists, int? Points, int? GoalsAgainst, int? Saves)> BoxScore);

    private async Task<Numbers> EveryNumberAsync()
    {
        var season = new Dictionary<Guid, PlayerSeasonLineDto?>();
        var career = new Dictionary<Guid, PlayerSeasonLineDto?>();
        var line = new Dictionary<Guid, (int?, int?, int?, int?)>();
        foreach (var id in _linkedUserIds)
        {
            var stats = (await _sut.GetPlayerStatsAsync(id, Season, id))!;
            season[id] = stats.SeasonLine;
            career[id] = stats.Career;
            var g = stats.GameLog.Single();
            line[id] = (g.Goals, g.Assists, g.Points, g.Star);
        }
        var leaders = new Dictionary<string, List<LeaderboardRowDto>>();
        foreach (var stat in GameResultSettings.LeaderboardStats)
            leaders[stat] = (await _sut.GetLeaderboardAsync(_org.Id, Season, stat, _admin.Id))!.Rows;
        var recap = (await _sut.GetResultAsync(_eventId, _admin.Id))!;
        var box = recap.BlackLines.Concat(recap.WhiteLines)
            .Select(l => (l.Player.UserId, l.Goals, l.Assists, l.Points, l.GoalsAgainst, l.Saves)).ToList();
        return new Numbers(season, career, line, leaders, box);
    }

    [Fact]
    public async Task EveryPlayersAndGoaliesNumbersAreIdenticalForAShootoutResultAndTheSameResultSentAsATie()
    {
        await _sut.PutResultAsync(_eventId, ShootoutBody(), _admin.Id);
        var shootout = await EveryNumberAsync();

        (await _sut.PutResultAsync(_eventId, SameGameAsATie(revision: 2), _admin.Id))!.Outcome.Should().Be("updated");
        var tie = await EveryNumberAsync();

        shootout.Season.Should().Equal(tie.Season);
        shootout.Career.Should().Equal(tie.Career);
        shootout.GameLine.Should().Equal(tie.GameLine);
        foreach (var stat in GameResultSettings.LeaderboardStats)
            shootout.Leaders[stat].Should().Equal(tie.Leaders[stat], $"the {stat} leaderboard must not move");
        shootout.BoxScore.Should().Equal(tie.BoxScore);

        // and the numbers are the periods' own: the shooter one goal, the goalies three against each
        shootout.Season[UserOf(Shooter)]!.Goals.Should().Be(1);
        shootout.Season[UserOf("amp:922")]!.GoalsAgainst.Should().Be(3);   // the winning goalie
        shootout.Season[UserOf("amp:910")]!.GoalsAgainst.Should().Be(3);   // the losing goalie: not charged the shootout goal
        shootout.Career[UserOf("amp:910")]!.GoalsAgainst.Should().Be(3);
        shootout.BoxScore.Where(l => l.GoalsAgainst.HasValue).Select(l => l.GoalsAgainst).Should().Equal(3, 3);
    }
}
