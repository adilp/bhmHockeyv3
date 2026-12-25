using System.Data;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

public class EventService : IEventService
{
    private readonly AppDbContext _context;
    private readonly INotificationService _notificationService;
    private readonly IOrganizationAdminService _adminService;
    private readonly IWaitlistService _waitlistService;
    private readonly IOrganizationWaiverService _waiverService;
    private readonly ILogger<EventService> _logger;
    private static readonly HashSet<string> ValidSkillLevels = new() { "Gold", "Silver", "Bronze", "D-League" };
    private static readonly HashSet<string> ValidVisibilities = new() { "Public", "OrganizationMembers", "InviteOnly" };

    // Global fallback for "new events start as drafts", used when neither the request
    // nor the organization expresses a preference.
    public const bool DefaultStartAsDraft = true;

    // Central Time Zone for displaying times to users (local community app)
    private static readonly TimeZoneInfo CentralTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    /// <summary>What a player sees (in any app version) on trying to sign up for a league game.</summary>
    public const string LeagueGameSignUpMessage = "This is a league game. Your team's captain sets the lineup.";
    /// <summary>What an organizer sees on trying a pickup roster tool on a league game (e.g. from an older app).</summary>
    public const string LeagueGameOrganizerMessage = "This is a league game. Its lineups are set by the team captains in the league screens.";

    /// <summary>
    /// League games take no sign-ups and no pickup roster tools: their lineups belong to
    /// the captains (LeagueScheduleService / the lineup routes). Refuses with a 400 message.
    /// </summary>
    private async Task RefuseLeagueGameAsync(Guid eventId, string message)
    {
        if (await _context.Events.AnyAsync(e => e.Id == eventId && e.LeagueSeasonId != null))
        {
            _logger.LogWarning("Pickup roster action refused on league game {EventId}", eventId);
            throw new InvalidOperationException(message);
        }
    }

    public EventService(
        AppDbContext context,
        INotificationService notificationService,
        IOrganizationAdminService adminService,
        IWaitlistService waitlistService,
        IOrganizationWaiverService waiverService,
        ILogger<EventService> logger)
    {
        _context = context;
        _notificationService = notificationService;
        _adminService = adminService;
        _waitlistService = waitlistService;
        _waiverService = waiverService;
        _logger = logger;
    }

    private void ValidateSkillLevels(List<string>? skillLevels)
    {
        if (skillLevels == null || skillLevels.Count == 0) return;

        foreach (var level in skillLevels)
        {
            if (!ValidSkillLevels.Contains(level))
            {
                throw new InvalidOperationException($"Invalid skill level: '{level}'. Valid values: Gold, Silver, Bronze, D-League");
            }
        }
    }

    private static void ValidateVisibility(string visibility)
    {
        if (!ValidVisibilities.Contains(visibility))
        {
            throw new InvalidOperationException(
                $"Invalid visibility: '{visibility}'. Valid values: Public, OrganizationMembers, InviteOnly");
        }
    }

    /// <summary>
    /// Returns true if roster-related notifications should be sent for this event.
    /// Notifications are suppressed while roster is unpublished (draft mode).
    /// </summary>
    private bool ShouldSendRosterNotification(Event evt)
    {
        return evt.IsRosterPublished;
    }

    /// <summary>
    /// Check if user can manage an event.
    /// For standalone events: only the creator can manage.
    /// For org-linked events: any org admin can manage.
    /// </summary>
    private async Task<bool> CanUserManageEventAsync(Event evt, Guid userId)
    {
        if (evt.OrganizationId.HasValue)
        {
            // Org-linked event: check if user is org admin
            return await _adminService.IsUserAdminAsync(evt.OrganizationId.Value, userId);
        }
        else
        {
            // Standalone event: only creator can manage
            return evt.CreatorId == userId;
        }
    }

    /// <summary>
    /// Public method to check if user can manage an event by ID.
    /// Used by controller for authorization checks.
    /// </summary>
    public async Task<bool> CanUserManageEventAsync(Guid eventId, Guid userId)
    {
        var evt = await _context.Events.FindAsync(eventId);
        if (evt == null) return false;

        return await CanUserManageEventAsync(evt, userId);
    }

    public async Task<EventDto> CreateAsync(CreateEventRequest request, Guid creatorId)
    {
        // A game can only be posted under an organization by one of its admins. The game
        // carries the organization's name, places its auto-roster regulars and notifies its
        // subscribers, so this is checked first - before anything is validated, saved or
        // sent. A missing or deactivated organization is refused the same way, so the
        // answer does not say which organizations exist.
        Organization? organization = null;
        if (request.OrganizationId.HasValue)
        {
            organization = await _context.Organizations.FindAsync(request.OrganizationId.Value);
            if (organization == null || !organization.IsActive
                || !await _adminService.IsUserAdminAsync(organization.Id, creatorId))
            {
                _logger.LogWarning(
                    "Event creation denied: user {UserId} is not an admin of an active organization {OrganizationId}",
                    creatorId, request.OrganizationId.Value);
                throw new UnauthorizedAccessException("You must be an admin of the organization to create an event for it");
            }
        }

        // Validate visibility rules
        var visibility = request.Visibility ?? "Public";
        ValidateVisibility(visibility);
        if (visibility == "OrganizationMembers" && !request.OrganizationId.HasValue)
        {
            throw new InvalidOperationException("OrganizationMembers visibility requires an organization");
        }

        ValidateSkillLevels(request.SkillLevels);
        RequestLimits.ValidateNewEvent(request, DateTime.UtcNow); // sizes and ranges only

        // Default duration to 60 minutes if not provided
        var duration = request.Duration ?? 60;

        // Three-tier resolution for "start as draft": per-event request wins, then the
        // organization's default, then the global default.
        var startAsDraft = request.StartAsDraft ?? organization?.DefaultStartAsDraft ?? DefaultStartAsDraft;

        var evt = new Event
        {
            Status = startAsDraft ? "Draft" : "Published",
            OrganizationId = request.OrganizationId,
            CreatorId = creatorId,
            Name = string.IsNullOrWhiteSpace(request.Name) ? null : request.Name,
            Description = request.Description,
            EventDate = request.EventDate,
            Duration = duration,
            Venue = request.Venue,
            MaxPlayers = request.MaxPlayers,
            Cost = request.Cost,
            RegistrationDeadline = request.RegistrationDeadline,
            Visibility = visibility,
            SkillLevels = request.SkillLevels,
            GroupMeLink = GroupMeLinkValidator.Normalize(request.GroupMeLink),
            ShowWaitlistBeforePublish = request.ShowWaitlistBeforePublish ?? false
        };

        _context.Events.Add(evt);

        if (evt.OrganizationId.HasValue)
        {
            // Create the event and place the org's auto-roster regulars atomically:
            // a failure mid-placement must not leave a partially-rostered event committed.
            // Serializable matches the cancellation/promotion paths elsewhere in this service.
            await using var transaction = await _context.Database
                .BeginTransactionAsync(IsolationLevel.Serializable);
            try
            {
                await _context.SaveChangesAsync();

                // Load organization for MapToDto and auto-roster placement
                evt.Organization = organization;

                // Auto-add the org's regulars before subscribers are notified,
                // so they're placed before anyone else can register
                if (request.ApplyAutoRoster)
                {
                    await ApplyAutoRosterAsync(evt);
                }

                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            // Notify organization subscribers AFTER commit so a rollback can't send a
            // "New Game" blast for an event that was never persisted. Drafts are invisible
            // to members, so the blast waits until the organizer publishes.
            if (!startAsDraft)
            {
                await NotifyOrganizationSubscribersOfNewEventAsync(evt);
            }
        }
        else
        {
            await _context.SaveChangesAsync();
        }

        return await MapToDto(evt, creatorId);
    }

    /// <summary>
    /// Sends the "New Game" blast to the organization's subscribers. Fired when an event
    /// first becomes visible to members - at creation for non-drafts, at publish for drafts.
    /// Returns the number of subscribers notified (push and/or notification center).
    /// </summary>
    private async Task<int> NotifyOrganizationSubscribersOfNewEventAsync(Event evt)
    {
        var orgName = evt.Organization?.Name ?? "An organization";
        var venueText = !string.IsNullOrWhiteSpace(evt.Venue) ? $" - {evt.Venue}" : "";
        // Convert UTC to Central Time for display
        var localEventDate = TimeZoneInfo.ConvertTimeFromUtc(evt.EventDate, CentralTimeZone);

        var recipientCount = await _context.OrganizationSubscriptions
            .CountAsync(s => s.OrganizationId == evt.OrganizationId!.Value && s.NotificationEnabled && s.User.IsActive);

        await _notificationService.NotifyOrganizationSubscribersAsync(
            evt.OrganizationId!.Value,
            $"New Game: {evt.Name}",
            $"{orgName} posted a new game on {localEventDate:MMM d} at {localEventDate:h:mm tt}{venueText}",
            new { eventId = evt.Id.ToString(), type = "new_event" },
            type: "new_event",
            eventId: evt.Id
        );

        return recipientCount;
    }

    /// <summary>
    /// Publish a draft event (manager only): makes it visible to members, opens
    /// self-registration, and sends the "New Game" blast to org subscribers.
    /// Separate from PublishRosterAsync, which reveals teams and waitlist positions later.
    /// </summary>
    public async Task<PublishResultDto> PublishEventAsync(Guid eventId, Guid organizerId)
    {
        var evt = await _context.Events
            .Include(e => e.Organization)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
            return new PublishResultDto(false, "Event not found", 0);

        if (!await CanUserManageEventAsync(evt, organizerId))
            throw new UnauthorizedAccessException("You don't have permission to manage this event");

        if (evt.Status == "Cancelled")
            return new PublishResultDto(false, "This event has been cancelled", 0);

        // Guards the notification against firing twice - only a Draft can be published
        if (evt.Status != "Draft")
            return new PublishResultDto(false, "Event is already published", 0);

        evt.Status = "Published";
        evt.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        // Standalone events have no subscriber audience - same as creating one live
        var notifiedCount = evt.OrganizationId.HasValue
            ? await NotifyOrganizationSubscribersOfNewEventAsync(evt)
            : 0;

        return new PublishResultDto(true, "Event published successfully", notifiedCount);
    }

    /// <summary>
    /// Auto-adds the organization's auto-roster members to a newly created org event.
    /// Mirrors organizer manual adds (AddUserToWaitlistAsync): positions are not validated
    /// against user profiles, paid events do NOT force waitlisting, and no payment deadline is set.
    /// Goalies always go direct to roster (they never count against MaxPlayers); skaters fill
    /// the roster in list order and overflow to the waitlist.
    /// </summary>
    private async Task ApplyAutoRosterAsync(Event evt)
    {
        var autoRosterMembers = await _context.OrganizationAutoRosterMembers
            .Include(m => m.User)
            .Where(m => m.OrganizationId == evt.OrganizationId!.Value)
            .OrderBy(m => m.SortOrder)
            .ToListAsync();

        if (autoRosterMembers.Count == 0)
        {
            return;
        }

        var subscriberIds = (await _context.OrganizationSubscriptions
            .Where(s => s.OrganizationId == evt.OrganizationId!.Value)
            .Select(s => s.UserId)
            .ToListAsync()).ToHashSet();

        var isPaidEvent = evt.Cost > 0;
        var skaterCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == evt.Id && r.Status == "Registered" && r.RegisteredPosition != "Goalie");

        foreach (var member in autoRosterMembers)
        {
            if (!member.User.IsActive || !subscriberIds.Contains(member.UserId))
            {
                _logger.LogInformation(
                    "Auto-roster: skipped user {UserId} for event {EventId} (inactive or no longer subscribed)",
                    member.UserId, evt.Id);
                continue;
            }

            var alreadyRegistered = await _context.EventRegistrations
                .AnyAsync(r => r.EventId == evt.Id && r.UserId == member.UserId
                    && (r.Status == "Registered" || r.Status == "Waitlisted"));
            if (alreadyRegistered)
            {
                continue;
            }

            var isGoalie = member.Position == "Goalie";
            var registration = new EventRegistration
            {
                EventId = evt.Id,
                UserId = member.UserId,
                RegisteredPosition = member.Position,
                PaymentStatus = isPaidEvent ? "Pending" : null
            };

            if (isGoalie || skaterCount < evt.MaxPlayers)
            {
                registration.Status = "Registered";
                registration.TeamAssignment = await DetermineTeamAssignmentAsync(evt.Id, member.Position);
                if (!isGoalie)
                {
                    skaterCount++;
                }
            }
            else
            {
                registration.Status = "Waitlisted";
                registration.WaitlistPosition = await _waitlistService.GetNextWaitlistPositionAsync(evt.Id);
            }

            _context.EventRegistrations.Add(registration);
            // Save per member so team balancing and waitlist positions see prior rows
            await _context.SaveChangesAsync();

            // Same notification gating as manual organizer adds
            if (evt.IsRosterPublished)
            {
                if (registration.Status == "Registered")
                {
                    await NotifyUserAddedToRosterAsync(evt, member.User, registration.TeamAssignment);
                }
                else
                {
                    await NotifyUserAddedToWaitlistAsync(evt, member.User, registration.WaitlistPosition ?? 1);
                }
            }
        }
    }

