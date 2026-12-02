using BHMHockey.Api.Data;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using BHMHockey.Api.Tests.Pipeline;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// The decision made on every authenticated request: is this token still good?
///
/// The property that matters most is one-sided. Wrongly ACCEPTING a token for
/// a few seconds is tolerable; wrongly REJECTING one signs a person out for
/// good on every app version. So a rejection is only ever issued from what the
/// database says at that moment, and a failed lookup is an error, not a rejection.
/// </summary>
public class AccountSessionServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly TestClock _clock = new();
    private readonly AccountSessionCache _cache;
    private readonly CountingSessionService _sut;

    public AccountSessionServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(options);
        _cache = new AccountSessionCache(new MemoryCache(new MemoryCacheOptions { Clock = _clock }));
        _sut = new CountingSessionService(_context, _cache);
    }

    public void Dispose() => _context.Dispose();

    /// <summary>The real service, counting database reads and able to misbehave on demand.</summary>
    private sealed class CountingSessionService : AccountSessionService
    {
        public CountingSessionService(AppDbContext context, AccountSessionCache cache)
            : base(context, cache, NullLogger<AccountSessionService>.Instance)
        {
        }

        public int Loads { get; private set; }
        public Exception? FailWith { get; set; }

        /// Runs after the database was read but before the result is used -
        /// the window in which another request can change the account.
        public Func<Task>? AfterRead { get; set; }

        protected override async Task<AccountSessionState?> LoadFromDatabaseAsync(Guid userId, CancellationToken cancellationToken)
        {
            Loads++;
            if (FailWith != null)
            {
                throw FailWith;
            }

            var state = await base.LoadFromDatabaseAsync(userId, cancellationToken);
            if (AfterRead != null)
            {
                var hook = AfterRead;
                AfterRead = null;
                await hook();
            }

            return state;
        }
    }

    private async Task<User> CreateUser(string role = "Player", bool active = true, int tokenVersion = 0)
    {
        var user = new User
        {
            Email = $"{Guid.NewGuid():N}@example.com",
            PasswordHash = "x",
            FirstName = "Test",
            LastName = "User",
            Role = role,
            IsActive = active,
            TokenVersion = tokenVersion
        };
        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    private async Task Revoke(User user, string jti, DateTime? expiresAt = null)
    {
        _context.RevokedTokens.Add(new RevokedToken
        {
            Jti = jti,
            UserId = user.Id,
            ExpiresAt = expiresAt ?? DateTime.UtcNow.AddDays(30)
        });
        await _context.SaveChangesAsync();
    }

    #region The verdict

    [Fact]
    public async Task CheckAsync_ForAnActiveAccountAtTheSameVersion_IsValidWithTheAccountsRole()
    {
        var user = await CreateUser(role: "Organizer", tokenVersion: 3);

        var check = await _sut.CheckAsync(user.Id, 3, "jti-1");

        check.IsValid.Should().BeTrue();
        check.Role.Should().Be("Organizer");
    }

    [Fact]
    public async Task CheckAsync_TokenWithNoVersion_MatchesAnAccountThatWasNeverBumped()
    {
        // Every token issued before token versions existed arrives as version 0
        var user = await CreateUser(tokenVersion: 0);

        (await _sut.CheckAsync(user.Id, 0, "jti-1")).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task CheckAsync_ForAnUnknownAccount_IsRejected()
    {
        (await _sut.CheckAsync(Guid.NewGuid(), 0, "jti-1")).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task CheckAsync_ForADeactivatedAccount_IsRejected()
    {
        var user = await CreateUser(active: false);

        (await _sut.CheckAsync(user.Id, 0, "jti-1")).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(0, 1)] // issued before a password change
    [InlineData(2, 1)] // claims a version the account never had
    public async Task CheckAsync_AtADifferentVersion_IsRejected(int tokenVersion, int accountVersion)
    {
        var user = await CreateUser(tokenVersion: accountVersion);

        (await _sut.CheckAsync(user.Id, tokenVersion, "jti-1")).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task CheckAsync_ForALoggedOutToken_IsRejected_ButTheAccountsOtherTokensAreNot()
    {
        var user = await CreateUser();
        await Revoke(user, "phone");

        (await _sut.CheckAsync(user.Id, 0, "phone")).IsValid.Should().BeFalse();
        (await _sut.CheckAsync(user.Id, 0, "tablet")).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task CheckAsync_TokenWithNoId_IsNotTreatedAsRevoked()
    {
        var user = await CreateUser();
        await Revoke(user, "phone");

        (await _sut.CheckAsync(user.Id, 0, null)).IsValid.Should().BeTrue();
    }

    #endregion

    #region The cache

    [Fact]
    public async Task CheckAsync_ServesRepeatChecksFromTheCache()
    {
        var user = await CreateUser();

        await _sut.CheckAsync(user.Id, 0, "jti-1");
        await _sut.CheckAsync(user.Id, 0, "jti-1");
        await _sut.CheckAsync(user.Id, 0, "jti-2");

        _sut.Loads.Should().Be(1);
    }

    [Fact]
    public void CacheLifetime_IsNoMoreThanAMinute()
    {
        AccountSessionCache.Lifetime.Should().BeGreaterThan(TimeSpan.Zero);
        AccountSessionCache.Lifetime.Should().BeLessOrEqualTo(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task CheckAsync_AChangeMadeStraightInTheDatabase_IsSeenOnceTheCacheLifetimeHasPassed()
    {
        var user = await CreateUser();
        await _sut.CheckAsync(user.Id, 0, "jti-1");

        user.IsActive = false;          // nobody evicts: this is an out-of-band edit
        await _context.SaveChangesAsync();

        (await _sut.CheckAsync(user.Id, 0, "jti-1")).IsValid.Should().BeTrue("the cached copy is still within its lifetime");

        _clock.Advance(AccountSessionCache.Lifetime + TimeSpan.FromSeconds(1));

        (await _sut.CheckAsync(user.Id, 0, "jti-1")).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Evict_MakesAChangeTakeEffectOnTheVeryNextCheck()
    {
        var user = await CreateUser(role: "Admin");
        (await _sut.CheckAsync(user.Id, 0, "jti-1")).Role.Should().Be("Admin");

        user.Role = "Player";
        await _context.SaveChangesAsync();
        _sut.Evict(user.Id);

        (await _sut.CheckAsync(user.Id, 0, "jti-1")).Role.Should().Be("Player");
    }

    [Fact]
    public async Task CheckAsync_NeverRejectsOnTheStrengthOfACachedCopy()
    {
        // The cache believes the account is at version 0...
        var user = await CreateUser();
        await _sut.CheckAsync(user.Id, 0, "old");

        // ...but the password was changed and, for whatever reason, the cached
        // copy survived. The token issued by that change is the good one.
        user.TokenVersion = 1;
        await _context.SaveChangesAsync();

        var check = await _sut.CheckAsync(user.Id, 1, "new");

        check.IsValid.Should().BeTrue("a rejection must come from the database, not from a stale cache entry");
        _sut.Loads.Should().Be(2);
    }

    [Fact]
    public async Task CheckAsync_AReadThatRacedWithAnEviction_DoesNotPutTheOldStateBack()
    {
        var user = await CreateUser();

        // Request A reads the account (version 0). Before it can cache what it
        // read, the password is changed and the entry evicted.
        _sut.AfterRead = async () =>
        {
            user.TokenVersion = 1;
            await _context.SaveChangesAsync();
            _sut.Evict(user.Id);
        };
        await _sut.CheckAsync(user.Id, 0, "old");

        // Had A cached version 0, the pre-change token would be accepted here
        (await _sut.CheckAsync(user.Id, 0, "old")).IsValid.Should().BeFalse();
        (await _sut.CheckAsync(user.Id, 1, "new")).IsValid.Should().BeTrue();
    }

    #endregion

    #region When the lookup fails

    [Fact]
    public async Task CheckAsync_WhenTheDatabaseCannotAnswer_Throws_ItNeverRejects()
    {
        var user = await CreateUser();
        _sut.FailWith = new TimeoutException("database unreachable");

        var act = () => _sut.CheckAsync(user.Id, 0, "jti-1");

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task CheckAsync_AfterAFailedLookup_WorksAgainAsSoonAsTheDatabaseDoes()
    {
        var user = await CreateUser();
        _sut.FailWith = new TimeoutException("database unreachable");
        await Assert.ThrowsAsync<TimeoutException>(() => _sut.CheckAsync(user.Id, 0, "jti-1"));

        _sut.FailWith = null;

        (await _sut.CheckAsync(user.Id, 0, "jti-1")).IsValid.Should().BeTrue("a failure must not be cached");
    }

    [Fact]
    public async Task CheckAsync_WhenACachedCopyWouldRejectAndTheDatabaseCannotConfirm_Throws()
    {
        var user = await CreateUser();
        await _sut.CheckAsync(user.Id, 0, "jti-1");
        _sut.FailWith = new TimeoutException("database unreachable");

        // The cache says version 0, the token says 1: not enough to reject on
        var act = () => _sut.CheckAsync(user.Id, 1, "jti-2");

        await act.Should().ThrowAsync<TimeoutException>();
    }

    #endregion

    #region Purging

    [Fact]
    public async Task PurgeExpiredRevokedTokensAsync_RemovesOnlyRowsWhoseTokenHasExpired()
    {
        var user = await CreateUser();
        await Revoke(user, "expired-long-ago", DateTime.UtcNow.AddDays(-1));
        await Revoke(user, "still-live", DateTime.UtcNow.AddDays(1));

        var removed = await _sut.PurgeExpiredRevokedTokensAsync();

        removed.Should().Be(1);
        (await _context.RevokedTokens.Select(r => r.Jti).ToListAsync()).Should().Equal("still-live");
    }

    [Fact]
    public async Task PurgeExpiredRevokedTokensAsync_WithNothingExpired_RemovesNothing()
    {
        var user = await CreateUser();
        await Revoke(user, "still-live", DateTime.UtcNow.AddDays(1));

        (await _sut.PurgeExpiredRevokedTokensAsync()).Should().Be(0);
        (await _context.RevokedTokens.CountAsync()).Should().Be(1);
    }

    #endregion
}
