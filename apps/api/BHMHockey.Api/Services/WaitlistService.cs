using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

public class WaitlistService : IWaitlistService
{
    private readonly AppDbContext _context;
    private readonly INotificationService _notificationService;
    private readonly ILogger<WaitlistService> _logger;

    // Payment deadline duration (2 hours)
    private static readonly TimeSpan PaymentDeadlineDuration = TimeSpan.FromHours(2);

    public WaitlistService(
        AppDbContext context,
        INotificationService notificationService,
        ILogger<WaitlistService> logger)
    {
        _context = context;
        _notificationService = notificationService;
        _logger = logger;
    }

    public async Task<int> GetNextWaitlistPositionAsync(Guid eventId)
    {
        var maxPosition = await _context.EventRegistrations
            .Where(r => r.EventId == eventId && r.Status == "Waitlisted")
            .MaxAsync(r => (int?)r.WaitlistPosition) ?? 0;

        return maxPosition + 1;
    }

    public async Task<EventRegistration?> PromoteNextFromWaitlistAsync(Guid eventId)
    {
        var nextInLine = await _context.EventRegistrations
            .Where(r => r.EventId == eventId && r.Status == "Waitlisted")
            .OrderBy(r => r.WaitlistPosition)
            .Include(r => r.User)
            .Include(r => r.Event)
                .ThenInclude(e => e.Creator)
            .FirstOrDefaultAsync();

        if (nextInLine == null)
        {
            _logger.LogInformation("No waitlisted users to promote for event {EventId}", eventId);
            return null;
        }

        // Nobody is promoted onto a game that is over (EventService.HasEnded)
        if (EventService.HasEnded(nextInLine.Event, DateTime.UtcNow))
        {
            _logger.LogInformation("No promotion for event {EventId}: the game has already been played", eventId);
            return null;
        }

        // Promote the user
        nextInLine.Status = "Registered";
        nextInLine.WaitlistPosition = null;
        nextInLine.PromotedAt = DateTime.UtcNow;

        // Set payment deadline if event has a cost
        if (nextInLine.Event.Cost > 0)
        {
            nextInLine.PaymentDeadlineAt = DateTime.UtcNow.Add(PaymentDeadlineDuration);
        }

        // Assign team based on position balance (same logic as regular registration)
        nextInLine.TeamAssignment = await DetermineTeamAssignmentAsync(eventId, nextInLine.RegisteredPosition);

        await _context.SaveChangesAsync();

        // Send push notifications
        await NotifyUserAutoPromotedAsync(nextInLine);
        await NotifyOrganizerAutoPromotionAsync(nextInLine);

        // Update remaining waitlist positions
        await UpdateWaitlistPositionsAsync(eventId);

        _logger.LogInformation(
            "Promoted user {UserId} from waitlist for event {EventId}. Payment deadline: {Deadline}",
            nextInLine.UserId, eventId, nextInLine.PaymentDeadlineAt);

        return nextInLine;
    }

    public async Task UpdateWaitlistPositionsAsync(Guid eventId)
    {
        var waitlistedRegistrations = await _context.EventRegistrations
            .Where(r => r.EventId == eventId && r.Status == "Waitlisted")
            .OrderBy(r => r.WaitlistPosition)
            .ToListAsync();

        // Renumber positions starting from 1
        for (int i = 0; i < waitlistedRegistrations.Count; i++)
        {
            waitlistedRegistrations[i].WaitlistPosition = i + 1;
        }

        await _context.SaveChangesAsync();
    }

