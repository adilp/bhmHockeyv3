namespace BHMHockey.Api.Models.Entities;

/// <summary>
/// A person's own game reminder: one push a day, at a time they choose (Central), listing
/// the games they are on the roster for - the next day's, or that day's. Any game, any
/// organization type. No row means off. Kept beside User, not on it, so nothing an
/// installed app reads about a user changes.
/// </summary>
public class UserGameReminder
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public bool Enabled { get; set; }
    /// <summary>True: remind about tomorrow's games. False: about today's.</summary>
    public bool DayBefore { get; set; } = true;
    /// <summary>Time of day in Central (America/Chicago).</summary>
    public TimeOnly Time { get; set; } = GameReminderDefaults.Time;
    /// <summary>The Central date of the last day this reminder was dealt with (sent, or nothing to send).</summary>
    public DateOnly? LastSentOn { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public static class GameReminderDefaults
{
    public static readonly TimeOnly Time = new(8, 0);
}