    public async Task<List<EventDto>> GetAllAsync(Guid? currentUserId = null)
    {
        // Get user's organization subscriptions for visibility filtering
        var userSubscribedOrgIds = currentUserId.HasValue
            ? await _context.OrganizationSubscriptions
                .Where(s => s.UserId == currentUserId.Value)
                .Select(s => s.OrganizationId)
                .ToListAsync()
            : new List<Guid>();

        var events = await _context.Events
            .Include(e => e.Organization)
            .Include(e => e.Registrations)
            .Where(e => e.Status != "Cancelled" && e.EventDate >= DateTime.UtcNow)
            .OrderBy(e => e.EventDate)
            .ToListAsync();

        // Filter by visibility
        var visibleEvents = new List<Event>();
        foreach (var evt in events)
        {
            if (await CanUserSeeEventAsync(evt, currentUserId, userSubscribedOrgIds))
            {
                visibleEvents.Add(evt);
            }
        }

        var dtos = new List<EventDto>();
        foreach (var evt in visibleEvents)
        {
            dtos.Add(await MapToDto(evt, currentUserId));
        }

        return dtos;
    }

    /// <summary>
    /// Determines if a user can see an event based on visibility rules.
    /// Phase B: Will add InviteOnly check against EventInvitation table.
    /// </summary>
    private async Task<bool> CanUserSeeEventAsync(Event evt, Guid? currentUserId, List<Guid> userSubscribedOrgIds)
    {
        // Drafts exist only for the people who can publish them - checked before the
        // creator/visibility rules below, which would otherwise let a non-admin creator
        // of an org event see a draft they cannot manage
        if (evt.Status == "Draft")
        {
            return currentUserId.HasValue && await CanUserManageEventAsync(evt, currentUserId.Value);
        }

        // Creator can always see their own events
        if (currentUserId.HasValue && evt.CreatorId == currentUserId.Value)
        {
            return true;
        }

        // Org admins can always see their org's events
        if (currentUserId.HasValue && evt.OrganizationId.HasValue)
        {
            var isOrgAdmin = await _adminService.IsUserAdminAsync(evt.OrganizationId.Value, currentUserId.Value);
            if (isOrgAdmin)
            {
                return true;
            }
        }

        return evt.Visibility switch
        {
            "Public" => true,
            "OrganizationMembers" => evt.OrganizationId.HasValue && userSubscribedOrgIds.Contains(evt.OrganizationId.Value),
            "InviteOnly" => false, // Phase B: Check EventInvitation table
            _ => true // Default to visible for unknown visibility types
        };
    }

    /// <summary>
    /// Past games the user was part of: ones they manage, plus ones they were
    /// actually rostered for. Waitlisted-but-never-promoted is excluded - they
    /// did not play. Newest first, since recent games are what get looked up.
    /// </summary>
    public async Task<List<EventDto>> GetPastForUserAsync(Guid currentUserId)
    {
        var now = DateTime.UtcNow;

        // Rostered games count as "played"; waitlisted-but-never-promoted does not
        var playedIds = await _context.EventRegistrations
            .Where(r => r.UserId == currentUserId && r.Status == "Registered")
            .Select(r => r.EventId)
            .ToListAsync();

        var adminOrgIds = await _context.OrganizationAdmins
            .Where(a => a.UserId == currentUserId)
            .Select(a => a.OrganizationId)
            .ToListAsync();

        // Mirrors CanUserManageEventAsync (org admin for org events, creator for
        // standalone) but as one query instead of a permission check per event.
        // Drafts are managers-only, so a played draft never surfaces for the player.
        var events = await _context.Events
            .Include(e => e.Organization)
            .Include(e => e.Registrations)
            .Where(e => e.Status != "Cancelled"
                && e.EventDate < now
                && ((e.Status != "Draft" && playedIds.Contains(e.Id))
                    || (e.OrganizationId == null && e.CreatorId == currentUserId)
                    || (e.OrganizationId != null && adminOrgIds.Contains(e.OrganizationId.Value))))
            .OrderByDescending(e => e.EventDate)
            .ToListAsync();

        var result = new List<EventDto>();
        foreach (var evt in events)
        {
            result.Add(await MapToDto(evt, currentUserId));
        }

        return result;
    }

    public async Task<List<EventDto>> GetByOrganizationAsync(Guid organizationId, Guid? currentUserId = null)
    {
        // Check if user is subscribed to this organization
        var isSubscribed = currentUserId.HasValue &&
            await _context.OrganizationSubscriptions
                .AnyAsync(s => s.UserId == currentUserId.Value && s.OrganizationId == organizationId);

        var userSubscribedOrgIds = isSubscribed ? new List<Guid> { organizationId } : new List<Guid>();

        var events = await _context.Events
            .Include(e => e.Organization)
            .Include(e => e.Registrations)
            .Where(e => e.OrganizationId == organizationId && e.Status != "Cancelled")
            .OrderBy(e => e.EventDate)
            .ToListAsync();

        // Filter by visibility
        var visibleEvents = new List<Event>();
        foreach (var evt in events)
        {
            if (await CanUserSeeEventAsync(evt, currentUserId, userSubscribedOrgIds))
            {
                visibleEvents.Add(evt);
            }
        }

        var dtos = new List<EventDto>();
        foreach (var evt in visibleEvents)
        {
            dtos.Add(await MapToDto(evt, currentUserId));
        }

        return dtos;
    }

    public async Task<EventDto?> GetByIdAsync(Guid id, Guid? currentUserId = null)
    {
        var evt = await _context.Events
            .Include(e => e.Organization)
            .Include(e => e.Registrations)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (evt == null) return null;

        // Check visibility
        var userSubscribedOrgIds = currentUserId.HasValue && evt.OrganizationId.HasValue
            ? await _context.OrganizationSubscriptions
                .Where(s => s.UserId == currentUserId.Value && s.OrganizationId == evt.OrganizationId.Value)
                .Select(s => s.OrganizationId)
                .ToListAsync()
            : new List<Guid>();

        if (!await CanUserSeeEventAsync(evt, currentUserId, userSubscribedOrgIds))
        {
            return null; // User cannot see this event
        }

        return await MapToDto(evt, currentUserId);
    }

    public async Task<EventDto?> UpdateAsync(Guid id, UpdateEventRequest request, Guid userId)
    {
        var evt = await _context.Events
            .Include(e => e.Organization)
            .Include(e => e.Registrations)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (evt == null) return null;

        // Check if user can manage this event
        if (!await CanUserManageEventAsync(evt, userId)) return null;

        RequestLimits.ValidateEventUpdate(request, evt, DateTime.UtcNow); // sizes and ranges only, and only of fields that changed

        if (request.Name != null) evt.Name = request.Name;
        if (request.Description != null) evt.Description = request.Description;
        if (request.EventDate.HasValue)
        {
            if (evt.EventDate != request.EventDate.Value)
            {
                evt.NotFullReminderSentAt = null; // Reset so reminder fires for new date
            }
            evt.EventDate = request.EventDate.Value;
        }
        if (request.Duration.HasValue) evt.Duration = request.Duration.Value;
        if (request.Venue != null) evt.Venue = request.Venue;
        if (request.MaxPlayers.HasValue) evt.MaxPlayers = request.MaxPlayers.Value;
        if (request.Cost.HasValue) evt.Cost = request.Cost.Value;
        // A null deadline here means "leave it as it is"; removing one is
        // ClearRegistrationDeadlineAsync
        if (request.RegistrationDeadline.HasValue) evt.RegistrationDeadline = request.RegistrationDeadline;
        var wasCancelled = evt.Status == "Cancelled";
        var wasDraft = evt.Status == "Draft";
        if (request.Status != null)
        {
            // Publishing a draft has to go through PublishEventAsync, which is what
            // sends the "New Game" blast - a plain status edit would skip it
            if (evt.Status == "Draft" && request.Status != "Draft" && request.Status != "Cancelled")
            {
                throw new InvalidOperationException("Use the publish endpoint to publish a draft event");
            }
            evt.Status = request.Status;
        }

        // Handle visibility changes
        if (request.Visibility != null)
        {
            // Only a change of visibility is validated: the edit form sends the current
            // value back with every save, and a row written before this rule existed must
            // stay editable even if it holds a value that would be refused today.
            if (request.Visibility != evt.Visibility)
            {
                ValidateVisibility(request.Visibility);
            }

            // Validate OrganizationMembers requires an organization
            if (request.Visibility == "OrganizationMembers" && !evt.OrganizationId.HasValue)
            {
                throw new InvalidOperationException("OrganizationMembers visibility requires an organization");
            }
            evt.Visibility = request.Visibility;
        }

        // Handle skill level changes
        if (request.SkillLevels != null)
        {
            ValidateSkillLevels(request.SkillLevels);
            evt.SkillLevels = request.SkillLevels;
        }

        // Handle slot position label changes
        if (request.SlotPositionLabels != null)
        {
            evt.SlotPositionLabels = request.SlotPositionLabels;
        }

        // Empty/whitespace clears the override (Normalize returns null, falls back to org); null leaves unchanged
        if (request.GroupMeLink != null)
        {
            evt.GroupMeLink = GroupMeLinkValidator.Normalize(request.GroupMeLink);
        }

        if (request.ShowWaitlistBeforePublish.HasValue)
        {
            evt.ShowWaitlistBeforePublish = request.ShowWaitlistBeforePublish.Value;
        }

        evt.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        // Cancelling through an edit tells the players exactly as the cancel button does
        if (!wasCancelled && evt.Status == "Cancelled")
        {
            await NotifyPlayersEventCancelledAsync(evt, userId, wasDraft);
        }

        return await MapToDto(evt, userId);
    }

    /// <summary>
    /// Removes a game's registration deadline, so sign-ups stay open until the
    /// game is played. An edit cannot do this: it reads a missing deadline as
    /// "unchanged". Null when the game does not exist or the caller cannot manage it.
    /// </summary>
    public async Task<EventDto?> ClearRegistrationDeadlineAsync(Guid id, Guid userId)
    {
        var evt = await _context.Events
            .Include(e => e.Organization)
            .Include(e => e.Registrations)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (evt == null) return null;
        if (!await CanUserManageEventAsync(evt, userId)) return null;

        if (evt.RegistrationDeadline != null)
        {
            evt.RegistrationDeadline = null;
            evt.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }

        return await MapToDto(evt, userId);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid userId)
    {
        var evt = await _context.Events
            .FirstOrDefaultAsync(e => e.Id == id);

        if (evt == null) return false;

        // Check if user can manage this event
        if (!await CanUserManageEventAsync(evt, userId)) return false;

        var wasCancelled = evt.Status == "Cancelled";
        var wasDraft = evt.Status == "Draft";

        evt.Status = "Cancelled";
        await _context.SaveChangesAsync();

        if (!wasCancelled)
        {
            await NotifyPlayersEventCancelledAsync(evt, userId, wasDraft);
        }

        return true;
    }

