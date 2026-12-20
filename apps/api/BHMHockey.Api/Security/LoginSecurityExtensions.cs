using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BHMHockey.Api.Security;

/// <summary>
/// Everything Program.cs needs for login hardening, in two calls:
/// <c>builder.Services.AddLoginSecurity(builder.Configuration)</c> and
/// <c>app.UseLoginSecurity()</c>.
/// </summary>
public static class LoginSecurityExtensions
{
    /// <summary>
    /// Rate-limiter policy for the sign-in endpoints. Opt an action in with
    /// <c>[EnableRateLimiting(LoginSecurityExtensions.AuthEndpointsPolicy)]</c>;
    /// every endpoint without it (including /health) is not limited at all.
    /// </summary>
    public const string AuthEndpointsPolicy = "auth-endpoints";

    public const string TooManyRequestsMessage =
        "Too many requests from your network. Please wait a minute and try again.";

    public static IServiceCollection AddLoginSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LoginSecurityOptions>(configuration.GetSection(LoginSecurityOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IClientAddressResolver, ClientAddressResolver>();
        services.AddSingleton<ILoginThrottle, LoginThrottle>();
        // Limits on the "no account uses this address" email (password reset)
        services.AddSingleton<INoAccountNoticeLimiter, NoAccountNoticeLimiter>();

        // A service that refuses an attempt throws TooManyAttemptsException;
        // this turns it into the 429 answer for every controller
        services.Configure<MvcOptions>(options => options.Filters.Add<TooManyAttemptsExceptionFilter>());

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = TooManyAttempts.StatusCode;
            limiter.OnRejected = async (rejected, cancellationToken) =>
            {
                var http = rejected.HttpContext;
                var window = http.RequestServices.GetRequiredService<IOptions<LoginSecurityOptions>>().Value.AuthRequestWindow;
                var retryAfter = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : window;

                http.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(LoginSecurityExtensions))
                    .LogWarning(
                        "Refused {Path}: too many sign-in requests from {ClientAddress}",
                        http.Request.Path,
                        http.RequestServices.GetRequiredService<IClientAddressResolver>().Resolve(http)?.Key ?? "unknown address");

                http.Response.Headers.RetryAfter =
                    TooManyAttempts.RetryAfterSeconds(retryAfter).ToString(CultureInfo.InvariantCulture);
                await http.Response.WriteAsJsonAsync(new { message = TooManyRequestsMessage }, cancellationToken);
            };

            limiter.AddPolicy(AuthEndpointsPolicy, http =>
            {
                var options = http.RequestServices.GetRequiredService<IOptions<LoginSecurityOptions>>().Value;
                var address = http.RequestServices.GetRequiredService<IClientAddressResolver>().Resolve(http);

                // No trustworthy address (see ClientAddressResolver): do not limit,
                // rather than make every user share one allowance
                if (address == null || options.AuthRequestsPerAddress <= 0)
                {
                    return RateLimitPartition.GetNoLimiter("unlimited");
                }

                return RateLimitPartition.GetFixedWindowLimiter(address.Key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.AuthRequestsPerAddress,
                    Window = options.AuthRequestWindow,
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });
        });

        return services;
    }

    public static IApplicationBuilder UseLoginSecurity(this IApplicationBuilder app) => app.UseRateLimiter();
}
