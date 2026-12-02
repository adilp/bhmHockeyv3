using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace BHMHockey.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;
    private readonly ILogger<AuthController> _logger;

    public AuthController(IAuthService authService, ILogger<AuthController> logger)
    {
        _authService = authService;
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

    private bool IsAdmin()
    {
        return User.FindFirst(ClaimTypes.Role)?.Value == "Admin";
    }

    [HttpPost("register")]
    [EnableRateLimiting(LoginSecurityExtensions.AuthEndpointsPolicy)]
    public async Task<ActionResult<AuthResponse>> Register([FromBody] RegisterRequest request)
    {
        try
        {
            var response = await _authService.RegisterAsync(request);
            return Ok(response);
        }
        catch (AccountRestoreEmailSentException ex)
        {
            // `code` lets the app take the person to the screen where the emailed code goes
            return BadRequest(new { message = ex.Message, code = AccountRestoreEmailSentException.Code });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("login")]
    [EnableRateLimiting(LoginSecurityExtensions.AuthEndpointsPolicy)]
    [ThrottleLogin]
    public async Task<ActionResult<AuthResponse>> Login([FromBody] LoginRequest request)
    {
        try
        {
            var response = await _authService.LoginAsync(request);
            return Ok(response);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    [HttpPost("refresh")]
    public async Task<ActionResult<AuthResponse>> RefreshToken([FromBody] RefreshTokenRequest request)
    {
        try
        {
            var response = await _authService.RefreshTokenAsync(request.RefreshToken);
            return Ok(response);
        }
        catch (Exception ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Sign out the device making the request: ends the one token it presented
    /// and clears the account's push token. Other devices stay signed in.
    /// </summary>
    /// <remarks>
    /// Every app version calls this with its bearer token and no body, just
    /// before deleting the token locally, and ignores the answer.
    /// </remarks>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        Guid userId;
        try
        {
            userId = GetCurrentUserId();
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning("Logout refused: {Message}", ex.Message);
            return Unauthorized(new { message = ex.Message });
        }

        var tokenId = User.FindFirst(SessionClaims.TokenId)?.Value;

        DateTime? expiresAtUtc = null;
        if (long.TryParse(User.FindFirst("exp")?.Value, out var expUnixSeconds))
        {
            expiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(expUnixSeconds).UtcDateTime;
        }

        await _authService.LogoutAsync(userId, tokenId, expiresAtUtc);
        return NoContent();
    }

    /// <summary>
    /// Admin-only endpoint to reset a user's password.
    /// Generates a temporary password that must be shared with the user securely.
    /// Signs the user out of every device.
    /// </summary>
    /// <param name="userId">The user ID to reset password for</param>
    /// <returns>The temporary password to share with the user</returns>
    [HttpPost("admin/reset-password/{userId}")]
    [Authorize]
    public async Task<ActionResult<AdminPasswordResetResponse>> AdminResetPassword(Guid userId)
    {
        if (!IsAdmin())
        {
            return Forbid();
        }

        try
        {
            var response = await _authService.AdminResetPasswordAsync(userId);
            return Ok(response);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Admin-only endpoint to get system stats.
    /// </summary>
    /// <returns>Stats including user counts</returns>
    [HttpGet("admin/stats")]
    [Authorize]
    public async Task<ActionResult<AdminStatsResponse>> GetAdminStats()
    {
        if (!IsAdmin())
        {
            return Forbid();
        }

        var stats = await _authService.GetAdminStatsAsync();
        return Ok(stats);
    }

    /// <summary>
    /// Admin-only endpoint to search users by email or name.
    /// </summary>
    /// <param name="query">Search query (matches email, first name, or last name)</param>
    /// <returns>List of matching users</returns>
    [HttpGet("admin/users/search")]
    [Authorize]
    public async Task<ActionResult<List<AdminUserSearchResult>>> SearchUsers([FromQuery] string query)
    {
        if (!IsAdmin())
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
        {
            return BadRequest(new { message = "Search query must be at least 2 characters" });
        }

        var results = await _authService.SearchUsersAsync(query);
        return Ok(results);
    }

    /// <summary>
    /// Change password for the currently authenticated user. Every token issued
    /// before the change stops working, on every device; the response carries a
    /// fresh token so the device that made the change can stay signed in.
    /// </summary>
    /// <remarks>
    /// The declared return type stays the untyped ActionResult: the installed
    /// apps' contract pins it, and "token" is an addition they ignore.
    ///
    /// A wrong current password is a 400, never a 401. The app treats any 401
    /// as "this session is dead" and signs the user out, and a typo must not
    /// do that.
    /// </remarks>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<ActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var token = await _authService.ChangePasswordAsync(userId, request, User.FindFirst(SessionClaims.TokenId)?.Value);
            return Ok(new ChangePasswordResponse("Password changed successfully", token));
        }
        catch (UnauthorizedAccessException ex)
        {
            // Only reachable when the token names no user, i.e. a token problem
            _logger.LogWarning("Change password refused: {Message}", ex.Message);
            return Unauthorized(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Change password failed: {Message}", ex.Message);
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Request password reset. Sends notification to admin.
    /// Does not reveal if email exists (security).
    /// </summary>
    [HttpPost("forgot-password")]
    [EnableRateLimiting(LoginSecurityExtensions.AuthEndpointsPolicy)]
    public async Task<ActionResult<ForgotPasswordResponse>> ForgotPassword([FromBody] ForgotPasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return BadRequest(new { message = "Email is required" });
        }

        var response = await _authService.ForgotPasswordAsync(request);
        return Ok(response);
    }

    /// <summary>
    /// Admin-only endpoint to update a user's role.
    /// </summary>
    /// <param name="userId">The user ID to update</param>
    /// <param name="request">The new role</param>
    /// <returns>Updated user info</returns>
    [HttpPut("admin/users/{userId}/role")]
    [Authorize]
    public async Task<ActionResult<AdminUpdateRoleResponse>> UpdateUserRole(Guid userId, [FromBody] AdminUpdateRoleRequest request)
    {
        if (!IsAdmin())
        {
            return Forbid();
        }

        var validRoles = new[] { "Player", "Organizer", "Admin" };
        if (!validRoles.Contains(request.Role))
        {
            return BadRequest(new { message = "Invalid role. Must be Player, Organizer, or Admin." });
        }

        try
        {
            var response = await _authService.UpdateUserRoleAsync(userId, request.Role);
            return Ok(response);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
