using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BHMHockey.Api.Security;

/// <summary>
/// The one shape every "slow down" answer takes: HTTP 429, a Retry-After header
/// in seconds, and a body of { message } like every other error in this API.
///
/// It must never be 401. Every version of the mobile app treats ANY 401 as a
/// dead session: it deletes the saved login and returns to the login screen.
/// A 429 is shown to the user as its message and nothing else happens.
/// </summary>
public static class TooManyAttempts
{
    public const int StatusCode = StatusCodes.Status429TooManyRequests;

    /// <summary>"Too many attempts. Try again in N minutes." (seconds when under a minute).</summary>
    public static string Message(TimeSpan retryAfter)
    {
        var seconds = RetryAfterSeconds(retryAfter);
        if (seconds < 60)
        {
            return $"Too many attempts. Try again in {seconds} second{(seconds == 1 ? "" : "s")}.";
        }

        var minutes = (int)Math.Ceiling(seconds / 60.0);
        return $"Too many attempts. Try again in {minutes} minute{(minutes == 1 ? "" : "s")}.";
    }

    public static int RetryAfterSeconds(TimeSpan retryAfter) =>
        Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));

    public static IActionResult Result(HttpContext context, TimeSpan retryAfter)
    {
        context.Response.Headers.RetryAfter = RetryAfterSeconds(retryAfter).ToString(CultureInfo.InvariantCulture);
        return new ObjectResult(new { message = Message(retryAfter) }) { StatusCode = StatusCode };
    }
}

/// <summary>
/// Thrown by a service when an attempt is refused for now. Deliberately not an
/// InvalidOperationException or UnauthorizedAccessException, so the controllers'
/// existing catch blocks (400 and 401) do not swallow it; the filter below turns
/// it into a 429.
/// </summary>
public class TooManyAttemptsException : Exception
{
    public TooManyAttemptsException(TimeSpan retryAfter) : base(TooManyAttempts.Message(retryAfter))
    {
        RetryAfter = retryAfter;
    }

    public TimeSpan RetryAfter { get; }
}

/// <summary>Registered for all controllers: a TooManyAttemptsException becomes the 429 answer.</summary>
public sealed class TooManyAttemptsExceptionFilter : IExceptionFilter
{
    private readonly ILogger<TooManyAttemptsExceptionFilter> _logger;

    public TooManyAttemptsExceptionFilter(ILogger<TooManyAttemptsExceptionFilter> logger)
    {
        _logger = logger;
    }

    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not TooManyAttemptsException tooMany)
        {
            return;
        }

        _logger.LogWarning(
            "Refused {Path}: too many attempts, retry after {RetryAfterSeconds}s",
            context.HttpContext.Request.Path, TooManyAttempts.RetryAfterSeconds(tooMany.RetryAfter));
        context.Result = TooManyAttempts.Result(context.HttpContext, tooMany.RetryAfter);
        context.ExceptionHandled = true;
    }
}
