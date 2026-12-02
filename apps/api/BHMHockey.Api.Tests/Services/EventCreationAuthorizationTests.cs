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
/// Who may post a game under an organization, and which visibility values a game may
/// be given.
///
/// A game created for an organization carries that organization's name, places its
/// auto-roster regulars and notifies its subscribers, so only one of its admins may
/// create one; anyone else is refused before anything is saved or sent. Games with no
/// organization are unaffected. Visibility must be one of the three known values when a
/// game is created or its visibility is changed.
/// </summary>
public class EventCreationAuthorizationTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<INotificationService> _notifications = new(MockBehavior.Strict);
    private readonly EventService _sut;

    private readonly User _admin;
    private readonly User _organizerElsewhere;
    private readonly User _regular;
    private readonly Organization _org;

    public EventCreationAuthorizationTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);
        var admins = new OrganizationAdminService(_context);
        var waitlist = new Mock<IWaitlistService>();
        waitlist.Setup(w => w.GetNextWaitlistPositionAsync(It.IsAny<Guid>())).ReturnsAsync(1);
        _sut = new EventService(_context, _notifications.Object, admins, waitlist.Object,
            new OrganizationWaiverService(_context, admins, Mock.Of<ILogger<OrganizationWaiverService>>()),
            Mock.Of<ILogger<EventService>>());

        _admin = AddUser("admin@example.test", "Organizer");
        _organizerElsewhere = AddUser("elsewhere@example.test", "Organizer");
        _regular = AddUser("regular@example.test", "Player");

        _org = new Organization { Name = "Test League", CreatorId = _admin.Id, IsActive = true };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _admin.Id });
        // One regular on the auto-roster and subscribed, so "nothing was placed" means something
        _context.OrganizationSubscriptions.Add(new OrganizationSubscription
        {
            OrganizationId = _org.Id, UserId = _regular.Id, NotificationEnabled = true
        });
        _context.OrganizationAutoRosterMembers.Add(new OrganizationAutoRosterMember
        {
            OrganizationId = _org.Id, UserId = _regular.Id, Position = "Skater", SortOrder = 0
        });
        _context.SaveChanges();
    }

    public void Dispose() => _context.Dispose();

    private User AddUser(string email, string role)
    {
        var user = new User
        {
            Email = email, FirstName = "Test", LastName = "User", Role = role, IsActive = true,
            Positions = new Dictionary<string, string> { { "skater", "Silver" } }
        };
        _context.Users.Add(user);
        return user;
    }

    private static CreateEventRequest Request(Guid? organizationId, string? visibility = "Public",
        bool? startAsDraft = null, bool applyAutoRoster = true) =>
        new(EventDate: DateTime.UtcNow.AddDays(7), MaxPlayers: 10, Cost: 0, OrganizationId: organizationId,
            Name: "Game", Visibility: visibility, ApplyAutoRoster: applyAutoRoster, StartAsDraft: startAsDraft);

    private void ExpectNewGameBlast() =>
        _notifications.Setup(n => n.NotifyOrganizationSubscribersAsync(
                _org.Id, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<Guid?>()))
            .Returns(Task.CompletedTask);

    private async Task NothingWasCreatedOrSent()
    {
        (await _context.Events.CountAsync()).Should().Be(0);
        (await _context.EventRegistrations.CountAsync()).Should().Be(0);
        // The notification mock is strict: any push, to anyone, would already have thrown
        _notifications.VerifyNoOtherCalls();
    }

    // ---- Refused -------------------------------------------------------------------------

    [Fact]
    public async Task SomeoneWhoDoesNotAdministerTheOrganization_IsRefused_AndNothingIsCreatedOrSent()
    {
        // An organizer of some other group asks for a live game under this organization,
        // with the auto-roster on - the request that used to go through
        await _sut.Invoking(s => s.CreateAsync(Request(_org.Id, startAsDraft: false), _organizerElsewhere.Id))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        await NothingWasCreatedOrSent();
    }

    [Fact]
    public async Task ASubscriberOfTheOrganization_IsNotAnAdmin_AndIsRefused()
    {
        await _sut.Invoking(s => s.CreateAsync(Request(_org.Id, visibility: "OrganizationMembers"), _regular.Id))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        await NothingWasCreatedOrSent();
    }

    [Fact]
    public async Task ADraftUnderSomeoneElsesOrganization_IsRefusedToo()
    {
        await _sut.Invoking(s => s.CreateAsync(
                Request(_org.Id, startAsDraft: true, applyAutoRoster: false), _organizerElsewhere.Id))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        await NothingWasCreatedOrSent();
    }

    [Fact]
    public async Task AnOrganizationThatDoesNotExist_IsRefusedTheSameWay()
    {
        await _sut.Invoking(s => s.CreateAsync(Request(Guid.NewGuid()), _admin.Id))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        await NothingWasCreatedOrSent();
    }

    [Fact]
    public async Task ADeactivatedOrganization_IsRefused_EvenForItsOwnAdmin()
    {
        _org.IsActive = false;
        await _context.SaveChangesAsync();

        await _sut.Invoking(s => s.CreateAsync(Request(_org.Id), _admin.Id))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        await NothingWasCreatedOrSent();
    }

    [Fact]
    public async Task TheAdminCheckComesBeforeValidation_SoARefusedCallerLearnsNothingElse()
    {
        // A bad visibility would be a 400; someone with no rights over the organization
        // gets the refusal instead
        await _sut.Invoking(s => s.CreateAsync(Request(_org.Id, visibility: "Nonsense"), _organizerElsewhere.Id))
            .Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // ---- Still allowed ---------------------------------------------------------------------

    [Fact]
    public async Task AnAdmin_CreatesADraftForTheirOrganization_WithTheAutoRoster_AndNobodyIsNotified()
    {
        var created = await _sut.CreateAsync(Request(_org.Id, startAsDraft: true), _admin.Id);

        created.Status.Should().Be("Draft");
        created.OrganizationId.Should().Be(_org.Id);
        created.CanManage.Should().BeTrue();
        (await _context.EventRegistrations.SingleAsync()).UserId.Should().Be(_regular.Id);
        _notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnAdmin_CreatesADraftForTheirOrganization_WithoutTheAutoRoster()
    {
        var created = await _sut.CreateAsync(
            Request(_org.Id, visibility: "OrganizationMembers", startAsDraft: true, applyAutoRoster: false), _admin.Id);

        created.Status.Should().Be("Draft");
        created.Visibility.Should().Be("OrganizationMembers");
        (await _context.EventRegistrations.CountAsync()).Should().Be(0);
        _notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnAdmin_CreatesALiveGameForTheirOrganization_AndItsSubscribersAreNotifiedOnce()
    {
        ExpectNewGameBlast();

        var created = await _sut.CreateAsync(Request(_org.Id, startAsDraft: false), _admin.Id);

        created.Status.Should().Be("Published");
        created.OrganizationName.Should().Be("Test League");
        (await _context.EventRegistrations.SingleAsync()).UserId.Should().Be(_regular.Id);
        _notifications.Verify(n => n.NotifyOrganizationSubscribersAsync(
            _org.Id, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(),
            It.IsAny<string>(), It.IsAny<Guid?>()), Times.Once);
    }

    [Fact]
    public async Task AnAdmin_CreatesALiveGame_WithoutTheAutoRoster()
    {
        ExpectNewGameBlast();

        var created = await _sut.CreateAsync(Request(_org.Id, startAsDraft: false, applyAutoRoster: false), _admin.Id);

        created.Status.Should().Be("Published");
        (await _context.EventRegistrations.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ASecondAdminOfTheOrganization_CanCreateToo()
    {
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _organizerElsewhere.Id });
        await _context.SaveChangesAsync();

        var created = await _sut.CreateAsync(Request(_org.Id, startAsDraft: true, applyAutoRoster: false),
            _organizerElsewhere.Id);

        created.OrganizationId.Should().Be(_org.Id);
    }

    [Theory]
    [InlineData("Public")]
    [InlineData("InviteOnly")]
    public async Task AStandaloneGame_NeedsNoOrganization_AndIsCreatedAsBefore(string visibility)
    {
        var created = await _sut.CreateAsync(Request(null, visibility: visibility, startAsDraft: false),
            _organizerElsewhere.Id);

        created.OrganizationId.Should().BeNull();
        created.Visibility.Should().Be(visibility);
        created.Status.Should().Be("Published");
        created.CanManage.Should().BeTrue();
        _notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task VisibilityLeftOut_StillDefaultsToPublic()
    {
        var created = await _sut.CreateAsync(Request(null, visibility: null), _admin.Id);

        created.Visibility.Should().Be("Public");
    }

    // ---- Visibility values -------------------------------------------------------------------

    [Theory]
    [InlineData("Private")]
    [InlineData("public")]
    [InlineData("")]
    [InlineData("Everyone")]
    public async Task Create_RefusesAVisibilityThatIsNotOneOfTheThree(string visibility)
    {
        await _sut.Invoking(s => s.CreateAsync(Request(null, visibility: visibility), _admin.Id))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Invalid visibility*");
        await _sut.Invoking(s => s.CreateAsync(Request(_org.Id, visibility: visibility), _admin.Id))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Invalid visibility*");

        await NothingWasCreatedOrSent();
    }

    private static UpdateEventRequest VisibilityUpdate(string? visibility, string? name = null) =>
        new(Name: name, Description: null, EventDate: null, Duration: null, Venue: null, MaxPlayers: null,
            Cost: null, RegistrationDeadline: null, Status: null, Visibility: visibility, SkillLevels: null,
            SlotPositionLabels: null);

    private async Task<Event> ExistingGame(string visibility, Guid? organizationId)
    {
        var evt = new Event
        {
            CreatorId = _admin.Id, OrganizationId = organizationId, Name = "Existing", Status = "Published",
            Visibility = visibility, MaxPlayers = 10, EventDate = DateTime.UtcNow.AddDays(7)
        };
        _context.Events.Add(evt);
        await _context.SaveChangesAsync();
        return evt;
    }

    [Theory]
    [InlineData("Private")]
    [InlineData("public")]
    [InlineData("")]
    public async Task Update_RefusesChangingVisibilityToAnUnknownValue_AndLeavesTheGameAsItWas(string visibility)
    {
        var evt = await ExistingGame("Public", _org.Id);

        await _sut.Invoking(s => s.UpdateAsync(evt.Id, VisibilityUpdate(visibility, name: "Renamed"), _admin.Id))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Invalid visibility*");

        var stored = await _context.Events.AsNoTracking().SingleAsync(e => e.Id == evt.Id);
        stored.Visibility.Should().Be("Public");
        stored.Name.Should().Be("Existing");
    }

    [Theory]
    [InlineData("Public", "OrganizationMembers")]
    [InlineData("OrganizationMembers", "InviteOnly")]
    [InlineData("InviteOnly", "Public")]
    public async Task Update_StillChangesBetweenTheThreeKnownValues(string from, string to)
    {
        var evt = await ExistingGame(from, _org.Id);

        var updated = await _sut.UpdateAsync(evt.Id, VisibilityUpdate(to), _admin.Id);

        updated!.Visibility.Should().Be(to);
    }

    [Fact]
    public async Task Update_ResendingTheCurrentVisibility_IsAccepted_EvenIfAnOlderRowHoldsAnUnknownValue()
    {
        // The edit form sends the current visibility back with every save. A game stored
        // before this rule must stay editable, so an unchanged value is not re-judged.
        var evt = await ExistingGame("LegacyValue", _org.Id);

        var updated = await _sut.UpdateAsync(evt.Id, VisibilityUpdate("LegacyValue", name: "Renamed"), _admin.Id);

        updated!.Name.Should().Be("Renamed");
        updated.Visibility.Should().Be("LegacyValue");
        // ...and it can be moved onto a known value
        (await _sut.UpdateAsync(evt.Id, VisibilityUpdate("Public"), _admin.Id))!.Visibility.Should().Be("Public");
    }

    [Fact]
    public async Task Update_WithoutAVisibility_LeavesItAlone()
    {
        var evt = await ExistingGame("InviteOnly", null);

        var updated = await _sut.UpdateAsync(evt.Id, VisibilityUpdate(null, name: "Renamed"), _admin.Id);

        updated!.Visibility.Should().Be("InviteOnly");
    }

    // ---- Past games are recorded by their own service, which never went through CreateAsync ----

    [Fact]
    public async Task RecordingAPastGame_IsUnaffected()
    {
        var pastGames = new PastGameService(_context, new OrganizationAdminService(_context),
            NullLogger<PastGameService>.Instance);
        var request = new CreatePastGameRequest(
            Name: "Old game", Description: null, EventDate: DateTime.UtcNow.AddDays(-2), Duration: 60,
            Venue: null, Visibility: null, SourceGameKey: "2026-01-10_main",
            Roster: new List<PastGameRosterEntry> { new(_regular.Id, "White", "Skater") });

        var result = await pastGames.CreatePastGameAsync(_org.Id, request, _admin.Id);

        result!.Outcome.Should().Be("created");
        var stored = await _context.Events.SingleAsync();
        stored.OrganizationId.Should().Be(_org.Id);
        stored.Visibility.Should().Be("OrganizationMembers");
        _notifications.VerifyNoOtherCalls();
    }
}
