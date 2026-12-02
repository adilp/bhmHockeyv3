using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BHMHockey.Api.Tests.Pipeline;

/// <summary>
/// Login sessions can be ended, proven through real HTTP requests against the
/// real application.
///
/// The constraint behind every test here: phones in people's hands cannot be
/// updated. Every app version answers a 401 by deleting its saved login, and
/// none can refresh a token. So a token that should be dead getting a 401 is
/// fine, a token that should be good getting a 401 is a permanent "random
/// logout", and the server's own trouble must never come out as a 401.
/// </summary>
public class RevocableSessionsPipelineTests : IDisposable
{
    private const string Password = "Blue-Line-Pass-7";

    private readonly SessionApiFactory _factory = new() { ExpiryMinutes = "525600" };
    private readonly HttpClient _client;

    public RevocableSessionsPipelineTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    #region Helpers

    private sealed record Account(Guid Id, string Email, string Token);

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? token = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (token != null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }
        return await _client.SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<Account> Register(string? email = null)
    {
        email ??= $"{Guid.NewGuid():N}@example.test";
        var response = await Send(HttpMethod.Post, "/api/auth/register", body: new
        {
            email,
            password = Password,
            firstName = "Test",
            lastName = "Player"
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await Json(response);
        return new Account(json.GetProperty("user").GetProperty("id").GetGuid(), email, json.GetProperty("token").GetString()!);
    }

    /// <summary>A second sign-in to the same account, as from another device.</summary>
    private async Task<string> Login(string email, string password = Password)
    {
        var response = await Send(HttpMethod.Post, "/api/auth/login", body: new { email, password });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(response)).GetProperty("token").GetString()!;
    }

    /// <summary>An ordinary authenticated request; 200 when the token is good.</summary>
    private async Task<HttpStatusCode> Me(string token) =>
        (await Send(HttpMethod.Get, "/api/users/me", token)).StatusCode;

    /// <summary>An admin-only request; 200 for an admin, 403 for anyone else.</summary>
    private async Task<HttpStatusCode> AdminStats(string token) =>
        (await Send(HttpMethod.Get, "/api/auth/admin/stats", token)).StatusCode;

    /// <summary>Edits the account straight in the database, the way a SQL console would: nothing is evicted.</summary>
    private Task EditInDatabase(Guid userId, Action<Models.Entities.User> edit) =>
        _factory.WithDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == userId);
            edit(user);
            await db.SaveChangesAsync();
        });

    private Task<Models.Entities.User> UserInDatabase(Guid userId) =>
        _factory.WithDatabase(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == userId));

    private void LetTheCacheExpire() =>
        _factory.Clock.Advance(AccountSessionCache.Lifetime + TimeSpan.FromSeconds(1));

    private static JwtSecurityToken Read(string token) => new JwtSecurityTokenHandler().ReadJwtToken(token);

    /// <summary>An account that is an admin before it ever makes a request.</summary>
    private async Task<Account> RegisterAdmin()
    {
        var admin = await Register();
        await EditInDatabase(admin.Id, u => u.Role = "Admin");
        return admin;
    }

    #endregion

    #region Tokens issued before this change keep working

    [Fact]
    public async Task ATokenWithNoVersionClaim_IsAccepted()
    {
        var account = await Register();
        var legacy = SessionApiFactory.LegacyToken(account.Id, account.Email, "Player");
        Read(legacy).Claims.Should().NotContain(c => c.Type == SessionClaims.TokenVersion);

        (await Me(legacy)).Should().Be(HttpStatusCode.OK);

        // ...and keeps being accepted, from the cache and after it expires
        (await Me(legacy)).Should().Be(HttpStatusCode.OK);
        LetTheCacheExpire();
        (await Me(legacy)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ATokenWithNoVersionClaim_IsEndedByAPasswordChangeLikeAnyOther()
    {
        var account = await Register();
        var legacy = SessionApiFactory.LegacyToken(account.Id, account.Email, "Player");

        var change = await Send(HttpMethod.Post, "/api/auth/change-password", legacy,
            new { currentPassword = Password, newPassword = "Red-Line-Pass-8" });

        change.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Me(legacy)).Should().Be(HttpStatusCode.Unauthorized);
    }

    #endregion

    #region New tokens

    [Fact]
    public async Task AFreshLogin_CarriesTheVersionClaimAndLastsTheConfiguredYear()
    {
        var account = await Register();

        var token = Read(await Login(account.Email));

        token.Claims.Single(c => c.Type == SessionClaims.TokenVersion).Value.Should().Be("0");
        token.Claims.Should().Contain(c => c.Type == "jti");
        token.ValidTo.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(525600), TimeSpan.FromMinutes(2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task NoTokenOrGarbage_Is401(string? token)
    {
        (await Me(token!)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ATokenForAnAccountThatDoesNotExist_Is401()
    {
        var token = SessionApiFactory.LegacyToken(Guid.NewGuid(), "nobody@example.test", "Admin");

        (await Me(token)).Should().Be(HttpStatusCode.Unauthorized);
        (await AdminStats(token)).Should().Be(HttpStatusCode.Unauthorized);
    }

    #endregion

    #region Change password

    [Fact]
    public async Task ChangePassword_EndsEveryEarlierToken_AndTheReturnedTokenWorks()
    {
        var account = await Register();
        var otherDevice = await Login(account.Email);
        (await Me(otherDevice)).Should().Be(HttpStatusCode.OK);

        var response = await Send(HttpMethod.Post, "/api/auth/change-password", account.Token,
            new { currentPassword = Password, newPassword = "Red-Line-Pass-8" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await Json(response);
        json.GetProperty("message").GetString().Should().Be("Password changed successfully");
        var fresh = json.GetProperty("token").GetString()!;

        (await Me(account.Token)).Should().Be(HttpStatusCode.Unauthorized, "the token that made the change is an earlier token");
        (await Me(otherDevice)).Should().Be(HttpStatusCode.Unauthorized, "other devices are signed out");
        (await Me(fresh)).Should().Be(HttpStatusCode.OK, "the returned token keeps this device signed in");
        Read(fresh).Claims.Single(c => c.Type == SessionClaims.TokenVersion).Value.Should().Be("1");

        // The old password is gone, the new one signs in
        (await Send(HttpMethod.Post, "/api/auth/login", body: new { email = account.Email, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Me(await Login(account.Email, "Red-Line-Pass-8"))).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ChangePassword_WithTheWrongCurrentPassword_Is400_AndSignsNobodyOut()
    {
        var account = await Register();
        var otherDevice = await Login(account.Email);

        var response = await Send(HttpMethod.Post, "/api/auth/change-password", account.Token,
            new { currentPassword = "not-my-password", newPassword = "Red-Line-Pass-8" });

        // A 401 here would make the app delete the saved login over a typo
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("message").GetString().Should().Be("Current password is incorrect");
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);
        (await Me(otherDevice)).Should().Be(HttpStatusCode.OK);
        (await UserInDatabase(account.Id)).TokenVersion.Should().Be(0);
    }

    [Fact]
    public async Task ChangePassword_ToOneThatIsTooShort_Is400_AndSignsNobodyOut()
    {
        var account = await Register();

        var response = await Send(HttpMethod.Post, "/api/auth/change-password", account.Token,
            new { currentPassword = Password, newPassword = "abc" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);
    }

    #endregion

    #region Password reset

    [Fact]
    public async Task PasswordResetByEmail_EndsEveryToken()
    {
        var account = await Register();
        var otherDevice = await Login(account.Email);
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);

        (await Send(HttpMethod.Post, "/api/auth/password-reset/request", body: new { email = account.Email }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var emailed = _factory.Emails.Sent.Single(e => e.To == account.Email).Text;
        var resetToken = Uri.UnescapeDataString(Regex.Match(emailed, @"token=([^\s]+)").Groups[1].Value);

        (await Me(account.Token)).Should().Be(HttpStatusCode.OK, "asking for a reset ends nothing");

        (await Send(HttpMethod.Post, "/api/auth/password-reset/confirm", body: new { newPassword = "BrandNew1!", token = resetToken }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await Me(account.Token)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(otherDevice)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(await Login(account.Email, "BrandNew1!"))).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AdminPasswordReset_EndsTheUsersTokens_ButNotTheAdmins()
    {
        var admin = await RegisterAdmin();
        var account = await Register();
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);

        var response = await Send(HttpMethod.Post, $"/api/auth/admin/reset-password/{account.Id}", admin.Token);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var temporaryPassword = (await Json(response)).GetProperty("temporaryPassword").GetString()!;
        (await Me(account.Token)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(admin.Token)).Should().Be(HttpStatusCode.OK);
        (await Me(await Login(account.Email, temporaryPassword))).Should().Be(HttpStatusCode.OK);
    }

    #endregion

    #region Deactivation

    [Fact]
    public async Task DeletingTheAccount_EndsItsTokensAtOnce()
    {
        var account = await Register();
        var otherDevice = await Login(account.Email);
        (await Me(otherDevice)).Should().Be(HttpStatusCode.OK);

        (await Send(HttpMethod.Delete, "/api/users/me", account.Token)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Me(account.Token)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(otherDevice)).Should().Be(HttpStatusCode.Unauthorized);

        // The app's own logout call follows the delete and is refused like any other
        (await Send(HttpMethod.Post, "/api/auth/logout", account.Token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task DeactivatingTheAccountInTheDatabase_EndsItsTokensWithinTheCacheLifetime()
    {
        var account = await Register();
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);

        await EditInDatabase(account.Id, u => u.IsActive = false);

        (await Me(account.Token)).Should().Be(HttpStatusCode.OK, "nothing told the API, so the cached copy is still in use");
        LetTheCacheExpire();
        (await Me(account.Token)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ADeactivatedAccountsToken_IsRefusedOnEveryEndpoint()
    {
        var admin = await RegisterAdmin();
        (await AdminStats(admin.Token)).Should().Be(HttpStatusCode.OK);
        (await Send(HttpMethod.Delete, "/api/users/me", admin.Token)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await AdminStats(admin.Token)).Should().Be(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Get, "/api/notifications", admin.Token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Get, "/api/users/me/registrations", admin.Token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Post, "/api/organizations", admin.Token, new { name = "Should not exist" }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    #endregion

    #region Logout

    [Fact]
    public async Task Logout_Is204_EndsOnlyThatToken_AndClearsThePushToken()
    {
        var account = await Register();
        var phone = account.Token;
        var tablet = await Login(account.Email);
        (await Send(HttpMethod.Put, "/api/users/me/push-token", phone, new { pushToken = "ExponentPushToken[pipeline-test]" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Me(tablet)).Should().Be(HttpStatusCode.OK);

        // Exactly what every app version sends: the bearer token and no body
        var response = await Send(HttpMethod.Post, "/api/auth/logout", phone);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Me(phone)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(tablet)).Should().Be(HttpStatusCode.OK, "logging out one device must not sign out another");

        var user = await UserInDatabase(account.Id);
        user.PushToken.Should().BeNull();
        user.TokenVersion.Should().Be(0);

        var revoked = await _factory.WithDatabase(db => db.RevokedTokens.AsNoTracking().SingleAsync());
        revoked.Jti.Should().Be(Read(phone).Id);
        revoked.UserId.Should().Be(account.Id);
        revoked.ExpiresAt.Should().BeCloseTo(Read(phone).ValidTo, TimeSpan.FromSeconds(1),
            "the row is kept exactly as long as the token would have lived");
    }

    [Fact]
    public async Task Logout_StaysInForceAfterTheCacheExpires()
    {
        var account = await Register();
        var tablet = await Login(account.Email);
        await Send(HttpMethod.Post, "/api/auth/logout", account.Token);

        LetTheCacheExpire();

        (await Me(account.Token)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(tablet)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_OfATokenIssuedBeforeThisChange_Works()
    {
        var account = await Register();
        var legacy = SessionApiFactory.LegacyToken(account.Id, account.Email, "Player");

        (await Send(HttpMethod.Post, "/api/auth/logout", legacy)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await Me(legacy)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_WithNoTokenOrAnAlreadyEndedOne_Is401()
    {
        var account = await Register();
        await Send(HttpMethod.Post, "/api/auth/logout", account.Token);

        (await Send(HttpMethod.Post, "/api/auth/logout")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Post, "/api/auth/logout", account.Token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SigningInAgainAfterLogout_Works()
    {
        var account = await Register();
        await Send(HttpMethod.Post, "/api/auth/logout", account.Token);

        (await Me(await Login(account.Email))).Should().Be(HttpStatusCode.OK);
    }

    #endregion

    #region Roles come from the account, not the token

    [Fact]
    public async Task APromotedUser_GainsAccessOnTheVeryNextRequestWithTheSameToken()
    {
        var admin = await RegisterAdmin();
        var account = await Register();
        (await AdminStats(account.Token)).Should().Be(HttpStatusCode.Forbidden);

        var promote = await Send(HttpMethod.Put, $"/api/auth/admin/users/{account.Id}/role", admin.Token, new { role = "Admin" });

        promote.StatusCode.Should().Be(HttpStatusCode.OK);
        (await AdminStats(account.Token)).Should().Be(HttpStatusCode.OK);
        Read(account.Token).Claims.Should().Contain(c => c.Value == "Player", "the token itself still says Player");
    }

    [Fact]
    public async Task ADemotedUser_LosesAccessOnTheVeryNextRequestWithTheSameToken()
    {
        var admin = await RegisterAdmin();
        var account = await Register();
        await EditInDatabase(account.Id, u => u.Role = "Admin");
        var token = await Login(account.Email);
        Read(token).Claims.Should().Contain(c => c.Value == "Admin", "this token was issued to an admin");
        (await AdminStats(token)).Should().Be(HttpStatusCode.OK);

        var demote = await Send(HttpMethod.Put, $"/api/auth/admin/users/{account.Id}/role", admin.Token, new { role = "Player" });

        demote.StatusCode.Should().Be(HttpStatusCode.OK);
        (await AdminStats(token)).Should().Be(HttpStatusCode.Forbidden);
        (await Me(token)).Should().Be(HttpStatusCode.OK, "a role change signs nobody out");
    }

    [Fact]
    public async Task ADemotedPlayer_CanNoLongerCreateAnOrganization_AndAPromotedOneCan()
    {
        var admin = await RegisterAdmin();
        var account = await Register();
        var organization = new { name = "Pipeline Test Org" };
        (await Send(HttpMethod.Post, "/api/organizations", account.Token, organization))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await Send(HttpMethod.Put, $"/api/auth/admin/users/{account.Id}/role", admin.Token, new { role = "Organizer" });
        (await Send(HttpMethod.Post, "/api/organizations", account.Token, organization))
            .StatusCode.Should().Be(HttpStatusCode.Created);

        await Send(HttpMethod.Put, $"/api/auth/admin/users/{account.Id}/role", admin.Token, new { role = "Player" });
        (await Send(HttpMethod.Post, "/api/organizations", account.Token, new { name = "Pipeline Test Org 2" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ARoleChangedInTheDatabase_IsHonouredWithinTheCacheLifetime_WithoutSigningInAgain()
    {
        var account = await Register();
        (await AdminStats(account.Token)).Should().Be(HttpStatusCode.Forbidden);

        await EditInDatabase(account.Id, u => u.Role = "Admin");
        LetTheCacheExpire();

        (await AdminStats(account.Token)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ATokenThatClaimsAdmin_ForAnAccountThatIsNot_GetsNoAdminAccess()
    {
        var account = await Register();
        var claimsAdmin = SessionApiFactory.LegacyToken(account.Id, account.Email, "Admin");

        (await AdminStats(claimsAdmin)).Should().Be(HttpStatusCode.Forbidden);
    }

    #endregion

    #region The server's own trouble is never a 401

    [Fact]
    public async Task WhenTheAccountLookupFails_TheAnswerIs503_Not401_AndTheTokenIsUnharmed()
    {
        var account = await Register();
        _factory.LookupFault.Exception = new TimeoutException("database unreachable");

        var response = await Send(HttpMethod.Get, "/api/users/me", account.Token);

        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        ((int)response.StatusCode).Should().BeInRange(500, 599);
        (await Json(response)).GetProperty("message").GetString().Should().NotBeNullOrEmpty();
        (await response.Content.ReadAsStringAsync()).Should().NotContain("database unreachable", "internal errors are not echoed");

        _factory.LookupFault.Exception = null;
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK, "the same token works once the database is back");
    }

    [Fact]
    public async Task WhenTheAccountLookupFails_EveryAuthenticatedEndpointAnswers503()
    {
        var admin = await RegisterAdmin();
        _factory.LookupFault.Exception = new InvalidOperationException("connection pool exhausted");

        (await AdminStats(admin.Token)).Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Send(HttpMethod.Get, "/api/notifications/unread-count", admin.Token)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Send(HttpMethod.Post, "/api/auth/logout", admin.Token)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Send(HttpMethod.Post, "/api/auth/change-password", admin.Token, new { currentPassword = Password, newPassword = "Red-Line-Pass-8" }))
            .StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        // Nothing was done while the server could not tell who was asking
        _factory.LookupFault.Exception = null;
        (await Me(admin.Token)).Should().Be(HttpStatusCode.OK);
        (await _factory.WithDatabase(db => db.RevokedTokens.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task WhenTheLookupFailsAfterTheCacheExpired_ItIsStill503_AndTheTokenStillWorksAfterwards()
    {
        var account = await Register();
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);

        _factory.LookupFault.Exception = new TimeoutException("database unreachable");
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK, "a cached copy is still within its lifetime");
        LetTheCacheExpire();
        (await Me(account.Token)).Should().Be(HttpStatusCode.ServiceUnavailable);

        _factory.LookupFault.Exception = null;
        (await Me(account.Token)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ATokenThatIsBadOnItsFace_Is401_EvenWhileTheLookupIsFailing()
    {
        // No lookup is needed to know these are no good, so none is attempted
        _factory.LookupFault.Exception = new TimeoutException("database unreachable");
        var expired = SessionApiFactory.LegacyToken(Guid.NewGuid(), "x@example.test", "Player", TimeSpan.FromMinutes(-10));

        (await Me(expired)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me("not-a-token")).Should().Be(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Get, "/api/users/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    #endregion

    #region A 401 is only ever about the token

    [Fact]
    public async Task ManagingSomeoneElsesTournamentBracket_Is403_Not401()
    {
        var owner = await Register();
        var stranger = await Register();
        var created = await Send(HttpMethod.Post, "/api/tournaments", owner.Token, new
        {
            name = "Pipeline Test Cup",
            format = "SingleElimination",
            teamFormation = "OrganizerAssigned",
            startDate = DateTime.UtcNow.AddDays(30),
            endDate = DateTime.UtcNow.AddDays(31),
            registrationDeadline = DateTime.UtcNow.AddDays(20),
            maxTeams = 4
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var tournamentId = (await Json(created)).GetProperty("id").GetGuid();

        // The stranger is signed in perfectly well; they just may not do this.
        // A 401 here would make their app delete its saved login.
        (await Send(HttpMethod.Post, $"/api/tournaments/{tournamentId}/generate-bracket", stranger.Token))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Send(HttpMethod.Delete, $"/api/tournaments/{tournamentId}/bracket", stranger.Token))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Me(stranger.Token)).Should().Be(HttpStatusCode.OK);
    }

    #endregion
}

/// <summary>A bad token lifetime must stop the app at startup, with a message that names the setting.</summary>
public class JwtLifetimeStartupTests
{
    [Theory]
    [InlineData("7 days")]
    [InlineData("0")]
    [InlineData("-60")]
    public void AnUnusableExpiryMinutes_FailsStartupWithAClearMessage(string value)
    {
        using var factory = new SessionApiFactory { ExpiryMinutes = value };

        var act = () => factory.CreateClient();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Jwt:ExpiryMinutes*")
            .WithMessage($"*\"{value}\"*");
    }

    [Fact]
    public async Task WithNoOverride_TheShippedDefaultIsOneYear()
    {
        using var factory = new SessionApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = $"{Guid.NewGuid():N}@example.test",
            password = "Blue-Line-Pass-7",
            firstName = "Test",
            lastName = "Player"
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var token = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
        new JwtSecurityTokenHandler().ReadJwtToken(token).ValidTo
            .Should().BeCloseTo(DateTime.UtcNow.AddDays(365), TimeSpan.FromMinutes(2));
    }
}
