namespace BHMHockey.Api.Models.DTOs;

/// <summary>GET/PUT /api/users/me/game-reminder. Time is "HH:mm" in Central.</summary>
public record GameReminderSettingsDto(bool Enabled, bool DayBefore, string Time);

/// <summary>Leave a field out (null) to keep it.</summary>
public record UpdateGameReminderRequest(bool? Enabled, bool? DayBefore, string? Time);
