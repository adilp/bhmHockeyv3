using BHMHockey.Api.Models.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BHMHockey.Api.Security;

/// <summary>
/// Put on the login action. Before the password is checked it asks
/// <see cref="ILoginThrottle"/> whether this email (from this address) may try
/// again yet; if not, the action never runs and the answer is a 429. When the
/// action answers 200, the failure count is cleared.
///
/// A refused attempt is answered the same way whether or not the email has an
/// account, and before any password is looked at - so the right password is
/// also refused until the wait is over.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ThrottleLoginAttribute : Attribute, IFilterFactory
{
    public bool IsReusable => false;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        ActivatorUtilities.CreateInstance<LoginThrottleFilter>(serviceProvider);
}

public sealed class LoginThrottleFilter : IAsyncActionFilter
{
    private readonly ILoginThrottle _throttle;
    private readonly IClientAddressResolver _addresses;
    private readonly ILogger<LoginThrottleFilter> _logger;

    public LoginThrottleFilter(
        ILoginThrottle throttle,
        IClientAddressResolver addresses,
        ILogger<LoginThrottleFilter> logger)
    {
        _throttle = throttle;
        _addresses = addresses;
        _logger = logger;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var email = context.ActionArguments.Values.OfType<LoginRequest>().FirstOrDefault()?.Email;
        var address = _addresses.Resolve(context.HttpContext);

        var decision = _throttle.BeginLogin(email, address);
        if (!decision.Allowed)
        {
            // No email in the log: people type passwords into the email box
            _logger.LogWarning(
                "Login refused: too many failed attempts from {ClientAddress}, retry after {RetryAfterSeconds}s",
                address?.Key ?? "unknown address", TooManyAttempts.RetryAfterSeconds(decision.RetryAfter));
            context.Result = TooManyAttempts.Result(context.HttpContext, decision.RetryAfter);
            return;
        }

        var executed = await next();

        if (executed.Exception == null && Succeeded(executed.Result))
        {
            _throttle.LoginSucceeded(email, address);
        }
        else if (executed.Exception == null)
        {
            _logger.LogWarning("Failed login from {ClientAddress}", address?.Key ?? "unknown address");
        }
    }

    private static bool Succeeded(IActionResult? result) =>
        result is ObjectResult { StatusCode: null or (>= 200 and < 300) } or OkResult;
}
