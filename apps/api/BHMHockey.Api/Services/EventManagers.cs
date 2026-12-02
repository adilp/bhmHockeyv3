using BHMHockey.Api.Data;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// Who runs a game, for notices meant for "the organizer". A game that belongs
/// to an organization is run by every admin of that organization, not only the
/// one who created it; a standalone game by its creator. Deleted accounts are
/// left out.
/// </summary>
public static class EventManagers
{
    public static async Task<List<User>> GetAsync(AppDbContext context, Event evt, Guid? exceptUserId = null)
    {
        var managerIds = evt.OrganizationId.HasValue
            ? await context.OrganizationAdmins
                .Where(a => a.OrganizationId == evt.OrganizationId.Value)
                .Select(a => a.UserId)
                .ToListAsync()
            : new List<Guid> { evt.CreatorId };

        // An organization left with no admin row still has the game's creator
        if (managerIds.Count == 0)
        {
            managerIds.Add(evt.CreatorId);
        }

        return await context.Users
            .Where(u => managerIds.Contains(u.Id) && u.IsActive && u.Id != exceptUserId)
            .ToListAsync();
    }

    /// <summary>
    /// Sends one notice to each manager. Managers without a device still get it
    /// in their in-app notification list.
    /// </summary>
    public static async Task NotifyAsync(
        AppDbContext context,
        INotificationService notifications,
        Event evt,
        string title,
        string body,
        string type,
        Guid? exceptUserId = null)
    {
        foreach (var manager in await GetAsync(context, evt, exceptUserId))
        {
            await notifications.SendPushNotificationAsync(
                manager.PushToken ?? string.Empty,
                title,
                body,
                new { eventId = evt.Id.ToString(), type },
                userId: manager.Id,
                type: type,
                organizationId: evt.OrganizationId,
                eventId: evt.Id);
        }
    }
}