    public async Task ProcessExpiredPaymentDeadlinesAsync()
    {
        var expiredRegistrations = await _context.EventRegistrations
            .Where(r => r.Status == "Registered")
            .Where(r => r.PaymentDeadlineAt != null)
            .Where(r => r.PaymentDeadlineAt < DateTime.UtcNow)
            .Where(r => r.PaymentStatus == "Pending" || r.PaymentStatus == null)
            .Include(r => r.User)
            .Include(r => r.Event)
            .ToListAsync();

        // A game that is over is left alone: nobody who played is cancelled for an unpaid
        // deadline and nothing is sent; the registration stays as it is, for the organizer
        // to verify or remove. Skipped quietly (one debug line per pass, not one per row).
        var now = DateTime.UtcNow;
        var finished = expiredRegistrations.Count(r => EventService.HasEnded(r.Event, now));
        if (finished > 0)
        {
            _logger.LogDebug("Expired payment deadlines: {Count} registration(s) on games that are over left as they are", finished);
            expiredRegistrations = expiredRegistrations.Where(r => !EventService.HasEnded(r.Event, now)).ToList();
        }

        foreach (var registration in expiredRegistrations)
        {
            _logger.LogInformation(
                "Payment deadline expired for user {UserId} on event {EventId}. Cancelling registration.",
                registration.UserId, registration.EventId);

            // Cancel the registration
            registration.Status = "Cancelled";
            registration.PaymentDeadlineAt = null;

            await _context.SaveChangesAsync();

            // Notify user their registration was cancelled
            await NotifyRegistrationExpiredAsync(registration);

            // Promote next verified user from waitlist
            var promotionResult = await PromoteFromWaitlistAsync(
                registration.EventId, spotCount: 1, freedPosition: registration.RegisteredPosition);
            await SendPendingNotificationsAsync(promotionResult.PendingNotifications);
        }
    }

    public async Task<List<EventRegistration>> GetWaitlistAsync(Guid eventId)
    {
        return await _context.EventRegistrations
            .Where(r => r.EventId == eventId && r.Status == "Waitlisted")
            .OrderBy(r => r.WaitlistPosition)
            .Include(r => r.User)
            .ToListAsync();
    }

    public async Task<List<EventRegistration>> GetVerifiedWaitlistUsersAsync(Guid eventId)
    {
        return await _context.EventRegistrations
            .Include(r => r.User)
            .Where(r => r.EventId == eventId
                     && r.Status == "Waitlisted"
                     && r.PaymentStatus == "Verified")
            .OrderBy(r => r.RegisteredAt)
            .ThenBy(r => r.Id)
            .ToListAsync();
    }

    /// <summary>
    /// Determines team assignment based on current team balance by position.
    /// Same logic as EventService - assigns to the team with fewer players of the same position.
    /// </summary>
    private async Task<string> DetermineTeamAssignmentAsync(Guid eventId, string? registeredPosition)
    {
        var blackCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == eventId && r.Status == "Registered"
                && r.TeamAssignment == "Black" && r.RegisteredPosition == registeredPosition);
        var whiteCount = await _context.EventRegistrations
            .CountAsync(r => r.EventId == eventId && r.Status == "Registered"
                && r.TeamAssignment == "White" && r.RegisteredPosition == registeredPosition);

