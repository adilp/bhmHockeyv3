using System.Net;
using System.Net.Http.Json;
using BHMHockey.Api.Controllers;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BHMHockey.Api.Tests.Pipeline;

/// <summary>
/// "Forgot Password" for an address nobody has an account with, through the
/// real application.
///
/// What must hold: the person typing learns nothing - the answer is the same,
/// byte for byte, as for a real account - while the address itself is emailed a
/// short note saying there is no account, so nobody waits for a reset email
/// that will never come. And because anyone can type anyone's address, the note
/// is rationed: once a day per address, a handful an hour in all, never to a
/// guest player's placeholder or to something that is not an email address.
///
/// (A deleted account gets the same note; that test sits with the other
/// deleted-account rules in EmailConfirmationPipelineTests.)
/// </summary>
public class NoAccountNoticePipelineTests : IDisposable
{
    private const string RequestPath = "/api/auth/password-reset/request";
    private const string Nobody = "nobody@example.test";

    private readonly SessionApiFactory _factory = new();
    private readonly HttpClient _client;

    public NoAccountNoticePipelineTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    #region Helpers

    /// <summary>Everything a phone receives: status line, headers and body.</summary>
    private sealed record Answer(HttpStatusCode Status, string Headers, byte[] Body);

    private async Task<Answer> AskToReset(string email)
    {
        var response = await _client.PostAsJsonAsync(RequestPath, new { email });
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(h => !h.Key.Equals("Date", StringComparison.OrdinalIgnoreCase))
            .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
            .Select(h => $"{h.Key}: {string.Join(",", h.Value)}");
        return new Answer(response.StatusCode, string.Join("\n", headers), await response.Content.ReadAsByteArrayAsync());
    }

    private static void ShouldBeTheUsualAnswer(Answer answer)
    {
        answer.Status.Should().Be(HttpStatusCode.OK);
        System.Text.Encoding.UTF8.GetString(answer.Body).Should().Be(
            "{\"message\":\"" + PasswordResetController.RequestAcknowledgement + "\"}");
    }

    private static void ShouldBeIdentical(Answer one, Answer other)
    {
        other.Status.Should().Be(one.Status);
        other.Headers.Should().Be(one.Headers);
        other.Body.Should().Equal(one.Body);
    }

    private async Task<string> ARealAccount()
    {
        var email = $"{Guid.NewGuid():N}@example.test";
        var response = await _client.PostAsJsonAsync("/api/auth/register",
            new { email, password = "Blue-Line-Pass-7", firstName = "Test", lastName = "Player" });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return email;
    }

    private List<(string To, string Subject, string Text, string Html)> Emails => _factory.Emails.Messages;

    private IEnumerable<(string To, string Subject, string Text, string Html)> Notes =>
        Emails.Where(e => e.Subject == PasswordResetService.NoAccountNoticeSubject);

    #endregion

    [Fact]
    public async Task AnAddressWithNoAccount_IsSentOneNote_AndTheAnswerIsTheSameAsForARealAccount()
    {
        var real = await ARealAccount();

        var forARealAccount = await AskToReset(real);
        var forNobody = await AskToReset(Nobody);

        ShouldBeTheUsualAnswer(forARealAccount);
        ShouldBeIdentical(forARealAccount, forNobody);

        var note = Emails.Should().ContainSingle(e => e.To == Nobody).Which;
        note.Subject.Should().Be(PasswordResetService.NoAccountNoticeSubject);
        Emails.Should().HaveCount(2, "the real account's reset email, and the note");
    }

