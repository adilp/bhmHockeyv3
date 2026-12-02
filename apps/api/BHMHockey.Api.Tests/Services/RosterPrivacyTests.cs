using System.Text.Json;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// Who sees what on a game's roster (GET /events/{id}/registrations).
///
/// Someone who can manage the game - its creator when it is standalone, any admin of
/// its organization otherwise - gets every field, exactly as before. Everyone else,
/// signed in or not, gets what the roster screen draws (names, positions and skill,
/// badges, teams, order, waitlist position, guest flag) but not other people's email,
/// phone, Venmo handle, role, payment details or waiver status. A viewer's own row is
/// left alone. No key is ever dropped from the JSON: installed apps and the stats
/// importer read this response and must keep parsing it.
/// </summary>
public class RosterPrivacyTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<IWaitlistService> _waitlist = new();
    private readonly EventService _sut;

    private readonly User _orgAdmin;
    private readonly User _otherOrgAdmin;
    private readonly User _alice;
    private readonly User _bob;
    private readonly User _guest;
    private readonly User _outsider;
    private readonly Organization _org;
    private readonly Event _orgGame;

    public RosterPrivacyTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);
        var admins = new OrganizationAdminService(_context);
        var waivers = new OrganizationWaiverService(_context, admins, Mock.Of<ILogger<OrganizationWaiverService>>());
        _sut = new EventService(_context, Mock.Of<INotificationService>(), admins, _waitlist.Object, waivers,
            Mock.Of<ILogger<EventService>>());

        _orgAdmin = AddUser("admin@example.test", "Ada", "Admin", role: "Organizer");
        _otherOrgAdmin = AddUser("coadmin@example.test", "Cody", "Coadmin", role: "Organizer");
        _alice = AddUser("alice@example.test", "Alice", "Anders", phone: "205-555-0101", venmo: "@alice-a");
        _bob = AddUser("bob@example.test", "Bob", "Burke", phone: "205-555-0102", venmo: "@bob-b", dLeagueTeam: "Red");
        _guest = AddUser("ghost_1@placeholder.bhmhockey", "Gil", "Guest", isGhost: true);
        _outsider = AddUser("outsider@example.test", "Otto", "Outsider");

        _org = new Organization { Name = "Test League", CreatorId = _orgAdmin.Id, IsActive = true };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _orgAdmin.Id });
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _otherOrgAdmin.Id });
        // An active waiver nobody has accepted, so the waiver flag is on for real players
        _context.OrganizationWaivers.Add(new OrganizationWaiver
        {
            OrganizationId = _org.Id, Version = 1, Text = "waiver", CreatedByUserId = _orgAdmin.Id
        });

        _orgGame = AddGame(_orgAdmin.Id, _org.Id);
        var now = DateTime.UtcNow;
        AddRegistration(_orgGame, _alice, "Registered", team: "Black", rosterOrder: 0,
            payment: "Verified", markedAt: now.AddHours(-3), verifiedAt: now.AddHours(-2));
        AddRegistration(_orgGame, _bob, "Registered", team: "White", rosterOrder: 1,
            payment: "Pending", deadlineAt: now.AddHours(6), promotedAt: now.AddHours(-1));
        AddRegistration(_orgGame, _guest, "Registered", team: "White", rosterOrder: 2, payment: "Pending");
        AddRegistration(_orgGame, _outsider, "Waitlisted", waitlistPosition: 1,
            payment: "MarkedPaid", markedAt: now.AddMinutes(-30));
        _context.SaveChanges();

        // The pre-publish waitlist goes through the (mocked) waitlist service
        _waitlist.Setup(w => w.GetWaitlistAsync(It.IsAny<Guid>()))
            .ReturnsAsync((Guid eventId) => _context.EventRegistrations
                .Include(r => r.User)
                .Where(r => r.EventId == eventId && r.Status == "Waitlisted")
                .OrderBy(r => r.WaitlistPosition)
                .ToList());
    }

    public void Dispose() => _context.Dispose();

    private User AddUser(string email, string first, string last, string role = "Player",
        string? phone = null, string? venmo = null, bool isGhost = false, string? dLeagueTeam = null)
    {
        var user = new User
        {
            Email = email, FirstName = first, LastName = last, Role = role, PhoneNumber = phone,
            VenmoHandle = venmo, IsGhostPlayer = isGhost, DLeagueTeam = dLeagueTeam, IsActive = true,
            Positions = new Dictionary<string, string> { { "skater", "Silver" } }
        };
        _context.Users.Add(user);
        return user;
    }

    private Event AddGame(Guid creatorId, Guid? organizationId)
    {
        var evt = new Event
        {
            CreatorId = creatorId, OrganizationId = organizationId, Name = "Game", Status = "Published",
            Visibility = "Public", IsRosterPublished = true, MaxPlayers = 10, Cost = 15m, Duration = 60,
            EventDate = DateTime.UtcNow.AddDays(3)
        };
        _context.Events.Add(evt);
        return evt;
    }

    private void AddRegistration(Event evt, User user, string status, string? team = null, int? rosterOrder = null,
        int? waitlistPosition = null, string? payment = null, DateTime? markedAt = null,
        DateTime? verifiedAt = null, DateTime? deadlineAt = null, DateTime? promotedAt = null)
    {
        _context.EventRegistrations.Add(new EventRegistration
        {
            EventId = evt.Id, UserId = user.Id, Status = status, RegisteredPosition = "Skater",
            TeamAssignment = team, RosterOrder = rosterOrder, WaitlistPosition = waitlistPosition,
            PaymentStatus = payment, PaymentMarkedAt = markedAt, PaymentVerifiedAt = verifiedAt,
            PaymentDeadlineAt = deadlineAt, PromotedAt = promotedAt
        });
    }

    private static EventRegistrationDto Row(IEnumerable<EventRegistrationDto> rows, User user) =>
        rows.Single(r => r.User.Id == user.Id);

    private static void ShouldHaveEverything(EventRegistrationDto row, User user, string? paymentStatus)
    {
        row.User.Email.Should().Be(user.Email);
        row.User.PhoneNumber.Should().Be(user.PhoneNumber);
        row.User.VenmoHandle.Should().Be(user.VenmoHandle);
        row.User.Role.Should().Be(user.Role);
        row.PaymentStatus.Should().Be(paymentStatus);
    }

    private static void ShouldBeBlanked(EventRegistrationDto row)
    {
        row.User.Email.Should().BeEmpty();
        row.User.Role.Should().BeEmpty();
        row.User.PhoneNumber.Should().BeNull();
        row.User.VenmoHandle.Should().BeNull();
        row.PaymentStatus.Should().BeNull();
        row.PaymentMarkedAt.Should().BeNull();
        row.PaymentVerifiedAt.Should().BeNull();
        row.PaymentDeadlineAt.Should().BeNull();
        row.HasNotAcceptedWaiver.Should().BeFalse();
    }

    // ---- Someone who manages the game: everything, as before --------------------------

    [Fact]
    public async Task OrgAdmin_GetsEveryFieldForEveryPlayer()
    {
        var rows = await _sut.GetRegistrationsAsync(_orgGame.Id, _orgAdmin.Id);

        rows.Should().HaveCount(4);
        ShouldHaveEverything(Row(rows, _alice), _alice, "Verified");
        ShouldHaveEverything(Row(rows, _bob), _bob, "Pending");
        ShouldHaveEverything(Row(rows, _guest), _guest, "Pending");
        ShouldHaveEverything(Row(rows, _outsider), _outsider, "MarkedPaid");
        Row(rows, _alice).PaymentMarkedAt.Should().NotBeNull();
        Row(rows, _alice).PaymentVerifiedAt.Should().NotBeNull();
        Row(rows, _bob).PaymentDeadlineAt.Should().NotBeNull();
        // Waiver flag: real players who have not accepted, never the guest
        Row(rows, _alice).HasNotAcceptedWaiver.Should().BeTrue();
        Row(rows, _guest).HasNotAcceptedWaiver.Should().BeFalse();
    }

    [Fact]
    public async Task AnyAdminOfTheOrganization_NotOnlyTheCreator_GetsEveryField()
    {
        // The stats importer signs in as an organization admin, not as the game's creator
        var rows = await _sut.GetRegistrationsAsync(_orgGame.Id, _otherOrgAdmin.Id);

        ShouldHaveEverything(Row(rows, _alice), _alice, "Verified");
        ShouldHaveEverything(Row(rows, _bob), _bob, "Pending");
        Row(rows, _bob).HasNotAcceptedWaiver.Should().BeTrue();
    }

    [Fact]
    public async Task CreatorOfAStandaloneGame_GetsEveryField()
    {
        var game = AddGame(_alice.Id, organizationId: null);
        AddRegistration(game, _bob, "Registered", team: "Black", payment: "MarkedPaid", markedAt: DateTime.UtcNow);
        await _context.SaveChangesAsync();

        var rows = await _sut.GetRegistrationsAsync(game.Id, _alice.Id);

        ShouldHaveEverything(Row(rows, _bob), _bob, "MarkedPaid");
        Row(rows, _bob).PaymentMarkedAt.Should().NotBeNull();
    }

    // ---- Everyone else: the roster, without other people's details ----------------------

    [Fact]
    public async Task APlayerOnTheRoster_SeesTheRoster_ButNotOtherPlayersDetails()
    {
        var rows = await _sut.GetRegistrationsAsync(_orgGame.Id, _alice.Id);

        rows.Should().HaveCount(4);
        ShouldBeBlanked(Row(rows, _bob));
        ShouldBeBlanked(Row(rows, _guest));
        ShouldBeBlanked(Row(rows, _outsider));

        // What the roster screen draws is all still there
        var bob = Row(rows, _bob);
        bob.Id.Should().NotBeEmpty();
        bob.EventId.Should().Be(_orgGame.Id);
        bob.User.FirstName.Should().Be("Bob");
        bob.User.LastName.Should().Be("Burke");
        bob.User.Positions.Should().ContainKey("skater").WhoseValue.Should().Be("Silver");
        bob.User.DLeagueTeam.Should().Be("Red");
        bob.User.IsGhostPlayer.Should().BeFalse();
        bob.Status.Should().Be("Registered");
        bob.RegisteredPosition.Should().Be("Skater");
        bob.TeamAssignment.Should().Be("White");
        bob.RosterOrder.Should().Be(1);
        bob.IsWaitlisted.Should().BeFalse();
        Row(rows, _guest).User.IsGhostPlayer.Should().BeTrue();
        Row(rows, _outsider).IsWaitlisted.Should().BeTrue();
        Row(rows, _outsider).WaitlistPosition.Should().Be(1);
    }

    [Fact]
    public async Task APlayer_KeepsEverythingOnTheirOwnRow()
    {
        var rows = await _sut.GetRegistrationsAsync(_orgGame.Id, _bob.Id);

        var mine = Row(rows, _bob);
        ShouldHaveEverything(mine, _bob, "Pending");
        mine.PaymentDeadlineAt.Should().NotBeNull();
        mine.HasNotAcceptedWaiver.Should().BeTrue();
        ShouldBeBlanked(Row(rows, _alice));
    }

    [Fact]
    public async Task ASignedInUserWhoIsNotOnTheGame_SeesNobodysDetails()
    {
        var stranger = AddUser("stranger@example.test", "Sam", "Stranger");
        await _context.SaveChangesAsync();

        var rows = await _sut.GetRegistrationsAsync(_orgGame.Id, stranger.Id);

        rows.Should().HaveCount(4);
        rows.Should().AllSatisfy(ShouldBeBlanked);
        rows.Select(r => r.User.FirstName).Should().BeEquivalentTo("Alice", "Bob", "Gil", "Otto");
    }

    [Fact]
    public async Task AnAnonymousCaller_SeesNobodysDetails()
    {
        var rows = await _sut.GetRegistrationsAsync(_orgGame.Id, viewerUserId: null);

        rows.Should().HaveCount(4);
        rows.Should().AllSatisfy(ShouldBeBlanked);
        Row(rows, _alice).TeamAssignment.Should().Be("Black");
    }

    [Fact]
    public async Task TheCreatorOfAnOrgGameWhoIsNoLongerAnAdmin_IsTreatedLikeAnyPlayer()
    {
        // Org games are managed by the organization's admins, not by whoever created them
        var game = AddGame(_alice.Id, _org.Id);
        AddRegistration(game, _bob, "Registered", team: "Black", payment: "Pending");
        await _context.SaveChangesAsync();

        var rows = await _sut.GetRegistrationsAsync(game.Id, _alice.Id);

        ShouldBeBlanked(Row(rows, _bob));
    }

    [Fact]
    public async Task BlankingDoesNotChangeTheOrderOrTheNumberOfRows()
    {
        var asAdmin = await _sut.GetRegistrationsAsync(_orgGame.Id, _orgAdmin.Id);
        var asAnonymous = await _sut.GetRegistrationsAsync(_orgGame.Id, null);

        asAnonymous.Select(r => r.Id).Should().Equal(asAdmin.Select(r => r.Id));
    }

    // ---- The JSON the clients parse ------------------------------------------------------

    [Fact]
    public async Task ABlankedRow_SerializesWithExactlyTheSameKeysAsAFullOne()
    {
        // Installed apps and the stats importer read this JSON. Blanking must change
        // values only: "" for the strings that are never null, null for the nullable ones.
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var full = JsonSerializer.SerializeToElement(
            Row(await _sut.GetRegistrationsAsync(_orgGame.Id, _orgAdmin.Id), _bob), web);
        var blanked = JsonSerializer.SerializeToElement(
            Row(await _sut.GetRegistrationsAsync(_orgGame.Id, null), _bob), web);

        static List<string> Keys(JsonElement e) => e.EnumerateObject().Select(p => p.Name).ToList();
        Keys(blanked).Should().Equal(Keys(full));
        Keys(blanked.GetProperty("user")).Should().Equal(Keys(full.GetProperty("user")));

        var user = blanked.GetProperty("user");
        user.GetProperty("email").ValueKind.Should().Be(JsonValueKind.String);
        user.GetProperty("email").GetString().Should().BeEmpty();
        user.GetProperty("role").ValueKind.Should().Be(JsonValueKind.String);
        user.GetProperty("role").GetString().Should().BeEmpty();
        user.GetProperty("phoneNumber").ValueKind.Should().Be(JsonValueKind.Null);
        user.GetProperty("venmoHandle").ValueKind.Should().Be(JsonValueKind.Null);
        blanked.GetProperty("paymentStatus").ValueKind.Should().Be(JsonValueKind.Null);
        blanked.GetProperty("paymentMarkedAt").ValueKind.Should().Be(JsonValueKind.Null);
        blanked.GetProperty("paymentVerifiedAt").ValueKind.Should().Be(JsonValueKind.Null);
        blanked.GetProperty("paymentDeadlineAt").ValueKind.Should().Be(JsonValueKind.Null);
        blanked.GetProperty("hasNotAcceptedWaiver").ValueKind.Should().Be(JsonValueKind.False);

        // The fields the stats importer insists on keep their types either way
        foreach (var row in new[] { full, blanked })
        {
            row.GetProperty("user").GetProperty("id").GetString().Should().NotBeNullOrEmpty();
            row.GetProperty("user").GetProperty("firstName").ValueKind.Should().Be(JsonValueKind.String);
            row.GetProperty("user").GetProperty("lastName").ValueKind.Should().Be(JsonValueKind.String);
            row.GetProperty("user").GetProperty("isGhostPlayer").ValueKind.Should().Be(JsonValueKind.False);
            row.GetProperty("user").GetProperty("positions").ValueKind.Should().Be(JsonValueKind.Object);
            row.GetProperty("status").GetString().Should().Be("Registered");
            row.GetProperty("registeredPosition").GetString().Should().Be("Skater");
            row.GetProperty("teamAssignment").GetString().Should().Be("White");
            row.GetProperty("rosterOrder").GetInt32().Should().Be(1);
        }
    }

    // ---- The waitlist shown before the roster is published -----------------------------

    [Fact]
    public async Task PrePublishWaitlist_BlanksOtherPeoplesDetails_AndStillStripsPaymentFromEveryRow()
    {
        var second = AddUser("second@example.test", "Sal", "Second", phone: "205-555-0103", venmo: "@sal");
        AddRegistration(_orgGame, second, "Waitlisted", waitlistPosition: 2, payment: "Pending");
        await _context.SaveChangesAsync();

        var rows = await _sut.GetPrePublishWaitlistAsync(_orgGame.Id, _outsider.Id);

        rows.Select(r => r.User.FirstName).Should().Equal("Otto", "Sal");
        ShouldBeBlanked(Row(rows, second));

        // The viewer's own row keeps their contact details; payment stays stripped for
        // everyone on this view, exactly as it was (they see their own via the event)
        var mine = Row(rows, _outsider);
        mine.User.Email.Should().Be("outsider@example.test");
        mine.User.Role.Should().Be("Player");
        mine.PaymentStatus.Should().BeNull();
        mine.PaymentMarkedAt.Should().BeNull();
        mine.WaitlistPosition.Should().Be(1);
    }
}
