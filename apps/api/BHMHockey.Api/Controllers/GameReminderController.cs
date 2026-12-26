using System.Security.Claims;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BHMHockey.Api.Controllers;

/// <summary>
/// The signed-in person's game reminder: on or off, the day before or the same day, and
/// the time (Central). NEW routes; nothing the installed app calls changed.
/// </summary>
[ApiController]
[Route("api/users/me/game-reminder")]
[Authorize]
public class GameReminderController : ControllerBase
{
    private readonly IGameReminderService _reminders;
    private readonly ILogger<GameReminderController> _logger;

    public GameReminderController(IGameReminderService reminders, ILogger<GameReminderController> logger)
    {
        _reminders = reminders;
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

    [HttpGet]
    public async Task<ActionResult<GameReminderSettingsDto>> Get() => Ok(await _reminders.GetAsync(Me()));

    [HttpPut]
    public async Task<ActionResult<GameReminderSettingsDto>> Update([FromBody] UpdateGameReminderRequest request)
    {
        try
        {
            return Ok(await _reminders.UpdateAsync(Me(), request, DateTime.UtcNow));
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Game reminder update refused: {Message}", ex.Message);
            return BadRequest(new { message = ex.Message });
        }
    }
}
