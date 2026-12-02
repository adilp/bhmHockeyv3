using BHMHockey.Api.Controllers;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using System.Security.Claims;
using Xunit;

namespace BHMHockey.Api.Tests.Controllers;

/// <summary>
/// Tests for UsersController - verifying correct extraction of user identity from JWT claims.
/// These tests protect against authentication bypass and incorrect user identification.
/// </summary>
public class UsersControllerTests
{
    private readonly Mock<IUserService> _mockUserService;
    private readonly Mock<IOrganizationService> _mockOrgService;
    private readonly Mock<IEventService> _mockEventService;
    private readonly Mock<IBadgeService> _mockBadgeService;
    private readonly Mock<ITournamentTeamMemberService> _mockTournamentTeamMemberService;
    private readonly Mock<ITournamentService> _mockTournamentService;
    private readonly Mock<IOrganizationWaiverService> _mockWaiverService;
    private readonly UsersController _sut;

    public UsersControllerTests()
    {
        _mockUserService = new Mock<IUserService>();
        _mockOrgService = new Mock<IOrganizationService>();
        _mockEventService = new Mock<IEventService>();
        _mockBadgeService = new Mock<IBadgeService>();
        _mockTournamentTeamMemberService = new Mock<ITournamentTeamMemberService>();
        _mockTournamentService = new Mock<ITournamentService>();
        _mockWaiverService = new Mock<IOrganizationWaiverService>();
        _sut = new UsersController(
            _mockUserService.Object,
            _mockOrgService.Object,
            _mockEventService.Object,
            _mockBadgeService.Object,
            _mockTournamentTeamMemberService.Object,
            _mockTournamentService.Object,
            _mockWaiverService.Object,
            Mock.Of<ILogger<UsersController>>());
    }

