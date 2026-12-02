using System.Security.Claims;

namespace BHMHockey.Api.Security;

/// <summary>
/// What an account may do before its email address is confirmed.
///
/// It can sign in, read everything it could read anyway, manage itself (profile,
/// password, push token, notifications, delete the account) and confirm the
/// email. Every other change - signing up for a game, joining or creating an
/// organization, anything an organizer does - is refused with a 403 that says
/// what to do. Never a 401: every app version takes a 401 to mean "delete the
/// saved login".
///
/// Reads are left open on purpose. The app version a new player installs may be
/// older than the confirmation screen; with reads open it still works, and the
/// first thing they try to do tells them to open the email, whose link is
/// handled by this API and needs no app screen at all.
/// </summary>
public static class EmailVerificationGate
{
    /// <summary>"true"/"false", set on the principal by SessionTokenValidation from the account as it is now.</summary>
    public const string VerifiedClaim = "email_verified";

    public const string Message =
        "Confirm your email address first. Open the email we sent you and tap the link, or enter its code in the app.";

    public static bool IsAllowedBeforeVerification(string method, PathString path)
    {
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return true;
        }

        return path.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/notifications", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/users/me", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/users/me/push-token", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Must come after UseAuthentication: it reads the claim the session check adds.</summary>
    public static IApplicationBuilder UseEmailVerificationGate(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var user = context.User;
            if (user.Identity?.IsAuthenticated == true
                && user.FindFirst(VerifiedClaim)?.Value == "false"
                && !IsAllowedBeforeVerification(context.Request.Method, context.Request.Path)
                && EmailVerificationSettings.IsRequired(context.RequestServices.GetRequiredService<IConfiguration>()))
            {
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(EmailVerificationGate).FullName!)
                    .LogWarning(
                        "Refused {Method} {Path} for user {UserId}: email address not confirmed",
                        context.Request.Method, context.Request.Path,
                        user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("sub")?.Value);

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { message = Message, code = "email_not_verified" });
                return;
            }

            await next(context);
        });
    }
}
