using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// The login token lifetime comes from configuration that is typed by hand
/// into a hosting console. A bad value must stop the app at startup, not
/// produce tokens that are expired the moment they are issued.
/// </summary>
public class JwtSettingsTests
{
    private static IConfiguration Config(string? expiryMinutes)
    {
        var values = new Dictionary<string, string?>();
        if (expiryMinutes != null)
        {
            values["Jwt:ExpiryMinutes"] = expiryMinutes;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Theory]
    [InlineData("525600", 525600)]
    [InlineData("60", 60)]
    [InlineData(" 10080 ", 10080)]
    [InlineData("5256000", 5256000)]
    public void GetExpiryMinutes_ReadsAWholeNumberOfMinutes(string raw, int expected)
    {
        JwtSettings.GetExpiryMinutes(Config(raw)).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetExpiryMinutes_WhenNotSet_IsOneYear(string? raw)
    {
        JwtSettings.GetExpiryMinutes(Config(raw)).Should().Be(525600);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("7 days")]
    [InlineData("10080m")]
    [InlineData("1e6")]
    [InlineData("525600.5")]
    [InlineData("1,000")]
    [InlineData("5256001")]              // over ten years
    [InlineData("99999999999999999999")] // does not fit a number at all
    public void GetExpiryMinutes_WithAnUnusableValue_ThrowsNamingTheSetting(string raw)
    {
        var act = () => JwtSettings.GetExpiryMinutes(Config(raw));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Jwt:ExpiryMinutes*")
            .WithMessage("*Jwt__ExpiryMinutes*");
    }

    [Fact]
    public void Describe_GivesMinutesAndDays()
    {
        JwtSettings.Describe(525600).Should().Be("525600 minutes (365.0 days)");
    }
}
