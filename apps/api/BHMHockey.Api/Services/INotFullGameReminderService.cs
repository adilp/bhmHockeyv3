namespace BHMHockey.Api.Services;

public interface INotFullGameReminderService
{
    /// <summary>
    /// Send push notifications when a game is not full, approximately 48 hours before
    /// event start. A game that belongs to an organization reminds that organization's
    /// subscribers who have notifications enabled and are not already on the roster or
    /// waitlist, whatever its visibility (InviteOnly games are never reminded). A
    /// standalone game has no subscriber audience and is not broadcast at all.
    /// Push-only (no in-app persistence).
    /// </summary>
    Task SendNotFullRemindersAsync();
}
