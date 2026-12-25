namespace BHMHockey.Api.Models.DTOs;

// Organization types, league seasons, teams and captains. Every type here is NEW
// and is served only by new endpoints: no response the installed app already reads
// (organizations, events, rosters) gains a field. Mirrored by hand in
// packages/shared/src/types/leagues.ts.

// ---------------------------------------------------------------------------
// GET/PUT /api/organizations/{id}/settings
// ---------------------------------------------------------------------------

public record OrganizationSettingsDto(
    Guid OrganizationId,
    string Type,                    // "Pickup" | "Skills" | "League"
    int? SeasonLengthGames,         // games in a new season, when set
    bool RollOverTeams,
    bool RollOverRosters,
    bool RollOverCaptains,
    bool EnableRosterPositions);

/// <summary>Null means "not sent": the stored value is kept.</summary>
public record UpdateOrganizationSettingsRequest(
    string? Type,
    int? SeasonLengthGames,
    bool? RollOverTeams,
    bool? RollOverRosters,
    bool? RollOverCaptains,
    bool? EnableRosterPositions);

// ---------------------------------------------------------------------------
// Seasons
// ---------------------------------------------------------------------------

public record LeagueSeasonSummaryDto(
    Guid Id, string Name, DateOnly StartDate, int LengthGames,
    string Status,                  // "Current" | "Archived"
    int TeamCount, DateTime CreatedAt, DateTime? ArchivedAt);

public record LeagueSeasonDto(
    Guid Id, Guid OrganizationId, string Name, DateOnly StartDate, int LengthGames,
    string Status, DateTime CreatedAt, DateTime? ArchivedAt,
    bool CanManage,                 // the caller is the commissioner (an admin of the organization)
    Guid? MyTeamId,                 // the caller's team this season, if any
    List<LeagueTeamDto> Teams);

/// <summary>
/// Name: optional ("Season 3" when absent). LengthGames: optional, the organization's
/// SeasonLengthGames when absent. EndCurrentSeason must be true when the organization
/// already has a current season: it is archived, and the new season rolls over from it.
/// </summary>
public record CreateLeagueSeasonRequest(string? Name, DateOnly StartDate, int? LengthGames, bool EndCurrentSeason);

public record UpdateLeagueSeasonRequest(string? Name, DateOnly? StartDate, int? LengthGames);

// ---------------------------------------------------------------------------
// Teams
// ---------------------------------------------------------------------------

public record LeagueTeamDto(
    Guid Id, string Name, string Color,
    LeaguePersonDto? Captain, LeaguePersonDto? AlternateCaptain,
    List<LeagueTeamMemberDto> Members);

public record LeaguePersonDto(Guid UserId, string FirstName, string LastName);

public record LeagueTeamMemberDto(
    Guid UserId, string FirstName, string LastName,
    Dictionary<string, string>? Positions,
    bool IsCaptain, bool IsAlternateCaptain,
    bool? SeasonPaid);              // shown to the commissioner and to the player; null for everyone else

public record CreateLeagueTeamRequest(string? Name, string? Color);
public record UpdateLeagueTeamRequest(string? Name, string? Color);
public record AddLeagueTeamMemberRequest(Guid UserId);
/// <summary>UserId null removes the captain (or the alternate).</summary>
public record SetLeagueTeamRoleRequest(Guid? UserId);
public record SetSeasonPaymentRequest(bool Paid);
