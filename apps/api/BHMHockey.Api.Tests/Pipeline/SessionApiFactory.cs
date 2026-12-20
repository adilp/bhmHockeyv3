using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BHMHockey.Api.Data;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace BHMHockey.Api.Tests.Pipeline;

/// <summary>A clock the tests move by hand, so cache expiry can be tested without waiting.</summary>
public sealed class TestClock : ISystemClock
{
    public DateTimeOffset UtcNow { get; private set; } = DateTimeOffset.UtcNow;

    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>Stands in for SMTP and keeps what would have been sent.</summary>
public sealed class CapturingEmailSender : IEmailSender
{
    public List<(string To, string Text)> Sent { get; } = new();

    /// <summary>The same emails as <see cref="Sent"/>, whole.</summary>
    public List<(string To, string Subject, string Text, string Html)> Messages { get; } = new();

    /// <summary>Set to make every send fail, as it does with the mail server down.</summary>
    public volatile Exception? Failure;

    public Task SendAsync(string toAddress, string subject, string textBody, string htmlBody, CancellationToken cancellationToken = default)
    {
        var failure = Failure;
        if (failure != null)
        {
            return Task.FromException(failure);
        }

        Sent.Add((toAddress, textBody));
        Messages.Add((toAddress, subject, textBody, htmlBody));
        return Task.CompletedTask;
    }
}

/// <summary>Flip <see cref="Exception"/> to make every account lookup fail, as it would with the database down.</summary>
public sealed class LookupFault
{
    public volatile Exception? Exception;
}

/// <summary>The real session service, except that its database read can be made to fail.</summary>
public sealed class FaultableAccountSessionService : AccountSessionService
{
    private readonly LookupFault _fault;

    public FaultableAccountSessionService(
        AppDbContext context,
        AccountSessionCache cache,
        ILogger<AccountSessionService> logger,
        LookupFault fault)
        : base(context, cache, logger)
    {
        _fault = fault;
    }

    protected override Task<AccountSessionState?> LoadFromDatabaseAsync(Guid userId, CancellationToken cancellationToken)
    {
        var failure = _fault.Exception;
        return failure != null
            ? Task.FromException<AccountSessionState?>(failure)
            : base.LoadFromDatabaseAsync(userId, cancellationToken);
    }
}

/// <summary>
/// Hosts the real application - Program.cs, its middleware order, the JWT
/// bearer handler and the controllers - over an in-memory database. Session
/// revocation lives in the authentication pipeline, so it has to be tested
/// through real HTTP requests; calling the services directly would prove nothing.
/// </summary>
public class SessionApiFactory : WebApplicationFactory<Program>
{
    public const string Secret = "pipeline-test-signing-key-at-least-32-chars-long";
    public const string Issuer = "pipeline-test-issuer";
    public const string Audience = "pipeline-test-audience";

    private readonly string _databaseName = Guid.NewGuid().ToString();

    /// <summary>What Jwt:ExpiryMinutes is set to. Null leaves appsettings.json's value in place.</summary>
    public string? ExpiryMinutes { get; init; }

    /// <summary>
    /// EmailVerification:Required. Off unless a test is about it, so the session
    /// tests' freshly registered accounts can act straight away.
    /// </summary>
    public bool RequireEmailConfirmation { get; init; }

    public TestClock Clock { get; } = new();
    public CapturingEmailSender Emails { get; } = new();
    public LookupFault LookupFault { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // "Testing", not "Development": no dev-only fallbacks, and startup
        // failures are fatal just as they are in production.
        builder.UseEnvironment("Testing");

        // UseSetting reaches Program.cs as command-line configuration, so it is
        // in place before the top-level statements read it and it outranks any
        // environment variable on the machine running the tests.
        builder.UseSetting("Jwt:Secret", Secret);
        builder.UseSetting("Jwt:Issuer", Issuer);
        builder.UseSetting("Jwt:Audience", Audience);
        if (ExpiryMinutes != null)
        {
            builder.UseSetting("Jwt:ExpiryMinutes", ExpiryMinutes);
        }
        builder.UseSetting("EmailVerification:Required", RequireEmailConfirmation ? "true" : "false");
        builder.UseSetting(
            "ConnectionStrings:DefaultConnection",
            "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused");

        // Rejections and simulated outages are logged on purpose; keep them out of the test output
        builder.ConfigureLogging(logging => logging.ClearProviders());

        builder.ConfigureServices(services =>
        {
            // In-memory database in place of PostgreSQL
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseInMemoryDatabase(_databaseName));

            // No timers firing in the background while a test runs
            var backgroundJobs = services
                .Where(d => d.ServiceType == typeof(IHostedService)
                    && d.ImplementationType?.Namespace == "BHMHockey.Api.Services.Background")
                .ToList();
            foreach (var job in backgroundJobs)
            {
                services.Remove(job);
            }

            // Nothing leaves the process: no push notifications, no email
            services.RemoveAll<INotificationService>();
            services.AddScoped(_ => Mock.Of<INotificationService>());
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);

            // Cache expiry on a hand-moved clock
            services.Configure<MemoryCacheOptions>(options => options.Clock = Clock);

            // The real session check, with a switch to make its lookup fail
            services.AddSingleton(LookupFault);
            services.RemoveAll<IAccountSessionService>();
            services.AddScoped<IAccountSessionService, FaultableAccountSessionService>();
        });
    }

    /// <summary>Runs against the database the app is using, in its own scope.</summary>
    public async Task<T> WithDatabase<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task WithDatabase(Func<AppDbContext, Task> work) =>
        WithDatabase(async db =>
        {
            await work(db);
            return true;
        });

    /// <summary>
    /// A token exactly as the API issued them before token versions existed:
    /// same signing key, issuer, audience and claims, and no version claim.
    /// </summary>
    public static string LegacyToken(Guid userId, string email, string role, TimeSpan? lifetime = null)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, email),
            new Claim(ClaimTypes.Role, role),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret));
        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            expires: DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromDays(3650)),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
