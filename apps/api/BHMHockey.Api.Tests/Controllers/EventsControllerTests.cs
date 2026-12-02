using System.Security.Claims;
using BHMHockey.Api.Controllers;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Controllers;

/// <summary>
/// Tests for EventsController - verifying event CRUD and registration endpoints.
/// </summary>
public class EventsControllerTests
{
    private readonly Mock<IEventService> _mockEventService;
    private readonly Mock<IWaitlistService> _mockWaitlistService;
    private readonly EventsController _controller;
    private readonly Guid _testUserId = Guid.NewGuid();
    private readonly Guid _testOrgId = Guid.NewGuid();
    private readonly Guid _testEventId = Guid.NewGuid();

    public EventsControllerTests()
    {
        _mockEventService = new Mock<IEventService>();
        _mockWaitlistService = new Mock<IWaitlistService>();
        _controller = new EventsController(_mockEventService.Object, _mockWaitlistService.Object, Mock.Of<ILogger<EventsController>>());
    }

    #region Test Helpers

    private void SetupAuthenticatedUser(Guid? userId = null, string role = "Organizer")
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, (userId ?? _testUserId).ToString()),
            new Claim(ClaimTypes.Role, role)
        };
        var identity = new ClaimsIdentity(claims, "TestAuth");
        var claimsPrincipal = new ClaimsPrincipal(identity);

        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = claimsPrincipal }
        };
    }

    private void SetupUnauthenticatedUser()
    {
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        };
    }

    private EventDto CreateEventDto(
        Guid? id = null,
        bool isRegistered = false,
        bool useDefaultOrg = true,
        Guid? organizationId = null,
        string? organizationName = "Test Organization",
        string visibility = "Public",
        bool isCreator = false,
        bool isRosterPublished = true,
        bool amIWaitlisted = false,
        bool showWaitlistBeforePublish = false)
    {
        // If useDefaultOrg is true and no explicit org is passed, use _testOrgId
        // If useDefaultOrg is false or explicit null is passed, use null
        var finalOrgId = useDefaultOrg && organizationId == null ? _testOrgId : organizationId;

        return new EventDto(
            Id: id ?? _testEventId,
            OrganizationId: finalOrgId,
            OrganizationName: organizationName,
            CreatorId: _testUserId,
            Name: "Test Event",
            Description: "Test Description",
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: "Test Venue",
            MaxPlayers: 20,
            RegisteredCount: 5,
            Cost: 25.00m,
            RegistrationDeadline: DateTime.UtcNow.AddDays(6),
            Status: "Published",
            Visibility: visibility,
            SkillLevels: null,           // Multi-skill levels
            IsRegistered: isRegistered,
            CanManage: isCreator,
            CreatedAt: DateTime.UtcNow,
            IsRosterPublished: isRosterPublished,  // Roster draft mode
            CreatorVenmoHandle: null,    // Phase 4
            MyPaymentStatus: null,       // Phase 4
            MyTeamAssignment: null,      // Team assignment
            UnpaidCount: null,           // Organizer view
            WaitlistCount: 0,            // Phase 5 - Waitlist
            MyWaitlistPosition: null,    // Phase 5 - Waitlist
            MyPaymentDeadline: null,     // Phase 5 - Waitlist
            AmIWaitlisted: amIWaitlisted,  // Phase 5 - Waitlist
            SlotPositionLabels: null,    // Slot position labels
            ShowWaitlistBeforePublish: showWaitlistBeforePublish  // Pre-publish waitlist visibility
        );
    }

    private UserDto CreateUserDto(Guid? id = null)
    {
        return new UserDto(
            Id: id ?? _testUserId,
            Email: "test@example.com",
            FirstName: "Test",
            LastName: "User",
            PhoneNumber: null,
            Positions: null,
            VenmoHandle: null,
            Role: "Player",
            CreatedAt: DateTime.UtcNow
        );
    }

    #endregion

    #region GetAll Tests

    [Fact]
    public async Task GetAll_WithNoAuth_ReturnsEventsWithoutRegistrationStatus()
    {
        // Arrange
        SetupUnauthenticatedUser();
        var events = new List<EventDto> { CreateEventDto() };
        _mockEventService.Setup(s => s.GetAllAsync(null))
            .ReturnsAsync(events);

        // Act
        var result = await _controller.GetAll(null);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedEvents = okResult.Value.Should().BeAssignableTo<List<EventDto>>().Subject;
        returnedEvents.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetAll_WithAuth_ReturnsEventsWithRegistrationStatus()
    {
        // Arrange
        SetupAuthenticatedUser();
        var events = new List<EventDto> { CreateEventDto(isRegistered: true) };
        _mockEventService.Setup(s => s.GetAllAsync(_testUserId))
            .ReturnsAsync(events);

        // Act
        var result = await _controller.GetAll(null);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedEvents = okResult.Value.Should().BeAssignableTo<List<EventDto>>().Subject;
        returnedEvents.First().IsRegistered.Should().BeTrue();
    }

    [Fact]
    public async Task GetAll_WithOrganizationId_ReturnsFilteredEvents()
    {
        // Arrange
        SetupAuthenticatedUser();
        var events = new List<EventDto> { CreateEventDto() };
        _mockEventService.Setup(s => s.GetByOrganizationAsync(_testOrgId, _testUserId))
            .ReturnsAsync(events);

        // Act
        var result = await _controller.GetAll(_testOrgId);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        _mockEventService.Verify(s => s.GetByOrganizationAsync(_testOrgId, _testUserId), Times.Once);
    }

    #endregion

    #region GetById Tests

    [Fact]
    public async Task GetById_WithValidId_ReturnsEvent()
    {
        // Arrange
        SetupAuthenticatedUser();
        var eventDto = CreateEventDto();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(eventDto);

        // Act
        var result = await _controller.GetById(_testEventId);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedEvent = okResult.Value.Should().BeOfType<EventDto>().Subject;
        returnedEvent.Id.Should().Be(_testEventId);
    }

    [Fact]
    public async Task GetById_WithInvalidId_Returns404()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync((EventDto?)null);

        // Act
        var result = await _controller.GetById(_testEventId);

        // Assert
        result.Result.Should().BeOfType<NotFoundResult>();
    }

    #endregion

    #region Create Tests

    [Fact]
    public async Task Create_WithValidRequest_ReturnsCreatedEvent()
    {
        // Arrange
        SetupAuthenticatedUser();
        var request = new CreateEventRequest(
            OrganizationId: _testOrgId,
            Name: "New Event",
            Description: "Description",
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 90,
            Venue: "Test Venue",
            MaxPlayers: 15,
            Cost: 30.00m,
            RegistrationDeadline: DateTime.UtcNow.AddDays(6)
        );
        var createdEvent = CreateEventDto();
        _mockEventService.Setup(s => s.CreateAsync(request, _testUserId))
            .ReturnsAsync(createdEvent);

        // Act
        var result = await _controller.Create(request);

        // Assert
        var createdResult = result.Result.Should().BeOfType<CreatedAtActionResult>().Subject;
        createdResult.ActionName.Should().Be(nameof(_controller.GetById));
        var returnedEvent = createdResult.Value.Should().BeOfType<EventDto>().Subject;
        returnedEvent.Should().NotBeNull();
    }

    [Fact]
    public async Task Create_ForAnOrganizationTheCallerDoesNotAdminister_ReturnsForbid()
    {
        // Arrange - the service refuses: the caller is not an admin of the organization
        SetupAuthenticatedUser();
        var request = new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: 0,
            OrganizationId: _testOrgId);
        _mockEventService.Setup(s => s.CreateAsync(request, _testUserId))
            .ThrowsAsync(new UnauthorizedAccessException("You must be an admin of the organization to create an event for it"));

        // Act
        var result = await _controller.Create(request);

        // Assert - 403, not 401 (a 401 would sign the app out) and not a 500
        result.Result.Should().BeOfType<ForbidResult>();
    }

    [Fact]
    public async Task Create_WhenServiceThrowsInvalidOperation_ReturnsBadRequest()
    {
        // Arrange - e.g. invalid GroupMe link or invalid visibility config
        SetupAuthenticatedUser();
        var request = new CreateEventRequest(
            EventDate: DateTime.UtcNow.AddDays(7),
            MaxPlayers: 10,
            Cost: 0,
            GroupMeLink: "https://discord.gg/abc"
        );
        _mockEventService.Setup(s => s.CreateAsync(request, _testUserId))
            .ThrowsAsync(new InvalidOperationException("GroupMe link must be an https://groupme.com URL (e.g., https://groupme.com/join_group/...)."));

        // Act
        var result = await _controller.Create(request);

        // Assert
        result.Result.Should().BeOfType<BadRequestObjectResult>();
    }

    #endregion

    #region Update Tests

    [Fact]
    public async Task Update_AsCreator_ReturnsUpdatedEvent()
    {
        // Arrange
        SetupAuthenticatedUser();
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
        var updatedEvent = CreateEventDto();
        _mockEventService.Setup(s => s.UpdateAsync(_testEventId, request, _testUserId))
            .ReturnsAsync(updatedEvent);

        // Act
        var result = await _controller.Update(_testEventId, request);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        okResult.Value.Should().BeOfType<EventDto>();
    }

    [Fact]
    public async Task Update_AsNonCreator_Returns404()
    {
        // Arrange
        SetupAuthenticatedUser();
        var request = new UpdateEventRequest("Updated", null, null, null, null, null, null, null, null, null, null, null);
        _mockEventService.Setup(s => s.UpdateAsync(_testEventId, request, _testUserId))
            .ReturnsAsync((EventDto?)null);

        // Act
        var result = await _controller.Update(_testEventId, request);

        // Assert
        result.Result.Should().BeOfType<NotFoundResult>();
    }

    [Fact]
    public async Task Update_WhenServiceThrowsInvalidOperation_ReturnsBadRequest()
    {
        // Arrange - e.g. invalid GroupMe link
        SetupAuthenticatedUser();
        var request = new UpdateEventRequest(null, null, null, null, null, null, null, null, null, null, null, null, GroupMeLink: "http://groupme.com/join_group/abc");
        _mockEventService.Setup(s => s.UpdateAsync(_testEventId, request, _testUserId))
            .ThrowsAsync(new InvalidOperationException("GroupMe link must be an https://groupme.com URL (e.g., https://groupme.com/join_group/...)."));

        // Act
        var result = await _controller.Update(_testEventId, request);

        // Assert
        result.Result.Should().BeOfType<BadRequestObjectResult>();
    }

    #endregion

    #region Delete Tests

    [Fact]
    public async Task Delete_AsCreator_Returns204NoContent()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.DeleteAsync(_testEventId, _testUserId))
            .ReturnsAsync(true);

        // Act
        var result = await _controller.Delete(_testEventId);

        // Assert
        result.Should().BeOfType<NoContentResult>();
    }

    [Fact]
    public async Task Delete_AsNonCreator_Returns404()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.DeleteAsync(_testEventId, _testUserId))
            .ReturnsAsync(false);

        // Act
        var result = await _controller.Delete(_testEventId);

        // Assert
        result.Should().BeOfType<NotFoundResult>();
    }

    #endregion

    #region Standalone Event Tests

    [Fact]
    public async Task Create_StandaloneEvent_WithNoOrganization_ReturnsCreatedEvent()
    {
        // Arrange
        SetupAuthenticatedUser();
        var request = new CreateEventRequest(
            OrganizationId: null, // No organization - standalone pickup game
            Name: "Pickup Hockey",
            Description: "Casual game",
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 90,
            Venue: "Local Rink",
            MaxPlayers: 12,
            Cost: 10.00m,
            RegistrationDeadline: null,
            Visibility: "Public"
        );
        var createdEvent = CreateEventDto(useDefaultOrg: false, organizationName: null);
        _mockEventService.Setup(s => s.CreateAsync(request, _testUserId))
            .ReturnsAsync(createdEvent);

        // Act
        var result = await _controller.Create(request);

        // Assert
        var createdResult = result.Result.Should().BeOfType<CreatedAtActionResult>().Subject;
        var returnedEvent = createdResult.Value.Should().BeOfType<EventDto>().Subject;
        returnedEvent.OrganizationId.Should().BeNull();
    }

    [Fact]
    public async Task Create_InviteOnlyEvent_ReturnsCreatedEvent()
    {
        // Arrange
        SetupAuthenticatedUser();
        var request = new CreateEventRequest(
            OrganizationId: null,
            Name: "Private Game",
            Description: "Invite only",
            EventDate: DateTime.UtcNow.AddDays(7),
            Duration: 60,
            Venue: "Private Rink",
            MaxPlayers: 10,
            Cost: 0m,
            RegistrationDeadline: null,
            Visibility: "InviteOnly"
        );
        var createdEvent = CreateEventDto(useDefaultOrg: false, organizationName: null, visibility: "InviteOnly", isCreator: true);
        _mockEventService.Setup(s => s.CreateAsync(request, _testUserId))
            .ReturnsAsync(createdEvent);

        // Act
        var result = await _controller.Create(request);

        // Assert
        var createdResult = result.Result.Should().BeOfType<CreatedAtActionResult>().Subject;
        var returnedEvent = createdResult.Value.Should().BeOfType<EventDto>().Subject;
        returnedEvent.Visibility.Should().Be("InviteOnly");
    }

    #endregion

    #region Registration Tests

    [Fact]
    public async Task Register_WhenNotRegistered_ReturnsSuccess()
    {
        // Arrange
        SetupAuthenticatedUser();
        var registrationResult = new RegistrationResultDto("Registered", null, "Successfully registered!");
        _mockEventService.Setup(s => s.RegisterAsync(_testEventId, _testUserId, null))
            .ReturnsAsync(registrationResult);

        // Act
        var result = await _controller.Register(_testEventId, null);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedResult = okResult.Value.Should().BeOfType<RegistrationResultDto>().Subject;
        returnedResult.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task Register_WhenAlreadyRegistered_Returns400()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.RegisterAsync(_testEventId, _testUserId, null))
            .ThrowsAsync(new InvalidOperationException("Already registered for this event"));

        // Act
        var result = await _controller.Register(_testEventId, null);

        // Assert
        result.Result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task Register_WhenEventFull_ReturnsWaitlisted()
    {
        // Arrange
        SetupAuthenticatedUser();
        var waitlistResult = new RegistrationResultDto("Waitlisted", 1, "Event is full. You're #1 on the waitlist.");
        _mockEventService.Setup(s => s.RegisterAsync(_testEventId, _testUserId, null))
            .ReturnsAsync(waitlistResult);

        // Act
        var result = await _controller.Register(_testEventId, null);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedResult = okResult.Value.Should().BeOfType<RegistrationResultDto>().Subject;
        returnedResult.Status.Should().Be("Waitlisted");
        returnedResult.WaitlistPosition.Should().Be(1);
    }

    [Fact]
    public async Task Register_WithPosition_PassesPositionToService()
    {
        // Arrange
        SetupAuthenticatedUser();
        var request = new RegisterForEventRequest("Goalie");
        var registrationResult = new RegistrationResultDto("Registered", null, "Successfully registered!");
        _mockEventService.Setup(s => s.RegisterAsync(_testEventId, _testUserId, "Goalie"))
            .ReturnsAsync(registrationResult);

        // Act
        var result = await _controller.Register(_testEventId, request);

        // Assert
        result.Result.Should().BeOfType<OkObjectResult>();
        _mockEventService.Verify(s => s.RegisterAsync(_testEventId, _testUserId, "Goalie"), Times.Once);
    }

    [Fact]
    public async Task CancelRegistration_WhenRegistered_Returns204()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.CancelRegistrationAsync(_testEventId, _testUserId))
            .ReturnsAsync(true);

        // Act
        var result = await _controller.CancelRegistration(_testEventId);

        // Assert
        result.Should().BeOfType<NoContentResult>();
    }

    [Fact]
    public async Task CancelRegistration_WhenNotRegistered_Returns404()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.CancelRegistrationAsync(_testEventId, _testUserId))
            .ReturnsAsync(false);

        // Act
        var result = await _controller.CancelRegistration(_testEventId);

        // Assert
        result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task GetRegistrations_ReturnsListOfRegistrations()
    {
        // Arrange
        SetupAuthenticatedUser();
        var registrations = new List<EventRegistrationDto>
        {
            new EventRegistrationDto(
                Id: Guid.NewGuid(),
                EventId: _testEventId,
                User: CreateUserDto(),
                Status: "Registered",
                RegisteredAt: DateTime.UtcNow,
                RegisteredPosition: "Skater",  // Position tracking
                PaymentStatus: null,           // Phase 4
                PaymentMarkedAt: null,         // Phase 4
                PaymentVerifiedAt: null,       // Phase 4
                TeamAssignment: null,          // Team assignment
                RosterOrder: null,             // Roster ordering
                WaitlistPosition: null,        // Phase 5 - Waitlist
                PromotedAt: null,              // Phase 5 - Waitlist
                PaymentDeadlineAt: null,       // Phase 5 - Waitlist
                IsWaitlisted: false            // Phase 5 - Waitlist
            )
        };
        // Controller checks the event exists (and roster visibility) before returning registrations
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateEventDto());
        _mockEventService.Setup(s => s.GetRegistrationsAsync(_testEventId, _testUserId))
            .ReturnsAsync(registrations);

        // Act
        var result = await _controller.GetRegistrations(_testEventId);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedRegistrations = okResult.Value.Should().BeAssignableTo<List<EventRegistrationDto>>().Subject;
        returnedRegistrations.Should().HaveCount(1);
    }

    private List<EventRegistrationDto> CreateWaitlistDtos()
    {
        return new List<EventRegistrationDto>
        {
            new EventRegistrationDto(
                Id: Guid.NewGuid(),
                EventId: _testEventId,
                User: CreateUserDto(Guid.NewGuid()),
                Status: "Waitlisted",
                RegisteredAt: DateTime.UtcNow,
                RegisteredPosition: "Skater",
                PaymentStatus: null,           // Payment info stripped pre-publish
                PaymentMarkedAt: null,
                PaymentVerifiedAt: null,
                TeamAssignment: null,
                RosterOrder: null,
                WaitlistPosition: 1,
                PromotedAt: null,
                PaymentDeadlineAt: null,
                IsWaitlisted: true
            )
        };
    }

    [Fact]
    public async Task GetRegistrations_Unpublished_SettingOn_RegisteredViewer_ReturnsPrePublishWaitlist()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateEventDto(isRosterPublished: false, showWaitlistBeforePublish: true, isRegistered: true));
        _mockEventService.Setup(s => s.GetPrePublishWaitlistAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateWaitlistDtos());

        // Act
        var result = await _controller.GetRegistrations(_testEventId);

        // Assert - waitlist-only view; full roster endpoint is never used
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returned = okResult.Value.Should().BeAssignableTo<List<EventRegistrationDto>>().Subject;
        returned.Should().HaveCount(1);
        returned[0].IsWaitlisted.Should().BeTrue();
        _mockEventService.Verify(s => s.GetRegistrationsAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task GetRegistrations_Unpublished_SettingOn_WaitlistedViewer_ReturnsPrePublishWaitlist()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateEventDto(isRosterPublished: false, showWaitlistBeforePublish: true, amIWaitlisted: true));
        _mockEventService.Setup(s => s.GetPrePublishWaitlistAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateWaitlistDtos());

        // Act
        var result = await _controller.GetRegistrations(_testEventId);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returned = okResult.Value.Should().BeAssignableTo<List<EventRegistrationDto>>().Subject;
        returned.Should().HaveCount(1);
        _mockEventService.Verify(s => s.GetRegistrationsAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task GetRegistrations_Unpublished_SettingOn_CasualViewer_ReturnsEmpty()
    {
        // Arrange - viewer is neither registered nor waitlisted
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateEventDto(isRosterPublished: false, showWaitlistBeforePublish: true));

        // Act
        var result = await _controller.GetRegistrations(_testEventId);

        // Assert - nothing leaks to casual viewers
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returned = okResult.Value.Should().BeAssignableTo<List<EventRegistrationDto>>().Subject;
        returned.Should().BeEmpty();
        _mockEventService.Verify(s => s.GetPrePublishWaitlistAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
        _mockEventService.Verify(s => s.GetRegistrationsAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task GetRegistrations_Unpublished_SettingOff_RegisteredViewer_ReturnsEmpty()
    {
        // Arrange - today's behavior when the setting is off
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateEventDto(isRosterPublished: false, isRegistered: true));

        // Act
        var result = await _controller.GetRegistrations(_testEventId);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returned = okResult.Value.Should().BeAssignableTo<List<EventRegistrationDto>>().Subject;
        returned.Should().BeEmpty();
        _mockEventService.Verify(s => s.GetPrePublishWaitlistAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task GetRegistrations_Anonymous_AsksTheServiceForTheAnonymousView()
    {
        // Arrange - nobody signed in, public game with a published roster. The endpoint
        // stays open; what an anonymous caller may see is decided by the service, which
        // must be told there is no viewer (null), never handed a default "show all".
        SetupUnauthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, null))
            .ReturnsAsync(CreateEventDto());
        _mockEventService.Setup(s => s.GetRegistrationsAsync(_testEventId, null))
            .ReturnsAsync(new List<EventRegistrationDto>());

        // Act
        var result = await _controller.GetRegistrations(_testEventId);

        // Assert
        result.Result.Should().BeOfType<OkObjectResult>();
        _mockEventService.Verify(s => s.GetRegistrationsAsync(_testEventId, null), Times.Once);
        _mockEventService.Verify(s => s.GetRegistrationsAsync(_testEventId, It.Is<Guid?>(v => v != null)), Times.Never);
    }

    [Fact]
    public async Task GetRegistrations_Unpublished_Organizer_ReturnsFullRoster()
    {
        // Arrange - canManage always sees everything regardless of the setting
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateEventDto(isRosterPublished: false, isCreator: true));
        _mockEventService.Setup(s => s.GetRegistrationsAsync(_testEventId, _testUserId))
            .ReturnsAsync(new List<EventRegistrationDto>());

        // Act
        await _controller.GetRegistrations(_testEventId);

        // Assert
        _mockEventService.Verify(s => s.GetRegistrationsAsync(_testEventId, _testUserId), Times.Once);
        _mockEventService.Verify(s => s.GetPrePublishWaitlistAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
    }

    #endregion

    #region Payment Tests

    [Fact]
    public async Task MarkPayment_WithValidRegistration_ReturnsOk()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.MarkPaymentAsync(_testEventId, _testUserId, null))
            .ReturnsAsync(true);

        // Act
        var result = await _controller.MarkPayment(_testEventId, null);

        // Assert
        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task MarkPayment_WhenNotRegistered_Returns400()
    {
        // Arrange
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.MarkPaymentAsync(_testEventId, _testUserId, null))
            .ReturnsAsync(false);

        // Act
        var result = await _controller.MarkPayment(_testEventId, null);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task MarkPayment_ForFreeEvent_Returns400()
    {
        // Arrange
        SetupAuthenticatedUser();
        // Service returns false for free events (Cost <= 0)
        _mockEventService.Setup(s => s.MarkPaymentAsync(_testEventId, _testUserId, null))
            .ReturnsAsync(false);

        // Act
        var result = await _controller.MarkPayment(_testEventId, null);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task MarkPayment_WhenAlreadyMarkedPaid_Returns400()
    {
        // Arrange
        SetupAuthenticatedUser();
        // Service returns false when PaymentStatus is not "Pending"
        _mockEventService.Setup(s => s.MarkPaymentAsync(_testEventId, _testUserId, null))
            .ReturnsAsync(false);

        // Act
        var result = await _controller.MarkPayment(_testEventId, null);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task MarkPayment_IneligibleWaitlistedPlayer_Returns400WithMessage()
    {
        // Arrange - service rejects ineligible waitlisted players with InvalidOperationException
        SetupAuthenticatedUser();
        var message = "You're on the waitlist and there isn't an open spot for you yet - don't pay yet. The organizer will reach out if a spot opens.";
        _mockEventService.Setup(s => s.MarkPaymentAsync(_testEventId, _testUserId, null))
            .ThrowsAsync(new InvalidOperationException(message));

        // Act
        var result = await _controller.MarkPayment(_testEventId, null);

        // Assert
        var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
        badRequest.Value!.ToString().Should().Contain("don't pay yet");
    }

    [Fact]
    public async Task UpdatePaymentStatus_AsOrganizer_ToVerified_ReturnsOk()
    {
        // Arrange
        SetupAuthenticatedUser();
        var registrationId = Guid.NewGuid();
        var request = new UpdatePaymentStatusRequest("Verified");
        var successResult = new PaymentUpdateResultDto(true, false, "Payment verified successfully", null);
        _mockEventService.Setup(s => s.UpdatePaymentStatusAsync(_testEventId, registrationId, "Verified", _testUserId))
            .ReturnsAsync(successResult);

        // Act
        var result = await _controller.UpdatePaymentStatus(_testEventId, registrationId, request);

        // Assert
        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task UpdatePaymentStatus_AsOrganizer_ToPending_ReturnsOk()
    {
        // Arrange
        SetupAuthenticatedUser();
        var registrationId = Guid.NewGuid();
        var request = new UpdatePaymentStatusRequest("Pending");
        var successResult = new PaymentUpdateResultDto(true, false, "Payment status reset to pending", null);
        _mockEventService.Setup(s => s.UpdatePaymentStatusAsync(_testEventId, registrationId, "Pending", _testUserId))
            .ReturnsAsync(successResult);

        // Act
        var result = await _controller.UpdatePaymentStatus(_testEventId, registrationId, request);

        // Assert
        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task UpdatePaymentStatus_AsNonOrganizer_Returns404()
    {
        // Arrange
        SetupAuthenticatedUser();
        var registrationId = Guid.NewGuid();
        var request = new UpdatePaymentStatusRequest("Verified");
        // Service returns failure result when user is not the event creator
        var failureResult = new PaymentUpdateResultDto(false, false, "You are not authorized to manage this event", null);
        _mockEventService.Setup(s => s.UpdatePaymentStatusAsync(_testEventId, registrationId, "Verified", _testUserId))
            .ReturnsAsync(failureResult);

        // Act
        var result = await _controller.UpdatePaymentStatus(_testEventId, registrationId, request);

        // Assert
        result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task UpdatePaymentStatus_WithInvalidStatus_Returns400()
    {
        // Arrange
        SetupAuthenticatedUser();
        var registrationId = Guid.NewGuid();
        var request = new UpdatePaymentStatusRequest("InvalidStatus");
        _mockEventService.Setup(s => s.UpdatePaymentStatusAsync(_testEventId, registrationId, "InvalidStatus", _testUserId))
            .ThrowsAsync(new InvalidOperationException("Invalid payment status. Must be 'Verified' or 'Pending'"));

        // Act
        var result = await _controller.UpdatePaymentStatus(_testEventId, registrationId, request);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>();
    }

    #endregion

    #region UpdateGhostPlayer Tests

    private EventRegistrationDto CreateGhostRegistrationDto(Guid ghostUserId)
    {
        return new EventRegistrationDto(
            Id: Guid.NewGuid(),
            EventId: _testEventId,
            User: new UserDto(
                Id: ghostUserId,
                Email: "ghost_abc@placeholder.bhmhockey",
                FirstName: "Jane",
                LastName: "Smith",
                PhoneNumber: null,
                Positions: new Dictionary<string, string> { { "skater", "Silver" } },
                VenmoHandle: null,
                Role: "Player",
                CreatedAt: DateTime.UtcNow,
                Badges: null,
                TotalBadgeCount: 0,
                IsGhostPlayer: true),
            Status: "Registered",
            RegisteredAt: DateTime.UtcNow,
            RegisteredPosition: "Skater",
            PaymentStatus: null,
            PaymentMarkedAt: null,
            PaymentVerifiedAt: null,
            TeamAssignment: "Black",
            RosterOrder: null,
            WaitlistPosition: null,
            PromotedAt: null,
            PaymentDeadlineAt: null,
            IsWaitlisted: false);
    }

    [Fact]
    public async Task UpdateGhostPlayer_AsOrganizer_ReturnsOkWithRegistration()
    {
        // Arrange
        SetupAuthenticatedUser();
        var ghostUserId = Guid.NewGuid();
        var request = new UpdateGhostPlayerRequest("Jane", "Smith", "Skater", "Silver");
        var updated = CreateGhostRegistrationDto(ghostUserId);
        _mockEventService.Setup(s => s.UpdateGhostPlayerAsync(
                _testEventId, _testUserId, ghostUserId, "Jane", "Smith", "Skater", "Silver"))
            .ReturnsAsync(updated);

        // Act
        var result = await _controller.UpdateGhostPlayer(_testEventId, ghostUserId, request);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        okResult.Value.Should().Be(updated);
    }

    [Fact]
    public async Task UpdateGhostPlayer_BusinessRuleViolation_Returns400WithMessage()
    {
        // Arrange - e.g. roster full for skaters on a Goalie -> Skater change
        SetupAuthenticatedUser();
        var ghostUserId = Guid.NewGuid();
        var request = new UpdateGhostPlayerRequest("Jane", "Smith", "Skater", null);
        var message = "The roster is full for skaters. Free up a skater spot before switching this guest from Goalie to Skater.";
        _mockEventService.Setup(s => s.UpdateGhostPlayerAsync(
                _testEventId, _testUserId, ghostUserId, "Jane", "Smith", "Skater", null))
            .ThrowsAsync(new InvalidOperationException(message));

        // Act
        var result = await _controller.UpdateGhostPlayer(_testEventId, ghostUserId, request);

        // Assert
        var badRequest = result.Result.Should().BeOfType<BadRequestObjectResult>().Subject;
        badRequest.Value!.ToString().Should().Contain("full for skaters");
    }

    [Fact]
    public async Task UpdateGhostPlayer_AsNonManager_ReturnsForbid()
    {
        // Arrange
        SetupAuthenticatedUser();
        var ghostUserId = Guid.NewGuid();
        var request = new UpdateGhostPlayerRequest("Jane", "Smith", "Skater", null);
        _mockEventService.Setup(s => s.UpdateGhostPlayerAsync(
                _testEventId, _testUserId, ghostUserId, "Jane", "Smith", "Skater", null))
            .ThrowsAsync(new UnauthorizedAccessException("You don't have permission to manage this event"));

        // Act
        var result = await _controller.UpdateGhostPlayer(_testEventId, ghostUserId, request);

        // Assert
        result.Result.Should().BeOfType<ForbidResult>();
    }

    #endregion

    #region ReorderWaitlist

    [Fact]
    public async Task ReorderWaitlist_LooksUpTheEventAsTheCaller_NotAnonymously()
    {
        SetupAuthenticatedUser();

        // Regression: the lookup used to omit the user, so GetByIdAsync applied
        // visibility rules anonymously and hid OrganizationMembers/InviteOnly
        // events from their own organizer - reordering 404'd.
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, null))
            .ReturnsAsync((EventDto?)null);
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync(CreateEventDto());
        _mockEventService.Setup(s => s.CanUserManageEventAsync(_testEventId, _testUserId))
            .ReturnsAsync(true);

        var request = new ReorderWaitlistRequest
        {
            Items = new List<WaitlistOrderItem>
            {
                new() { RegistrationId = Guid.NewGuid(), Position = 1 },
            },
        };

        var result = await _controller.ReorderWaitlist(_testEventId, request);

        result.Should().BeOfType<OkObjectResult>();
        _mockWaitlistService.Verify(
            w => w.ReorderWaitlistAsync(_testEventId, It.IsAny<List<WaitlistReorderItem>>()),
            Times.Once);
    }

    [Fact]
    public async Task ReorderWaitlist_EventNotVisibleToCaller_ReturnsNotFound()
    {
        SetupAuthenticatedUser();
        _mockEventService.Setup(s => s.GetByIdAsync(_testEventId, _testUserId))
            .ReturnsAsync((EventDto?)null);

        var request = new ReorderWaitlistRequest
        {
            Items = new List<WaitlistOrderItem>
            {
                new() { RegistrationId = Guid.NewGuid(), Position = 1 },
            },
        };

        var result = await _controller.ReorderWaitlist(_testEventId, request);

        result.Should().BeOfType<NotFoundResult>();
    }

    #endregion

    #region PublishEvent Tests

    [Fact]
    public async Task PublishEvent_AsManager_ReturnsOkWithResult()
    {
        SetupAuthenticatedUser();
        var expected = new PublishResultDto(true, "Event published successfully", 3);
        _mockEventService
            .Setup(s => s.PublishEventAsync(_testEventId, _testUserId))
            .ReturnsAsync(expected);

        var result = await _controller.PublishEvent(_testEventId);

        var ok = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().Be(expected);
    }

    [Fact]
    public async Task PublishEvent_WhenServiceReportsFailure_ReturnsBadRequest()
    {
        SetupAuthenticatedUser();
        _mockEventService
            .Setup(s => s.PublishEventAsync(_testEventId, _testUserId))
            .ReturnsAsync(new PublishResultDto(false, "Event is already published", 0));

        var result = await _controller.PublishEvent(_testEventId);

        result.Result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task PublishEvent_AsNonManager_ReturnsForbid()
    {
        SetupAuthenticatedUser();
        _mockEventService
            .Setup(s => s.PublishEventAsync(_testEventId, _testUserId))
            .ThrowsAsync(new UnauthorizedAccessException());

        var result = await _controller.PublishEvent(_testEventId);

        result.Result.Should().BeOfType<ForbidResult>();
    }

    #endregion
}
