using BHMHockey.Api.Security;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BHMHockey.Api.Tests.Security;

/// <summary>
/// The limits on the "no account uses this address" email. Anyone can type any
/// address into Forgot Password, so these are what stop the server being used
/// to write to strangers. The clock is a fake, so "a day later" is a method call.
/// </summary>
public class NoAccountNoticeLimiterTests
{
    private const string Address = "nobody@example.test";
    private const string HoursKey = "PasswordReset:NoAccountNoticeHoursPerAddress";
    private const string CapKey = "PasswordReset:MaxNoAccountNoticesPerHour";

    private readonly FakeClock _clock = new();

    private NoAccountNoticeLimiter Limiter(Dictionary<string, string?>? settings = null) =>
        TestSecurity.NewNoticeLimiter(_clock, settings);

    private static string Someone(int n) => $"nobody{n}@example.test";

    // ---- one address ---------------------------------------------------------

    [Fact]
    public void OneAddress_GetsOneNoticeADay()
    {
        var limiter = Limiter();

        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.Send);
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.AlreadySentToAddress);

        _clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59));
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.AlreadySentToAddress);

        _clock.Advance(TimeSpan.FromMinutes(1));
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.Send);
    }

    [Theory]
    [InlineData("NOBODY@Example.TEST")]
    [InlineData("  nobody@example.test  ")]
    [InlineData("\tNobody@Example.Test\n")]
    public void CapitalsAndSurroundingSpace_AreTheSameAddress(string typed)
    {
        var limiter = Limiter();
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.Send);

        limiter.Begin(typed).Should().Be(NoAccountNoticeDecision.AlreadySentToAddress);
        limiter.TrackedAddresses.Should().Be(1);
    }

    [Fact]
    public void AFailedSend_LetsTheAddressBeTriedAgain_ButStillCountsAgainstTheHour()
    {
        var limiter = Limiter(new() { [CapKey] = "2" });

        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.Send);
        limiter.SendFailed("  NOBODY@example.test ");
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.Send);

        // Two attempts were made this hour, so the cap of two is used up
        limiter.SendFailed(Address);
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.HourlyCapReached);
    }

    // ---- all addresses together ----------------------------------------------

    [Fact]
    public void AFewNoticesAnHour_AcrossAllAddresses_ThenNoMore()
    {
        const int cap = NoAccountNoticeSettings.DefaultMaxNoticesPerHour;
        var limiter = Limiter();

        for (var i = 0; i < cap; i++)
        {
            limiter.Begin(Someone(i)).Should().Be(NoAccountNoticeDecision.Send, $"notice {i + 1} is under the cap");
        }

        limiter.Begin(Someone(cap)).Should().Be(NoAccountNoticeDecision.HourlyCapReached);
        // An address refused by the cap was not sent anything, so it is not remembered
        limiter.TrackedAddresses.Should().Be(cap);
    }

    [Fact]
    public void TheHourlyCap_IsARollingHour()
    {
        var limiter = Limiter(new() { [CapKey] = "2" });

        limiter.Begin(Someone(1)).Should().Be(NoAccountNoticeDecision.Send);
        _clock.Advance(TimeSpan.FromMinutes(40));
        limiter.Begin(Someone(2)).Should().Be(NoAccountNoticeDecision.Send);
        limiter.Begin(Someone(3)).Should().Be(NoAccountNoticeDecision.HourlyCapReached);

        // The first notice is now over an hour old; the second is not
        _clock.Advance(TimeSpan.FromMinutes(20));
        limiter.Begin(Someone(3)).Should().Be(NoAccountNoticeDecision.Send);
        limiter.Begin(Someone(4)).Should().Be(NoAccountNoticeDecision.HourlyCapReached);
    }

    [Fact]
    public void AnAddressAlreadyWrittenTo_IsReportedAsThat_EvenWhenTheCapIsUsedUp()
    {
        var limiter = Limiter(new() { [CapKey] = "1" });
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.Send);

        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.AlreadySentToAddress);
        limiter.Begin(Someone(1)).Should().Be(NoAccountNoticeDecision.HourlyCapReached);
    }

    // ---- settings --------------------------------------------------------------

    [Fact]
    public void BothLimits_CanBeConfigured()
    {
        var limiter = Limiter(new() { [HoursKey] = "2", [CapKey] = "3" });

        limiter.Begin(Someone(1)).Should().Be(NoAccountNoticeDecision.Send);
        limiter.Begin(Someone(2)).Should().Be(NoAccountNoticeDecision.Send);
        limiter.Begin(Someone(3)).Should().Be(NoAccountNoticeDecision.Send);
        limiter.Begin(Someone(4)).Should().Be(NoAccountNoticeDecision.HourlyCapReached);

        _clock.Advance(TimeSpan.FromHours(2));
        limiter.Begin(Someone(1)).Should().Be(NoAccountNoticeDecision.Send);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public void ACapOfZero_SendsNothingAtAll(string cap)
    {
        var limiter = Limiter(new() { [CapKey] = cap });

        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.SwitchedOff);
        limiter.TrackedAddresses.Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("lots")]
    [InlineData("1.5")]
    public void ASettingThatIsNotAWholeNumber_TakesTheDefault(string value)
    {
        var settings = TestSecurity.NoSettings();
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [HoursKey] = value, [CapKey] = value })
            .Build();

        NoAccountNoticeSettings.MaxPerHour(settings).Should().Be(5);
        NoAccountNoticeSettings.IntervalPerAddress(settings).Should().Be(TimeSpan.FromHours(24));
        NoAccountNoticeSettings.MaxPerHour(configured).Should().Be(5);
        NoAccountNoticeSettings.IntervalPerAddress(configured).Should().Be(TimeSpan.FromHours(24));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void TheDailyLimitPerAddress_CannotBeSwitchedOff(string hours)
    {
        var limiter = Limiter(new() { [HoursKey] = hours });
        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.Send);

        limiter.Begin(Address).Should().Be(NoAccountNoticeDecision.AlreadySentToAddress);
    }

    // ---- memory ----------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoAddress_IsNeverCounted(string? nothing)
    {
        var limiter = Limiter();

        limiter.Begin(nothing).Should().Be(NoAccountNoticeDecision.SwitchedOff);
        limiter.SendFailed(nothing);
        limiter.TrackedAddresses.Should().Be(0);
    }

    [Fact]
    public void TheTableIsBounded_AFullOneRefuses_AndFreesItselfOnceAddressesAgeOut()
    {
        // Limits loose enough that only the memory bound is in play
        var limiter = Limiter(new() { [CapKey] = "1000000" });
        for (var i = 0; i < NoAccountNoticeLimiter.MaxTrackedAddresses; i++)
        {
            limiter.Begin(Someone(i)).Should().Be(NoAccountNoticeDecision.Send);
        }

        limiter.Begin("one-more@example.test").Should().Be(NoAccountNoticeDecision.TooManyAddresses);
        limiter.TrackedAddresses.Should().Be(NoAccountNoticeLimiter.MaxTrackedAddresses);
        limiter.Begin(Someone(0)).Should().Be(NoAccountNoticeDecision.AlreadySentToAddress, "nothing was forgotten to make room");

        _clock.Advance(TimeSpan.FromHours(24));
        limiter.Begin("one-more@example.test").Should().Be(NoAccountNoticeDecision.Send);
        limiter.TrackedAddresses.Should().Be(1);
    }
}
