using System.Net;
using System.Text.Json;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using BHMHockey.Api.Tests.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// The rules settled after the security review, each with the neighbouring
/// case it must not break: per-device notifications, deleting and bringing
/// back an account, what removing a member takes with it, who hears about a
/// cancelled game, who runs a game, and who comes off the waitlist.
/// Real services over one in-memory database; only the push sender is recorded.
/// </summary>
public class AccountAndRosterRulesTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<INotificationService> _notifications = new();
    private readonly OrganizationAdminService _adminService;
    private readonly WaitlistService _waitlist;
    private readonly EventService _events;
    private readonly OrganizationService _organizations;
    private readonly UserService _users;
    private readonly AuthService _auth;

    public AccountAndRosterRulesTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);

        _adminService = new OrganizationAdminService(_context);
        var waivers = new OrganizationWaiverService(_context, _adminService, Mock.Of<ILogger<OrganizationWaiverService>>());
        _waitlist = new WaitlistService(_context, _notifications.Object, Mock.Of<ILogger<WaitlistService>>());
        _events = new EventService(_context, _notifications.Object, _adminService, _waitlist, waivers, Mock.Of<ILogger<EventService>>());
        var joinRequests = new OrganizationJoinRequestService(
            _context, _adminService, _notifications.Object, Mock.Of<ILogger<OrganizationJoinRequestService>>());
        _organizations = new OrganizationService(
            _context, _adminService, waivers, _events, joinRequests, Mock.Of<ILogger<OrganizationService>>());
        _users = new UserService(_context, Mock.Of<IAccountSessionService>(), _events, TestSecurity.NoSettings());

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Secret"] = "test-secret-key-that-is-at-least-32-characters-long!",
            ["Jwt:Issuer"] = "test-issuer",
            ["Jwt:Audience"] = "test-audience",
            ["Jwt:ExpiryMinutes"] = "60"
        }).Build();
        _auth = new AuthService(
            _context, configuration, _notifications.Object, Mock.Of<IAccountSessionService>(),
            Mock.Of<ILogger<AuthService>>(), TestSecurity.NewThrottle(), TimeProvider.System,
            TestSecurity.VerificationOff(), Mock.Of<IPasswordResetService>());
    }

    public void Dispose() => _context.Dispose();

    // ------------------------------------------------------------------ helpers

    private async Task<User> NewUser(string email, string first = "Pat", string last = "Player", bool ghost = false)
    {
        var user = new User
        {
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("Old-Barn-Pass-4", 4),
            FirstName = first,
            LastName = last,
            Role = "Player",
            IsGhostPlayer = ghost,
            Positions = new Dictionary<string, string> { ["skater"] = "Silver" }
        };
        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    private async Task<Organization> NewOrg(User admin, string name = "Night Owls")
    {
        var org = new Organization { Name = name, CreatorId = admin.Id, SkillLevels = new List<string> { "Silver" } };
        _context.Organizations.Add(org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = org.Id, UserId = admin.Id });
        _context.OrganizationSubscriptions.Add(new OrganizationSubscription { OrganizationId = org.Id, UserId = admin.Id });
        await _context.SaveChangesAsync();
        return org;
    }

    private async Task Join(Organization org, User user, bool admin = false)
    {
        _context.OrganizationSubscriptions.Add(new OrganizationSubscription { OrganizationId = org.Id, UserId = user.Id });
        if (admin) _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = org.Id, UserId = user.Id });
        await _context.SaveChangesAsync();
    }

    private async Task<Event> NewGame(
        User creator, Organization? org = null, int daysFromNow = 7, decimal cost = 20m, int maxPlayers = 10,
        string status = "Published", bool rosterPublished = true)
    {
        var evt = new Event
        {
            CreatorId = creator.Id,
            OrganizationId = org?.Id,
            Name = "Thursday Skate",
            EventDate = DateTime.UtcNow.AddDays(daysFromNow),
            Duration = 60,
            MaxPlayers = maxPlayers,
            Cost = cost,
            Status = status,
            Visibility = "Public",
            IsRosterPublished = rosterPublished
        };
        _context.Events.Add(evt);
        await _context.SaveChangesAsync();
        return evt;
    }

    private async Task<EventRegistration> SignUp(
        Event evt, User user, string status = "Registered", string position = "Skater",
        string? payment = "Verified", int? waitlistPosition = null, DateTime? registeredAt = null)
    {
        var registration = new EventRegistration
        {
            EventId = evt.Id,
            UserId = user.Id,
            Status = status,
            RegisteredPosition = position,
            PaymentStatus = payment,
            WaitlistPosition = waitlistPosition,
            RegisteredAt = registeredAt ?? DateTime.UtcNow
        };
        _context.EventRegistrations.Add(registration);
        await _context.SaveChangesAsync();
        return registration;
    }

    private async Task<string> StatusOf(Event evt, User user)
    {
        _context.ChangeTracker.Clear();
        return (await _context.EventRegistrations.SingleAsync(r => r.EventId == evt.Id && r.UserId == user.Id)).Status;
    }

    private async Task<User> Reload(User user)
    {
        _context.ChangeTracker.Clear();
        return await _context.Users.SingleAsync(u => u.Id == user.Id);
    }

    private List<Guid> NotifiedUserIds(string type) =>
        _notifications.Invocations
            .Where(i => i.Method.Name == nameof(INotificationService.SendPushNotificationAsync)
                && (string?)i.Arguments[5] == type)
            .Select(i => (Guid)i.Arguments[4]!)
            .ToList();

    private const string PhoneA = "ExponentPushToken[phone-a]";
    private const string PhoneB = "ExponentPushToken[phone-b]";

    // ------------------------------------------------- notifications per device

    [Fact]
    public async Task LoggingOutOfOneDevice_LeavesTheOtherDeviceNotified()
    {
        var user = await NewUser("two-phones@example.test");
        await _users.UpdatePushTokenAsync(user.Id, PhoneA, "session-a");
        await _users.UpdatePushTokenAsync(user.Id, PhoneB, "session-b");

        await _auth.LogoutAsync(user.Id, "session-a", DateTime.UtcNow.AddDays(1));

        (await _context.DevicePushTokens.Where(d => d.UserId == user.Id).Select(d => d.Token).ToListAsync())
            .Should().Equal(PhoneB);
        (await Reload(user)).PushToken.Should().Be(PhoneB, "the account still has a device to notify");
    }

    [Fact]
    public async Task LoggingOutOfTheOnlyDevice_StopsItsNotifications()
    {
        var user = await NewUser("one-phone@example.test");
        await _users.UpdatePushTokenAsync(user.Id, PhoneA, "session-a");

        await _auth.LogoutAsync(user.Id, "session-a", DateTime.UtcNow.AddDays(1));

        _context.DevicePushTokens.Should().BeEmpty();
        (await Reload(user)).PushToken.Should().BeNull();
    }

    [Fact]
    public async Task ADeviceCarriedOverFromBeforeDeviceTracking_StillStopsOnLogout()
    {
        // What the migration writes for every existing account: a row with no session
        var user = await NewUser("carried@example.test");
        user.PushToken = PhoneA;
        _context.DevicePushTokens.Add(new DevicePushToken { UserId = user.Id, Token = PhoneA, SessionId = null });
        await _context.SaveChangesAsync();

        await _auth.LogoutAsync(user.Id, "session-never-saved-a-token", DateTime.UtcNow.AddDays(1));

        _context.DevicePushTokens.Should().BeEmpty("a signed-out phone must never keep the account's notifications");
        (await Reload(user)).PushToken.Should().BeNull();
    }

    [Fact]
    public async Task ASecondAccountSigningInOnTheSamePhone_TakesThePhone_AndTheFirstKeepsItsOtherDevice()
    {
        var first = await NewUser("first@example.test");
        var second = await NewUser("second@example.test");
        await _users.UpdatePushTokenAsync(first.Id, PhoneA, "first-on-a");
        await _users.UpdatePushTokenAsync(first.Id, PhoneB, "first-on-b");

        await _users.UpdatePushTokenAsync(second.Id, PhoneB, "second-on-b");

        (await _context.DevicePushTokens.SingleAsync(d => d.Token == PhoneB)).UserId.Should().Be(second.Id);
        (await Reload(first)).PushToken.Should().Be(PhoneA);
        (await Reload(second)).PushToken.Should().Be(PhoneB);
    }

    [Fact]
    public async Task ChangingThePassword_KeepsThisDevice_AndDropsTheOthers()
    {
        var user = await NewUser("changer@example.test");
        await _users.UpdatePushTokenAsync(user.Id, PhoneA, "session-a");
        await _users.UpdatePushTokenAsync(user.Id, PhoneB, "session-b");

        var newToken = await _auth.ChangePasswordAsync(
            user.Id, new ChangePasswordRequest("Old-Barn-Pass-4", "New-Rink-Pass-9"), currentTokenId: "session-a");

        var remaining = await _context.DevicePushTokens.SingleAsync(d => d.UserId == user.Id);
        remaining.Token.Should().Be(PhoneA);
        var newTokenId = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(newToken).Id;
        remaining.SessionId.Should().Be(newTokenId, "logging out with the new token must still find this device");
    }

    [Fact]
    public async Task ANotification_GoesToEveryDeviceOfTheAccount_InRequestsOfAtMost100()
    {
        // 250 accounts, the first with a second phone: 251 messages in 3 requests
        var tokens = new List<string>();
        for (var i = 0; i < 250; i++)
        {
            var user = new User { Email = $"u{i}@example.test", FirstName = "U", LastName = $"{i}", PushToken = $"ExponentPushToken[u{i}]" };
            _context.Users.Add(user);
            _context.DevicePushTokens.Add(new DevicePushToken { UserId = user.Id, Token = user.PushToken });
            if (i == 0) _context.DevicePushTokens.Add(new DevicePushToken { UserId = user.Id, Token = "ExponentPushToken[u0-tablet]" });
            tokens.Add(user.PushToken);
        }
        await _context.SaveChangesAsync();

        var handler = new RecordingHandler();
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("ExpoPush")).Returns(new HttpClient(handler));
        var sender = new NotificationService(
            _context, new ConfigurationBuilder().Build(), Mock.Of<ILogger<NotificationService>>(),
            factory.Object, Mock.Of<INotificationPersistenceService>());

        await sender.SendBatchPushNotificationsAsync(tokens, "Title", "Body");

        handler.BatchSizes.Should().Equal(100, 100, 51);
        handler.Recipients.Should().OnlyHaveUniqueItems().And.Contain("ExponentPushToken[u0-tablet]");
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<int> BatchSizes { get; } = new();
        public List<string> Recipients { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            BatchSizes.Add(body.RootElement.GetArrayLength());
            Recipients.AddRange(body.RootElement.EnumerateArray().Select(m => m.GetProperty("to").GetString()!));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[]}") };
        }
    }

    // ------------------------------------------------------- deleting an account

    [Fact]
    public async Task DeletingAnAccount_KeepsWhoTheyWere_AndRemovesHowToReachThem()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner);
        var user = await NewUser("leaver@example.test", "Lee", "Leaver");
        user.PhoneNumber = "2055550100";
        user.VenmoHandle = "lee-leaver";
        user.Role = "Organizer";
        await Join(org, user, admin: true);
        _context.OrganizationAutoRosterMembers.Add(new OrganizationAutoRosterMember { OrganizationId = org.Id, UserId = user.Id });
        await _context.SaveChangesAsync();
        await _users.UpdatePushTokenAsync(user.Id, PhoneA, "session-a");
        var played = await NewGame(owner, org, daysFromNow: -3);
        var upcoming = await NewGame(owner, org, daysFromNow: 3);
        await SignUp(played, user);
        await SignUp(upcoming, user);
        var versionBefore = user.TokenVersion;

        await _users.DeleteAccountAsync(user.Id);

        var after = await Reload(user);
        after.IsActive.Should().BeFalse();
        (after.Email, after.FirstName, after.LastName).Should().Be(("leaver@example.test", "Lee", "Leaver"));
        (after.PhoneNumber, after.VenmoHandle, after.PushToken).Should().Be((null, null, null));
        after.Role.Should().Be("Player");
        after.TokenVersion.Should().BeGreaterThan(versionBefore);
        _context.DevicePushTokens.Should().BeEmpty();

        // Membership stays; what an admin granted does not
        (await _context.OrganizationSubscriptions.AnyAsync(s => s.UserId == user.Id)).Should().BeTrue();
        (await _context.OrganizationAdmins.AnyAsync(a => a.UserId == user.Id)).Should().BeFalse();
        (await _context.OrganizationAutoRosterMembers.AnyAsync(m => m.UserId == user.Id)).Should().BeFalse();

        // The game they played keeps them; the one not yet played lets them go
        (await StatusOf(played, user)).Should().Be("Registered");
        (await StatusOf(upcoming, user)).Should().Be("Cancelled");
    }

    [Fact]
    public async Task ADeletedMember_IsNotListedOrCounted_ButTheirMembershipIsStillThere()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner);
        var stays = await NewUser("stays@example.test");
        var leaves = await NewUser("leaves@example.test");
        await Join(org, stays);
        await Join(org, leaves);

        await _users.DeleteAccountAsync(leaves.Id);

        var members = await _organizations.GetMembersAsync(org.Id, owner.Id);
        members.Select(m => m.Id).Should().BeEquivalentTo(new[] { owner.Id, stays.Id });
        (await _organizations.GetByIdAsync(org.Id, owner.Id))!.SubscriberCount.Should().Be(2);
        (await _context.OrganizationSubscriptions.CountAsync(s => s.OrganizationId == org.Id)).Should().Be(3);
    }

    [Fact]
    public async Task TheOnlyAdminOfAnOrganization_CannotDeleteTheirAccount_UntilSomeoneElseCanRunIt()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner, "Night Owls");

        var act = () => _users.DeleteAccountAsync(owner.Id);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(UserService.OnlyAdminMessage("Night Owls"));
        (await Reload(owner)).IsActive.Should().BeTrue();

        var second = await NewUser("second@example.test");
        await Join(org, second, admin: true);
        await _users.DeleteAccountAsync(owner.Id);
        (await Reload(owner)).IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task SigningUpAgainWithTheSameEmail_BringsTheDeletedAccountBack_WithItsHistory()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner);
        var user = await NewUser("Returner@Example.test", "Remy", "Returner");
        await Join(org, user);
        var played = await NewGame(owner, org, daysFromNow: -3);
        await SignUp(played, user);
        await _users.DeleteAccountAsync(user.Id);
        var deletedVersion = (await Reload(user)).TokenVersion;

        // Different capitals, a new password and a new name
        var response = await _auth.RegisterAsync(new RegisterRequest(
            "returner@example.test", "Fresh-Ice-Pass-3", "Remy", "Returner-Smith", "2055550111", null, null));

        response.User.Id.Should().Be(user.Id, "the same account comes back; a second one is not created");
        (await _context.Users.CountAsync(u => u.Email.ToLower() == "returner@example.test")).Should().Be(1);
        var after = await Reload(user);
        after.IsActive.Should().BeTrue();
        after.LastName.Should().Be("Returner-Smith");
        after.PhoneNumber.Should().Be("2055550111");
        after.TokenVersion.Should().BeGreaterThan(deletedVersion, "nothing issued before the deletion may work again");
        (await _organizations.GetMembersAsync(org.Id, owner.Id)).Should().Contain(m => m.Id == user.Id);
        (await StatusOf(played, user)).Should().Be("Registered");

        // The new password signs in; the old one does not
        (await _auth.LoginAsync(new LoginRequest("returner@example.test", "Fresh-Ice-Pass-3"))).Token.Should().NotBeEmpty();
        await FluentActions.Awaiting(() => _auth.LoginAsync(new LoginRequest("returner@example.test", "Old-Barn-Pass-4")))
            .Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task SigningUpWithTheEmailOfAnActiveAccountOrAGuest_IsStillRefused()
    {
        await NewUser("active@example.test");
        await NewUser("guest@example.test", ghost: true);

        foreach (var email in new[] { "active@example.test", "ACTIVE@example.test", "guest@example.test" })
        {
            var act = () => _auth.RegisterAsync(new RegisterRequest(email, "Fresh-Ice-Pass-3", "A", "B", null, null, null));
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("User with this email already exists");
        }
    }

    [Fact]
    public async Task ADeletedAccount_CannotSignIn_AndCannotBePutOnAGame()
    {
        var owner = await NewUser("owner@example.test");
        var user = await NewUser("gone@example.test");
        await _users.DeleteAccountAsync(user.Id);
        var game = await NewGame(owner);

        await FluentActions.Awaiting(() => _auth.LoginAsync(new LoginRequest("gone@example.test", "Old-Barn-Pass-4")))
            .Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("This account has been deleted");
        await FluentActions.Awaiting(() => _events.AddUserToWaitlistAsync(game.Id, user.Id, owner.Id, "Skater"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("User not found");
    }

    // ------------------------------------------------------- removing a member

    [Fact]
    public async Task RemovingAMember_TakesTheirAdminRoleAutoRosterSpotAndUpcomingSignUps_ButNotGamesPlayed()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner);
        var otherOrg = await NewOrg(owner, "Day Hawks");
        var member = await NewUser("member@example.test");
        await Join(org, member, admin: true);
        await Join(otherOrg, member);
        _context.OrganizationAutoRosterMembers.Add(new OrganizationAutoRosterMember { OrganizationId = org.Id, UserId = member.Id });
        await _context.SaveChangesAsync();
        var played = await NewGame(owner, org, daysFromNow: -3);
        var upcoming = await NewGame(owner, org, daysFromNow: 3);
        var waitlisted = await NewGame(owner, org, daysFromNow: 5);
        var elsewhere = await NewGame(owner, otherOrg, daysFromNow: 4);
        await SignUp(played, member);
        await SignUp(upcoming, member);
        await SignUp(waitlisted, member, status: "Waitlisted", payment: "Pending", waitlistPosition: 1);
        await SignUp(elsewhere, member);

        (await _organizations.RemoveMemberAsync(org.Id, member.Id, owner.Id)).Should().BeTrue();

        (await _context.OrganizationSubscriptions.AnyAsync(s => s.OrganizationId == org.Id && s.UserId == member.Id)).Should().BeFalse();
        (await _context.OrganizationAdmins.AnyAsync(a => a.OrganizationId == org.Id && a.UserId == member.Id)).Should().BeFalse();
        (await _context.OrganizationAutoRosterMembers.AnyAsync(m => m.UserId == member.Id)).Should().BeFalse();
        (await StatusOf(played, member)).Should().Be("Registered");
        (await StatusOf(upcoming, member)).Should().Be("Cancelled");
        (await StatusOf(waitlisted, member)).Should().Be("Cancelled");
        (await StatusOf(elsewhere, member)).Should().Be("Registered", "another organization's games are not this admin's to cancel");
        (await _context.OrganizationSubscriptions.AnyAsync(s => s.OrganizationId == otherOrg.Id && s.UserId == member.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task RemovingTheOnlyAdmin_IsRefused_AndChangesNothing()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner);
        var upcoming = await NewGame(owner, org, daysFromNow: 3);
        await SignUp(upcoming, owner);

        var act = () => _organizations.RemoveMemberAsync(org.Id, owner.Id, owner.Id);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(OrganizationService.LastAdminMessage);
        (await _adminService.IsUserAdminAsync(org.Id, owner.Id)).Should().BeTrue();
        (await StatusOf(upcoming, owner)).Should().Be("Registered");
    }

    // ------------------------------------------------- deleting an organization

    [Fact]
    public async Task AnOrganizationWithUpcomingGames_CannotBeDeleted_UntilTheyAreCancelled()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner);
        await NewGame(owner, org, daysFromNow: -3);
        var upcoming = await NewGame(owner, org, daysFromNow: 3);

        var act = () => _organizations.DeleteAsync(org.Id, owner.Id);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(OrganizationService.UpcomingGamesMessage);
        (await _context.Organizations.SingleAsync(o => o.Id == org.Id)).IsActive.Should().BeTrue();

        (await _events.DeleteAsync(upcoming.Id, owner.Id)).Should().BeTrue();
        (await _organizations.DeleteAsync(org.Id, owner.Id)).Should().BeTrue("only played and cancelled games are left");
    }

    // ------------------------------------------------------ cancelling a game

    [Fact]
    public async Task CancellingAGame_TellsEveryoneRegisteredOrWaitlisted_ExceptWhoCancelledAndGuests()
    {
        var owner = await NewUser("owner@example.test");
        var game = await NewGame(owner);
        var rostered = await NewUser("rostered@example.test");
        var waiting = await NewUser("waiting@example.test");
        var dropped = await NewUser("dropped@example.test");
        var guest = await NewUser("guest@example.test", ghost: true);
        await SignUp(game, owner);
        await SignUp(game, rostered);
        await SignUp(game, waiting, status: "Waitlisted", payment: "Pending", waitlistPosition: 1);
        await SignUp(game, dropped, status: "Cancelled");
        await SignUp(game, guest);

        await _events.DeleteAsync(game.Id, owner.Id);

        NotifiedUserIds("event_cancelled").Should().BeEquivalentTo(new[] { rostered.Id, waiting.Id });

        // Cancelling it again says nothing more
        await _events.DeleteAsync(game.Id, owner.Id);
        NotifiedUserIds("event_cancelled").Should().HaveCount(2);
    }

    [Fact]
    public async Task CancellingThroughAnEdit_TellsThePlayersToo_AndCancellingADraftTellsNobody()
    {
        var owner = await NewUser("owner@example.test");
        var player = await NewUser("player@example.test");
        var game = await NewGame(owner);
        var draft = await NewGame(owner, status: "Draft");
        await SignUp(game, player);
        await SignUp(draft, player);

        await _events.DeleteAsync(draft.Id, owner.Id);
        NotifiedUserIds("event_cancelled").Should().BeEmpty("players never saw the draft");

        await _events.UpdateAsync(game.Id, new UpdateEventRequest(null, null, null, null, null, null, null, null, "Cancelled", null, null, null), owner.Id);
        NotifiedUserIds("event_cancelled").Should().Equal(player.Id);
    }

    [Fact]
    public async Task TheRegistrationDeadline_CanBeRemoved_ByAManagerOnly()
    {
        var owner = await NewUser("owner@example.test");
        var stranger = await NewUser("stranger@example.test");
        var game = await NewGame(owner);
        game.RegistrationDeadline = DateTime.UtcNow.AddDays(-1);
        await _context.SaveChangesAsync();

        // An edit that says nothing about the deadline leaves it (unchanged behaviour)
        await _events.UpdateAsync(game.Id, new UpdateEventRequest("Renamed", null, null, null, null, null, null, null, null, null, null, null), owner.Id);
        (await _context.Events.AsNoTracking().SingleAsync(e => e.Id == game.Id)).RegistrationDeadline.Should().NotBeNull();

        (await _events.ClearRegistrationDeadlineAsync(game.Id, stranger.Id)).Should().BeNull();
        (await _context.Events.AsNoTracking().SingleAsync(e => e.Id == game.Id)).RegistrationDeadline.Should().NotBeNull();

        var dto = await _events.ClearRegistrationDeadlineAsync(game.Id, owner.Id);
        dto!.RegistrationDeadline.Should().BeNull();
        (await _context.Events.AsNoTracking().SingleAsync(e => e.Id == game.Id)).RegistrationDeadline.Should().BeNull();
    }

    // -------------------------------------------------------- who runs a game

    [Fact]
    public async Task ANewWaitlistSignUp_IsAnnouncedToEveryAdminOfTheOrganization_NotOnlyTheCreator()
    {
        var creator = await NewUser("creator@example.test");
        var coAdmin = await NewUser("co-admin@example.test");
        var noDevice = await NewUser("no-device@example.test");
        var player = await NewUser("player@example.test");
        var org = await NewOrg(creator);
        await Join(org, coAdmin, admin: true);
        await Join(org, noDevice, admin: true);
        await Join(org, player);
        creator.PushToken = PhoneA;
        coAdmin.PushToken = PhoneB;
        await _context.SaveChangesAsync();
        var game = await NewGame(creator, org);

        var result = await _events.RegisterAsync(game.Id, player.Id);

        result.Status.Should().Be("Waitlisted", "a paid game holds everyone on the waitlist until payment is verified");
        NotifiedUserIds("waitlist_signup").Should().BeEquivalentTo(new[] { creator.Id, coAdmin.Id });
    }

    [Fact]
    public async Task AStandaloneGame_StillAnnouncesToItsCreatorAlone()
    {
        var creator = await NewUser("creator@example.test");
        var player = await NewUser("player@example.test");
        creator.PushToken = PhoneA;
        await _context.SaveChangesAsync();
        var game = await NewGame(creator);

        await _events.RegisterAsync(game.Id, player.Id);

        NotifiedUserIds("waitlist_signup").Should().Equal(creator.Id);
    }

    // ------------------------------------------------ coming off the waitlist

    [Fact]
    public async Task ASpotGoesToTheFirstVerifiedPlayerInTheOrganizersOrder_NotTheEarliestSignUp()
    {
        var owner = await NewUser("owner@example.test");
        var game = await NewGame(owner, maxPlayers: 1);
        var leaving = await NewUser("leaving@example.test");
        var earlyButSecond = await NewUser("early@example.test");
        var lateButFirst = await NewUser("late@example.test");
        var unpaidAtTheFront = await NewUser("unpaid@example.test");
        await SignUp(game, leaving);
        await SignUp(game, unpaidAtTheFront, "Waitlisted", payment: "Pending", waitlistPosition: 1, registeredAt: DateTime.UtcNow.AddDays(-3));
        await SignUp(game, lateButFirst, "Waitlisted", waitlistPosition: 2, registeredAt: DateTime.UtcNow.AddHours(-1));
        await SignUp(game, earlyButSecond, "Waitlisted", waitlistPosition: 3, registeredAt: DateTime.UtcNow.AddDays(-2));

        await _events.CancelRegistrationAsync(game.Id, leaving.Id);

        (await StatusOf(game, lateButFirst)).Should().Be("Registered");
        (await StatusOf(game, earlyButSecond)).Should().Be("Waitlisted");
        (await StatusOf(game, unpaidAtTheFront)).Should().Be("Waitlisted", "only verified payment is promoted automatically");
    }

    [Fact]
    public async Task ASkaterLeaving_DoesNotPullInAGoalie_AndAGoalieLeavingDoesNotPullInASkater()
    {
        var owner = await NewUser("owner@example.test");
        var game = await NewGame(owner, maxPlayers: 1);
        var skater = await NewUser("skater@example.test");
        var goalie = await NewUser("goalie@example.test");
        var waitingGoalie = await NewUser("waiting-goalie@example.test");
        var waitingSkater = await NewUser("waiting-skater@example.test");
        await SignUp(game, skater);
        await SignUp(game, goalie, position: "Goalie");
        await SignUp(game, waitingGoalie, "Waitlisted", position: "Goalie", waitlistPosition: 1);
        await SignUp(game, waitingSkater, "Waitlisted", waitlistPosition: 2);

        await _events.CancelRegistrationAsync(game.Id, skater.Id);
        (await StatusOf(game, waitingSkater)).Should().Be("Registered", "the open spot is a skater's");
        (await StatusOf(game, waitingGoalie)).Should().Be("Waitlisted");

        await _events.CancelRegistrationAsync(game.Id, goalie.Id);
        (await StatusOf(game, waitingGoalie)).Should().Be("Registered", "now a goalie's spot is open");
    }

    [Fact]
    public async Task RaisingMaxPlayers_PromotesNobody()
    {
        var owner = await NewUser("owner@example.test");
        var game = await NewGame(owner, maxPlayers: 1);
        var rostered = await NewUser("rostered@example.test");
        var waiting = await NewUser("waiting@example.test");
        await SignUp(game, rostered);
        await SignUp(game, waiting, "Waitlisted", waitlistPosition: 1);

        await _events.UpdateAsync(game.Id, new UpdateEventRequest(null, null, null, null, null, 5, null, null, null, null, null, null), owner.Id);

        (await StatusOf(game, waiting)).Should().Be("Waitlisted", "the organizer decides who fills added spots");
    }

    [Fact]
    public async Task SigningUpAgainAfterDropping_StartsPaymentOver()
    {
        var owner = await NewUser("owner@example.test");
        var player = await NewUser("player@example.test");
        var game = await NewGame(owner);
        await SignUp(game, player, payment: "Verified");
        await _events.CancelRegistrationAsync(game.Id, player.Id);

        await _events.RegisterAsync(game.Id, player.Id);

        _context.ChangeTracker.Clear();
        var registration = await _context.EventRegistrations.SingleAsync(r => r.EventId == game.Id && r.UserId == player.Id);
        (registration.Status, registration.PaymentStatus).Should().Be(("Waitlisted", "Pending"));
    }

    // ------------------------------------------------- history of deleted accounts

    [Fact]
    public async Task APastGame_LinksToADeletedAccount_InsteadOfSkippingIt()
    {
        var owner = await NewUser("owner@example.test");
        var org = await NewOrg(owner);
        var gone = await NewUser("gone@example.test");
        await Join(org, gone);
        await _users.DeleteAccountAsync(gone.Id);
        var pastGames = new PastGameService(_context, _adminService, Mock.Of<ILogger<PastGameService>>());

        var response = await pastGames.CreatePastGameAsync(org.Id, new CreatePastGameRequest(
            "Old Game", null, new DateTime(2026, 11, 23, 1, 0, 0, DateTimeKind.Utc), 60, "Rink", null, "2026-11-22_main",
            new List<PastGameRosterEntry> { new(gone.Id, "Black", "Skater"), new(owner.Id, "White", "Skater") }), owner.Id);

        response!.SkippedUserIds.Should().BeEmpty();
        (await _context.EventRegistrations.CountAsync(r => r.EventId == response.EventId && r.Status == "Registered")).Should().Be(2);
    }
}
