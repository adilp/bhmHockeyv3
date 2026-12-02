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
/// Size and range limits on what a request may store (Services/RequestLimits.cs),
/// exercised through the services the controllers call. Three things are pinned for
/// every area: an absurd value is refused with a message that names the field and
/// nothing is written; the requests the mobile app really sends - including its
/// empty and omitted optional fields - still go through; and a record whose stored
/// value predates a rule can still be edited when that value comes back unchanged.
/// All data here is invented.
/// </summary>
public class RequestLimitsTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly User _admin, _player;
    private readonly Organization _org;
    private readonly EventService _events;
    private readonly UserService _users;
    private readonly OrganizationService _organizations;
    private readonly OrganizationWaiverService _waivers;
    private readonly BadgeService _badges;
    private readonly NotificationPersistenceService _notifications;

    public RequestLimitsTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);

        _admin = AddUser("Orla", "Organizer");
        _player = AddUser("Pat", "Player");
        _org = new Organization { Name = "Example League", CreatorId = _admin.Id };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _admin.Id });
        _context.SaveChanges();

        var push = Mock.Of<INotificationService>();
        var admins = new OrganizationAdminService(_context);
        _waivers = new OrganizationWaiverService(_context, admins, NullLogger<OrganizationWaiverService>.Instance);
        _events = new EventService(_context, push, admins,
            new WaitlistService(_context, push, NullLogger<WaitlistService>.Instance),
            _waivers, NullLogger<EventService>.Instance);
        _users = new UserService(_context, Mock.Of<IAccountSessionService>(), Mock.Of<IEventService>(),
            BHMHockey.Api.Tests.Security.TestSecurity.NoSettings());
        _organizations = new OrganizationService(_context, admins, _waivers, _events,
            Mock.Of<IOrganizationJoinRequestService>(), NullLogger<OrganizationService>.Instance);
        _badges = new BadgeService(_context, admins, NullLogger<BadgeService>.Instance);
        _notifications = new NotificationPersistenceService(_context, NullLogger<NotificationPersistenceService>.Instance);
    }

    public void Dispose() => _context.Dispose();

    // ----------------------------------------------------------------- helpers

    private static string Chars(int count) => new('x', count);

    private User AddUser(string first, string last)
    {
        var u = new User
        {
            Email = $"{first}.{last}@example.test".ToLowerInvariant(), FirstName = first, LastName = last,
            Role = "Organizer", IsActive = true,
            Positions = new Dictionary<string, string> { ["skater"] = "Silver" },
        };
        _context.Users.Add(u);
        _context.SaveChanges();
        return u;
    }

    private Event StoredGame(Action<Event>? shape = null)
    {
        var e = new Event
        {
            CreatorId = _admin.Id, Name = "Example game", EventDate = DateTime.UtcNow.AddDays(3),
            Duration = 60, MaxPlayers = 10, Cost = 5, Status = "Published", Visibility = "Public",
        };
        shape?.Invoke(e);
        _context.Events.Add(e);
        _context.SaveChanges();
        return e;
    }

    /// <summary>What events/create.tsx sends for a standalone game with every optional field left empty.</summary>
    private static CreateEventRequest NewGame() => new(
        EventDate: DateTime.UtcNow.AddDays(7), MaxPlayers: 20, Cost: 0,
        Name: null, Description: null, Duration: null, Venue: null,
        Visibility: "Public", SkillLevels: null, ApplyAutoRoster: true,
        GroupMeLink: null, ShowWaitlistBeforePublish: false, StartAsDraft: false);

    /// <summary>What events/edit.tsx sends: every field of the form, changed or not.</summary>
    private static UpdateEventRequest EditOf(Event e) => new(
        Name: e.Name, Description: e.Description, EventDate: e.EventDate, Duration: e.Duration, Venue: e.Venue,
        MaxPlayers: e.MaxPlayers, Cost: e.Cost, RegistrationDeadline: null, Status: null, Visibility: e.Visibility,
        SkillLevels: e.SkillLevels, SlotPositionLabels: null, GroupMeLink: "", ShowWaitlistBeforePublish: false);

    private static UpdateEventRequest Nothing => new(null, null, null, null, null, null, null, null, null, null, null, null);

    private static UpdateUserProfileRequest Profile(
        string? first = null, string? last = null, string? phone = null, Dictionary<string, string>? positions = null) =>
        new(first, last, phone, positions, VenmoHandle: null);

    private static CreateOrganizationRequest NewOrg(string name = "Another League") => new(
        name, Description: null, Location: null, SkillLevels: null, DefaultDayOfWeek: null, DefaultStartTime: null,
        DefaultDurationMinutes: null, DefaultMaxPlayers: null, DefaultCost: null, DefaultVenue: null, DefaultVisibility: null);

    private static UpdateOrganizationRequest OrgEdit(
        string? name = null, string? description = null, string? location = null, List<string>? skillLevels = null,
        TimeSpan? startTime = null, decimal? cost = null) => new(
        name, description, location, skillLevels, DefaultDayOfWeek: null, DefaultStartTime: startTime,
        DefaultDurationMinutes: null, DefaultMaxPlayers: null, DefaultCost: cost, DefaultVenue: null, DefaultVisibility: null);

    private static async Task Refused(Func<Task> act, string message) =>
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);

    // =====================================================================
    // Creating a game
    // =====================================================================

    [Fact]
    public async Task CreateGame_TheAppsPayloadWithEveryOptionalFieldEmpty_IsAccepted()
    {
        var created = await _events.CreateAsync(NewGame(), _admin.Id);

        created.MaxPlayers.Should().Be(20);
        created.Duration.Should().Be(60);
    }

    [Fact]
    public async Task CreateGame_AtTheEdgesOfWhatTheAppsFormAllows_IsAccepted()
    {
        // EventForm: 2-100 skaters, 15-480 minutes, any cost >= 0, no length caps on text
        await _events.CreateAsync(NewGame() with { MaxPlayers = 2, Duration = 15, Cost = 0 }, _admin.Id);
        await _events.CreateAsync(NewGame() with { MaxPlayers = 100, Duration = 480, Cost = 250 }, _admin.Id);
        await _events.CreateAsync(NewGame() with
        {
            Name = Chars(RequestLimits.EventNameMax), Description = Chars(RequestLimits.DescriptionMax),
            Venue = Chars(RequestLimits.VenueMax), Cost = RequestLimits.CostMax,
            MaxPlayers = RequestLimits.MaxPlayersMax, Duration = RequestLimits.DurationMinutesMax,
        }, _admin.Id);

        (await _context.Events.CountAsync()).Should().Be(3);
    }

    public static TheoryData<string, CreateEventRequest> AbsurdNewGames() => new()
    {
        { "Max players must be between 1 and 500.", NewGame() with { MaxPlayers = -5 } },
        { "Max players must be between 1 and 500.", NewGame() with { MaxPlayers = 0 } },
        { "Max players must be between 1 and 500.", NewGame() with { MaxPlayers = 1_000_000 } },
        { "Cost must be between 0 and 10000.", NewGame() with { Cost = -1 } },
        { "Cost must be between 0 and 10000.", NewGame() with { Cost = 10_000.01m } },
        { "Duration must be between 1 and 1440 minutes.", NewGame() with { Duration = 0 } },
        { "Duration must be between 1 and 1440 minutes.", NewGame() with { Duration = -60 } },
        { "Duration must be between 1 and 1440 minutes.", NewGame() with { Duration = 100_000 } },
        { "Event name must be 200 characters or fewer.", NewGame() with { Name = Chars(201) } },
        { "Description must be 5000 characters or fewer.", NewGame() with { Description = Chars(5001) } },
        { "Venue must be 500 characters or fewer.", NewGame() with { Venue = Chars(501) } },
        { "Event date must be between the year 2000 and 10 years from now.", NewGame() with { EventDate = default } },
        { "Event date must be between the year 2000 and 10 years from now.", NewGame() with { EventDate = DateTime.UtcNow.AddYears(50) } },
        { "Registration deadline must be between the year 2000 and 10 years from now.", NewGame() with { RegistrationDeadline = new DateTime(1500, 1, 1, 0, 0, 0, DateTimeKind.Utc) } },
        { "Skill levels must not have more than 20 entries.", NewGame() with { SkillLevels = Enumerable.Repeat("Gold", 21).ToList() } },
    };

    [Theory]
    [MemberData(nameof(AbsurdNewGames))]
    public async Task CreateGame_AnAbsurdValue_IsRefusedByFieldNameAndNothingIsStored(string message, CreateEventRequest request)
    {
        await Refused(() => _events.CreateAsync(request, _admin.Id), message);

        (await _context.Events.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateGame_AGameInThePast_IsStillAccepted()
    {
        // Past games are entered after the fact; the date rule only stops nonsense years
        var created = await _events.CreateAsync(NewGame() with { EventDate = DateTime.UtcNow.AddMonths(-6) }, _admin.Id);

        created.Should().NotBeNull();
    }

    // =====================================================================
    // Editing a game
    // =====================================================================

    [Fact]
    public async Task EditGame_TheAppsFullFormSentBackUnchanged_IsAccepted()
    {
        var game = StoredGame();

        var updated = await _events.UpdateAsync(game.Id, EditOf(game), _admin.Id);

        updated.Should().NotBeNull();
    }

    [Fact]
    public async Task EditGame_ARequestWithNoFieldsAtAll_IsAccepted()
    {
        var game = StoredGame();

        (await _events.UpdateAsync(game.Id, Nothing, _admin.Id)).Should().NotBeNull();
    }

    public static TheoryData<string, UpdateEventRequest> AbsurdGameEdits() => new()
    {
        { "Max players must be between 1 and 500.", Nothing with { MaxPlayers = -1 } },
        { "Max players must be between 1 and 500.", Nothing with { MaxPlayers = 501 } },
        { "Cost must be between 0 and 10000.", Nothing with { Cost = -0.01m } },
        { "Duration must be between 1 and 1440 minutes.", Nothing with { Duration = 0 } },
        { "Event name must be 200 characters or fewer.", Nothing with { Name = Chars(201) } },
        { "Description must be 5000 characters or fewer.", Nothing with { Description = Chars(5001) } },
        { "Venue must be 500 characters or fewer.", Nothing with { Venue = Chars(501) } },
        { "Event date must be between the year 2000 and 10 years from now.", Nothing with { EventDate = new DateTime(1, 1, 2, 0, 0, 0, DateTimeKind.Utc) } },
        { "Registration deadline must be between the year 2000 and 10 years from now.", Nothing with { RegistrationDeadline = DateTime.UtcNow.AddYears(11) } },
        { "Skill levels must not have more than 20 entries.", Nothing with { SkillLevels = Enumerable.Repeat("Gold", 21).ToList() } },
        { "Status must be one of: Draft, Published, Full, Completed, Cancelled.", Nothing with { Status = "Whatever" } },
        { "Slot position labels: slot -1 is out of range (0 to 999).", Nothing with { SlotPositionLabels = new() { [-1] = "C" } } },
        { "Slot position labels: a label must be 10 characters or fewer.", Nothing with { SlotPositionLabels = new() { [1] = Chars(11) } } },
    };

    [Theory]
    [MemberData(nameof(AbsurdGameEdits))]
    public async Task EditGame_AnAbsurdValue_IsRefusedByFieldNameAndTheGameIsUnchanged(string message, UpdateEventRequest request)
    {
        var game = StoredGame();

        await Refused(() => _events.UpdateAsync(game.Id, request, _admin.Id), message);

        _context.ChangeTracker.Clear();
        var stored = await _context.Events.AsNoTracking().SingleAsync(e => e.Id == game.Id);
        stored.Should().BeEquivalentTo(new { Name = "Example game", Duration = 60, MaxPlayers = 10, Cost = 5m, Status = "Published" });
        stored.SlotPositionLabels.Should().BeNull();
    }

    [Fact]
    public async Task EditGame_StoredValuesThatPredateTheRules_DoNotBlockChangingSomethingElse()
    {
        // A game written before any of these limits existed
        var legacy = StoredGame(e =>
        {
            e.Name = Chars(400);
            e.Description = Chars(9000);
            e.Venue = Chars(900);
            e.MaxPlayers = 0;
            e.Duration = 0;
            e.Cost = 50_000;
            e.EventDate = new DateTime(1999, 12, 31, 0, 0, 0, DateTimeKind.Utc);
            e.Status = "Legacy";
            e.SlotPositionLabels = new Dictionary<int, string> { [-3] = Chars(40) };
        });

        // The edit form sends everything back and changes only the venue
        var edit = EditOf(legacy) with
        {
            Venue = "Example Rink", Status = "Legacy",
            SlotPositionLabels = new Dictionary<int, string> { [-3] = Chars(40) },
        };
        var updated = await _events.UpdateAsync(legacy.Id, edit, _admin.Id);

        updated!.Venue.Should().Be("Example Rink");
        updated.MaxPlayers.Should().Be(0);
    }

    [Fact]
    public async Task EditGame_ALegacyValueThatIsItselfChanged_MustPassTheRule()
    {
        var legacy = StoredGame(e => e.MaxPlayers = 0);

        await Refused(() => _events.UpdateAsync(legacy.Id, EditOf(legacy) with { MaxPlayers = -1 }, _admin.Id),
            "Max players must be between 1 and 500.");
        (await _events.UpdateAsync(legacy.Id, EditOf(legacy) with { MaxPlayers = 12 }, _admin.Id))!.MaxPlayers.Should().Be(12);
    }

    [Fact]
    public async Task EditGame_TheAppsSlotLabelSave_IsAccepted()
    {
        // EventRosterTab: eventService.update(id, { slotPositionLabels }) with LW / RW / C / LD / RD
        var game = StoredGame();
        var labels = new Dictionary<int, string> { [0] = "LW", [1] = "C", [2] = "RW", [3] = "LD", [4] = "RD" };

        var updated = await _events.UpdateAsync(game.Id, Nothing with { SlotPositionLabels = labels }, _admin.Id);

        updated.Should().NotBeNull();
        (await _context.Events.AsNoTracking().SingleAsync(e => e.Id == game.Id)).SlotPositionLabels.Should().BeEquivalentTo(labels);
    }

    // =====================================================================
    // Roster order
    // =====================================================================

    private EventRegistration Rostered(Event game, int? order)
    {
        var user = AddUser("Skater" + Guid.NewGuid().ToString("N")[..6], "Example");
        var r = new EventRegistration
        {
            EventId = game.Id, UserId = user.Id, Status = "Registered", RegisteredPosition = "Skater",
            TeamAssignment = "Black", RosterOrder = order,
        };
        _context.EventRegistrations.Add(r);
        _context.SaveChanges();
        return r;
    }

    [Fact]
    public async Task RosterOrder_TheAppsSave_IsAccepted()
    {
        var game = StoredGame();
        var a = Rostered(game, 0);
        var b = Rostered(game, 1);

        var ok = await _events.UpdateRosterOrderAsync(game.Id,
            new List<RosterOrderItem> { new(b.Id, "White", 0), new(a.Id, "Black", 1) }, _admin.Id,
            new Dictionary<int, string> { [0] = "C" });

        ok.Should().BeTrue();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10_000)]
    [InlineData(int.MaxValue)]
    public async Task RosterOrder_AnOrderOutOfRange_IsRefusedAndNothingMoves(int order)
    {
        var game = StoredGame();
        var a = Rostered(game, 0);

        await Refused(() => _events.UpdateRosterOrderAsync(game.Id, new List<RosterOrderItem> { new(a.Id, "White", order) }, _admin.Id),
            "Roster order must be between 0 and 9999.");

        _context.ChangeTracker.Clear();
        var stored = await _context.EventRegistrations.AsNoTracking().SingleAsync(r => r.Id == a.Id);
        stored.RosterOrder.Should().Be(0);
        stored.TeamAssignment.Should().Be("Black");
    }

    [Fact]
    public async Task RosterOrder_AStoredOrderThatPredatesTheRule_DoesNotBlockMovingSomeoneElse()
    {
        var game = StoredGame();
        var legacy = Rostered(game, -7);
        var other = Rostered(game, 1);

        var ok = await _events.UpdateRosterOrderAsync(game.Id,
            new List<RosterOrderItem> { new(legacy.Id, "Black", -7), new(other.Id, "White", 0) }, _admin.Id);

        ok.Should().BeTrue();
    }

    [Fact]
    public async Task RosterOrder_AnOversizedLabelOrTooManyPlayers_IsRefused()
    {
        var game = StoredGame();
        var a = Rostered(game, 0);

        await Refused(() => _events.UpdateRosterOrderAsync(game.Id, new List<RosterOrderItem> { new(a.Id, "Black", 0) }, _admin.Id,
            new Dictionary<int, string> { [5000] = "C" }), "Slot position labels: slot 5000 is out of range (0 to 999).");

        var tooMany = Enumerable.Range(0, RequestLimits.RosterOrderItemsMax + 1)
            .Select(i => new RosterOrderItem(Guid.NewGuid(), "Black", i)).ToList();
        await Refused(() => _events.UpdateRosterOrderAsync(game.Id, tooMany, _admin.Id),
            "Roster order must not list more than 1000 players.");
    }

    // =====================================================================
    // Guest players
    // =====================================================================

    [Fact]
    public async Task Guest_TheAppsAddAndEdit_AreAccepted()
    {
        var game = StoredGame();

        var added = await _events.CreateGhostPlayerAsync(game.Id, _admin.Id, "Gus", "Guest", "Skater", null);
        var edited = await _events.UpdateGhostPlayerAsync(game.Id, _admin.Id, added.User.Id, "Gus", "Guestly", "Goalie", "Bronze");

        edited.User.LastName.Should().Be("Guestly");
    }

    [Theory]
    [InlineData("", "Guest", "First name is required.")]
    [InlineData("   ", "Guest", "First name is required.")]
    [InlineData("Gus", "", "Last name is required.")]
    public async Task Guest_ABlankName_IsRefusedAndNoGuestIsCreated(string first, string last, string message)
    {
        var game = StoredGame();
        var usersBefore = await _context.Users.CountAsync();

        await Refused(() => _events.CreateGhostPlayerAsync(game.Id, _admin.Id, first, last, "Skater", null), message);

        (await _context.Users.CountAsync()).Should().Be(usersBefore);
    }

    [Fact]
    public async Task Guest_ANameLongerThanTheColumn_IsRefused()
    {
        var game = StoredGame();

        await Refused(() => _events.CreateGhostPlayerAsync(game.Id, _admin.Id, Chars(101), "Guest", "Skater", null),
            "First name must be 100 characters or fewer.");
        await Refused(() => _events.CreateGhostPlayerAsync(game.Id, _admin.Id, "Gus", Chars(101), "Skater", null),
            "Last name must be 100 characters or fewer.");
        (await _events.CreateGhostPlayerAsync(game.Id, _admin.Id, Chars(100), Chars(100), "Skater", null)).Should().NotBeNull();
    }

    [Fact]
    public async Task Guest_AStoredBlankName_DoesNotBlockEditingTheOtherFields()
    {
        var game = StoredGame();
        var added = await _events.CreateGhostPlayerAsync(game.Id, _admin.Id, "Gus", "Guest", "Skater", null);
        var ghost = await _context.Users.SingleAsync(u => u.Id == added.User.Id);
        ghost.LastName = "";                       // written before the rule
        await _context.SaveChangesAsync();

        var edited = await _events.UpdateGhostPlayerAsync(game.Id, _admin.Id, ghost.Id, "Augustus", "", "Goalie", null);

        edited.User.FirstName.Should().Be("Augustus");
        await Refused(() => _events.UpdateGhostPlayerAsync(game.Id, _admin.Id, ghost.Id, "", "", "Goalie", null),
            "First name is required.");
    }

    // =====================================================================
    // Profile
    // =====================================================================

    [Fact]
    public async Task Profile_TheAppsSave_IsAccepted()
    {
        // profile.tsx: phoneNumber and venmoHandle are omitted when empty, dLeagueTeam is null unless eligible
        var saved = await _users.UpdateProfileAsync(_player.Id, new UpdateUserProfileRequest(
            "Pat", "Player", null, new Dictionary<string, string> { ["skater"] = "Bronze", ["goalie"] = "Silver" }, null, null));

        saved.Positions.Should().HaveCount(2);
    }

    [Fact]
    public async Task Profile_ABlankName_IsStillAccepted_AsBefore()
    {
        // The app has never required these on the profile screen; only the size is limited
        var saved = await _users.UpdateProfileAsync(_player.Id, Profile(first: "", last: ""));

        saved.FirstName.Should().Be("");
    }

    [Fact]
    public async Task Profile_OversizedValues_AreRefusedByFieldNameAndNothingIsStored()
    {
        await Refused(() => _users.UpdateProfileAsync(_player.Id, Profile(first: Chars(101))), "First name must be 100 characters or fewer.");
        await Refused(() => _users.UpdateProfileAsync(_player.Id, Profile(last: Chars(101))), "Last name must be 100 characters or fewer.");
        await Refused(() => _users.UpdateProfileAsync(_player.Id, Profile(phone: Chars(41))), "Phone number must be 40 characters or fewer.");

        _context.ChangeTracker.Clear();
        var stored = await _context.Users.AsNoTracking().SingleAsync(u => u.Id == _player.Id);
        stored.Should().BeEquivalentTo(new { FirstName = "Pat", LastName = "Player", PhoneNumber = (string?)null });
    }

    [Fact]
    public async Task Profile_ValuesAtTheLimit_AreAccepted()
    {
        var saved = await _users.UpdateProfileAsync(_player.Id, Profile(first: Chars(100), last: Chars(100), phone: Chars(40)));

        saved.PhoneNumber.Should().HaveLength(40);
    }

    [Fact]
    public async Task Profile_TheSamePositionTwice_IsRefusedInsteadOfFailing()
    {
        var twice = new Dictionary<string, string> { ["goalie"] = "Gold", ["Goalie"] = "Silver" };

        await Refused(() => _users.UpdateProfileAsync(_player.Id, Profile(positions: twice)),
            "Positions must not list the same position more than once.");
    }

    [Fact]
    public async Task Profile_AStoredPhoneThatPredatesTheRule_DoesNotBlockSavingTheRest()
    {
        _player.PhoneNumber = Chars(90);
        await _context.SaveChangesAsync();

        var saved = await _users.UpdateProfileAsync(_player.Id, Profile(first: "Patricia", last: "Player", phone: Chars(90)));

        saved.FirstName.Should().Be("Patricia");
    }

    // =====================================================================
    // Organizations
    // =====================================================================

    [Fact]
    public async Task Organization_TheAppsCreateAndEdit_AreAccepted()
    {
        // organizations/create.tsx sends name, description, skillLevels, isPrivate
        var created = await _organizations.CreateAsync(
            NewOrg() with { Description = "", SkillLevels = new List<string>(), IsPrivate = false }, _admin.Id);

        var edited = await _organizations.UpdateAsync(created.Id,
            OrgEdit(name: "Another League", description: "Sunday skate", skillLevels: new List<string> { "Gold" }) with { IsPrivate = true },
            _admin.Id);

        edited!.Description.Should().Be("Sunday skate");
    }

    [Fact]
    public async Task Organization_TheAppsEventDefaultsSave_IsAccepted()
    {
        // organizations/[id]/settings.tsx, every field filled in and then every optional one emptied
        var filled = new UpdateOrganizationRequest(null, null, null, null, DefaultDayOfWeek: 6,
            DefaultStartTime: new TimeSpan(16, 0, 0), DefaultDurationMinutes: 60, DefaultMaxPlayers: 20, DefaultCost: 19,
            DefaultVenue: "Example Rink", DefaultVisibility: "OrganizationMembers", GroupMeLink: "",
            DefaultShowWaitlistBeforePublish: false, DefaultStartAsDraft: true);
        var emptied = filled with { DefaultStartTime = null, DefaultCost = null, DefaultVenue = null };

        (await _organizations.UpdateAsync(_org.Id, filled, _admin.Id)).Should().NotBeNull();
        (await _organizations.UpdateAsync(_org.Id, emptied, _admin.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task Organization_AbsurdValuesOnCreate_AreRefusedByFieldName()
    {
        await Refused(() => _organizations.CreateAsync(NewOrg(""), _admin.Id), "Organization name is required.");
        await Refused(() => _organizations.CreateAsync(NewOrg("   "), _admin.Id), "Organization name is required.");
        await Refused(() => _organizations.CreateAsync(NewOrg(Chars(201)), _admin.Id), "Organization name must be 200 characters or fewer.");
        await Refused(() => _organizations.CreateAsync(NewOrg() with { Description = Chars(5001) }, _admin.Id), "Description must be 5000 characters or fewer.");
        await Refused(() => _organizations.CreateAsync(NewOrg() with { Location = Chars(501) }, _admin.Id), "Location must be 500 characters or fewer.");
        await Refused(() => _organizations.CreateAsync(NewOrg() with { DefaultCost = 10_001 }, _admin.Id), "DefaultCost must be between 0 and 10000.");
        await Refused(() => _organizations.CreateAsync(NewOrg() with { DefaultStartTime = TimeSpan.FromHours(30) }, _admin.Id), "DefaultStartTime must be a time of day between 00:00 and 23:59.");
        await Refused(() => _organizations.CreateAsync(NewOrg() with { DefaultStartTime = TimeSpan.FromHours(-1) }, _admin.Id), "DefaultStartTime must be a time of day between 00:00 and 23:59.");

        (await _context.Organizations.CountAsync()).Should().Be(1, "only the one this test class starts with");
    }

    [Fact]
    public async Task Organization_AbsurdValuesOnEdit_AreRefusedByFieldNameAndNothingChanges()
    {
        await Refused(() => _organizations.UpdateAsync(_org.Id, OrgEdit(name: " "), _admin.Id), "Organization name is required.");
        await Refused(() => _organizations.UpdateAsync(_org.Id, OrgEdit(name: Chars(201)), _admin.Id), "Organization name must be 200 characters or fewer.");
        await Refused(() => _organizations.UpdateAsync(_org.Id, OrgEdit(description: Chars(5001)), _admin.Id), "Description must be 5000 characters or fewer.");
        await Refused(() => _organizations.UpdateAsync(_org.Id, OrgEdit(location: Chars(501)), _admin.Id), "Location must be 500 characters or fewer.");
        await Refused(() => _organizations.UpdateAsync(_org.Id, OrgEdit(cost: 1_000_000), _admin.Id), "DefaultCost must be between 0 and 10000.");
        await Refused(() => _organizations.UpdateAsync(_org.Id, OrgEdit(startTime: TimeSpan.FromDays(2)), _admin.Id), "DefaultStartTime must be a time of day between 00:00 and 23:59.");
        await Refused(() => _organizations.UpdateAsync(_org.Id, OrgEdit(skillLevels: Enumerable.Repeat("Gold", 21).ToList()), _admin.Id), "Skill levels must not have more than 20 entries.");

        _context.ChangeTracker.Clear();
        var stored = await _context.Organizations.AsNoTracking().SingleAsync(o => o.Id == _org.Id);
        stored.Should().BeEquivalentTo(new { Name = "Example League", Description = (string?)null, Location = (string?)null, DefaultCost = (decimal?)null });
    }

    [Fact]
    public async Task Organization_StoredValuesThatPredateTheRules_DoNotBlockChangingSomethingElse()
    {
        _org.Description = Chars(9000);
        _org.Location = Chars(900);
        _org.DefaultCost = 50_000;
        await _context.SaveChangesAsync();

        var edited = await _organizations.UpdateAsync(_org.Id,
            OrgEdit(name: "Renamed League", description: Chars(9000), location: Chars(900), cost: 50_000), _admin.Id);

        edited!.Name.Should().Be("Renamed League");
    }

    // =====================================================================
    // Waivers
    // =====================================================================

    [Fact]
    public async Task Waiver_ALongRealWaiver_IsAccepted_AndAnAbsurdOneIsRefused()
    {
        var saved = await _waivers.SetWaiverAsync(_org.Id, Chars(RequestLimits.WaiverTextMax), _admin.Id);
        saved!.Version.Should().Be(1);

        await Refused(() => _waivers.SetWaiverAsync(_org.Id, Chars(RequestLimits.WaiverTextMax + 1), _admin.Id),
            "Waiver text must be 50000 characters or fewer.");
        (await _context.OrganizationWaivers.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Waiver_AStoredTextThatPredatesTheRule_CanBeResavedUnchangedAndCleared()
    {
        var legacyText = Chars(RequestLimits.WaiverTextMax + 500);
        _context.OrganizationWaivers.Add(new OrganizationWaiver
        {
            OrganizationId = _org.Id, Text = legacyText, Version = 1, CreatedByUserId = _admin.Id,
        });
        await _context.SaveChangesAsync();

        (await _waivers.SetWaiverAsync(_org.Id, legacyText, _admin.Id))!.Version.Should().Be(1, "re-saving the same text is a no-op");
        (await _waivers.SetWaiverAsync(_org.Id, "", _admin.Id)).Should().BeNull("clearing is always allowed");
    }

    [Fact]
    public async Task Waiver_AMinorsBirthDate_MustBeAPlausibleYear()
    {
        var waiver = await _waivers.SetWaiverAsync(_org.Id, "Example waiver text", _admin.Id);
        AcceptWaiverRequest For(DateTime born) => new(waiver!.Id, "Pat Player", "Kit Player", born, "Pat Player", "Pat Player");

        await Refused(() => _waivers.AcceptWaiverAsync(_org.Id, For(new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc)), _player.Id),
            "Minor's date of birth must not be before 1900.");
        await _waivers.AcceptWaiverAsync(_org.Id, For(DateTime.UtcNow.AddYears(-12)), _player.Id);

        (await _context.WaiverAcceptances.CountAsync()).Should().Be(1);
    }

    // =====================================================================
    // Badges
    // =====================================================================

    [Fact]
    public async Task BadgeType_TheDocumentedRequest_IsAccepted_AndOversizedFieldsAreRefused()
    {
        var documented = new CreateBadgeTypeRequest("MY_BADGE", "My Badge Name", "Shown in the trophy case", "my_badge", "special", 10);
        (await _badges.CreateBadgeTypeAsync(_org.Id, documented, _admin.Id)).Code.Should().Be("MY_BADGE");

        await Refused(() => _badges.CreateBadgeTypeAsync(_org.Id, documented with { Code = Chars(101) }, _admin.Id), "Code must be 100 characters or fewer.");
        await Refused(() => _badges.CreateBadgeTypeAsync(_org.Id, documented with { Code = "B2", Name = Chars(201) }, _admin.Id), "Name must be 200 characters or fewer.");
        await Refused(() => _badges.CreateBadgeTypeAsync(_org.Id, documented with { Code = "B3", Description = Chars(501) }, _admin.Id), "Description must be 500 characters or fewer.");
        await Refused(() => _badges.CreateBadgeTypeAsync(_org.Id, documented with { Code = "B4", IconName = Chars(101) }, _admin.Id), "Icon name must be 100 characters or fewer.");
        await Refused(() => _badges.CreateBadgeTypeAsync(_org.Id, documented with { Code = "B5", Category = Chars(51) }, _admin.Id), "Category must be 50 characters or fewer.");
        await Refused(() => _badges.CreateBadgeTypeAsync(_org.Id, documented with { Code = "B6", SortPriority = int.MaxValue }, _admin.Id), "Sort priority must be between -10000 and 10000.");

        (await _context.BadgeTypes.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task BadgeAward_TheDocumentedRequest_IsAccepted_AndAnOversizedOccasionIsRefused()
    {
        await _badges.CreateBadgeTypeAsync(_org.Id, new CreateBadgeTypeRequest("MY_BADGE", "My Badge", "", "my_badge"), _admin.Id);
        var award = new AwardBadgeRequest("MY_BADGE", new List<Guid> { _player.Id }, "AMP Ironman Game - July 25, 2026");

        await Refused(() => _badges.AwardBadgeAsync(_org.Id, award with { Occasion = Chars(501) }, _admin.Id), "Occasion must be 500 characters or fewer.");
        (await _context.UserBadges.CountAsync()).Should().Be(0);

        (await _badges.AwardBadgeAsync(_org.Id, award, _admin.Id)).Awarded.Should().Be(1);
        (await _badges.AwardBadgeAsync(_org.Id, award with { Occasion = null }, _admin.Id)).AlreadyHeld.Should().Be(1);
    }

    // =====================================================================
    // Notifications paging
    // =====================================================================

    private void AddNotifications(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _context.Notifications.Add(new Notification
            {
                UserId = _player.Id, Type = "new_event", Title = $"Example {i}", Body = "Example",
                CreatedAt = DateTime.UtcNow.AddMinutes(-i),
            });
        }
        _context.SaveChanges();
    }

    [Fact]
    public async Task Notifications_TheAppsPaging_IsUnchanged()
    {
        AddNotifications(30);

        var first = await _notifications.GetUserNotificationsAsync(_player.Id, 0, 20);
        var second = await _notifications.GetUserNotificationsAsync(_player.Id, 20, 20);

        first.Notifications.Should().HaveCount(20);
        first.HasMore.Should().BeTrue();
        second.Notifications.Should().HaveCount(10);
        second.HasMore.Should().BeFalse();
        second.TotalCount.Should().Be(30);
    }

    [Theory]
    [InlineData(-1, 20, 20)]            // a negative offset reads from the start
    [InlineData(int.MinValue, 5, 5)]
    [InlineData(0, -1, 0)]              // a negative limit reads nothing
    [InlineData(0, int.MinValue, 0)]
    [InlineData(-10, -10, 0)]
    [InlineData(0, 1000, 30)]           // an oversized limit is capped at 50 (30 exist)
    public async Task Notifications_NegativeOrOversizedPaging_IsClampedNotRefused(int offset, int limit, int expected)
    {
        AddNotifications(30);

        var page = await _notifications.GetUserNotificationsAsync(_player.Id, offset, limit);

        page.Notifications.Should().HaveCount(expected);
        page.TotalCount.Should().Be(30);
    }

    [Fact]
    public void ClampPaging_KeepsValidValuesExactly()
    {
        RequestLimits.ClampPaging(40, 20, 50).Should().Be((40, 20));
        RequestLimits.ClampPaging(0, 50, 50).Should().Be((0, 50));
        RequestLimits.ClampPaging(-3, 51, 50).Should().Be((0, 50));
        RequestLimits.ClampPaging(7, -2, 50).Should().Be((7, 0));
    }
}
