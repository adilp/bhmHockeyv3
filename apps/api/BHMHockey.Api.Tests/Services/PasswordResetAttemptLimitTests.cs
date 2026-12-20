using System.Text.RegularExpressions;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// The 5-guess limit on a password reset code must hold when guesses arrive at the
/// same time. The service used to read the count, compare the code, then write the
/// count back: requests in flight together each read "attempts remaining" and each
/// got a guess. Now a guess must first take an attempt from the stored row in one
/// atomic step, and only a guess that got one has its code looked at.
///
/// These tests drive the window directly: a second DbContext on the same store plays
/// "the other requests" between this request's read and its claim. The claim itself
/// is one conditional UPDATE on PostgreSQL, which the in-memory provider cannot run;
/// that statement was checked against a real PostgreSQL with requests sent in parallel
/// when this change was made (not part of this suite, which has no database).
/// All data here is invented.
/// </summary>
public class PasswordResetAttemptLimitTests : IDisposable
{
    private readonly InMemoryDatabaseRoot _root = new();
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly AppDbContext _context;
    private readonly CapturingEmailSender _email = new();
    private readonly IConfiguration _config;

    public PasswordResetAttemptLimitTests()
    {
        _context = NewContext();
        _config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PasswordReset:LinkBaseUrl"] = "https://bhmhockey.com/reset",
                ["PasswordReset:ExpiryMinutes"] = "30"
            })
            .Build();
    }

    public void Dispose() => _context.Dispose();

    // ----------------------------------------------------------------- helpers

    private AppDbContext NewContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_dbName, _root)
        .Options);

    private sealed class CapturingEmailSender : IEmailSender
    {
        public string LastText { get; private set; } = "";

        public Task SendAsync(string toAddress, string subject, string textBody, string htmlBody, CancellationToken cancellationToken = default)
        {
            LastText = textBody;
            return Task.CompletedTask;
        }
    }

    /// <summary>The real service, with a hook that runs between the read of the request and the claim.</summary>
    private sealed class ServiceWithOtherRequestsInFlight : PasswordResetService
    {
        public Func<Task>? BetweenReadAndClaim { get; set; }
        public int ClaimsAsked { get; private set; }

        public ServiceWithOtherRequestsInFlight(AppDbContext context, IEmailSender email, IConfiguration config)
            : base(context, email, config, Moq.Mock.Of<IAccountSessionService>(), NullLogger<PasswordResetService>.Instance,
                BHMHockey.Api.Tests.Security.TestSecurity.NewThrottle(),
                BHMHockey.Api.Tests.Security.TestSecurity.NewNoticeLimiter()) { }

        protected override async Task<bool> TryClaimCodeAttemptAsync(PasswordResetToken reset, DateTime now)
        {
            ClaimsAsked++;
            if (BetweenReadAndClaim != null) await BetweenReadAndClaim();
            return await base.TryClaimCodeAttemptAsync(reset, now);
        }
    }

    private ServiceWithOtherRequestsInFlight Service() => new(_context, _email, _config);

    private async Task<(User User, string Code, string Wrong)> UserWithACode()
    {
        var user = new User
        {
            Email = "player@example.test", PasswordHash = BCrypt.Net.BCrypt.HashPassword("old-password"),
            FirstName = "Pat", LastName = "Player", Role = "Player", IsActive = true,
        };
        _context.Users.Add(user);
        await _context.SaveChangesAsync();

        await Service().RequestResetAsync(user.Email);
        var code = Regex.Match(_email.LastText, @"code in the app: (\d{6})").Groups[1].Value;
        return (user, code, code == "000000" ? "111111" : "000000");
    }

    /// <summary>What other requests did to the stored row, written through a different DbContext.</summary>
    private async Task OtherRequests(Action<PasswordResetToken> change)
    {
        await using var other = NewContext();
        var row = await other.PasswordResetTokens.SingleAsync();
        change(row);
        await other.SaveChangesAsync();
    }

    private async Task<PasswordResetToken> StoredRow()
    {
        await using var fresh = NewContext();
        return await fresh.PasswordResetTokens.AsNoTracking().SingleAsync();
    }

    private async Task<bool> PasswordIs(Guid userId, string password)
    {
        await using var fresh = NewContext();
        var user = await fresh.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        return BCrypt.Net.BCrypt.Verify(password, user.PasswordHash);
    }

    private static ConfirmPasswordResetRequest Guess(User user, string code) =>
        new("new-password", Email: user.Email, Code: code);

    // ------------------------------------------------------------- the race window

    [Fact]
    public async Task TheRightCode_IsRefused_WhenOtherRequestsUsedTheLastAttemptAfterThisOneReadTheRow()
    {
        var (user, code, _) = await UserWithACode();
        var sut = Service();
        // This request has already read the row with 0 attempts used. Before it claims
        // its own attempt, five other guesses land.
        sut.BetweenReadAndClaim = () => OtherRequests(r => r.FailedAttempts = 5);

        var act = async () => await sut.ConfirmResetAsync(Guess(user, code));

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(PasswordResetService.InvalidMessage);
        (await PasswordIs(user.Id, "old-password")).Should().BeTrue("the guess never got an attempt, so its code did not count");
        (await StoredRow()).FailedAttempts.Should().Be(5, "the limit is never exceeded");
    }

    [Fact]
    public async Task TheRightCode_IsRefused_WhenTheRequestWasClosedAfterThisOneReadTheRow()
    {
        var (user, code, _) = await UserWithACode();
        var sut = Service();
        sut.BetweenReadAndClaim = () => OtherRequests(r => r.InvalidatedAt = DateTime.UtcNow);

        var act = async () => await sut.ConfirmResetAsync(Guess(user, code));

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(PasswordResetService.InvalidMessage);
        (await PasswordIs(user.Id, "old-password")).Should().BeTrue();
    }

    [Fact]
    public async Task AWrongCode_CountsFromTheStoredRow_NotFromTheStaleRead()
    {
        var (user, _, wrong) = await UserWithACode();
        var sut = Service();
        // Three other wrong guesses land after this request read "0 used"
        sut.BetweenReadAndClaim = () => OtherRequests(r => r.FailedAttempts = 3);

        var act = async () => await sut.ConfirmResetAsync(Guess(user, wrong));

        await act.Should().ThrowAsync<InvalidOperationException>();
        var row = await StoredRow();
        row.FailedAttempts.Should().Be(4, "this guess is the fourth, not a second 'first'");
        row.InvalidatedAt.Should().BeNull();
    }

    [Fact]
    public async Task TheGuessThatTakesTheLastAttempt_ClosesTheRequest_WhenWrong()
    {
        var (user, _, wrong) = await UserWithACode();
        var sut = Service();
        sut.BetweenReadAndClaim = () => OtherRequests(r => r.FailedAttempts = 4);

        var act = async () => await sut.ConfirmResetAsync(Guess(user, wrong));

        await act.Should().ThrowAsync<InvalidOperationException>();
        var row = await StoredRow();
        row.FailedAttempts.Should().Be(5);
        row.InvalidatedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task TheGuessThatTakesTheLastAttempt_StillResetsThePassword_WhenRight()
    {
        var (user, code, _) = await UserWithACode();
        var sut = Service();
        sut.BetweenReadAndClaim = () => OtherRequests(r => r.FailedAttempts = 4);

        await sut.ConfirmResetAsync(Guess(user, code));

        (await PasswordIs(user.Id, "new-password")).Should().BeTrue("four wrong guesses then the right one has always worked");
        (await StoredRow()).UsedAt.Should().NotBeNull();
    }

    // ------------------------------------------------- the limit and messages, unchanged

    [Fact]
    public async Task ExactlyFiveGuessesAreEverChecked_HoweverManyAreSent()
    {
        var (user, code, wrong) = await UserWithACode();
        var sut = Service();

        for (var i = 0; i < 12; i++)
        {
            var guess = async () => await sut.ConfirmResetAsync(Guess(user, wrong));
            (await guess.Should().ThrowAsync<InvalidOperationException>()).WithMessage(PasswordResetService.InvalidMessage);
        }

        var row = await StoredRow();
        row.FailedAttempts.Should().Be(5);
        row.InvalidatedAt.Should().NotBeNull();
        // Once closed, the request is not even found, so no further claim is asked for
        sut.ClaimsAsked.Should().Be(5);

        var right = async () => await sut.ConfirmResetAsync(Guess(user, code));
        (await right.Should().ThrowAsync<InvalidOperationException>()).WithMessage(PasswordResetService.InvalidMessage);
        (await PasswordIs(user.Id, "old-password")).Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task TheRightCode_StillWorks_AfterUpToFourWrongOnes(int wrongFirst)
    {
        var (user, code, wrong) = await UserWithACode();
        var sut = Service();
        for (var i = 0; i < wrongFirst; i++)
        {
            var guess = async () => await sut.ConfirmResetAsync(Guess(user, wrong));
            await guess.Should().ThrowAsync<InvalidOperationException>();
        }

        await sut.ConfirmResetAsync(Guess(user, code));

        (await PasswordIs(user.Id, "new-password")).Should().BeTrue();
    }

    [Fact]
    public async Task TheLinkToken_TakesNoAttempt_AndIsNotLimitedByWrongCodes()
    {
        var (user, _, wrong) = await UserWithACode();
        var token = Uri.UnescapeDataString(Regex.Match(_email.LastText, @"token=([^\s]+)").Groups[1].Value);
        var sut = Service();
        for (var i = 0; i < 2; i++)
        {
            var guess = async () => await sut.ConfirmResetAsync(Guess(user, wrong));
            await guess.Should().ThrowAsync<InvalidOperationException>();
        }

        await sut.ConfirmResetAsync(new ConfirmPasswordResetRequest("new-password", Token: token));

        sut.ClaimsAsked.Should().Be(2, "only code guesses take attempts");
        (await PasswordIs(user.Id, "new-password")).Should().BeTrue();
    }

    [Fact]
    public async Task ATooShortPassword_TakesNoAttempt()
    {
        var (user, code, _) = await UserWithACode();
        var sut = Service();

        var act = async () => await sut.ConfirmResetAsync(new ConfirmPasswordResetRequest("12345", Email: user.Email, Code: code));

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*at least 8*");
        sut.ClaimsAsked.Should().Be(0);
        (await StoredRow()).FailedAttempts.Should().Be(0);
    }
}