    /// <summary>
    /// Tells everyone on the roster or the waitlist that the game is off. Not
    /// sent for a draft (players never saw it), for a game that is already over,
    /// to guests, or to the person who cancelled it. A failure here is logged
    /// and never undoes the cancellation.
    /// </summary>
    private async Task NotifyPlayersEventCancelledAsync(Event evt, Guid cancelledByUserId, bool wasDraft)
    {
        if (wasDraft || HasEnded(evt, DateTime.UtcNow))
        {
            return;
        }

        try
        {
            var players = await _context.EventRegistrations
                .Where(r => r.EventId == evt.Id
                    && (r.Status == "Registered" || r.Status == "Waitlisted")
                    && r.UserId != cancelledByUserId
                    && r.User.IsActive
                    && !r.User.IsGhostPlayer)
                .Select(r => r.User)
                .Distinct()
                .ToListAsync();

            var localEventDate = TimeZoneInfo.ConvertTimeFromUtc(evt.EventDate, CentralTimeZone);
            var eventName = string.IsNullOrWhiteSpace(evt.Name) ? "The game" : evt.Name;
            var body = $"{eventName} on {localEventDate:MMM d} at {localEventDate:h:mm tt} has been cancelled.";

            foreach (var player in players)
            {
                await _notificationService.SendPushNotificationAsync(
                    player.PushToken ?? string.Empty,
                    "Game Cancelled",
                    body,
                    new { eventId = evt.Id.ToString(), type = "event_cancelled" },
                    userId: player.Id,
                    type: "event_cancelled",
                    organizationId: evt.OrganizationId,
                    eventId: evt.Id);
            }

            _logger.LogInformation("Event {EventId} cancelled by {UserId}: {Count} player(s) notified", evt.Id, cancelledByUserId, players.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event {EventId} was cancelled but its players could not be notified", evt.Id);
        }
    }

    /// <summary>A game has ended once its start plus its duration is past.</summary>
    public static bool HasEnded(Event evt, DateTime utcNow) =>
        evt.EventDate.AddMinutes(Math.Max(evt.Duration, 0)) < utcNow;

    /// <summary>The refusal given when someone is put on a game that <see cref="HasEnded"/>.</summary>
    public const string GameOverMessage = "This game has already been played";

    /// <summary>The refusal a player gets when signing up for a cancelled game.</summary>
    public const string EventCancelledMessage = "This event has been cancelled";

    /// <summary>The refusal a deactivated account gets when signing up (same words as login).</summary>
    public const string AccountDeactivatedMessage = "This account has been deleted";

    public async Task<RegistrationResultDto> RegisterAsync(Guid eventId, Guid userId, string? position = null)
    {
        // One sign-up at a time per game, from before the roster is counted
        // until the sign-up is saved: two people going for the last spot at the
        // same moment cannot both get it. Leaving without committing (any of the
        // refusals below) writes nothing.
        await using var rosterLock = await EventRosterLock.AcquireAsync(_context, eventId);

        var evt = await _context.Events
            .Include(e => e.Registrations)
            .Include(e => e.Creator)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
        {
            throw new InvalidOperationException("Event not found");
        }

        // A player may only sign up for a game they are allowed to see: the same rule
        // GetByIdAsync applies (CanUserSeeEventAsync). A game they cannot see answers
        // exactly like one that does not exist. Organizer-driven paths (add-player,
        // auto-roster, move-to-roster, guests) do not come through here.
        var registrantSubscribedOrgIds = evt.OrganizationId.HasValue
            ? await _context.OrganizationSubscriptions
                .Where(s => s.UserId == userId && s.OrganizationId == evt.OrganizationId.Value)
                .Select(s => s.OrganizationId)
                .ToListAsync()
            : new List<Guid>();
        if (!await CanUserSeeEventAsync(evt, userId, registrantSubscribedOrgIds))
        {
            _logger.LogWarning("Registration blocked for event {EventId}: user {UserId} is not allowed to see it", eventId, userId);
            throw new InvalidOperationException("Event not found");
        }

        // A league game: nobody signs up or joins a waitlist, in any app version
        if (evt.LeagueSeasonId != null)
        {
            _logger.LogWarning("Registration blocked for event {EventId}: it is a league game", eventId);
            throw new InvalidOperationException(LeagueGameSignUpMessage);
        }

        // A cancelled game takes no sign-ups
        if (evt.Status == "Cancelled")
        {
            _logger.LogWarning("Registration blocked for event {EventId}: the event has been cancelled", eventId);
            throw new InvalidOperationException(EventCancelledMessage);
        }

        // Drafts are not open for signups yet. Organizers place players directly
        // (add-player / auto-roster / guests), which bypasses this path.
        if (evt.Status == "Draft")
        {
            _logger.LogWarning("Registration blocked for event {EventId}: event is still a draft", eventId);
            throw new InvalidOperationException("This game hasn't been published yet. Signups open once the organizer publishes it.");
        }

        // Check registration deadline
        if (evt.RegistrationDeadline.HasValue && evt.RegistrationDeadline.Value < DateTime.UtcNow)
        {
            throw new InvalidOperationException("Registration deadline has passed");
        }

        // A game that is over takes no new sign-ups (nor waitlist joins): same refusal
        // path and response shape as a passed deadline. The organizer's add-player
        // refuses the same way (AddUserToWaitlistAsync); guests do not come through here.
        if (HasEnded(evt, DateTime.UtcNow))
        {
            _logger.LogWarning("Registration blocked for event {EventId}: the game has already been played", eventId);
            throw new InvalidOperationException(GameOverMessage);
        }

        // Get user to validate/determine position
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        // A deactivated (deleted) account cannot sign up, even while its token still works
        if (!user.IsActive)
        {
            _logger.LogWarning("Registration blocked for event {EventId}: account {UserId} is deactivated", eventId, userId);
            throw new InvalidOperationException(AccountDeactivatedMessage);
        }

        // Determine the position to register with
        var registeredPosition = DetermineRegistrationPosition(user, position);

        var existingReg = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == eventId && r.UserId == userId);

        // If already registered (not cancelled or waitlisted), throw error
        if (existingReg != null && (existingReg.Status == "Registered" || existingReg.Status == "Waitlisted"))
        {
            throw new InvalidOperationException("Already registered for this event");
        }

        // Self-registration waiver gate: org events with an active waiver require the
        // CURRENT version to be accepted first. Organizer-driven paths (auto-roster,
        // manual add, ghost creation) are intentionally NOT gated - the blocking
        // accept-or-leave gate catches those users in the app. Ghosts are exempt.
        if (evt.OrganizationId.HasValue && !user.IsGhostPlayer &&
            await _waiverService.IsAcceptanceRequiredAsync(evt.OrganizationId.Value, userId))
        {
            _logger.LogWarning("Registration blocked for event {EventId}: user {UserId} has not accepted the organization's current waiver", eventId, userId);
            throw new InvalidOperationException("Waiver acceptance required: you must accept this organization's current waiver before registering for this event.");
        }

        // Goalies don't count against MaxPlayers - only skaters do
        var skaterCount = evt.Registrations.Count(r => r.Status == "Registered" && r.RegisteredPosition != "Goalie");
        bool isFull = registeredPosition == "Goalie" ? false : skaterCount >= evt.MaxPlayers;
        bool isPaidEvent = evt.Cost > 0;

        // Event managers self-registering skip payment verification: they roster
        // directly as Verified when a spot is open (they'd be verifying themselves)
        bool isManager = await CanUserManageEventAsync(evt, userId);

        // Paid events: ALWAYS waitlist first (organizer verifies payment before adding to roster)
        // Free events: Only waitlist if roster is full
        if ((isPaidEvent && !isManager) || isFull)
        {
            // Add to waitlist
            var waitlistPosition = await _waitlistService.GetNextWaitlistPositionAsync(eventId);

            EventRegistration waitlistReg;
            if (existingReg != null)
            {
                // Re-activate cancelled registration as waitlisted
                existingReg.Status = "Waitlisted";
                existingReg.RegisteredAt = DateTime.UtcNow;
                existingReg.RegisteredPosition = registeredPosition;
                existingReg.WaitlistPosition = waitlistPosition;
                existingReg.TeamAssignment = null; // No team until promoted
                existingReg.PaymentStatus = isPaidEvent ? "Pending" : null;
                existingReg.PaymentMarkedAt = null;
                existingReg.PaymentVerifiedAt = null;
                existingReg.PromotedAt = null;
                existingReg.PaymentDeadlineAt = null;
                waitlistReg = existingReg;
            }
            else
            {
                // Create new waitlisted registration
                var registration = new EventRegistration
                {
                    EventId = eventId,
                    UserId = userId,
                    Status = "Waitlisted",
                    RegisteredPosition = registeredPosition,
                    WaitlistPosition = waitlistPosition,
                    PaymentStatus = isPaidEvent ? "Pending" : null
                };
                _context.EventRegistrations.Add(registration);
                waitlistReg = registration;
            }

            await _context.SaveChangesAsync();
            await rosterLock.CommitAsync();

            // Notify the organizers about the new waitlist signup
            await NotifyOrganizerNewWaitlistSignupAsync(evt, user, waitlistPosition);

            // Paid events: tell the player whether to pay now (spot open for their
            // rank) or hold off (organizer handles outreach when a spot opens)
            string message;
            bool? payEligible = null;
            if (isPaidEvent)
            {
                payEligible = await IsWaitlistedRegistrationPayEligibleAsync(evt, waitlistReg);
                message = payEligible.Value
                    ? $"Once your payment is verified, you'll be moved to the roster. Until then you are #{waitlistPosition} on the waitlist but the event is not yet full."
                    : $"You're #{waitlistPosition} on the waitlist. Don't pay yet - the organizer will reach out if a spot opens.";
            }
            else
            {
                message = $"Event is full. You're #{waitlistPosition} on the waitlist.";
            }

            return new RegistrationResultDto(
                "Waitlisted",
                waitlistPosition,
                message,
                payEligible
            );
        }
        else
        {
            // Open spot with no payment barrier (free event, or a manager
            // self-registering on a paid event - auto-verified): register directly
            var teamAssignment = await DetermineTeamAssignmentAsync(eventId, registeredPosition);
            var paymentStatus = isPaidEvent ? "Verified" : null;
            DateTime? paymentVerifiedAt = isPaidEvent ? DateTime.UtcNow : null;

            if (existingReg != null)
            {
                // Re-activate cancelled registration
                existingReg.Status = "Registered";
                existingReg.RegisteredAt = DateTime.UtcNow;
                existingReg.RegisteredPosition = registeredPosition;
                existingReg.TeamAssignment = teamAssignment;
                existingReg.WaitlistPosition = null;
                existingReg.PaymentStatus = paymentStatus;
                existingReg.PaymentMarkedAt = null;
                existingReg.PaymentVerifiedAt = paymentVerifiedAt;
                existingReg.PromotedAt = null;
                existingReg.PaymentDeadlineAt = null;
            }
            else
            {
                // Create new registration
                var registration = new EventRegistration
                {
                    EventId = eventId,
                    UserId = userId,
                    RegisteredPosition = registeredPosition,
                    TeamAssignment = teamAssignment,
                    PaymentStatus = paymentStatus,
                    PaymentVerifiedAt = paymentVerifiedAt
                };
                _context.EventRegistrations.Add(registration);
            }

            await _context.SaveChangesAsync();
            await rosterLock.CommitAsync();

            return new RegistrationResultDto(
                "Registered",
                null,
                "Successfully registered!"
            );
        }
    }

