using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace BHMHockey.Api.Services;

public static class SessionClaims
{
    /// <summary>
    /// The account's <c>TokenVersion</c> when the token was issued. A token
    /// without this claim (every token issued before the claim existed) counts
    /// as version 0.
    /// </summary>
    public const string TokenVersion = "token_version";

    /// <summary>The token's unique id, as written by the token generator.</summary>
    public const string TokenId = "jti";
}

/// <summary>
/// The account could not be looked up, so nothing is known about whether the
/// token is good. Surfaces as a 503 - never as a 401, which every app version
/// takes to mean "delete the saved login".
/// </summary>
public sealed class SessionCheckUnavailableException : Exception
{
    public SessionCheckUnavailableException(Exception inner)
        : base("The account could not be looked up to check the session", inner)
    {
    }
}

/// <summary>
/// Runs on every request that presents a correctly signed, unexpired token.
/// The token only proves who the caller was when it was issued; this asks the
/// account what is true now.
/// </summary>
public static class SessionTokenValidation
{
    public static async Task OnTokenValidated(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var subject = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? principal?.FindFirst("sub")?.Value;

        if (principal == null || !Guid.TryParse(subject, out var userId))
        {
            context.Fail("The token does not name a user");
            return;
        }

        // No claim = issued before token versions existed = version 0
        var tokenVersion = 0;
        var versionClaim = principal.FindFirst(SessionClaims.TokenVersion)?.Value;
        if (versionClaim != null
            && !int.TryParse(versionClaim, NumberStyles.Integer, CultureInfo.InvariantCulture, out tokenVersion))
        {
            context.Fail("The token's version is not a number");
            return;
        }

        var tokenId = principal.FindFirst(SessionClaims.TokenId)?.Value;
        if (string.IsNullOrEmpty(tokenId))
        {
            tokenId = context.SecurityToken?.Id;
        }

        var sessions = context.HttpContext.RequestServices.GetRequiredService<IAccountSessionService>();
        var requestAborted = context.HttpContext.RequestAborted;

        SessionCheck check;
        try
        {
            check = await sessions.CheckAsync(userId, tokenVersion, tokenId, requestAborted);
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
            // The caller hung up; there is nobody to answer
            throw;
        }
        catch (Exception ex)
        {
            // Our trouble, not the token's. Do NOT call context.Fail here.
            throw new SessionCheckUnavailableException(ex);
        }

        if (!check.IsValid)
        {
            var logger = context.HttpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(SessionTokenValidation).FullName!);
            logger.LogInformation(
                "Rejected a token for user {UserId}: {Reason}", userId, check.FailureReason);

            context.Fail($"The session is no longer valid: {check.FailureReason}");
            return;
        }

        // The role inside the token is whatever it was at login. Replace it with
        // the account's current role so every User.FindFirst(ClaimTypes.Role) /
        // IsInRole check downstream sees a promotion or demotion at once.
        foreach (var identity in principal.Identities)
        {
            var staleRoles = identity.Claims
                .Where(c => c.Type == ClaimTypes.Role || c.Type == identity.RoleClaimType || c.Type == "role")
                .ToList();
            foreach (var claim in staleRoles)
            {
                identity.RemoveClaim(claim);
            }
        }

        if (principal.Identity is ClaimsIdentity primary)
        {
            primary.AddClaim(new Claim(ClaimTypes.Role, check.Role!));
            // Read by EmailVerificationGate; like the role, always the account's
            // state now, never what a token says
            primary.AddClaim(new Claim(
                Security.EmailVerificationGate.VerifiedClaim, check.EmailVerified ? "true" : "false"));
        }
    }

    /// <summary>
    /// Answers 503 when the session check itself could not run. Must be
    /// registered BEFORE UseAuthentication, which is where the exception is thrown.
    /// </summary>
    public static IApplicationBuilder UseSessionCheckFailureAs503(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (SessionCheckUnavailableException ex) when (!context.Response.HasStarted)
            {
                var logger = context.RequestServices
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(SessionTokenValidation).FullName!);
                logger.LogError(ex.InnerException,
                    "Could not look up the account to check a session on {Method} {Path}; answering 503",
                    context.Request.Method, context.Request.Path);

                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "5";
                await context.Response.WriteAsJsonAsync(new
                {
                    message = "The server is having trouble right now. Please try again in a moment."
                });
            }
        });
    }
}
