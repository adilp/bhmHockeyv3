using BHMHockey.Api.Security;
using FluentAssertions;
using Xunit;

namespace BHMHockey.Api.Tests.Security;

/// <summary>
/// The attempt counters behind login and change-password. The clock is a fake,
/// so "a minute later" is a method call.
/// </summary>
public class LoginThrottleTests
{
    private const string Email = "player@example.test";
    private static readonly ClientAddress Home = TestSecurity.Address("203.0.113.10");
    private static readonly ClientAddress Elsewhere = TestSecurity.Address("198.51.100.20");

    private readonly FakeClock _clock = new();

    private LoginThrottle Throttle(LoginSecurityOptions? options = null) => TestSecurity.NewThrottle(_clock, options);

    private static void Fail(LoginThrottle throttle, int times, string email = Email, ClientAddress? from = null)
    {
        for (var i = 0; i < times; i++)
        {
            throttle.BeginLogin(email, from ?? Home).Allowed.Should().BeTrue($"failure {i + 1} is under the limit");
        }
    }

    // ---- one email from one address ----------------------------------------

    [Fact]
    public void FourFailuresThenTheRightPassword_IsAllowed()
    {
        var throttle = Throttle();
        Fail(throttle, 4);

        throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue("the fifth try is still evaluated");
        throttle.LoginSucceeded(Email, Home);

        // and the slate is clean: five more tries are available
        Fail(throttle, 5);
    }

