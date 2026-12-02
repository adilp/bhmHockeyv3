using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// Tests for UserService - protecting user profile integrity.
/// These tests ensure profile updates don't corrupt data.
/// </summary>
public class UserServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<IAccountSessionService> _mockSessions = new();
    private readonly Mock<IEventService> _mockEventService = new();
    private readonly UserService _sut;

    public UserServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(options);
        _sut = new UserService(_context, _mockSessions.Object, _mockEventService.Object,
            BHMHockey.Api.Tests.Security.TestSecurity.NoSettings());
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    private async Task<User> CreateTestUser(
        string email = "test@example.com",
        string firstName = "John",
        string lastName = "Doe",
        Dictionary<string, string>? positions = null,
        string? venmoHandle = null,
        string? phoneNumber = null)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = "hashed_password",
            FirstName = firstName,
            LastName = lastName,
            Positions = positions,
            VenmoHandle = venmoHandle,
            PhoneNumber = phoneNumber,
            Role = "Player",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    #region GetUserById Tests

    [Fact]
    public async Task GetUserByIdAsync_WithExistingUser_ReturnsUserDto()
    {
        // Arrange
        var user = await CreateTestUser();

        // Act
        var result = await _sut.GetUserByIdAsync(user.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Email.Should().Be(user.Email);
        result.FirstName.Should().Be(user.FirstName);
        result.LastName.Should().Be(user.LastName);
    }

    [Fact]
    public async Task GetUserByIdAsync_WithNonExistentId_ReturnsNull()
    {
        // Arrange
        var nonExistentId = Guid.NewGuid();

        // Act
        var result = await _sut.GetUserByIdAsync(nonExistentId);

        // Assert
        result.Should().BeNull();
    }

    #endregion

    #region UpdateProfile Tests

    [Fact]
    public async Task UpdateProfileAsync_DLeaguePlayer_StoresTeam()
    {
        // Arrange
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "D-League" } });

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "Killer Bees");

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().Be("Killer Bees");
    }

    [Fact]
    public async Task UpdateProfileAsync_TeamIsOptional_StaysNullWhenNotSet()
    {
        // Arrange - D-League player who never picks a team
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "D-League" } });

        var request = new UpdateUserProfileRequest(
            FirstName: "Jane", LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: null);

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().BeNull();
    }

    [Fact]
    public async Task UpdateProfileAsync_EmptyTeam_ClearsIt()
    {
        // Arrange
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "D-League" } });
        user.DLeagueTeam = "Bandits";
        await _context.SaveChangesAsync();

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "");

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().BeNull();
    }

    [Fact]
    public async Task UpdateProfileAsync_UnknownTeam_Throws()
    {
        // Arrange
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "D-League" } });

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "Mighty Ducks");

        // Act
        var act = () => _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Invalid D-League team*");
    }

    [Fact]
    public async Task UpdateProfileAsync_BronzePlayer_StoresTeam()
    {
        // Arrange - Bronze players often skate D-League too, so they get a team
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "Bronze" } });

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "Bombers");

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().Be("Bombers");
    }

    [Fact]
    public async Task UpdateProfileAsync_BronzeGoalie_StoresTeam()
    {
        // Arrange - eligibility comes from any position, not just skater
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "goalie", "Bronze" } });

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "Lawdog");

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().Be("Lawdog");
    }

    [Fact]
    public async Task UpdateProfileAsync_DroppingDLeagueButStillBronze_KeepsTeam()
    {
        // Arrange - a two-league player who now lists only Bronze is still eligible
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "D-League" } });
        user.DLeagueTeam = "Knuckleheads";
        await _context.SaveChangesAsync();

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: new Dictionary<string, string> { { "skater", "Bronze" } },
            VenmoHandle: null, DLeagueTeam: null);

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().Be("Knuckleheads");
    }

    [Fact]
    public async Task UpdateProfileAsync_LeavingDLeague_ClearsStaleTeam()
    {
        // Arrange - on a team, then moves up to Silver
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "D-League" } });
        user.DLeagueTeam = "Molar Bears";
        await _context.SaveChangesAsync();

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: new Dictionary<string, string> { { "skater", "Silver" } },
            VenmoHandle: null, DLeagueTeam: null);

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert - the affiliation does not linger
        result.DLeagueTeam.Should().BeNull();
    }

    [Fact]
    public async Task UpdateProfileAsync_BronzeMovingUpToGold_ClearsStaleTeam()
    {
        // Arrange - a Bronze player with a team is promoted out of eligibility
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "Bronze" } });
        user.DLeagueTeam = "Bandits";
        await _context.SaveChangesAsync();

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: new Dictionary<string, string> { { "skater", "Gold" } },
            VenmoHandle: null, DLeagueTeam: null);

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().BeNull();
    }

    [Fact]
    public async Task UpdateProfileAsync_NonDLeaguePlayer_CannotKeepATeam()
    {
        // Arrange - a Gold skater sending a team is ignored, not stored
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "Gold" } });

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "Bombers");

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().BeNull();
    }

    [Fact]
    public async Task UpdateProfileAsync_SilverPlayer_CannotKeepATeam()
    {
        // Arrange - Silver is not allowed in D-League either
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "skater", "Silver" } });

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "Bombers");

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().BeNull();
    }

    [Fact]
    public async Task UpdateProfileAsync_MixedLevels_KeepsTeamWhenOnePositionQualifies()
    {
        // Arrange - a Gold goalie who also skates Bronze stays eligible
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "goalie", "Gold" }, { "skater", "Bronze" } });

        var request = new UpdateUserProfileRequest(
            FirstName: null, LastName: null, PhoneNumber: null,
            Positions: null, VenmoHandle: null, DLeagueTeam: "Killer Bees");

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.DLeagueTeam.Should().Be("Killer Bees");
    }

    [Fact]
    public async Task UpdateProfileAsync_WithPartialData_OnlyUpdatesProvidedFields()
    {
        // Arrange
        var user = await CreateTestUser(
            firstName: "John",
            lastName: "Doe",
            positions: new Dictionary<string, string> { { "goalie", "Gold" } }
        );

        var request = new UpdateUserProfileRequest(
            FirstName: "Jane",
            LastName: null,
            PhoneNumber: null,
            Positions: null,
            VenmoHandle: null
        );

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.FirstName.Should().Be("Jane");      // Updated
        result.LastName.Should().Be("Doe");        // Preserved
        result.Positions.Should().ContainKey("goalie");  // Preserved
        result.Positions!["goalie"].Should().Be("Gold"); // Preserved
    }

    [Fact]
    public async Task UpdateProfileAsync_WithNullValues_PreservesExistingData()
    {
        // Arrange
        var user = await CreateTestUser(
            firstName: "John",
            lastName: "Doe",
            positions: new Dictionary<string, string> { { "skater", "Silver" } },
            venmoHandle: "john-doe",
            phoneNumber: "1234567890"
        );

        var request = new UpdateUserProfileRequest(
            FirstName: null,
            LastName: null,
            PhoneNumber: null,
            Positions: null,
            VenmoHandle: null
        );

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.FirstName.Should().Be("John");
        result.LastName.Should().Be("Doe");
        result.Positions.Should().ContainKey("skater");
        result.Positions!["skater"].Should().Be("Silver");
        result.VenmoHandle.Should().Be("john-doe");
        result.PhoneNumber.Should().Be("1234567890");
    }

    [Fact]
    public async Task UpdateProfileAsync_SetsUpdatedAtToUtcNow()
    {
        // Arrange
        var user = await CreateTestUser();
        var originalUpdatedAt = user.UpdatedAt;

        // Wait a bit to ensure time difference
        await Task.Delay(10);

        var request = new UpdateUserProfileRequest(
            FirstName: "Updated",
            LastName: null,
            PhoneNumber: null,
            Positions: null,
            VenmoHandle: null
        );

        // Act
        await _sut.UpdateProfileAsync(user.Id, request);
        var updatedUser = await _context.Users.FindAsync(user.Id);

        // Assert
        updatedUser!.UpdatedAt.Should().BeAfter(originalUpdatedAt);
        updatedUser.UpdatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task UpdateProfileAsync_WithNonExistentUser_ThrowsException()
    {
        // Arrange
        var nonExistentId = Guid.NewGuid();
        var request = new UpdateUserProfileRequest(
            FirstName: "Test",
            LastName: null,
            PhoneNumber: null,
            Positions: null,
            VenmoHandle: null
        );

        // Act
        var act = () => _sut.UpdateProfileAsync(nonExistentId, request);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [Fact]
    public async Task UpdateProfileAsync_WithAllFields_UpdatesAllFields()
    {
        // Arrange
        var user = await CreateTestUser();
        var request = new UpdateUserProfileRequest(
            FirstName: "Jane",
            LastName: "Smith",
            PhoneNumber: "9876543210",
            Positions: new Dictionary<string, string> { { "goalie", "Gold" }, { "skater", "Bronze" } },
            VenmoHandle: "jane-smith"
        );

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.FirstName.Should().Be("Jane");
        result.LastName.Should().Be("Smith");
        result.PhoneNumber.Should().Be("9876543210");
        result.Positions.Should().ContainKey("goalie");
        result.Positions!["goalie"].Should().Be("Gold");
        result.Positions.Should().ContainKey("skater");
        result.Positions["skater"].Should().Be("Bronze");
        result.VenmoHandle.Should().Be("jane-smith");
    }

    [Fact]
    public async Task UpdateProfileAsync_WithDualPositions_StoresBothPositions()
    {
        // Arrange
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "goalie", "Silver" } }
        );

        var request = new UpdateUserProfileRequest(
            FirstName: null,
            LastName: null,
            PhoneNumber: null,
            Positions: new Dictionary<string, string> { { "goalie", "Gold" }, { "skater", "Bronze" } },
            VenmoHandle: null
        );

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.Positions.Should().HaveCount(2);
        result.Positions.Should().ContainKey("goalie");
        result.Positions.Should().ContainKey("skater");
        result.Positions!["goalie"].Should().Be("Gold");
        result.Positions["skater"].Should().Be("Bronze");
    }

    [Fact]
    public async Task UpdateProfileAsync_WithSinglePosition_StoresSinglePosition()
    {
        // Arrange
        var user = await CreateTestUser();

        var request = new UpdateUserProfileRequest(
            FirstName: null,
            LastName: null,
            PhoneNumber: null,
            Positions: new Dictionary<string, string> { { "skater", "Silver" } },
            VenmoHandle: null
        );

        // Act
        var result = await _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        result.Positions.Should().HaveCount(1);
        result.Positions.Should().ContainKey("skater");
        result.Positions!["skater"].Should().Be("Silver");
    }

    #endregion

    #region Position Validation Tests

    [Fact]
    public async Task UpdateProfileAsync_WithEmptyPositions_ThrowsException()
    {
        // Arrange
        var user = await CreateTestUser(
            positions: new Dictionary<string, string> { { "goalie", "Gold" } }
        );

        var request = new UpdateUserProfileRequest(
            FirstName: null,
            LastName: null,
            PhoneNumber: null,
            Positions: new Dictionary<string, string>(), // Empty - invalid
            VenmoHandle: null
        );

        // Act
        var act = () => _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*at least one position*");
    }

    [Fact]
    public async Task UpdateProfileAsync_WithInvalidPositionKey_ThrowsException()
    {
        // Arrange
        var user = await CreateTestUser();

        var request = new UpdateUserProfileRequest(
            FirstName: null,
            LastName: null,
            PhoneNumber: null,
            Positions: new Dictionary<string, string> { { "forward", "Gold" } }, // Invalid key
            VenmoHandle: null
        );

        // Act
        var act = () => _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Invalid position key*");
    }

    [Fact]
    public async Task UpdateProfileAsync_WithInvalidSkillLevel_ThrowsException()
    {
        // Arrange
        var user = await CreateTestUser();

        var request = new UpdateUserProfileRequest(
            FirstName: null,
            LastName: null,
            PhoneNumber: null,
            Positions: new Dictionary<string, string> { { "goalie", "Platinum" } }, // Invalid skill level
            VenmoHandle: null
        );

        // Act
        var act = () => _sut.UpdateProfileAsync(user.Id, request);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Invalid skill level*");
    }

    #endregion

    #region UpdatePushToken Tests

    [Fact]
    public async Task UpdatePushTokenAsync_WithValidUser_UpdatesToken()
    {
        // Arrange
        var user = await CreateTestUser();
        var pushToken = "ExponentPushToken[xxxxxxxxxxxxxxxxxxxxxx]";

        // Act
        await _sut.UpdatePushTokenAsync(user.Id, pushToken);
        var updatedUser = await _context.Users.FindAsync(user.Id);

        // Assert
        updatedUser!.PushToken.Should().Be(pushToken);
    }

    [Fact]
    public async Task UpdatePushTokenAsync_WithNonExistentUser_ThrowsException()
    {
        // Arrange
        var nonExistentId = Guid.NewGuid();

        // Act
        var act = () => _sut.UpdatePushTokenAsync(nonExistentId, "some-token");

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [Fact]
    public async Task UpdatePushTokenAsync_SetsUpdatedAt()
    {
        // Arrange
        var user = await CreateTestUser();
        var originalUpdatedAt = user.UpdatedAt;
        await Task.Delay(10);

        // Act
        await _sut.UpdatePushTokenAsync(user.Id, "new-token");
        var updatedUser = await _context.Users.FindAsync(user.Id);

        // Assert
        updatedUser!.UpdatedAt.Should().BeAfter(originalUpdatedAt);
    }

    [Fact]
    public async Task UpdatePushTokenAsync_TokenHeldByAnotherAccount_MovesToTheCaller()
    {
        // Arrange: the first person signed in on this phone still holds its token
        const string deviceToken = "ExponentPushToken[shared-device]";
        var previous = await CreateTestUser(email: "previous@example.com");
        var current = await CreateTestUser(email: "current@example.com");
        await _sut.UpdatePushTokenAsync(previous.Id, deviceToken);

        // Act: a second person signs in on the same phone
        await _sut.UpdatePushTokenAsync(current.Id, deviceToken);

        // Assert: exactly one account holds the device's token - the one using it
        _context.ChangeTracker.Clear();
        (await _context.Users.FindAsync(current.Id))!.PushToken.Should().Be(deviceToken);
        (await _context.Users.FindAsync(previous.Id))!.PushToken.Should().BeNull();
        (await _context.Users.CountAsync(u => u.PushToken == deviceToken)).Should().Be(1);
    }

    [Fact]
    public async Task UpdatePushTokenAsync_TokenHeldBySeveralAccounts_ClearsAllOfThem()
    {
        // Arrange: rows left over from before tokens moved - several accounts, one device
        const string deviceToken = "ExponentPushToken[shared-device]";
        var first = await CreateTestUser(email: "first@example.com");
        var second = await CreateTestUser(email: "second@example.com");
        var deactivated = await CreateTestUser(email: "deactivated@example.com");
        first.PushToken = deviceToken;
        second.PushToken = deviceToken;
        deactivated.PushToken = deviceToken;
        deactivated.IsActive = false;
        await _context.SaveChangesAsync();
        var current = await CreateTestUser(email: "current@example.com");

        // Act
        await _sut.UpdatePushTokenAsync(current.Id, deviceToken);

        // Assert
        _context.ChangeTracker.Clear();
        var holders = await _context.Users.Where(u => u.PushToken == deviceToken).Select(u => u.Id).ToListAsync();
        holders.Should().Equal(current.Id);
    }

    [Fact]
    public async Task UpdatePushTokenAsync_LeavesOtherDevicesTokensAlone()
    {
        // Arrange: someone on a different phone
        var other = await CreateTestUser(email: "other@example.com");
        await _sut.UpdatePushTokenAsync(other.Id, "ExponentPushToken[other-device]");
        var otherUpdatedAt = (await _context.Users.FindAsync(other.Id))!.UpdatedAt;
        var current = await CreateTestUser(email: "current@example.com");

        // Act
        await _sut.UpdatePushTokenAsync(current.Id, "ExponentPushToken[this-device]");

        // Assert: the other account's row is not touched at all
        _context.ChangeTracker.Clear();
        var otherAfter = await _context.Users.FindAsync(other.Id);
        otherAfter!.PushToken.Should().Be("ExponentPushToken[other-device]");
        otherAfter.UpdatedAt.Should().Be(otherUpdatedAt);
    }

    [Fact]
    public async Task UpdatePushTokenAsync_SameAccountSavingItsTokenAgain_KeepsIt()
    {
        // Arrange: every app version re-sends the token after each login
        const string deviceToken = "ExponentPushToken[my-device]";
        var user = await CreateTestUser();
        await _sut.UpdatePushTokenAsync(user.Id, deviceToken);

        // Act
        await _sut.UpdatePushTokenAsync(user.Id, deviceToken);

        // Assert
        _context.ChangeTracker.Clear();
        (await _context.Users.FindAsync(user.Id))!.PushToken.Should().Be(deviceToken);
    }

    [Fact]
    public async Task UpdatePushTokenAsync_MovingAToken_LeavesThePreviousHoldersProfileIntact()
    {
        // Arrange
        const string deviceToken = "ExponentPushToken[shared-device]";
        var previous = await CreateTestUser(
            email: "previous@example.com",
            firstName: "Pat",
            lastName: "Previous",
            positions: new Dictionary<string, string> { { "skater", "Silver" } },
            venmoHandle: "@pat",
            phoneNumber: "205-555-0100");
        await _sut.UpdatePushTokenAsync(previous.Id, deviceToken);
        var current = await CreateTestUser(email: "current@example.com");

        // Act
        await _sut.UpdatePushTokenAsync(current.Id, deviceToken);

        // Assert: only the token left the previous account
        _context.ChangeTracker.Clear();
        var after = await _context.Users.FindAsync(previous.Id);
        after!.PushToken.Should().BeNull();
        after.Email.Should().Be("previous@example.com");
        after.FirstName.Should().Be("Pat");
        after.LastName.Should().Be("Previous");
        after.Positions.Should().BeEquivalentTo(new Dictionary<string, string> { { "skater", "Silver" } });
        after.VenmoHandle.Should().Be("@pat");
        after.PhoneNumber.Should().Be("205-555-0100");
        after.PasswordHash.Should().Be("hashed_password");
        after.IsActive.Should().BeTrue();
    }

    #endregion

    #region DeleteAccount Tests

    [Fact]
    public async Task DeleteAccountAsync_DeactivatesAndSignsTheAccountOutEverywhere()
    {
        var user = await CreateTestUser();
        user.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();

        await _sut.DeleteAccountAsync(user.Id);

        var deleted = await _context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        deleted.IsActive.Should().BeFalse();
        // Old tokens stay dead even if the account is ever reactivated
        deleted.TokenVersion.Should().Be(1);
        // A deleted account's device must stop getting its notifications
        deleted.PushToken.Should().BeNull();
        _mockSessions.Verify(s => s.Evict(user.Id), Times.Once);
    }

    [Fact]
    public async Task DeleteAccountAsync_WithNonExistentUser_ThrowsAndEvictsNothing()
    {
        var act = () => _sut.DeleteAccountAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not found*");
        _mockSessions.Verify(s => s.Evict(It.IsAny<Guid>()), Times.Never);
    }

    #endregion
}
