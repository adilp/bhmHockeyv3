using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Security;
using FluentAssertions;
using Xunit;

namespace BHMHockey.Api.Tests.Security;

/// <summary>
/// The rules for a NEW password, and for a sign-up. Each rule is tested from
/// both sides: what it refuses, and what it must keep letting through.
/// </summary>
public class PasswordPolicyTests
{
    private static readonly PasswordContext Jane = new("jane.gretzky99@example.test", "Jane", "Gretzky");

    // ---- length -----------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("        ")]
    [InlineData("x7#kQ2m")]          // 7 characters, otherwise excellent
    [InlineData("abc123")]
    public void ShorterThanEight_IsRefused_SayingSo(string? password)
    {
        PasswordPolicy.Check(password).Should().Be(PasswordPolicy.TooShortMessage);
        PasswordPolicy.TooShortMessage.Should().Contain("at least 8 characters");
    }

    [Fact]
    public void ExactlyEight_IsAccepted()
    {
        PasswordPolicy.Check("x7#kQ2mv").Should().BeNull();
    }

    [Fact]
    public void SeventyTwoBytes_IsAccepted_SeventyThreeIsNot()
    {
        var seventyTwo = string.Concat(Enumerable.Repeat("k7Qm3fXt9rWb", 6));           // 72 ASCII characters
        seventyTwo.Length.Should().Be(72);

        PasswordPolicy.Check(seventyTwo).Should().BeNull();
        PasswordPolicy.Check(seventyTwo + "z").Should().Be(PasswordPolicy.TooLongMessage);
    }

    [Fact]
    public void TheLimitIsBytesNotCharacters_BecauseThatIsWhatBcryptCuts()
    {
        // 30 characters, but each is 3 bytes in UTF-8: 90 bytes. bcrypt would
        // silently ignore the last 18 of them.
        var thirtyWideCharacters = string.Concat(Enumerable.Repeat("語日本", 10));
        thirtyWideCharacters.Length.Should().Be(30);

        PasswordPolicy.Check(thirtyWideCharacters).Should().Be(PasswordPolicy.TooLongMessage);
    }

    [Fact]
    public void BcryptReallyDoesIgnoreEverythingPastSeventyTwoBytes()
    {
        // The reason for the maximum, demonstrated with the hashing library itself
        var seventyTwo = new string('a', 36) + new string('b', 36);
        var hash = BCrypt.Net.BCrypt.HashPassword(seventyTwo, workFactor: 4);

        BCrypt.Net.BCrypt.Verify(seventyTwo + "-and-anything-else", hash).Should().BeTrue();
    }

    // ---- no composition rules -----------------------------------------------------

    [Theory]
    [InlineData("correct horse battery staple")]   // spaces, all lower case
    [InlineData("riverboatgambler")]               // letters only
    [InlineData("83910457126")]                    // digits only, not a pattern
    [InlineData("TALLSHIPSATDAWN")]                // capitals only
    [InlineData("it's-a-long-way-down")]
    [InlineData("Blue-Line-Pass-7")]
    [InlineData("naïve café señor")]
    public void AnythingLongAndNotGuessable_IsAccepted_WhateverCharactersItUses(string password)
    {
        PasswordPolicy.Check(password, Jane).Should().BeNull();
    }

    // ---- common passwords ----------------------------------------------------------

    [Theory]
    [InlineData("password")]
    [InlineData("Password1!")]
    [InlineData("PASSWORD123")]
    [InlineData("p@ssw0rd")]
    [InlineData("12345678")]
    [InlineData("123456789")]
    [InlineData("1234567890")]
    [InlineData("87654321")]
    [InlineData("qwertyuiop")]
    [InlineData("Qwerty123")]
    [InlineData("1q2w3e4r")]
    [InlineData("asdfghjkl")]
    [InlineData("abcdefgh")]
    [InlineData("abc12345")]
    [InlineData("iloveyou")]
    [InlineData("iloveyou1")]
    [InlineData("letmein123")]
    [InlineData("welcome1")]
    [InlineData("Welcome2026!")]
    [InlineData("Summer2026!")]
    [InlineData("admin123")]
    [InlineData("changeme")]
    [InlineData("trustno1")]
    [InlineData("football1")]
    [InlineData("sunshine")]
    [InlineData("11111111")]
    [InlineData("aaaaaaaa")]
    [InlineData("abababab")]
    [InlineData("12341234")]
    [InlineData("abc1abc1")]
    [InlineData("a1234567")]
    [InlineData("passwordpassword")]
    [InlineData("qwertyqwerty")]
    public void VeryCommonPasswordsAndTrivialPatterns_AreRefused(string password)
    {
        PasswordPolicy.Check(password).Should().Be(PasswordPolicy.CommonMessage);
    }

