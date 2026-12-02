using System.Net;
using System.Security.Claims;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BHMHockey.Api.Controllers;

/// <summary>
/// Confirming the email address on an account.
///
/// The app uses the first two (send again, enter the code). The other two are
/// the web page behind the link in the email: it works from any device and
/// needs no particular app version. Opening the link only SHOWS a button;
/// pressing it is what confirms - mail scanners follow links on their own, and
/// a link that confirmed by being opened would let them confirm for anyone.
/// </summary>
[ApiController]
[Route("api/auth/email-verification")]
[EnableRateLimiting(LoginSecurityExtensions.AuthEndpointsPolicy)]
public class EmailVerificationController : ControllerBase
{
    public const string ConfirmedMessage = "Your email address is confirmed.";
    public const string SentMessage = "We've sent a new email with a link and a code.";

    private readonly IEmailVerificationService _verification;
    private readonly ILogger<EmailVerificationController> _logger;

    public EmailVerificationController(
        IEmailVerificationService verification,
        ILogger<EmailVerificationController> logger)
    {
        _verification = verification;
        _logger = logger;
    }

    private Guid? CurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    private bool AlreadyVerified() =>
        User.FindFirst(EmailVerificationGate.VerifiedClaim)?.Value == "true";

    /// <summary>Email a fresh link and code to the signed-in account.</summary>
    [Authorize]
    [HttpPost("send")]
    public async Task<ActionResult<EmailVerificationResponse>> Send()
    {
        var userId = CurrentUserId();
        if (userId == null)
        {
            return BadRequest(new { message = "User not found" });
        }

        if (AlreadyVerified())
        {
            return Ok(new EmailVerificationResponse(ConfirmedMessage, true));
        }

        try
        {
            await _verification.ResendAsync(userId.Value);
            return Ok(new EmailVerificationResponse(SentMessage, false));
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Confirmation email not sent for user {UserId}: {Message}", userId, ex.Message);
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Confirm the signed-in account's email with the 6-digit code.</summary>
    [Authorize]
    [HttpPost("confirm")]
    public async Task<ActionResult<EmailVerificationResponse>> Confirm([FromBody] ConfirmEmailRequest request)
    {
        var userId = CurrentUserId();
        if (userId == null)
        {
            return BadRequest(new { message = "User not found" });
        }

        if (string.IsNullOrWhiteSpace(request?.Code))
        {
            return BadRequest(new { message = "Enter the 6-digit code from the email" });
        }

        try
        {
            await _verification.ConfirmCodeAsync(userId.Value, request.Code);
            return Ok(new EmailVerificationResponse(ConfirmedMessage, true));
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Email confirmation failed for user {UserId}: {Message}", userId, ex.Message);
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>The page the emailed link opens: a Confirm button, or "this link no longer works".</summary>
    [AllowAnonymous]
    [HttpGet("confirm")]
    public async Task<ContentResult> ConfirmPage([FromQuery] string? token)
    {
        if (!await _verification.IsLinkLiveAsync(token))
        {
            _logger.LogWarning("Email confirmation page opened with a link that is not live");
            return Page(HttpStatusCode.OK, "This link no longer works",
                "It has already been used or has expired. If your email is not confirmed yet, " +
                "open the BHM Hockey app and ask for a new email.");
        }

        var form =
            "<form method=\"post\" action=\"confirm-link\">" +
            $"<input type=\"hidden\" name=\"token\" value=\"{WebUtility.HtmlEncode(token)}\">" +
            "<button type=\"submit\">Confirm my email</button></form>";
        return Page(HttpStatusCode.OK, "Confirm your email",
            "Press the button to confirm this email address for your BHM Hockey account.", form);
    }

    /// <summary>The Confirm button on that page.</summary>
    [AllowAnonymous]
    [HttpPost("confirm-link")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<ContentResult> ConfirmLink([FromForm] string? token)
    {
        if (await _verification.ConfirmLinkAsync(token))
        {
            return Page(HttpStatusCode.OK, "Email confirmed",
                "Thanks - your email address is confirmed. Go back to the BHM Hockey app to carry on.");
        }

        _logger.LogWarning("Email confirmation by link failed: the link is not live");
        return Page(HttpStatusCode.BadRequest, "This link no longer works",
            "It has already been used or has expired. Open the BHM Hockey app and ask for a new email.");
    }

    /// <summary>A small self-contained page: no scripts, nothing loaded from elsewhere.</summary>
    private ContentResult Page(HttpStatusCode status, string heading, string body, string extraHtml = "")
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers["X-Frame-Options"] = "DENY";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] =
            "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

        var html =
            "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
            "<meta name=\"robots\" content=\"noindex\">" +
            $"<title>{WebUtility.HtmlEncode(heading)} - BHM Hockey</title>" +
            "<style>body{margin:0;background:#0D1117;color:#E6EDF3;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;line-height:1.5}" +
            "main{max-width:420px;margin:0 auto;padding:48px 20px}h1{font-size:24px;margin:0 0 12px}p{color:#9DA7B3;margin:0 0 24px}" +
            "button{background:#00D9C0;color:#0D1117;border:0;border-radius:8px;padding:14px 20px;font-size:16px;font-weight:600;width:100%}</style></head>" +
            $"<body><main><h1>{WebUtility.HtmlEncode(heading)}</h1><p>{WebUtility.HtmlEncode(body)}</p>{extraHtml}</main></body></html>";

        return new ContentResult
        {
            StatusCode = (int)status,
            ContentType = "text/html; charset=utf-8",
            Content = html
        };
    }
}
