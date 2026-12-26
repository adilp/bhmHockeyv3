using System.Security.Claims;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BHMHockey.Api.Controllers;

/// <summary>
/// Organization types and settings, league seasons, teams, captains and season
/// payments. Every route is NEW; nothing the installed app calls changed.
/// Status codes: 404 when the thing does not exist (or is not visible), 403 when the
/// caller may not, 400 with { message } for a rule. Never 401 for a signed-in caller:
/// a 401 signs the user out of the app.
/// </summary>
[ApiController]
[Route("api")]
[Authorize]
public class LeaguesController : ControllerBase
{
    private readonly ILeagueService _leagues;
    private readonly ILeagueScheduleService _schedule;
    private readonly ILeagueLineupService _lineups;
    private readonly ILogger<LeaguesController> _logger;

    public LeaguesController(ILeagueService leagues, ILeagueScheduleService schedule, ILeagueLineupService lineups,
        ILogger<LeaguesController> logger)
    {
        _leagues = leagues;
        _schedule = schedule;
        _lineups = lineups;
        _logger = logger;
    }

    private Guid Me()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        if (claim == null || !Guid.TryParse(claim, out var id))
        {
            throw new UnauthorizedAccessException("User ID not found in token");
        }
        return id;
    }

    /// <summary>Runs one call and maps its outcome to a status. Every refusal is logged.</summary>
    private async Task<ActionResult<T>> Run<T>(string action, Func<Task<T?>> call) where T : class
    {
        try
        {
            var result = await call();
            if (result == null)
            {
                _logger.LogWarning("{Action}: not found", action);
                return NotFound(new { message = "Not found" });
            }
            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning("{Action} denied: {Message}", action, ex.Message);
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("{Action} refused: {Message}", action, ex.Message);
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>An organization's type and league settings. Any signed-in user may read them (the roster screen uses EnableRosterPositions).</summary>
    [HttpGet("organizations/{id:guid}/settings")]
    public Task<ActionResult<OrganizationSettingsDto>> GetSettings(Guid id) =>
        Run(nameof(GetSettings), () => _leagues.GetSettingsAsync(id));

    /// <summary>Change the organization's type and settings (commissioner). Null fields are left as they are.</summary>
    [HttpPut("organizations/{id:guid}/settings")]
    public Task<ActionResult<OrganizationSettingsDto>> UpdateSettings(Guid id, [FromBody] UpdateOrganizationSettingsRequest request) =>
        Run(nameof(UpdateSettings), () => _leagues.UpdateSettingsAsync(id, request, Me()));

    /// <summary>An organization's seasons, the current one first (members only).</summary>
    [HttpGet("organizations/{id:guid}/seasons")]
    public Task<ActionResult<List<LeagueSeasonSummaryDto>>> GetSeasons(Guid id) =>
        Run(nameof(GetSeasons), () => _leagues.GetSeasonsAsync(id, Me()));

    /// <summary>The current season with its teams and rosters; 404 when there is none.</summary>
    [HttpGet("organizations/{id:guid}/seasons/current")]
    public Task<ActionResult<LeagueSeasonDto>> GetCurrentSeason(Guid id) =>
        Run(nameof(GetCurrentSeason), () => _leagues.GetCurrentSeasonAsync(id, Me()));

    /// <summary>Add a season (commissioner). Ends and archives the current one when confirmed, and rolls over from it.</summary>
    [HttpPost("organizations/{id:guid}/seasons")]
    public Task<ActionResult<LeagueSeasonDto>> CreateSeason(Guid id, [FromBody] CreateLeagueSeasonRequest request) =>
        Run(nameof(CreateSeason), () => _leagues.CreateSeasonAsync(id, request, Me()));

    /// <summary>One season, current or archived (members only).</summary>
    [HttpGet("seasons/{seasonId:guid}")]
    public Task<ActionResult<LeagueSeasonDto>> GetSeason(Guid seasonId) =>
        Run(nameof(GetSeason), () => _leagues.GetSeasonAsync(seasonId, Me()));

    /// <summary>Rename a season or change its start or number of games (commissioner, current season only).</summary>
    [HttpPut("seasons/{seasonId:guid}")]
    public Task<ActionResult<LeagueSeasonDto>> UpdateSeason(Guid seasonId, [FromBody] UpdateLeagueSeasonRequest request) =>
        Run(nameof(UpdateSeason), () => _leagues.UpdateSeasonAsync(seasonId, request, Me()));

    /// <summary>End a season without starting another (commissioner).</summary>
    [HttpPost("seasons/{seasonId:guid}/archive")]
    public Task<ActionResult<LeagueSeasonDto>> ArchiveSeason(Guid seasonId) =>
        Run(nameof(ArchiveSeason), () => _leagues.ArchiveSeasonAsync(seasonId, Me()));

    /// <summary>Add a team (commissioner).</summary>
    [HttpPost("seasons/{seasonId:guid}/teams")]
    public Task<ActionResult<LeagueSeasonDto>> CreateTeam(Guid seasonId, [FromBody] CreateLeagueTeamRequest request) =>
        Run(nameof(CreateTeam), () => _leagues.CreateTeamAsync(seasonId, request, Me()));

    /// <summary>Rename a team or change its color (commissioner).</summary>
    [HttpPut("league-teams/{teamId:guid}")]
    public Task<ActionResult<LeagueSeasonDto>> UpdateTeam(Guid teamId, [FromBody] UpdateLeagueTeamRequest request) =>
        Run(nameof(UpdateTeam), () => _leagues.UpdateTeamAsync(teamId, request, Me()));

    /// <summary>Remove a team with no players (commissioner).</summary>
    [HttpDelete("league-teams/{teamId:guid}")]
    public Task<ActionResult<LeagueSeasonDto>> DeleteTeam(Guid teamId) =>
        Run(nameof(DeleteTeam), () => _leagues.DeleteTeamAsync(teamId, Me()));

    /// <summary>Put a member of the organization on a team (commissioner). One team per player per season.</summary>
    [HttpPost("league-teams/{teamId:guid}/members")]
    public Task<ActionResult<LeagueSeasonDto>> AddMember(Guid teamId, [FromBody] AddLeagueTeamMemberRequest request) =>
        Run(nameof(AddMember), () => _leagues.AddMemberAsync(teamId, request.UserId, Me()));

    /// <summary>Take a player off a team (commissioner).</summary>
    [HttpDelete("league-teams/{teamId:guid}/members/{userId:guid}")]
    public Task<ActionResult<LeagueSeasonDto>> RemoveMember(Guid teamId, Guid userId) =>
        Run(nameof(RemoveMember), () => _leagues.RemoveMemberAsync(teamId, userId, Me()));

    /// <summary>Choose or clear a team's captain (commissioner).</summary>
    [HttpPut("league-teams/{teamId:guid}/captain")]
    public Task<ActionResult<LeagueSeasonDto>> SetCaptain(Guid teamId, [FromBody] SetLeagueTeamRoleRequest request) =>
        Run(nameof(SetCaptain), () => _leagues.SetCaptainAsync(teamId, request.UserId, Me()));

    /// <summary>Choose or clear a team's alternate captain (the team's captains or the commissioner).</summary>
    [HttpPut("league-teams/{teamId:guid}/alternate-captain")]
    public Task<ActionResult<LeagueSeasonDto>> SetAlternateCaptain(Guid teamId, [FromBody] SetLeagueTeamRoleRequest request) =>
        Run(nameof(SetAlternateCaptain), () => _leagues.SetAlternateCaptainAsync(teamId, request.UserId, Me()));

    /// <summary>Mark a player paid or unpaid for the season (commissioner).</summary>
    [HttpPut("league-teams/{teamId:guid}/members/{userId:guid}/season-payment")]
    public Task<ActionResult<LeagueSeasonDto>> SetSeasonPayment(Guid teamId, Guid userId, [FromBody] SetSeasonPaymentRequest request) =>
        Run(nameof(SetSeasonPayment), () => _leagues.SetSeasonPaymentAsync(teamId, userId, request.Paid, Me()));

    // ------------------------------------------------------------- schedule

    /// <summary>A season's games in date order, with each day's bye teams (members only).</summary>
    [HttpGet("seasons/{seasonId:guid}/games")]
    public Task<ActionResult<List<LeagueGameDto>>> GetGames(Guid seasonId) =>
        Run(nameof(GetGames), () => _schedule.GetGamesAsync(seasonId, Me()));

    /// <summary>
    /// Add games to a season (commissioner): the whole season at once, or one game later.
    /// Several games send members one notice. Answers with the whole schedule.
    /// </summary>
    [HttpPost("seasons/{seasonId:guid}/games")]
    public Task<ActionResult<List<LeagueGameDto>>> ScheduleGames(Guid seasonId, [FromBody] ScheduleLeagueGamesRequest request) =>
        Run(nameof(ScheduleGames), () => _schedule.ScheduleGamesAsync(seasonId, request, Me()));

    /// <summary>Move a game or change its rink, teams or length (commissioner). Null fields are kept.</summary>
    [HttpPut("league-games/{eventId:guid}")]
    public Task<ActionResult<List<LeagueGameDto>>> UpdateGame(Guid eventId, [FromBody] UpdateLeagueGameRequest request) =>
        Run(nameof(UpdateGame), () => _schedule.UpdateGameAsync(eventId, request, Me()));

    /// <summary>Cancel a game (commissioner). Both teams are told.</summary>
    [HttpPost("league-games/{eventId:guid}/cancel")]
    public Task<ActionResult<List<LeagueGameDto>>> CancelGame(Guid eventId) =>
        Run(nameof(CancelGame), () => _schedule.CancelGameAsync(eventId, Me()));

    /// <summary>The league games in the caller's leagues, with the caller's team in each, so the app can tell them apart in game lists.</summary>
    [HttpGet("league-games/mine")]
    public async Task<ActionResult<List<MyLeagueGameDto>>> GetMyLeagueGames() => Ok(await _schedule.GetMyLeagueGamesAsync(Me()));

    // -------------------------------------------------------------- lineups

    /// <summary>Both teams' lineups for a league game, with pending subs and the day's bye teams (members only).</summary>
    [HttpGet("league-games/{eventId:guid}/lineup")]
    public Task<ActionResult<LeagueLineupDto>> GetLineup(Guid eventId) =>
        Run(nameof(GetLineup), () => _lineups.GetLineupAsync(eventId, Me()));

    /// <summary>Set a team's own players for the game, in order (the team's captains or the commissioner). Subs stay.</summary>
    [HttpPut("league-games/{eventId:guid}/lineup/{teamId:guid}")]
    public Task<ActionResult<LeagueLineupDto>> SetLineup(Guid eventId, Guid teamId, [FromBody] SetLeagueLineupRequest request) =>
        Run(nameof(SetLineup), () => _lineups.SetLineupAsync(eventId, teamId, request, Me()));

    /// <summary>Take one player (or sub) out of a team's lineup.</summary>
    [HttpDelete("league-games/{eventId:guid}/lineup/{teamId:guid}/players/{userId:guid}")]
    public Task<ActionResult<LeagueLineupDto>> RemoveLineupPlayer(Guid eventId, Guid teamId, Guid userId) =>
        Run(nameof(RemoveLineupPlayer), () => _lineups.RemovePlayerAsync(eventId, teamId, userId, Me()));

    /// <summary>
    /// Add a sub. A goalie (any goalie) goes straight in; a skater must come from the bye
    /// team and waits for the other team's captain.
    /// </summary>
    [HttpPost("league-games/{eventId:guid}/lineup/{teamId:guid}/subs")]
    public Task<ActionResult<LeagueLineupDto>> AddSub(Guid eventId, Guid teamId, [FromBody] AddLeagueSubRequest request) =>
        Run(nameof(AddSub), () => _lineups.AddSubAsync(eventId, teamId, request, Me()));

    /// <summary>Goalies the game's captains (or the commissioner) can sub in, by name. Names only.</summary>
    [HttpGet("league-games/{eventId:guid}/goalies")]
    public Task<ActionResult<List<LeaguePersonDto>>> SearchGoalies(Guid eventId, [FromQuery] string? query) =>
        Run(nameof(SearchGoalies), () => _lineups.SearchGoaliesAsync(eventId, query, Me()));

    /// <summary>Approve a pending sub (the other team's captains or the commissioner). The sub is told.</summary>
    [HttpPost("league-subs/{subId:guid}/approve")]
    public Task<ActionResult<LeagueLineupDto>> ApproveSub(Guid subId) =>
        Run(nameof(ApproveSub), () => _lineups.ApproveSubAsync(subId, Me()));

    /// <summary>Decline a pending sub (the other team's captains or the commissioner).</summary>
    [HttpPost("league-subs/{subId:guid}/decline")]
    public Task<ActionResult<LeagueLineupDto>> DeclineSub(Guid subId) =>
        Run(nameof(DeclineSub), () => _lineups.DeclineSubAsync(subId, Me()));

    /// <summary>Withdraw a pending sub (the asking team's captains or the commissioner).</summary>
    [HttpPost("league-subs/{subId:guid}/withdraw")]
    public Task<ActionResult<LeagueLineupDto>> WithdrawSub(Guid subId) =>
        Run(nameof(WithdrawSub), () => _lineups.WithdrawSubAsync(subId, Me()));
}