    [Theory]
    [InlineData("hockey123")]
    [InlineData("Hockey99")]
    [InlineData("ilovehockey")]
    [InlineData("RollTide1")]
    [InlineData("wareagle!")]
    [InlineData("hockeyhockey")]
    public void TheObviousOnesForThisAppAndThisTown_AreRefused(string password)
    {
        PasswordPolicy.Check(password).Should().NotBeNull();
    }

    [Theory]
    [InlineData("bhmhockey1")]
    [InlineData("BHMHockey2026!")]
    [InlineData("BhmHockey")]
    [InlineData("birmingham1")]
    public void TheAppsOwnName_IsRefused(string password)
    {
        PasswordPolicy.Check(password).Should().NotBeNull();
    }

    [Theory]
    [InlineData("passwordless-future-9")]       // contains a common word among others
    [InlineData("my summer in montana")]
    [InlineData("hockey stick and a puck")]
    [InlineData("qwertyish-keyboard-fan")]
    public void ACommonWordInsideSomethingLonger_IsNotRefused(string password)
    {
        PasswordPolicy.Check(password).Should().BeNull();
    }

    // ---- the user's own details -------------------------------------------------------

    [Theory]
    [InlineData("janegretzky")]
    [InlineData("JaneGretzky1")]
    [InlineData("gretzky99")]
    [InlineData("Gretzky2026!")]
    [InlineData("jane1234")]
    [InlineData("jane.gretzky99")]
    [InlineData("jane.gretzky99@example.test")]
    [InlineData("gretzkyjane!!")]
    [InlineData("janejanejane")]
    public void BuiltFromTheirOwnNameOrEmail_IsRefused_SayingWhy(string password)
    {
        PasswordPolicy.Check(password, Jane).Should().Be(PasswordPolicy.PersonalMessage);
    }

    [Theory]
    [InlineData("jane-rides-the-zamboni")]
    [InlineData("gretzky was traded in 1988")]
    public void TheirNameAmongOtherWords_IsAccepted(string password)
    {
        PasswordPolicy.Check(password, Jane).Should().BeNull();
    }

    [Fact]
    public void SomeoneElsesName_IsNotHeldAgainstThem()
    {
        PasswordPolicy.Check("gretzky-fan-4ever", new PasswordContext("sam@example.test", "Sam", "Orr")).Should().BeNull();
    }

    [Fact]
    public void AVeryShortName_DoesNotMakeEverythingLookPersonal()
    {
        var bo = new PasswordContext("bo@example.test", "Bo", "Li");

        PasswordPolicy.Check("bolivian-llama-farm", bo).Should().BeNull();
    }

    // ---- change password: not the same again --------------------------------------------

    [Fact]
    public void TheSameAsTheCurrentPassword_IsRefused()
    {
        var context = Jane with { CurrentPassword = "Blue-Line-Pass-7" };

        PasswordPolicy.Check("Blue-Line-Pass-7", context).Should().Be(PasswordPolicy.SameAsCurrentMessage);
        PasswordPolicy.Check("Blue-Line-Pass-8", context).Should().BeNull();
    }

    // ---- messages and throwing ------------------------------------------------------------

    [Fact]
    public void EnsureAcceptable_ThrowsTheMessageAsABusinessRuleViolation()
    {
        var act = () => PasswordPolicy.EnsureAcceptable("short");

        act.Should().Throw<InvalidOperationException>().WithMessage(PasswordPolicy.TooShortMessage);
        FluentActions.Invoking(() => PasswordPolicy.EnsureAcceptable("Blue-Line-Pass-7")).Should().NotThrow();
    }

    [Fact]
    public void EveryMessageIsASentenceAUserCanActOn()
    {
        var messages = new[]
        {
            PasswordPolicy.TooShortMessage, PasswordPolicy.TooLongMessage, PasswordPolicy.SameAsCurrentMessage,
            PasswordPolicy.PersonalMessage, PasswordPolicy.CommonMessage
        };

        messages.Should().OnlyHaveUniqueItems();
        messages.Should().OnlyContain(m => m.EndsWith('.') && m.Length > 20 && m.Contains("assword"));
    }

