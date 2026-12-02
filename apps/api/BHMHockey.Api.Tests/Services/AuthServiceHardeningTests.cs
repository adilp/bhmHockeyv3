using System.Diagnostics;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using BHMHockey.Api.Tests.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// Login hardening as AuthService sees it: what login reveals, temporary
/// passwords, the rules for new passwords, and the limit on wrong "current
/// password" tries. Every rule is tested with the case it must NOT break next
/// to it - above all, that existing passwords keep working.
/// </summary>
[Collection(TimingSensitiveCollection.Name)] // holds a test that compares running times
public class AuthServiceHardeningTests : IDisposable
{
    private const string WrongCredentials = "Invalid email or password";

    private readonly AppDbContext _context;
    private readonly FakeClock _clock = new();
    private readonly LoginThrottle _throttle;
    private readonly AuthService _sut;

    public AuthServiceHardeningTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(options);
        _throttle = TestSecurity.NewThrottle(_clock);
        _sut = NewService();
    }

    public void Dispose() => _context.Dispose();

    private AuthService NewService(Dictionary<string, string?>? extraConfig = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Jwt:Secret"] = "test-secret-key-that-is-at-least-32-characters-long!",
            ["Jwt:Issuer"] = "test-issuer",
            ["Jwt:Audience"] = "test-audience",
            ["Jwt:ExpiryMinutes"] = "60"
        };
        foreach (var pair in extraConfig ?? new())
        {
            settings[pair.Key] = pair.Value;
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new AuthService(_context, config, Mock.Of<INotificationService>(), Mock.Of<IAccountSessionService>(),
            NullLogger<AuthService>.Instance, _throttle, _clock,
            TestSecurity.VerificationOff(), Mock.Of<IPasswordResetService>());
    }

    /// <summary>An account as it already exists in the database - created directly, so no sign-up rule is involved.</summary>
    private async Task<User> ExistingUser(
        string email, string password, string firstName = "Casey", string lastName = "Jones",
        bool active = true, bool ghost = false, string? rawHash = null, int workFactor = 4)
    {
        // A low bcrypt cost keeps these tests quick; the timing test asks for the real one
        var user = new User
        {
            Email = email,
            PasswordHash = rawHash ?? BCrypt.Net.BCrypt.HashPassword(password, workFactor),
            FirstName = firstName,
            LastName = lastName,
            Role = "Player",
            IsActive = active,
            IsGhostPlayer = ghost
        };
        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    private async Task<User> Reload(Guid id)
    {
        _context.ChangeTracker.Clear();
        return await _context.Users.SingleAsync(u => u.Id == id);
    }

    // =====================================================================
    // Existing passwords keep working
    // =====================================================================

    [Theory]
    [InlineData("abc123")]        // 6 characters - the old minimum
    [InlineData("hockey7")]       // 7 characters
    [InlineData("password")]      // now refused for NEW passwords
    [InlineData("Password1!")]
    public async Task Login_WithAPasswordChosenUnderTheOldRules_StillWorks(string oldPassword)
    {
        await ExistingUser("veteran@example.test", oldPassword);

        var result = await _sut.LoginAsync(new LoginRequest("veteran@example.test", oldPassword));

        result.Token.Should().NotBeNullOrEmpty();
        result.User.Email.Should().Be("veteran@example.test");
    }

    [Fact]
    public async Task Login_AnOrdinaryAccount_IsNotAskedToChangeItsPassword()
    {
        await ExistingUser("veteran@example.test", "abc123");

        var result = await _sut.LoginAsync(new LoginRequest("veteran@example.test", "abc123"));

        result.User.Should().BeOfType<AccountUserDto>().Which.MustChangePassword.Should().BeFalse();
    }

    [Fact]
    public async Task Login_FindsTheAccountWhateverCapitalsAreTyped()
    {
        await ExistingUser("Veteran@Example.test", "abc123");

        (await _sut.LoginAsync(new LoginRequest("Veteran@Example.test", "abc123"))).Token.Should().NotBeEmpty();
        (await _sut.LoginAsync(new LoginRequest("veteran@example.test", "abc123"))).Token.Should().NotBeEmpty();
        (await _sut.LoginAsync(new LoginRequest(" VETERAN@EXAMPLE.TEST ", "abc123"))).Token.Should().NotBeEmpty();

        // The password is still checked
        await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest("veteran@example.test", "wrong-password")))
            .Should().ThrowAsync<UnauthorizedAccessException>().WithMessage(WrongCredentials);
    }

    [Fact]
    public async Task Login_TwoOldAccountsDifferingOnlyByCapitals_EachStillSignsInWithItsOwnSpelling()
    {
        // Possible before sign-up ignored capitals; neither person may be locked out
        await ExistingUser("Twin@Example.test", "first-pass-1");
        await ExistingUser("twin@example.test", "second-pass-2");

        var first = await _sut.LoginAsync(new LoginRequest("Twin@Example.test", "first-pass-1"));
        var second = await _sut.LoginAsync(new LoginRequest("twin@example.test", "second-pass-2"));

        first.User.Id.Should().NotBe(second.User.Id);
    }

    [Fact]
    public async Task Register_SameEmailInDifferentCapitals_IsRefusedAsADuplicate()
    {
        await ExistingUser("Taken@Example.test", "abc123");

        var act = () => _sut.RegisterAsync(
            new RegisterRequest("taken@example.TEST", TestSecurity.GoodPassword, "New", "Player", null, null, null));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("User with this email already exists");
    }

    // =====================================================================
    // Login gives nothing away
    // =====================================================================

    [Fact]
    public async Task Login_UnknownEmail_AnswersExactlyLikeAWrongPassword()
    {
        await ExistingUser("real@example.test", "abc123");

        var unknown = await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest("nobody@example.test", "abc123")))
            .Should().ThrowAsync<UnauthorizedAccessException>();
        var wrong = await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest("real@example.test", "not-it")))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        unknown.Which.Message.Should().Be(WrongCredentials);
        wrong.Which.Message.Should().Be(WrongCredentials);
    }

    [Fact]
    public async Task Login_GhostPlayerEmail_IsAnOrdinaryWrongPassword_NotACrash()
    {
        // Ghosts have an empty hash; bcrypt throws on it, which used to surface as a 500
        var ghost = await ExistingUser("ghost_0123456789abcdef@placeholder.bhmhockey", "", ghost: true, rawHash: "");

        foreach (var attempt in new[] { "", "anything", "abc123" })
        {
            await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest(ghost.Email, attempt)))
                .Should().ThrowAsync<UnauthorizedAccessException>().WithMessage(WrongCredentials);
        }
    }

    [Fact]
    public async Task Login_GhostPlayerThatSomehowHasAHash_StillCannotLogIn()
    {
        var ghost = await ExistingUser("ghost_feed@placeholder.bhmhockey", "abc12345", ghost: true);

        await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest(ghost.Email, "abc12345")))
            .Should().ThrowAsync<UnauthorizedAccessException>().WithMessage(WrongCredentials);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-bcrypt-hash")]
    [InlineData("$2a$11$tooshort")]
    public async Task Login_AccountWithAnEmptyOrUnreadableHash_IsAnOrdinaryWrongPassword(string storedHash)
    {
        await ExistingUser("broken@example.test", "", rawHash: storedHash);

        await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest("broken@example.test", "abc123")))
            .Should().ThrowAsync<UnauthorizedAccessException>().WithMessage(WrongCredentials);
    }

    [Fact]
    public async Task Login_UnknownEmail_TakesAsLongAsAWrongPassword()
    {
        // The point of the dummy hash: response time must not say which emails exist.
        //
        // This compares running times on a machine that is also doing other things,
        // and other work only ever makes a sample SLOWER. The first version timed
        // one case after another, so a busy spell could land on just one of them
        // and fail the test with nothing wrong. Hence:
        //  - the class runs on its own (TimingSensitiveCollection), not next to
        //    other test classes;
        //  - the three cases are sampled in turn, round after round, so a busy
        //    spell hits all three alike;
        //  - each case is judged by its fastest sample, compared as a ratio, so
        //    machine speed does not matter;
        //  - a measurement that comes out wrong is taken again before failing.
        // None of this can hide the real fault. Without the dummy hash an unknown
        // email answers about a hundred times faster than a wrong password, in
        // every sample of every measurement.
        const int rounds = 6;
        const int measurements = 3;
        const double leastShareOfAHash = 0.5;

        await ExistingUser("real@example.test", "abc123", workFactor: 11); // the library default, as in production
        var ghost = await ExistingUser("ghost_time@placeholder.bhmhockey", "", ghost: true, rawHash: "");
        var emails = new[] { "real@example.test", "nobody@example.test", ghost.Email };

        async Task<double> TimeOneLogin(string email)
        {
            var watch = Stopwatch.StartNew();
            try { await _sut.LoginAsync(new LoginRequest(email, "wrong-password")); } catch (UnauthorizedAccessException) { }
            return watch.Elapsed.TotalMilliseconds;
        }

        // Warm up every path (first-use costs, the dummy hash being generated)
        foreach (var email in emails)
        {
            await TimeOneLogin(email);
        }

        double wrongPassword = 0, unknownEmail = 0, ghostEmail = 0;
        for (var measurement = 1; measurement <= measurements; measurement++)
        {
            var fastest = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            for (var round = 0; round < rounds; round++)
            {
                for (var i = 0; i < emails.Length; i++)
                {
                    fastest[i] = Math.Min(fastest[i], await TimeOneLogin(emails[i]));
                }
            }

            (wrongPassword, unknownEmail, ghostEmail) = (fastest[0], fastest[1], fastest[2]);
            if (unknownEmail > wrongPassword * leastShareOfAHash && ghostEmail > wrongPassword * leastShareOfAHash)
            {
                return;
            }
        }

        unknownEmail.Should().BeGreaterThan(wrongPassword * leastShareOfAHash, "an unknown email must still do a hash's worth of work");
        ghostEmail.Should().BeGreaterThan(wrongPassword * leastShareOfAHash, "so must a guest player's email");
    }

    [Fact]
    public async Task Login_DeletedAccount_StillSaysSoOnlyToSomeoneWithTheRightPassword()
    {
        await ExistingUser("gone@example.test", "abc123", active: false);

        await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest("gone@example.test", "abc123")))
            .Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("This account has been deleted");
        await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest("gone@example.test", "wrong")))
            .Should().ThrowAsync<UnauthorizedAccessException>().WithMessage(WrongCredentials);
    }

    // =====================================================================
    // Sign-up
    // =====================================================================

    [Theory]
    [InlineData("seven77", "*at least 8 characters*")]
    [InlineData("Password1!", "*too common*")]
    [InlineData("12345678", "*too common*")]
    [InlineData("NewPlayer2026", "*your name*")]
    public async Task Register_WithAnUnacceptablePassword_IsRefusedAndCreatesNoAccount(string password, string message)
    {
        var act = () => _sut.RegisterAsync(new RegisterRequest("rookie@example.test", password, "New", "Player", null, null, null));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
        (await _context.Users.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Register_WithAGoodPassword_Works_AndThatPasswordLogsIn()
    {
        var registered = await _sut.RegisterAsync(
            new RegisterRequest("rookie@example.test", TestSecurity.GoodPassword, "New", "Player", null, null, null));

        registered.Token.Should().NotBeNullOrEmpty();
        (await _sut.LoginAsync(new LoginRequest("rookie@example.test", TestSecurity.GoodPassword))).User.Id.Should().Be(registered.User.Id);
    }

    [Theory]
    [InlineData("not-an-email", "New", "Player", "*valid email*")]
    [InlineData("rookie@example.test", "  ", "Player", "First name is required.")]
    [InlineData("rookie@example.test", "New", "", "Last name is required.")]
    public async Task Register_WithABadEmailOrEmptyName_IsRefusedAndCreatesNoAccount(
        string email, string firstName, string lastName, string message)
    {
        var act = () => _sut.RegisterAsync(new RegisterRequest(email, TestSecurity.GoodPassword, firstName, lastName, null, null, null));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
        (await _context.Users.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Register_StoresTheEmailTrimmed_WithItsCaseUntouched()
    {
        var registered = await _sut.RegisterAsync(
            new RegisterRequest("  Rookie@Example.test ", TestSecurity.GoodPassword, "New", "Player", null, null, null));

        registered.User.Email.Should().Be("Rookie@Example.test");
        (await _context.Users.SingleAsync()).Email.Should().Be("Rookie@Example.test");
    }

    [Fact]
    public async Task Login_WithStraySpacesAroundTheEmail_FindsTheTrimmedAccount()
    {
        // Phone keyboards add a trailing space after an autofilled email. Sign-up
        // now trims it, so login must not be thrown by it.
        await _sut.RegisterAsync(
            new RegisterRequest("rookie@example.test ", TestSecurity.GoodPassword, "New", "Player", null, null, null));

        var result = await _sut.LoginAsync(new LoginRequest(" rookie@example.test ", TestSecurity.GoodPassword));

        result.User.Email.Should().Be("rookie@example.test");
    }

    [Fact]
    public async Task Login_AnAccountStoredWithASpaceInItsEmail_StillMatchesExactlyAsBefore()
    {
        // Accounts created before sign-up trimmed may have the space stored
        await ExistingUser("spacey@example.test ", "abc123");

        (await _sut.LoginAsync(new LoginRequest("spacey@example.test ", "abc123"))).Token.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Register_DuplicateEmail_IsStillRefusedTheSameWay()
    {
        await ExistingUser("taken@example.test", "abc123");

        var act = () => _sut.RegisterAsync(
            new RegisterRequest("taken@example.test", TestSecurity.GoodPassword, "New", "Player", null, null, null));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("User with this email already exists");
    }

    // =====================================================================
    // Temporary passwords
    // =====================================================================

    [Fact]
    public async Task AdminReset_IssuesAReadableRandomPassword_MarksTheAccount_AndSetsA72HourExpiry()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");

        var response = await _sut.AdminResetPasswordAsync(user.Id);

        response.TemporaryPassword.Should().MatchRegex("^[bcdfghjkmnpqrstvwxyz2-9]{4}-[bcdfghjkmnpqrstvwxyz2-9]{4}-[bcdfghjkmnpqrstvwxyz2-9]{4}$");
        response.Message.Should().Contain("72 hours");
        var saved = await Reload(user.Id);
        saved.MustChangePassword.Should().BeTrue();
        saved.TemporaryPasswordExpiresAt.Should().Be(_clock.GetUtcNow().UtcDateTime.AddHours(72));
        BCrypt.Net.BCrypt.Verify(response.TemporaryPassword, saved.PasswordHash).Should().BeTrue();
        BCrypt.Net.BCrypt.Verify("abc123", saved.PasswordHash).Should().BeFalse("the old password is gone");
    }

    [Fact]
    public async Task AdminReset_TwoResets_GiveDifferentPasswords()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");

        var first = await _sut.AdminResetPasswordAsync(user.Id);
        var second = await _sut.AdminResetPasswordAsync(user.Id);

        second.TemporaryPassword.Should().NotBe(first.TemporaryPassword);
    }

    [Fact]
    public async Task TemporaryPassword_LogsInBeforeItExpires_AndTheResponseSaysToChangeIt()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");
        var reset = await _sut.AdminResetPasswordAsync(user.Id);

        _clock.Advance(TimeSpan.FromHours(71));
        var result = await _sut.LoginAsync(new LoginRequest("forgetful@example.test", reset.TemporaryPassword));

        result.Token.Should().NotBeNullOrEmpty();
        result.User.Should().BeOfType<AccountUserDto>().Which.MustChangePassword.Should().BeTrue();
    }

    [Fact]
    public async Task TemporaryPassword_AfterItExpires_IsRefusedWithAMessageSayingWhatToDo()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");
        var reset = await _sut.AdminResetPasswordAsync(user.Id);

        _clock.Advance(TimeSpan.FromHours(72));
        var act = () => _sut.LoginAsync(new LoginRequest("forgetful@example.test", reset.TemporaryPassword));

        (await act.Should().ThrowAsync<UnauthorizedAccessException>()).Which.Message
            .Should().Be(TemporaryPassword.ExpiredMessage);
    }

    [Fact]
    public async Task TemporaryPassword_AfterItExpires_AWrongGuessLearnsNothingAboutIt()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");
        await _sut.AdminResetPasswordAsync(user.Id);

        _clock.Advance(TimeSpan.FromHours(100));
        var act = () => _sut.LoginAsync(new LoginRequest("forgetful@example.test", "a-guess"));

        await act.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage(WrongCredentials);
    }

    [Fact]
    public async Task TemporaryPassword_LifetimeComesFromConfiguration()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");
        var service = NewService(new() { ["LoginSecurity:TemporaryPasswordHours"] = "2" });

        var reset = await service.AdminResetPasswordAsync(user.Id);

        reset.Message.Should().Contain("2 hours");
        (await Reload(user.Id)).TemporaryPasswordExpiresAt.Should().Be(_clock.GetUtcNow().UtcDateTime.AddHours(2));
    }

    [Fact]
    public async Task ChangingPassword_ClearsTheMarkAndTheExpiry_AndTheNewPasswordNeverExpires()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");
        var reset = await _sut.AdminResetPasswordAsync(user.Id);

        await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest(reset.TemporaryPassword, TestSecurity.GoodPassword));

        var saved = await Reload(user.Id);
        saved.MustChangePassword.Should().BeFalse();
        saved.TemporaryPasswordExpiresAt.Should().BeNull();

        _clock.Advance(TimeSpan.FromDays(400));
        var result = await _sut.LoginAsync(new LoginRequest("forgetful@example.test", TestSecurity.GoodPassword));
        result.User.Should().BeOfType<AccountUserDto>().Which.MustChangePassword.Should().BeFalse();
    }

    [Fact]
    public async Task ChangingPassword_StillWorksWithAnExpiredTemporaryPassword_ForSomeoneAlreadySignedIn()
    {
        // The expiry stops LOGIN. A user who logged in during the 72 hours and is
        // sitting on the forced Change Password screen must still be able to finish.
        var user = await ExistingUser("forgetful@example.test", "abc123");
        var reset = await _sut.AdminResetPasswordAsync(user.Id);
        _clock.Advance(TimeSpan.FromDays(30));

        await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest(reset.TemporaryPassword, TestSecurity.GoodPassword));

        (await _sut.LoginAsync(new LoginRequest("forgetful@example.test", TestSecurity.GoodPassword))).Token.Should().NotBeEmpty();
    }

    [Fact]
    public async Task ChangingPassword_ToTheSameTemporaryPassword_DoesNotCount()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");
        var reset = await _sut.AdminResetPasswordAsync(user.Id);

        var act = () => _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest(reset.TemporaryPassword, reset.TemporaryPassword));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(PasswordPolicy.SameAsCurrentMessage);
        (await Reload(user.Id)).MustChangePassword.Should().BeTrue();
    }

    [Fact]
    public async Task AdminReset_ForgetsFailedLoginsAgainstTheOldPassword()
    {
        var user = await ExistingUser("forgetful@example.test", "abc123");
        var address = TestSecurity.Address("203.0.113.5");
        for (var i = 0; i < 5; i++) _throttle.BeginLogin(user.Email, address);
        _throttle.BeginLogin(user.Email, address).Allowed.Should().BeFalse();

        await _sut.AdminResetPasswordAsync(user.Id);

        _throttle.BeginLogin(user.Email, address).Allowed.Should().BeTrue("the user was just handed a new password to type");
    }

    // =====================================================================
    // Change password: rules for the new one
    // =====================================================================

    [Theory]
    [InlineData("seven77", "*at least 8 characters*")]
    [InlineData("password123", "*too common*")]
    [InlineData("CaseyJones1", "*your name*")]
    [InlineData("abc123", "*at least 8 characters*")]
    public async Task ChangePassword_ToAnUnacceptablePassword_IsRefused_AndTheOldOneStillWorks(string newPassword, string message)
    {
        var user = await ExistingUser("casey@example.test", "abc123");

        var act = () => _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("abc123", newPassword));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
        (await _sut.LoginAsync(new LoginRequest("casey@example.test", "abc123"))).Token.Should().NotBeEmpty();
    }

    [Fact]
    public async Task ChangePassword_FromAnOldShortPassword_ToAGoodOne_Works()
    {
        var user = await ExistingUser("casey@example.test", "abc123");

        await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("abc123", TestSecurity.GoodPassword));

        (await _sut.LoginAsync(new LoginRequest("casey@example.test", TestSecurity.GoodPassword))).Token.Should().NotBeEmpty();
        await FluentActions.Awaiting(() => _sut.LoginAsync(new LoginRequest("casey@example.test", "abc123")))
            .Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_IsABusinessRuleViolation_NotAnAuthFailure()
    {
        // InvalidOperationException is a 400 in the controller. A 401 would log the user out.
        var user = await ExistingUser("casey@example.test", "abc123");

        var act = () => _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("nope", TestSecurity.GoodPassword));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Current password is incorrect");
    }

    // =====================================================================
    // Change password: wrong "current password" tries are limited
    // =====================================================================

    private async Task WrongCurrentPassword(Guid userId, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await FluentActions.Awaiting(() => _sut.ChangePasswordAsync(userId, new ChangePasswordRequest($"wrong-{i}", TestSecurity.GoodPassword)))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage("Current password is incorrect");
        }
    }

    [Fact]
    public async Task ChangePassword_FourWrongThenRight_Works()
    {
        var user = await ExistingUser("casey@example.test", "abc123");
        await WrongCurrentPassword(user.Id, 4);

        await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("abc123", TestSecurity.GoodPassword));

        (await _sut.LoginAsync(new LoginRequest("casey@example.test", TestSecurity.GoodPassword))).Token.Should().NotBeEmpty();
    }

    [Fact]
    public async Task ChangePassword_AfterFiveWrong_IsRefusedForAMinute_EvenWithTheRightOne_ThenWorks()
    {
        var user = await ExistingUser("casey@example.test", "abc123");
        await WrongCurrentPassword(user.Id, 5);

        var refused = await FluentActions.Awaiting(() => _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("abc123", TestSecurity.GoodPassword)))
            .Should().ThrowAsync<TooManyAttemptsException>();
        refused.Which.RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
        refused.Which.Message.Should().Be("Too many attempts. Try again in 1 minute.");
        BCrypt.Net.BCrypt.Verify("abc123", (await Reload(user.Id)).PasswordHash).Should().BeTrue("nothing changed while refused");

        _clock.Advance(TimeSpan.FromMinutes(1));
        await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("abc123", TestSecurity.GoodPassword));

        (await _sut.LoginAsync(new LoginRequest("casey@example.test", TestSecurity.GoodPassword))).Token.Should().NotBeEmpty();
    }

    [Fact]
    public async Task ChangePassword_BeingRefused_DoesNotStopLogin_OrAnyoneElse()
    {
        var user = await ExistingUser("casey@example.test", "abc123");
        var other = await ExistingUser("other@example.test", "abc123");
        await WrongCurrentPassword(user.Id, 5);

        (await _sut.LoginAsync(new LoginRequest("casey@example.test", "abc123"))).Token.Should().NotBeEmpty();
        await _sut.ChangePasswordAsync(other.Id, new ChangePasswordRequest("abc123", TestSecurity.GoodPassword));
    }

    [Fact]
    public async Task ChangePassword_RejectedNewPasswords_DoNotCountAsWrongTries()
    {
        // Someone working out the new rules on an old app (which shows only
        // "Failed to change password") must not get throttled for it
        var user = await ExistingUser("casey@example.test", "abc123");

        for (var i = 0; i < 12; i++)
        {
            await FluentActions.Awaiting(() => _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("abc123", "short")))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage("*at least 8 characters*");
        }

        await _sut.ChangePasswordAsync(user.Id, new ChangePasswordRequest("abc123", TestSecurity.GoodPassword));
    }
}
