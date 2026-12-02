using System.Text.Json;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// The organizer's add-player search (GET /events/{id}/search-users). Anyone who
/// manages any game can reach it, so it must not hand out other users' email
/// addresses: names still match by fragment, an email matches only as the whole
/// address, and every address in the result is masked. The DTO keeps its shape.
/// All data here is invented.
/// </summary>
public class PlayerSearchPrivacyTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly User _organizer;
    private readonly Event _evt;
    private readonly EventService _sut;

    public PlayerSearchPrivacyTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);

        _organizer = AddUser("Orla", "Organizer", "orla@example.test");
        _evt = new Event
        {
            CreatorId = _organizer.Id, Name = "Example game", EventDate = DateTime.UtcNow.AddDays(3),
            Duration = 60, MaxPlayers = 10, Status = "Published", Visibility = "Public",
        };
        _context.Events.Add(_evt);
        _context.SaveChanges();

        var push = Mock.Of<INotificationService>();
        var admins = new OrganizationAdminService(_context);
        _sut = new EventService(_context, push, admins,
            new WaitlistService(_context, push, NullLogger<WaitlistService>.Instance),
            new OrganizationWaiverService(_context, admins, NullLogger<OrganizationWaiverService>.Instance),
            NullLogger<EventService>.Instance);
    }

    public void Dispose() => _context.Dispose();

    private User AddUser(string first, string last, string email, bool active = true, bool ghost = false)
    {
        var u = new User
        {
            Email = email, FirstName = first, LastName = last, Role = "Player", IsActive = active, IsGhostPlayer = ghost,
            Positions = new Dictionary<string, string> { ["skater"] = "Silver" },
        };
        _context.Users.Add(u);
        _context.SaveChanges();
        return u;
    }

    private Task<List<UserSearchResultDto>> Search(string query) =>
        _sut.SearchUsersForEventAsync(_evt.Id, _organizer.Id, query);

    // ------------------------------------------------------------- name matching, as before

    [Theory]
    [InlineData("Jam")]        // start of a first name
    [InlineData("mie")]        // middle of a first name
    [InlineData("SKAT")]       // last name, any case
    public async Task NameFragments_StillMatch(string query)
    {
        var jamie = AddUser("Jamie", "Skater", "jamie.skater@example.test");

        (await Search(query)).Should().ContainSingle(u => u.Id == jamie.Id);
    }

    [Fact]
    public async Task Result_KeepsNameAndPositions_ForAddingThePlayer()
    {
        var jamie = AddUser("Jamie", "Skater", "jamie.skater@example.test");

        var hit = (await Search("Jamie")).Single();

        hit.Id.Should().Be(jamie.Id);
        hit.FirstName.Should().Be("Jamie");
        hit.LastName.Should().Be("Skater");
        hit.Positions.Should().ContainKey("skater");
    }

    // ------------------------------------------------------------- email is masked

    [Fact]
    public async Task Email_IsMaskedInEveryResult()
    {
        AddUser("Jamie", "Skater", "jamie.skater@example.test");
        AddUser("Jamila", "Goalie", "jg@elsewhere.example.test");

        var results = await Search("Jam");

        results.Select(r => r.Email).Should().BeEquivalentTo("j•••@example.test", "j•••@elsewhere.example.test");
        results.Should().OnlyContain(r => !r.Email.Contains("jamie") && !r.Email.Contains("skater") && !r.Email.Contains("jg@"));
    }

    [Fact]
    public async Task TwoPeopleWithTheSameName_CanStillBeToldApart()
    {
        AddUser("Sam", "Twin", "sam.twin@example.test");
        AddUser("Sam", "Twin", "other.account@work.example.test");

        var results = await Search("Twin");

        results.Should().HaveCount(2);
        results.Select(r => r.Email).Distinct().Should().HaveCount(2);
    }

    // ------------------------------------------------------------- email matching

    [Theory]
    [InlineData("example.test")]                 // domain only
    [InlineData("@example")]
    [InlineData("zed.unfindable")]               // the local part
    [InlineData("zed.unfindable@example.tes")]   // all but the last character
    [InlineData("ed.unfindable@example.test")]   // all but the first
    public async Task EmailFragments_DoNotMatch(string fragment)
    {
        // The name shares nothing with the address, so only an email match could find them
        AddUser("Quinn", "Private", "zed.unfindable@example.test");

        (await Search(fragment)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("zed.unfindable@example.test")]
    [InlineData("ZED.Unfindable@Example.TEST")]    // case-insensitive
    [InlineData("  zed.unfindable@example.test ")] // pasted with spaces
    public async Task TheCompleteAddress_Matches_AndIsStillMasked(string query)
    {
        var quinn = AddUser("Quinn", "Private", "zed.unfindable@example.test");

        var hit = (await Search(query)).Should().ContainSingle().Subject;

        hit.Id.Should().Be(quinn.Id);
        hit.Email.Should().Be("z•••@example.test");
    }

    [Fact]
    public async Task CompleteAddress_OfAGuestOrDeletedAccount_DoesNotMatch()
    {
        AddUser("Gus", "Guest", "ghost_abc@placeholder.bhmhockey", ghost: true);
        AddUser("Dana", "Deleted", "dana.deleted@example.test", active: false);

        (await Search("ghost_abc@placeholder.bhmhockey")).Should().BeEmpty();
        (await Search("dana.deleted@example.test")).Should().BeEmpty();
    }

    // ------------------------------------------------------------- unchanged rules

    [Fact]
    public async Task SomeoneWhoManagesNothingHere_IsStillRefused()
    {
        var stranger = AddUser("Sly", "Stranger", "sly@example.test");

        var act = async () => await _sut.SearchUsersForEventAsync(_evt.Id, stranger.Id, "Jamie");

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task ShortQueries_StillReturnNothing()
    {
        AddUser("Jamie", "Skater", "jamie.skater@example.test");

        (await Search("J")).Should().BeEmpty();
        (await Search("")).Should().BeEmpty();
    }

    /// <summary>The app reads id, firstName, lastName, email, positions - the same five as before.</summary>
    [Fact]
    public async Task ResponseShape_IsUnchanged()
    {
        AddUser("Jamie", "Skater", "jamie.skater@example.test");

        var json = JsonSerializer.Serialize((await Search("Jamie")).Single(), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        using var doc = JsonDocument.Parse(json);
        doc.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("id", "firstName", "lastName", "email", "positions");
        doc.RootElement.GetProperty("email").GetString().Should().Be("j•••@example.test");
    }
}

public class EmailMaskerTests
{
    [Theory]
    [InlineData("jane.doe@gmail.com", "j•••@gmail.com")]
    [InlineData("J@x.io", "J•••@x.io")]                        // a one-letter local part is not given away by its length
    [InlineData("  padded@example.test  ", "p•••@example.test")]
    [InlineData("\"odd@local\"@example.test", "\"•••@example.test")]  // the LAST @ separates the domain
    [InlineData("@example.test", "•••@example.test")]
    [InlineData("no-at-sign", "n•••")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void MaskEmail(string? email, string expected)
    {
        EmailMasker.MaskEmail(email).Should().Be(expected);
    }

    [Fact]
    public void MaskEmail_NeverCutsACharacterInHalf()
    {
        // U+1F3D2 (a surrogate pair) as the first character
        EmailMasker.MaskEmail("\U0001F3D2puck@example.test").Should().Be("\U0001F3D2•••@example.test");
    }

    [Fact]
    public void MaskEmail_HidesTheLengthOfTheAddress()
    {
        EmailMasker.MaskEmail("ab@example.test").Should().Be(EmailMasker.MaskEmail("a-very-long-local-part@example.test"));
    }
}
