using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BHMHockey.Api.Tests.Pipeline;

/// <summary>
/// Confirming the email address at sign-up, through the real application.
///
/// What must hold: a new account can look but not act until the address is
/// confirmed; accounts that already existed are never held up; a refusal is a
/// 403 with a message (never a 401, which signs the phone out); opening the
/// emailed link confirms nothing until its button is pressed; and a deleted
/// account only comes back for whoever receives its email.
/// </summary>
public class EmailConfirmationPipelineTests : IDisposable
{
    private const string Password = "Blue-Line-Pass-7";

    private readonly SessionApiFactory _factory = new() { RequireEmailConfirmation = true };
    private readonly HttpClient _client;

    public EmailConfirmationPipelineTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    #region Helpers

    private sealed record Account(Guid Id, string Email, string Token, bool EmailVerified);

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

    private static async Task<string> Message(HttpResponseMessage response) =>
        (await Json(response)).GetProperty("message").GetString()!;

    private Task<HttpResponseMessage> SignUp(string email) =>
        Send(HttpMethod.Post, "/api/auth/register", body: new
        {
            email,
            password = Password,
            firstName = "Test",
            lastName = "Player"
        });

    private async Task<Account> Register(string? email = null)
    {
        email ??= $"{Guid.NewGuid():N}@example.test";
        var response = await SignUp(email);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await Json(response);
        var user = json.GetProperty("user");
        return new Account(user.GetProperty("id").GetGuid(), email, json.GetProperty("token").GetString()!,
            user.GetProperty("emailVerified").GetBoolean());
    }

    private async Task<bool> MeSaysVerified(string token)
    {
        var response = await Send(HttpMethod.Get, "/api/users/me", token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(response)).GetProperty("emailVerified").GetBoolean();
    }

    /// <summary>Something only a confirmed account may do. The game does not exist, so a confirmed account gets a 4xx that is not the gate's 403.</summary>
    private Task<HttpResponseMessage> TryToJoinAGame(string token) =>
        Send(HttpMethod.Post, $"/api/events/{Guid.NewGuid()}/register", token, new { });

    private string LatestEmailTo(string email) => _factory.Emails.Sent.Last(e => e.To == email).Text;

    private static string CodeIn(string emailText) => Regex.Match(emailText, @"\b(\d{6})\b").Groups[1].Value;

    private static string LinkTokenIn(string emailText) =>
        Uri.UnescapeDataString(Regex.Match(emailText, @"token=([^\s]+)").Groups[1].Value);

