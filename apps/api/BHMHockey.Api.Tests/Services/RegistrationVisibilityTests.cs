using BHMHockey.Api.Controllers;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Security.Claims;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// A player's own sign-up (POST /events/{id}/register) follows the game's visibility:
/// the rule GetByIdAsync applies. A game the player cannot see answers like one that
/// does not exist; a cancelled game and a deactivated account are refused. Every
/// refusal is the existing 400 { message } and writes nothing. The second half pins
/// the sign-ups that must keep working, and the organizer paths that stay exempt.
/// All data here is invented.
/// </summary>
public class RegistrationVisibilityTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Organization _org;
    private readonly User _admin, _member, _outsider;
    private readonly EventService _sut;

    public RegistrationVisibilityTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);

        _admin = AddUser("Orla", "Organizer");
        _member = AddUser("Mia", "Member");
        _outsider = AddUser("Otto", "Outsider");
        _org = new Organization { Name = "Example League", CreatorId = _admin.Id, IsPrivate = true };
        _context.Organizations.Add(_org);
        _context.OrganizationAdmins.Add(new OrganizationAdmin { OrganizationId = _org.Id, UserId = _admin.Id });
        _context.OrganizationSubscriptions.Add(new OrganizationSubscription { OrganizationId = _org.Id, UserId = _member.Id });
        _context.SaveChanges();

        var push = Mock.Of<INotificationService>();
        var admins = new OrganizationAdminService(_context);
        _sut = new EventService(_context, push, admins,
            new WaitlistService(_context, push, NullLogger<WaitlistService>.Instance),
            new OrganizationWaiverService(_context, admins, NullLogger<OrganizationWaiverService>.Instance),
            NullLogger<EventService>.Instance);
    }

    public void Dispose() => _context.Dispose();

    // ----------------------------------------------------------------- helpers

    private User AddUser(string first, string last, bool active = true)
    {
        var u = new User
        {
            Email = $"{first}.{last}@example.test".ToLowerInvariant(), FirstName = first, LastName = last,
            Role = "Player", IsActive = active,
            Positions = new Dictionary<string, string> { ["skater"] = "Silver" },
        };
        _context.Users.Add(u);
        _context.SaveChanges();
        return u;
    }

    private Event Game(string visibility = "Public", string status = "Published", bool inOrg = true, Guid? creatorId = null, decimal cost = 0)
    {
        var e = new Event
        {
            OrganizationId = inOrg ? _org.Id : null, CreatorId = creatorId ?? _admin.Id, Name = "Example game",
            EventDate = DateTime.UtcNow.AddDays(3), Duration = 60, MaxPlayers = 10, Cost = cost,
            Status = status, Visibility = visibility,
        };
        _context.Events.Add(e);
        _context.SaveChanges();
        return e;
    }

    private async Task<int> RegistrationCount(Event evt) =>
        await _context.EventRegistrations.AsNoTracking().CountAsync(r => r.EventId == evt.Id);

    private async Task AssertRefused(Event evt, User user, string message)
    {
        var act = async () => await _sut.RegisterAsync(evt.Id, user.Id);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage(message);
        (await RegistrationCount(evt)).Should().Be(0, "a refused sign-up writes nothing");
    }

    // ------------------------------------------------------------- the refusals

    [Fact]
    public async Task MembersOnlyGame_NonMember_IsRefusedLikeAMissingGame()
    {
        var evt = Game("OrganizationMembers");

        await AssertRefused(evt, _outsider, "Event not found");
    }

    [Fact]
    public async Task InviteOnlyGame_AnyoneButItsManagers_IsRefusedLikeAMissingGame()
    {
        var evt = Game("InviteOnly");

        await AssertRefused(evt, _member, "Event not found");
        await AssertRefused(evt, _outsider, "Event not found");
    }

    [Fact]
    public async Task InvisibleGame_SaysExactlyWhatAMissingGameSays()
    {
        var evt = Game("OrganizationMembers");

        var invisible = async () => await _sut.RegisterAsync(evt.Id, _outsider.Id);
        var missing = async () => await _sut.RegisterAsync(Guid.NewGuid(), _outsider.Id);

        var a = (await invisible.Should().ThrowAsync<InvalidOperationException>()).Which.Message;
        var b = (await missing.Should().ThrowAsync<InvalidOperationException>()).Which.Message;
        a.Should().Be(b);
    }

    [Fact]
    public async Task DraftGame_NonManager_IsRefusedLikeAMissingGame()
    {
        // A draft is visible only to the people who can publish it (GetByIdAsync's rule)
        var evt = Game("Public", status: "Draft");

        await AssertRefused(evt, _member, "Event not found");
    }

    [Fact]
    public async Task DraftGame_Manager_StillGetsTheNotPublishedYetMessage()
    {
        var evt = Game("Public", status: "Draft");

        await AssertRefused(evt, _admin, "*hasn't been published*");
    }

    [Theory]
    [InlineData("Public")]
    [InlineData("OrganizationMembers")]
    public async Task CancelledGame_IsRefused_EvenForSomeoneWhoCanSeeIt(string visibility)
    {
        var evt = Game(visibility, status: "Cancelled");

        await AssertRefused(evt, _member, EventService.EventCancelledMessage);
        await AssertRefused(evt, _admin, EventService.EventCancelledMessage);
    }

    [Fact]
    public async Task CancelledGame_ThatThePlayerCannotSee_StillAnswersLikeAMissingGame()
    {
        var evt = Game("OrganizationMembers", status: "Cancelled");

        await AssertRefused(evt, _outsider, "Event not found");
    }

    [Fact]
    public async Task DeactivatedAccount_IsRefused()
    {
        var gone = AddUser("Dana", "Deleted", active: false);
        var evt = Game("Public");

        await AssertRefused(evt, gone, EventService.AccountDeactivatedMessage);
    }

    [Fact]
    public async Task MemberWhoLeftTheOrganization_CannotReRegisterForItsMembersOnlyGame()
    {
        var evt = Game("OrganizationMembers");
        var leaver = AddUser("Lee", "Leaver");
        _context.EventRegistrations.Add(new EventRegistration { EventId = evt.Id, UserId = leaver.Id, Status = "Cancelled" });
        _context.SaveChanges();

        var act = async () => await _sut.RegisterAsync(evt.Id, leaver.Id);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Event not found");
        (await _context.EventRegistrations.AsNoTracking().SingleAsync(r => r.UserId == leaver.Id)).Status.Should().Be("Cancelled");
    }

    /// <summary>The refusal reaches the app as 400 { message } - never a 401, which would end the session.</summary>
    [Fact]
    public async Task Controller_AnswersAnInvisibleGameWith400AndAMessage()
    {
        var evt = Game("OrganizationMembers");
        var controller = new EventsController(_sut, Mock.Of<IWaitlistService>(), NullLogger<EventsController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, _outsider.Id.ToString()) }, "TestAuth"))
                }
            }
        };

        var result = await controller.Register(evt.Id, new RegisterForEventRequest(null));

        var bad = result.Result.Should().BeOfType<BadRequestObjectResult>().Subject;
        bad.StatusCode.Should().Be(400);
        bad.Value!.GetType().GetProperty("message")!.GetValue(bad.Value).Should().Be("Event not found");
    }

    // ------------------------------------------------- sign-ups that still work

    [Fact]
    public async Task MembersOnlyGame_Member_Registers()
    {
        var evt = Game("OrganizationMembers");

        var result = await _sut.RegisterAsync(evt.Id, _member.Id);

        result.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task PublicGame_Anyone_Registers_EvenInAPrivateOrganization()
    {
        var evt = Game("Public");

        (await _sut.RegisterAsync(evt.Id, _outsider.Id)).Status.Should().Be("Registered");
        (await _sut.RegisterAsync(evt.Id, _member.Id)).Status.Should().Be("Registered");
    }

    [Fact]
    public async Task StandalonePublicGame_Anyone_Registers()
    {
        var evt = Game("Public", inOrg: false);

        (await _sut.RegisterAsync(evt.Id, _outsider.Id)).Status.Should().Be("Registered");
    }

    [Theory]
    [InlineData("OrganizationMembers")]
    [InlineData("InviteOnly")]
    public async Task OrganizationAdmin_RegistersForTheirOwnGame_WhateverItsVisibility(string visibility)
    {
        // The admin is not a subscriber here: the admin seat alone is enough, as in GetByIdAsync
        var evt = Game(visibility);

        (await _sut.RegisterAsync(evt.Id, _admin.Id)).Status.Should().Be("Registered");
    }

    [Fact]
    public async Task Creator_RegistersForTheirOwnStandaloneInviteOnlyGame()
    {
        var creator = AddUser("Cleo", "Creator");
        var evt = Game("InviteOnly", inOrg: false, creatorId: creator.Id);

        (await _sut.RegisterAsync(evt.Id, creator.Id)).Status.Should().Be("Registered");
    }

    [Fact]
    public async Task ReRegisteringAfterCancelling_StillWorks()
    {
        var evt = Game("OrganizationMembers");
        (await _sut.RegisterAsync(evt.Id, _member.Id)).Status.Should().Be("Registered");
        (await _sut.CancelRegistrationAsync(evt.Id, _member.Id)).Should().BeTrue();

        var again = await _sut.RegisterAsync(evt.Id, _member.Id);

        again.Status.Should().Be("Registered");
        (await RegistrationCount(evt)).Should().Be(1, "the cancelled row is reactivated, not duplicated");
    }

    [Fact]
    public async Task PaidMembersOnlyGame_Member_StillJoinsTheWaitlistFirst()
    {
        var evt = Game("OrganizationMembers", cost: 20);

        var result = await _sut.RegisterAsync(evt.Id, _member.Id);

        result.Status.Should().Be("Waitlisted");
    }

    // ------------------------------------------- organizer paths stay exempt

    [Fact]
    public async Task OrganizerAddPlayer_StillPlacesSomeoneWhoCannotSeeTheGame()
    {
        var evt = Game("OrganizationMembers");

        var reg = await _sut.AddUserToWaitlistAsync(evt.Id, _outsider.Id, _admin.Id, "Skater");

        reg.Status.Should().Be("Registered");
    }

    [Fact]
    public async Task OrganizerGuestPlayer_StillWorksOnAnInviteOnlyGame()
    {
        var evt = Game("InviteOnly");

        var reg = await _sut.CreateGhostPlayerAsync(evt.Id, _admin.Id, "Gus", "Guest", "Skater", null);

        reg.Status.Should().Be("Registered");
    }
}
