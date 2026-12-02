using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace BHMHockey.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class UsersController : ControllerBase
{
    private readonly IUserService _userService;
    private readonly IOrganizationService _organizationService;
    private readonly IEventService _eventService;
    private readonly IBadgeService _badgeService;
    private readonly ITournamentTeamMemberService _tournamentTeamMemberService;
    private readonly ITournamentService _tournamentService;
    private readonly IOrganizationWaiverService _waiverService;
    private readonly ILogger<UsersController> _logger;

    public UsersController(
        IUserService userService,
        IOrganizationService organizationService,
        IEventService eventService,
        IBadgeService badgeService,
        ITournamentTeamMemberService tournamentTeamMemberService,
        ITournamentService tournamentService,
        IOrganizationWaiverService waiverService,
        ILogger<UsersController> logger)
    {
        _userService = userService;
        _organizationService = organizationService;
        _eventService = eventService;
        _badgeService = badgeService;
        _tournamentTeamMemberService = tournamentTeamMemberService;
        _tournamentService = tournamentService;
        _waiverService = waiverService;
        _logger = logger;
    }

    private Guid GetCurrentUserId()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst("sub")?.Value;

        if (userIdClaim == null || !Guid.TryParse(userIdClaim, out var userId))
        {
            throw new UnauthorizedAccessException("User ID not found in token");
        }

        return userId;
    }

    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> GetCurrentUser()
    {
        try
        {
            var userId = GetCurrentUserId();
            var user = await _userService.GetUserByIdAsync(userId);

            if (user == null)
            {
                return NotFound(new { message = "User not found" });
            }

            return Ok(user);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    [HttpPut("me")]
    public async Task<ActionResult<UserDto>> UpdateProfile([FromBody] UpdateUserProfileRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var updatedUser = await _userService.UpdateProfileAsync(userId, request);
            return Ok(updatedUser);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("me/push-token")]
    public async Task<ActionResult> UpdatePushToken([FromBody] UpdatePushTokenRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            // The login token's id ties the device to this login, so logging out can find it
            await _userService.UpdatePushTokenAsync(userId, request.PushToken, User.FindFirst(SessionClaims.TokenId)?.Value);
            return Ok(new { message = "Push token updated successfully" });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("me/subscriptions")]
    public async Task<ActionResult<List<OrganizationSubscriptionDto>>> GetMySubscriptions()
    {
        try
        {
            var userId = GetCurrentUserId();
            var subscriptions = await _organizationService.GetUserSubscriptionsAsync(userId);
            return Ok(subscriptions);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    [HttpGet("me/registrations")]
    public async Task<ActionResult<List<EventDto>>> GetMyRegistrations()
    {
        try
        {
            var userId = GetCurrentUserId();
            var events = await _eventService.GetUserRegistrationsAsync(userId);
            return Ok(events);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    [HttpGet("me/organizations")]
    public async Task<ActionResult<List<OrganizationDto>>> GetMyOrganizations()
    {
        try
        {
            var userId = GetCurrentUserId();
            var organizations = await _organizationService.GetUserAdminOrganizationsAsync(userId);
            return Ok(organizations);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    [HttpDelete("me")]
    public async Task<ActionResult> DeleteAccount()
    {
        try
        {
            var userId = GetCurrentUserId();
            await _userService.DeleteAccountAsync(userId);
            return Ok(new { message = "Account deleted successfully" });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Orgs where the current user holds an active registration on an upcoming
    /// event but has not accepted the org's current waiver. Powers the blocking
    /// accept-or-leave gate shown on app open/foreground.
    /// </summary>
    [HttpGet("me/pending-waivers")]
    public async Task<ActionResult<List<PendingWaiverDto>>> GetMyPendingWaivers()
    {
        try
        {
            var userId = GetCurrentUserId();
            var pending = await _waiverService.GetPendingWaiversAsync(userId);
            return Ok(pending);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning("Pending waivers request unauthorized: {Message}", ex.Message);
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Gets all badges for a user, sorted by display order
    /// </summary>
    /// <param name="id">The user ID</param>
    /// <returns>List of user badges</returns>
    [HttpGet("{id}/badges")]
    public async Task<ActionResult<List<UserBadgeDto>>> GetUserBadges(Guid id)
    {
        try
        {
            // Any authenticated user can view any user's badges (public achievements)
            var badges = await _badgeService.GetUserBadgesAsync(id);
            return Ok(badges);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Updates the display order of the current user's badges
    /// </summary>
    /// <param name="request">Ordered list of all badge IDs</param>
    /// <returns>204 No Content on success</returns>
    [HttpPatch("me/badges/order")]
    public async Task<ActionResult> UpdateBadgeOrder([FromBody] UpdateBadgeOrderRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            await _badgeService.UpdateBadgeOrderAsync(userId, request.BadgeIds);
            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Gets all uncelebrated badges for the current user
    /// </summary>
    /// <returns>List of uncelebrated badges with rarity counts, sorted by earned date</returns>
    [HttpGet("me/badges/uncelebrated")]
    public async Task<ActionResult<List<UncelebratedBadgeDto>>> GetUncelebratedBadges()
    {
        try
        {
            var userId = GetCurrentUserId();
            Console.WriteLine($"🎖️ [GetUncelebratedBadges] Fetching for userId: {userId}");
            var badges = await _badgeService.GetUncelebratedBadgesAsync(userId);
            Console.WriteLine($"🎖️ [GetUncelebratedBadges] Found {badges.Count} uncelebrated badges");
            return Ok(badges);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Marks a badge as celebrated for the current user
    /// </summary>
    /// <param name="id">The badge ID to celebrate</param>
    /// <returns>204 No Content on success</returns>
    [HttpPatch("me/badges/{id}/celebrate")]
    public async Task<ActionResult> CelebrateBadge(Guid id)
    {
        try
        {
            var userId = GetCurrentUserId();
            await _badgeService.CelebrateBadgeAsync(userId, id);
            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Gets all pending tournament team invitations for the current user
    /// </summary>
    /// <returns>List of pending team invitations with team and tournament info</returns>
    [HttpGet("me/tournament-invitations")]
    public async Task<ActionResult<List<PendingTeamInvitationDto>>> GetMyTournamentInvitations()
    {
        try
        {
            var userId = GetCurrentUserId();
            var invitations = await _tournamentTeamMemberService.GetUserPendingInvitationsAsync(userId);
            return Ok(invitations);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Gets the current user's tournament history grouped by status (Active, Past, Organizing)
    /// </summary>
    /// <param name="filter">Optional filter: "won" or null for all tournaments</param>
    /// <param name="year">Optional year filter to show tournaments from a specific year</param>
    /// <returns>Tournament history grouped by Active, Past, and Organizing</returns>
    [HttpGet("me/tournaments")]
    public async Task<ActionResult<MyTournamentsResponseDto>> GetMyTournaments(
        [FromQuery] string? filter,
        [FromQuery] int? year)
    {
        try
        {
            var userId = GetCurrentUserId();
            var filterDto = new UserTournamentsFilterDto { Filter = filter, Year = year };
            var result = await _tournamentService.GetUserTournamentsAsync(userId, userId, filterDto);
            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Gets another user's public tournament history grouped by status
    /// </summary>
    /// <param name="id">The user ID to get tournament history for</param>
    /// <param name="filter">Optional filter: "won" or null for all tournaments</param>
    /// <param name="year">Optional year filter to show tournaments from a specific year</param>
    /// <returns>Tournament history grouped by Active, Past, and Organizing</returns>
    [HttpGet("{id}/tournaments")]
    public async Task<ActionResult<MyTournamentsResponseDto>> GetUserTournaments(
        Guid id,
        [FromQuery] string? filter,
        [FromQuery] int? year)
    {
        // Get current user id if authenticated, otherwise null for public view
        Guid? currentUserId = null;
        try
        {
            currentUserId = GetCurrentUserId();
        }
        catch
        {
            // User not authenticated - that's okay for public view
        }

        var filterDto = new UserTournamentsFilterDto { Filter = filter, Year = year };
        var result = await _tournamentService.GetUserTournamentsAsync(id, currentUserId, filterDto);
        return Ok(result);
    }

    /// <summary>
    /// Gets all upcoming tournament matches for the current user
    /// </summary>
    /// <returns>List of upcoming matches across all tournaments where user's team is scheduled or playing</returns>
    [HttpGet("me/upcoming-tournament-matches")]
    public async Task<ActionResult<List<UpcomingTournamentMatchDto>>> GetMyUpcomingTournamentMatches()
    {
        try
        {
            var userId = GetCurrentUserId();
            var matches = await _tournamentService.GetUpcomingMatchesForUserAsync(userId);
            return Ok(matches);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }
}