    private void SetupControllerWithClaims(IEnumerable<Claim> claims)
    {
        var identity = new ClaimsIdentity(claims, "TestAuth");
        var principal = new ClaimsPrincipal(identity);

        _sut.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = principal }
        };
    }

    #region GetCurrentUser Endpoint Tests

    [Fact]
    public async Task GetCurrentUser_WithValidUser_ReturnsOkWithUser()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var expectedUser = new UserDto(
            userId, "test@example.com", "John", "Doe", null, null, null, "Player", DateTime.UtcNow);

        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockUserService.Setup(s => s.GetUserByIdAsync(userId)).ReturnsAsync(expectedUser);

        // Act
        var result = await _sut.GetCurrentUser();

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        okResult.Value.Should().Be(expectedUser);
    }

    [Fact]
    public async Task GetCurrentUser_WithNonExistentUser_ReturnsNotFound()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockUserService.Setup(s => s.GetUserByIdAsync(userId)).ReturnsAsync((UserDto?)null);

        // Act
        var result = await _sut.GetCurrentUser();

        // Assert
        result.Result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task GetCurrentUser_WithInvalidClaims_ReturnsUnauthorized()
    {
        // Arrange - no claims
        SetupControllerWithClaims(new List<Claim>());

        // Act
        var result = await _sut.GetCurrentUser();

        // Assert
        result.Result.Should().BeOfType<UnauthorizedObjectResult>();
    }

    #endregion

    #region UpdateProfile Endpoint Tests

    [Fact]
    public async Task UpdateProfile_WithValidRequest_ReturnsOkWithUpdatedUser()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var positions = new Dictionary<string, string> { { "skater", "Gold" } };
        var request = new UpdateUserProfileRequest("Jane", "Smith", "1234567890", positions, "jane-smith");
        var expectedUser = new UserDto(
            userId, "test@example.com", "Jane", "Smith", "1234567890", positions, "jane-smith", "Player", DateTime.UtcNow);

        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockUserService.Setup(s => s.UpdateProfileAsync(userId, request)).ReturnsAsync(expectedUser);

        // Act
        var result = await _sut.UpdateProfile(request);

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        okResult.Value.Should().Be(expectedUser);
    }

    [Fact]
    public async Task UpdateProfile_WithInvalidUser_ReturnsBadRequest()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new UpdateUserProfileRequest("Jane", null, null, null, null);

        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockUserService.Setup(s => s.UpdateProfileAsync(userId, request))
            .ThrowsAsync(new InvalidOperationException("User not found"));

        // Act
        var result = await _sut.UpdateProfile(request);

        // Assert
        result.Result.Should().BeOfType<BadRequestObjectResult>();
    }

    #endregion

    #region UpdatePushToken Endpoint Tests

    [Fact]
    public async Task UpdatePushToken_WithValidToken_ReturnsOk()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new UpdatePushTokenRequest("ExponentPushToken[xxxxx]");

        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockUserService.Setup(s => s.UpdatePushTokenAsync(userId, request.PushToken, It.IsAny<string?>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _sut.UpdatePushToken(request);

        // Assert
        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task UpdatePushToken_WithInvalidUser_ReturnsBadRequest()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new UpdatePushTokenRequest("token");

        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockUserService.Setup(s => s.UpdatePushTokenAsync(userId, request.PushToken, It.IsAny<string?>()))
            .ThrowsAsync(new InvalidOperationException("User not found"));

        // Act
        var result = await _sut.UpdatePushToken(request);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>();
    }

    #endregion

    #region GetMySubscriptions Endpoint Tests

    [Fact]
    public async Task GetMySubscriptions_WithValidUser_ReturnsOkWithSubscriptions()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var orgDto = new OrganizationDto(
            Guid.NewGuid(), "Test Org", "Description", "Boston", new List<string> { "Gold" }, Guid.NewGuid(), 10, true, false, DateTime.UtcNow, null, null, null, null, null, null, null);
        var subscriptions = new List<OrganizationSubscriptionDto>
        {
            new OrganizationSubscriptionDto(Guid.NewGuid(), orgDto, true, DateTime.UtcNow)
        };

        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockOrgService.Setup(s => s.GetUserSubscriptionsAsync(userId)).ReturnsAsync(subscriptions);

        // Act
        var result = await _sut.GetMySubscriptions();

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedSubs = okResult.Value as List<OrganizationSubscriptionDto>;
        returnedSubs.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetMySubscriptions_WithInvalidClaims_ReturnsUnauthorized()
    {
        // Arrange - no claims
        SetupControllerWithClaims(new List<Claim>());

        // Act
        var result = await _sut.GetMySubscriptions();

        // Assert
        result.Result.Should().BeOfType<UnauthorizedObjectResult>();
    }

    [Fact]
    public async Task GetMySubscriptions_WithNoSubscriptions_ReturnsEmptyList()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockOrgService.Setup(s => s.GetUserSubscriptionsAsync(userId))
            .ReturnsAsync(new List<OrganizationSubscriptionDto>());

        // Act
        var result = await _sut.GetMySubscriptions();

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedSubs = okResult.Value as List<OrganizationSubscriptionDto>;
        returnedSubs.Should().BeEmpty();
    }

    #endregion

    #region GetMyRegistrations Endpoint Tests

    [Fact]
    public async Task GetMyRegistrations_WithValidUser_ReturnsOkWithEvents()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var events = new List<EventDto>
        {
            new EventDto(
                Id: Guid.NewGuid(),
                OrganizationId: Guid.NewGuid(),
                OrganizationName: "Test Org",
                CreatorId: userId,
                Name: "Test Event",
                Description: "Description",
                EventDate: DateTime.UtcNow.AddDays(7),
                Duration: 60,
                Venue: "Test Venue",
                MaxPlayers: 20,
                RegisteredCount: 5,
                Cost: 25.00m,
                RegistrationDeadline: DateTime.UtcNow.AddDays(6),
                Status: "Published",
                Visibility: "Public",
                SkillLevels: null,           // Multi-skill levels
                IsRegistered: true,
                CanManage: false,
                CreatedAt: DateTime.UtcNow,
                IsRosterPublished: true,     // Roster draft mode
                CreatorVenmoHandle: null,    // Phase 4
                MyPaymentStatus: null,       // Phase 4
                MyTeamAssignment: null,      // Team assignment
                UnpaidCount: null,           // Organizer view
                WaitlistCount: 0,            // Phase 5 - Waitlist
                MyWaitlistPosition: null,    // Phase 5 - Waitlist
                MyPaymentDeadline: null,     // Phase 5 - Waitlist
                AmIWaitlisted: false,        // Phase 5 - Waitlist
                SlotPositionLabels: null     // Slot position labels
            )
        };

        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockEventService.Setup(s => s.GetUserRegistrationsAsync(userId)).ReturnsAsync(events);

        // Act
        var result = await _sut.GetMyRegistrations();

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedEvents = okResult.Value as List<EventDto>;
        returnedEvents.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetMyRegistrations_WithInvalidClaims_ReturnsUnauthorized()
    {
        // Arrange - no claims
        SetupControllerWithClaims(new List<Claim>());

        // Act
        var result = await _sut.GetMyRegistrations();

        // Assert
        result.Result.Should().BeOfType<UnauthorizedObjectResult>();
    }

    [Fact]
    public async Task GetMyRegistrations_WithNoRegistrations_ReturnsEmptyList()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        _mockEventService.Setup(s => s.GetUserRegistrationsAsync(userId))
            .ReturnsAsync(new List<EventDto>());

        // Act
        var result = await _sut.GetMyRegistrations();

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returnedEvents = okResult.Value as List<EventDto>;
        returnedEvents.Should().BeEmpty();
    }

    #endregion

    #region Pending Waivers Endpoint Tests

    [Fact]
    public async Task GetMyPendingWaivers_ReturnsPendingListForCurrentUser()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var claims = new List<Claim> { new Claim("sub", userId.ToString()) };
        SetupControllerWithClaims(claims);
        var pending = new List<PendingWaiverDto>
        {
            new PendingWaiverDto(
                Guid.NewGuid(),
                "Test Org",
                new OrganizationWaiverDto(Guid.NewGuid(), Guid.NewGuid(), "Waiver text", 2, DateTime.UtcNow))
        };
        _mockWaiverService.Setup(s => s.GetPendingWaiversAsync(userId)).ReturnsAsync(pending);

        // Act
        var result = await _sut.GetMyPendingWaivers();

        // Assert
        var okResult = result.Result.Should().BeOfType<OkObjectResult>().Subject;
        var returned = okResult.Value.Should().BeAssignableTo<List<PendingWaiverDto>>().Subject;
        returned.Should().HaveCount(1);
        returned[0].OrganizationName.Should().Be("Test Org");
        returned[0].Waiver.Version.Should().Be(2);
    }

    [Fact]
    public async Task GetMyPendingWaivers_WithNoClaims_ReturnsUnauthorized()
    {
        // Arrange
        SetupControllerWithClaims(new List<Claim>());

        // Act
        var result = await _sut.GetMyPendingWaivers();

        // Assert
        result.Result.Should().BeOfType<UnauthorizedObjectResult>();
    }

    #endregion
}
