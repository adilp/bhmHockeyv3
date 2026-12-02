using System.Text.RegularExpressions;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using FluentAssertions;
using Xunit;

namespace BHMHockey.Api.Tests.Security;

public class TemporaryPasswordTests
{
    [Fact]
    public void HasTheReadableShape_ThreeGroupsOfFour()
    {
        for (var i = 0; i < 200; i++)
        {
            TemporaryPassword.Generate().Should().MatchRegex("^[bcdfghjkmnpqrstvwxyz2-9]{4}-[bcdfghjkmnpqrstvwxyz2-9]{4}-[bcdfghjkmnpqrstvwxyz2-9]{4}$");
        }
    }

    [Fact]
    public void LeavesOutAnythingEasilyConfusedOrSpellingAWord()
    {
        TemporaryPassword.Alphabet.Should().NotContainAny("a", "e", "i", "o", "u", "l", "0", "1");
        TemporaryPassword.Alphabet.Should().Be(TemporaryPassword.Alphabet.ToLowerInvariant(), "one case is easier to read out");
        TemporaryPassword.Alphabet.Distinct().Should().HaveCount(TemporaryPassword.Alphabet.Length);
    }

    [Fact]
    public void HasAtLeastFiftyBitsOfRandomness()
    {
        var randomCharacters = TemporaryPassword.GroupCount * TemporaryPassword.GroupLength;
        var bits = randomCharacters * Math.Log2(TemporaryPassword.Alphabet.Length);

        bits.Should().BeGreaterThan(50).And.BeApproximately(57.7, 0.1);
    }

    [Fact]
    public void DoesNotRepeat_AndUsesTheWholeAlphabet()
    {
        var many = Enumerable.Range(0, 2000).Select(_ => TemporaryPassword.Generate()).ToList();

        many.Should().OnlyHaveUniqueItems();
        string.Concat(many).Replace("-", "").Distinct().Should().HaveCount(TemporaryPassword.Alphabet.Length);
    }

    [Fact]
    public void EveryPositionVaries_SoNoPartIsFixed()
    {
        var many = Enumerable.Range(0, 500).Select(_ => TemporaryPassword.Generate().Replace("-", "")).ToList();

        for (var position = 0; position < 12; position++)
        {
            many.Select(p => p[position]).Distinct().Count().Should().BeGreaterThan(15, $"position {position} should look random");
        }
    }

    [Fact]
    public void Lifecycle_IssuedThenExpiredThenCleared()
    {
        var user = new User();
        var issuedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        TemporaryPassword.IsExpired(user, issuedAt.AddYears(10)).Should().BeFalse("a password the user chose never expires");

        TemporaryPassword.MarkIssued(user, issuedAt, TimeSpan.FromHours(72));
        user.MustChangePassword.Should().BeTrue();
        user.TemporaryPasswordExpiresAt.Should().Be(issuedAt.AddHours(72));
        TemporaryPassword.IsExpired(user, issuedAt.AddHours(71).AddMinutes(59)).Should().BeFalse();
        TemporaryPassword.IsExpired(user, issuedAt.AddHours(72)).Should().BeTrue();

        TemporaryPassword.Clear(user);
        user.MustChangePassword.Should().BeFalse();
        user.TemporaryPasswordExpiresAt.Should().BeNull();
        TemporaryPassword.IsExpired(user, issuedAt.AddYears(10)).Should().BeFalse();
    }

    [Fact]
    public void TheExpiredMessage_TellsTheUserBothWaysOut()
    {
        TemporaryPassword.ExpiredMessage.Should().Contain("expired").And.Contain("admin").And.Contain("Forgot Password");
    }

    [Fact]
    public void TheAdminMessage_StatesTheLifetime()
    {
        TemporaryPassword.IssuedMessage(TimeSpan.FromHours(72)).Should().Contain("72 hours").And.Contain("choose a new password");
        Regex.IsMatch(TemporaryPassword.IssuedMessage(TimeSpan.FromHours(72)), "[bcdfghjkmnpqrstvwxyz2-9]{4}-").Should().BeFalse("the password itself is a separate field");
    }
}