    [Fact]
    public void TheCommonListsAreLowerCase_SoLookupsCanMatch()
    {
        CommonPasswords.Exact.Should().OnlyContain(p => p == p.ToLowerInvariant());
        CommonPasswords.BaseWords.Should().OnlyContain(p => p == p.ToLowerInvariant() && p.All(char.IsLetter));
        CommonPasswords.Exact.Should().OnlyContain(p => p.Length >= 8, "shorter entries are dead weight - the length rule already refuses them");
    }

    // ---- sign-up --------------------------------------------------------------------------

    private static RegisterRequest SignUp(
        string email = "new.player@example.test",
        string password = "Blue-Line-Pass-7",
        string firstName = "Pat",
        string lastName = "Lafontaine") =>
        new(email, password, firstName, lastName, null, null, null);

    [Fact]
    public void SignUp_AValidRequest_PassesUnchanged()
    {
        var request = SignUp();

        SignUpValidator.Validate(request).Should().Be(request);
    }

    [Fact]
    public void SignUp_TheEmailIsTrimmed_AndItsCaseIsLeftAlone()
    {
        var result = SignUpValidator.Validate(SignUp(email: "  New.Player@Example.Test \t"));

        result.Email.Should().Be("New.Player@Example.Test");
    }

    [Theory]
    [InlineData("plainaddress")]
    [InlineData("missing-domain@")]
    [InlineData("@missing-local.test")]
    [InlineData("no-dot@domain")]
    [InlineData("two@@example.test")]
    [InlineData("spaces in@example.test")]
    [InlineData("trailing-dot@example.")]
    [InlineData("double..dot@example..test")]
    public void SignUp_ANonEmail_IsRefused(string email)
    {
        var act = () => SignUpValidator.Validate(SignUp(email: email));

        act.Should().Throw<InvalidOperationException>().WithMessage(SignUpValidator.EmailInvalidMessage);
    }

    [Theory]
    [InlineData("a@b.co")]
    [InlineData("first.last+tag@sub.example.test")]
    [InlineData("o'brien@example.test")]
    [InlineData("UPPER@EXAMPLE.TEST")]
    public void SignUp_OrdinaryAndUnusualRealEmails_AreAccepted(string email)
    {
        FluentActions.Invoking(() => SignUpValidator.Validate(SignUp(email: email))).Should().NotThrow();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SignUp_AnEmptyEmail_IsRefused(string email)
    {
        var act = () => SignUpValidator.Validate(SignUp(email: email));

        act.Should().Throw<InvalidOperationException>().WithMessage(SignUpValidator.EmailRequiredMessage);
    }

    [Theory]
    [InlineData("", "Lafontaine", SignUpValidator.FirstNameRequiredMessage)]
    [InlineData("   ", "Lafontaine", SignUpValidator.FirstNameRequiredMessage)]
    [InlineData("Pat", "", SignUpValidator.LastNameRequiredMessage)]
    [InlineData("Pat", " \t ", SignUpValidator.LastNameRequiredMessage)]
    public void SignUp_AnEmptyName_IsRefused(string firstName, string lastName, string expected)
    {
        var act = () => SignUpValidator.Validate(SignUp(firstName: firstName, lastName: lastName));

        act.Should().Throw<InvalidOperationException>().WithMessage(expected);
    }

    [Fact]
    public void SignUp_ValuesTooLongForTheirColumns_AreRefusedWithAMessage_NotADatabaseError()
    {
        var longEmail = new string('a', 250) + "@example.test";
        var longName = new string('n', 101);

        FluentActions.Invoking(() => SignUpValidator.Validate(SignUp(email: longEmail)))
            .Should().Throw<InvalidOperationException>().WithMessage(SignUpValidator.EmailTooLongMessage);
        FluentActions.Invoking(() => SignUpValidator.Validate(SignUp(firstName: longName)))
            .Should().Throw<InvalidOperationException>().WithMessage(SignUpValidator.NameTooLongMessage);
    }

    [Theory]
    [InlineData("seven77", PasswordPolicy.TooShortMessage)]
    [InlineData("Password1!", PasswordPolicy.CommonMessage)]
    [InlineData("PatLafontaine1", PasswordPolicy.PersonalMessage)]
    [InlineData("new.player2026", PasswordPolicy.PersonalMessage)]
    public void SignUp_ThePasswordRulesApply_WithTheSignUpsOwnNameAndEmail(string password, string expected)
    {
        var act = () => SignUpValidator.Validate(SignUp(password: password));

        act.Should().Throw<InvalidOperationException>().WithMessage(expected);
    }
}
