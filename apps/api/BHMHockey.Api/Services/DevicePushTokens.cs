using BHMHockey.Api.Data;
using BHMHockey.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// Keeps the list of devices an account is notified on (<see cref="DevicePushToken"/>).
///
/// <c>User.PushToken</c> is kept alongside it: it always holds one of the
/// account's device tokens, or null when the account has no device. The rest of
/// the code only asks "does this user have a token?" and hands that token to
/// <see cref="INotificationService"/>, which sends to every device of the
/// account that owns it.
///
/// Every method changes tracked entities and leaves SaveChanges to the caller,
/// so the change commits together with whatever caused it.
/// </summary>
public static class DevicePushTokens
{
    public const int MaxTokenLength = 255;
    public const int MaxSessionIdLength = 64;

    /// <summary>
    /// Records that <paramref name="user"/> is signed in on the device named by
    /// <paramref name="token"/>. A device has one signed-in account, so any
    /// other account holding the token gives it up.
    /// </summary>
    public static async Task SaveAsync(AppDbContext context, User user, string token, string? sessionId, DateTime now)
    {
        sessionId = UsableSessionId(sessionId);

        var rows = await context.DevicePushTokens
            .Where(d => d.Token == token || d.UserId == user.Id)
            .ToListAsync();

        var row = rows.FirstOrDefault(d => d.Token == token);
        Guid? previousOwnerId = null;
        if (row == null)
        {
            row = new DevicePushToken { UserId = user.Id, Token = token, SessionId = sessionId, CreatedAt = now, UpdatedAt = now };
            context.DevicePushTokens.Add(row);
            rows.Add(row);
        }
        else
        {
            if (row.UserId != user.Id) previousOwnerId = row.UserId;
            row.UserId = user.Id;
            row.SessionId = sessionId;
            row.UpdatedAt = now;
        }

        // The same login on the same device with a new token: the operating
        // system replaced the device's token, and the old one is dead
        if (sessionId != null)
        {
            foreach (var stale in rows.Where(d => d.UserId == user.Id && d.SessionId == sessionId && d.Token != token).ToList())
            {
                context.DevicePushTokens.Remove(stale);
                rows.Remove(stale);
            }
        }

        user.PushToken = token;
        user.UpdatedAt = now;

        // Anyone else who still shows this token (the person signed in on the
        // device before) falls back to another of their devices, or to none
        var others = await context.Users
            .Where(u => u.Id != user.Id && (u.PushToken == token || u.Id == previousOwnerId))
            .ToListAsync();
        foreach (var other in others)
        {
            other.PushToken = await context.DevicePushTokens
                .Where(d => d.UserId == other.Id && d.Token != token)
                .OrderByDescending(d => d.UpdatedAt)
                .Select(d => d.Token)
                .FirstOrDefaultAsync();
            other.UpdatedAt = now;
        }
    }

    /// <summary>
    /// Stops notifications to the device that is signing out, found by the login
    /// token it presents. The account's other devices are untouched. When the
    /// device cannot be told apart (it never saved a token under this login),
    /// rows that predate per-device tracking are removed instead, so a
    /// signed-out phone is never left receiving the account's notifications.
    /// </summary>
    public static async Task RemoveForSessionAsync(AppDbContext context, User user, string? sessionId, DateTime now)
    {
        sessionId = UsableSessionId(sessionId);
        var rows = await context.DevicePushTokens.Where(d => d.UserId == user.Id).ToListAsync();

        var ending = sessionId == null
            ? new List<DevicePushToken>()
            : rows.Where(d => d.SessionId == sessionId).ToList();
        if (ending.Count == 0)
        {
            ending = rows.Where(d => d.SessionId == null).ToList();
        }

        context.DevicePushTokens.RemoveRange(ending);
        SetAccountToken(user, rows.Except(ending), now);
    }

    /// <summary>
    /// Every login of the account has just been ended (password change or reset,
    /// account deletion): its devices stop being notified. The device that made
    /// the change, if any, stays and is tied to its new login token.
    /// </summary>
    public static async Task RemoveAllAsync(AppDbContext context, User user, DateTime now, string? keepSessionId = null, string? newSessionId = null)
    {
        keepSessionId = UsableSessionId(keepSessionId);
        var rows = await context.DevicePushTokens.Where(d => d.UserId == user.Id).ToListAsync();

        var kept = keepSessionId == null
            ? new List<DevicePushToken>()
            : rows.Where(d => d.SessionId == keepSessionId).ToList();
        foreach (var row in kept)
        {
            row.SessionId = UsableSessionId(newSessionId);
            row.UpdatedAt = now;
        }

        context.DevicePushTokens.RemoveRange(rows.Except(kept));
        SetAccountToken(user, kept, now);
    }

    private static void SetAccountToken(User user, IEnumerable<DevicePushToken> remaining, DateTime now)
    {
        var token = remaining.OrderByDescending(d => d.UpdatedAt).Select(d => d.Token).FirstOrDefault();
        if (user.PushToken != token)
        {
            user.PushToken = token;
            user.UpdatedAt = now;
        }
    }

    private static string? UsableSessionId(string? sessionId) =>
        string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > MaxSessionIdLength ? null : sessionId;
}