        return blackCount <= whiteCount ? "Black" : "White";
    }

    private async Task NotifyUserAutoPromotedAsync(EventRegistration registration)
    {
        // Don't notify about auto-promotions during draft mode
        if (!registration.Event.IsRosterPublished)
        {
            return;
        }

        if (string.IsNullOrEmpty(registration.User.PushToken))
        {
            return;
        }

        var deadlineText = registration.PaymentDeadlineAt.HasValue
            ? " Pay within 2 hours to secure your spot!"
            : "";

        var eventName = registration.Event.Name ?? $"Event on {registration.Event.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            registration.User.PushToken,
            "You're In!",
            $"A spot opened up for {eventName}.{deadlineText}",
            new { eventId = registration.EventId.ToString(), type = "auto_promoted" },
            userId: registration.UserId,
            type: "auto_promoted",
            organizationId: registration.Event.OrganizationId,
            eventId: registration.EventId);
    }

    private async Task NotifyPaymentReminderAsync(EventRegistration registration)
    {
        if (string.IsNullOrEmpty(registration.User.PushToken))
        {
            return;
        }

        var eventName = registration.Event.Name ?? $"Event on {registration.Event.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            registration.User.PushToken,
            "Payment Reminder",
            $"Don't forget to pay for {eventName}! Pay now to secure your spot.",
            new { eventId = registration.EventId.ToString(), type = "payment_reminder" },
            userId: registration.UserId,
            type: "payment_reminder",
            organizationId: registration.Event.OrganizationId,
            eventId: registration.EventId);
    }

    private async Task NotifyRegistrationExpiredAsync(EventRegistration registration)
    {
        if (string.IsNullOrEmpty(registration.User.PushToken))
        {
            return;
        }

        var eventName = registration.Event.Name ?? $"Event on {registration.Event.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            registration.User.PushToken,
            "Registration Expired",
            $"Your registration for {eventName} was cancelled due to missed payment deadline.",
            new { eventId = registration.EventId.ToString(), type = "registration_expired" },
            userId: registration.UserId,
            type: "registration_expired",
            organizationId: registration.Event.OrganizationId,
            eventId: registration.EventId);
    }

    private async Task NotifyOrganizerAutoPromotionAsync(EventRegistration registration)
    {
        // Don't notify about auto-promotions during draft mode
        if (!registration.Event.IsRosterPublished)
        {
            return;
        }

        if (string.IsNullOrEmpty(registration.Event.Creator.PushToken))
        {
            return;
        }

        var eventName = registration.Event.Name ?? $"Event on {registration.Event.EventDate:MMM d}";
        var userName = $"{registration.User.FirstName} {registration.User.LastName}".Trim();
        if (string.IsNullOrEmpty(userName)) userName = registration.User.Email;

        await _notificationService.SendPushNotificationAsync(
            registration.Event.Creator.PushToken,
            "Auto-Promotion",
            $"{userName} was auto-promoted from the waitlist for {eventName}",
            new { eventId = registration.EventId.ToString(), type = "auto_promotion" },
            userId: registration.Event.CreatorId,
            type: "auto_promotion",
            organizationId: registration.Event.OrganizationId,
            eventId: registration.EventId);
    }

    private async Task NotifyOrganizerPaymentMarkedAsync(EventRegistration registration)
    {
        if (string.IsNullOrEmpty(registration.Event.Creator.PushToken))
        {
            return;
        }

        var eventName = registration.Event.Name ?? $"Event on {registration.Event.EventDate:MMM d}";
        var userName = $"{registration.User.FirstName} {registration.User.LastName}".Trim();
        if (string.IsNullOrEmpty(userName)) userName = registration.User.Email;

        await _notificationService.SendPushNotificationAsync(
            registration.Event.Creator.PushToken,
            "Payment Marked",
            $"{userName} marked payment for {eventName}",
            new { eventId = registration.EventId.ToString(), type = "payment_marked" },
            userId: registration.Event.CreatorId,
            type: "payment_marked",
            organizationId: registration.Event.OrganizationId,
            eventId: registration.EventId);
    }

    private async Task NotifyUserPaymentVerifiedButFullAsync(EventRegistration registration)
    {
        if (string.IsNullOrEmpty(registration.User.PushToken))
        {
            return;
        }

        var eventName = registration.Event.Name ?? $"Event on {registration.Event.EventDate:MMM d}";

        await _notificationService.SendPushNotificationAsync(
            registration.User.PushToken,
            "Payment Verified - On Waitlist",
            $"Your payment for {eventName} was verified. You're on the priority waitlist and will be added when a spot opens.",
            new { eventId = registration.EventId.ToString(), type = "payment_verified_waitlist" },
            userId: registration.UserId,
            type: "payment_verified_waitlist",
            organizationId: registration.Event.OrganizationId,
            eventId: registration.EventId);
    }

    /// <summary>
    /// Promotes users from waitlist using priority queue: verified users first (by RegisteredAt).
    /// Unverified waitlisted users are NOT notified when spots open - the organizer handles all
    /// outreach manually (capacity often blips transiently while guests are swapped).
    /// </summary>
    /// <param name="eventId">The event ID</param>
    /// <param name="spotCount">Number of spots to fill</param>
    /// <param name="callerOwnsTransaction">If true, notifications are deferred (caller sends after their commit)</param>
    /// <param name="freedPosition">
    /// The position ("Goalie" or "Skater") of whoever left the spot. The spot goes
    /// to the first verified player in the organizer's waitlist order who plays
    /// that position, so a goalie leaving does not pull in an extra skater and a
    /// skater leaving does not pull in a third goalie. Null: any position.
    /// </param>
    /// <returns>PromotionResult with promoted registrations and pending notifications</returns>
    public async Task<PromotionResult> PromoteFromWaitlistAsync(
        Guid eventId,
        int spotCount = 1,
        bool callerOwnsTransaction = false,
        string? freedPosition = null)
    {
        var result = new PromotionResult();

        // Nobody is promoted onto a game that is over (EventService.HasEnded): every
        // automatic promotion (a cancel, an organizer's removal, an expired payment
        // deadline) comes through here, so it promotes and notifies no one. The action
        // that freed the spot is the caller's and is unaffected.
        var evt = await _context.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId);
        if (evt != null && EventService.HasEnded(evt, DateTime.UtcNow))
        {
            _logger.LogInformation("PromoteFromWaitlistAsync: no promotion for event {EventId}, the game has already been played", eventId);
            return result;
        }

        // Only players whose payment is verified are promoted automatically, in
        // the order the organizer has the waitlist in (then by when they signed up)
        var verifiedUsers = await _context.EventRegistrations
            .Include(r => r.User)
            .Include(r => r.Event)
                .ThenInclude(e => e.Creator)
            .Where(r => r.EventId == eventId
                     && r.Status == "Waitlisted"
                     && r.PaymentStatus == "Verified")
            .OrderBy(r => r.WaitlistPosition ?? int.MaxValue)
            .ThenBy(r => r.RegisteredAt)
            .ThenBy(r => r.Id)
            .ToListAsync();

        // Skaters only fill skater spots that are really open (goalies do not
        // count against MaxPlayers)
        var freedGoalie = string.Equals(freedPosition, "Goalie", StringComparison.OrdinalIgnoreCase);
        var openSkaterSpots = evt == null
            ? spotCount
            : evt.MaxPlayers - await _context.EventRegistrations.CountAsync(r =>
                r.EventId == eventId && r.Status == "Registered" && r.RegisteredPosition != "Goalie");

        var spotsRemaining = spotCount;

        foreach (var registration in verifiedUsers)
        {
            if (spotsRemaining <= 0)
            {
                break;
            }

            var isGoalie = registration.RegisteredPosition == "Goalie";
            if (freedPosition != null && isGoalie != freedGoalie)
            {
                continue; // plays the other position
            }
            if (!isGoalie)
            {
                if (openSkaterSpots <= 0)
                {
                    continue; // the roster has no room for another skater
                }
                openSkaterSpots--;
            }

            registration.Status = "Registered";
            registration.WaitlistPosition = null;
            registration.PromotedAt = DateTime.UtcNow;
            registration.PaymentDeadlineAt = null; // Already paid
            registration.TeamAssignment = await DetermineTeamAssignmentAsync(eventId, registration.RegisteredPosition);

            result.Promoted.Add(registration);
            result.PendingNotifications.Add(new PendingNotification
            {
                User = registration.User,
                Event = registration.Event,
                Organizer = registration.Event.Creator,
                Type = NotificationType.AutoPromoted
            });

            spotsRemaining--;
        }

        // Spots left after promoting verified users go unannounced - no spot_available blast
        // to unverified users. The organizer reaches out manually if a spot truly opens.

        await _context.SaveChangesAsync();

        // Update waitlist positions
        await UpdateWaitlistPositionsAsync(eventId);

        // Send notifications if we own the transaction
        if (!callerOwnsTransaction)
        {
            await SendPendingNotificationsAsync(result.PendingNotifications);
        }

        _logger.LogInformation(
            "PromoteFromWaitlistAsync: Promoted {PromotedCount} users, notified {NotifiedCount} for event {EventId}",
            result.Promoted.Count, result.PendingNotifications.Count, eventId);

        return result;
    }

    /// <summary>
    /// Sends pending notifications after a transaction has committed.
    /// </summary>
    public async Task SendPendingNotificationsAsync(List<PendingNotification> notifications)
    {
        foreach (var notification in notifications)
        {
            // Don't send roster-related notifications during draft mode
            if (!notification.Event.IsRosterPublished)
            {
                continue;
            }

            if (notification.Type == NotificationType.AutoPromoted)
            {
                // Send auto-promoted notification to user
                if (!string.IsNullOrEmpty(notification.User.PushToken))
                {
                    var eventName = notification.Event.Name ?? $"Event on {notification.Event.EventDate:MMM d}";
                    await _notificationService.SendPushNotificationAsync(
                        notification.User.PushToken,
                        "You're In!",
                        $"A spot opened up for {eventName}. You've been promoted from the waitlist!",
                        new { eventId = notification.Event.Id.ToString(), type = "auto_promoted" },
                        userId: notification.User.Id,
                        type: "auto_promoted",
                        organizationId: notification.Event.OrganizationId,
                        eventId: notification.Event.Id);
                }

                // Tell everyone who runs the game, not only whoever created it
                var promotedEventName = notification.Event.Name ?? $"Event on {notification.Event.EventDate:MMM d}";
                var promotedUserName = $"{notification.User.FirstName} {notification.User.LastName}".Trim();
                if (string.IsNullOrEmpty(promotedUserName)) promotedUserName = notification.User.Email;

                foreach (var manager in await EventManagers.GetAsync(_context, notification.Event, exceptUserId: notification.User.Id))
                {
                    if (string.IsNullOrEmpty(manager.PushToken))
                    {
                        continue;
                    }

                    await _notificationService.SendPushNotificationAsync(
                        manager.PushToken,
                        "Auto-Promotion",
                        $"{promotedUserName} was auto-promoted from the waitlist for {promotedEventName}",
                        new { eventId = notification.Event.Id.ToString(), type = "auto_promotion" },
                        userId: manager.Id,
                        type: "auto_promotion",
                        organizationId: notification.Event.OrganizationId,
                        eventId: notification.Event.Id);
                }
            }
        }
    }

    public async Task<bool> ReorderWaitlistAsync(Guid eventId, List<WaitlistReorderItem> items)
    {
        // Get current waitlist for this event
        var waitlist = await _context.EventRegistrations
            .Where(r => r.EventId == eventId && r.Status == "Waitlisted")
            .ToListAsync();

        // Validation 1: All waitlisted users must be included
        var itemIds = items.Select(i => i.RegistrationId).ToHashSet();
        var waitlistIds = waitlist.Select(w => w.Id).ToHashSet();
        if (!itemIds.SetEquals(waitlistIds))
        {
            throw new InvalidOperationException("All waitlisted users must be included");
        }

        // Validation 2: Positions must be sequential starting from 1
        var positions = items.Select(i => i.Position).OrderBy(p => p).ToList();
        var expected = Enumerable.Range(1, items.Count).ToList();
        if (!positions.SequenceEqual(expected))
        {
            throw new InvalidOperationException("Positions must be sequential starting from 1");
        }

        // Apply new positions
        foreach (var item in items)
        {
            var registration = waitlist.First(r => r.Id == item.RegistrationId);
            registration.WaitlistPosition = item.Position;
        }

        await _context.SaveChangesAsync();

        _logger.LogInformation(
            "Reordered waitlist for event {EventId}: {ItemCount} positions updated",
            eventId, items.Count);

        return true;
    }
}

/// <summary>
/// Result of a waitlist promotion operation.
/// </summary>
public class PromotionResult
{
    /// <summary>
    /// Registrations that were promoted from waitlist to registered.
    /// </summary>
    public List<EventRegistration> Promoted { get; set; } = new();

    /// <summary>
    /// Notifications pending to be sent (auto-promoted).
    /// </summary>
    public List<PendingNotification> PendingNotifications { get; set; } = new();
}

/// <summary>
/// A notification pending to be sent after transaction commit.
/// </summary>
public class PendingNotification
{
    public User User { get; set; } = null!;
    public Event Event { get; set; } = null!;
    public User? Organizer { get; set; }
    public NotificationType Type { get; set; }
}

/// <summary>
/// Type of notification to send.
/// </summary>
public enum NotificationType
{
    /// <summary>User was auto-promoted from waitlist.</summary>
    AutoPromoted
}