    /// <summary>
    /// Determines team assignment based on current team balance by position.
    /// Goalies are balanced with goalies, skaters with skaters.
    /// Assigns to the team with fewer players of the same position, defaulting to Black if equal.
    /// </summary>
    private async Task<string> DetermineTeamAssignmentAsync(Guid eventId, string registeredPosition)
    {
        var blackCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == eventId && r.Status == "Registered"
                && r.TeamAssignment == "Black" && r.RegisteredPosition == registeredPosition);
        var whiteCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == eventId && r.Status == "Registered"
                && r.TeamAssignment == "White" && r.RegisteredPosition == registeredPosition);

        return blackCount <= whiteCount ? "Black" : "White";
    }

    /// <summary>
    /// Determines which position to register with based on user's positions and the requested position.
    /// </summary>
    private string DetermineRegistrationPosition(Models.Entities.User user, string? requestedPosition)
    {
        // If user has no positions set up, they can't register
        if (user.Positions == null || user.Positions.Count == 0)
        {
            throw new InvalidOperationException("Please set up your positions in your profile before registering for events");
        }

        // If user has exactly one position, use it (ignore requestedPosition)
        if (user.Positions.Count == 1)
        {
            var singlePosition = user.Positions.Keys.First();
            return singlePosition == "goalie" ? "Goalie" : "Skater";
        }

        // User has multiple positions - they must specify which one
        if (string.IsNullOrEmpty(requestedPosition))
        {
            throw new InvalidOperationException("You have multiple positions. Please select which position you want to register as");
        }

        // Normalize and validate the requested position
        var normalizedPosition = requestedPosition.ToLowerInvariant();
        if (normalizedPosition != "goalie" && normalizedPosition != "skater")
        {
            throw new InvalidOperationException("Invalid position. Must be 'Goalie' or 'Skater'");
        }

        // Verify user has this position in their profile
        if (!user.Positions.ContainsKey(normalizedPosition))
        {
            throw new InvalidOperationException($"You don't have {requestedPosition} in your profile positions");
        }

        return normalizedPosition == "goalie" ? "Goalie" : "Skater";
    }

    public async Task<bool> CancelRegistrationAsync(Guid eventId, Guid userId)
    {
        var registration = await _context.EventRegistrations
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.EventId == eventId && r.UserId == userId);

        if (registration == null) return false;

        var wasRegistered = registration.Status == "Registered";
        var wasWaitlisted = registration.Status == "Waitlisted";

        // A player cannot drop from a game that is over, from the roster or the waitlist
        // (on a paid game an unverified player who played sits on the waitlist). Nothing
        // is written or sent; the controller answers 400 { message }. An organizer's
        // removal (RemoveRegistrationAsync) is not affected.
        if (wasRegistered || wasWaitlisted)
        {
            var evt = await _context.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId);
            if (evt != null && HasEnded(evt, DateTime.UtcNow))
            {
                _logger.LogWarning("Cancel blocked for event {EventId}, user {UserId}: the game has already been played", eventId, userId);
                throw new InvalidOperationException(GameOverMessage);
            }
        }

        // Cancel and promote as one step, taking turns with every other change
        // to this game's roster (see EventRosterLock)
        await using var transaction = await EventRosterLock.AcquireAsync(_context, eventId);

        PromotionResult? promotionResult = null;

        try
        {
            registration.Status = "Cancelled";
            registration.WaitlistPosition = null;
            registration.PaymentDeadlineAt = null;
            await _context.SaveChangesAsync();

            // If a registered user cancels, promote next from waitlist
            if (wasRegistered)
            {
                promotionResult = await _waitlistService.PromoteFromWaitlistAsync(
                    eventId,
                    spotCount: 1,
                    callerOwnsTransaction: true,  // We manage the transaction
                    freedPosition: registration.RegisteredPosition
                );
            }
            // If a waitlisted user cancels, renumber the waitlist
            else if (wasWaitlisted)
            {
                await _waitlistService.UpdateWaitlistPositionsAsync(eventId);
            }

            await transaction.CommitAsync();

            // Send notifications AFTER commit to prevent false notifications on rollback
            if (promotionResult != null)
            {
                await _waitlistService.SendPendingNotificationsAsync(
                    promotionResult.PendingNotifications);
            }

            // Managers need to know a spot opened, and who left it
            if (wasRegistered)
            {
                await NotifyManagersPlayerDroppedAsync(registration);
            }

            return true;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    /// <summary>
    /// The roster and waitlist as <paramref name="viewerUserId"/> may see it. Whoever can
    /// manage the event gets every field. Everyone else - including anonymous callers -
    /// gets what the roster screen draws (names, positions, badges, teams, order) with
    /// other people's contact, payment and waiver details blanked; see
    /// <see cref="RedactForViewer"/>. Every key stays in the response.
    /// </summary>
    public async Task<List<EventRegistrationDto>> GetRegistrationsAsync(Guid eventId, Guid? viewerUserId)
    {
        var full = await GetAllRegistrationsAsync(eventId);

        if (viewerUserId.HasValue && await CanUserManageEventAsync(eventId, viewerUserId.Value))
        {
            return full;
        }

        return full.Select(r => RedactForViewer(r, viewerUserId)).ToList();
    }

    /// <summary>
    /// What someone who does not manage the event sees of a registration. Their own row
    /// is returned untouched. On anyone else's row the account's email, phone number,
    /// Venmo handle and role, the payment status / timestamps / deadline and the waiver
    /// flag are blanked: "" for the non-nullable strings, null for the nullable fields,
    /// false for the flag - so the JSON keeps every key with the type clients expect.
    /// </summary>
    private static EventRegistrationDto RedactForViewer(EventRegistrationDto registration, Guid? viewerUserId)
    {
        if (viewerUserId.HasValue && registration.User.Id == viewerUserId.Value)
        {
            return registration;
        }

        return registration with
        {
            User = registration.User with
            {
                Email = string.Empty,
                PhoneNumber = null,
                VenmoHandle = null,
                Role = string.Empty
            },
            PaymentStatus = null,
            PaymentMarkedAt = null,
            PaymentVerifiedAt = null,
            PaymentDeadlineAt = null,
            HasNotAcceptedWaiver = false
        };
    }

    /// <summary>Every field of every registration. Callers decide who may see what.</summary>
    private async Task<List<EventRegistrationDto>> GetAllRegistrationsAsync(Guid eventId)
    {
        // Include both registered and waitlisted users (exclude cancelled)
        // Order by RosterOrder (null values last), then by RegisteredAt
        var registrations = await _context.EventRegistrations
            .Include(r => r.User)
            .Where(r => r.EventId == eventId && (r.Status == "Registered" || r.Status == "Waitlisted"))
            .OrderBy(r => r.RosterOrder == null ? 1 : 0)
            .ThenBy(r => r.RosterOrder)
            .ThenBy(r => r.RegisteredAt)
            .ToListAsync();

        // Batch load badges for all users to prevent N+1 queries
        var userIds = registrations.Select(r => r.User.Id).Distinct();
        var badgesByUser = await GetBadgesForUsersAsync(userIds);

        // Batch compute which real users still need to accept the org's active waiver
        var waiverUnaccepted = await GetWaiverUnacceptedUserIdsAsync(eventId, registrations);

        return registrations.Select(r => {
            var (topBadges, totalCount) = badgesByUser.TryGetValue(r.User.Id, out var badges)
                ? badges
                : (new List<UserBadgeDto>(), 0);

            return new EventRegistrationDto(
                r.Id,
                r.EventId,
                new UserDto(
                    r.User.Id,
                    r.User.Email,
                    r.User.FirstName,
                    r.User.LastName,
                    r.User.PhoneNumber,
                    r.User.Positions,
                    r.User.VenmoHandle,
                    r.User.Role,
                    r.User.CreatedAt,
                    topBadges,      // Top 3 badges
                    totalCount,     // Total badge count
                    r.User.IsGhostPlayer,
                    r.User.DLeagueTeam
                ),
                r.Status,
                r.RegisteredAt,
                r.RegisteredPosition,   // Position tracking
                r.PaymentStatus,        // Phase 4
                r.PaymentMarkedAt,      // Phase 4
                r.PaymentVerifiedAt,    // Phase 4
                r.TeamAssignment,       // Team assignment
                r.RosterOrder,          // Roster ordering
                r.WaitlistPosition,     // Phase 5 - Waitlist
                r.PromotedAt,           // Phase 5 - Waitlist
                r.PaymentDeadlineAt,    // Phase 5 - Waitlist
                r.IsWaitlisted,         // Phase 5 - Waitlist
                waiverUnaccepted.Contains(r.UserId)  // Waiver indicator (real users only)
            );
        }).ToList();
    }

    public async Task<List<EventRegistrationDto>> GetWaitlistWithBadgesAsync(Guid eventId)
    {
        var waitlist = await _waitlistService.GetWaitlistAsync(eventId);

        // Batch load badges for all users to prevent N+1 queries
        var userIds = waitlist.Select(r => r.User.Id).Distinct();
        var badgesByUser = await GetBadgesForUsersAsync(userIds);

        // Batch compute which real users still need to accept the org's active waiver
        var waiverUnaccepted = await GetWaiverUnacceptedUserIdsAsync(eventId, waitlist);

        return waitlist.Select(r => {
            var (topBadges, totalCount) = badgesByUser.TryGetValue(r.User.Id, out var badges)
                ? badges
                : (new List<UserBadgeDto>(), 0);

            return new EventRegistrationDto(
                r.Id,
                r.EventId,
                new UserDto(
                    r.User.Id,
                    r.User.Email,
                    r.User.FirstName,
                    r.User.LastName,
                    r.User.PhoneNumber,
                    r.User.Positions,
                    r.User.VenmoHandle,
                    r.User.Role,
                    r.User.CreatedAt,
                    topBadges,      // Top 3 badges
                    totalCount,     // Total badge count
                    r.User.IsGhostPlayer,
                    r.User.DLeagueTeam
                ),
                r.Status,
                r.RegisteredAt,
                r.RegisteredPosition,
                r.PaymentStatus,
                r.PaymentMarkedAt,
                r.PaymentVerifiedAt,
                r.TeamAssignment,
                r.RosterOrder,
                r.WaitlistPosition,
                r.PromotedAt,
                r.PaymentDeadlineAt,
                r.IsWaitlisted,
                waiverUnaccepted.Contains(r.UserId)  // Waiver indicator (real users only)
            );
        }).ToList();
    }

    /// <summary>
    /// User ids on this event that should show the "has not accepted waiver" flag:
    /// real (non-ghost) users without an acceptance of the org's ACTIVE waiver.
    /// Empty when the event is standalone or the org has no active waiver.
    /// </summary>
    private async Task<HashSet<Guid>> GetWaiverUnacceptedUserIdsAsync(Guid eventId, IEnumerable<EventRegistration> registrations)
    {
        var organizationId = await _context.Events
            .Where(e => e.Id == eventId)
            .Select(e => e.OrganizationId)
            .FirstOrDefaultAsync();
        if (!organizationId.HasValue)
        {
            return new HashSet<Guid>();
        }

        var activeWaiverId = await _waiverService.GetActiveWaiverIdAsync(organizationId.Value);
        if (!activeWaiverId.HasValue)
        {
            return new HashSet<Guid>();
        }

        var realUserIds = registrations
            .Where(r => !r.User.IsGhostPlayer)
            .Select(r => r.UserId)
            .Distinct()
            .ToList();
        if (realUserIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var acceptedIds = await _context.WaiverAcceptances
            .Where(a => a.WaiverId == activeWaiverId.Value && realUserIds.Contains(a.UserId))
            .Select(a => a.UserId)
            .ToListAsync();

        return realUserIds.Except(acceptedIds).ToHashSet();
    }

    /// <summary>
    /// Pre-publish waitlist view for registered/waitlisted (non-manager) viewers when
    /// ShowWaitlistBeforePublish is on: ordered waitlist with names and registered positions,
    /// but payment details stripped from every row (the viewer's own included, as before)
    /// and other people's contact and waiver details blanked like the published roster.
    /// Roster (Registered) entries are never included.
    /// </summary>
    public async Task<List<EventRegistrationDto>> GetPrePublishWaitlistAsync(Guid eventId, Guid? viewerUserId)
    {
        var waitlist = await GetWaitlistWithBadgesAsync(eventId);

        return waitlist
            .Select(r => RedactForViewer(r, viewerUserId) with
            {
                PaymentStatus = null,
                PaymentMarkedAt = null,
                PaymentVerifiedAt = null,
                PaymentDeadlineAt = null
            })
            .ToList();
    }

    // Update roster order for multiple registrations (batch update)
    public async Task<bool> UpdateRosterOrderAsync(Guid eventId, List<RosterOrderItem> items, Guid organizerId, Dictionary<int, string>? slotPositionLabels = null)
    {
        await RefuseLeagueGameAsync(eventId, LeagueGameOrganizerMessage);

        // Verify user can manage this event
        var canManage = await CanUserManageEventAsync(eventId, organizerId);
        if (!canManage)
        {
            throw new UnauthorizedAccessException("You don't have permission to manage this event");
        }

        // Get all registrations for this event
        var registrations = await _context.EventRegistrations
            .Where(r => r.EventId == eventId && r.Status == "Registered")
            .ToListAsync();

        RequestLimits.ValidateRosterOrder(items, registrations);
        if (slotPositionLabels != null)
        {
            RequestLimits.ValidateSlotPositionLabels(slotPositionLabels, (await _context.Events.FindAsync(eventId))?.SlotPositionLabels);
        }

        // Update each registration
        foreach (var item in items)
        {
            var registration = registrations.FirstOrDefault(r => r.Id == item.RegistrationId);
            if (registration != null)
            {
                // Validate team assignment
                if (item.TeamAssignment != "Black" && item.TeamAssignment != "White")
                {
                    throw new InvalidOperationException($"Invalid team assignment: {item.TeamAssignment}");
                }
                registration.TeamAssignment = item.TeamAssignment;
                registration.RosterOrder = item.RosterOrder;

                // Update registered position if provided (cross-position drag)
                if (item.RegisteredPosition != null)
                {
                    if (item.RegisteredPosition != "Goalie" && item.RegisteredPosition != "Skater")
                    {
                        throw new InvalidOperationException($"Invalid registered position: {item.RegisteredPosition}");
                    }
                    registration.RegisteredPosition = item.RegisteredPosition;
                }
            }
        }

        // Update slot position labels if provided (label shifting from cross-position moves)
        if (slotPositionLabels != null)
        {
            var ev = await _context.Events.FindAsync(eventId);
            if (ev != null)
            {
                ev.SlotPositionLabels = slotPositionLabels;
            }
        }

        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<List<EventDto>> GetUserRegistrationsAsync(Guid userId)
    {
        var adminOrgIds = await _context.OrganizationAdmins
            .Where(a => a.UserId == userId)
            .Select(a => a.OrganizationId)
            .ToListAsync();

        var registrations = await _context.EventRegistrations
            .Include(r => r.Event)
            .ThenInclude(e => e.Organization)
            .Include(r => r.Event.Registrations)
            .Where(r => r.UserId == userId && r.Status == "Registered")
            .Where(r => r.Event.EventDate >= DateTime.UtcNow)
            // An organizer can place someone on a draft; that placement stays hidden
            // until publish for everyone but the event's managers
            .Where(r => r.Event.Status != "Draft"
                || (r.Event.OrganizationId == null && r.Event.CreatorId == userId)
                || (r.Event.OrganizationId != null && adminOrgIds.Contains(r.Event.OrganizationId.Value)))
            .OrderBy(r => r.Event.EventDate)
            .ToListAsync();

        var dtos = new List<EventDto>();
        foreach (var reg in registrations)
        {
            dtos.Add(await MapToDto(reg.Event, userId));
        }

        return dtos;
    }

    private async Task<EventDto> MapToDto(Event evt, Guid? currentUserId)
    {
        // Count only skaters for capacity display (goalies don't count against MaxPlayers)
        var registeredCount = evt.Registrations?.Count(r => r.Status == "Registered" && r.RegisteredPosition != "Goalie") ??
            await _context.EventRegistrations.CountAsync(r => r.EventId == evt.Id && r.Status == "Registered" && r.RegisteredPosition != "Goalie");

        var isRegistered = currentUserId.HasValue &&
            (evt.Registrations?.Any(r => r.UserId == currentUserId.Value && r.Status == "Registered") ??
             await _context.EventRegistrations.AnyAsync(r => r.EventId == evt.Id && r.UserId == currentUserId.Value && r.Status == "Registered"));

        // Organization name is null for standalone events
        // Note: Callers should ensure Organization is included when OrganizationId is set
        string? orgName = evt.OrganizationId.HasValue ? evt.Organization?.Name : null;

        // Check if user can manage this event (creator for standalone, org admin for org events)
        var canManage = currentUserId.HasValue && await CanUserManageEventAsync(evt, currentUserId.Value);

        // Get creator's Venmo handle for payment (Phase 4)
        string? creatorVenmoHandle = null;
        if (evt.Cost > 0)
        {
            var creator = await _context.Users.FindAsync(evt.CreatorId);
            creatorVenmoHandle = creator?.VenmoHandle;
        }

        // Get current user's registration info (payment status and team assignment)
        // Include both registered AND waitlisted users for payment status
        string? myPaymentStatus = null;
        string? myTeamAssignment = null;
        string? myRegisteredPosition = null;
        if (currentUserId.HasValue)
        {
            var myRegistration = evt.Registrations?.FirstOrDefault(r => r.UserId == currentUserId.Value && (r.Status == "Registered" || r.Status == "Waitlisted"))
                ?? await _context.EventRegistrations.FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == currentUserId.Value && (r.Status == "Registered" || r.Status == "Waitlisted"));
            if (myRegistration != null)
            {
                // Payment status always visible (players need to know their payment state during draft)
                myPaymentStatus = evt.Cost > 0 ? myRegistration.PaymentStatus : null;

                // Own position always visible - dual-position players need to know
                // which role they signed up for, published or not
                myRegisteredPosition = myRegistration.RegisteredPosition;

                // Team assignment only visible if roster is published OR user can manage
                if (evt.IsRosterPublished || canManage)
                {
                    myTeamAssignment = myRegistration.TeamAssignment;
                }
            }
        }

        // Calculate unpaid count for organizers (paid events only)
        // Includes both registered and waitlisted users with unverified payments
        int? unpaidCount = null;
        if (canManage && evt.Cost > 0)
        {
            unpaidCount = evt.Registrations?.Count(r => (r.Status == "Registered" || r.Status == "Waitlisted") && r.PaymentStatus != "Verified") ??
                await _context.EventRegistrations.CountAsync(r => r.EventId == evt.Id && (r.Status == "Registered" || r.Status == "Waitlisted") && r.PaymentStatus != "Verified");
        }

        // Waitlist fields (Phase 5)
        var waitlistCount = evt.Registrations?.Count(r => r.Status == "Waitlisted") ??
            await _context.EventRegistrations.CountAsync(r => r.EventId == evt.Id && r.Status == "Waitlisted");

        int? myWaitlistPosition = null;
        DateTime? myPaymentDeadline = null;
        bool amIWaitlisted = false;
        bool? myWaitlistPaymentEligible = null;
        if (currentUserId.HasValue)
        {
            var myReg = evt.Registrations?.FirstOrDefault(r => r.UserId == currentUserId.Value && r.Status != "Cancelled")
                ?? await _context.EventRegistrations.FirstOrDefaultAsync(r => r.EventId == evt.Id && r.UserId == currentUserId.Value && r.Status != "Cancelled");
            if (myReg != null)
            {
                // Payment deadline always visible (players need deadlines during draft)
                myPaymentDeadline = myReg.PaymentDeadlineAt;
                amIWaitlisted = myReg.Status == "Waitlisted";

                // Own waitlist position is always visible, even before the roster is published
                myWaitlistPosition = myReg.WaitlistPosition;

                // Pay-eligibility only applies to waitlisted registrations on paid events
                if (amIWaitlisted && evt.Cost > 0)
                {
                    myWaitlistPaymentEligible = await IsWaitlistedRegistrationPayEligibleAsync(evt, myReg);
                }
            }
        }

        // Waiver gate flag for the current user: org event + active waiver + not
        // accepted. Same rule for everyone with a real account, managers included.
        var requiresWaiverAcceptance = false;
        if (currentUserId.HasValue && evt.OrganizationId.HasValue)
        {
            requiresWaiverAcceptance = await _waiverService.IsAcceptanceRequiredAsync(evt.OrganizationId.Value, currentUserId.Value);
        }

        // Resolve chat link at read time: event override wins, else the org's link (live fallback,
        // so rotating the org link updates all inheriting events instantly)
        string? groupMeLink = null;
        string? groupMeLinkSource = null;
        if (!string.IsNullOrWhiteSpace(evt.GroupMeLink))
        {
            groupMeLink = evt.GroupMeLink;
            groupMeLinkSource = "event";
        }
        else if (evt.OrganizationId.HasValue)
        {
            var org = evt.Organization ?? await _context.Organizations.FindAsync(evt.OrganizationId.Value);
            if (!string.IsNullOrWhiteSpace(org?.GroupMeLink))
            {
                groupMeLink = org.GroupMeLink;
                groupMeLinkSource = "organization";
            }
        }

        return new EventDto(
            evt.Id,
            evt.OrganizationId,
            orgName,
            evt.CreatorId,
            evt.Name,
            evt.Description,
            evt.EventDate,
            evt.Duration,
            evt.Venue,
            evt.MaxPlayers,
            registeredCount,
            evt.Cost,
            evt.RegistrationDeadline,
            evt.Status,
            evt.Visibility,
            evt.SkillLevels,     // Event's skill levels (can override org's)
            isRegistered,
            canManage,
            evt.CreatedAt,
            evt.IsRosterPublished,  // Roster draft mode
            creatorVenmoHandle,  // Phase 4
            myPaymentStatus,     // Phase 4
            myTeamAssignment,    // Team assignment
            unpaidCount,         // Organizer view
            waitlistCount,       // Phase 5 - Waitlist
            myWaitlistPosition,  // Phase 5 - Waitlist
            myPaymentDeadline,   // Phase 5 - Waitlist
            amIWaitlisted,       // Phase 5 - Waitlist
            evt.SlotPositionLabels,  // Slot position labels
            groupMeLink,         // Resolved GroupMe chat link
            groupMeLinkSource,   // "event" | "organization" | null
            evt.ShowWaitlistBeforePublish,  // Waitlist visibility (pre-publish)
            myWaitlistPaymentEligible,      // Pay-eligibility for current user's waitlisted spot
            requiresWaiverAcceptance,       // Waiver gate for the current user
            myRegisteredPosition            // Goalie/Skater the user signed up as
        );
    }

    /// <summary>
    /// A waitlisted player on a paid event is pay-eligible iff their spot fits open capacity
    /// for their position type. Goalies never consume MaxPlayers, so they are always eligible.
    /// Skaters are eligible when their rank among waitlisted skaters (by WaitlistPosition)
    /// fits within max(0, MaxPlayers - currently registered skater count).
    /// </summary>
    private async Task<bool> IsWaitlistedRegistrationPayEligibleAsync(Event evt, EventRegistration registration)
    {
        // Goalies don't count against MaxPlayers - always eligible
        if (registration.RegisteredPosition == "Goalie") return true;

        var registeredSkaterCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == evt.Id && r.Status == "Registered" && r.RegisteredPosition != "Goalie");
        var openSpots = Math.Max(0, evt.MaxPlayers - registeredSkaterCount);
        if (openSpots == 0) return false;

        // Rank among waitlisted skaters, ordered by waitlist position (1-based)
        var waitlistedSkaterIds = await _context.EventRegistrations
            .Where(r => r.EventId == evt.Id && r.Status == "Waitlisted" && r.RegisteredPosition != "Goalie")
            .OrderBy(r => r.WaitlistPosition)
            .Select(r => r.Id)
            .ToListAsync();
        var rank = waitlistedSkaterIds.IndexOf(registration.Id) + 1;

        return rank > 0 && rank <= openSpots;
    }

    // Payment methods (Phase 4)
    public async Task<bool> MarkPaymentAsync(Guid eventId, Guid userId, string? paymentReference)
    {
        var registration = await _context.EventRegistrations
            .Include(r => r.Event)
                .ThenInclude(e => e.Creator)
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.EventId == eventId && r.UserId == userId && (r.Status == "Registered" || r.Status == "Waitlisted"));

        if (registration == null) return false;

        // Can't mark payment for free events
        if (registration.Event.Cost <= 0) return false;

        // Can only mark as paid if currently Pending
        if (registration.PaymentStatus != "Pending") return false;

        // Waitlisted players may only self-report payment when their spot fits open capacity.
        // Organizer paths (verify, move-to-roster, manual add) are intentionally exempt.
        if (registration.Status == "Waitlisted" &&
            !await IsWaitlistedRegistrationPayEligibleAsync(registration.Event, registration))
        {
            _logger.LogWarning(
                "MarkPayment rejected for user {UserId} on event {EventId}: waitlist spot does not fit open capacity",
                userId, eventId);
            throw new InvalidOperationException(
                "You're on the waitlist and there isn't an open spot for you yet - don't pay yet. The organizer will reach out if a spot opens.");
        }

        registration.PaymentStatus = "MarkedPaid";
        registration.PaymentMarkedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        // Tell everyone who runs the game that a player marked their payment
        var payerName = $"{registration.User.FirstName} {registration.User.LastName}".Trim();
        if (string.IsNullOrEmpty(payerName)) payerName = registration.User.Email;
        var paidEventName = registration.Event.Name ?? $"Event on {registration.Event.EventDate:MMM d}";

        foreach (var manager in await EventManagers.GetAsync(_context, registration.Event, exceptUserId: userId))
        {
            if (string.IsNullOrEmpty(manager.PushToken))
            {
                continue;
            }

            await _notificationService.SendPushNotificationAsync(
                manager.PushToken,
                "Payment Pending Verification",
                $"{payerName} marked their payment for {paidEventName}. Tap to view.",
                new Dictionary<string, string>
                {
                    { "type", "payment_marked" },
                    { "eventId", eventId.ToString() }
                }
            );
        }

        return true;
    }

    public async Task<PaymentUpdateResultDto> UpdatePaymentStatusAsync(Guid eventId, Guid registrationId, string paymentStatus, Guid organizerId)
    {
        // Verify the organizer can manage this event
        var evt = await _context.Events.FirstOrDefaultAsync(e => e.Id == eventId);
        if (evt == null)
        {
            _logger.LogWarning("UpdatePaymentStatus failed: event {EventId} not found", eventId);
            return new PaymentUpdateResultDto(false, false, "Event not found", null);
        }

        if (!await CanUserManageEventAsync(evt, organizerId))
        {
            _logger.LogWarning("UpdatePaymentStatus denied: user {OrganizerId} not authorized for event {EventId}", organizerId, eventId);
            return new PaymentUpdateResultDto(false, false, "You are not authorized to manage this event", null);
        }

        // Find registration - include both registered and waitlisted users
        var registration = await _context.EventRegistrations
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.Id == registrationId && r.EventId == eventId
                && (r.Status == "Registered" || r.Status == "Waitlisted"));

        if (registration == null)
        {
            _logger.LogWarning("UpdatePaymentStatus failed: registration {RegistrationId} not found for event {EventId}", registrationId, eventId);
            return new PaymentUpdateResultDto(false, false, "Registration not found", null);
        }

        // Validate status transition
        if (paymentStatus != "Verified" && paymentStatus != "Pending")
        {
            throw new InvalidOperationException("Invalid payment status. Must be 'Verified' or 'Pending'");
        }

        string message;
        bool promoted = false;

        // Track notification action to send AFTER commit
        // 0 = none, 1 = promoted from waitlist, 2 = verified but roster full,
        // 3 = payment verified for a player already on the roster
        int notificationAction = 0;

        if (paymentStatus == "Verified")
        {
            registration.PaymentStatus = "Verified";
            registration.PaymentVerifiedAt = DateTime.UtcNow;

            // If user is waitlisted, check if we can promote them
            if (registration.Status == "Waitlisted")
            {
                // Count the roster and promote as one step, taking turns with every
                // other change to this game's roster (see EventRosterLock)
                await using var transaction = await EventRosterLock.AcquireAsync(_context, eventId);

                try
                {
                    // Check roster capacity (goalies don't count against MaxPlayers)
                    var isGoalie = registration.RegisteredPosition == "Goalie";
                    var skaterCount = await _context.EventRegistrations
                        .CountAsync(r => r.EventId == eventId && r.Status == "Registered" && r.RegisteredPosition != "Goalie");

                    if (isGoalie || skaterCount < evt.MaxPlayers)
                    {
                        // Capacity available - promote user
                        registration.Status = "Registered";
                        registration.PromotedAt = DateTime.UtcNow;
                        registration.TeamAssignment = await DetermineTeamAssignmentAsync(eventId, registration.RegisteredPosition);
                        registration.WaitlistPosition = null;
                        registration.PaymentDeadlineAt = null; // Clear any deadline

                        promoted = true;
                        message = "Payment verified - user promoted to roster";
                        notificationAction = 1; // promoted from waitlist
                    }
                    else
                    {
                        // Roster full - keep waitlisted but mark as verified
                        message = "Payment verified - roster full, user remains on waitlist";
                        notificationAction = 2; // verified but roster full
                    }

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    // Reload entity to get fresh state after transaction
                    await _context.Entry(registration).ReloadAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            else
            {
                // User is already registered, just verify payment
                message = "Payment verified successfully";
                notificationAction = 3;
                await _context.SaveChangesAsync();
            }
        }
        else
        {
            // Reset to Pending
            registration.PaymentStatus = "Pending";
            registration.PaymentVerifiedAt = null;
            message = "Payment status reset to pending";
            await _context.SaveChangesAsync();
        }

        // Send notifications AFTER transaction commit
        if (notificationAction == 1)
        {
            // User was promoted - send notification and update waitlist positions
            await NotifyUserPromotedFromWaitlistAsync(evt, registration.User);
            await _waitlistService.UpdateWaitlistPositionsAsync(eventId);
        }
        else if (notificationAction == 2)
        {
            // Payment verified but roster full
            await NotifyUserPaymentVerifiedButFullAsync(evt, registration.User);
        }
        else if (notificationAction == 3)
        {
            // Payment verified for a player already on the roster
            await NotifyUserPaymentVerifiedAsync(evt, registration.User);
        }

        // Create the registration DTO for response
        var registrationDto = new EventRegistrationDto(
            registration.Id,
            registration.EventId,
            new UserDto(
                registration.User.Id,
                registration.User.Email,
                registration.User.FirstName,
                registration.User.LastName,
                registration.User.PhoneNumber,
                registration.User.Positions,
                registration.User.VenmoHandle,
                registration.User.Role,
                registration.User.CreatedAt,
                null,  // Badges not included in payment update response
                0,     // Total badge count not included
                registration.User.IsGhostPlayer,
                registration.User.DLeagueTeam
            ),
            registration.Status,
            registration.RegisteredAt,
            registration.RegisteredPosition,
            registration.PaymentStatus,
            registration.PaymentMarkedAt,
            registration.PaymentVerifiedAt,
            registration.TeamAssignment,
            registration.RosterOrder,
            registration.WaitlistPosition,
            registration.PromotedAt,
            registration.PaymentDeadlineAt,
            registration.IsWaitlisted
        );

        return new PaymentUpdateResultDto(true, promoted, message, registrationDto);
    }

    /// <summary>
    /// Notify user that their payment was verified but the roster is full.
    /// They remain on the waitlist with priority.
    /// </summary>
    private async Task NotifyUserPaymentVerifiedButFullAsync(Event evt, User user)
    {
        // Don't notify about waitlist status during draft mode
        if (!ShouldSendRosterNotification(evt))
        {
            return;
        }

        if (string.IsNullOrEmpty(user.PushToken))
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            user.PushToken,
            "Payment Verified - On Waitlist",
            $"Your payment for {eventName} was verified. You're on the priority waitlist and will be added when a spot opens.",
            new { eventId = evt.Id.ToString(), type = "payment_verified_waitlist" },
            userId: user.Id,
            type: "payment_verified_waitlist",
            organizationId: evt.OrganizationId,
            eventId: evt.Id);
    }

    /// <summary>
    /// Confirms a verified payment to a player already on the roster.
    /// Not gated on roster publication: payment status is visible to players
    /// during draft mode too, and this says nothing about roster placement.
    /// Sent even without a push token so the in-app notification is recorded.
    /// </summary>
    private async Task NotifyUserPaymentVerifiedAsync(Event evt, User user)
    {
        if (evt.Cost <= 0)
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            user.PushToken ?? string.Empty,
            "Payment Received",
            $"Your payment for {eventName} has been verified. You're all set!",
            new { eventId = evt.Id.ToString(), type = "payment_verified" },
            userId: user.Id,
            type: "payment_verified",
            organizationId: evt.OrganizationId,
            eventId: evt.Id);
    }

    /// <summary>
    /// Tells a player the organizer moved them off the waitlist onto the roster.
    /// On a paid event the spot is theirs to confirm rather than secured, so the
    /// message is a payment prompt. Payment deadlines are not auto-enforced
    /// (the organizer decides), so the wording says the spot MAY pass on.
    /// Not gated on roster publication: the payment ask is time sensitive and
    /// payment state is already visible to players during draft.
    /// Sent even without a push token so the in-app notification is recorded.
    /// </summary>
    private async Task NotifyPlayerMovedToRosterAsync(
        Event evt,
        EventRegistration registration,
        int? previousWaitlistPosition,
        Guid organizerId)
    {
        var user = registration.User;

        // Ghosts have no account to notify, and an organizer moving themselves
        // already knows they did it
        if (user == null || user.IsGhostPlayer || user.Id == organizerId)
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";
        var place = previousWaitlistPosition.HasValue
            ? $" You were #{previousWaitlistPosition.Value} on the waitlist."
            : string.Empty;

        // Already-verified players owe nothing - don't ask them to pay again
        var needsPayment = evt.Cost > 0 && registration.PaymentStatus != "Verified";

        var title = needsPayment ? "A Spot Opened - Send Payment" : "You're On the Roster";
        var body = needsPayment
            ? $"A spot opened up for {eventName}.{place} Send your ${evt.Cost:0.00} payment to confirm your spot - otherwise it may go to the next player on the waitlist."
            : $"A spot opened up for {eventName}.{place} You're on the roster.";

        await _notificationService.SendPushNotificationAsync(
            user.PushToken ?? string.Empty,
            title,
            body,
            new { eventId = evt.Id.ToString(), type = "moved_to_roster" },
            userId: user.Id,
            type: "moved_to_roster",
            organizationId: evt.OrganizationId,
            eventId: evt.Id);
    }

    /// <summary>
    /// Tells whoever manages the event that a rostered player dropped, by name.
    /// Not gated on roster publication: managers fill spots during draft mode too.
    /// Sent even without a push token so the in-app notification is recorded.
    /// The player who dropped is never notified about their own drop.
    /// </summary>
    private async Task NotifyManagersPlayerDroppedAsync(EventRegistration registration)
    {
        var evt = await _context.Events
            .FirstOrDefaultAsync(e => e.Id == registration.EventId);
        if (evt == null)
        {
            return;
        }

        // Org events are managed by every org admin; standalone events by the creator
        var managerIds = evt.OrganizationId.HasValue
            ? await _context.OrganizationAdmins
                .Where(a => a.OrganizationId == evt.OrganizationId.Value)
                .Select(a => a.UserId)
                .ToListAsync()
            : new List<Guid> { evt.CreatorId };

        var recipients = await _context.Users
            .Where(u => managerIds.Contains(u.Id) && u.Id != registration.UserId)
            .ToListAsync();

        if (recipients.Count == 0)
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";
        var playerName = $"{registration.User.FirstName} {registration.User.LastName}".Trim();
        if (string.IsNullOrEmpty(playerName)) playerName = registration.User.Email;
        var position = registration.RegisteredPosition ?? "Skater";

        foreach (var manager in recipients)
        {
            await _notificationService.SendPushNotificationAsync(
                manager.PushToken ?? string.Empty,
                "Player Dropped",
                $"{playerName} ({position}) dropped out of {eventName}.",
                new { eventId = evt.Id.ToString(), type = "player_dropped" },
                userId: manager.Id,
                type: "player_dropped",
                organizationId: evt.OrganizationId,
                eventId: evt.Id);
        }
    }

    // Team assignment methods
    public async Task<bool> UpdateTeamAssignmentAsync(Guid eventId, Guid registrationId, string teamAssignment, Guid organizerId)
    {
        await RefuseLeagueGameAsync(eventId, LeagueGameOrganizerMessage);

        // Validate team assignment value
        if (teamAssignment != "Black" && teamAssignment != "White")
        {
            throw new InvalidOperationException("Invalid team. Must be 'Black' or 'White'");
        }

        // Verify the organizer can manage this event
        var evt = await _context.Events.FirstOrDefaultAsync(e => e.Id == eventId);
        if (evt == null) return false;

        if (!await CanUserManageEventAsync(evt, organizerId)) return false;

        var registration = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.Id == registrationId && r.EventId == eventId && r.Status == "Registered");

        if (registration == null) return false;

        registration.TeamAssignment = teamAssignment;
        await _context.SaveChangesAsync();

        return true;
    }

    // Organizer registration management
    public async Task<bool> RemoveRegistrationAsync(Guid eventId, Guid registrationId, Guid organizerId)
    {
        // Verify the organizer can manage this event
        var evt = await _context.Events.FirstOrDefaultAsync(e => e.Id == eventId);
        if (evt == null) return false;

        if (!await CanUserManageEventAsync(evt, organizerId)) return false;

        var registration = await _context.EventRegistrations
            .Include(r => r.User)
            .Include(r => r.Event)
            .FirstOrDefaultAsync(r => r.Id == registrationId && r.EventId == eventId);

        if (registration == null) return false;

        // Can only remove registered or waitlisted users
        if (registration.Status != "Registered" && registration.Status != "Waitlisted")
        {
            return false;
        }

        var wasRegistered = registration.Status == "Registered";
        var wasWaitlisted = registration.Status == "Waitlisted";

        // Capture user and event for notification after transaction
        var removedUser = registration.User;
        var eventForNotification = registration.Event;

        // Remove and promote as one step, taking turns with every other change
        // to this game's roster (see EventRosterLock)
        await using var transaction = await EventRosterLock.AcquireAsync(_context, eventId);

        PromotionResult? promotionResult = null;

        try
        {
            // Cancel the registration
            registration.Status = "Cancelled";
            registration.WaitlistPosition = null;
            registration.PaymentDeadlineAt = null;

            await _context.SaveChangesAsync();

            // If a registered user was removed, promote next from waitlist
            if (wasRegistered)
            {
                promotionResult = await _waitlistService.PromoteFromWaitlistAsync(
                    eventId,
                    spotCount: 1,
                    callerOwnsTransaction: true,  // We manage the transaction
                    freedPosition: registration.RegisteredPosition
                );
            }
            // If a waitlisted user was removed, renumber the waitlist
            else if (wasWaitlisted)
            {
                await _waitlistService.UpdateWaitlistPositionsAsync(eventId);
            }

            await transaction.CommitAsync();

            // Send notifications AFTER commit to prevent false notifications on rollback
            if (promotionResult != null)
            {
                await _waitlistService.SendPendingNotificationsAsync(
                    promotionResult.PendingNotifications);
            }

            // Notify the removed user
            await NotifyUserRemovedFromEventAsync(eventForNotification, removedUser);

            return true;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    // Roster/Waitlist move operations (Phase 3 - Organizer Controls)
    public async Task<MoveResultDto> MoveToRosterAsync(Guid eventId, Guid registrationId, Guid organizerId)
    {
        // Reported like this method's other refusals (its controller action reads Success)
        if (await _context.Events.AnyAsync(e => e.Id == eventId && e.LeagueSeasonId != null))
        {
            _logger.LogWarning("Pickup roster action refused on league game {EventId}", eventId);
            return new MoveResultDto(false, LeagueGameOrganizerMessage, null);
        }

        // Counted and moved as one step (see EventRosterLock)
        await using var rosterLock = await EventRosterLock.AcquireAsync(_context, eventId);

        var evt = await _context.Events
            .Include(e => e.Registrations)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
            return new MoveResultDto(false, "Event not found", null);

        if (!await CanUserManageEventAsync(evt, organizerId))
            throw new UnauthorizedAccessException("You don't have permission to manage this event");

        // Nobody comes off the waitlist onto a game that is over: same rule and message as
        // add player and a player's own sign-up; the controller answers 400 { message }.
        if (HasEnded(evt, DateTime.UtcNow))
        {
            _logger.LogWarning("Move to roster blocked for event {EventId}: the game has already been played", eventId);
            return new MoveResultDto(false, GameOverMessage, null);
        }

        var registration = await _context.EventRegistrations
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.Id == registrationId && r.EventId == eventId);

        if (registration == null)
            return new MoveResultDto(false, "Registration not found", null);

        if (registration.Status != "Waitlisted")
            return new MoveResultDto(false, "Player is not on the waitlist", null);

        // Check roster capacity (goalies don't count against MaxPlayers)
        var isGoalie = registration.RegisteredPosition == "Goalie";
        if (!isGoalie)
        {
            var skaterCount = evt.Registrations.Count(r => r.Status == "Registered" && r.RegisteredPosition != "Goalie");
            if (skaterCount >= evt.MaxPlayers)
                return new MoveResultDto(false, "Roster is full", null);
        }

        // Their place in line, captured before the move clears it
        var previousWaitlistPosition = registration.WaitlistPosition;

        // Perform the move
        registration.Status = "Registered";
        registration.WaitlistPosition = null;
        registration.TeamAssignment = await DetermineTeamAssignmentAsync(eventId, registration.RegisteredPosition ?? "Skater");
        registration.PromotedAt = DateTime.UtcNow;

        // Set payment deadline if event has a cost
        if (evt.Cost > 0)
        {
            registration.PaymentDeadlineAt = DateTime.UtcNow.AddHours(2);
        }

        await _context.SaveChangesAsync();

        // Renumber remaining waitlist
        await _waitlistService.UpdateWaitlistPositionsAsync(eventId);
        await rosterLock.CommitAsync();

        // Tell them a spot opened - on paid events this is their prompt to pay
        await NotifyPlayerMovedToRosterAsync(evt, registration, previousWaitlistPosition, organizerId);

        var dto = MapRegistrationToDto(registration);
        return new MoveResultDto(true, "Player moved to roster", dto);
    }

    public async Task<MoveResultDto> MoveToWaitlistAsync(Guid eventId, Guid registrationId, Guid organizerId)
    {
        // Reported like this method's other refusals (its controller action reads Success)
        if (await _context.Events.AnyAsync(e => e.Id == eventId && e.LeagueSeasonId != null))
        {
            _logger.LogWarning("Pickup roster action refused on league game {EventId}", eventId);
            return new MoveResultDto(false, LeagueGameOrganizerMessage, null);
        }

        var evt = await _context.Events.FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
            return new MoveResultDto(false, "Event not found", null);

        if (!await CanUserManageEventAsync(evt, organizerId))
            throw new UnauthorizedAccessException("You don't have permission to manage this event");

        var registration = await _context.EventRegistrations
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.Id == registrationId && r.EventId == eventId);

        if (registration == null)
            return new MoveResultDto(false, "Registration not found", null);

        if (registration.Status != "Registered")
            return new MoveResultDto(false, "Player is not on the roster", null);

        // Get next waitlist position
        var nextPosition = await _waitlistService.GetNextWaitlistPositionAsync(eventId);

        // Perform the move - clear roster-specific fields
        registration.Status = "Waitlisted";
        registration.WaitlistPosition = nextPosition;
        registration.TeamAssignment = null;      // No team on waitlist
        registration.RosterOrder = null;         // No roster order on waitlist
        registration.PromotedAt = null;          // Not promoted
        registration.PaymentDeadlineAt = null;   // No deadline on waitlist

        await _context.SaveChangesAsync();

        var dto = MapRegistrationToDto(registration);
        return new MoveResultDto(true, "Player moved to waitlist", dto);
    }

    public async Task<PublishResultDto> PublishRosterAsync(Guid eventId, Guid organizerId)
    {
        var evt = await _context.Events
            .Include(e => e.Registrations)
                .ThenInclude(r => r.User)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
            return new PublishResultDto(false, "Event not found", 0);

        if (!await CanUserManageEventAsync(evt, organizerId))
            throw new UnauthorizedAccessException("You don't have permission to manage this event");

        // Check if already published
        if (evt.IsRosterPublished)
            return new PublishResultDto(false, "Roster is already published", 0);

        // Mark as published
        evt.IsRosterPublished = true;
        evt.PublishedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        // Send notifications to all registered and waitlisted players
        var eventName = evt.Name ?? "Hockey Game";
        var sentCount = 0;

        foreach (var registration in evt.Registrations)
        {
            // Skip cancelled registrations
            if (registration.Status == "Cancelled")
                continue;

            // Skip users without push tokens
            if (string.IsNullOrEmpty(registration.User.PushToken))
                continue;

            string title;
            string body;

            if (registration.Status == "Registered")
            {
                title = "You're on the Roster!";
                if (!string.IsNullOrEmpty(registration.TeamAssignment))
                {
                    body = $"You're playing in {eventName}! Team {registration.TeamAssignment}.";
                }
                else
                {
                    body = $"You're playing in {eventName}! Check app for team assignment.";
                }
            }
            else if (registration.Status == "Waitlisted")
            {
                title = "You're on the Waitlist";
                body = $"You're #{registration.WaitlistPosition} on the waitlist for {eventName}.";
            }
            else
            {
                // Unknown status, skip
                continue;
            }

            await _notificationService.SendPushNotificationAsync(
                registration.User.PushToken,
                title,
                body,
                new { eventId = evt.Id.ToString(), type = "roster_published" },
                userId: registration.UserId,
                type: "roster_published",
                organizationId: evt.OrganizationId,
                eventId: evt.Id
            );

            sentCount++;
        }

        return new PublishResultDto(true, "Roster published successfully", sentCount);
    }

    /// <summary>
    /// Helper to map EventRegistration to EventRegistrationDto
    /// </summary>
    private EventRegistrationDto MapRegistrationToDto(EventRegistration registration)
    {
        return new EventRegistrationDto(
            registration.Id,
            registration.EventId,
            new UserDto(
                registration.User.Id,
                registration.User.Email,
                registration.User.FirstName,
                registration.User.LastName,
                registration.User.PhoneNumber,
                registration.User.Positions,
                registration.User.VenmoHandle,
                registration.User.Role,
                registration.User.CreatedAt,
                null,  // Badges not included in move response
                0,     // Total badge count not included
                registration.User.IsGhostPlayer,
                registration.User.DLeagueTeam
            ),
            registration.Status,
            registration.RegisteredAt,
            registration.RegisteredPosition,
            registration.PaymentStatus,
            registration.PaymentMarkedAt,
            registration.PaymentVerifiedAt,
            registration.TeamAssignment,
            registration.RosterOrder,
            registration.WaitlistPosition,
            registration.PromotedAt,
            registration.PaymentDeadlineAt,
            registration.IsWaitlisted
        );
    }

    // Notification helpers
    private async Task NotifyOrganizerNewWaitlistSignupAsync(Event evt, User user, int waitlistPosition)
    {
        // Don't notify about waitlist signups during draft mode
        if (!ShouldSendRosterNotification(evt))
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";
        var userName = $"{user.FirstName} {user.LastName}".Trim();
        if (string.IsNullOrEmpty(userName)) userName = user.Email;

        // Everyone who runs the game, not only whoever created it. A manager
        // without a device is skipped, as the creator always was.
        foreach (var manager in await EventManagers.GetAsync(_context, evt, exceptUserId: user.Id))
        {
            if (string.IsNullOrEmpty(manager.PushToken))
            {
                continue;
            }

            await _notificationService.SendPushNotificationAsync(
                manager.PushToken,
                "New Waitlist Signup",
                $"{userName} joined the waitlist (#{waitlistPosition}) for {eventName}",
                new { eventId = evt.Id.ToString(), type = "waitlist_signup" },
                userId: manager.Id,
                type: "waitlist_signup",
                organizationId: evt.OrganizationId,
                eventId: evt.Id);
        }
    }

    private async Task NotifyUserPromotedFromWaitlistAsync(Event evt, User user)
    {
        // Don't notify about promotions during draft mode
        if (!ShouldSendRosterNotification(evt))
        {
            return;
        }

        if (string.IsNullOrEmpty(user.PushToken))
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            user.PushToken,
            "You're In!",
            $"You've been promoted from the waitlist for {eventName}.",
            new { eventId = evt.Id.ToString(), type = "promoted_from_waitlist" },
            userId: user.Id,
            type: "promoted_from_waitlist",
            organizationId: evt.OrganizationId,
            eventId: evt.Id);
    }

    /// <summary>
    /// Notify a user that they have been removed from an event by the organizer.
    /// </summary>
    private async Task NotifyUserRemovedFromEventAsync(Event evt, User user)
    {
        // Don't notify about removals during draft mode
        if (!ShouldSendRosterNotification(evt))
        {
            return;
        }

        if (string.IsNullOrEmpty(user.PushToken))
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            user.PushToken,
            "Removed from Event",
            $"You have been removed from {eventName} by the organizer.",
            new { eventId = evt.Id.ToString(), type = "removed_from_event" },
            userId: user.Id,
            type: "removed_from_event",
            organizationId: evt.OrganizationId,
            eventId: evt.Id);
    }

    /// <summary>
    /// Batch loads each user's rarest three badges + total count for the roster
    /// rows, in two queries (no N+1). Shared with the org member list via
    /// <see cref="BadgeRanking.TopRarestByUserAsync"/>.
    /// </summary>
    private Task<Dictionary<Guid, (List<UserBadgeDto> TopBadges, int TotalCount)>> GetBadgesForUsersAsync(IEnumerable<Guid> userIds)
        => BadgeRanking.TopRarestByUserAsync(_context, userIds);

    /// <summary>
    /// Search for users that can be added to an event's waitlist (organizer only).
    /// Returns users matching the query by first name or last name, excluding those already registered.
    /// An email matches only when the query is the complete address, and every email in the
    /// result is masked (<see cref="EmailMasker"/>): any organizer can reach this search, so it
    /// must not hand out other users' addresses.
    /// </summary>
    public async Task<List<UserSearchResultDto>> SearchUsersForEventAsync(Guid eventId, Guid organizerId, string query)
    {
        // Verify organizer can manage this event
        if (!await CanUserManageEventAsync(eventId, organizerId))
        {
            throw new UnauthorizedAccessException("You don't have permission to manage this event");
        }

        if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
        {
            return new List<UserSearchResultDto>();
        }

        // Get user IDs already registered for this event (not cancelled)
        var registeredUserIds = await _context.EventRegistrations
            .Where(r => r.EventId == eventId && r.Status != "Cancelled")
            .Select(r => r.UserId)
            .ToListAsync();

        // Search users by first name OR last name (case-insensitive, contains)
        // Exclude ghost players - they are placeholders for non-app users - and
        // deleted accounts, which can't log in and must not land on a roster
        var queryLower = query.ToLower();
        // Names match by fragment; an email only as the whole address (case-insensitive),
        // so the search cannot be used to walk through addresses a piece at a time
        var emailQuery = query.Trim().ToLower();
        var users = await _context.Users
            .Where(u =>
                !u.IsGhostPlayer &&
                u.IsActive &&
                (u.FirstName.ToLower().Contains(queryLower) ||
                 u.LastName.ToLower().Contains(queryLower) ||
                 u.Email.ToLower() == emailQuery) &&
                !registeredUserIds.Contains(u.Id))
            .OrderBy(u => u.LastName)
            .ThenBy(u => u.FirstName)
            .Take(20)
            .Select(u => new UserSearchResultDto
            {
                Id = u.Id,
                FirstName = u.FirstName,
                LastName = u.LastName,
                Email = u.Email,
                Positions = u.Positions
            })
            .ToListAsync();

        // Same DTO shape; the address itself never leaves the server
        return users.Select(u => u with { Email = EmailMasker.MaskEmail(u.Email) }).ToList();
    }

    /// <summary>
    /// Add a user to an event (organizer only).
    /// If roster has space, adds directly to roster. Otherwise, adds to waitlist.
    /// Sends appropriate notification to the user.
    /// </summary>
    public async Task<EventRegistrationDto> AddUserToWaitlistAsync(Guid eventId, Guid userId, Guid organizerId, string? position)
    {
        await RefuseLeagueGameAsync(eventId, LeagueGameOrganizerMessage);

        // Counted and placed as one step (see EventRosterLock)
        await using var rosterLock = await EventRosterLock.AcquireAsync(_context, eventId);

        // Load event
        var evt = await _context.Events
            .Include(e => e.Registrations)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
        {
            throw new InvalidOperationException("Event not found");
        }

        // Verify organizer can manage this event
        if (!await CanUserManageEventAsync(evt, organizerId))
        {
            throw new UnauthorizedAccessException("You don't have permission to manage this event");
        }

        // A game that is over takes no new player from the organizer either: same rule
        // and message as a player's own sign-up (RegisterAsync), returned by the
        // controller as the same 400 { message }. Nothing is written. Only adding a
        // player is refused here; payments, removals and the past-game route are not.
        if (HasEnded(evt, DateTime.UtcNow))
        {
            _logger.LogWarning("Add player blocked for event {EventId}: the game has already been played", eventId);
            throw new InvalidOperationException(GameOverMessage);
        }

        // Verify user exists (a deleted account cannot be put on a game)
        var user = await _context.Users.FindAsync(userId);
        if (user == null || !user.IsActive)
        {
            throw new InvalidOperationException("User not found");
        }

        // Check if user has any existing registration (including cancelled)
        var existingReg = await _context.EventRegistrations
            .FirstOrDefaultAsync(r => r.EventId == eventId && r.UserId == userId);

        // If already registered or waitlisted, throw error
        if (existingReg != null && (existingReg.Status == "Registered" || existingReg.Status == "Waitlisted"))
        {
            throw new InvalidOperationException("User is already registered for this event");
        }

        // Determine position and check roster capacity (goalies don't count against MaxPlayers)
        var registeredPosition = NormalizePosition(position);
        var isPaidEvent = evt.Cost > 0;
        var isGoalie = registeredPosition == "Goalie";
        var skaterCount = evt.Registrations.Count(r => r.Status == "Registered" && r.RegisteredPosition != "Goalie");
        var hasRosterSpace = isGoalie || skaterCount < evt.MaxPlayers;

        // Get or create registration
        EventRegistration registration;
        if (existingReg != null)
        {
            // Re-activate cancelled registration
            registration = existingReg;
            registration.RegisteredAt = DateTime.UtcNow;
            registration.RegisteredPosition = registeredPosition;
            registration.PaymentMarkedAt = null;
            registration.PaymentVerifiedAt = null;
        }
        else
        {
            // Create new registration
            registration = new EventRegistration
            {
                EventId = eventId,
                UserId = userId,
                RegisteredPosition = registeredPosition
            };
            _context.EventRegistrations.Add(registration);
        }

        // Set roster or waitlist properties
        if (hasRosterSpace)
        {
            registration.Status = "Registered";
            registration.WaitlistPosition = null;
            registration.TeamAssignment = await DetermineTeamAssignmentAsync(eventId, registeredPosition);
            registration.PromotedAt = DateTime.UtcNow;
            registration.PaymentStatus = isPaidEvent ? "Pending" : null;
            registration.PaymentDeadlineAt = isPaidEvent ? DateTime.UtcNow.AddHours(2) : null;
        }
        else
        {
            registration.Status = "Waitlisted";
            registration.WaitlistPosition = await _waitlistService.GetNextWaitlistPositionAsync(eventId);
            registration.TeamAssignment = null;
            registration.RosterOrder = null;
            registration.PromotedAt = null;
            registration.PaymentStatus = isPaidEvent ? "Pending" : null;
            registration.PaymentDeadlineAt = null;
        }

        await _context.SaveChangesAsync();
        await rosterLock.CommitAsync();

        // Send appropriate notification to user (only if roster is published)
        if (evt.IsRosterPublished)
        {
            if (registration.Status == "Registered")
            {
                await NotifyUserAddedToRosterAsync(evt, user, registration.TeamAssignment);
            }
            else
            {
                await NotifyUserAddedToWaitlistAsync(evt, user, registration.WaitlistPosition ?? 1);
            }
        }

        // Load user for DTO
        await _context.Entry(registration).Reference(r => r.User).LoadAsync();

        return MapRegistrationToDto(registration);
    }

    /// <summary>
    /// Normalizes and validates a position string.
    /// Organizers can add users as any position, regardless of the user's profile.
    /// </summary>
    private static string NormalizePosition(string? position)
    {
        // Organizer adds treat a missing position as Skater; the shared normalizer
        // validates and canonicalizes anything else.
        if (string.IsNullOrEmpty(position))
        {
            return "Skater";
        }

        return PositionNormalizer.Normalize(position);
    }

    /// <summary>
    /// Notify a user that they have been added to an event's waitlist by an organizer.
    /// </summary>
    private async Task NotifyUserAddedToWaitlistAsync(Models.Entities.Event evt, Models.Entities.User user, int waitlistPosition)
    {
        if (string.IsNullOrEmpty(user.PushToken))
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            user.PushToken,
            "Added to Waitlist",
            $"You've been added to the waitlist for {eventName} (#{waitlistPosition}).",
            new { eventId = evt.Id.ToString(), type = "added_to_waitlist" },
            userId: user.Id,
            type: "added_to_waitlist",
            organizationId: evt.OrganizationId,
            eventId: evt.Id);
    }

    /// <summary>
    /// Create a ghost player and add them to an event's waitlist (organizer only).
    /// Ghost players are placeholder accounts for people who don't have the app.
    /// </summary>
    public async Task<EventRegistrationDto> CreateGhostPlayerAsync(
        Guid eventId,
        Guid organizerId,
        string firstName,
        string lastName,
        string position,
        string? skillLevel)
    {
        await RefuseLeagueGameAsync(eventId, LeagueGameOrganizerMessage);

        // Load event
        var evt = await _context.Events
            .Include(e => e.Registrations)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
        {
            throw new InvalidOperationException("Event not found");
        }

        // Verify organizer can manage this event
        if (!await CanUserManageEventAsync(evt, organizerId))
        {
            throw new UnauthorizedAccessException("You don't have permission to manage this event");
        }

        RequestLimits.ValidateGuestName(firstName, lastName);

        // Validate position and skill level
        var registeredPosition = NormalizePosition(position);
        var normalizedPositionKey = position.ToLowerInvariant();
        if (!string.IsNullOrEmpty(skillLevel) && !ValidSkillLevels.Contains(skillLevel))
        {
            throw new InvalidOperationException($"Invalid skill level: '{skillLevel}'. Valid values: Gold, Silver, Bronze, D-League");
        }

        // Create ghost user (cannot log in, placeholder for non-app users)
        var ghostUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"ghost_{Guid.NewGuid():N}@placeholder.bhmhockey",
            PasswordHash = "",
            FirstName = firstName,
            LastName = lastName,
            IsGhostPlayer = true,
            IsActive = true,
            Role = "Player",
            Positions = new Dictionary<string, string>
            {
                { normalizedPositionKey, skillLevel ?? "Bronze" }
            }
        };

        _context.Users.Add(ghostUser);
        await _context.SaveChangesAsync();

        // Check roster capacity and create registration (goalies don't count against MaxPlayers)
        var isGoalie = registeredPosition == "Goalie";
        var skaterCount = evt.Registrations.Count(r => r.Status == "Registered" && r.RegisteredPosition != "Goalie");
        var hasRosterSpace = isGoalie || skaterCount < evt.MaxPlayers;
        var isPaidEvent = evt.Cost > 0;

        // Create registration - ghost players are auto-verified for payment
        var registration = new EventRegistration
        {
            EventId = eventId,
            UserId = ghostUser.Id,
            RegisteredPosition = registeredPosition,
            PaymentStatus = isPaidEvent ? "Verified" : null
        };

        if (hasRosterSpace)
        {
            registration.Status = "Registered";
            registration.TeamAssignment = await DetermineTeamAssignmentAsync(eventId, registeredPosition);
            registration.PromotedAt = DateTime.UtcNow;
        }
        else
        {
            registration.Status = "Waitlisted";
            registration.WaitlistPosition = await _waitlistService.GetNextWaitlistPositionAsync(eventId);
        }

        _context.EventRegistrations.Add(registration);
        await _context.SaveChangesAsync();

        // Load user for DTO
        registration.User = ghostUser;

        return MapRegistrationToDto(registration);
    }

    /// <summary>
    /// Update a ghost player's name, position, and skill level in place (organizer only).
    /// The registration is updated atomically - the roster spot is never released,
    /// so real players can't grab it mid-edit. No notifications are sent (ghosts have no devices).
    /// </summary>
    public async Task<EventRegistrationDto> UpdateGhostPlayerAsync(
        Guid eventId,
        Guid organizerId,
        Guid ghostUserId,
        string firstName,
        string lastName,
        string position,
        string? skillLevel)
    {
        // Load event
        var evt = await _context.Events
            .Include(e => e.Registrations)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (evt == null)
        {
            _logger.LogWarning("Ghost player update failed: event {EventId} not found", eventId);
            throw new InvalidOperationException("Event not found");
        }

        // Verify organizer can manage this event
        if (!await CanUserManageEventAsync(evt, organizerId))
        {
            _logger.LogWarning("Ghost player update denied: user {OrganizerId} cannot manage event {EventId}", organizerId, eventId);
            throw new UnauthorizedAccessException("You don't have permission to manage this event");
        }

        // Validate position and skill level (same rules as creation)
        var registeredPosition = NormalizePosition(position);
        var normalizedPositionKey = registeredPosition.ToLowerInvariant();
        if (!string.IsNullOrEmpty(skillLevel) && !ValidSkillLevels.Contains(skillLevel))
        {
            _logger.LogWarning("Ghost player update rejected for event {EventId}: invalid skill level '{SkillLevel}'", eventId, skillLevel);
            throw new InvalidOperationException($"Invalid skill level: '{skillLevel}'. Valid values: Gold, Silver, Bronze, D-League");
        }

        // Only ghost players can be edited - real users own their own profiles
        var ghostUser = await _context.Users.FirstOrDefaultAsync(u => u.Id == ghostUserId);
        if (ghostUser == null)
        {
            _logger.LogWarning("Ghost player update failed: player {GhostUserId} not found", ghostUserId);
            throw new InvalidOperationException("Player not found");
        }

        if (!ghostUser.IsGhostPlayer)
        {
            _logger.LogWarning("Ghost player update rejected for event {EventId}: user {GhostUserId} is not a guest player", eventId, ghostUserId);
            throw new InvalidOperationException("Only guest players can be edited. This player has a real account.");
        }

        // Must have an active registration on this event
        var registration = evt.Registrations
            .FirstOrDefault(r => r.UserId == ghostUserId
                && (r.Status == "Registered" || r.Status == "Waitlisted"));

        if (registration == null)
        {
            _logger.LogWarning("Ghost player update rejected for event {EventId}: guest {GhostUserId} has no active registration", eventId, ghostUserId);
            throw new InvalidOperationException("This guest player is not registered for this event");
        }

        // Capacity rule on position change for a rostered ghost:
        // Skater -> Goalie always allowed (frees a skater spot).
        // Goalie -> Skater only if there's skater room (goalies don't count against MaxPlayers).
        var positionChanged = registration.RegisteredPosition != registeredPosition;
        if (positionChanged && registration.Status == "Registered" && registeredPosition == "Skater")
        {
            var skaterCount = evt.Registrations.Count(r => r.Status == "Registered" && r.RegisteredPosition != "Goalie");
            if (skaterCount >= evt.MaxPlayers)
            {
                _logger.LogWarning("Ghost player update rejected for event {EventId}: roster full, cannot switch guest {GhostUserId} from Goalie to Skater", eventId, ghostUserId);
                throw new InvalidOperationException("The roster is full for skaters. Free up a skater spot before switching this guest from Goalie to Skater.");
            }
        }

        RequestLimits.ValidateGuestName(firstName, lastName, ghostUser); // a name sent back unchanged is not checked

        // Update ghost user fields; rebuild Positions to a single-entry dict (mirrors creation)
        ghostUser.FirstName = firstName;
        ghostUser.LastName = lastName;
        ghostUser.Positions = new Dictionary<string, string>
        {
            { normalizedPositionKey, skillLevel ?? "Bronze" }
        };
        ghostUser.UpdatedAt = DateTime.UtcNow;

        registration.RegisteredPosition = registeredPosition;

        // Recompute team via the balancer only when a rostered ghost actually changes position
        if (positionChanged && registration.Status == "Registered")
        {
            registration.TeamAssignment = await DetermineTeamAssignmentAsync(eventId, registeredPosition);
        }

        // Single UPDATE path - the registration row is never deleted, so the spot is never released
        await _context.SaveChangesAsync();

        registration.User = ghostUser;

        return MapRegistrationToDto(registration);
    }

    /// <summary>
    /// Notify a user that they have been added directly to an event's roster by an organizer.
    /// </summary>
    private async Task NotifyUserAddedToRosterAsync(Models.Entities.Event evt, Models.Entities.User user, string? teamAssignment)
    {
        if (string.IsNullOrEmpty(user.PushToken))
        {
            return;
        }

        var eventName = evt.Name ?? $"Event on {evt.EventDate:MMM d}";
        var teamInfo = !string.IsNullOrEmpty(teamAssignment) ? $" on Team {teamAssignment}" : "";

        await _notificationService.SendPushNotificationAsync(
            user.PushToken,
            "Added to Roster",
            $"You've been added to the roster{teamInfo} for {eventName}.",
            new { eventId = evt.Id.ToString(), type = "added_to_roster" },
            userId: user.Id,
            type: "added_to_roster",
            organizationId: evt.OrganizationId,
            eventId: evt.Id);
    }
}
