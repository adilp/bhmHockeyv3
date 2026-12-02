using System.Text.Json;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BHMHockey.Api.Tests.Security;

/// <summary>
/// "mustChangePassword" reaches the app on the user's OWN account (login and
/// GET /users/me) and nowhere else. UserDto itself is unchanged, so every
/// roster, registration and tournament response keeps its exact shape - and
/// nobody else can see that a player is on a temporary password.
/// </summary>
public class AccountUserDtoTests
{
    // The serializer settings ASP.NET Core uses for controller responses
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static UserDto PlainUser() => new(
        Guid.NewGuid(), "skater@example.test", "Test", "Skater", null,
        new Dictionary<string, string> { ["skater"] = "Silver" }, "@skater", "Player", DateTime.UtcNow);

    private static List<string> PropertyNames(string json) =>
        JsonDocument.Parse(json).RootElement.EnumerateObject().Select(p => p.Name).ToList();

    [Fact]
    public void AnAccountUser_HasEveryUserFieldUnchanged_PlusTheFlag()
    {
        var plain = PlainUser();
        var account = new AccountUserDto(plain, mustChangePassword: true);

        var plainJson = JsonSerializer.Serialize(plain, Web);
        var accountJson = JsonSerializer.Serialize<object>(account, Web);

        PropertyNames(accountJson).Should().BeEquivalentTo(
            PropertyNames(plainJson).Append("mustChangePassword").Append("emailVerified"));
        var parsed = JsonDocument.Parse(accountJson).RootElement;
        parsed.GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();
        foreach (var property in JsonDocument.Parse(plainJson).RootElement.EnumerateObject())
        {
            parsed.GetProperty(property.Name).GetRawText().Should().Be(property.Value.GetRawText(), property.Name);
        }
    }

    [Fact]
    public void InsideALoginResponse_TheFlagIsWritten_ThoughThePropertyIsDeclaredAsUserDto()
    {
        var response = new AuthResponse("token", "refresh", new AccountUserDto(PlainUser(), mustChangePassword: true));

        var user = JsonDocument.Parse(JsonSerializer.Serialize(response, Web)).RootElement.GetProperty("user");

        user.GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();
        user.TryGetProperty("$type", out _).Should().BeFalse("no type tag may appear in a response the installed app parses");
    }

    [Fact]
    public void APlainUser_AsUsedForOtherPlayersInRosters_HasNoFlagAtAll()
    {
        var registration = new { user = PlainUser() };

        var json = JsonSerializer.Serialize(registration, Web);

        json.Should().NotContain("mustChangePassword");
        JsonSerializer.Serialize(PlainUser(), Web).Should().NotContain("mustChangePassword").And.NotContain("$type");
    }

    [Fact]
    public void UserDtoItself_HasNoSuchProperty_SoThePinnedContractOfEveryEndpointIsUntouched()
    {
        typeof(UserDto).GetProperties().Select(p => p.Name).Should().NotContain("MustChangePassword");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UsersMe_ReportsTheAccountsFlag(bool mustChange)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new AppDbContext(options);
        var user = new User { Email = "skater@example.test", FirstName = "Test", LastName = "Skater", MustChangePassword = mustChange };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        // GET /users/me returns exactly this object
        var me = await new UserService(context, Moq.Mock.Of<IAccountSessionService>(), Moq.Mock.Of<IEventService>(), TestSecurity.NoSettings()).GetUserByIdAsync(user.Id);

        me.Should().BeOfType<AccountUserDto>().Which.MustChangePassword.Should().Be(mustChange);
        me!.Email.Should().Be("skater@example.test");
        JsonDocument.Parse(JsonSerializer.Serialize<object>(me, Web)).RootElement
            .GetProperty("mustChangePassword").GetBoolean().Should().Be(mustChange);
    }
}