    private Task<HttpResponseMessage> PressConfirmOnThePage(string linkToken) =>
        _client.PostAsync("/api/auth/email-verification/confirm-link",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = linkToken }));

    private async Task Confirm(Account account)
    {
        var response = await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", account.Token,
            new { code = CodeIn(LatestEmailTo(account.Email)) });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    #endregion

    #region Signing up

    [Fact]
    public async Task SigningUp_CreatesAnUnconfirmedAccount_AndEmailsALinkAndACode()
    {
        var account = await Register();

        account.EmailVerified.Should().BeFalse();
        (await MeSaysVerified(account.Token)).Should().BeFalse();

        var email = _factory.Emails.Sent.Single(e => e.To == account.Email).Text;
        CodeIn(email).Should().MatchRegex(@"^\d{6}$");
        email.Should().Contain("/api/auth/email-verification/confirm?token=");

        // Nothing that could confirm the address is stored in the clear
        var stored = await _factory.WithDatabase(db => db.EmailVerificationTokens.AsNoTracking().SingleAsync(t => t.UserId == account.Id));
        stored.CodeHash.Should().NotContain(CodeIn(email));
        stored.TokenHash.Should().NotBe(LinkTokenIn(email));
    }

    [Fact]
    public async Task LoggingIn_BeforeConfirming_Works_AndSaysTheAddressIsUnconfirmed()
    {
        var account = await Register();

        var login = await Send(HttpMethod.Post, "/api/auth/login", body: new { email = account.Email, password = Password });

        login.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(login)).GetProperty("user").GetProperty("emailVerified").GetBoolean().Should().BeFalse();
    }

    #endregion

    #region What an unconfirmed account may do

    [Fact]
    public async Task AnUnconfirmedAccount_CanLookAround_AndManageItself()
    {
        var account = await Register();

        (await Send(HttpMethod.Get, "/api/events", account.Token)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send(HttpMethod.Get, "/api/organizations", account.Token)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send(HttpMethod.Get, "/api/notifications", account.Token)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Send(HttpMethod.Put, "/api/users/me", account.Token, new { firstName = "Renamed" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send(HttpMethod.Put, "/api/users/me/push-token", account.Token, new { pushToken = "ExponentPushToken[abc]" }))
            .StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        (await Send(HttpMethod.Put, $"/api/notifications/{Guid.NewGuid()}/read", account.Token))
            .StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        (await Send(HttpMethod.Post, "/api/auth/logout", account.Token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AnUnconfirmedAccount_IsRefusedEverythingElse_With403AndAReason_Never401()
    {
        var account = await Register();

        var attempts = new[]
        {
            await TryToJoinAGame(account.Token),
            await Send(HttpMethod.Post, "/api/organizations", account.Token, new { name = "Squatters HC" }),
            await Send(HttpMethod.Post, $"/api/organizations/{Guid.NewGuid()}/subscribe", account.Token),
            await Send(HttpMethod.Delete, $"/api/events/{Guid.NewGuid()}/register", account.Token),
        };

        foreach (var attempt in attempts)
        {
            attempt.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var json = await Json(attempt);
            json.GetProperty("message").GetString().Should().Be(EmailVerificationGate.Message);
            json.GetProperty("code").GetString().Should().Be("email_not_verified");
        }

        // Still signed in afterwards
        (await MeSaysVerified(account.Token)).Should().BeFalse();
    }

    [Fact]
    public async Task AnAccountThatAlreadyExisted_IsNeverHeldUp()
    {
        // As the migration leaves every existing account: confirmed
        var account = await Register();
        await _factory.WithDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == account.Id);
            user.EmailVerifiedAt = user.CreatedAt;
            await db.SaveChangesAsync();
        });
        var tokenFromAnInstalledApp = SessionApiFactory.LegacyToken(account.Id, account.Email, "Player");

        (await TryToJoinAGame(tokenFromAnInstalledApp)).StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        (await MeSaysVerified(tokenFromAnInstalledApp)).Should().BeTrue();
    }

    [Theory]
    [InlineData("GET", "/api/events", true)]
    [InlineData("GET", "/api/users/me/registrations", true)]
    [InlineData("POST", "/api/auth/logout", true)]
    [InlineData("POST", "/api/auth/change-password", true)]
    [InlineData("POST", "/api/auth/email-verification/confirm", true)]
    [InlineData("PUT", "/api/users/me", true)]
    [InlineData("DELETE", "/api/users/me", true)]
    [InlineData("PUT", "/api/users/me/push-token", true)]
    [InlineData("PUT", "/api/notifications/read-all", true)]
    [InlineData("PUT", "/API/Users/Me", true)]
    [InlineData("POST", "/api/events", false)]
    [InlineData("POST", "/api/events/7f1c/register", false)]
    [InlineData("POST", "/api/organizations", false)]
    [InlineData("PATCH", "/api/users/me/badges/order", false)]
    [InlineData("POST", "/api/authentic", false)]
    [InlineData("PUT", "/api/users/mentions", false)]
    public void TheGate_AllowsReadsAndSelfService_AndNothingElse(string method, string path, bool allowed)
    {
        EmailVerificationGate.IsAllowedBeforeVerification(method, new PathString(path)).Should().Be(allowed);
    }

    #endregion

    #region Confirming

    [Fact]
    public async Task TheCodeFromTheEmail_ConfirmsTheAddress_AndTheAccountCanActAtOnce()
    {
        var account = await Register();
        (await TryToJoinAGame(account.Token)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var response = await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", account.Token,
            new { code = CodeIn(LatestEmailTo(account.Email)) });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(response)).GetProperty("emailVerified").GetBoolean().Should().BeTrue();
        (await MeSaysVerified(account.Token)).Should().BeTrue();
        // No waiting for a cache: the very next request goes through
        (await TryToJoinAGame(account.Token)).StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AWrongCode_Is400_AndAfterFiveGuessesEvenTheRightCodeIsDead()
    {
        var account = await Register();
        var rightCode = CodeIn(LatestEmailTo(account.Email));
        var wrongCode = rightCode == "000000" ? "000001" : "000000";

        for (var i = 0; i < 5; i++)
        {
            var wrong = await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", account.Token, new { code = wrongCode });
            wrong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Message(wrong)).Should().Be(EmailVerificationService.InvalidMessage);
        }

        (await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", account.Token, new { code = rightCode }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MeSaysVerified(account.Token)).Should().BeFalse();
    }

    [Fact]
    public async Task SomeoneElsesCode_DoesNotConfirmMyAddress()
    {
        var mine = await Register();
        var theirs = await Register();

        var response = await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", mine.Token,
            new { code = CodeIn(LatestEmailTo(theirs.Email)) });

        // (One in a million that the two codes are equal; the emails are per account either way)
        if (CodeIn(LatestEmailTo(theirs.Email)) != CodeIn(LatestEmailTo(mine.Email)))
        {
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await MeSaysVerified(mine.Token)).Should().BeFalse();
        }
        (await MeSaysVerified(theirs.Token)).Should().BeFalse();
    }

    [Fact]
    public async Task OpeningTheLink_ConfirmsNothing_PressingItsButtonDoes()
    {
        var account = await Register();
        var linkToken = LinkTokenIn(LatestEmailTo(account.Email));

        // What a mail scanner does: fetch the link
        var page = await _client.GetAsync($"/api/auth/email-verification/confirm?token={Uri.EscapeDataString(linkToken)}");

        page.StatusCode.Should().Be(HttpStatusCode.OK);
        page.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        var html = await page.Content.ReadAsStringAsync();
        html.Should().Contain("Confirm my email").And.Contain("action=\"confirm-link\"");
        html.Should().NotContain("<script");
        page.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("default-src 'none'");
        (await MeSaysVerified(account.Token)).Should().BeFalse("opening the link must not confirm anything");

        var pressed = await PressConfirmOnThePage(linkToken);

        pressed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await pressed.Content.ReadAsStringAsync()).Should().Contain("Email confirmed");
        (await MeSaysVerified(account.Token)).Should().BeTrue();
        (await TryToJoinAGame(account.Token)).StatusCode.Should().NotBe(HttpStatusCode.Forbidden);

        // The link is spent: its page now says so and offers no button
        var again = await _client.GetAsync($"/api/auth/email-verification/confirm?token={Uri.EscapeDataString(linkToken)}");
        (await again.Content.ReadAsStringAsync()).Should().Contain("no longer works").And.NotContain("<form");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-real-token")]
    [InlineData("\"><script>alert(1)</script>")]
    public async Task AMadeUpLink_ConfirmsNothing_AndIsNotEchoedBack(string token)
    {
        var account = await Register();

        var page = await _client.GetAsync($"/api/auth/email-verification/confirm?token={Uri.EscapeDataString(token)}");
        var pressed = await PressConfirmOnThePage(token);

        (await page.Content.ReadAsStringAsync()).Should().Contain("no longer works").And.NotContain("<script");
        pressed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await pressed.Content.ReadAsStringAsync()).Should().NotContain("<script");
        (await MeSaysVerified(account.Token)).Should().BeFalse();
    }

    [Fact]
    public async Task AnExpiredEmail_NoLongerConfirms()
    {
        var account = await Register();
        var email = LatestEmailTo(account.Email);
        await _factory.WithDatabase(async db =>
        {
            var row = await db.EmailVerificationTokens.SingleAsync(t => t.UserId == account.Id);
            row.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        });

        (await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", account.Token, new { code = CodeIn(email) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PressConfirmOnThePage(LinkTokenIn(email))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MeSaysVerified(account.Token)).Should().BeFalse();
    }

    #endregion

    #region Asking for a new email

    [Fact]
    public async Task ANewEmail_ReplacesTheOldOne_AndOnlyAFewCanBeAskedFor()
    {
        var account = await Register();
        var firstCode = CodeIn(LatestEmailTo(account.Email));

        var resend = await Send(HttpMethod.Post, "/api/auth/email-verification/send", account.Token);

        resend.StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Emails.Sent.Count(e => e.To == account.Email).Should().Be(2);
        var secondCode = CodeIn(LatestEmailTo(account.Email));
        if (firstCode != secondCode)
        {
            (await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", account.Token, new { code = firstCode }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest, "only the newest email works");
        }

        // Sign-up's email plus two more is the limit for a while
        (await Send(HttpMethod.Post, "/api/auth/email-verification/send", account.Token)).StatusCode.Should().Be(HttpStatusCode.OK);
        var tooMany = await Send(HttpMethod.Post, "/api/auth/email-verification/send", account.Token);
        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(tooMany)).Should().Be(EmailVerificationService.TooManyEmailsMessage);
        _factory.Emails.Sent.Count(e => e.To == account.Email).Should().Be(3);

        // The newest one still works
        await Confirm(account);
        (await MeSaysVerified(account.Token)).Should().BeTrue();
    }

    [Fact]
    public async Task AskingAgainOnceConfirmed_SendsNothing()
    {
        var account = await Register();
        await Confirm(account);
        var sentBefore = _factory.Emails.Sent.Count;

        var response = await Send(HttpMethod.Post, "/api/auth/email-verification/send", account.Token);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(response)).GetProperty("emailVerified").GetBoolean().Should().BeTrue();
        _factory.Emails.Sent.Count.Should().Be(sentBefore);
    }

    [Fact]
    public async Task TheConfirmationEndpoints_NeedALogin()
    {
        (await Send(HttpMethod.Post, "/api/auth/email-verification/send")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Post, "/api/auth/email-verification/confirm", body: new { code = "123456" }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    #endregion

    #region Password reset proves the same thing

    [Fact]
    public async Task ResettingThePasswordByEmail_AlsoConfirmsTheAddress()
    {
        var account = await Register();

        await Send(HttpMethod.Post, "/api/auth/password-reset/request", body: new { email = account.Email });
        var resetToken = LinkTokenIn(LatestEmailTo(account.Email));
        (await Send(HttpMethod.Post, "/api/auth/password-reset/confirm", body: new { newPassword = "BrandNew1!", token = resetToken }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var login = await Send(HttpMethod.Post, "/api/auth/login", body: new { email = account.Email, password = "BrandNew1!" });
        (await Json(login)).GetProperty("user").GetProperty("emailVerified").GetBoolean().Should().BeTrue();
    }

    #endregion

    #region An admin confirms an address by hand

    private const string AdminConfirm = "/api/auth/admin/confirm-email";

    private async Task<Account> AnOrganizationAdmin()
    {
        var admin = await Register();
        await Confirm(admin);
        await _factory.WithDatabase(async db =>
        {
            var organization = new BHMHockey.Api.Models.Entities.Organization { Name = "Test Club", CreatorId = admin.Id };
            db.Organizations.Add(organization);
            db.OrganizationAdmins.Add(new BHMHockey.Api.Models.Entities.OrganizationAdmin
            {
                OrganizationId = organization.Id,
                UserId = admin.Id
            });
            await db.SaveChangesAsync();
        });
        return admin;
    }

    [Fact]
    public async Task AnOrganizationAdmin_CanConfirmAnAccount_ThatNeverGotItsEmail()
    {
        var admin = await AnOrganizationAdmin();
        var stuck = await Register();
        (await TryToJoinAGame(stuck.Token)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Capitals and stray spaces must not matter, as at login
        var response = await Send(HttpMethod.Post, AdminConfirm, admin.Token, new { email = $"  {stuck.Email.ToUpperInvariant()} " });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await Json(response);
        json.GetProperty("emailVerified").GetBoolean().Should().BeTrue();
        json.GetProperty("alreadyConfirmed").GetBoolean().Should().BeFalse();
        json.GetProperty("confirmationEmailsAttempted").GetInt32().Should().Be(1);
        json.GetProperty("lastConfirmationEmailAt").ValueKind.Should().Be(JsonValueKind.String);

        // Takes effect at once, on the token the person already has
        (await MeSaysVerified(stuck.Token)).Should().BeTrue();
        (await TryToJoinAGame(stuck.Token)).StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ConfirmingByHand_Twice_SaysItWasAlreadyDone()
    {
        var admin = await AnOrganizationAdmin();
        var stuck = await Register();
        (await Send(HttpMethod.Post, AdminConfirm, admin.Token, new { email = stuck.Email })).StatusCode.Should().Be(HttpStatusCode.OK);

        var again = await Send(HttpMethod.Post, AdminConfirm, admin.Token, new { email = stuck.Email });

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(again)).GetProperty("alreadyConfirmed").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task SomeoneWhoIsNotAnAdmin_CannotConfirmAnyone()
    {
        var player = await Register();
        await Confirm(player);
        var stuck = await Register();

        var response = await Send(HttpMethod.Post, AdminConfirm, player.Token, new { email = stuck.Email });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await MeSaysVerified(stuck.Token)).Should().BeFalse();
    }

    [Fact]
    public async Task AnUnconfirmedAccount_CannotConfirmItself_OrAnyoneElse()
    {
        var stuck = await Register();
        var other = await Register();

        (await Send(HttpMethod.Post, AdminConfirm, stuck.Token, new { email = stuck.Email })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Send(HttpMethod.Post, AdminConfirm, stuck.Token, new { email = other.Email })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Send(HttpMethod.Post, AdminConfirm, body: new { email = other.Email })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await MeSaysVerified(stuck.Token)).Should().BeFalse();
        (await MeSaysVerified(other.Token)).Should().BeFalse();
    }

    [Fact]
    public async Task AnAdmin_CannotConfirmTheirOwnAddressByHand()
    {
        // An admin added to an organization before confirming their own email
        var admin = await Register();
        await _factory.WithDatabase(async db =>
        {
            var organization = new BHMHockey.Api.Models.Entities.Organization { Name = "Test Club", CreatorId = admin.Id };
            db.Organizations.Add(organization);
            db.OrganizationAdmins.Add(new BHMHockey.Api.Models.Entities.OrganizationAdmin { OrganizationId = organization.Id, UserId = admin.Id });
            await db.SaveChangesAsync();
        });

        var response = await Send(HttpMethod.Post, AdminConfirm, admin.Token, new { email = admin.Email });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Contain("your own");
        (await MeSaysVerified(admin.Token)).Should().BeFalse();
    }

    [Fact]
    public async Task AnAddressNoAccountUses_IsA404_WithAMessage()
    {
        var admin = await AnOrganizationAdmin();

        foreach (var email in new[] { "nobody@example.test", "", "   " })
        {
            var response = await Send(HttpMethod.Post, AdminConfirm, admin.Token, new { email });
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await Message(response)).Should().Contain("No account uses that email address");
        }
    }

    [Fact]
    public async Task ADeletedAccount_IsNotConfirmedOrRestoredByHand()
    {
        var admin = await AnOrganizationAdmin();
        var deleted = await ADeletedAccount();

        var response = await Send(HttpMethod.Post, AdminConfirm, admin.Token, new { email = deleted.Email });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var stored = await _factory.WithDatabase(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == deleted.Id));
        stored.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task AfterConfirmingByHand_TheCodeAndLinkAlreadySent_ConfirmNothingMore()
    {
        var admin = await AnOrganizationAdmin();
        var stuck = await Register();
        var emailText = LatestEmailTo(stuck.Email);
        (await Send(HttpMethod.Post, AdminConfirm, admin.Token, new { email = stuck.Email })).StatusCode.Should().Be(HttpStatusCode.OK);

        var live = await _factory.WithDatabase(db => db.EmailVerificationTokens
            .CountAsync(t => t.UserId == stuck.Id && t.UsedAt == null && t.InvalidatedAt == null));
        live.Should().Be(0);

        // The page behind the old link reports it as spent rather than erroring
        var page = await _client.GetAsync($"/api/auth/email-verification/confirm?token={Uri.EscapeDataString(LinkTokenIn(emailText))}");
        page.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    #endregion

    #region A deleted account comes back only by email

    private async Task<Account> ADeletedAccount()
    {
        var account = await Register();
        await Confirm(account);
        (await Send(HttpMethod.Delete, "/api/users/me", account.Token)).StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.NoContent);
        return account;
    }

    [Fact]
    public async Task SigningUpWithADeletedAccountsEmail_HandsNothingOver_AndEmailsTheOwner()
    {
        var deleted = await ADeletedAccount();
        var sentBefore = _factory.Emails.Sent.Count;

        var response = await SignUp(deleted.Email);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var json = await Json(response);
        json.GetProperty("message").GetString().Should().Be(AccountRestoreEmailSentException.RestoreMessage);
        json.GetProperty("code").GetString().Should().Be(AccountRestoreEmailSentException.Code);
        json.TryGetProperty("token", out _).Should().BeFalse();

        // The account is exactly as it was: still deleted, old name, and the
        // password typed into the form does not open it
        var stored = await _factory.WithDatabase(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == deleted.Id));
        stored.IsActive.Should().BeFalse();
        (await Send(HttpMethod.Post, "/api/auth/login", body: new { email = deleted.Email, password = Password }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        _factory.Emails.Sent.Count.Should().Be(sentBefore + 1);
        LatestEmailTo(deleted.Email).Should().Contain("bring that account back");
    }

    [Fact]
    public async Task TheOwner_BringsTheAccountBack_FromThatEmail()
    {
        var deleted = await ADeletedAccount();
        await SignUp(deleted.Email);
        var restoreToken = LinkTokenIn(LatestEmailTo(deleted.Email));

        var confirm = await Send(HttpMethod.Post, "/api/auth/password-reset/confirm",
            body: new { newPassword = "BackAgain-55", token = restoreToken });

        confirm.StatusCode.Should().Be(HttpStatusCode.OK);
        var login = await Send(HttpMethod.Post, "/api/auth/login", body: new { email = deleted.Email, password = "BackAgain-55" });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var user = (await Json(login)).GetProperty("user");
        user.GetProperty("id").GetGuid().Should().Be(deleted.Id, "it is the same account, with its history");
        user.GetProperty("emailVerified").GetBoolean().Should().BeTrue();

        // The token it held before deletion stays dead
        (await Send(HttpMethod.Get, "/api/users/me", deleted.Token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TheCodeFromThatEmail_AlsoBringsItBack()
    {
        var deleted = await ADeletedAccount();
        await SignUp(deleted.Email);
        var code = CodeIn(LatestEmailTo(deleted.Email));

        (await Send(HttpMethod.Post, "/api/auth/password-reset/confirm",
            body: new { newPassword = "BackAgain-55", email = deleted.Email, code }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await Send(HttpMethod.Post, "/api/auth/login", body: new { email = deleted.Email, password = "BackAgain-55" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ForgotPassword_OnADeletedAccount_SendsOnlyTheNoAccountNote_AndRestoresNothing()
    {
        var deleted = await ADeletedAccount();
        var sentBefore = _factory.Emails.Messages.Count;

        (await Send(HttpMethod.Post, "/api/auth/password-reset/request", body: new { email = deleted.Email }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // One email: the same note any address without an account gets. Nothing
        // in it can reset a password or bring the account back.
        _factory.Emails.Messages.Count.Should().Be(sentBefore + 1);
        var note = _factory.Emails.Messages.Last();
        note.To.Should().Be(deleted.Email);
        note.Subject.Should().Be(PasswordResetService.NoAccountNoticeSubject);
        note.Text.Should().Contain("no BHM Hockey account uses it").And.Contain("Sign Up");
        (note.Text + note.Html).Should().NotContain("token=").And.NotMatchRegex(@"\d{6}");

        var stored = await _factory.WithDatabase(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == deleted.Id));
        stored.IsActive.Should().BeFalse();
        (await _factory.WithDatabase(db => db.PasswordResetTokens.CountAsync(t => t.UserId == deleted.Id))).Should().Be(0);

        // Signing up again is still what sends the owner the way back in
        (await SignUp(deleted.Email)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        LatestEmailTo(deleted.Email).Should().Contain("bring that account back");
    }

    [Fact]
    public async Task SendANewEmail_WhileBringingAnAccountBack_SendsTheRestoreEmailAgain_NotTheNoAccountNote()
    {
        var deleted = await ADeletedAccount();
        (await SignUp(deleted.Email)).StatusCode.Should().Be(HttpStatusCode.BadRequest); // starts the restore
        var firstCode = CodeIn(LatestEmailTo(deleted.Email));
        var sentBefore = _factory.Emails.Messages.Count;

        // What the app's "Send a new email" does on the code screen
        (await Send(HttpMethod.Post, "/api/auth/password-reset/request", body: new { email = deleted.Email }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        _factory.Emails.Messages.Count.Should().Be(sentBefore + 1);
        var again = _factory.Emails.Messages.Last();
        again.Subject.Should().NotBe(PasswordResetService.NoAccountNoticeSubject);
        again.Text.Should().Contain("bring that account back");

        // The new email's code brings the account back; the old one is retired
        var newCode = CodeIn(again.Text);
        (await Send(HttpMethod.Post, "/api/auth/password-reset/confirm",
            body: new { email = deleted.Email, code = firstCode == newCode ? "000000" : firstCode, newPassword = "BrandNew1!-Skate" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Post, "/api/auth/password-reset/confirm",
            body: new { email = deleted.Email, code = newCode, newPassword = "BrandNew1!-Skate" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await _factory.WithDatabase(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == deleted.Id));
        stored.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task RepeatedSignUps_WithADeletedAccountsEmail_CannotFloodItsInbox()
    {
        var deleted = await ADeletedAccount();
        var sentBefore = _factory.Emails.Sent.Count;

        for (var i = 0; i < 6; i++)
        {
            (await SignUp(deleted.Email)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        (_factory.Emails.Sent.Count - sentBefore).Should().Be(3);
    }

    #endregion
}

/// <summary>EmailVerification:Required=false - the switch for when email delivery is down.</summary>
public class EmailConfirmationSwitchedOffTests : IDisposable
{
    private readonly SessionApiFactory _factory = new() { RequireEmailConfirmation = false };
    private readonly HttpClient _client;

    public EmailConfirmationSwitchedOffTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task SigningUp_SendsNoEmail_AndTheAccountCanActStraightAway()
    {
        var email = $"{Guid.NewGuid():N}@example.test";
        var response = await _client.PostAsJsonAsync("/api/auth/register",
            new { email, password = "Blue-Line-Pass-7", firstName = "Test", lastName = "Player" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        json.GetProperty("user").GetProperty("emailVerified").GetBoolean().Should().BeTrue();
        _factory.Emails.Sent.Should().BeEmpty();

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/events/{Guid.NewGuid()}/register") { Content = JsonContent.Create(new { }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", json.GetProperty("token").GetString());
        (await _client.SendAsync(request)).StatusCode.Should().NotBe(HttpStatusCode.Forbidden);

        // Born confirmed, so switching confirmation on later does not strand it
        var stored = await _factory.WithDatabase(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email));
        stored.EmailVerifiedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task AnAccountLeftUnconfirmed_WhenTheSwitchGoesOff_IsNoLongerHeldUp()
    {
        var email = $"{Guid.NewGuid():N}@example.test";
        var response = await _client.PostAsJsonAsync("/api/auth/register",
            new { email, password = "Blue-Line-Pass-7", firstName = "Test", lastName = "Player" });
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var token = json.GetProperty("token").GetString();
        await _factory.WithDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == email);
            user.EmailVerifiedAt = null; // as if created while confirmation was on
            await db.SaveChangesAsync();
        });
        using (var scope = _factory.Services.CreateScope())
        {
            var stored = await _factory.WithDatabase(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email));
            scope.ServiceProvider.GetRequiredService<IAccountSessionService>().Evict(stored.Id);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/events/{Guid.NewGuid()}/register") { Content = JsonContent.Create(new { }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await _client.SendAsync(request)).StatusCode.Should().NotBe(HttpStatusCode.Forbidden);

        var me = new HttpRequestMessage(HttpMethod.Get, "/api/users/me");
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        JsonDocument.Parse(await (await _client.SendAsync(me)).Content.ReadAsStringAsync()).RootElement
            .GetProperty("emailVerified").GetBoolean().Should().BeTrue();
    }
}
