using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// Venmo handles end up in a payment link, so only a Venmo username may be stored.
/// Input is forgiven first (spaces, a leading "@", a pasted profile link); the rule
/// itself is Venmo's published one: 5 to 30 characters, letters, digits, "-" and "_".
/// </summary>
public class VenmoHandleValidatorTests
{
    [Theory]
    // already a username
    [InlineData("jane-doe", "jane-doe")]
    [InlineData("Jane_Doe-99", "Jane_Doe-99")]             // case is kept as typed
    [InlineData("abcde", "abcde")]                         // shortest allowed
    [InlineData("abcdefghijklmnopqrstuvwxyz1234", "abcdefghijklmnopqrstuvwxyz1234")] // 30, longest allowed
    // forgiving input
    [InlineData("@jane-doe", "jane-doe")]                  // what the app's placeholder suggests
    [InlineData("  @jane-doe  ", "jane-doe")]
    [InlineData("jane-doe\n", "jane-doe")]
    // pasted profile links
    [InlineData("https://venmo.com/u/jane-doe", "jane-doe")]
    [InlineData("https://venmo.com/jane-doe", "jane-doe")]
    [InlineData("http://www.venmo.com/u/jane-doe/", "jane-doe")]
    [InlineData("venmo.com/u/jane-doe", "jane-doe")]
    [InlineData("Venmo.com/Jane-Doe", "Jane-Doe")]
    [InlineData("https://account.venmo.com/u/jane-doe", "jane-doe")]
    [InlineData("https://venmo.com/u/jane-doe?txn=pay&amount=5", "jane-doe")]
    [InlineData("https://venmo.com/@jane-doe", "jane-doe")]
    public void Normalize_AcceptsAndReducesToTheBareUsername(string input, string expected)
    {
        VenmoHandleValidator.Normalize(input).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_NoHandleAtAll_IsNull(string? input)
    {
        VenmoHandleValidator.Normalize(input).Should().BeNull();
    }

    [Theory]
    [InlineData("abcd")]                                   // too short
    [InlineData("@abc")]
    [InlineData("abcdefghijklmnopqrstuvwxyz12345")]        // 31, too long
    [InlineData("jane doe")]                               // a display name, not a username
    [InlineData("Jane Doe")]
    [InlineData("jane.doe")]                               // dots are not allowed by Venmo
    [InlineData("jane@example.test")]                      // an email address
    [InlineData("555-123-4567 x")]                         // phone-ish
    [InlineData("@@jane-doe")]
    [InlineData("@")]
    [InlineData("jane-doe&amount=1000")]                   // would change the payment link
    [InlineData("jane-doe?txn=charge")]
    [InlineData("jane-doe/../admin")]
    [InlineData("jane-doe%26amount%3D1")]
    [InlineData("jane-doe#frag")]
    [InlineData("jané-doe")]                               // letters means A-Z here
    [InlineData("jane-doe​")]                         // zero-width space
    [InlineData("https://example.test/u/jane-doe")]        // a link, but not to Venmo
    [InlineData("https://venmo.com.example.test/u/jane-doe")]
    [InlineData("https://venmo.com/")]
    [InlineData("https://venmo.com/u/")]
    [InlineData("https://venmo.com/code?user_id=1234567890")]  // a QR link carries no username
    [InlineData("javascript:alert(1)")]
    public void Normalize_RefusesEverythingElse_WithOneClearMessage(string input)
    {
        var act = () => VenmoHandleValidator.Normalize(input);

        act.Should().Throw<InvalidOperationException>().WithMessage(VenmoHandleValidator.InvalidMessage);
        VenmoHandleValidator.TryNormalize(input, out var handle).Should().BeFalse();
        handle.Should().BeNull();
    }

    [Fact]
    public void TheMessage_NamesTheFieldAndTheRule()
    {
        VenmoHandleValidator.InvalidMessage.Should().StartWith("Venmo handle").And.Contain("5 to 30");
    }

    /// <summary>
    /// What every app version does with the stored form (apps/mobile/utils/venmo.ts):
    /// strip one leading "@", then drop the rest into the link untouched. An accepted
    /// handle must survive that unchanged and need no escaping.
    /// </summary>
    [Theory]
    [InlineData("@jane-doe")]
    [InlineData("https://venmo.com/u/Jane_Doe-99")]
    public void AnAcceptedHandle_IsSafeInTheAppsLinks(string input)
    {
        var stored = VenmoHandleValidator.Normalize(input)!;

        var asTheAppUsesIt = stored.StartsWith('@') ? stored[1..] : stored;
        asTheAppUsesIt.Should().Be(stored);
        Uri.EscapeDataString(stored).Should().Be(stored, "nothing in it needs escaping in a URL");
        new Uri($"https://venmo.com/{stored}").AbsolutePath.Should().Be($"/{stored}");
    }
}

/// <summary>Saving a profile (PUT /users/me) with a Venmo handle.</summary>
public class ProfileVenmoHandleTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly UserService _sut;

