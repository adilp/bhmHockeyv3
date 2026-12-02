using System.Net;
using BHMHockey.Api.Security;
using Microsoft.Extensions.Options;

namespace BHMHockey.Api.Tests.Security;

/// <summary>A clock tests move by hand, so nothing has to sleep.</summary>
public sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public static class TestSecurity
{
    /// <summary>
    /// A password that passes PasswordPolicy for the made-up people in these
    /// tests. Not a secret - it exists only inside in-memory test databases.
    /// </summary>
    public const string GoodPassword = "Blue-Line-Pass-7";

    /// <summary>
    /// A real throttle with the production defaults. Use this rather than a
    /// loose mock of ILoginThrottle: a mock's default answer is "refused".
    /// </summary>
    public static LoginThrottle NewThrottle(TimeProvider? clock = null, LoginSecurityOptions? options = null) =>
        new(Options.Create(options ?? new LoginSecurityOptions()), clock ?? TimeProvider.System);

    public static ClientAddress Address(string ip) => new(IPAddress.Parse(ip));

    /// <summary>Configuration with nothing set: every setting takes its default.</summary>
    public static Microsoft.Extensions.Configuration.IConfiguration NoSettings() =>
        new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();

    /// <summary>
    /// Email confirmation switched off (EmailVerification:Required=false), for
    /// tests about something else: sign-up sends nothing and accounts start
    /// confirmed. The confirmation rules have their own tests.
    /// </summary>
    public static BHMHockey.Api.Services.IEmailVerificationService VerificationOff()
    {
        var mock = new Moq.Mock<BHMHockey.Api.Services.IEmailVerificationService>();
        mock.SetupGet(v => v.IsRequired).Returns(false);
        mock.Setup(v => v.IsVerified(Moq.It.IsAny<BHMHockey.Api.Models.Entities.User>())).Returns(true);
        return mock.Object;
    }
}
