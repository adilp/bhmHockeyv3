using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using BHMHockey.Api.Tests.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// Tests for AuthService - the most security-critical code in the app.
/// These tests protect our authentication system.
/// </summary>
public class AuthServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<IConfiguration> _mockConfig;
    private readonly Mock<INotificationService> _mockNotificationService;
    private readonly Mock<IAccountSessionService> _mockSessions = new();
    private readonly AuthService _sut; // System Under Test

    public AuthServiceTests()
    {
        // Create in-memory database with unique name for test isolation
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(options);

        // Setup JWT configuration
        _mockConfig = new Mock<IConfiguration>();
        _mockConfig.Setup(c => c["Jwt:Secret"]).Returns("test-secret-key-that-is-at-least-32-characters-long!");
        _mockConfig.Setup(c => c["Jwt:Issuer"]).Returns("test-issuer");
        _mockConfig.Setup(c => c["Jwt:Audience"]).Returns("test-audience");
        _mockConfig.Setup(c => c["Jwt:ExpiryMinutes"]).Returns("60");

        _mockNotificationService = new Mock<INotificationService>();
        _sut = CreateService(_mockConfig.Object);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    private AuthService CreateService(IConfiguration configuration) =>
        new(_context, configuration, _mockNotificationService.Object, _mockSessions.Object, NullLogger<AuthService>.Instance,
            TestSecurity.NewThrottle(), TimeProvider.System,
            TestSecurity.VerificationOff(), Mock.Of<IPasswordResetService>());

    #region Registration Tests

    [Fact]
    public async Task RegisterAsync_WithValidData_CreatesUserAndReturnsToken()
    {
        // Arrange
        var request = new RegisterRequest("test@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Act
        var result = await _sut.RegisterAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.Token.Should().NotBeNullOrEmpty();
        result.User.Email.Should().Be("test@example.com");
        result.User.FirstName.Should().Be("John");
        result.User.LastName.Should().Be("Doe");
    }

    [Fact]
    public async Task RegisterAsync_WithDuplicateEmail_ThrowsInvalidOperationException()
    {
        // Arrange
        var request = new RegisterRequest("dupe@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);
        await _sut.RegisterAsync(request);

        // Act
        var act = () => _sut.RegisterAsync(request);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already exists*");
    }

    [Fact]
    public async Task RegisterAsync_HashesPassword_NeverStoresPlaintext()
    {
        // Arrange
        var plainPassword = "Blue-Line-Pass-7";
        var request = new RegisterRequest("hash@example.com", plainPassword, "John", "Doe", null, null, null);

        // Act
        await _sut.RegisterAsync(request);
        var user = await _context.Users.FirstAsync(u => u.Email == "hash@example.com");

        // Assert
        user.PasswordHash.Should().NotBe(plainPassword);
        BCrypt.Net.BCrypt.Verify(plainPassword, user.PasswordHash).Should().BeTrue();
    }

    [Fact]
    public async Task RegisterAsync_GeneratesUniqueRefreshToken()
    {
        // Arrange
        var request1 = new RegisterRequest("user1@example.com", "Blue-Line-Pass-7", "User", "One", null, null, null);
        var request2 = new RegisterRequest("user2@example.com", "Blue-Line-Pass-7", "User", "Two", null, null, null);

        // Act
        var result1 = await _sut.RegisterAsync(request1);
        var result2 = await _sut.RegisterAsync(request2);

        // Assert
        result1.RefreshToken.Should().NotBeNullOrEmpty();
        result2.RefreshToken.Should().NotBeNullOrEmpty();
        result1.RefreshToken.Should().NotBe(result2.RefreshToken);
    }

    [Fact]
    public async Task RegisterAsync_SetsUserRoleToPlayer()
    {
        // Arrange
        var request = new RegisterRequest("role@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Act
        var result = await _sut.RegisterAsync(request);

        // Assert
        result.User.Role.Should().Be("Player");
    }

    [Fact]
    public async Task RegisterAsync_CreatesActiveUser()
    {
        // Arrange
        var request = new RegisterRequest("active@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Act
        await _sut.RegisterAsync(request);
        var user = await _context.Users.FirstAsync(u => u.Email == "active@example.com");

        // Assert
        user.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task RegisterAsync_WithPhoneNumber_StoresPhoneNumber()
    {
        // Arrange
        var request = new RegisterRequest("phone@example.com", "Blue-Line-Pass-7", "John", "Doe", "1234567890", null, null);

        // Act
        var result = await _sut.RegisterAsync(request);

        // Assert
        result.User.PhoneNumber.Should().Be("1234567890");
    }

    #endregion

    #region Login Tests

    [Fact]
    public async Task LoginAsync_WithValidCredentials_ReturnsAuthResponse()
    {
        // Arrange
        await _sut.RegisterAsync(new RegisterRequest("login@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var loginRequest = new LoginRequest("login@example.com", "Blue-Line-Pass-7");

        // Act
        var result = await _sut.LoginAsync(loginRequest);

        // Assert
        result.Should().NotBeNull();
        result.Token.Should().NotBeNullOrEmpty();
        result.User.Email.Should().Be("login@example.com");
    }

    [Fact]
    public async Task LoginAsync_WithWrongPassword_ThrowsUnauthorizedException()
    {
        // Arrange
        await _sut.RegisterAsync(new RegisterRequest("wrong@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));

        // Act
        var act = () => _sut.LoginAsync(new LoginRequest("wrong@example.com", "WrongPassword!"));

        // Assert
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task LoginAsync_WithNonExistentEmail_ThrowsUnauthorizedException()
    {
        // Act
        var act = () => _sut.LoginAsync(new LoginRequest("nonexistent@example.com", "Blue-Line-Pass-7"));

        // Assert
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task LoginAsync_WithInactiveAccount_ThrowsUnauthorizedException()
    {
        // Arrange
        await _sut.RegisterAsync(new RegisterRequest("inactive@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var user = await _context.Users.FirstAsync(u => u.Email == "inactive@example.com");
        user.IsActive = false;
        await _context.SaveChangesAsync();

        // Act
        var act = () => _sut.LoginAsync(new LoginRequest("inactive@example.com", "Blue-Line-Pass-7"));

        // Assert
        await act.Should().ThrowAsync<UnauthorizedAccessException>()
            .WithMessage("*deleted*");
    }

    #endregion

    #region JWT Token Tests

    [Fact]
    public async Task GenerateJwtToken_ContainsRequiredClaims()
    {
        // Arrange
        var request = new RegisterRequest("claims@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Act
        var result = await _sut.RegisterAsync(request);
        var handler = new JwtSecurityTokenHandler();
        var token = handler.ReadJwtToken(result.Token);

        // Assert
        token.Claims.Should().Contain(c => c.Type == JwtRegisteredClaimNames.Sub);
        token.Claims.Should().Contain(c => c.Type == JwtRegisteredClaimNames.Email && c.Value == "claims@example.com");
        token.Claims.Should().Contain(c => c.Type == ClaimTypes.Role && c.Value == "Player");
    }

    [Fact]
    public async Task GenerateJwtToken_HasCorrectExpiry()
    {
        // Arrange
        var request = new RegisterRequest("expiry@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Act
        var result = await _sut.RegisterAsync(request);
        var handler = new JwtSecurityTokenHandler();
        var token = handler.ReadJwtToken(result.Token);

        // Assert
        // Token should expire in approximately 60 minutes (with some tolerance for test execution time)
        var expectedExpiry = DateTime.UtcNow.AddMinutes(60);
        token.ValidTo.Should().BeCloseTo(expectedExpiry, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task GenerateJwtToken_WithMissingSecret_ThrowsException()
    {
        // Arrange
        var mockConfigNoSecret = new Mock<IConfiguration>();
        mockConfigNoSecret.Setup(c => c["Jwt:Secret"]).Returns((string?)null);
        var serviceNoSecret = CreateService(mockConfigNoSecret.Object);
        var request = new RegisterRequest("nosecret@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Add user to database first (registration will fail at token generation)
        _context.Users.Add(new User
        {
            Email = request.Email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
            FirstName = request.FirstName,
            LastName = request.LastName,
            Role = "Player"
        });
        await _context.SaveChangesAsync();

        // Act
        var act = () => serviceNoSecret.RegisterAsync(new RegisterRequest("nosecret2@example.com", "Blue-Line-Pass-7", "Test", "User", null, null, null));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*JWT Secret*");
    }

    [Fact]
    public async Task GenerateJwtToken_WithEmptySecret_ThrowsInvalidOperationException()
    {
        // Arrange
        // appsettings.json ships "Secret": "" - an empty string must be treated as
        // missing, not passed to SymmetricSecurityKey (which throws ArgumentException)
        var mockConfigEmptySecret = new Mock<IConfiguration>();
        mockConfigEmptySecret.Setup(c => c["Jwt:Secret"]).Returns("");
        var serviceEmptySecret = CreateService(mockConfigEmptySecret.Object);
        var request = new RegisterRequest("emptysecret@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Act
        var act = () => serviceEmptySecret.RegisterAsync(request);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*JWT Secret*");
    }

    [Fact]
    public async Task GenerateJwtToken_WithDevFallbackWrittenToConfiguration_ReturnsToken()
    {
        // Arrange
        // Mirrors Program.cs: config ships an empty secret, then the development
        // fallback is written back so all readers of Jwt:Secret see it
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "",
                ["Jwt:Issuer"] = "test-issuer",
                ["Jwt:Audience"] = "test-audience",
                ["Jwt:ExpiryMinutes"] = "60"
            })
            .Build();
        configuration["Jwt:Secret"] = "dev-secret-key-for-local-development-only-min-32-chars";
        var serviceWithFallback = CreateService(configuration);
        var request = new RegisterRequest("devfallback@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null);

        // Act
        var result = await serviceWithFallback.RegisterAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.Token.Should().NotBeNullOrEmpty();
        var token = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        token.Issuer.Should().Be("test-issuer");
    }

    #endregion

    #region Session revocation

    private static int? TokenVersionOf(string token)
    {
        var claim = new JwtSecurityTokenHandler().ReadJwtToken(token).Claims
            .FirstOrDefault(c => c.Type == SessionClaims.TokenVersion);
        return claim == null ? null : int.Parse(claim.Value);
    }

    [Fact]
    public async Task GenerateJwtToken_CarriesTheAccountsTokenVersion()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("version@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        TokenVersionOf(registered.Token).Should().Be(0);

        var user = await _context.Users.SingleAsync(u => u.Id == registered.User.Id);
        user.TokenVersion = 7;
        await _context.SaveChangesAsync();

        var loggedIn = await _sut.LoginAsync(new LoginRequest("version@example.com", "Blue-Line-Pass-7"));
        TokenVersionOf(loggedIn.Token).Should().Be(7);
    }

    [Fact]
    public async Task GenerateJwtToken_WithUnusableExpiry_ThrowsInsteadOfIssuingABrokenToken()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "test-secret-key-that-is-at-least-32-characters-long!",
                ["Jwt:Issuer"] = "test-issuer",
                ["Jwt:Audience"] = "test-audience",
                ["Jwt:ExpiryMinutes"] = "-5"
            })
            .Build();

        var act = () => CreateService(config).RegisterAsync(
            new RegisterRequest("badexpiry@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Jwt:ExpiryMinutes*");
    }

    [Fact]
    public async Task ChangePasswordAsync_BumpsTokenVersion_EvictsAndReturnsATokenAtTheNewVersion()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("change@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var userId = registered.User.Id;

        var newToken = await _sut.ChangePasswordAsync(userId, new ChangePasswordRequest("Blue-Line-Pass-7", "Red-Line-Pass-8"));

        var user = await _context.Users.SingleAsync(u => u.Id == userId);
        user.TokenVersion.Should().Be(1);
        BCrypt.Net.BCrypt.Verify("Red-Line-Pass-8", user.PasswordHash).Should().BeTrue();
        TokenVersionOf(newToken).Should().Be(1);
        newToken.Should().NotBe(registered.Token);
        _mockSessions.Verify(s => s.Evict(userId), Times.Once);
    }

    [Fact]
    public async Task ChangePasswordAsync_WithWrongCurrentPassword_ChangesNothing()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("wrong@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var userId = registered.User.Id;

        var act = () => _sut.ChangePasswordAsync(userId, new ChangePasswordRequest("not-my-password", "Red-Line-Pass-8"));

        // InvalidOperationException maps to 400. It must never be the
        // UnauthorizedAccessException that maps to 401: the app signs the
        // user out on any 401.
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Current password is incorrect");
        var user = await _context.Users.SingleAsync(u => u.Id == userId);
        user.TokenVersion.Should().Be(0);
        BCrypt.Net.BCrypt.Verify("Blue-Line-Pass-7", user.PasswordHash).Should().BeTrue();
        _mockSessions.Verify(s => s.Evict(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task AdminResetPasswordAsync_BumpsTokenVersionAndEvicts()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("adminreset@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var userId = registered.User.Id;

        await _sut.AdminResetPasswordAsync(userId);

        (await _context.Users.SingleAsync(u => u.Id == userId)).TokenVersion.Should().Be(1);
        _mockSessions.Verify(s => s.Evict(userId), Times.Once);
    }

    [Fact]
    public async Task UpdateUserRoleAsync_EvictsButLeavesTokenVersionAlone()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("role@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var userId = registered.User.Id;

        await _sut.UpdateUserRoleAsync(userId, "Organizer");

        var user = await _context.Users.SingleAsync(u => u.Id == userId);
        user.Role.Should().Be("Organizer");
        // The role comes from the account on every request, so nobody has to
        // be signed out for it to take effect
        user.TokenVersion.Should().Be(0);
        _mockSessions.Verify(s => s.Evict(userId), Times.Once);
    }

    [Fact]
    public async Task LogoutAsync_RevokesThatTokenClearsThePushTokenAndEvicts()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("logout@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var userId = registered.User.Id;
        var user = await _context.Users.SingleAsync(u => u.Id == userId);
        user.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();
        var expires = DateTime.UtcNow.AddDays(30);

        await _sut.LogoutAsync(userId, "token-id-1", expires);

        var revoked = await _context.RevokedTokens.SingleAsync();
        revoked.Jti.Should().Be("token-id-1");
        revoked.UserId.Should().Be(userId);
        revoked.ExpiresAt.Should().Be(expires);
        user = await _context.Users.SingleAsync(u => u.Id == userId);
        user.PushToken.Should().BeNull();
        // Logging out one device must not sign out the others
        user.TokenVersion.Should().Be(0);
        _mockSessions.Verify(s => s.Evict(userId), Times.Once);
    }

    [Fact]
    public async Task LogoutAsync_Twice_IsHarmless()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("logout2@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var expires = DateTime.UtcNow.AddDays(30);

        await _sut.LogoutAsync(registered.User.Id, "token-id-1", expires);
        await _sut.LogoutAsync(registered.User.Id, "token-id-1", expires);

        (await _context.RevokedTokens.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task LogoutAsync_WithNoTokenId_StillClearsThePushToken()
    {
        var registered = await _sut.RegisterAsync(new RegisterRequest("logout3@example.com", "Blue-Line-Pass-7", "John", "Doe", null, null, null));
        var user = await _context.Users.SingleAsync(u => u.Id == registered.User.Id);
        user.PushToken = "ExponentPushToken[test]";
        await _context.SaveChangesAsync();

        await _sut.LogoutAsync(user.Id, null, null);

        (await _context.RevokedTokens.CountAsync()).Should().Be(0);
        (await _context.Users.SingleAsync(u => u.Id == user.Id)).PushToken.Should().BeNull();
    }

    #endregion
}