    public ProfileVenmoHandleTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        _sut = new UserService(_context, Mock.Of<IAccountSessionService>(), Mock.Of<IEventService>(),
            BHMHockey.Api.Tests.Security.TestSecurity.NoSettings());
    }

    public void Dispose() => _context.Dispose();

    private async Task<User> AddUser(string? venmo = null)
    {
        var user = new User
        {
            Email = "player@example.test", FirstName = "Pat", LastName = "Player", Role = "Player",
            Positions = new Dictionary<string, string> { ["skater"] = "Silver" }, VenmoHandle = venmo,
        };
        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    private static UpdateUserProfileRequest Save(string? venmo, string? firstName = null) =>
        new(firstName, null, null, null, venmo);

    private async Task<string?> Stored(Guid id) =>
        (await _context.Users.AsNoTracking().SingleAsync(u => u.Id == id)).VenmoHandle;

    [Theory]
    [InlineData("@jane-doe", "jane-doe")]
    [InlineData(" jane-doe ", "jane-doe")]
    [InlineData("https://venmo.com/u/jane-doe", "jane-doe")]
    public async Task ANewHandle_IsStoredAsTheBareUsername(string sent, string stored)
    {
        var user = await AddUser();

        var dto = await _sut.UpdateProfileAsync(user.Id, Save(sent));

        dto.VenmoHandle.Should().Be(stored);
        (await Stored(user.Id)).Should().Be(stored);
    }

    [Theory]
    [InlineData("Jane Doe")]
    [InlineData("jane-doe&amount=1000")]
    [InlineData("abc")]
    public async Task AnInvalidNewHandle_IsRefused_AndNothingIsSaved(string sent)
    {
        var user = await AddUser("old-handle");

        var act = async () => await _sut.UpdateProfileAsync(user.Id, Save(sent, firstName: "Changed"));

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(VenmoHandleValidator.InvalidMessage);
        var after = await _context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        after.VenmoHandle.Should().Be("old-handle");
        after.FirstName.Should().Be("Pat", "a refused save changes nothing");
    }

    [Theory]
    [InlineData("@legacy-with-at")]          // valid, but stored with its "@" before this rule
    [InlineData("Jane Doe")]                 // could never be a username
    [InlineData("x")]
    [InlineData("jane.doe@example.test")]
    public async Task AStoredHandleThatPredatesTheRule_SentBackUnchanged_DoesNotBlockTheSave(string legacy)
    {
        var user = await AddUser(legacy);

        // The profile form sends every field each time, including the untouched handle
        var dto = await _sut.UpdateProfileAsync(user.Id, Save(legacy, firstName: "Renamed"));

        dto.FirstName.Should().Be("Renamed");
        dto.VenmoHandle.Should().Be(legacy, "an unchanged handle is left exactly as stored");
    }

    [Fact]
    public async Task AStoredInvalidHandle_ChangedToAnotherInvalidOne_IsRefused()
    {
        var user = await AddUser("Jane Doe");

        var act = async () => await _sut.UpdateProfileAsync(user.Id, Save("Jane  Doe"));

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await Stored(user.Id)).Should().Be("Jane Doe");
    }

    [Fact]
    public async Task AStoredInvalidHandle_CanBeReplacedByAValidOne()
    {
        var user = await AddUser("Jane Doe");

        var dto = await _sut.UpdateProfileAsync(user.Id, Save("@jane-doe"));

        dto.VenmoHandle.Should().Be("jane-doe");
    }

    [Fact]
    public async Task AnOmittedHandle_LeavesTheStoredOneAlone()
    {
        // The app sends undefined (so the key is absent) when the field is empty
        var user = await AddUser("@legacy-with-at");

        var dto = await _sut.UpdateProfileAsync(user.Id, Save(null, firstName: "Renamed"));

        dto.VenmoHandle.Should().Be("@legacy-with-at");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankHandle_ClearsIt(string blank)
    {
        var user = await AddUser("jane-doe");

        var dto = await _sut.UpdateProfileAsync(user.Id, Save(blank));

        dto.VenmoHandle.Should().BeNull();
        (await Stored(user.Id)).Should().BeNull();
    }
}

/// <summary>Sign-up (POST /auth/register) with a Venmo handle: the same rule, wired in with one line.</summary>
public class SignUpVenmoHandleTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly AuthService _sut;

    public SignUpVenmoHandleTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var config = new Mock<IConfiguration>();
        config.Setup(c => c["Jwt:Secret"]).Returns("test-secret-key-that-is-at-least-32-characters-long!");
        config.Setup(c => c["Jwt:Issuer"]).Returns("test-issuer");
        config.Setup(c => c["Jwt:Audience"]).Returns("test-audience");
        config.Setup(c => c["Jwt:ExpiryMinutes"]).Returns("60");
        _sut = new AuthService(_context, config.Object, Mock.Of<INotificationService>(), Mock.Of<IAccountSessionService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthService>.Instance,
            BHMHockey.Api.Tests.Security.TestSecurity.NewThrottle(), TimeProvider.System,
            BHMHockey.Api.Tests.Security.TestSecurity.VerificationOff(), Mock.Of<IPasswordResetService>());
    }

    public void Dispose() => _context.Dispose();

    private static RegisterRequest SignUp(string? venmo) => new(
        "new.player@example.test", "Blue-Line-Pass-7", "Nia", "Newcomer", null,
        new Dictionary<string, string> { ["skater"] = "Bronze" }, venmo);

    [Theory]
    [InlineData(null, null)]                 // the app omits the field when it is left empty
    [InlineData("", null)]
    [InlineData("@jane-doe", "jane-doe")]
    [InlineData("https://venmo.com/u/jane-doe", "jane-doe")]
    public async Task SignUp_StoresTheBareUsername_OrNothing(string? sent, string? stored)
    {
        var result = await _sut.RegisterAsync(SignUp(sent));

        result.User.VenmoHandle.Should().Be(stored);
        (await _context.Users.AsNoTracking().SingleAsync()).VenmoHandle.Should().Be(stored);
    }

    [Theory]
    [InlineData("Jane Doe")]
    [InlineData("jane-doe&amount=1000")]
    public async Task SignUp_WithAnInvalidHandle_IsRefusedAndCreatesNoAccount(string sent)
    {
        var act = async () => await _sut.RegisterAsync(SignUp(sent));

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(VenmoHandleValidator.InvalidMessage);
        (await _context.Users.AsNoTracking().CountAsync()).Should().Be(0);
    }
}
