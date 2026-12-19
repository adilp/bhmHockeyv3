using System.Text.RegularExpressions;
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
/// What login hardening added to the email password reset: the shared rules for
/// the new password, clearing a temporary password's mark, and not leaving the
/// user waiting on failed logins against the password they just replaced. The
/// reset's own limits (3 emails per 15 minutes, 5 code tries) are checked to
/// still stand.
/// </summary>
public class PasswordResetHardeningTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly FakeEmailSender _email = new();
    private readonly FakeClock _clock = new();
    private readonly LoginThrottle _throttle;
    private readonly PasswordResetService _sut;

    public PasswordResetHardeningTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(options);
        _throttle = TestSecurity.NewThrottle(_clock);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PasswordReset:ExpiryMinutes"] = "30" })
            .Build();
        _sut = new PasswordResetService(_context, _email, config, Mock.Of<IAccountSessionService>(), NullLogger<PasswordResetService>.Instance, _throttle,
            TestSecurity.NewNoticeLimiter(_clock));
    }

    public void Dispose() => _context.Dispose();

    private sealed class FakeEmailSender : IEmailSender
    {
        public List<string> Sent { get; } = new();

        public Task SendAsync(string toAddress, string subject, string textBody, string htmlBody, CancellationToken cancellationToken = default)
        {
            Sent.Add(textBody);
            return Task.CompletedTask;
        }
    }

    private async Task<User> CreateUser(string email = "morgan.rielly@example.test")
    {
        var user = new User
        {
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("abc123"),
            FirstName = "Morgan",
            LastName = "Rielly",
            Role = "Player"
        };
        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    private async Task<(string Token, string Code)> RequestFor(string email)
    {
        await _sut.RequestResetAsync(email);
        var text = _email.Sent.Last();
        return (
            Uri.UnescapeDataString(Regex.Match(text, @"token=([^\s]+)").Groups[1].Value),
            Regex.Match(text, @"code in the app: (\d{6})").Groups[1].Value);
    }

    private async Task<User> Reload(Guid id) => await _context.Users.AsNoTracking().SingleAsync(u => u.Id == id);

    private async Task<bool> PasswordIs(Guid id, string password) =>
        BCrypt.Net.BCrypt.Verify(password, (await Reload(id)).PasswordHash);

    [Theory]
    [InlineData("seven77", "*at least 8 characters*")]
    [InlineData("Password1!", "*too common*")]
    [InlineData("qwertyuiop", "*too common*")]
    public async Task Confirm_AnUnacceptablePassword_IsRefused_AndTheLinkStillWorksAfterwards(string password, string message)
    {
        var user = await CreateUser();
        var (token, _) = await RequestFor(user.Email);

        var act = () => _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(password, Token: token));
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(message);
        (await PasswordIs(user.Id, "abc123")).Should().BeTrue();

        await _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(TestSecurity.GoodPassword, Token: token));
        (await PasswordIs(user.Id, TestSecurity.GoodPassword)).Should().BeTrue();
    }

    [Theory]
    [InlineData("MorganRielly1")]
    [InlineData("morgan.rielly2026")]
    public async Task Confirm_APasswordBuiltFromTheAccountsOwnNameOrEmail_IsRefused_WithoutUsingUpTheLinkOrCode(string password)
    {
        var user = await CreateUser();
        var (token, code) = await RequestFor(user.Email);

        var byLink = () => _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(password, Token: token));
        var byCode = () => _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(password, Email: user.Email, Code: code));
        await byLink.Should().ThrowAsync<InvalidOperationException>().WithMessage(PasswordPolicy.PersonalMessage);
        await byCode.Should().ThrowAsync<InvalidOperationException>().WithMessage(PasswordPolicy.PersonalMessage);

        var reset = await _context.PasswordResetTokens.AsNoTracking().SingleAsync();
        reset.UsedAt.Should().BeNull();
        reset.FailedAttempts.Should().Be(0, "the code was right; only the password was not");

        await _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(TestSecurity.GoodPassword, Email: user.Email, Code: code));
        (await PasswordIs(user.Id, TestSecurity.GoodPassword)).Should().BeTrue();
    }

    [Fact]
    public async Task Confirm_AShortPasswordWithAWrongCode_DoesNotUseUpACodeAttempt()
    {
        var user = await CreateUser();
        var (_, code) = await RequestFor(user.Email);
        var wrong = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < 10; i++)
        {
            await FluentActions.Awaiting(() => _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest("short", Email: user.Email, Code: wrong)))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage(PasswordPolicy.TooShortMessage);
        }

        (await _context.PasswordResetTokens.AsNoTracking().SingleAsync()).FailedAttempts.Should().Be(0);
    }

    [Fact]
    public async Task Confirm_ClearsATemporaryPasswordsMarkAndExpiry()
    {
        var user = await CreateUser();
        TemporaryPassword.MarkIssued(user, DateTime.UtcNow.AddDays(-10), TimeSpan.FromHours(72)); // long expired
        await _context.SaveChangesAsync();
        var (token, _) = await RequestFor(user.Email);

        await _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(TestSecurity.GoodPassword, Token: token));

        var saved = await Reload(user.Id);
        saved.MustChangePassword.Should().BeFalse();
        saved.TemporaryPasswordExpiresAt.Should().BeNull();
    }

    [Fact]
    public async Task Confirm_ForgetsFailedLoginsAgainstTheOldPassword()
    {
        var user = await CreateUser();
        var address = TestSecurity.Address("203.0.113.5");
        for (var i = 0; i < 5; i++) _throttle.BeginLogin(user.Email, address);
        _throttle.BeginLogin(user.Email, address).Allowed.Should().BeFalse();
        var (token, _) = await RequestFor(user.Email);

        await _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(TestSecurity.GoodPassword, Token: token));

        _throttle.BeginLogin(user.Email, address).Allowed.Should().BeTrue("they should be able to sign in with the password they just set");
    }

    [Fact]
    public async Task AFailedConfirm_DoesNotForgetFailedLogins()
    {
        var user = await CreateUser();
        var address = TestSecurity.Address("203.0.113.5");
        for (var i = 0; i < 5; i++) _throttle.BeginLogin(user.Email, address);

        await FluentActions.Awaiting(() => _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(TestSecurity.GoodPassword, Token: "not-a-real-token")))
            .Should().ThrowAsync<InvalidOperationException>();

        _throttle.BeginLogin(user.Email, address).Allowed.Should().BeFalse("only a completed reset earns a clean slate");
    }

    // ---- the reset's own limits are still in force ----------------------------

    [Fact]
    public async Task TheLimitOfThreeResetEmailsPerFifteenMinutes_StillHolds()
    {
        var user = await CreateUser();

        for (var i = 0; i < 6; i++)
        {
            await _sut.RequestResetAsync(user.Email);
        }

        _email.Sent.Should().HaveCount(3);
    }

    [Fact]
    public async Task TheLimitOfFiveCodeAttempts_StillHolds()
    {
        var user = await CreateUser();
        var (_, code) = await RequestFor(user.Email);
        var wrong = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            await FluentActions.Awaiting(() => _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(TestSecurity.GoodPassword, Email: user.Email, Code: wrong)))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage(PasswordResetService.InvalidMessage);
        }

        await FluentActions.Awaiting(() => _sut.ConfirmResetAsync(new ConfirmPasswordResetRequest(TestSecurity.GoodPassword, Email: user.Email, Code: code)))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage(PasswordResetService.InvalidMessage);
        (await PasswordIs(user.Id, "abc123")).Should().BeTrue();
    }
}