    [Fact]
    public async Task TheNote_SaysWhatToDo_AndCarriesNoLinkAndNoCode()
    {
        await AskToReset(Nobody);

        var note = Notes.Should().ContainSingle().Which;
        foreach (var body in new[] { note.Text, note.Html })
        {
            body.Should().Contain("no BHM Hockey account uses it");
            body.Should().Contain("different email address");
            body.Should().Contain("Sign Up");
            body.Should().Contain("If it wasn't you, you can ignore this email");

            body.Should().NotContain("token=").And.NotContain("http").And.NotContain("href");
            body.Should().NotMatchRegex(@"\d{6}", "nothing in it may look like a reset code");
            body.Should().NotContain(Nobody, "it does not repeat the address back");
        }
        (await _factory.WithDatabase(db => db.PasswordResetTokens.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task ARealAccount_StillGetsItsResetEmail_AndNoNote()
    {
        var real = await ARealAccount();

        ShouldBeTheUsualAnswer(await AskToReset(real));

        var email = Emails.Should().ContainSingle().Which;
        email.To.Should().Be(real);
        email.Subject.Should().Be("Reset your BHM Hockey password");
        email.Text.Should().Contain("token=").And.MatchRegex(@"\b\d{6}\b");
        Notes.Should().BeEmpty();
    }

    [Fact]
    public async Task AskingAgainForTheSameAddress_SendsNothingMore_AndAnswersTheSame()
    {
        var first = await AskToReset(Nobody);

        for (var i = 0; i < 5; i++)
        {
            ShouldBeIdentical(first, await AskToReset(Nobody));
        }

        Emails.Should().ContainSingle();
    }

    [Theory]
    [InlineData("NOBODY@EXAMPLE.TEST")]
    [InlineData("Nobody@Example.Test")]
    [InlineData("   nobody@example.test   ")]
    [InlineData("\tNoBody@example.TEST ")]
    public async Task CapitalsAndSurroundingSpaces_DoNotGetASecondNote(string typedDifferently)
    {
        var first = await AskToReset(Nobody);

        ShouldBeIdentical(first, await AskToReset(typedDifferently));

        Emails.Should().ContainSingle().Which.To.Should().Be(Nobody);
    }

    [Fact]
    public async Task OnlyAFewNotesAnHourGoOut_WhoeverTheyAreFor_AndRealResetsAreUnaffected()
    {
        const int cap = NoAccountNoticeSettings.DefaultMaxNoticesPerHour;
        var real = await ARealAccount();
        var usual = await AskToReset("nobody-0@example.test");

        for (var i = 1; i < cap + 5; i++)
        {
            ShouldBeIdentical(usual, await AskToReset($"nobody-{i}@example.test"));
        }

        Notes.Should().HaveCount(cap);
        Notes.Select(n => n.To).Should().OnlyHaveUniqueItems();
        Notes.Should().NotContain(n => n.To == $"nobody-{cap}@example.test");

        // The cap is on notes to strangers only
        ShouldBeIdentical(usual, await AskToReset(real));
        Emails.Should().ContainSingle(e => e.To == real).Which.Subject.Should().Be("Reset your BHM Hockey password");
    }

    [Fact]
    public async Task AGuestPlayersAddress_IsNeverWrittenTo()
    {
        // Guests are stored with a made-up address; one with a real-looking
        // address (an older record, say) must be left alone just the same
        await _factory.WithDatabase(async db =>
        {
            db.Users.Add(new User
            {
                Email = "ghost_0123456789abcdef@placeholder.bhmhockey", PasswordHash = "",
                FirstName = "Guest", LastName = "Skater", Role = "Player", IsGhostPlayer = true
            });
            db.Users.Add(new User
            {
                Email = "Guest.Skater@example.test", PasswordHash = "",
                FirstName = "Guest", LastName = "Skater", Role = "Player", IsGhostPlayer = true
            });
            await db.SaveChangesAsync();
        });

        ShouldBeTheUsualAnswer(await AskToReset("ghost_0123456789abcdef@placeholder.bhmhockey"));
        ShouldBeTheUsualAnswer(await AskToReset("guest.skater@EXAMPLE.test"));

        Emails.Should().BeEmpty();
        (await _factory.WithDatabase(db => db.PasswordResetTokens.CountAsync())).Should().Be(0);
    }

    [Theory]
    // Anything at the guest placeholder domain, account or not
    [InlineData("ghost_made_up@placeholder.bhmhockey")]
    [InlineData("Anyone@PLACEHOLDER.BHMHOCKEY")]
    [InlineData("anyone@mail.placeholder.bhmhockey")]
    // Not an email address
    [InlineData("not-an-email")]
    [InlineData("nobody@example")]
    [InlineData("@example.test")]
    [InlineData("nobody@@example.test")]
    [InlineData("no body@example.test")]
    [InlineData("nobody@example.test\r\nBcc: someone@example.test")]
    [InlineData("nobody@example.test, other@example.test")]
    public async Task APlaceholderOrMalformedAddress_IsNeverWrittenTo(string typed)
    {
        ShouldBeTheUsualAnswer(await AskToReset(typed));

        Emails.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAddressLongerThanAnAccountCanHave_IsNeverWrittenTo()
    {
        ShouldBeTheUsualAnswer(await AskToReset(new string('a', 250) + "@example.test"));

        Emails.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheEmailCannotBeSent_TheAnswerIsStillTheSame_AndALaterRequestGetsTheNote()
    {
        var real = await ARealAccount();
        var usual = await AskToReset(real);
        var sentBefore = Emails.Count;

        _factory.Emails.Failure = new InvalidOperationException("SMTP is not configured");
        ShouldBeIdentical(usual, await AskToReset(Nobody));
        Emails.Should().HaveCount(sentBefore);

        // Mail is back: the address was not used up by the attempt that failed
        _factory.Emails.Failure = null;
        ShouldBeIdentical(usual, await AskToReset(Nobody));
        Notes.Should().ContainSingle().Which.To.Should().Be(Nobody);
    }
}
