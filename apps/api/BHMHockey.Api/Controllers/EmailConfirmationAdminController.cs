using System.Security.Claims;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BHMHockey.Api.Controllers;

/// <summary>
/// Lets an admin confirm one account's email address by hand, for the person
/// whose mail provider never delivers the confirmation email. Open to app
/// admins and anyone who administers an organization - the same people the
/// email test is open to, and the ones a stuck player actually asks.
///
/// The admin has to name the account by its exact email address: there is no
/// search here, so this cannot be used to look up who has an account.
/// </summary>
[ApiController]
[Route("api/auth/admin")]
[Authorize]
[EnableRateLimiting(LoginSecurityExtensions.AuthEndpointsPolicy)]
public class EmailConfirmationAdminController : ControllerBase
{
    public const string ConfirmedMessage = "That account's email address is now confirmed.";
    public const string AlreadyConfirmedMessage = "That account's email address was already confirmed.";
    public const string NotFoundMessage =
        "No account uses that email address. Check the spelling - it has to match what was typed at sign-up.";
    public const string DeletedMessage =
        "That account was deleted. Signing up again with the same address emails a link that brings it back.";
    public const string OwnAccountMessage =
        "You can't confirm your own email address this way. Use the code or link in your email.";

    private readonly IEmailVerificationService _verification;
    private readonly IOrganizationAdminService _organizationAdminService;
    private readonly ILogger<EmailConfirmationAdminController> _logger;

    public EmailConfirmationAdminController(
        IEmailVerificationService verification,
        IOrganizationAdminService organizationAdminService,
        ILogger<EmailConfirmationAdminController> logger)
    {
        _verification = verification;
        _organizationAdminService = organizationAdminService;
        _logger = logger;
    }

    /// <summary>
    /// Mark one account's email address as confirmed. 404 when no account uses
    /// the address, 400 for a deleted account or the caller's own.
    /// </summary>
    [HttpPost("confirm-email")]
    public async Task<ActionResult<AdminConfirmEmailResponse>> ConfirmEmail([FromBody] AdminConfirmEmailRequest request)
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        if (!Guid.TryParse(claim, out var adminId))
        {
            return BadRequest(new { message = "User not found" });
        }

        var isAppAdmin = User.FindFirst(ClaimTypes.Role)?.Value == "Admin";
        if (!isAppAdmin && !await _organizationAdminService.IsAdminOfAnyOrganizationAsync(adminId))
        {
            _logger.LogWarning("Confirming an email by hand denied for user {UserId}: not an app or organization admin", adminId);
            return Forbid();
        }

        var result = await _verification.ConfirmByAdminAsync(request?.Email, adminId);
        switch (result.Outcome)
        {
            case AdminEmailConfirmationOutcome.NotFound:
                return NotFound(new { message = NotFoundMessage });
            case AdminEmailConfirmationOutcome.AccountDeleted:
                return BadRequest(new { message = DeletedMessage });
            case AdminEmailConfirmationOutcome.OwnAccount:
                return BadRequest(new { message = OwnAccountMessage });
        }

        var already = result.Outcome == AdminEmailConfirmationOutcome.AlreadyConfirmed;
        return Ok(new AdminConfirmEmailResponse(
            EmailVerified: true,
            AlreadyConfirmed: already,
            AccountCreatedAt: result.AccountCreatedAt ?? default,
            ConfirmationEmailsAttempted: result.ConfirmationEmailsAttempted,
            LastConfirmationEmailAt: result.LastConfirmationEmailAt,
            Message: already ? AlreadyConfirmedMessage : ConfirmedMessage));
    }
}