    [Fact]
    public void FiveFailures_RefuseFurtherAttemptsForOneMinute()
    {
        var throttle = Throttle();
        Fail(throttle, 5);

        var refused = throttle.BeginLogin(Email, Home);

        refused.Allowed.Should().BeFalse();
        refused.RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void TheWaitEndsOnItsOwn_AndTheRightPasswordThenWorks()
    {
        var throttle = Throttle();
        Fail(throttle, 5);
        throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse();

        _clock.Advance(TimeSpan.FromSeconds(59));
        throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse("one second is still left");

        _clock.Advance(TimeSpan.FromSeconds(1));
        throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue("the wait is over");
        throttle.LoginSucceeded(Email, Home);

        Fail(throttle, 5); // a success clears everything, including how far the wait had grown
        throttle.BeginLogin(Email, Home).RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void EachFurtherFailureDoublesTheWait_UpToFifteenMinutes()
    {
        var throttle = Throttle();
        Fail(throttle, 5);

        var waits = new List<double>();
        for (var i = 0; i < 7; i++)
        {
            var refused = throttle.BeginLogin(Email, Home);
            refused.Allowed.Should().BeFalse();
            waits.Add(refused.RetryAfter.TotalMinutes);

            _clock.Advance(refused.RetryAfter);
            throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue("one try is allowed once the wait is over");
        }

        waits.Should().Equal(1, 2, 4, 8, 15, 15, 15);
    }

    [Fact]
    public void AttemptsWhileRefused_AreNotCountedAndDoNotExtendTheWait()
    {
        var throttle = Throttle();
        Fail(throttle, 5);

        for (var i = 0; i < 50; i++)
        {
            throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse();
        }

        _clock.Advance(TimeSpan.FromMinutes(1));
        throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue("hammering during the wait must not lengthen it");
        // that was failure number 6, so the next wait is 2 minutes - not something larger
        throttle.BeginLogin(Email, Home).RetryAfter.Should().Be(TimeSpan.FromMinutes(2));
    }

    [Fact]
    public void ADifferentAddress_HasItsOwnCount()
    {
        var throttle = Throttle();
        Fail(throttle, 5, from: Home);
        throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse();

        // Someone guessing from one address does not stop the owner logging in from another
        throttle.BeginLogin(Email, Elsewhere).Allowed.Should().BeTrue();
    }

    [Fact]
    public void ADifferentEmailFromTheSameAddress_HasItsOwnCount()
    {
        var throttle = Throttle();
        Fail(throttle, 5);
        throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse();

        throttle.BeginLogin("teammate@example.test", Home).Allowed.Should().BeTrue();
    }

    [Fact]
    public void TheEmailIsMatchedIgnoringCaseAndSurroundingSpaces()
    {
        var throttle = Throttle();
        Fail(throttle, 3, email: "Player@Example.Test");
        Fail(throttle, 2, email: "  player@example.test ");

        throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse("changing the case must not buy more guesses");
    }

    [Fact]
    public void AnEmailWithNoAccount_IsThrottledExactlyLikeARealOne()
    {
        // The throttle never looks at the database, so it cannot behave
        // differently for an email nobody has registered
        var throttle = Throttle();
        Fail(throttle, 5, email: "nobody-here@example.test");

        var refused = throttle.BeginLogin("nobody-here@example.test", Home);

        refused.Allowed.Should().BeFalse();
        refused.RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void FailuresAreForgottenAfterAnHourWithoutAnother()
    {
        var throttle = Throttle();
        Fail(throttle, 4);

        _clock.Advance(TimeSpan.FromMinutes(61));

        Fail(throttle, 4); // would have tripped at the first of these otherwise
    }

    [Fact]
    public void ABurstOfSimultaneousGuesses_CannotExceedTheLimit()
    {
        // Attempts are counted when they start, not when they finish - so 100
        // requests launched together get five evaluations, not a hundred
        var throttle = Throttle();

        var allowed = Enumerable.Range(0, 100).Count(_ => throttle.BeginLogin(Email, Home).Allowed);

        allowed.Should().Be(5);
    }

    // ---- one email from all addresses ----------------------------------------

    [Fact]
    public void TwentyFailuresAcrossManyAddresses_RefuseTheEmailFromEveryAddress()
    {
        var throttle = Throttle();
        for (var i = 0; i < 20; i++)
        {
            throttle.BeginLogin(Email, TestSecurity.Address($"203.0.113.{i + 1}")).Allowed.Should().BeTrue();
        }

        var refused = throttle.BeginLogin(Email, TestSecurity.Address("198.51.100.99"));

        refused.Allowed.Should().BeFalse("guesses spread over many addresses are still guesses at one account");
        refused.RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void TheAllAddressesWait_DoesNotGrow_AndASuccessClearsIt()
    {
        var throttle = Throttle();
        for (var i = 0; i < 20; i++)
        {
            throttle.BeginLogin(Email, TestSecurity.Address($"203.0.113.{i + 1}"));
        }

        // Anyone can cause this wait for someone else's email, so it stays short
        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            throttle.BeginLogin(Email, TestSecurity.Address($"198.51.100.{i + 1}")).Allowed.Should().BeTrue();
            throttle.BeginLogin(Email, Elsewhere).RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
        }

        _clock.Advance(TimeSpan.FromMinutes(1));
        throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue();
        throttle.LoginSucceeded(Email, Home);

        throttle.BeginLogin(Email, TestSecurity.Address("198.51.100.200")).Allowed.Should().BeTrue();
    }

    [Fact]
    public void WithNoKnownAddress_OnlyTheAllAddressesLimitApplies()
    {
        // In production an unknown address means the proxy header is missing.
        // Everyone would share one "address", so the per-address limit of 5 must not apply.
        var throttle = Throttle();
        for (var i = 0; i < 20; i++)
        {
            throttle.BeginLogin(Email, null).Allowed.Should().BeTrue($"attempt {i + 1} of 20");
        }

        throttle.BeginLogin(Email, null).Allowed.Should().BeFalse();
    }

    // ---- after a reset ---------------------------------------------------------

    [Fact]
    public void ForgetLoginFailures_ClearsTheEmailFromEveryAddress_AndNobodyElse()
    {
        var throttle = Throttle();
        Fail(throttle, 5, from: Home);
        Fail(throttle, 5, from: Elsewhere);
        Fail(throttle, 5, email: "teammate@example.test");

        throttle.ForgetLoginFailures("PLAYER@example.test");

        throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue();
        throttle.BeginLogin(Email, Elsewhere).Allowed.Should().BeTrue();
        throttle.BeginLogin("teammate@example.test", Home).Allowed.Should().BeFalse();
    }

    // ---- memory ---------------------------------------------------------------

    [Fact]
    public void EndlessMadeUpEmails_CannotGrowMemoryPastTheBound()
    {
        var options = new LoginSecurityOptions { MaxTrackedEntries = 500 };
        var throttle = Throttle(options);

        for (var i = 0; i < 20_000; i++)
        {
            throttle.BeginLogin($"made-up-{i}@example.test", Home);
        }

        throttle.TrackedLoginEntries.Should().BeLessOrEqualTo(500);
    }

    [Fact]
    public void AFloodOfMadeUpEmails_DoesNotPushOutAnAccountThatIsBeingRefused()
    {
        var options = new LoginSecurityOptions { MaxTrackedEntries = 500 };
        var throttle = Throttle(options);
        Fail(throttle, 5);
        throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse();

        for (var i = 0; i < 5_000; i++)
        {
            throttle.BeginLogin($"made-up-{i}@example.test", Elsewhere);
        }

        throttle.BeginLogin(Email, Home).Allowed.Should().BeFalse("one-off entries are dropped before one that is refusing");
    }

    [Fact]
    public void AnEnormousEmail_CostsNoMoreMemoryThanAShortOne()
    {
        var throttle = Throttle();
        var huge = new string('x', 2_000_000) + "@example.test";

        Fail(throttle, 5, email: huge);

        throttle.BeginLogin(huge, Home).Allowed.Should().BeFalse("it is still counted, by a fixed-size hash");
    }

    [Fact]
    public void ABlankEmail_IsNotTracked()
    {
        var throttle = Throttle();

        for (var i = 0; i < 50; i++)
        {
            throttle.BeginLogin("   ", Home).Allowed.Should().BeTrue();
            throttle.BeginLogin(null, Home).Allowed.Should().BeTrue();
        }

        throttle.TrackedLoginEntries.Should().Be(0);
    }

    // ---- configuration ---------------------------------------------------------

    [Fact]
    public void LimitsAndWaitsComeFromConfiguration()
    {
        var options = new LoginSecurityOptions { MaxFailedLoginsPerAddress = 2, LockoutSeconds = 5, MaxLockoutSeconds = 10 };
        var throttle = Throttle(options);
        Fail(throttle, 2);

        throttle.BeginLogin(Email, Home).RetryAfter.Should().Be(TimeSpan.FromSeconds(5));
        _clock.Advance(TimeSpan.FromSeconds(5));
        throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue();
        throttle.BeginLogin(Email, Home).RetryAfter.Should().Be(TimeSpan.FromSeconds(10));
        _clock.Advance(TimeSpan.FromSeconds(10));
        throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue();
        throttle.BeginLogin(Email, Home).RetryAfter.Should().Be(TimeSpan.FromSeconds(10), "the cap");
    }

    [Fact]
    public void ALimitOfZero_TurnsThatLayerOff()
    {
        var options = new LoginSecurityOptions { MaxFailedLoginsPerAddress = 0, MaxFailedLoginsPerAccount = 0, MaxWrongCurrentPasswords = 0 };
        var throttle = Throttle(options);
        var userId = Guid.NewGuid();

        for (var i = 0; i < 100; i++)
        {
            throttle.BeginLogin(Email, Home).Allowed.Should().BeTrue();
            throttle.BeginCurrentPasswordCheck(userId).Allowed.Should().BeTrue();
        }
    }

    // ---- change password -------------------------------------------------------

    [Fact]
    public void FiveWrongCurrentPasswords_RefuseChangePasswordForAGrowingWait()
    {
        var throttle = Throttle();
        var userId = Guid.NewGuid();
        for (var i = 0; i < 5; i++)
        {
            throttle.BeginCurrentPasswordCheck(userId).Allowed.Should().BeTrue();
        }

        var refused = throttle.BeginCurrentPasswordCheck(userId);
        refused.Allowed.Should().BeFalse();
        refused.RetryAfter.Should().Be(TimeSpan.FromMinutes(1));

        _clock.Advance(TimeSpan.FromMinutes(1));
        throttle.BeginCurrentPasswordCheck(userId).Allowed.Should().BeTrue();
        throttle.BeginCurrentPasswordCheck(userId).RetryAfter.Should().Be(TimeSpan.FromMinutes(2));
    }

    [Fact]
    public void ACorrectCurrentPassword_ClearsTheCount_AndOtherAccountsAreUnaffected()
    {
        var throttle = Throttle();
        var userId = Guid.NewGuid();
        var someoneElse = Guid.NewGuid();
        for (var i = 0; i < 4; i++)
        {
            throttle.BeginCurrentPasswordCheck(userId);
        }

        throttle.BeginCurrentPasswordCheck(userId).Allowed.Should().BeTrue();
        throttle.CurrentPasswordVerified(userId);

        for (var i = 0; i < 5; i++)
        {
            throttle.BeginCurrentPasswordCheck(userId).Allowed.Should().BeTrue();
        }
        throttle.BeginCurrentPasswordCheck(userId).Allowed.Should().BeFalse();
        throttle.BeginCurrentPasswordCheck(someoneElse).Allowed.Should().BeTrue();
    }
}
