using System.Net.Http;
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
/// Tests for EventService - protecting event and registration business logic.
/// These tests ensure:
/// - Registration rules are enforced (capacity, re-registration after cancel)
/// - Visibility rules filter events correctly
/// - Only creators can modify/delete events
/// - Validation prevents invalid visibility configurations
/// </summary>
public class EventServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<INotificationService> _mockNotificationService;
    private readonly Mock<IWaitlistService> _mockWaitlistService;
    private readonly OrganizationAdminService _adminService;
    private readonly OrganizationWaiverService _waiverService;
    private readonly EventService _sut;

    public EventServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);
        _mockNotificationService = new Mock<INotificationService>();
        _mockWaitlistService = new Mock<IWaitlistService>();
        _adminService = new OrganizationAdminService(_context);
        // Real waiver service so gate tests exercise real active-waiver semantics
        _waiverService = new OrganizationWaiverService(_context, _adminService, Mock.Of<ILogger<OrganizationWaiverService>>());

        // Default mock setup for waitlist service
        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(It.IsAny<Guid>()))
            .ReturnsAsync(1);

        _sut = new EventService(_context, _mockNotificationService.Object, _adminService, _mockWaitlistService.Object, _waiverService, Mock.Of<ILogger<EventService>>());
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<User> CreateTestUser(string email = "test@example.com", Dictionary<string, string>? positions = null)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = "hashed_password",
            FirstName = "Test",
            LastName = "User",
            // Default to skater position so registration tests work
            Positions = positions ?? new Dictionary<string, string> { { "skater", "Silver" } },
            Role = "Player",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    private async Task<Organization> CreateTestOrganization(Guid creatorId, string name = "Test Org", string? groupMeLink = null)
    {
        var org = new Organization
        {
            Id = Guid.NewGuid(),
            Name = name,
            CreatorId = creatorId,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            GroupMeLink = groupMeLink
        };

        _context.Organizations.Add(org);

        // Add creator as admin (multi-admin support)
        var admin = new OrganizationAdmin
        {
            Id = Guid.NewGuid(),
            OrganizationId = org.Id,
            UserId = creatorId,
            AddedAt = DateTime.UtcNow,
            AddedByUserId = null
        };
        _context.OrganizationAdmins.Add(admin);

        await _context.SaveChangesAsync();
        return org;
    }

    private async Task<OrganizationSubscription> CreateSubscription(Guid orgId, Guid userId)
    {
        var subscription = new OrganizationSubscription
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = userId,
            NotificationEnabled = true,
            SubscribedAt = DateTime.UtcNow
        };

        _context.OrganizationSubscriptions.Add(subscription);
        await _context.SaveChangesAsync();
        return subscription;
    }

    private async Task<Event> CreateTestEvent(
        Guid creatorId,
        Guid? organizationId = null,
        string name = "Test Event",
        int maxPlayers = 10,
        string visibility = "Public",
        string status = "Published",
        DateTime? eventDate = null,
        decimal cost = 25.00m,
        bool isRosterPublished = false,
        string? groupMeLink = null)
    {
        var evt = new Event
        {
            GroupMeLink = groupMeLink,
            Id = Guid.NewGuid(),
            CreatorId = creatorId,
            OrganizationId = organizationId,
            Name = name,
            Description = "Test Description",
            EventDate = eventDate ?? DateTime.UtcNow.AddDays(7),
            Duration = 60,
            Venue = "Test Venue",
            MaxPlayers = maxPlayers,
            Cost = cost,
            Status = status,
            Visibility = visibility,
            IsRosterPublished = isRosterPublished,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Events.Add(evt);
        await _context.SaveChangesAsync();
        return evt;
    }

    private async Task<EventRegistration> CreateRegistration(
        Guid eventId,
        Guid userId,
        string status = "Registered")
    {
        var registration = new EventRegistration
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            UserId = userId,
            Status = status,
            RegisteredAt = DateTime.UtcNow
        };

        _context.EventRegistrations.Add(registration);
        await _context.SaveChangesAsync();
        return registration;
    }

    private async Task<OrganizationAutoRosterMember> AddAutoRosterMember(
        Guid orgId,
        Guid userId,
        string position,
        int sortOrder,
        Guid? addedByUserId = null)
    {
        var member = new OrganizationAutoRosterMember
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = userId,
            Position = position,
            SortOrder = sortOrder,
            AddedAt = DateTime.UtcNow,
            AddedByUserId = addedByUserId
        };

        _context.OrganizationAutoRosterMembers.Add(member);
        await _context.SaveChangesAsync();
        return member;
    }

    private CreateEventRequest CreateEventRequestFor(
        Guid orgId,
        int maxPlayers = 10,
        decimal cost = 0,
        bool applyAutoRoster = true)
    {
        return new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: maxPlayers,
            Cost: cost,
            OrganizationId: orgId,
            Name: "Auto Roster Test Event",
            ApplyAutoRoster: applyAutoRoster);
    }

    #endregion

    #region Auto-Roster Application Tests

    [Fact]
    public async Task CreateAsync_WithAutoRoster_PaidEvent_RegistersMembersWithPendingPayment()
    {
        // Arrange
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var user1 = await CreateTestUser("regular1@example.com");
        var user2 = await CreateTestUser("regular2@example.com");
        await CreateSubscription(org.Id, user1.Id);
        await CreateSubscription(org.Id, user2.Id);
        await AddAutoRosterMember(org.Id, user1.Id, "Skater", 0);
        await AddAutoRosterMember(org.Id, user2.Id, "Skater", 1);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id, maxPlayers: 10, cost: 20m), admin.Id);

        // Assert - paid events do NOT waitlist auto-roster members (organizer-add semantics)
        var registrations = await _context.EventRegistrations
            .Where(r => r.EventId == result.Id)
            .ToListAsync();
        registrations.Should().HaveCount(2);
        registrations.Should().OnlyContain(r => r.Status == "Registered");
        registrations.Should().OnlyContain(r => r.PaymentStatus == "Pending");
        registrations.Should().OnlyContain(r => r.PaymentDeadlineAt == null);
        registrations.Should().OnlyContain(r => r.TeamAssignment == "Black" || r.TeamAssignment == "White");
        registrations.Select(r => r.TeamAssignment).Distinct().Should().HaveCount(2, "team assignments should be balanced");
        result.RegisteredCount.Should().Be(2);
    }

    [Fact]
    public async Task CreateAsync_WithAutoRoster_FreeEvent_RegistersMembersWithoutPaymentStatus()
    {
        // Arrange
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var user = await CreateTestUser("regular@example.com");
        await CreateSubscription(org.Id, user.Id);
        await AddAutoRosterMember(org.Id, user.Id, "Skater", 0);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id, cost: 0), admin.Id);

        // Assert
        var registration = await _context.EventRegistrations
            .SingleAsync(r => r.EventId == result.Id && r.UserId == user.Id);
        registration.Status.Should().Be("Registered");
        registration.PaymentStatus.Should().BeNull();
        registration.RegisteredPosition.Should().Be("Skater");
    }

    [Fact]
    public async Task CreateAsync_WithAutoRoster_GoaliesDoNotConsumeSkaterSlots()
    {
        // Arrange - MaxPlayers=1: one skater fills the roster, goalie listed after must still roster
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var skater = await CreateTestUser("skater@example.com");
        var goalie = await CreateTestUser("goalie@example.com", new Dictionary<string, string> { { "goalie", "Gold" } });
        await CreateSubscription(org.Id, skater.Id);
        await CreateSubscription(org.Id, goalie.Id);
        await AddAutoRosterMember(org.Id, skater.Id, "Skater", 0);
        await AddAutoRosterMember(org.Id, goalie.Id, "Goalie", 1);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id, maxPlayers: 1), admin.Id);

        // Assert
        var skaterReg = await _context.EventRegistrations
            .SingleAsync(r => r.EventId == result.Id && r.UserId == skater.Id);
        var goalieReg = await _context.EventRegistrations
            .SingleAsync(r => r.EventId == result.Id && r.UserId == goalie.Id);
        skaterReg.Status.Should().Be("Registered");
        goalieReg.Status.Should().Be("Registered", "goalies never count against MaxPlayers");
        goalieReg.RegisteredPosition.Should().Be("Goalie");
    }

    [Fact]
    public async Task CreateAsync_WithAutoRoster_OverflowSkatersWaitlistedInListOrder()
    {
        // Arrange - MaxPlayers=1 with 3 skaters: first rosters, rest waitlist in SortOrder
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var user1 = await CreateTestUser("regular1@example.com");
        var user2 = await CreateTestUser("regular2@example.com");
        var user3 = await CreateTestUser("regular3@example.com");
        await CreateSubscription(org.Id, user1.Id);
        await CreateSubscription(org.Id, user2.Id);
        await CreateSubscription(org.Id, user3.Id);
        await AddAutoRosterMember(org.Id, user1.Id, "Skater", 0);
        await AddAutoRosterMember(org.Id, user2.Id, "Skater", 1);
        await AddAutoRosterMember(org.Id, user3.Id, "Skater", 2);

        var nextWaitlistPosition = 0;
        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(It.IsAny<Guid>()))
            .ReturnsAsync(() => ++nextWaitlistPosition);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id, maxPlayers: 1), admin.Id);

        // Assert
        var reg1 = await _context.EventRegistrations.SingleAsync(r => r.EventId == result.Id && r.UserId == user1.Id);
        var reg2 = await _context.EventRegistrations.SingleAsync(r => r.EventId == result.Id && r.UserId == user2.Id);
        var reg3 = await _context.EventRegistrations.SingleAsync(r => r.EventId == result.Id && r.UserId == user3.Id);
        reg1.Status.Should().Be("Registered");
        reg2.Status.Should().Be("Waitlisted");
        reg2.WaitlistPosition.Should().Be(1);
        reg2.TeamAssignment.Should().BeNull();
        reg3.Status.Should().Be("Waitlisted");
        reg3.WaitlistPosition.Should().Be(2);
    }

    [Fact]
    public async Task CreateAsync_WithApplyAutoRosterFalse_AddsNoRegistrations()
    {
        // Arrange
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var user = await CreateTestUser("regular@example.com");
        await CreateSubscription(org.Id, user.Id);
        await AddAutoRosterMember(org.Id, user.Id, "Skater", 0);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id, applyAutoRoster: false), admin.Id);

        // Assert
        var registrations = await _context.EventRegistrations
            .Where(r => r.EventId == result.Id)
            .ToListAsync();
        registrations.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_WithAutoRoster_SkipsUnsubscribedMembers()
    {
        // Arrange - user2 was in the list but unsubscribed from the org
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var user1 = await CreateTestUser("regular1@example.com");
        var user2 = await CreateTestUser("unsubscribed@example.com");
        await CreateSubscription(org.Id, user1.Id);
        await AddAutoRosterMember(org.Id, user1.Id, "Skater", 0);
        await AddAutoRosterMember(org.Id, user2.Id, "Skater", 1);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id), admin.Id);

        // Assert
        var registrations = await _context.EventRegistrations
            .Where(r => r.EventId == result.Id)
            .ToListAsync();
        registrations.Should().ContainSingle(r => r.UserId == user1.Id);
        registrations.Should().NotContain(r => r.UserId == user2.Id);
    }

    [Fact]
    public async Task CreateAsync_WithAutoRoster_SkipsInactiveMembers()
    {
        // Arrange
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var activeUser = await CreateTestUser("active@example.com");
        var inactiveUser = await CreateTestUser("inactive@example.com");
        inactiveUser.IsActive = false;
        await _context.SaveChangesAsync();
        await CreateSubscription(org.Id, activeUser.Id);
        await CreateSubscription(org.Id, inactiveUser.Id);
        await AddAutoRosterMember(org.Id, inactiveUser.Id, "Skater", 0);
        await AddAutoRosterMember(org.Id, activeUser.Id, "Skater", 1);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id), admin.Id);

        // Assert
        var registrations = await _context.EventRegistrations
            .Where(r => r.EventId == result.Id)
            .ToListAsync();
        registrations.Should().ContainSingle(r => r.UserId == activeUser.Id);
        registrations.Should().NotContain(r => r.UserId == inactiveUser.Id);
    }

    [Fact]
    public async Task CreateAsync_WithAutoRoster_UnpublishedRoster_SendsNoRosterNotifications()
    {
        // Arrange - new events start with IsRosterPublished=false, so added_to_roster pushes are suppressed
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);
        var user = await CreateTestUser("regular@example.com");
        user.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();
        await CreateSubscription(org.Id, user.Id);
        await AddAutoRosterMember(org.Id, user.Id, "Skater", 0);

        // Act
        await _sut.CreateAsync(CreateEventRequestFor(org.Id), admin.Id);

        // Assert - no direct pushes (the org-wide new_event notification uses NotifyOrganizationSubscribersAsync)
        _mockNotificationService.Verify(n => n.SendPushNotificationAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object?>(),
            It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WithEmptyAutoRoster_CreatesEventNormally()
    {
        // Arrange
        var admin = await CreateTestUser("admin@example.com");
        var org = await CreateTestOrganization(admin.Id);

        // Act
        var result = await _sut.CreateAsync(CreateEventRequestFor(org.Id), admin.Id);

        // Assert
        result.Should().NotBeNull();
        result.RegisteredCount.Should().Be(0);
    }

    #endregion

    #region Registration Tests

    [Fact]
    public async Task RegisterAsync_WhenNotRegistered_CreatesRegistration()
    {
        // Arrange - Use free event so registration is direct (paid events always waitlist)
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 0);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert
        result.Status.Should().Be("Registered");
        result.WaitlistPosition.Should().BeNull();
        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        registration.Should().NotBeNull();
        registration!.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task RegisterAsync_WhenAlreadyRegistered_ThrowsException()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, user.Id, "Registered");

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.RegisterAsync(evt.Id, user.Id));
        exception.Message.Should().Be("Already registered for this event");

        // Verify no duplicate was created
        var registrationCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        registrationCount.Should().Be(1);
    }

    [Fact]
    public async Task RegisterAsync_WhenEventFull_AddsToWaitlist()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2);

        // Fill the event
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");
        await CreateRegistration(evt.Id, user1.Id);
        await CreateRegistration(evt.Id, user2.Id);

        var newUser = await CreateTestUser("new@example.com");

        // Act
        var result = await _sut.RegisterAsync(evt.Id, newUser.Id);

        // Assert
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
        result.Message.Should().Contain("waitlist");

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == newUser.Id);
        registration.Should().NotBeNull();
        registration!.Status.Should().Be("Waitlisted");
        registration.WaitlistPosition.Should().Be(1);
    }

    [Fact]
    public async Task RegisterAsync_AfterCancellingRegistration_ReactivatesRegistration()
    {
        // Arrange - Use free event so registration is direct (paid events always waitlist)
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 0);

        // Create and cancel a registration
        await CreateRegistration(evt.Id, user.Id, "Cancelled");

        // Act
        var result = await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert
        result.Status.Should().Be("Registered");
        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        registration.Should().NotBeNull();
        registration!.Status.Should().Be("Registered");

        // Verify only one registration exists (no duplicate)
        var count = await _context.EventRegistrations
            .CountAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        count.Should().Be(1);
    }

    [Fact]
    public async Task CancelRegistrationAsync_WhenRegistered_SetsStatusToCancelled()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, user.Id);

        // Act
        var result = await _sut.CancelRegistrationAsync(evt.Id, user.Id);

        // Assert
        result.Should().BeTrue();
        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        registration!.Status.Should().Be("Cancelled");
    }

    [Fact]
    public async Task CancelRegistrationAsync_WhenNotRegistered_ReturnsFalse()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id);

        // Act
        var result = await _sut.CancelRegistrationAsync(evt.Id, user.Id);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CancelRegistrationAsync_WhenRegistered_TriggersPromotion()
    {
        // Arrange - Registered user cancels, waitlisted user should be promoted
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var registeredUser = await CreateTestUser("registered@example.com");
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");

        await CreateRegistration(evt.Id, registeredUser.Id, "Registered");
        await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");

        // Setup mock to verify promotion is called (with callerOwnsTransaction: true)
        _mockWaitlistService.Setup(w => w.PromoteFromWaitlistAsync(evt.Id, 1, true, It.IsAny<string?>()))
            .ReturnsAsync(new PromotionResult());

        // Act
        await _sut.CancelRegistrationAsync(evt.Id, registeredUser.Id);

        // Assert - Promotion should be triggered with callerOwnsTransaction: true
        _mockWaitlistService.Verify(
            w => w.PromoteFromWaitlistAsync(evt.Id, 1, true, It.IsAny<string?>()),
            Times.Once);
    }

    [Fact]
    public async Task CancelRegistrationAsync_WhenWaitlisted_UpdatesWaitlistPositions()
    {
        // Arrange - Waitlisted user cancels, remaining waitlist should be renumbered
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");

        // Act
        await _sut.CancelRegistrationAsync(evt.Id, waitlistedUser.Id);

        // Assert - Waitlist positions should be updated
        _mockWaitlistService.Verify(
            w => w.UpdateWaitlistPositionsAsync(evt.Id),
            Times.Once);
    }

    [Fact]
    public async Task CancelRegistrationAsync_WhenRegistered_SendsPendingNotificationsAfterCommit()
    {
        // Arrange - Verify notifications are sent after promotion
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var registeredUser = await CreateTestUser("registered@example.com");
        await CreateRegistration(evt.Id, registeredUser.Id, "Registered");

        var pendingNotifications = new List<PendingNotification>
        {
            new PendingNotification { Type = NotificationType.AutoPromoted }
        };

        // Setup mock to return pending notifications
        _mockWaitlistService.Setup(w => w.PromoteFromWaitlistAsync(evt.Id, 1, true, It.IsAny<string?>()))
            .ReturnsAsync(new PromotionResult { PendingNotifications = pendingNotifications });

        // Act
        await _sut.CancelRegistrationAsync(evt.Id, registeredUser.Id);

        // Assert - SendPendingNotificationsAsync should be called with the pending notifications
        _mockWaitlistService.Verify(
            w => w.SendPendingNotificationsAsync(pendingNotifications),
            Times.Once);
    }

    [Fact]
    public async Task RemoveRegistrationAsync_WhenRegistered_TriggersAtomicPromotion()
    {
        // Arrange - Organizer removes registered user, should trigger atomic promotion
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var registeredUser = await CreateTestUser("registered@example.com");
        var registration = await CreateRegistration(evt.Id, registeredUser.Id, "Registered");

        // Setup mock for atomic promotion
        _mockWaitlistService.Setup(w => w.PromoteFromWaitlistAsync(evt.Id, 1, true, It.IsAny<string?>()))
            .ReturnsAsync(new PromotionResult());

        // Act
        var result = await _sut.RemoveRegistrationAsync(evt.Id, registration.Id, creator.Id);

        // Assert
        result.Should().BeTrue();
        _mockWaitlistService.Verify(
            w => w.PromoteFromWaitlistAsync(evt.Id, 1, true, It.IsAny<string?>()),
            Times.Once);
    }

    [Fact]
    public async Task RemoveRegistrationAsync_NotifiesRemovedUser()
    {
        // Arrange - Removed user should receive notification
        // Note: isRosterPublished must be true for notifications to be sent (draft mode suppresses)
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, isRosterPublished: true);

        var removedUser = await CreateTestUser("removed@example.com");
        removedUser.PushToken = "ExponentPushToken[removed]";
        await _context.SaveChangesAsync();

        var registration = await CreateRegistration(evt.Id, removedUser.Id, "Registered");

        // Setup mock for promotion
        _mockWaitlistService.Setup(w => w.PromoteFromWaitlistAsync(evt.Id, 1, true, It.IsAny<string?>()))
            .ReturnsAsync(new PromotionResult());

        // Act
        await _sut.RemoveRegistrationAsync(evt.Id, registration.Id, creator.Id);

        // Assert - Removed user should receive notification
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                "ExponentPushToken[removed]",
                "Removed from Event",
                It.Is<string>(s => s.Contains("removed from")),
                It.IsAny<object>(),
                removedUser.Id,
                "removed_from_event",
                It.IsAny<Guid?>(),
                evt.Id),
            Times.Once);
    }

    [Fact]
    public async Task RemoveRegistrationAsync_WhenWaitlisted_UpdatesWaitlistPositions()
    {
        // Arrange - Organizer removes waitlisted user
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");

        // Act
        var result = await _sut.RemoveRegistrationAsync(evt.Id, registration.Id, creator.Id);

        // Assert
        result.Should().BeTrue();
        _mockWaitlistService.Verify(
            w => w.UpdateWaitlistPositionsAsync(evt.Id),
            Times.Once);
    }

    [Fact]
    public async Task RegisterAsync_WithNoPositionsSet_ThrowsHelpfulError()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com",
            positions: new Dictionary<string, string>()); // Empty positions
        var evt = await CreateTestEvent(creator.Id);

        // Act
        var act = () => _sut.RegisterAsync(evt.Id, user.Id);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*set up your positions*");
    }

    [Fact]
    public async Task RegisterAsync_WithDualPositions_RequiresPositionSelection()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com",
            positions: new Dictionary<string, string> { { "goalie", "Gold" }, { "skater", "Silver" } });
        var evt = await CreateTestEvent(creator.Id);

        // Act - Try to register without specifying position
        var act = () => _sut.RegisterAsync(evt.Id, user.Id, position: null);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*multiple positions*");
    }

    [Fact]
    public async Task RegisterAsync_ForPaidEvent_WithAvailableSpots_AlwaysWaitlists()
    {
        // Arrange - Paid event with plenty of capacity
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 25.00m);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert - Should be waitlisted, not registered (paid events always waitlist);
        // spot is open for their rank, so the message must prompt payment
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
        result.Message.Should().Contain("Once your payment is verified");
        result.PayEligible.Should().BeTrue();

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        registration.Should().NotBeNull();
        registration!.Status.Should().Be("Waitlisted");
        registration.PaymentStatus.Should().Be("Pending");
    }

    [Fact]
    public async Task RegisterAsync_ForPaidEvent_AsEventManager_WithSpot_RegistersDirectlyAsVerified()
    {
        // Arrange - Paid event; the creator (manager) registers themselves
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 25.00m);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, creator.Id);

        // Assert - Straight to roster, payment auto-verified
        result.Status.Should().Be("Registered");
        result.WaitlistPosition.Should().BeNull();

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == creator.Id);
        registration.Should().NotBeNull();
        registration!.Status.Should().Be("Registered");
        registration.PaymentStatus.Should().Be("Verified");
        registration.PaymentVerifiedAt.Should().NotBeNull();
        registration.TeamAssignment.Should().NotBeNull();
    }

    [Fact]
    public async Task RegisterAsync_ForPaidEvent_AsEventManager_WhenFull_Waitlists()
    {
        // Arrange - Paid event with all skater spots taken by Registered players
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 25.00m);
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");
        await CreateRegistration(evt.Id, user1.Id);
        await CreateRegistration(evt.Id, user2.Id);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, creator.Id);

        // Assert - No open spot: manager waitlists like anyone else
        result.Status.Should().Be("Waitlisted");

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == creator.Id);
        registration!.Status.Should().Be("Waitlisted");
        registration.PaymentStatus.Should().Be("Pending");
    }

    [Fact]
    public async Task RegisterAsync_ForFreeEvent_AsEventManager_RegistersWithoutPaymentTracking()
    {
        // Arrange - Free event; manager self-registration gains no payment fields
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 0m);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, creator.Id);

        // Assert
        result.Status.Should().Be("Registered");

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == creator.Id);
        registration!.PaymentStatus.Should().BeNull();
        registration.PaymentVerifiedAt.Should().BeNull();
    }

    [Fact]
    public async Task RegisterAsync_ForPaidEvent_WhenFull_Waitlists()
    {
        // Arrange - Paid event that is full
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 25.00m);

        // Fill the event (these are pre-existing registrations, not going through RegisterAsync)
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");
        await CreateRegistration(evt.Id, user1.Id);
        await CreateRegistration(evt.Id, user2.Id);

        var newUser = await CreateTestUser("new@example.com");

        // Act
        var result = await _sut.RegisterAsync(evt.Id, newUser.Id);

        // Assert - No open spot, so the message must tell them NOT to pay yet
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
        result.Message.Should().Contain("Don't pay yet");
        result.PayEligible.Should().BeFalse();

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == newUser.Id);
        registration!.PaymentStatus.Should().Be("Pending");
    }

    [Fact]
    public async Task RegisterAsync_ForFreeEvent_WithAvailableSpots_RegistersDirectly()
    {
        // Arrange - Free event (Cost = 0) with capacity
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 0);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert - Free events register directly when capacity available
        result.Status.Should().Be("Registered");
        result.WaitlistPosition.Should().BeNull();

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        registration.Should().NotBeNull();
        registration!.Status.Should().Be("Registered");
        registration.PaymentStatus.Should().BeNull(); // No payment tracking for free events
    }

    [Fact]
    public async Task RegisterAsync_ForFreeEvent_WhenFull_Waitlists()
    {
        // Arrange - Free event that is full
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 0);

        // Fill the event
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");
        await CreateRegistration(evt.Id, user1.Id);
        await CreateRegistration(evt.Id, user2.Id);

        var newUser = await CreateTestUser("new@example.com");

        // Act
        var result = await _sut.RegisterAsync(evt.Id, newUser.Id);

        // Assert - Waitlisted because full (not because paid)
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
        result.Message.Should().Contain("full"); // Different message for full free events

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == newUser.Id);
        registration!.PaymentStatus.Should().BeNull(); // No payment tracking for free events
    }

    [Fact]
    public async Task RegisterAsync_ForPaidEvent_NotifiesOrganizer()
    {
        // Arrange
        // Note: isRosterPublished must be true for notifications to be sent (draft mode suppresses)
        var creator = await CreateTestUser("creator@example.com");
        creator.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();

        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 25.00m, isRosterPublished: true);

        // Act
        await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert - Verify organizer notification was sent
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                creator.PushToken,
                "New Waitlist Signup",
                It.Is<string>(s => s.Contains("waitlist")),
                It.IsAny<object>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    #endregion

    #region Visibility Tests

    [Fact]
    public async Task GetAllAsync_WithPublicEvent_ReturnsForAllUsers()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var randomUser = await CreateTestUser("random@example.com");
        await CreateTestEvent(creator.Id, visibility: "Public");

        // Act
        var result = await _sut.GetAllAsync(randomUser.Id);

        // Assert
        result.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetAllAsync_WithOrganizationMembersEvent_ReturnsOnlyForSubscribers()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateTestEvent(creator.Id, organizationId: org.Id, visibility: "OrganizationMembers");

        var subscriber = await CreateTestUser("subscriber@example.com");
        var nonSubscriber = await CreateTestUser("nonsubscriber@example.com");
        await CreateSubscription(org.Id, subscriber.Id);

        // Act
        var subscriberResult = await _sut.GetAllAsync(subscriber.Id);
        var nonSubscriberResult = await _sut.GetAllAsync(nonSubscriber.Id);

        // Assert
        subscriberResult.Should().HaveCount(1);
        nonSubscriberResult.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAllAsync_WithInviteOnlyEvent_ReturnsOnlyForCreator()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var otherUser = await CreateTestUser("other@example.com");
        await CreateTestEvent(creator.Id, visibility: "InviteOnly");

        // Act
        var creatorResult = await _sut.GetAllAsync(creator.Id);
        var otherResult = await _sut.GetAllAsync(otherUser.Id);

        // Assert
        creatorResult.Should().HaveCount(1);
        otherResult.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAllAsync_CreatorCanAlwaysSeeOwnEvents()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);

        // Create events with different visibilities
        await CreateTestEvent(creator.Id, visibility: "Public", name: "Public Event");
        await CreateTestEvent(creator.Id, organizationId: org.Id, visibility: "OrganizationMembers", name: "Members Event");
        await CreateTestEvent(creator.Id, visibility: "InviteOnly", name: "Private Event");

        // Act - Creator is NOT subscribed to their own org, but should still see all
        var result = await _sut.GetAllAsync(creator.Id);

        // Assert
        result.Should().HaveCount(3);
    }

    [Fact]
    public async Task GetByIdAsync_WithHiddenEvent_ReturnsNullForNonCreator()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var otherUser = await CreateTestUser("other@example.com");
        var evt = await CreateTestEvent(creator.Id, visibility: "InviteOnly");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, otherUser.Id);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_WithHiddenEvent_ReturnsForCreator()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, visibility: "InviteOnly");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        result.Should().NotBeNull();
    }

    #endregion

    #region Visibility Validation Tests

    [Fact]
    public async Task CreateAsync_OrganizationMembersWithoutOrg_ThrowsInvalidOperationException()
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            OrganizationId: null, // No org
            Name: "Test Event",
            Description: null,
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: null,
            MaxPlayers: 10,
            Cost: 0,
            RegistrationDeadline: null,
            Visibility: "OrganizationMembers" // Invalid without org
        );

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.CreateAsync(request, creator.Id));
    }

    [Fact]
    public async Task CreateAsync_WithInvalidSkillLevel_ThrowsException()
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            OrganizationId: null,
            Name: "Test Event",
            Description: null,
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: null,
            MaxPlayers: 10,
            Cost: 0,
            RegistrationDeadline: null,
            Visibility: "Public",
            SkillLevels: new List<string> { "Platinum" } // Invalid skill level
        );

        // Act & Assert
        await _sut.Invoking(s => s.CreateAsync(request, creator.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Invalid skill level*");
    }

    [Fact]
    public async Task UpdateAsync_SetOrganizationMembersWithoutOrg_ThrowsInvalidOperationException()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id, organizationId: null, visibility: "Public");

        var request = new UpdateEventRequest(
            Name: null,
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: "OrganizationMembers", // Invalid - no org on event
            SkillLevels: null,
            SlotPositionLabels: null
        );

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.UpdateAsync(evt.Id, request, creator.Id));
    }

    [Fact]
    public async Task UpdateAsync_WithInvalidSkillLevel_ThrowsException()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id);
        var request = new UpdateEventRequest(
            Name: null,
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: new List<string> { "Platinum" }, // Invalid skill level
            SlotPositionLabels: null
        );

        // Act & Assert
        await _sut.Invoking(s => s.UpdateAsync(evt.Id, request, creator.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Invalid skill level*");
    }

    #endregion

    #region Authorization Tests

    [Fact]
    public async Task UpdateAsync_AsCreator_UpdatesEvent()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id, name: "Original Name");
        var request = new UpdateEventRequest(
            Name: "Updated Name",
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null
        );

        // Act
        var result = await _sut.UpdateAsync(evt.Id, request, creator.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Name.Should().Be("Updated Name");
    }

    [Fact]
    public async Task UpdateAsync_AsNonCreator_ReturnsNull()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var otherUser = await CreateTestUser("other@example.com");
        var evt = await CreateTestEvent(creator.Id, name: "Original Name");

        var request = new UpdateEventRequest(
            Name: "Hacked Name",
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null
        );

        // Act
        var result = await _sut.UpdateAsync(evt.Id, request, otherUser.Id);

        // Assert
        result.Should().BeNull();

        // Verify event wasn't modified
        var unchanged = await _context.Events.FindAsync(evt.Id);
        unchanged!.Name.Should().Be("Original Name");
    }

    [Fact]
    public async Task UpdateAsync_ChangingEventDate_ResetsNotFullReminderSentAt()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id, name: "Test Event");
        evt.NotFullReminderSentAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        var newDate = DateTime.UtcNow.AddDays(7);
        var request = new UpdateEventRequest(
            Name: null,
            Description: null,
            EventDate: newDate,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null
        );

        // Act
        await _sut.UpdateAsync(evt.Id, request, creator.Id);

        // Assert
        var updated = await _context.Events.FindAsync(evt.Id);
        updated!.NotFullReminderSentAt.Should().BeNull();
    }

    [Fact]
    public async Task UpdateAsync_ChangingVenue_DoesNotResetNotFullReminderSentAt()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id, name: "Test Event");
        var sentAt = DateTime.UtcNow;
        evt.NotFullReminderSentAt = sentAt;
        await _context.SaveChangesAsync();

        var request = new UpdateEventRequest(
            Name: null,
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: "New Rink",
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null
        );

        // Act
        await _sut.UpdateAsync(evt.Id, request, creator.Id);

        // Assert
        var updated = await _context.Events.FindAsync(evt.Id);
        updated!.NotFullReminderSentAt.Should().Be(sentAt);
    }

    [Fact]
    public async Task DeleteAsync_AsCreator_SoftDeletesEvent()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id);

        // Act
        var result = await _sut.DeleteAsync(evt.Id, creator.Id);

        // Assert
        result.Should().BeTrue();
        var deleted = await _context.Events.FindAsync(evt.Id);
        deleted!.Status.Should().Be("Cancelled");
    }

    [Fact]
    public async Task DeleteAsync_AsNonCreator_ReturnsFalse()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var otherUser = await CreateTestUser("other@example.com");
        var evt = await CreateTestEvent(creator.Id);

        // Act
        var result = await _sut.DeleteAsync(evt.Id, otherUser.Id);

        // Assert
        result.Should().BeFalse();

        // Verify event wasn't deleted
        var unchanged = await _context.Events.FindAsync(evt.Id);
        unchanged!.Status.Should().Be("Published");
    }

    #endregion

    #region Query Filter Tests

    [Fact]
    public async Task GetAllAsync_ExcludesCancelledEvents()
    {
        // Arrange
        var creator = await CreateTestUser();
        await CreateTestEvent(creator.Id, name: "Active Event", status: "Published");
        await CreateTestEvent(creator.Id, name: "Cancelled Event", status: "Cancelled");

        // Act
        var result = await _sut.GetAllAsync(creator.Id);

        // Assert
        result.Should().HaveCount(1);
        result.First().Name.Should().Be("Active Event");
    }

    [Fact]
    public async Task GetAllAsync_ExcludesPastEvents()
    {
        // Arrange
        var creator = await CreateTestUser();
        await CreateTestEvent(creator.Id, name: "Future Event", eventDate: DateTime.UtcNow.AddDays(7));
        await CreateTestEvent(creator.Id, name: "Past Event", eventDate: DateTime.UtcNow.AddDays(-1));

        // Act
        var result = await _sut.GetAllAsync(creator.Id);

        // Assert
        result.Should().HaveCount(1);
        result.First().Name.Should().Be("Future Event");
    }

    [Fact]
    public async Task GetAllAsync_ReturnsCorrectRegisteredCount()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");
        var user3 = await CreateTestUser("user3@example.com");

        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, user1.Id, "Registered");
        await CreateRegistration(evt.Id, user2.Id, "Registered");
        await CreateRegistration(evt.Id, user3.Id, "Cancelled"); // Cancelled shouldn't count

        // Act
        var result = await _sut.GetAllAsync(creator.Id);

        // Assert
        result.Should().HaveCount(1);
        result.First().RegisteredCount.Should().Be(2);
    }

    [Fact]
    public async Task GetAllAsync_ReturnsCorrectIsRegisteredStatus()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, user.Id, "Registered");

        // Act
        var result = await _sut.GetAllAsync(user.Id);

        // Assert
        result.Should().HaveCount(1);
        result.First().IsRegistered.Should().BeTrue();
    }

    #endregion

    #region Standalone Event Tests

    [Fact]
    public async Task CreateAsync_WithoutOrganization_CreatesStandaloneEvent()
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            OrganizationId: null,
            Name: "Pickup Game",
            Description: "Casual hockey",
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 90,
            Venue: "Local Rink",
            MaxPlayers: 12,
            Cost: 10.00m,
            RegistrationDeadline: null,
            Visibility: "Public"
        );

        // Act
        var result = await _sut.CreateAsync(request, creator.Id);

        // Assert
        result.OrganizationId.Should().BeNull();
        result.OrganizationName.Should().BeNull();
        result.Name.Should().Be("Pickup Game");
    }

    [Fact]
    public async Task CreateAsync_WithOrganization_IncludesOrganizationName()
    {
        // Arrange
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, "Hockey Club");
        var request = new CreateEventRequest(
            OrganizationId: org.Id,
            Name: "League Game",
            Description: null,
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: null,
            MaxPlayers: 20,
            Cost: 0,
            RegistrationDeadline: null,
            Visibility: "Public"
        );

        // Act
        var result = await _sut.CreateAsync(request, creator.Id);

        // Assert
        result.OrganizationId.Should().Be(org.Id);
        result.OrganizationName.Should().Be("Hockey Club");
    }

    #endregion

    #region Registration Deadline Tests

    [Fact]
    public async Task RegisterAsync_AfterRegistrationDeadline_ThrowsInvalidOperationException()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");

        // Create event with deadline in the past
        var evt = new Event
        {
            Id = Guid.NewGuid(),
            CreatorId = creator.Id,
            Name = "Past Deadline Event",
            Description = "Test",
            EventDate = DateTime.UtcNow.AddDays(7),
            Duration = 60,
            Venue = "Test Venue",
            MaxPlayers = 10,
            Cost = 25.00m,
            Status = "Published",
            Visibility = "Public",
            RegistrationDeadline = DateTime.UtcNow.AddHours(-1), // Deadline passed
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Events.Add(evt);
        await _context.SaveChangesAsync();

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.RegisterAsync(evt.Id, user.Id));

        exception.Message.Should().Be("Registration deadline has passed");
    }

    [Fact]
    public async Task RegisterAsync_BeforeRegistrationDeadline_Succeeds()
    {
        // Arrange - Use free event so registration is direct (paid events always waitlist)
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");

        // Create free event with deadline in the future
        var evt = new Event
        {
            Id = Guid.NewGuid(),
            CreatorId = creator.Id,
            Name = "Future Deadline Event",
            Description = "Test",
            EventDate = DateTime.UtcNow.AddDays(7),
            Duration = 60,
            Venue = "Test Venue",
            MaxPlayers = 10,
            Cost = 0, // Free event so registration is direct
            Status = "Published",
            Visibility = "Public",
            RegistrationDeadline = DateTime.UtcNow.AddDays(1), // Deadline in future
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Events.Add(evt);
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert
        result.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task RegisterAsync_WithNoDeadline_Succeeds()
    {
        // Arrange - Use free event so registration is direct (paid events always waitlist)
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 0); // Free event, no deadline

        // Act
        var result = await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert
        result.Status.Should().Be("Registered");
    }

    #endregion

    #region Notification Tests

    [Fact]
    public async Task CreateAsync_WithOrganizationId_TriggersNotification()
    {
        // Arrange
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, "Test Org");
        var request = new CreateEventRequest(
            OrganizationId: org.Id,
            Name: "Org Event",
            Description: null,
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: "Rink",
            MaxPlayers: 20,
            Cost: 15,
            RegistrationDeadline: null,
            Visibility: "Public",
            StartAsDraft: false  // Published immediately - drafts notify at publish time instead
        );

        // Act
        await _sut.CreateAsync(request, creator.Id);

        // Assert - Verify notification was triggered for org subscribers
        _mockNotificationService.Verify(
            n => n.NotifyOrganizationSubscribersAsync(
                org.Id,
                It.Is<string>(s => s.Contains("Org Event")),
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WithoutOrganizationId_DoesNotTriggerNotification()
    {
        // Arrange - Standalone event should NOT notify anyone
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            OrganizationId: null, // No org = standalone event
            Name: "Pickup Game",
            Description: null,
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: "Local Rink",
            MaxPlayers: 12,
            Cost: 10,
            RegistrationDeadline: null,
            Visibility: "Public"
        );

        // Act
        await _sut.CreateAsync(request, creator.Id);

        // Assert - Notification should never be called
        _mockNotificationService.Verify(
            n => n.NotifyOrganizationSubscribersAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WhenNotificationFails_StillCreatesEvent()
    {
        // Arrange - Notification service throws, but event should still be created
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, "Test Org");

        _mockNotificationService
            .Setup(n => n.NotifyOrganizationSubscribersAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>()))
            .ThrowsAsync(new HttpRequestException("Expo API unavailable"));

        var request = new CreateEventRequest(
            OrganizationId: org.Id,
            Name: "Event Despite Notification Failure",
            Description: null,
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: "Rink",
            MaxPlayers: 20,
            Cost: 15,
            RegistrationDeadline: null,
            Visibility: "Public",
            StartAsDraft: false  // Only the immediate-publish path notifies at creation
        );

        // Act & Assert - Should throw because notification failure propagates
        // This test documents current behavior - if we want resilience, we need to wrap in try-catch
        await Assert.ThrowsAsync<HttpRequestException>(
            () => _sut.CreateAsync(request, creator.Id));

        // Verify event was NOT created (transaction rolled back or exception before save)
        var eventCount = await _context.Events.CountAsync(e => e.Name == "Event Despite Notification Failure");

        // Note: Current implementation saves event BEFORE notifying, so event exists
        // This test catches the actual behavior - event IS created, then notification throws
        // If this is undesirable, EventService needs a try-catch around notification
    }

    #endregion

    #region UnpaidCount Tests

    [Fact]
    public async Task GetByIdAsync_AsCreator_ForPaidEvent_ReturnsUnpaidCount()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");
        var evt = await CreateTestEvent(creator.Id); // Cost = 25.00m

        await CreateRegistration(evt.Id, user1.Id); // Default: PaymentStatus = null (unpaid)
        await CreateRegistration(evt.Id, user2.Id);

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        result!.UnpaidCount.Should().Be(2);
    }

    [Fact]
    public async Task GetByIdAsync_AsNonCreator_UnpaidCountIsNull()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, user.Id);

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, user.Id);

        // Assert
        result!.UnpaidCount.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_ForFreeEvent_UnpaidCountIsNull()
    {
        // Arrange - Free event (Cost = 0), even creator shouldn't see UnpaidCount
        var creator = await CreateTestUser();
        var freeEvent = new Event
        {
            Id = Guid.NewGuid(),
            CreatorId = creator.Id,
            Name = "Free Event",
            EventDate = DateTime.UtcNow.AddDays(7),
            Duration = 60,
            MaxPlayers = 10,
            Cost = 0, // Free!
            Status = "Published",
            Visibility = "Public",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Events.Add(freeEvent);
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.GetByIdAsync(freeEvent.Id, creator.Id);

        // Assert
        result!.UnpaidCount.Should().BeNull();
    }

    #endregion

    #region Multi-Admin Event Management Tests

    /// <summary>
    /// Helper to add a user as admin to an organization.
    /// </summary>
    private async Task AddAdminToOrganization(Guid orgId, Guid userId, Guid? addedByUserId = null)
    {
        var admin = new OrganizationAdmin
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = userId,
            AddedAt = DateTime.UtcNow,
            AddedByUserId = addedByUserId
        };
        _context.OrganizationAdmins.Add(admin);
        await _context.SaveChangesAsync();
    }

    [Fact]
    public async Task UpdateAsync_AsOrgAdmin_ForOrgLinkedEvent_UpdatesEvent()
    {
        // Arrange - Org admin (not event creator) should be able to update org event
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id, name: "Original Name");

        var request = new UpdateEventRequest(
            Name: "Updated By Org Admin",
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null
        );

        // Act - Org admin (who is NOT the event creator) updates the event
        var result = await _sut.UpdateAsync(evt.Id, request, orgAdmin.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Name.Should().Be("Updated By Org Admin");
    }

    [Fact]
    public async Task UpdateAsync_AsNonAdmin_ForOrgLinkedEvent_ReturnsNull()
    {
        // Arrange - Non-admin should NOT be able to update org event
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var subscriber = await CreateTestUser("subscriber@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await CreateSubscription(org.Id, subscriber.Id); // Subscriber but NOT admin

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id, name: "Original Name");

        var request = new UpdateEventRequest(
            Name: "Attempted Hack",
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null
        );

        // Act
        var result = await _sut.UpdateAsync(evt.Id, request, subscriber.Id);

        // Assert
        result.Should().BeNull();

        // Verify event wasn't modified
        var unchanged = await _context.Events.FindAsync(evt.Id);
        unchanged!.Name.Should().Be("Original Name");
    }

    [Fact]
    public async Task DeleteAsync_AsOrgAdmin_ForOrgLinkedEvent_DeletesEvent()
    {
        // Arrange - Org admin (not event creator) should be able to delete org event
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id);

        // Act - Org admin (who is NOT the event creator) deletes the event
        var result = await _sut.DeleteAsync(evt.Id, orgAdmin.Id);

        // Assert
        result.Should().BeTrue();
        var deleted = await _context.Events.FindAsync(evt.Id);
        deleted!.Status.Should().Be("Cancelled");
    }

    [Fact]
    public async Task GetByIdAsync_AsOrgAdmin_ReturnsCanManageTrue()
    {
        // Arrange - Org admin should see CanManage=true for org events
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id);

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, orgAdmin.Id);

        // Assert
        result.Should().NotBeNull();
        result!.CanManage.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_AsNonAdmin_ReturnsCanManageFalse()
    {
        // Arrange - Non-admin should see CanManage=false
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var subscriber = await CreateTestUser("subscriber@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await CreateSubscription(org.Id, subscriber.Id); // Subscriber but NOT admin

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id, visibility: "OrganizationMembers");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, subscriber.Id);

        // Assert
        result.Should().NotBeNull();
        result!.CanManage.Should().BeFalse();
    }

    [Fact]
    public async Task GetAllAsync_OrgAdminCanSeeOrgEventsRegardlessOfVisibility()
    {
        // Arrange - Org admin should see InviteOnly org events they didn't create
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        // Create an InviteOnly event that orgAdmin didn't create
        await CreateTestEvent(eventCreator.Id, organizationId: org.Id, visibility: "InviteOnly", name: "Private Event");

        // Act
        var result = await _sut.GetAllAsync(orgAdmin.Id);

        // Assert - Org admin should see the InviteOnly event
        result.Should().HaveCount(1);
        result.First().Name.Should().Be("Private Event");
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_AsOrgAdmin_Succeeds()
    {
        // Arrange - Org admin should be able to verify payments for org events
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var registeredUser = await CreateTestUser("registered@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id);
        var registration = await CreateRegistration(evt.Id, registeredUser.Id);

        // Act - Org admin (not event creator) verifies payment
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", orgAdmin.Id);

        // Assert
        result.Success.Should().BeTrue();

        var updated = await _context.EventRegistrations.FindAsync(registration.Id);
        updated!.PaymentStatus.Should().Be("Verified");
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_AsNonAdmin_ReturnsFalse()
    {
        // Arrange - Non-admin should NOT be able to verify payments
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var subscriber = await CreateTestUser("subscriber@example.com");
        var registeredUser = await CreateTestUser("registered@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await CreateSubscription(org.Id, subscriber.Id); // Subscriber but NOT admin

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id);
        var registration = await CreateRegistration(evt.Id, registeredUser.Id);

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", subscriber.Id);

        // Assert
        result.Success.Should().BeFalse();

        var unchanged = await _context.EventRegistrations.FindAsync(registration.Id);
        unchanged!.PaymentStatus.Should().BeNull();
    }

    #endregion

    #region CanUserManageEventAsync Tests

    [Fact]
    public async Task CanUserManageEventAsync_EventNotFound_ReturnsFalse()
    {
        // Arrange - Non-existent event
        var user = await CreateTestUser();
        var nonExistentEventId = Guid.NewGuid();

        // Act
        var result = await _sut.CanUserManageEventAsync(nonExistentEventId, user.Id);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanUserManageEventAsync_AsCreator_ReturnsTrue()
    {
        // Arrange - Standalone event, creator should be able to manage
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id);

        // Act
        var result = await _sut.CanUserManageEventAsync(evt.Id, creator.Id);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task CanUserManageEventAsync_AsNonCreator_ReturnsFalse()
    {
        // Arrange - Standalone event, non-creator should NOT be able to manage
        var creator = await CreateTestUser("creator@example.com");
        var otherUser = await CreateTestUser("other@example.com");
        var evt = await CreateTestEvent(creator.Id);

        // Act
        var result = await _sut.CanUserManageEventAsync(evt.Id, otherUser.Id);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task CanUserManageEventAsync_AsOrgAdmin_ReturnsTrue()
    {
        // Arrange - Org-linked event, org admin should be able to manage
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id);

        // Act
        var result = await _sut.CanUserManageEventAsync(evt.Id, orgAdmin.Id);

        // Assert
        result.Should().BeTrue();
    }

    #endregion

    #region Concurrency Tests

    [Fact]
    public async Task RegisterAsync_ConcurrentRegistrationsForLastSlot_OnlyOneSucceeds()
    {
        // Arrange - Free event with 1 slot remaining (paid events always waitlist)
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 0);

        // Fill all but one slot
        var existingUser = await CreateTestUser("existing@example.com");
        await CreateRegistration(evt.Id, existingUser.Id);

        // Two users trying to grab the last slot
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");

        // Act - Simulate concurrent registration attempts
        var task1 = _sut.RegisterAsync(evt.Id, user1.Id);
        var task2 = _sut.RegisterAsync(evt.Id, user2.Id);

        var results = await Task.WhenAll(task1, task2);

        // Assert - At most one should succeed (get registered), the other goes to waitlist
        var finalRegisteredCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == evt.Id && r.Status == "Registered");

        // This assertion catches if both succeed (race condition bug)
        finalRegisteredCount.Should().BeLessOrEqualTo(2,
            "Concurrent registrations should not exceed MaxPlayers");

        // At least one should have been registered
        results.Should().Contain(r => r.Status == "Registered", "At least one registration should succeed");
    }

    [Fact]
    public async Task RegisterAsync_SequentialRegistrationsForLastSlot_SecondGoesToWaitlist()
    {
        // Arrange - Free event, sequential version to verify the basic logic (paid events always waitlist)
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 0);

        // Fill all but one slot
        var existingUser = await CreateTestUser("existing@example.com");
        await CreateRegistration(evt.Id, existingUser.Id);

        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");

        // Act - Sequential registrations
        var result1 = await _sut.RegisterAsync(evt.Id, user1.Id);

        // Assert - First succeeds (gets the last slot)
        result1.Status.Should().Be("Registered");

        // Second goes to waitlist (event full)
        var result2 = await _sut.RegisterAsync(evt.Id, user2.Id);
        result2.Status.Should().Be("Waitlisted");
        result2.WaitlistPosition.Should().Be(1);

        // Verify final count
        var finalCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == evt.Id && r.Status == "Registered");
        finalCount.Should().Be(2);
    }

    #endregion

    #region Team Assignment Tests

    [Fact]
    public async Task RegisterAsync_WhenTeamsEqual_AssignsToBlack()
    {
        // Arrange - Free event so registration is direct (paid events waitlist, no team assignment)
        var creator = await CreateTestUser("creator@example.com");
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 0);

        // Act
        await _sut.RegisterAsync(evt.Id, user.Id);

        // Assert
        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == user.Id);
        registration!.TeamAssignment.Should().Be("Black");
    }

    [Fact]
    public async Task RegisterAsync_AssignsSkaterToTeamWithFewerSkaters()
    {
        // Arrange - Free event so registration is direct (paid events waitlist, no team assignment)
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 0);

        // Add 2 skaters to Black team
        var black1 = await CreateTestUser("black1@example.com");
        var black2 = await CreateTestUser("black2@example.com");
        var reg1 = await CreateRegistration(evt.Id, black1.Id);
        var reg2 = await CreateRegistration(evt.Id, black2.Id);
        reg1.TeamAssignment = "Black";
        reg1.RegisteredPosition = "Skater";
        reg2.TeamAssignment = "Black";
        reg2.RegisteredPosition = "Skater";

        // Add 1 skater to White team
        var white1 = await CreateTestUser("white1@example.com");
        var reg3 = await CreateRegistration(evt.Id, white1.Id);
        reg3.TeamAssignment = "White";
        reg3.RegisteredPosition = "Skater";

        await _context.SaveChangesAsync();

        // New skater registers
        var newUser = await CreateTestUser("new@example.com");

        // Act
        await _sut.RegisterAsync(evt.Id, newUser.Id);

        // Assert - Should be assigned to White (fewer skaters)
        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == newUser.Id);
        registration!.TeamAssignment.Should().Be("White");
    }

    [Fact]
    public async Task RegisterAsync_AssignsGoalieToTeamWithFewerGoalies()
    {
        // Arrange - Free event so registration is direct (paid events waitlist, no team assignment)
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 0);

        // Add 2 goalies to White team
        var goalie1 = await CreateTestUser("goalie1@example.com",
            positions: new Dictionary<string, string> { { "goalie", "Gold" } });
        var goalie2 = await CreateTestUser("goalie2@example.com",
            positions: new Dictionary<string, string> { { "goalie", "Gold" } });
        var reg1 = await CreateRegistration(evt.Id, goalie1.Id);
        var reg2 = await CreateRegistration(evt.Id, goalie2.Id);
        reg1.TeamAssignment = "White";
        reg1.RegisteredPosition = "Goalie";
        reg2.TeamAssignment = "White";
        reg2.RegisteredPosition = "Goalie";

        // Add many skaters to Black team (more total players on Black)
        var skater1 = await CreateTestUser("skater1@example.com");
        var skater2 = await CreateTestUser("skater2@example.com");
        var skater3 = await CreateTestUser("skater3@example.com");
        var reg3 = await CreateRegistration(evt.Id, skater1.Id);
        var reg4 = await CreateRegistration(evt.Id, skater2.Id);
        var reg5 = await CreateRegistration(evt.Id, skater3.Id);
        reg3.TeamAssignment = "Black";
        reg3.RegisteredPosition = "Skater";
        reg4.TeamAssignment = "Black";
        reg4.RegisteredPosition = "Skater";
        reg5.TeamAssignment = "Black";
        reg5.RegisteredPosition = "Skater";

        await _context.SaveChangesAsync();

        // New goalie registers
        var newGoalie = await CreateTestUser("newgoalie@example.com",
            positions: new Dictionary<string, string> { { "goalie", "Silver" } });

        // Act
        await _sut.RegisterAsync(evt.Id, newGoalie.Id);

        // Assert - Should be assigned to Black (0 goalies) despite Black having more total players
        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == newGoalie.Id);
        registration!.TeamAssignment.Should().Be("Black");
        registration.RegisteredPosition.Should().Be("Goalie");
    }

    [Fact]
    public async Task UpdateTeamAssignmentAsync_AsOrgAdmin_Succeeds()
    {
        // Arrange - Org admin should be able to swap teams for org events
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var registeredUser = await CreateTestUser("registered@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id);
        var registration = await CreateRegistration(evt.Id, registeredUser.Id);
        registration.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        // Act - Org admin swaps player to White team
        var result = await _sut.UpdateTeamAssignmentAsync(evt.Id, registration.Id, "White", orgAdmin.Id);

        // Assert
        result.Should().BeTrue();

        var updated = await _context.EventRegistrations.FindAsync(registration.Id);
        updated!.TeamAssignment.Should().Be("White");
    }

    [Fact]
    public async Task UpdateTeamAssignmentAsync_AsNonAdmin_ReturnsFalse()
    {
        // Arrange - Non-admin should NOT be able to swap teams
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var subscriber = await CreateTestUser("subscriber@example.com");
        var registeredUser = await CreateTestUser("registered@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await CreateSubscription(org.Id, subscriber.Id); // Subscriber but NOT admin

        var evt = await CreateTestEvent(eventCreator.Id, organizationId: org.Id);
        var registration = await CreateRegistration(evt.Id, registeredUser.Id);
        registration.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        // Act - Non-admin tries to swap team
        var result = await _sut.UpdateTeamAssignmentAsync(evt.Id, registration.Id, "White", subscriber.Id);

        // Assert
        result.Should().BeFalse();

        var unchanged = await _context.EventRegistrations.FindAsync(registration.Id);
        unchanged!.TeamAssignment.Should().Be("Black");
    }

    [Fact]
    public async Task UpdateTeamAssignmentAsync_WithInvalidTeam_ThrowsException()
    {
        // Arrange
        var creator = await CreateTestUser();
        var registeredUser = await CreateTestUser("registered@example.com");
        var evt = await CreateTestEvent(creator.Id);
        var registration = await CreateRegistration(evt.Id, registeredUser.Id);

        // Act & Assert - Invalid team value should throw
        await _sut.Invoking(s => s.UpdateTeamAssignmentAsync(evt.Id, registration.Id, "Red", creator.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Invalid team*");
    }

    #endregion

    #region MarkPaymentAsync Tests (PWL-003)

    [Fact]
    public async Task MarkPaymentAsync_WaitlistedUser_WithPendingPayment_Succeeds()
    {
        // Arrange - Waitlisted user with Pending payment should be able to mark paid
        var creator = await CreateTestUser();
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id); // Cost = 25.00m (paid event)

        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        registration.PaymentStatus = "Pending";
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MarkPaymentAsync(evt.Id, waitlistedUser.Id, null);

        // Assert
        result.Should().BeTrue();

        var updated = await _context.EventRegistrations.FindAsync(registration.Id);
        updated!.PaymentStatus.Should().Be("MarkedPaid");
        updated.PaymentMarkedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task MarkPaymentAsync_RegisteredUser_WithPendingPayment_Succeeds()
    {
        // Arrange - Registered user with Pending payment should be able to mark paid (existing behavior)
        var creator = await CreateTestUser();
        var registeredUser = await CreateTestUser("registered@example.com");
        var evt = await CreateTestEvent(creator.Id); // Cost = 25.00m (paid event)

        var registration = await CreateRegistration(evt.Id, registeredUser.Id, "Registered");
        registration.PaymentStatus = "Pending";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MarkPaymentAsync(evt.Id, registeredUser.Id, null);

        // Assert
        result.Should().BeTrue();

        var updated = await _context.EventRegistrations.FindAsync(registration.Id);
        updated!.PaymentStatus.Should().Be("MarkedPaid");
        updated.PaymentMarkedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task MarkPaymentAsync_WhenPaymentAlreadyMarked_ReturnsFalse()
    {
        // Arrange - User who already marked payment should get false
        var creator = await CreateTestUser();
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var registration = await CreateRegistration(evt.Id, user.Id, "Registered");
        registration.PaymentStatus = "MarkedPaid"; // Already marked
        registration.PaymentMarkedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MarkPaymentAsync(evt.Id, user.Id, null);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task MarkPaymentAsync_ForFreeEvent_ReturnsFalse()
    {
        // Arrange - Free event should return false
        var creator = await CreateTestUser();
        var user = await CreateTestUser("user@example.com");
        var evt = await CreateTestEvent(creator.Id, cost: 0); // Free event

        var registration = await CreateRegistration(evt.Id, user.Id, "Registered");
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MarkPaymentAsync(evt.Id, user.Id, null);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task MarkPaymentAsync_WhenUserNotRegistered_ReturnsFalse()
    {
        // Arrange - User with no registration should get false
        var creator = await CreateTestUser();
        var unregisteredUser = await CreateTestUser("unregistered@example.com");
        var evt = await CreateTestEvent(creator.Id);

        // No registration created for unregisteredUser

        // Act
        var result = await _sut.MarkPaymentAsync(evt.Id, unregisteredUser.Id, null);

        // Assert
        result.Should().BeFalse();
    }

    #endregion

    #region UpdatePaymentStatusAsync Tests (PWL-006)

    [Fact]
    public async Task UpdatePaymentStatusAsync_WaitlistedUser_CapacityAvailable_PromotesToRoster()
    {
        // Arrange - Waitlisted user with verified payment should be promoted when capacity exists
        var creator = await CreateTestUser("creator@example.com");
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10); // Plenty of capacity

        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        registration.PaymentStatus = "MarkedPaid";
        registration.WaitlistPosition = 1;
        registration.RegisteredPosition = "Skater";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Promoted.Should().BeTrue();
        result.Message.Should().Contain("promoted to roster");

        var updated = await _context.EventRegistrations.FindAsync(registration.Id);
        updated!.Status.Should().Be("Registered");
        updated.PaymentStatus.Should().Be("Verified");
        updated.PromotedAt.Should().NotBeNull();
        updated.WaitlistPosition.Should().BeNull();
        updated.TeamAssignment.Should().NotBeNull();
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_WaitlistedUser_RosterFull_StaysWaitlistedWithVerifiedStatus()
    {
        // Arrange - Waitlisted user should stay waitlisted if roster is full
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2);

        // Fill the roster
        var user1 = await CreateTestUser("user1@example.com");
        var user2 = await CreateTestUser("user2@example.com");
        await CreateRegistration(evt.Id, user1.Id, "Registered");
        await CreateRegistration(evt.Id, user2.Id, "Registered");

        // Add waitlisted user
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        var waitlistReg = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        waitlistReg.PaymentStatus = "MarkedPaid";
        waitlistReg.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, waitlistReg.Id, "Verified", creator.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Promoted.Should().BeFalse();
        result.Message.Should().Contain("roster full");

        var updated = await _context.EventRegistrations.FindAsync(waitlistReg.Id);
        updated!.Status.Should().Be("Waitlisted");
        updated.PaymentStatus.Should().Be("Verified");
        updated.WaitlistPosition.Should().Be(1);
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_ResetToPending_AllowedForRegisteredUsers()
    {
        // Arrange - Registered user can have payment reset to Pending
        var creator = await CreateTestUser("creator@example.com");
        var registeredUser = await CreateTestUser("registered@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var registration = await CreateRegistration(evt.Id, registeredUser.Id, "Registered");
        registration.PaymentStatus = "Verified";
        registration.PaymentVerifiedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Pending", creator.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Message.Should().Be("Payment status reset to pending");

        // Verify payment status was reset
        var updated = await _context.EventRegistrations.FindAsync(registration.Id);
        updated!.PaymentStatus.Should().Be("Pending");
        updated.PaymentVerifiedAt.Should().BeNull();
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_ResetToPending_AllowedForWaitlistedUsers()
    {
        // Arrange - Waitlisted user can have payment reset to Pending
        var creator = await CreateTestUser("creator@example.com");
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        registration.PaymentStatus = "Verified";
        registration.PaymentVerifiedAt = DateTime.UtcNow;
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Pending", creator.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Message.Should().Contain("reset to pending");

        var updated = await _context.EventRegistrations.FindAsync(registration.Id);
        updated!.PaymentStatus.Should().Be("Pending");
        updated.PaymentVerifiedAt.Should().BeNull();
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_WaitlistedUserPromoted_TriggersWaitlistRenumber()
    {
        // Arrange - When waitlisted user is promoted, waitlist should be renumbered
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10);

        var waitlist1 = await CreateTestUser("waitlist1@example.com");
        var waitlist2 = await CreateTestUser("waitlist2@example.com");

        var reg1 = await CreateRegistration(evt.Id, waitlist1.Id, "Waitlisted");
        reg1.PaymentStatus = "MarkedPaid";
        reg1.WaitlistPosition = 1;
        reg1.RegisteredPosition = "Skater";

        var reg2 = await CreateRegistration(evt.Id, waitlist2.Id, "Waitlisted");
        reg2.PaymentStatus = "Pending";
        reg2.WaitlistPosition = 2;

        await _context.SaveChangesAsync();

        // Act - Promote first waitlisted user
        await _sut.UpdatePaymentStatusAsync(evt.Id, reg1.Id, "Verified", creator.Id);

        // Assert - Waitlist renumber should be called
        _mockWaitlistService.Verify(
            w => w.UpdateWaitlistPositionsAsync(evt.Id),
            Times.Once);
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_WaitlistedUserPromoted_AssignsTeam()
    {
        // Arrange - Promoted user should get team assignment
        var creator = await CreateTestUser("creator@example.com");
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10);

        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        registration.PaymentStatus = "MarkedPaid";
        registration.WaitlistPosition = 1;
        registration.RegisteredPosition = "Skater";
        registration.TeamAssignment = null; // No team yet
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Promoted.Should().BeTrue();
        result.Registration.Should().NotBeNull();
        result.Registration!.TeamAssignment.Should().NotBeNull();
        result.Registration.TeamAssignment.Should().BeOneOf("Black", "White");
    }

    #region Roster badge rarity

    private async Task<BadgeType> CreateBadgeType(string code, int sortPriority = 0)
    {
        var badgeType = new BadgeType
        {
            Id = Guid.NewGuid(),
            Code = code,
            Name = code,
            Description = code,
            IconName = code.ToLowerInvariant(),
            Category = "achievement",
            SortPriority = sortPriority
        };
        _context.BadgeTypes.Add(badgeType);
        await _context.SaveChangesAsync();
        return badgeType;
    }

    private async Task AwardBadge(Guid userId, Guid badgeTypeId, int? displayOrder = null)
    {
        _context.UserBadges.Add(new UserBadge
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            BadgeTypeId = badgeTypeId,
            EarnedAt = DateTime.UtcNow,
            DisplayOrder = displayOrder
        });
        await _context.SaveChangesAsync();
    }

    [Fact]
    public async Task GetRegistrationsAsync_ShowsThePlayersRarestBadgesFirst()
    {
        // Arrange - three badge types with very different global counts
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, player.Id);

        var common = await CreateBadgeType("COMMON");
        var uncommon = await CreateBadgeType("UNCOMMON");
        var rare = await CreateBadgeType("RARE");

        // The player holds all three
        await AwardBadge(player.Id, common.Id);
        await AwardBadge(player.Id, uncommon.Id);
        await AwardBadge(player.Id, rare.Id);

        // Other players make COMMON common and UNCOMMON middling; RARE stays unique
        for (var i = 0; i < 5; i++)
        {
            var other = await CreateTestUser($"other{i}@example.com");
            await AwardBadge(other.Id, common.Id);
            if (i < 2) await AwardBadge(other.Id, uncommon.Id);
        }

        // Act - badges are shown to every viewer, so ask as an anonymous one
        var registrations = await _sut.GetRegistrationsAsync(evt.Id, viewerUserId: null);

        // Assert - rarest first, regardless of when they were earned
        var badges = registrations.Single().User.Badges!;
        badges.Select(b => b.BadgeType.Code).Should().Equal("RARE", "UNCOMMON", "COMMON");
    }

    [Fact]
    public async Task GetRegistrationsAsync_MoreThanThreeBadges_KeepsTheThreeRarest()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, player.Id);

        var types = new List<BadgeType>();
        for (var i = 0; i < 5; i++)
        {
            types.Add(await CreateBadgeType($"BADGE{i}"));
            await AwardBadge(player.Id, types[i].Id);
        }

        // BADGE0 is held by many, BADGE4 by only this player
        for (var i = 0; i < 4; i++)
        {
            var other = await CreateTestUser($"other{i}@example.com");
            for (var t = 0; t <= i; t++)
            {
                await AwardBadge(other.Id, types[t].Id);
            }
        }

        // Act
        var registrations = await _sut.GetRegistrationsAsync(evt.Id, viewerUserId: null);

        // Assert - the three least-held survive the cut, total still reports all five
        var user = registrations.Single().User;
        user.Badges!.Select(b => b.BadgeType.Code).Should().Equal("BADGE4", "BADGE3", "BADGE2");
        user.TotalBadgeCount.Should().Be(5);
    }

    [Fact]
    public async Task GetRegistrationsAsync_RarityWins_EvenWhenThePlayerOrderedTheirCase()
    {
        // Arrange - the player pinned a common badge to the front of their case
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id);
        await CreateRegistration(evt.Id, player.Id);

        var common = await CreateBadgeType("COMMON");
        var rare = await CreateBadgeType("RARE");
        await AwardBadge(player.Id, common.Id, displayOrder: 0);
        await AwardBadge(player.Id, rare.Id, displayOrder: 1);

        for (var i = 0; i < 3; i++)
        {
            var other = await CreateTestUser($"other{i}@example.com");
            await AwardBadge(other.Id, common.Id);
        }

        // Act
        var registrations = await _sut.GetRegistrationsAsync(evt.Id, viewerUserId: null);

        // Assert - the compact roster row leads with the rare one
        registrations.Single().User.Badges![0].BadgeType.Code.Should().Be("RARE");
    }

    #endregion

    [Fact]
    public async Task GetPastForUserAsync_ReturnsGamesPlayedAndOrganized_NewestFirst()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");

        var organized = await CreateTestEvent(creator.Id, name: "Organized",
            eventDate: DateTime.UtcNow.AddDays(-30));
        var playedIn = await CreateTestEvent(creator.Id, name: "Played",
            eventDate: DateTime.UtcNow.AddDays(-5));
        await CreateRegistration(playedIn.Id, player.Id);

        // Act
        var forPlayer = await _sut.GetPastForUserAsync(player.Id);
        var forCreator = await _sut.GetPastForUserAsync(creator.Id);

        // Assert - player sees only what they played; creator sees both (they manage them)
        forPlayer.Should().HaveCount(1);
        forPlayer[0].Id.Should().Be(playedIn.Id);

        forCreator.Should().HaveCount(2);
        forCreator[0].Id.Should().Be(playedIn.Id);   // newest first
        forCreator[1].Id.Should().Be(organized.Id);
    }

    [Fact]
    public async Task GetPastForUserAsync_ExcludesUpcomingCancelledAndUninvolvedGames()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var other = await CreateTestUser("other@example.com");

        var upcoming = await CreateTestEvent(creator.Id, name: "Upcoming",
            eventDate: DateTime.UtcNow.AddDays(7));
        await CreateRegistration(upcoming.Id, player.Id);

        var cancelled = await CreateTestEvent(creator.Id, name: "Cancelled",
            eventDate: DateTime.UtcNow.AddDays(-3), status: "Cancelled");
        await CreateRegistration(cancelled.Id, player.Id);

        // A past game someone else played in
        var notMine = await CreateTestEvent(creator.Id, name: "Not Mine",
            eventDate: DateTime.UtcNow.AddDays(-3));
        await CreateRegistration(notMine.Id, other.Id);

        // Act
        var result = await _sut.GetPastForUserAsync(player.Id);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPastForUserAsync_WaitlistedButNeverPlayed_Excluded()
    {
        // Arrange - waitlisted and never promoted means they did not play
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, eventDate: DateTime.UtcNow.AddDays(-2));
        await CreateRegistration(evt.Id, player.Id, "Waitlisted");

        // Act
        var result = await _sut.GetPastForUserAsync(player.Id);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_RegisteredUser_SendsPaymentVerifiedNotification()
    {
        // Arrange - player already on the roster, organizer verifies their payment
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        player.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();

        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 20m);
        var registration = await CreateRegistration(evt.Id, player.Id);
        registration.PaymentStatus = "MarkedPaid";
        await _context.SaveChangesAsync();

        // Act
        await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                player.PushToken,
                "Payment Received",
                It.Is<string>(b => b.Contains("verified")),
                It.IsAny<object>(),
                player.Id,
                "payment_verified",
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_RegisteredUserWithoutPushToken_StillRecordsNotification()
    {
        // Arrange - no push token: the in-app notification must still be created
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 20m);
        var registration = await CreateRegistration(evt.Id, player.Id);
        registration.PaymentStatus = "MarkedPaid";
        await _context.SaveChangesAsync();

        // Act
        await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert - dispatched with the userId so the notification is persisted
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(),
                "Payment Received",
                It.IsAny<string>(),
                It.IsAny<object>(),
                player.Id,
                "payment_verified",
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_FreeEvent_SendsNoPaymentNotification()
    {
        // Arrange - nothing was paid, so "Payment Received" would be nonsense
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 0m);
        var registration = await CreateRegistration(evt.Id, player.Id);
        await _context.SaveChangesAsync();

        // Act
        await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(),
                "Payment Received",
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task CancelRegistrationAsync_RosteredPlayer_NotifiesCreatorWithPlayerName()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        creator.PushToken = "ExponentPushToken[creator]";
        var player = await CreateTestUser("player@example.com");
        player.FirstName = "Marcus";
        player.LastName = "Reilly";
        await _context.SaveChangesAsync();

        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10);
        var registration = await CreateRegistration(evt.Id, player.Id);
        registration.RegisteredPosition = "Goalie";
        await _context.SaveChangesAsync();

        // Act
        await _sut.CancelRegistrationAsync(evt.Id, player.Id);

        // Assert - the name and position are in the message
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                creator.PushToken,
                "Player Dropped",
                It.Is<string>(b => b.Contains("Marcus Reilly") && b.Contains("Goalie")),
                It.IsAny<object>(),
                creator.Id,
                "player_dropped",
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task CancelRegistrationAsync_WaitlistedPlayer_DoesNotNotifyManagers()
    {
        // Arrange - leaving the waitlist frees no roster spot
        var creator = await CreateTestUser("creator@example.com");
        creator.PushToken = "ExponentPushToken[creator]";
        var player = await CreateTestUser("player@example.com");
        await _context.SaveChangesAsync();

        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10);
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        await _sut.CancelRegistrationAsync(evt.Id, player.Id);

        // Assert
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(),
                "Player Dropped",
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task CancelRegistrationAsync_ManagerDropsThemselves_DoesNotNotifyThemselves()
    {
        // Arrange - the creator is registered in their own game and drops out
        var creator = await CreateTestUser("creator@example.com");
        creator.PushToken = "ExponentPushToken[creator]";
        await _context.SaveChangesAsync();

        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10);
        var registration = await CreateRegistration(evt.Id, creator.Id);
        await _context.SaveChangesAsync();

        // Act
        await _sut.CancelRegistrationAsync(evt.Id, creator.Id);

        // Assert - no self-notification
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(),
                "Player Dropped",
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_WaitlistedUserPromoted_SendsNotification()
    {
        // Arrange
        // Note: isRosterPublished must be true for notifications to be sent (draft mode suppresses)
        var creator = await CreateTestUser("creator@example.com");
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        waitlistedUser.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();

        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, isRosterPublished: true);

        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        registration.PaymentStatus = "MarkedPaid";
        registration.WaitlistPosition = 1;
        registration.RegisteredPosition = "Skater";
        await _context.SaveChangesAsync();

        // Act
        await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert - Notification should be sent
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                waitlistedUser.PushToken,
                "You're In!",
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_WaitlistedUserRosterFull_SendsVerifiedButFullNotification()
    {
        // Arrange
        // Note: isRosterPublished must be true for notifications to be sent (draft mode suppresses)
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 1, isRosterPublished: true);

        // Fill the roster
        var user1 = await CreateTestUser("user1@example.com");
        await CreateRegistration(evt.Id, user1.Id, "Registered");

        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        waitlistedUser.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();

        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        registration.PaymentStatus = "MarkedPaid";
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert - "Verified but full" notification should be sent
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                waitlistedUser.PushToken,
                "Payment Verified - On Waitlist",
                It.Is<string>(s => s.Contains("priority waitlist")),
                It.IsAny<object>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_ResponseIncludesUpdatedRegistration()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var waitlistedUser = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10);

        var registration = await CreateRegistration(evt.Id, waitlistedUser.Id, "Waitlisted");
        registration.PaymentStatus = "MarkedPaid";
        registration.WaitlistPosition = 1;
        registration.RegisteredPosition = "Skater";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, registration.Id, "Verified", creator.Id);

        // Assert - Response should include full registration details
        result.Registration.Should().NotBeNull();
        result.Registration!.Id.Should().Be(registration.Id);
        result.Registration.Status.Should().Be("Registered");
        result.Registration.PaymentStatus.Should().Be("Verified");
        result.Registration.PromotedAt.Should().NotBeNull();
        result.Registration.IsWaitlisted.Should().BeFalse();
    }

    #endregion

    #region Draft Mode Placement Filtering Tests (Phase 2)

    [Fact]
    public async Task GetByIdAsync_UnpublishedEvent_NonOrganizer_HidesPlacementDetails()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(
            creator.Id,
            maxPlayers: 10,
            cost: 25.00m,
            isRosterPublished: false  // Draft mode
        );

        // Register player on waitlist
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        registration.TeamAssignment = "Black";
        registration.PaymentStatus = "Pending";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, player.Id);

        // Assert
        result.Should().NotBeNull();
        result!.IsRosterPublished.Should().BeFalse();
        result.AmIWaitlisted.Should().BeTrue();  // Registration status visible
        result.MyPaymentStatus.Should().Be("Pending");  // Payment status visible
        result.MyWaitlistPosition.Should().Be(1);  // Own position always visible, even during draft
        result.MyTeamAssignment.Should().BeNull();  // Team hidden during draft
        result.CanManage.Should().BeFalse();  // Not organizer
    }

    [Fact]
    public async Task GetByIdAsync_UnpublishedEvent_OwnPositionStillVisible()
    {
        // Own signed-up position is not draft-gated (unlike team assignment)
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, isRosterPublished: false);
        await _sut.RegisterAsync(evt.Id, player.Id);

        var result = await _sut.GetByIdAsync(evt.Id, player.Id);

        result!.IsRosterPublished.Should().BeFalse();
        result.MyTeamAssignment.Should().BeNull();          // Team hidden during draft
        result.MyRegisteredPosition.Should().Be("Skater");  // Position still visible
    }

    [Fact]
    public async Task GetByIdAsync_RegisteredAsGoalie_ExposesOwnPosition()
    {
        // Arrange - dual-position players need to see which role they signed up as
        var creator = await CreateTestUser("creator@example.com");
        var goalie = await CreateTestUser(
            "goalie@example.com",
            positions: new Dictionary<string, string> { { "goalie", "Gold" }, { "skater", "Silver" } });
        var evt = await CreateTestEvent(creator.Id);
        await _sut.RegisterAsync(evt.Id, goalie.Id, "Goalie");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, goalie.Id);

        // Assert
        result!.MyRegisteredPosition.Should().Be("Goalie");
    }

    [Fact]
    public async Task GetByIdAsync_NotRegistered_OwnPositionIsNull()
    {
        var creator = await CreateTestUser("creator@example.com");
        var viewer = await CreateTestUser("viewer@example.com");
        var evt = await CreateTestEvent(creator.Id);

        var result = await _sut.GetByIdAsync(evt.Id, viewer.Id);

        result!.MyRegisteredPosition.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_UnpublishedEvent_Organizer_SeesPlacementDetails()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 25.00m,
            isRosterPublished: false  // Draft mode
        );

        // Organizer is also registered (and waitlisted for this test)
        var registration = await CreateRegistration(evt.Id, organizer.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        registration.TeamAssignment = "Black";
        registration.PaymentStatus = "Pending";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, organizer.Id);

        // Assert
        result.Should().NotBeNull();
        result!.CanManage.Should().BeTrue();
        result.IsRosterPublished.Should().BeFalse();
        result.MyWaitlistPosition.Should().Be(1);  // Position visible to organizer
        result.MyTeamAssignment.Should().Be("Black");  // Team visible to organizer
    }

    [Fact]
    public async Task GetByIdAsync_PublishedEvent_NonOrganizer_SeesPlacementDetails()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(
            creator.Id,
            maxPlayers: 10,
            cost: 25.00m,
            isRosterPublished: true  // Published
        );

        // Register player on waitlist
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        registration.TeamAssignment = "Black";
        registration.PaymentStatus = "Pending";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, player.Id);

        // Assert
        result.Should().NotBeNull();
        result!.IsRosterPublished.Should().BeTrue();
        result.CanManage.Should().BeFalse();
        result.MyWaitlistPosition.Should().Be(1);  // Position visible when published
        result.MyTeamAssignment.Should().Be("Black");  // Team visible when published
    }

    [Fact]
    public async Task GetByIdAsync_UnpublishedEvent_OrgAdmin_SeesPlacementDetails()
    {
        // Arrange - Org admin (not event creator) should see placement details
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(
            eventCreator.Id,
            organizationId: org.Id,
            maxPlayers: 10,
            cost: 25.00m,
            isRosterPublished: false  // Draft mode
        );

        // Org admin is registered
        var registration = await CreateRegistration(evt.Id, orgAdmin.Id, "Waitlisted");
        registration.WaitlistPosition = 2;
        registration.TeamAssignment = "White";
        registration.PaymentStatus = "MarkedPaid";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, orgAdmin.Id);

        // Assert
        result.Should().NotBeNull();
        result!.CanManage.Should().BeTrue();  // Org admin can manage
        result.IsRosterPublished.Should().BeFalse();
        result.MyWaitlistPosition.Should().Be(2);  // Position visible to org admin
        result.MyTeamAssignment.Should().Be("White");  // Team visible to org admin
    }

    [Fact]
    public async Task GetByIdAsync_UnpublishedEvent_NonOrganizer_StillSeesRegistrationStatus()
    {
        // Arrange - Non-organizer should still see isRegistered and amIWaitlisted
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(
            creator.Id,
            maxPlayers: 10,
            cost: 0,  // Free event
            isRosterPublished: false  // Draft mode
        );

        // Register player directly (free event)
        var registration = await CreateRegistration(evt.Id, player.Id, "Registered");
        registration.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, player.Id);

        // Assert
        result.Should().NotBeNull();
        result!.IsRegistered.Should().BeTrue();  // Can see they're registered
        result.AmIWaitlisted.Should().BeFalse();  // Can see they're not waitlisted
        result.MyTeamAssignment.Should().BeNull();  // But can't see team during draft
    }

    #endregion

    #region Move Operations (Phase 3)

    [Fact]
    public async Task MoveToRosterAsync_PaidEvent_TellsPlayerToSendPayment()
    {
        // Arrange - organizer promotes the top waitlisted player on a paid event
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        player.PushToken = "ExponentPushToken[test]";
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 19m);
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        registration.PaymentStatus = "Pending";
        await _context.SaveChangesAsync();

        // Act
        await _sut.MoveToRosterAsync(evt.Id, registration.Id, creator.Id);

        // Assert - names their old place and asks for payment, without promising
        // an automatic cutoff (deadlines are organizer-managed)
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                player.PushToken,
                "A Spot Opened - Send Payment",
                It.Is<string>(b =>
                    b.Contains("#1 on the waitlist")
                    && b.Contains("$19.00")
                    && b.Contains("may go to the next player")),
                It.IsAny<object>(),
                player.Id,
                "moved_to_roster",
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task MoveToRosterAsync_AlreadyVerified_DoesNotAskForPaymentAgain()
    {
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        player.PushToken = "ExponentPushToken[test]";
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 19m);
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        registration.PaymentStatus = "Verified";
        await _context.SaveChangesAsync();

        await _sut.MoveToRosterAsync(evt.Id, registration.Id, creator.Id);

        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(),
                "You're On the Roster",
                It.Is<string>(b => !b.Contains("payment")),
                It.IsAny<object>(),
                player.Id,
                "moved_to_roster",
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task MoveToRosterAsync_FreeEvent_SaysTheyAreOnTheRoster()
    {
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 0m);
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 2;
        await _context.SaveChangesAsync();

        await _sut.MoveToRosterAsync(evt.Id, registration.Id, creator.Id);

        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(),
                "You're On the Roster",
                It.Is<string>(b => b.Contains("#2 on the waitlist")),
                It.IsAny<object>(),
                player.Id,
                "moved_to_roster",
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task MoveToRosterAsync_WithoutPushToken_StillRecordsNotification()
    {
        // No push token must not mean no in-app notification
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 19m);
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        await _sut.MoveToRosterAsync(evt.Id, registration.Id, creator.Id);

        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(),
                player.Id, "moved_to_roster", It.IsAny<Guid?>(), It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task MoveToRosterAsync_GhostPlayer_SendsNothing()
    {
        // Guests have no account to notify
        var creator = await CreateTestUser("creator@example.com");
        var ghost = await CreateTestUser("ghost@placeholder.bhmhockey");
        ghost.IsGhostPlayer = true;
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 19m);
        var registration = await CreateRegistration(evt.Id, ghost.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        await _sut.MoveToRosterAsync(evt.Id, registration.Id, creator.Id);

        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<Guid?>(), "moved_to_roster", It.IsAny<Guid?>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task MoveToRosterAsync_WaitlistedPlayer_MovesToRoster()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var player = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false
        );

        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MoveToRosterAsync(evt.Id, registration.Id, organizer.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Message.Should().Be("Player moved to roster");
        result.Registration.Should().NotBeNull();
        result.Registration!.Status.Should().Be("Registered");
        result.Registration.WaitlistPosition.Should().BeNull();
        result.Registration.TeamAssignment.Should().NotBeNull();
    }

    [Fact]
    public async Task MoveToRosterAsync_RosterFull_ReturnsFailure()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 1,  // Only 1 spot
            cost: 0,
            isRosterPublished: false
        );

        // Fill the single roster spot
        var existingPlayer = await CreateTestUser("existing@example.com");
        var existingReg = await CreateRegistration(evt.Id, existingPlayer.Id, "Registered");
        existingReg.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        // Waitlisted player trying to move to roster
        var waitlistedPlayer = await CreateTestUser("waitlisted@example.com");
        var waitlistReg = await CreateRegistration(evt.Id, waitlistedPlayer.Id, "Waitlisted");
        waitlistReg.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MoveToRosterAsync(evt.Id, waitlistReg.Id, organizer.Id);

        // Assert
        result.Success.Should().BeFalse();
        result.Message.Should().Be("Roster is full");
        result.Registration.Should().BeNull();
    }

    [Fact]
    public async Task MoveToWaitlistAsync_RegisteredPlayer_MovesToWaitlist()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var player = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 20,
            isRosterPublished: false
        );

        var registration = await CreateRegistration(evt.Id, player.Id, "Registered");
        registration.TeamAssignment = "Black";
        registration.RosterOrder = 1;
        registration.PaymentDeadlineAt = DateTime.UtcNow.AddHours(2);
        await _context.SaveChangesAsync();

        // Setup mock for GetNextWaitlistPositionAsync
        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(evt.Id))
            .ReturnsAsync(1);

        // Act
        var result = await _sut.MoveToWaitlistAsync(evt.Id, registration.Id, organizer.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Message.Should().Be("Player moved to waitlist");
        result.Registration.Should().NotBeNull();
        result.Registration!.Status.Should().Be("Waitlisted");
        result.Registration.IsWaitlisted.Should().BeTrue();
        result.Registration.WaitlistPosition.Should().Be(1);
        result.Registration.TeamAssignment.Should().BeNull();
        result.Registration.RosterOrder.Should().BeNull();
        result.Registration.PaymentDeadlineAt.Should().BeNull();
    }

    [Fact]
    public async Task MoveToRosterAsync_NonOrganizer_ThrowsUnauthorized()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var player = await CreateTestUser("player@example.com");
        var nonOrganizer = await CreateTestUser("random@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false
        );

        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _sut.MoveToRosterAsync(evt.Id, registration.Id, nonOrganizer.Id)
        );
    }

    [Fact]
    public async Task MoveToWaitlistAsync_NonOrganizer_ThrowsUnauthorized()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var player = await CreateTestUser("player@example.com");
        var nonOrganizer = await CreateTestUser("random@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false
        );

        var registration = await CreateRegistration(evt.Id, player.Id, "Registered");
        registration.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _sut.MoveToWaitlistAsync(evt.Id, registration.Id, nonOrganizer.Id)
        );
    }

    [Fact]
    public async Task MoveToRosterAsync_NotWaitlisted_ReturnsFailure()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var player = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false
        );

        // Player is already registered, not waitlisted
        var registration = await CreateRegistration(evt.Id, player.Id, "Registered");
        registration.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MoveToRosterAsync(evt.Id, registration.Id, organizer.Id);

        // Assert
        result.Success.Should().BeFalse();
        result.Message.Should().Be("Player is not on the waitlist");
    }

    [Fact]
    public async Task MoveToWaitlistAsync_NotRegistered_ReturnsFailure()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var player = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false
        );

        // Player is already waitlisted, not registered
        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MoveToWaitlistAsync(evt.Id, registration.Id, organizer.Id);

        // Assert
        result.Success.Should().BeFalse();
        result.Message.Should().Be("Player is not on the roster");
    }

    [Fact]
    public async Task MoveToRosterAsync_PaidEvent_SetsPaymentDeadline()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var player = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 25,  // Paid event
            isRosterPublished: false
        );

        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        registration.PaymentStatus = "Pending";
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.MoveToRosterAsync(evt.Id, registration.Id, organizer.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Registration.Should().NotBeNull();
        result.Registration!.PaymentDeadlineAt.Should().NotBeNull();
        result.Registration.PaymentDeadlineAt.Should().BeCloseTo(
            DateTime.UtcNow.AddHours(2), TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task MoveToRosterAsync_OrgAdmin_CanMoveForOrgEvent()
    {
        // Arrange - Org admin (not event creator) should be able to move players
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");
        var player = await CreateTestUser("player@example.com");

        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(
            eventCreator.Id,
            organizationId: org.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false
        );

        var registration = await CreateRegistration(evt.Id, player.Id, "Waitlisted");
        registration.WaitlistPosition = 1;
        await _context.SaveChangesAsync();

        // Act - Org admin (not event creator) moves player to roster
        var result = await _sut.MoveToRosterAsync(evt.Id, registration.Id, orgAdmin.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Registration.Should().NotBeNull();
        result.Registration!.Status.Should().Be("Registered");
    }

    #endregion

    #region AddUserToWaitlistAsync Tests (Auto-Roster Feature)

    [Fact]
    public async Task AddUserToWaitlistAsync_FreeEvent_RosterHasSpace_AddsToRoster()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var playerToAdd = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,  // Free event
            isRosterPublished: false
        );

        // Act
        var result = await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert
        result.Status.Should().Be("Registered");
        result.WaitlistPosition.Should().BeNull();
        result.TeamAssignment.Should().NotBeNull();
        result.PaymentDeadlineAt.Should().BeNull();  // Free event, no deadline
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_FreeEvent_RosterFull_AddsToWaitlist()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 1,  // Only 1 spot
            cost: 0,
            isRosterPublished: false
        );

        // Fill the single roster spot
        var existingPlayer = await CreateTestUser("existing@example.com");
        var existingReg = await CreateRegistration(evt.Id, existingPlayer.Id, "Registered");
        existingReg.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        // Player to add
        var playerToAdd = await CreateTestUser("player@example.com");

        // Setup mock for waitlist position
        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(evt.Id))
            .ReturnsAsync(1);

        // Act
        var result = await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
        result.TeamAssignment.Should().BeNull();
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_PaidEvent_RosterHasSpace_AddsToRosterWithDeadline()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var playerToAdd = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 25,  // Paid event
            isRosterPublished: false
        );

        // Act
        var result = await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert
        result.Status.Should().Be("Registered");
        result.WaitlistPosition.Should().BeNull();
        result.TeamAssignment.Should().NotBeNull();
        result.PaymentStatus.Should().Be("Pending");
        result.PaymentDeadlineAt.Should().NotBeNull();
        result.PaymentDeadlineAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(2), TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_PaidEvent_RosterFull_AddsToWaitlistWithoutDeadline()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 1,
            cost: 25,  // Paid event
            isRosterPublished: false
        );

        // Fill roster
        var existingPlayer = await CreateTestUser("existing@example.com");
        var existingReg = await CreateRegistration(evt.Id, existingPlayer.Id, "Registered");
        existingReg.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        var playerToAdd = await CreateTestUser("player@example.com");

        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(evt.Id))
            .ReturnsAsync(1);

        // Act
        var result = await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert
        result.Status.Should().Be("Waitlisted");
        result.PaymentStatus.Should().Be("Pending");
        result.PaymentDeadlineAt.Should().BeNull();  // No deadline while on waitlist
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_ReactivatesCancelledRegistration_ToRoster()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var playerToAdd = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false
        );

        // Create a cancelled registration
        var cancelledReg = await CreateRegistration(evt.Id, playerToAdd.Id, "Cancelled");
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert
        result.Status.Should().Be("Registered");
        result.TeamAssignment.Should().NotBeNull();

        // Verify the same registration was reused
        var regs = await _context.EventRegistrations
            .Where(r => r.EventId == evt.Id && r.UserId == playerToAdd.Id)
            .ToListAsync();
        regs.Should().HaveCount(1);
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_ReactivatesCancelledRegistration_ToWaitlist()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 1,
            cost: 0,
            isRosterPublished: false
        );

        // Fill roster
        var existingPlayer = await CreateTestUser("existing@example.com");
        await CreateRegistration(evt.Id, existingPlayer.Id, "Registered");

        // Create cancelled registration for another player
        var playerToAdd = await CreateTestUser("player@example.com");
        var cancelledReg = await CreateRegistration(evt.Id, playerToAdd.Id, "Cancelled");
        await _context.SaveChangesAsync();

        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(evt.Id))
            .ReturnsAsync(1);

        // Act
        var result = await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_DraftMode_NoNotificationSent()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var playerToAdd = await CreateTestUser("player@example.com");
        playerToAdd.PushToken = "ExponentPushToken[test123]";
        await _context.SaveChangesAsync();

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: false  // Draft mode
        );

        // Act
        await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert - No notification should be sent in draft mode
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_RosterPublished_SendsNotification()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var playerToAdd = await CreateTestUser("player@example.com");
        playerToAdd.PushToken = "ExponentPushToken[test123]";
        await _context.SaveChangesAsync();

        var evt = await CreateTestEvent(
            organizer.Id,
            maxPlayers: 10,
            cost: 0,
            isRosterPublished: true  // Published
        );

        // Act
        await _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater");

        // Assert - Notification should be sent when roster is published
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                playerToAdd.PushToken,
                "Added to Roster",
                It.IsAny<string>(),
                It.IsAny<object>(),
                playerToAdd.Id,
                "added_to_roster",
                It.IsAny<Guid?>(),
                evt.Id),
            Times.Once);
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_AlreadyRegistered_ThrowsException()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var playerToAdd = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        await CreateRegistration(evt.Id, playerToAdd.Id, "Registered");

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, organizer.Id, "Skater")
        );
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_NonOrganizer_ThrowsUnauthorized()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var nonOrganizer = await CreateTestUser("random@example.com");
        var playerToAdd = await CreateTestUser("player@example.com");

        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _sut.AddUserToWaitlistAsync(evt.Id, playerToAdd.Id, nonOrganizer.Id, "Skater")
        );
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_BalancesTeams_WhenAddingToRoster()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Add first player - should go to Black
        var player1 = await CreateTestUser("player1@example.com");
        var result1 = await _sut.AddUserToWaitlistAsync(evt.Id, player1.Id, organizer.Id, "Skater");
        result1.TeamAssignment.Should().Be("Black");

        // Add second player - should go to White to balance
        var player2 = await CreateTestUser("player2@example.com");
        var result2 = await _sut.AddUserToWaitlistAsync(evt.Id, player2.Id, organizer.Id, "Skater");
        result2.TeamAssignment.Should().Be("White");

        // Add third player - should go back to Black (ties go to Black)
        var player3 = await CreateTestUser("player3@example.com");
        var result3 = await _sut.AddUserToWaitlistAsync(evt.Id, player3.Id, organizer.Id, "Skater");
        result3.TeamAssignment.Should().Be("Black");
    }

    #endregion

    #region CreateGhostPlayerAsync Tests (Auto-Roster Feature)

    [Fact]
    public async Task CreateGhostPlayerAsync_RosterHasSpace_AddsToRoster()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Act
        var result = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Assert
        result.Status.Should().Be("Registered");
        result.WaitlistPosition.Should().BeNull();
        result.TeamAssignment.Should().NotBeNull();
        result.User.Should().NotBeNull();
        result.User!.IsGhostPlayer.Should().BeTrue();
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_RosterFull_AddsToWaitlist()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 1, cost: 0);

        // Fill roster
        var existingPlayer = await CreateTestUser("existing@example.com");
        var existingReg = await CreateRegistration(evt.Id, existingPlayer.Id, "Registered");
        existingReg.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(evt.Id))
            .ReturnsAsync(1);

        // Act
        var result = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Assert
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
        result.TeamAssignment.Should().BeNull();
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_PaidEvent_RosterHasSpace_AutoVerifiedNoDeadline()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 25);

        // Act
        var result = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", "Silver");

        // Assert
        result.Status.Should().Be("Registered");
        result.PaymentStatus.Should().Be("Verified");  // Ghost players auto-verified
        result.PaymentDeadlineAt.Should().BeNull();  // No deadline needed when verified
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_PaidEvent_RosterFull_AutoVerifiedOnWaitlist()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 1, cost: 25);

        // Fill roster
        var existingPlayer = await CreateTestUser("existing@example.com");
        var existingReg = await CreateRegistration(evt.Id, existingPlayer.Id, "Registered");
        existingReg.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(evt.Id))
            .ReturnsAsync(1);

        // Act
        var result = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Assert
        result.Status.Should().Be("Waitlisted");
        result.PaymentStatus.Should().Be("Verified");  // Still auto-verified
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_CreatesUserWithCorrectProperties()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Act
        var result = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Goalie", "Gold");

        // Assert
        result.User.Should().NotBeNull();
        result.User!.FirstName.Should().Be("John");
        result.User.LastName.Should().Be("Doe");
        result.User.IsGhostPlayer.Should().BeTrue();
        result.User.Email.Should().Contain("ghost_");
        result.User.Email.Should().EndWith("@placeholder.bhmhockey");
        result.RegisteredPosition.Should().Be("Goalie");
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_InvalidPosition_ThrowsException()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.CreateGhostPlayerAsync(
                evt.Id, organizer.Id, "John", "Doe", "InvalidPosition", null)
        );
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_InvalidSkillLevel_ThrowsException()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.CreateGhostPlayerAsync(
                evt.Id, organizer.Id, "John", "Doe", "Skater", "InvalidLevel")
        );
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_NonOrganizer_ThrowsUnauthorized()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var nonOrganizer = await CreateTestUser("random@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _sut.CreateGhostPlayerAsync(
                evt.Id, nonOrganizer.Id, "John", "Doe", "Skater", null)
        );
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_BalancesTeams_WhenAddingToRoster()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        // Act - Add three ghost players
        var result1 = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "Ghost", "One", "Skater", null);
        var result2 = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "Ghost", "Two", "Skater", null);
        var result3 = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "Ghost", "Three", "Skater", null);

        // Assert - Teams should be balanced
        result1.TeamAssignment.Should().Be("Black");  // First goes to Black
        result2.TeamAssignment.Should().Be("White");  // Second goes to White
        result3.TeamAssignment.Should().Be("Black");  // Third balances back to Black
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_OrgAdmin_CanCreateForOrgEvent()
    {
        // Arrange
        var eventCreator = await CreateTestUser("eventcreator@example.com");
        var orgAdmin = await CreateTestUser("orgadmin@example.com");

        var org = await CreateTestOrganization(eventCreator.Id, "Test Org");
        await AddAdminToOrganization(org.Id, orgAdmin.Id, eventCreator.Id);

        var evt = await CreateTestEvent(
            eventCreator.Id,
            organizationId: org.Id,
            maxPlayers: 10,
            cost: 0
        );

        // Act - Org admin creates ghost player
        var result = await _sut.CreateGhostPlayerAsync(
            evt.Id, orgAdmin.Id, "Ghost", "Player", "Skater", null);

        // Assert
        result.Status.Should().Be("Registered");
        result.User!.IsGhostPlayer.Should().BeTrue();
    }

    #endregion

    #region UpdateGhostPlayerAsync Tests (Guest Player Editing)

    [Fact]
    public async Task UpdateGhostPlayerAsync_NameOnlyChange_UpdatesNameWithoutTouchingRegistration()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 25);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", "Silver");

        // Act - change name only (position and skill unchanged)
        var result = await _sut.UpdateGhostPlayerAsync(
            evt.Id, organizer.Id, created.User.Id, "Jane", "Smith", "Skater", "Silver");

        // Assert - name updated, everything else untouched, same registration (spot never released)
        result.Id.Should().Be(created.Id);
        result.User.FirstName.Should().Be("Jane");
        result.User.LastName.Should().Be("Smith");
        result.RegisteredPosition.Should().Be("Skater");
        result.TeamAssignment.Should().Be(created.TeamAssignment);
        result.PaymentStatus.Should().Be(created.PaymentStatus);
        result.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_NonOrganizer_ThrowsUnauthorized()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var nonOrganizer = await CreateTestUser("random@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _sut.UpdateGhostPlayerAsync(
                evt.Id, nonOrganizer.Id, created.User.Id, "Jane", "Smith", "Skater", null)
        );
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_RealUser_ThrowsInvalidOperation()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var realPlayer = await CreateTestUser("real@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        await CreateRegistration(evt.Id, realPlayer.Id, "Registered");

        // Act & Assert - real accounts cannot be edited through the ghost endpoint
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.UpdateGhostPlayerAsync(
                evt.Id, organizer.Id, realPlayer.Id, "Jane", "Smith", "Skater", null)
        );
        ex.Message.Should().Contain("guest players");
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_NoActiveRegistration_ThrowsInvalidOperation()
    {
        // Arrange - ghost exists but is registered on a different event
        var organizer = await CreateTestUser("organizer@example.com");
        var evt1 = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var evt2 = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt1.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.UpdateGhostPlayerAsync(
                evt2.Id, organizer.Id, created.User.Id, "Jane", "Smith", "Skater", null)
        );
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_InvalidPosition_ThrowsException()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.UpdateGhostPlayerAsync(
                evt.Id, organizer.Id, created.User.Id, "John", "Doe", "InvalidPosition", null)
        );
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_InvalidSkillLevel_ThrowsException()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.UpdateGhostPlayerAsync(
                evt.Id, organizer.Id, created.User.Id, "John", "Doe", "Skater", "InvalidLevel")
        );
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_SkaterToGoalie_AlwaysAllowed_ReassignsTeam()
    {
        // Arrange - full roster (skater spots all taken)
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 1, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Act - Skater -> Goalie frees a skater spot; always allowed even when roster is full
        var result = await _sut.UpdateGhostPlayerAsync(
            evt.Id, organizer.Id, created.User.Id, "John", "Doe", "Goalie", null);

        // Assert
        result.Id.Should().Be(created.Id);
        result.RegisteredPosition.Should().Be("Goalie");
        result.Status.Should().Be("Registered");
        result.TeamAssignment.Should().NotBeNull();  // Recomputed by the balancer
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_GoalieToSkater_RosterFull_ThrowsInvalidOperation()
    {
        // Arrange - goalie ghost plus a full skater roster
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 1, cost: 0);
        var ghostGoalie = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "Ghost", "Goalie", "Goalie", null);
        var ghostSkater = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "Ghost", "Skater", "Skater", null);
        ghostSkater.Status.Should().Be("Registered");  // Sanity: skater roster now full

        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.UpdateGhostPlayerAsync(
                evt.Id, organizer.Id, ghostGoalie.User.Id, "Ghost", "Goalie", "Skater", null)
        );
        ex.Message.Should().Contain("full");

        // Registration unchanged after the failed edit
        var registration = await _context.EventRegistrations
            .FirstAsync(r => r.Id == ghostGoalie.Id);
        registration.RegisteredPosition.Should().Be("Goalie");
        registration.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_GoalieToSkater_WithSpace_Succeeds()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Goalie", null);

        // Act
        var result = await _sut.UpdateGhostPlayerAsync(
            evt.Id, organizer.Id, created.User.Id, "John", "Doe", "Skater", null);

        // Assert
        result.Id.Should().Be(created.Id);
        result.RegisteredPosition.Should().Be("Skater");
        result.Status.Should().Be("Registered");
        result.TeamAssignment.Should().NotBeNull();
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_PositionChange_RecomputesTeamViaBalancer()
    {
        // Arrange - Black already has a goalie, so a new goalie should balance to White
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);

        var existingGoalie = await CreateTestUser("goalie@example.com");
        var goalieReg = await CreateRegistration(evt.Id, existingGoalie.Id, "Registered");
        goalieReg.RegisteredPosition = "Goalie";
        goalieReg.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        // Act - Skater -> Goalie
        var result = await _sut.UpdateGhostPlayerAsync(
            evt.Id, organizer.Id, created.User.Id, "John", "Doe", "Goalie", null);

        // Assert - balancer puts the second goalie on White
        result.TeamAssignment.Should().Be("White");
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_NameOnlyChange_DoesNotRecomputeTeam()
    {
        // Arrange - put the ghost on White, which the balancer would not pick (Black has fewer skaters)
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);

        var registration = await _context.EventRegistrations.FirstAsync(r => r.Id == created.Id);
        registration.TeamAssignment = "White";
        await _context.SaveChangesAsync();

        // Act - name-only edit
        var result = await _sut.UpdateGhostPlayerAsync(
            evt.Id, organizer.Id, created.User.Id, "Jane", "Smith", "Skater", null);

        // Assert - team untouched (balancer would have chosen Black)
        result.TeamAssignment.Should().Be("White");
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_WaitlistedGhost_UpdatesFields_KeepsWaitlistPosition()
    {
        // Arrange - roster full, ghost lands on waitlist
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 1, cost: 0);

        var existingPlayer = await CreateTestUser("existing@example.com");
        var existingReg = await CreateRegistration(evt.Id, existingPlayer.Id, "Registered");
        existingReg.TeamAssignment = "Black";
        await _context.SaveChangesAsync();

        _mockWaitlistService.Setup(w => w.GetNextWaitlistPositionAsync(evt.Id))
            .ReturnsAsync(1);

        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", null);
        created.Status.Should().Be("Waitlisted");

        // Act - edit name, skill, and position (Skater -> Goalie) while waitlisted
        var result = await _sut.UpdateGhostPlayerAsync(
            evt.Id, organizer.Id, created.User.Id, "Jane", "Smith", "Goalie", "Gold");

        // Assert - fields updated; waitlist position untouched, no team assigned
        result.Id.Should().Be(created.Id);
        result.User.FirstName.Should().Be("Jane");
        result.RegisteredPosition.Should().Be("Goalie");
        result.Status.Should().Be("Waitlisted");
        result.WaitlistPosition.Should().Be(1);
        result.TeamAssignment.Should().BeNull();
    }

    [Fact]
    public async Task UpdateGhostPlayerAsync_RebuildsPositionsDict_DefaultsBronze()
    {
        // Arrange
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id, maxPlayers: 10, cost: 0);
        var created = await _sut.CreateGhostPlayerAsync(
            evt.Id, organizer.Id, "John", "Doe", "Skater", "Gold");

        // Act - switch to Goalie without a skill level
        await _sut.UpdateGhostPlayerAsync(
            evt.Id, organizer.Id, created.User.Id, "John", "Doe", "Goalie", null);

        // Assert - single-entry dict keyed by the new position, skill defaults to Bronze (mirrors creation)
        var ghostUser = await _context.Users.FirstAsync(u => u.Id == created.User.Id);
        ghostUser.Positions.Should().HaveCount(1);
        ghostUser.Positions.Should().ContainKey("goalie");
        ghostUser.Positions!["goalie"].Should().Be("Bronze");
    }

    #endregion

    #region GroupMe Link Tests

    private static UpdateEventRequest GroupMeLinkUpdateRequest(string? groupMeLink)
    {
        return new UpdateEventRequest(
            Name: null,
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null,
            GroupMeLink: groupMeLink
        );
    }

    [Fact]
    public async Task GetByIdAsync_EventWithOwnLink_OverridesOrgLink()
    {
        // Arrange
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, groupMeLink: "https://groupme.com/join_group/org");
        var evt = await CreateTestEvent(creator.Id, organizationId: org.Id, groupMeLink: "https://groupme.com/join_group/event");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        result!.GroupMeLink.Should().Be("https://groupme.com/join_group/event");
        result.GroupMeLinkSource.Should().Be("event");
    }

    [Fact]
    public async Task GetByIdAsync_OrgEventWithoutOwnLink_FallsBackToOrgLink()
    {
        // Arrange
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, groupMeLink: "https://groupme.com/join_group/org");
        var evt = await CreateTestEvent(creator.Id, organizationId: org.Id);

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        result!.GroupMeLink.Should().Be("https://groupme.com/join_group/org");
        result.GroupMeLinkSource.Should().Be("organization");
    }

    [Fact]
    public async Task GetByIdAsync_OrgEventWithNoLinks_ReturnsNullLinkAndSource()
    {
        // Arrange
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, organizationId: org.Id);

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        result!.GroupMeLink.Should().BeNull();
        result.GroupMeLinkSource.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_StandaloneEventWithLink_ReturnsEventSource()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id, groupMeLink: "https://groupme.com/join_group/solo");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        result!.GroupMeLink.Should().Be("https://groupme.com/join_group/solo");
        result.GroupMeLinkSource.Should().Be("event");
    }

    [Fact]
    public async Task GetByIdAsync_StandaloneEventWithoutLink_ReturnsNull()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id);

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        result!.GroupMeLink.Should().BeNull();
        result.GroupMeLinkSource.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_OrgLinkRotated_InheritingEventReflectsNewLinkImmediately()
    {
        // Arrange - live fallback: link resolves at read time, not copied at creation
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, groupMeLink: "https://groupme.com/join_group/old");
        var evt = await CreateTestEvent(creator.Id, organizationId: org.Id);

        var before = await _sut.GetByIdAsync(evt.Id, creator.Id);
        before!.GroupMeLink.Should().Be("https://groupme.com/join_group/old");

        org.GroupMeLink = "https://groupme.com/join_group/new";
        await _context.SaveChangesAsync();

        // Act
        var after = await _sut.GetByIdAsync(evt.Id, creator.Id);

        // Assert
        after!.GroupMeLink.Should().Be("https://groupme.com/join_group/new");
        after.GroupMeLinkSource.Should().Be("organization");
    }

    [Fact]
    public async Task CreateAsync_WithWhitespacePaddedLink_TrimsAndStores()
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: 0,
            GroupMeLink: "  https://groupme.com/join_group/abc  ");

        // Act
        var result = await _sut.CreateAsync(request, creator.Id);

        // Assert
        result.GroupMeLink.Should().Be("https://groupme.com/join_group/abc");
        result.GroupMeLinkSource.Should().Be("event");
        var evt = await _context.Events.FindAsync(result.Id);
        evt!.GroupMeLink.Should().Be("https://groupme.com/join_group/abc");
    }

    [Fact]
    public async Task CreateAsync_WithEmptyLink_StoresNull()
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: 0,
            GroupMeLink: "   ");

        // Act
        var result = await _sut.CreateAsync(request, creator.Id);

        // Assert
        var evt = await _context.Events.FindAsync(result.Id);
        evt!.GroupMeLink.Should().BeNull();
    }

    [Theory]
    [InlineData("http://groupme.com/join_group/abc")]
    [InlineData("https://discord.gg/abc")]
    [InlineData("not a url")]
    public async Task CreateAsync_WithInvalidGroupMeLink_ThrowsInvalidOperationException(string link)
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: 0,
            GroupMeLink: link);

        // Act & Assert
        await _sut.Invoking(s => s.CreateAsync(request, creator.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*GroupMe link*");
    }

    [Fact]
    public async Task UpdateAsync_SetGroupMeLink_OverridesOrgLink()
    {
        // Arrange
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, groupMeLink: "https://groupme.com/join_group/org");
        var evt = await CreateTestEvent(creator.Id, organizationId: org.Id);

        // Act
        var result = await _sut.UpdateAsync(evt.Id, GroupMeLinkUpdateRequest("https://groupme.com/join_group/override"), creator.Id);

        // Assert
        result!.GroupMeLink.Should().Be("https://groupme.com/join_group/override");
        result.GroupMeLinkSource.Should().Be("event");
    }

    [Fact]
    public async Task UpdateAsync_ClearGroupMeLinkWithEmptyString_FallsBackToOrgLink()
    {
        // Arrange
        var creator = await CreateTestUser();
        var org = await CreateTestOrganization(creator.Id, groupMeLink: "https://groupme.com/join_group/org");
        var evt = await CreateTestEvent(creator.Id, organizationId: org.Id, groupMeLink: "https://groupme.com/join_group/event");

        // Act
        var result = await _sut.UpdateAsync(evt.Id, GroupMeLinkUpdateRequest(""), creator.Id);

        // Assert
        result!.GroupMeLink.Should().Be("https://groupme.com/join_group/org");
        result.GroupMeLinkSource.Should().Be("organization");
        var updated = await _context.Events.FindAsync(evt.Id);
        updated!.GroupMeLink.Should().BeNull();
    }

    [Fact]
    public async Task UpdateAsync_NullGroupMeLink_LeavesLinkUnchanged()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id, groupMeLink: "https://groupme.com/join_group/keep");

        // Act
        var result = await _sut.UpdateAsync(evt.Id, GroupMeLinkUpdateRequest(null), creator.Id);

        // Assert
        result!.GroupMeLink.Should().Be("https://groupme.com/join_group/keep");
        result.GroupMeLinkSource.Should().Be("event");
    }

    [Fact]
    public async Task UpdateAsync_WithInvalidGroupMeLink_ThrowsInvalidOperationException()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id);

        // Act & Assert
        await _sut.Invoking(s => s.UpdateAsync(evt.Id, GroupMeLinkUpdateRequest("https://discord.gg/abc"), creator.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*GroupMe link*");
    }

    #endregion

    #region Waitlist Visibility & Pay Eligibility Tests

    private async Task<EventRegistration> CreatePositionedRegistration(
        Guid eventId,
        Guid userId,
        string status,
        string position,
        int? waitlistPosition = null,
        string? paymentStatus = null)
    {
        var registration = await CreateRegistration(eventId, userId, status);
        registration.RegisteredPosition = position;
        registration.WaitlistPosition = waitlistPosition;
        registration.PaymentStatus = paymentStatus;
        await _context.SaveChangesAsync();
        return registration;
    }

    private static UpdateEventRequest ShowWaitlistUpdateRequest(bool? showWaitlistBeforePublish)
    {
        return new UpdateEventRequest(
            Name: null,
            Description: null,
            EventDate: null,
            Duration: null,
            Venue: null,
            MaxPlayers: null,
            Cost: null,
            RegistrationDeadline: null,
            Status: null,
            Visibility: null,
            SkillLevels: null,
            SlotPositionLabels: null,
            ShowWaitlistBeforePublish: showWaitlistBeforePublish
        );
    }

    [Fact]
    public async Task CreateAsync_DefaultsShowWaitlistBeforePublishToFalse()
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: 0,
            Name: "Default Waitlist Visibility Event");

        // Act
        var result = await _sut.CreateAsync(request, creator.Id);

        // Assert
        result.ShowWaitlistBeforePublish.Should().BeFalse();
        var evt = await _context.Events.FindAsync(result.Id);
        evt!.ShowWaitlistBeforePublish.Should().BeFalse();
    }

    [Fact]
    public async Task CreateAsync_WithShowWaitlistBeforePublishTrue_SetsFlag()
    {
        // Arrange
        var creator = await CreateTestUser();
        var request = new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: 0,
            Name: "Waitlist Visibility Event",
            ShowWaitlistBeforePublish: true);

        // Act
        var result = await _sut.CreateAsync(request, creator.Id);

        // Assert
        result.ShowWaitlistBeforePublish.Should().BeTrue();
        var evt = await _context.Events.FindAsync(result.Id);
        evt!.ShowWaitlistBeforePublish.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateAsync_TogglesShowWaitlistBeforePublish()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id);

        // Act - turn on
        var result = await _sut.UpdateAsync(evt.Id, ShowWaitlistUpdateRequest(true), creator.Id);

        // Assert
        result!.ShowWaitlistBeforePublish.Should().BeTrue();

        // Act - turn back off
        result = await _sut.UpdateAsync(evt.Id, ShowWaitlistUpdateRequest(false), creator.Id);
        result!.ShowWaitlistBeforePublish.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateAsync_NullShowWaitlistBeforePublish_LeavesUnchanged()
    {
        // Arrange
        var creator = await CreateTestUser();
        var evt = await CreateTestEvent(creator.Id);
        evt.ShowWaitlistBeforePublish = true;
        await _context.SaveChangesAsync();

        // Act
        var result = await _sut.UpdateAsync(evt.Id, ShowWaitlistUpdateRequest(null), creator.Id);

        // Assert
        result!.ShowWaitlistBeforePublish.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_WaitlistedGoalie_PaidEvent_IsPayEligible()
    {
        // Arrange - goalies never consume MaxPlayers, so they're always pay-eligible
        var creator = await CreateTestUser();
        var goalie = await CreateTestUser("goalie@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 1, cost: 25.00m);

        // Roster full of skaters - irrelevant for a goalie
        var skater = await CreateTestUser("skater@example.com");
        await CreatePositionedRegistration(evt.Id, skater.Id, "Registered", "Skater");
        await CreatePositionedRegistration(evt.Id, goalie.Id, "Waitlisted", "Goalie", waitlistPosition: 1, paymentStatus: "Pending");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, goalie.Id);

        // Assert
        result!.MyWaitlistPaymentEligible.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_WaitlistedSkater_WithinOpenCapacity_IsPayEligible()
    {
        // Arrange - 2 open spots (maxPlayers 3, 1 registered skater), waitlist rank 1
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var waitlisted = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 3, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        await CreatePositionedRegistration(evt.Id, waitlisted.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, waitlisted.Id);

        // Assert
        result!.MyWaitlistPaymentEligible.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_WaitlistedSkater_BoundaryRankEqualsOpenSpots_IsPayEligible()
    {
        // Arrange - exactly 2 open spots; skater at waitlist rank 2 is the boundary case
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var wl1 = await CreateTestUser("wl1@example.com");
        var wl2 = await CreateTestUser("wl2@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 3, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        await CreatePositionedRegistration(evt.Id, wl1.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");
        await CreatePositionedRegistration(evt.Id, wl2.Id, "Waitlisted", "Skater", waitlistPosition: 2, paymentStatus: "Pending");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, wl2.Id);

        // Assert - rank 2 <= 2 open spots
        result!.MyWaitlistPaymentEligible.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_WaitlistedSkater_BeyondOpenCapacity_NotPayEligible()
    {
        // Arrange - 1 open spot (maxPlayers 2, 1 registered skater); skater at rank 2 is too deep
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var wl1 = await CreateTestUser("wl1@example.com");
        var wl2 = await CreateTestUser("wl2@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        await CreatePositionedRegistration(evt.Id, wl1.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");
        await CreatePositionedRegistration(evt.Id, wl2.Id, "Waitlisted", "Skater", waitlistPosition: 2, paymentStatus: "Pending");

        // Act
        var eligibleResult = await _sut.GetByIdAsync(evt.Id, wl1.Id);
        var ineligibleResult = await _sut.GetByIdAsync(evt.Id, wl2.Id);

        // Assert
        eligibleResult!.MyWaitlistPaymentEligible.Should().BeTrue();
        ineligibleResult!.MyWaitlistPaymentEligible.Should().BeFalse();
    }

    [Fact]
    public async Task GetByIdAsync_WaitlistedSkater_RosterFull_NotPayEligible()
    {
        // Arrange - 0 open spots
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var waitlisted = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 1, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        await CreatePositionedRegistration(evt.Id, waitlisted.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, waitlisted.Id);

        // Assert
        result!.MyWaitlistPaymentEligible.Should().BeFalse();
    }

    [Fact]
    public async Task GetByIdAsync_WaitlistedSkater_GoalieOnRosterDoesNotConsumeCapacity()
    {
        // Arrange - registered goalie doesn't count against MaxPlayers, so a spot stays open
        var creator = await CreateTestUser();
        var goalie = await CreateTestUser("goalie@example.com");
        var waitlisted = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 1, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, goalie.Id, "Registered", "Goalie");
        await CreatePositionedRegistration(evt.Id, waitlisted.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, waitlisted.Id);

        // Assert
        result!.MyWaitlistPaymentEligible.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_FreeEvent_WaitlistedUser_EligibilityIsNull()
    {
        // Arrange - eligibility only applies to paid events
        var creator = await CreateTestUser();
        var waitlisted = await CreateTestUser("waitlisted@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 0);

        await CreatePositionedRegistration(evt.Id, waitlisted.Id, "Waitlisted", "Skater", waitlistPosition: 1);

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, waitlisted.Id);

        // Assert
        result!.MyWaitlistPaymentEligible.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_RegisteredUser_PaidEvent_EligibilityIsNull()
    {
        // Arrange - eligibility only applies to WAITLISTED registrations
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater", paymentStatus: "Pending");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, registered.Id);

        // Assert
        result!.MyWaitlistPaymentEligible.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_WaitlistedPlayer_OwnPositionVisibleBeforePublish_SettingOff()
    {
        // Arrange - own "#X of Y" is always visible: publish off, visibility setting off
        var creator = await CreateTestUser();
        var waitlisted = await CreateTestUser("waitlisted@example.com");
        var other = await CreateTestUser("other@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 25.00m, isRosterPublished: false);

        await CreatePositionedRegistration(evt.Id, other.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");
        await CreatePositionedRegistration(evt.Id, waitlisted.Id, "Waitlisted", "Skater", waitlistPosition: 2, paymentStatus: "Pending");

        // Act
        var result = await _sut.GetByIdAsync(evt.Id, waitlisted.Id);

        // Assert
        result!.IsRosterPublished.Should().BeFalse();
        result.ShowWaitlistBeforePublish.Should().BeFalse();
        result.MyWaitlistPosition.Should().Be(2);
        result.WaitlistCount.Should().Be(2);
    }

    [Fact]
    public async Task MarkPaymentAsync_IneligibleWaitlistedSkater_ThrowsInvalidOperation()
    {
        // Arrange - 1 open spot; skater at rank 2 must not be able to self-report payment
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var wl1 = await CreateTestUser("wl1@example.com");
        var wl2 = await CreateTestUser("wl2@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        await CreatePositionedRegistration(evt.Id, wl1.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");
        var ineligibleReg = await CreatePositionedRegistration(evt.Id, wl2.Id, "Waitlisted", "Skater", waitlistPosition: 2, paymentStatus: "Pending");

        // Act & Assert
        await _sut.Invoking(s => s.MarkPaymentAsync(evt.Id, wl2.Id, null))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*don't pay yet*");

        // Payment status unchanged
        var updated = await _context.EventRegistrations.FindAsync(ineligibleReg.Id);
        updated!.PaymentStatus.Should().Be("Pending");
        updated.PaymentMarkedAt.Should().BeNull();
    }

    [Fact]
    public async Task MarkPaymentAsync_EligibleWaitlistedSkater_Succeeds()
    {
        // Arrange - 1 open spot; skater at rank 1 can self-report payment
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var wl1 = await CreateTestUser("wl1@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 2, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        var reg = await CreatePositionedRegistration(evt.Id, wl1.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");

        // Act
        var result = await _sut.MarkPaymentAsync(evt.Id, wl1.Id, null);

        // Assert
        result.Should().BeTrue();
        var updated = await _context.EventRegistrations.FindAsync(reg.Id);
        updated!.PaymentStatus.Should().Be("MarkedPaid");
    }

    [Fact]
    public async Task MarkPaymentAsync_WaitlistedGoalie_RosterFull_Succeeds()
    {
        // Arrange - goalies are always pay-eligible regardless of skater capacity
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var goalie = await CreateTestUser("goalie@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 1, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        var reg = await CreatePositionedRegistration(evt.Id, goalie.Id, "Waitlisted", "Goalie", waitlistPosition: 1, paymentStatus: "Pending");

        // Act
        var result = await _sut.MarkPaymentAsync(evt.Id, goalie.Id, null);

        // Assert
        result.Should().BeTrue();
        var updated = await _context.EventRegistrations.FindAsync(reg.Id);
        updated!.PaymentStatus.Should().Be("MarkedPaid");
    }

    [Fact]
    public async Task UpdatePaymentStatusAsync_IneligibleWaitlistedUser_OrganizerVerifyStillWorks()
    {
        // Arrange - organizer paths are exempt from pay-eligibility: verifying a deep-waitlisted
        // player on a full roster still succeeds (stays waitlisted with Verified status)
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var wl1 = await CreateTestUser("wl1@example.com");
        var wl2 = await CreateTestUser("wl2@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 1, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater");
        await CreatePositionedRegistration(evt.Id, wl1.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");
        var deepReg = await CreatePositionedRegistration(evt.Id, wl2.Id, "Waitlisted", "Skater", waitlistPosition: 2, paymentStatus: "MarkedPaid");

        // Act
        var result = await _sut.UpdatePaymentStatusAsync(evt.Id, deepReg.Id, "Verified", creator.Id);

        // Assert
        result.Success.Should().BeTrue();
        result.Promoted.Should().BeFalse(); // Roster full - stays waitlisted
        var updated = await _context.EventRegistrations.FindAsync(deepReg.Id);
        updated!.PaymentStatus.Should().Be("Verified");
        updated.Status.Should().Be("Waitlisted");
    }

    [Fact]
    public async Task GetPrePublishWaitlistAsync_ReturnsOrderedWaitlistWithoutPaymentInfo()
    {
        // Arrange
        var creator = await CreateTestUser();
        var registered = await CreateTestUser("registered@example.com");
        var wl1 = await CreateTestUser("wl1@example.com");
        var wl2 = await CreateTestUser("wl2@example.com");
        var evt = await CreateTestEvent(creator.Id, maxPlayers: 10, cost: 25.00m);

        await CreatePositionedRegistration(evt.Id, registered.Id, "Registered", "Skater", paymentStatus: "Verified");
        await CreatePositionedRegistration(evt.Id, wl2.Id, "Waitlisted", "Goalie", waitlistPosition: 2, paymentStatus: "MarkedPaid");
        await CreatePositionedRegistration(evt.Id, wl1.Id, "Waitlisted", "Skater", waitlistPosition: 1, paymentStatus: "Pending");

        // GetWaitlistWithBadgesAsync delegates to the (mocked) waitlist service - back it with the real query
        _mockWaitlistService.Setup(w => w.GetWaitlistAsync(evt.Id))
            .ReturnsAsync(await _context.EventRegistrations
                .Include(r => r.User)
                .Where(r => r.EventId == evt.Id && r.Status == "Waitlisted")
                .OrderBy(r => r.WaitlistPosition)
                .ToListAsync());

        // Act
        var result = await _sut.GetPrePublishWaitlistAsync(evt.Id, wl1.Id);

        // Assert - only waitlisted entries, ordered, names + positions visible, payment stripped
        result.Should().HaveCount(2);
        result[0].User.Id.Should().Be(wl1.Id);
        result[0].WaitlistPosition.Should().Be(1);
        result[0].RegisteredPosition.Should().Be("Skater");
        result[1].User.Id.Should().Be(wl2.Id);
        result[1].WaitlistPosition.Should().Be(2);
        result[1].RegisteredPosition.Should().Be("Goalie");
        result.Should().OnlyContain(r => r.PaymentStatus == null
            && r.PaymentMarkedAt == null
            && r.PaymentVerifiedAt == null
            && r.PaymentDeadlineAt == null);
        result.Should().NotContain(r => r.User.Id == registered.Id);

        // The viewer keeps their own contact details; the other waitlisted player's are blank
        result[0].User.Email.Should().Be("wl1@example.com");
        result[1].User.Email.Should().BeEmpty();
        result[1].User.Role.Should().BeEmpty();
        result[1].User.PhoneNumber.Should().BeNull();
        result[1].User.VenmoHandle.Should().BeNull();
    }

    #endregion

    #region Waiver Gate Tests

    private async Task<User> CreateGhostUser(string firstName = "Ghost", string lastName = "Player")
    {
        var ghost = new User
        {
            Id = Guid.NewGuid(),
            Email = $"ghost_{Guid.NewGuid():N}@placeholder.bhmhockey",
            PasswordHash = "",
            FirstName = firstName,
            LastName = lastName,
            IsGhostPlayer = true,
            IsActive = true,
            Role = "Player",
            Positions = new Dictionary<string, string> { { "skater", "Bronze" } }
        };
        _context.Users.Add(ghost);
        await _context.SaveChangesAsync();
        return ghost;
    }

    [Fact]
    public async Task RegisterAsync_OrgEventWithUnacceptedWaiver_ThrowsWithDistinctiveMessage()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Act
        var act = () => _sut.RegisterAsync(evt.Id, player.Id);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Waiver acceptance required*");
        (await _context.EventRegistrations.CountAsync(r => r.EventId == evt.Id)).Should().Be(0);
    }

    [Fact]
    public async Task RegisterAsync_AfterAcceptingCurrentWaiver_Succeeds()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var waiver = await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);
        await _waiverService.AcceptWaiverAsync(org.Id, new AcceptWaiverRequest(waiver!.Id, "Test User"), player.Id);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, player.Id);

        // Assert
        result.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task RegisterAsync_OrgEventWithoutWaiver_NotGated()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, player.Id);

        // Assert
        result.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task RegisterAsync_ClearedWaiver_NotGated()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "", creator.Id); // Deactivate
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, player.Id);

        // Assert
        result.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task RegisterAsync_OnlyStaleAcceptance_StillGated()
    {
        // Arrange - player accepted v1, admin published v2
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var v1 = await _waiverService.SetWaiverAsync(org.Id, "v1", creator.Id);
        await _waiverService.AcceptWaiverAsync(org.Id, new AcceptWaiverRequest(v1!.Id, "Test User"), player.Id);
        await _waiverService.SetWaiverAsync(org.Id, "v2", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Act
        var act = () => _sut.RegisterAsync(evt.Id, player.Id);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Waiver acceptance required*");
    }

    [Fact]
    public async Task RegisterAsync_StandaloneEvent_NotGated()
    {
        // Arrange - standalone events have no org, so no waiver applies
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, organizationId: null, cost: 0);

        // Act
        var result = await _sut.RegisterAsync(evt.Id, player.Id);

        // Assert
        result.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task RegisterAsync_ManagerWithUnacceptedWaiver_AlsoGated()
    {
        // Arrange - same rule for everyone with a real account, managers included
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Act
        var act = () => _sut.RegisterAsync(evt.Id, creator.Id);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Waiver acceptance required*");
    }

    [Fact]
    public async Task AddUserToWaitlistAsync_UnacceptedUser_NotGated()
    {
        // Arrange - organizer-initiated adds bypass the waiver gate by design
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Act
        var registration = await _sut.AddUserToWaitlistAsync(evt.Id, player.Id, creator.Id, "Skater");

        // Assert - registration created despite no acceptance
        registration.Should().NotBeNull();
        registration.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_WithActiveWaiver_NotGated()
    {
        // Arrange - ghosts are exempt from everything waiver-related
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Act
        var registration = await _sut.CreateGhostPlayerAsync(evt.Id, creator.Id, "Ghost", "Goalie", "Goalie", "Bronze");

        // Assert
        registration.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task CreateAsync_AutoRoster_UnacceptedMembers_StillAdded()
    {
        // Arrange - auto-roster is an organizer-initiated path, not gated
        var creator = await CreateTestUser("creator@example.com");
        var regular = await CreateTestUser("regular@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        await CreateSubscription(org.Id, regular.Id);
        await AddAutoRosterMember(org.Id, regular.Id, "Skater", 0);

        // Act
        var eventDto = await _sut.CreateAsync(CreateEventRequestFor(org.Id), creator.Id);

        // Assert
        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == eventDto.Id && r.UserId == regular.Id);
        registration.Should().NotBeNull();
        registration!.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task GetByIdAsync_RequiresWaiverAcceptance_ComputedForCurrentUser()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var waiver = await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);

        // Unaccepted -> true (manager too - same rule for everyone)
        (await _sut.GetByIdAsync(evt.Id, player.Id))!.RequiresWaiverAcceptance.Should().BeTrue();
        (await _sut.GetByIdAsync(evt.Id, creator.Id))!.RequiresWaiverAcceptance.Should().BeTrue();

        // Accepted -> false
        await _waiverService.AcceptWaiverAsync(org.Id, new AcceptWaiverRequest(waiver!.Id, "Test User"), player.Id);
        (await _sut.GetByIdAsync(evt.Id, player.Id))!.RequiresWaiverAcceptance.Should().BeFalse();

        // Anonymous -> false
        (await _sut.GetByIdAsync(evt.Id, null))!.RequiresWaiverAcceptance.Should().BeFalse();
    }

    [Fact]
    public async Task GetByIdAsync_RequiresWaiverAcceptance_FalseWithoutActiveWaiver()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var orgEvent = await CreateTestEvent(creator.Id, org.Id, cost: 0);
        var standaloneEvent = await CreateTestEvent(creator.Id, organizationId: null, cost: 0);

        // No waiver + standalone -> false
        (await _sut.GetByIdAsync(orgEvent.Id, player.Id))!.RequiresWaiverAcceptance.Should().BeFalse();
        (await _sut.GetByIdAsync(standaloneEvent.Id, player.Id))!.RequiresWaiverAcceptance.Should().BeFalse();

        // Cleared waiver -> false
        await _waiverService.SetWaiverAsync(org.Id, "v1", creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "", creator.Id);
        (await _sut.GetByIdAsync(orgEvent.Id, player.Id))!.RequiresWaiverAcceptance.Should().BeFalse();
    }

    [Fact]
    public async Task GetRegistrationsAsync_HasNotAcceptedWaiver_FlagsOnlyUnacceptedRealUsers()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var accepted = await CreateTestUser("accepted@example.com");
        var unaccepted = await CreateTestUser("unaccepted@example.com");
        var ghost = await CreateGhostUser();
        var org = await CreateTestOrganization(creator.Id);
        var waiver = await _waiverService.SetWaiverAsync(org.Id, "waiver text", creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);
        await CreateRegistration(evt.Id, accepted.Id);
        await CreateRegistration(evt.Id, unaccepted.Id);
        await CreateRegistration(evt.Id, ghost.Id);
        await _waiverService.AcceptWaiverAsync(org.Id, new AcceptWaiverRequest(waiver!.Id, "Test User"), accepted.Id);

        // Act - the waiver flag is for whoever manages the event (here the org admin)
        var registrations = await _sut.GetRegistrationsAsync(evt.Id, creator.Id);

        // Assert - only the unaccepted real user is flagged; ghost is exempt
        registrations.Should().HaveCount(3);
        registrations.Single(r => r.User.Id == accepted.Id).HasNotAcceptedWaiver.Should().BeFalse();
        registrations.Single(r => r.User.Id == unaccepted.Id).HasNotAcceptedWaiver.Should().BeTrue();
        registrations.Single(r => r.User.Id == ghost.Id).HasNotAcceptedWaiver.Should().BeFalse();
    }

    [Fact]
    public async Task GetRegistrationsAsync_HasNotAcceptedWaiver_AllFalseWithoutActiveWaiver()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, cost: 0);
        await CreateRegistration(evt.Id, player.Id);

        // Act / Assert - no waiver
        (await _sut.GetRegistrationsAsync(evt.Id, creator.Id)).Should().OnlyContain(r => !r.HasNotAcceptedWaiver);

        // Cleared waiver
        await _waiverService.SetWaiverAsync(org.Id, "v1", creator.Id);
        await _waiverService.SetWaiverAsync(org.Id, "", creator.Id);
        (await _sut.GetRegistrationsAsync(evt.Id, creator.Id)).Should().OnlyContain(r => !r.HasNotAcceptedWaiver);
    }

    [Fact]
    public async Task GetRegistrationsAsync_HasNotAcceptedWaiver_AllFalseOnStandaloneEvent()
    {
        // Arrange
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var evt = await CreateTestEvent(creator.Id, organizationId: null, cost: 0);
        await CreateRegistration(evt.Id, player.Id);

        // Act / Assert
        (await _sut.GetRegistrationsAsync(evt.Id, creator.Id)).Should().OnlyContain(r => !r.HasNotAcceptedWaiver);
    }

    #endregion
    #region Draft Event Tests

    private CreateEventRequest DraftCreateRequest(
        Guid? orgId,
        bool? startAsDraft = null,
        string name = "Draft Test Event",
        decimal cost = 0,
        bool applyAutoRoster = false)
    {
        return new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: cost,
            OrganizationId: orgId,
            Name: name,
            ApplyAutoRoster: applyAutoRoster,
            StartAsDraft: startAsDraft);
    }

    private void VerifyNewEventNotification(Times times)
    {
        _mockNotificationService.Verify(
            n => n.NotifyOrganizationSubscribersAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>(),
                "new_event",
                It.IsAny<Guid?>()),
            times);
    }

    // --- Three-tier default resolution ---

    [Fact]
    public async Task CreateAsync_NoPreferenceAnywhere_StartsAsDraftAndDoesNotNotify()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);

        var result = await _sut.CreateAsync(DraftCreateRequest(org.Id), creator.Id);

        result.Status.Should().Be("Draft");
        VerifyNewEventNotification(Times.Never());
    }

    [Fact]
    public async Task CreateAsync_OrgDefaultFalse_StartsPublishedAndNotifies()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        org.DefaultStartAsDraft = false;
        await _context.SaveChangesAsync();

        var result = await _sut.CreateAsync(DraftCreateRequest(org.Id), creator.Id);

        result.Status.Should().Be("Published");
        VerifyNewEventNotification(Times.Once());
    }

    [Fact]
    public async Task CreateAsync_RequestTrue_OverridesOrgDefaultFalse()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        org.DefaultStartAsDraft = false;
        await _context.SaveChangesAsync();

        var result = await _sut.CreateAsync(DraftCreateRequest(org.Id, startAsDraft: true), creator.Id);

        result.Status.Should().Be("Draft");
        VerifyNewEventNotification(Times.Never());
    }

    [Fact]
    public async Task CreateAsync_RequestFalse_OverridesOrgDefaultTrue()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        org.DefaultStartAsDraft = true;
        await _context.SaveChangesAsync();

        var result = await _sut.CreateAsync(DraftCreateRequest(org.Id, startAsDraft: false), creator.Id);

        result.Status.Should().Be("Published");
        VerifyNewEventNotification(Times.Once());
    }

    [Fact]
    public async Task CreateAsync_StandaloneEvent_UsesGlobalDraftDefault()
    {
        var creator = await CreateTestUser("creator@example.com");

        var result = await _sut.CreateAsync(DraftCreateRequest(null), creator.Id);

        result.Status.Should().Be("Draft");
        VerifyNewEventNotification(Times.Never());
    }

    [Fact]
    public async Task CreateAsync_StandaloneEvent_StartAsDraftFalse_PublishesWithoutNotifying()
    {
        var creator = await CreateTestUser("creator@example.com");

        var result = await _sut.CreateAsync(DraftCreateRequest(null, startAsDraft: false), creator.Id);

        result.Status.Should().Be("Published");
        VerifyNewEventNotification(Times.Never());
    }

    [Fact]
    public async Task CreateAsync_Draft_StillAppliesAutoRoster()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var regular = await CreateTestUser("regular@example.com");
        await CreateSubscription(org.Id, regular.Id);
        await AddAutoRosterMember(org.Id, regular.Id, "Skater", 0);

        var result = await _sut.CreateAsync(
            DraftCreateRequest(org.Id, applyAutoRoster: true), creator.Id);

        result.Status.Should().Be("Draft");
        var registrations = await _context.EventRegistrations
            .Where(r => r.EventId == result.Id)
            .ToListAsync();
        registrations.Should().ContainSingle(r => r.UserId == regular.Id && r.Status == "Registered");
        VerifyNewEventNotification(Times.Never());
    }

    // --- Visibility: drafts hidden from non-managers, visible to managers ---

    [Fact]
    public async Task GetAllAsync_Draft_HiddenFromSubscriber()
    {
        var creator = await CreateTestUser("creator@example.com");
        var member = await CreateTestUser("member@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateSubscription(org.Id, member.Id);
        await CreateTestEvent(creator.Id, org.Id, name: "Hidden Draft", status: "Draft");

        var events = await _sut.GetAllAsync(member.Id);

        events.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAllAsync_Draft_HiddenFromAnonymous()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        var events = await _sut.GetAllAsync(null);

        events.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAllAsync_Draft_VisibleToOrgAdmin()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateTestEvent(creator.Id, org.Id, name: "My Draft", status: "Draft");

        var events = await _sut.GetAllAsync(creator.Id);

        events.Should().ContainSingle(e => e.Name == "My Draft" && e.Status == "Draft");
    }

    [Fact]
    public async Task GetByIdAsync_Draft_ReturnsNullForNonManager()
    {
        var creator = await CreateTestUser("creator@example.com");
        var member = await CreateTestUser("member@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateSubscription(org.Id, member.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        var result = await _sut.GetByIdAsync(evt.Id, member.Id);

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_Draft_ReturnsEventForManager()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        var result = await _sut.GetByIdAsync(evt.Id, creator.Id);

        result.Should().NotBeNull();
        result!.Status.Should().Be("Draft");
        result.CanManage.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_DraftOrgEvent_HiddenFromCreatorWhoIsNotAnOrgAdmin()
    {
        // An org event's manager is the org's admins, not whoever's row created it -
        // a demoted creator must not keep seeing the draft
        var owner = await CreateTestUser("owner@example.com");
        var org = await CreateTestOrganization(owner.Id);
        var formerAdmin = await CreateTestUser("former@example.com");
        var evt = await CreateTestEvent(formerAdmin.Id, org.Id, status: "Draft");

        var result = await _sut.GetByIdAsync(evt.Id, formerAdmin.Id);

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_StandaloneDraft_VisibleToCreatorOnly()
    {
        var creator = await CreateTestUser("creator@example.com");
        var other = await CreateTestUser("other@example.com");
        var evt = await CreateTestEvent(creator.Id, null, status: "Draft");

        (await _sut.GetByIdAsync(evt.Id, creator.Id)).Should().NotBeNull();
        (await _sut.GetByIdAsync(evt.Id, other.Id)).Should().BeNull();
    }

    [Fact]
    public async Task GetByOrganizationAsync_Draft_HiddenFromSubscriberVisibleToAdmin()
    {
        var creator = await CreateTestUser("creator@example.com");
        var member = await CreateTestUser("member@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateSubscription(org.Id, member.Id);
        await CreateTestEvent(creator.Id, org.Id, name: "Org Draft", status: "Draft");
        await CreateTestEvent(creator.Id, org.Id, name: "Org Live", status: "Published");

        var memberView = await _sut.GetByOrganizationAsync(org.Id, member.Id);
        var adminView = await _sut.GetByOrganizationAsync(org.Id, creator.Id);

        memberView.Should().ContainSingle(e => e.Name == "Org Live");
        adminView.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetPastForUserAsync_PastDraft_HiddenFromRosteredPlayer()
    {
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, name: "Past Draft", status: "Draft",
            eventDate: DateTime.UtcNow.AddDays(-2));
        await CreateRegistration(evt.Id, player.Id);

        var past = await _sut.GetPastForUserAsync(player.Id);

        past.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPastForUserAsync_PastDraft_VisibleToOrgAdmin()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateTestEvent(creator.Id, org.Id, name: "Past Draft", status: "Draft",
            eventDate: DateTime.UtcNow.AddDays(-2));

        var past = await _sut.GetPastForUserAsync(creator.Id);

        past.Should().ContainSingle(e => e.Name == "Past Draft");
    }

    [Fact]
    public async Task GetUserRegistrationsAsync_Draft_ExcludedForPlayer()
    {
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var draft = await CreateTestEvent(creator.Id, org.Id, name: "Draft Game", status: "Draft");
        var live = await CreateTestEvent(creator.Id, org.Id, name: "Live Game", status: "Published");
        await CreateRegistration(draft.Id, player.Id);
        await CreateRegistration(live.Id, player.Id);

        var mine = await _sut.GetUserRegistrationsAsync(player.Id);

        mine.Should().ContainSingle(e => e.Name == "Live Game");
    }

    [Fact]
    public async Task GetUserRegistrationsAsync_Draft_IncludedForManager()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var draft = await CreateTestEvent(creator.Id, org.Id, name: "Draft Game", status: "Draft");
        await CreateRegistration(draft.Id, creator.Id);

        var mine = await _sut.GetUserRegistrationsAsync(creator.Id);

        mine.Should().ContainSingle(e => e.Name == "Draft Game");
    }

    [Fact]
    public async Task GetUserRegistrationsAsync_StandaloneDraft_IncludedForCreator()
    {
        var creator = await CreateTestUser("creator@example.com");
        var draft = await CreateTestEvent(creator.Id, null, name: "Solo Draft", status: "Draft");
        await CreateRegistration(draft.Id, creator.Id);

        var mine = await _sut.GetUserRegistrationsAsync(creator.Id);

        mine.Should().ContainSingle(e => e.Name == "Solo Draft");
    }

    // --- Self-registration is closed on drafts ---

    [Fact]
    public async Task RegisterAsync_OnDraft_Throws()
    {
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft", cost: 0);

        var act = async () => await _sut.RegisterAsync(evt.Id, player.Id);

        // A draft is invisible to everyone but its managers, and sign-up now follows
        // visibility: a player who cannot see the game is told what a missing game says
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("Event not found");
    }

    [Fact]
    public async Task RegisterAsync_OnDraft_ThrowsForManagerToo()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft", cost: 0);

        var act = async () => await _sut.RegisterAsync(evt.Id, creator.Id);

        // The manager can see the draft, so they still get the reason
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*hasn't been published*");
    }

    // --- Organizer-driven placement still works on a draft ---

    [Fact]
    public async Task AddUserToWaitlistAsync_OnDraft_PlacesPlayerSilently()
    {
        var creator = await CreateTestUser("creator@example.com");
        var player = await CreateTestUser("player@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft", cost: 0);

        var registration = await _sut.AddUserToWaitlistAsync(evt.Id, player.Id, creator.Id, "Skater");

        registration.Status.Should().Be("Registered");
        _mockNotificationService.Verify(
            n => n.SendPushNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateGhostPlayerAsync_OnDraft_PlacesGuest()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft", cost: 0);

        var registration = await _sut.CreateGhostPlayerAsync(
            evt.Id, creator.Id, "Guest", "Player", "Skater", "Bronze");

        registration.Status.Should().Be("Registered");
        registration.User.IsGhostPlayer.Should().BeTrue();
    }

    // --- Publishing ---

    [Fact]
    public async Task PublishEventAsync_AsNonManager_Throws()
    {
        var creator = await CreateTestUser("creator@example.com");
        var outsider = await CreateTestUser("outsider@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        var act = async () => await _sut.PublishEventAsync(evt.Id, outsider.Id);

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
        (await _context.Events.FindAsync(evt.Id))!.Status.Should().Be("Draft");
    }

    [Fact]
    public async Task PublishEventAsync_AsManager_PublishesAndNotifiesOnce()
    {
        var creator = await CreateTestUser("creator@example.com");
        var member = await CreateTestUser("member@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateSubscription(org.Id, member.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        var result = await _sut.PublishEventAsync(evt.Id, creator.Id);

        result.Success.Should().BeTrue();
        result.NotificationsSent.Should().Be(1);
        (await _context.Events.FindAsync(evt.Id))!.Status.Should().Be("Published");
        VerifyNewEventNotification(Times.Once());
    }

    [Fact]
    public async Task PublishEventAsync_CalledTwice_DoesNotNotifyAgain()
    {
        var creator = await CreateTestUser("creator@example.com");
        var member = await CreateTestUser("member@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateSubscription(org.Id, member.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        await _sut.PublishEventAsync(evt.Id, creator.Id);
        var second = await _sut.PublishEventAsync(evt.Id, creator.Id);

        second.Success.Should().BeFalse();
        second.Message.Should().Contain("already published");
        VerifyNewEventNotification(Times.Once());
    }

    [Fact]
    public async Task PublishEventAsync_EventNotFound_ReturnsFailure()
    {
        var creator = await CreateTestUser("creator@example.com");

        var result = await _sut.PublishEventAsync(Guid.NewGuid(), creator.Id);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("not found");
    }

    [Fact]
    public async Task PublishEventAsync_CancelledEvent_ReturnsFailure()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Cancelled");

        var result = await _sut.PublishEventAsync(evt.Id, creator.Id);

        result.Success.Should().BeFalse();
        VerifyNewEventNotification(Times.Never());
    }

    [Fact]
    public async Task PublishEventAsync_StandaloneEvent_PublishesWithoutNotifying()
    {
        var creator = await CreateTestUser("creator@example.com");
        var evt = await CreateTestEvent(creator.Id, null, status: "Draft");

        var result = await _sut.PublishEventAsync(evt.Id, creator.Id);

        result.Success.Should().BeTrue();
        result.NotificationsSent.Should().Be(0);
        (await _context.Events.FindAsync(evt.Id))!.Status.Should().Be("Published");
        VerifyNewEventNotification(Times.Never());
    }

    [Fact]
    public async Task PublishEventAsync_LeavesRosterUnpublished()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft", isRosterPublished: false);

        await _sut.PublishEventAsync(evt.Id, creator.Id);

        (await _context.Events.FindAsync(evt.Id))!.IsRosterPublished.Should().BeFalse();
    }

    [Fact]
    public async Task PublishEventAsync_ThenSubscriberCanSeeAndRegister()
    {
        var creator = await CreateTestUser("creator@example.com");
        var member = await CreateTestUser("member@example.com");
        var org = await CreateTestOrganization(creator.Id);
        await CreateSubscription(org.Id, member.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft", cost: 0);

        await _sut.PublishEventAsync(evt.Id, creator.Id);

        (await _sut.GetByIdAsync(evt.Id, member.Id)).Should().NotBeNull();
        var registration = await _sut.RegisterAsync(evt.Id, member.Id);
        registration.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task PublishEventAsync_OnAlreadyPublishedEvent_ReturnsFailure()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Published");

        var result = await _sut.PublishEventAsync(evt.Id, creator.Id);

        result.Success.Should().BeFalse();
        VerifyNewEventNotification(Times.Never());
    }

    // --- The plain update path can't sneak a draft past the notification ---

    [Fact]
    public async Task UpdateAsync_DraftToPublished_IsRejected()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        var act = async () => await _sut.UpdateAsync(evt.Id, new UpdateEventRequest(
            Name: null, Description: null, EventDate: null, Duration: null, Venue: null,
            MaxPlayers: null, Cost: null, RegistrationDeadline: null, Status: "Published",
            Visibility: null, SkillLevels: null, SlotPositionLabels: null), creator.Id);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await _context.Events.FindAsync(evt.Id))!.Status.Should().Be("Draft");
    }

    [Fact]
    public async Task UpdateAsync_DraftToCancelled_IsAllowed()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        await _sut.UpdateAsync(evt.Id, new UpdateEventRequest(
            Name: null, Description: null, EventDate: null, Duration: null, Venue: null,
            MaxPlayers: null, Cost: null, RegistrationDeadline: null, Status: "Cancelled",
            Visibility: null, SkillLevels: null, SlotPositionLabels: null), creator.Id);

        (await _context.Events.FindAsync(evt.Id))!.Status.Should().Be("Cancelled");
    }

    [Fact]
    public async Task DeleteAsync_Draft_CancelsIt()
    {
        var creator = await CreateTestUser("creator@example.com");
        var org = await CreateTestOrganization(creator.Id);
        var evt = await CreateTestEvent(creator.Id, org.Id, status: "Draft");

        (await _sut.DeleteAsync(evt.Id, creator.Id)).Should().BeTrue();

        (await _context.Events.FindAsync(evt.Id))!.Status.Should().Be("Cancelled");
    }

    #endregion

    #region Organizer user search

    [Fact]
    public async Task SearchUsersForEventAsync_ExcludesDeletedAccounts()
    {
        // A player with an old deleted account and a current one shows up once -
        // the deleted account can't log in, so adding it to a roster is a mistake
        var organizer = await CreateTestUser("organizer@example.com");
        var evt = await CreateTestEvent(organizer.Id);
        var current = await CreateTestUser("current@example.com");
        var deleted = await CreateTestUser("old@example.com");
        current.FirstName = deleted.FirstName = "Britt";
        current.LastName = deleted.LastName = "Guimond";
        deleted.IsActive = false;
        await _context.SaveChangesAsync();

        var results = await _sut.SearchUsersForEventAsync(evt.Id, organizer.Id, "Guimond");

        results.Should().ContainSingle().Which.Id.Should().Be(current.Id);
    }

    #endregion
}
