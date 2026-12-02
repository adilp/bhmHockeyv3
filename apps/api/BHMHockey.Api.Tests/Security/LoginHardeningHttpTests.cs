using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BHMHockey.Api.Controllers;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Security;

/// <summary>
/// The real controllers, filters and rate limiter, served over real HTTP on a
/// loopback port, with an in-memory database and a clock the test moves.
///
/// These tests look at what a phone would receive: status codes, the
/// Retry-After header and the JSON body. The fact that matters most is the
/// status code. Every installed version of the app treats a 401 as "your
/// session is dead" and logs the user out, so being told to slow down must be
/// a 429 - and nothing new may answer 401.
/// </summary>
public class LoginHardeningHttpTests
{
    private const string GoodPassword = TestSecurity.GoodPassword;
    private const string Home = "203.0.113.10";
    private const string Elsewhere = "198.51.100.20";

    // ---- the test server -----------------------------------------------------------

    private sealed class TestApi : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public HttpClient Http { get; }
        public FakeClock Clock { get; } = new();

        private TestApi(WebApplication app, FakeClock clock)
        {
            _app = app;
            Clock = clock;
            Http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        }

        public static async Task<TestApi> Start(string environment = "Production", Dictionary<string, string?>? settings = null)
        {
            const string secret = "test-secret-key-that-is-at-least-32-characters-long!";
            var clock = new FakeClock();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();

            var config = new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = secret,
                ["Jwt:Issuer"] = "test-issuer",
                ["Jwt:Audience"] = "test-audience",
                ["Jwt:ExpiryMinutes"] = "60"
            };
            foreach (var pair in settings ?? new()) config[pair.Key] = pair.Value;
            builder.Configuration.AddInMemoryCollection(config);

            var databaseName = Guid.NewGuid().ToString();
            builder.Services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
            builder.Services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddSingleton(Mock.Of<INotificationService>());
            builder.Services.AddSingleton(Mock.Of<IEmailSender>());
            // Ending other sessions is covered by the Pipeline tests, which run the real Program.cs
            builder.Services.AddSingleton(Mock.Of<IAccountSessionService>());
            builder.Services.AddScoped<IAuthService, AuthService>();
            builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();
            builder.Services.AddScoped<IEmailVerificationService, EmailVerificationService>();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidIssuer = "test-issuer",
                        ValidAudience = "test-audience",
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret))
                    };
                });
            builder.Services.AddAuthorization();

            // Exactly the two lines Program.cs uses
            builder.Services.AddLoginSecurity(builder.Configuration);

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseLoginSecurity();
            app.MapControllers();
            app.MapGet("/health", () => "Healthy");

            await app.StartAsync();
            return new TestApi(app, clock);
        }

        public async Task<User> AddUser(string email, string password, string role = "Player", bool ghost = false)
        {
            using var scope = _app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = new User
            {
                Email = email,
                // A low bcrypt cost keeps the suite quick; ghosts have no hash at all
                PasswordHash = ghost ? "" : BCrypt.Net.BCrypt.HashPassword(password, workFactor: 4),
                FirstName = "Test",
                LastName = "Skater",
                Role = role,
                IsGhostPlayer = ghost
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        public async Task<HttpResponseMessage> Post(string path, object body, string? from = Home, string? token = null,
            params (string Name, string Value)[] extraHeaders)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            if (from != null) request.Headers.Add("do-connecting-ip", from);
            if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            foreach (var (name, value) in extraHeaders) request.Headers.TryAddWithoutValidation(name, value);
            return await Http.SendAsync(request);
        }

        public Task<HttpResponseMessage> Login(string email, string password, string? from = Home) =>
            Post("/api/auth/login", new { email, password }, from);

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<string> Message(HttpResponseMessage response) =>
        (await Json(response)).GetProperty("message").GetString()!;

    private static async Task ShouldBeTheSlowDownAnswer(HttpResponseMessage response, int retryAfterSeconds, string message)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "a 401 here would log the user out of the app");
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(retryAfterSeconds));
        (await Message(response)).Should().Be(message);
    }

    private static async Task ShouldBeWrongCredentials(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Message(response)).Should().Be("Invalid email or password");
    }

    // =====================================================================
    // Wrong passwords at login
    // =====================================================================

    [Fact]
    public async Task Login_FourWrongThenRight_Succeeds_AndTheCountStartsAgain()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123"); // a 6-character password from before the new rules

        for (var i = 0; i < 4; i++) await ShouldBeWrongCredentials(await api.Login("skater@example.test", "wrong"));

        var ok = await api.Login("skater@example.test", "abc123");
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(ok)).GetProperty("token").GetString().Should().NotBeNullOrEmpty();

        // The success wiped the four failures: five more wrong tries are answered normally
        for (var i = 0; i < 5; i++) await ShouldBeWrongCredentials(await api.Login("skater@example.test", "wrong"));
    }

    [Fact]
    public async Task Login_AfterFiveWrong_Is429NotA401_EvenForTheRightPassword_UntilTheWaitEnds()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");
        for (var i = 0; i < 5; i++) await ShouldBeWrongCredentials(await api.Login("skater@example.test", "wrong"));

        await ShouldBeTheSlowDownAnswer(await api.Login("skater@example.test", "wrong"), 60, "Too many attempts. Try again in 1 minute.");
        await ShouldBeTheSlowDownAnswer(await api.Login("skater@example.test", "abc123"), 60, "Too many attempts. Try again in 1 minute.");

        api.Clock.Advance(TimeSpan.FromSeconds(30));
        await ShouldBeTheSlowDownAnswer(await api.Login("skater@example.test", "abc123"), 30, "Too many attempts. Try again in 30 seconds.");

        api.Clock.Advance(TimeSpan.FromSeconds(30));
        var ok = await api.Login("skater@example.test", "abc123");
        ok.StatusCode.Should().Be(HttpStatusCode.OK, "the wait ends by itself and the right password then works");
    }

    [Fact]
    public async Task Login_TheWaitGrowsWithFurtherFailures()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");
        for (var i = 0; i < 5; i++) await api.Login("skater@example.test", "wrong");

        api.Clock.Advance(TimeSpan.FromMinutes(1));
        await ShouldBeWrongCredentials(await api.Login("skater@example.test", "wrong")); // one try, wrong again

        await ShouldBeTheSlowDownAnswer(await api.Login("skater@example.test", "abc123"), 120, "Too many attempts. Try again in 2 minutes.");
    }

    [Fact]
    public async Task Login_AnotherAddress_IsNotAffectedBySomeoneElsesFailures()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");
        for (var i = 0; i < 5; i++) await api.Login("skater@example.test", "wrong", from: Elsewhere);
        (await api.Login("skater@example.test", "abc123", from: Elsewhere)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        // The account's owner, at home, is not locked out by a stranger's guessing
        (await api.Login("skater@example.test", "abc123", from: Home)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Login_AnEmailWithNoAccount_GetsTheSameAnswersInTheSameOrderAsARealOne()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");

        async Task<List<string>> SixTries(string email, string from)
        {
            var answers = new List<string>();
            for (var i = 0; i < 6; i++)
            {
                var response = await api.Login(email, "wrong", from);
                answers.Add($"{(int)response.StatusCode} {response.Headers.RetryAfter?.Delta?.TotalSeconds} {await response.Content.ReadAsStringAsync()}");
            }
            return answers;
        }

        var real = await SixTries("skater@example.test", Home);
        var madeUp = await SixTries("nobody-at-all@example.test", Elsewhere);

        madeUp.Should().Equal(real, "throttling must not show who is registered");
        real.Last().Should().StartWith("429 60");
    }

    [Fact]
    public async Task Login_AGhostPlayersEmail_IsTheNormalWrongPasswordAnswer_NotA500()
    {
        await using var api = await TestApi.Start();
        var ghost = await api.AddUser("ghost_0123456789abcdef0123456789abcdef@placeholder.bhmhockey", "", ghost: true);

        await ShouldBeWrongCredentials(await api.Login(ghost.Email, "anything"));
    }

    [Fact]
    public async Task Login_ChangingTheCaseOrSpacingOfTheEmail_DoesNotBuyMoreGuesses()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");

        foreach (var spelling in new[] { "skater@example.test", "SKATER@example.test", "Skater@Example.Test", " skater@example.test", "skater@example.test " })
        {
            (await api.Login(spelling, "wrong")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        (await api.Login("sKaTeR@example.test", "wrong")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Login_TwentyFailuresFromTwentyAddresses_ThenEveryAddressWaits()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");

        for (var i = 1; i <= 20; i++)
        {
            await ShouldBeWrongCredentials(await api.Login("skater@example.test", "wrong", from: $"203.0.113.{i}"));
        }

        await ShouldBeTheSlowDownAnswer(await api.Login("skater@example.test", "abc123", from: "198.51.100.77"), 60, "Too many attempts. Try again in 1 minute.");

        api.Clock.Advance(TimeSpan.FromMinutes(1));
        (await api.Login("skater@example.test", "abc123", from: "198.51.100.77")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // =====================================================================
    // Who is calling
    // =====================================================================

    [Fact]
    public async Task ForgedForwardingHeaders_DoNotGiveACallerAFreshAllowance()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");
        for (var i = 0; i < 5; i++)
        {
            // Each try claims a different origin in the headers a caller controls
            await api.Post("/api/auth/login", new { email = "skater@example.test", password = "wrong" }, Home, null,
                ("X-Forwarded-For", $"10.9.8.{i}"), ("X-Real-IP", $"10.9.8.{i}"), ("Forwarded", $"for=10.9.8.{i}"));
        }

        var sixth = await api.Post("/api/auth/login", new { email = "skater@example.test", password = "wrong" }, Home, null,
            ("X-Forwarded-For", "10.9.8.200"));

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task InProduction_WithTheProxyHeaderMissing_NobodyIsLumpedTogether_ButAccountsAreStillProtected()
    {
        // The situation right after a deploy if the header name were wrong: every
        // request looks like it comes from the proxy. The per-address limits must
        // switch themselves off rather than treat all users as one caller.
        await using var api = await TestApi.Start(settings: new() { ["LoginSecurity:AuthRequestsPerAddress"] = "5" });
        await api.AddUser("skater@example.test", "abc123");

        // 30 different people fail once each: far past the per-address request cap of 5, and nobody is refused
        for (var i = 0; i < 30; i++)
        {
            await ShouldBeWrongCredentials(await api.Login($"player{i}@example.test", "wrong", from: null));
        }

        // One account is still only guessable 20 times before a wait
        for (var i = 0; i < 20; i++)
        {
            await ShouldBeWrongCredentials(await api.Login("skater@example.test", "wrong", from: null));
        }
        (await api.Login("skater@example.test", "abc123", from: null)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    // =====================================================================
    // The per-address cap on sign-in requests
    // =====================================================================

    [Fact]
    public async Task SignInEndpoints_ShareOneAllowancePerAddress_AndRefuseWith429()
    {
        await using var api = await TestApi.Start(settings: new() { ["LoginSecurity:AuthRequestsPerAddress"] = "5" });

        var first = new[]
        {
            await api.Login("a@example.test", "wrong"),
            await api.Post("/api/auth/register", new { email = "bad", password = "x", firstName = "A", lastName = "B" }),
            await api.Post("/api/auth/forgot-password", new { email = "a@example.test" }),
            await api.Post("/api/auth/password-reset/request", new { email = "a@example.test" }),
            await api.Post("/api/auth/password-reset/confirm", new { newPassword = "short", token = "t" })
        };
        first.Select(r => (int)r.StatusCode).Should().Equal(401, 400, 200, 200, 400);

        foreach (var path in new[] { "/api/auth/login", "/api/auth/register", "/api/auth/forgot-password", "/api/auth/password-reset/request", "/api/auth/password-reset/confirm" })
        {
            var refused = await api.Post(path, new { email = "a@example.test", password = "wrong", firstName = "A", lastName = "B", newPassword = "short" });

            refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, path);
            refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds.Should().BeInRange(1, 60);
            (await Message(refused)).Should().Be(LoginSecurityExtensions.TooManyRequestsMessage);
        }

        // Another address has its own allowance
        (await api.Login("a@example.test", "wrong", from: Elsewhere)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task EverythingElse_IsNotLimited()
    {
        await using var api = await TestApi.Start(settings: new() { ["LoginSecurity:AuthRequestsPerAddress"] = "5" });
        var user = await api.AddUser("skater@example.test", "abc123");
        var token = (await Json(await api.Login("skater@example.test", "abc123"))).GetProperty("token").GetString();

        for (var i = 0; i < 40; i++)
        {
            var health = new HttpRequestMessage(HttpMethod.Get, "/health");
            health.Headers.Add("do-connecting-ip", Home);
            (await api.Http.SendAsync(health)).StatusCode.Should().Be(HttpStatusCode.OK);

            // An authenticated endpoint on the same controller that is not a sign-in endpoint
            var stats = new HttpRequestMessage(HttpMethod.Get, "/api/auth/admin/stats");
            stats.Headers.Add("do-connecting-ip", Home);
            stats.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            (await api.Http.SendAsync(stats)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "signed in, not an admin - and not rate limited");
        }

        user.Should().NotBeNull();
    }

    [Fact]
    public async Task TheDefaultAllowance_IsSixtyRequestsAMinutePerAddress()
    {
        await using var api = await TestApi.Start();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 61; i++)
        {
            // Cheap requests: an empty email is refused before any password work
            statuses.Add((await api.Post("/api/auth/forgot-password", new { email = " " })).StatusCode);
        }

        statuses.Take(60).Should().OnlyContain(s => s == HttpStatusCode.BadRequest);
        statuses.Last().Should().Be(HttpStatusCode.TooManyRequests);
    }

    // =====================================================================
    // Sign-up rules, as the app receives them
    // =====================================================================

    [Theory]
    [InlineData("seven77", "Password must be at least 8 characters.")]
    [InlineData("Password1!", "That password is too common and easy to guess. Please choose a different one.")]
    public async Task Register_ARejectedPassword_Is400WithAMessageTheOldAppWillShow(string password, string message)
    {
        await using var api = await TestApi.Start();

        var response = await api.Post("/api/auth/register",
            new { email = "rookie@example.test", password, firstName = "New", lastName = "Player" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be(message);
    }

    [Fact]
    public async Task Register_AGoodPassword_Is200_AndThenLogsIn()
    {
        await using var api = await TestApi.Start();

        var response = await api.Post("/api/auth/register",
            new { email = "rookie@example.test", password = GoodPassword, firstName = "New", lastName = "Player" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await api.Login("rookie@example.test", GoodPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // =====================================================================
    // Temporary passwords and the "must change password" flag, end to end
    // =====================================================================

    [Fact]
    public async Task TemporaryPassword_FlagAppearsOnLogin_ClearsOnChange_AndExpiryRefusesLogin()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("admin@example.test", "abc123", role: "Admin");
        var player = await api.AddUser("skater@example.test", "abc123");
        var adminToken = (await Json(await api.Login("admin@example.test", "abc123"))).GetProperty("token").GetString();

        // Before: the flag is present and false
        var before = await Json(await api.Login("skater@example.test", "abc123"));
        before.GetProperty("user").GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();

        // An admin resets the password
        var reset = await api.Post($"/api/auth/admin/reset-password/{player.Id}", new { }, token: adminToken);
        reset.StatusCode.Should().Be(HttpStatusCode.OK);
        var temporary = (await Json(reset)).GetProperty("temporaryPassword").GetString()!;
        temporary.Should().MatchRegex("^[a-z2-9]{4}-[a-z2-9]{4}-[a-z2-9]{4}$");
        (await api.Login("skater@example.test", "abc123")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the old password is gone");

        // The user logs in with it: flag true
        var login = await Json(await api.Login("skater@example.test", temporary));
        login.GetProperty("user").GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();
        var token = login.GetProperty("token").GetString();

        // A new password that breaks the rules is a 400 with the reason, and the flag stays
        var weak = await api.Post("/api/auth/change-password", new { currentPassword = temporary, newPassword = "seven77" }, token: token);
        weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(weak)).Should().Be("Password must be at least 8 characters.");

        // A good one is accepted and clears the flag
        var changed = await api.Post("/api/auth/change-password", new { currentPassword = temporary, newPassword = GoodPassword }, token: token);
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await Json(await api.Login("skater@example.test", GoodPassword));
        after.GetProperty("user").GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();

        // A second reset, left unused for 72 hours, can no longer log in
        var second = (await Json(await api.Post($"/api/auth/admin/reset-password/{player.Id}", new { }, token: adminToken)))
            .GetProperty("temporaryPassword").GetString()!;
        api.Clock.Advance(TimeSpan.FromHours(72));
        var expired = await api.Login("skater@example.test", second);
        expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a refused login is the one place the app expects a 401");
        (await Message(expired)).Should().Be(TemporaryPassword.ExpiredMessage);
    }

    [Fact]
    public async Task LoginResponse_KeepsEveryFieldTheInstalledAppReads()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");

        var body = await Json(await api.Login("skater@example.test", "abc123"));

        body.EnumerateObject().Select(p => p.Name).Should().Equal("token", "refreshToken", "user");
        body.GetProperty("user").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "id", "email", "firstName", "lastName", "phoneNumber", "positions", "venmoHandle", "role", "createdAt",
            "badges", "totalBadgeCount", "isGhostPlayer", "dLeagueTeam", "mustChangePassword", "emailVerified");
    }

    // =====================================================================
    // Change password
    // =====================================================================

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_Is400_ThenAfterFive429_Never401_AndTheSessionSurvives()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");
        var token = (await Json(await api.Login("skater@example.test", "abc123"))).GetProperty("token").GetString();

        for (var i = 0; i < 5; i++)
        {
            var wrong = await api.Post("/api/auth/change-password", new { currentPassword = "nope", newPassword = GoodPassword }, token: token);
            wrong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Message(wrong)).Should().Be("Current password is incorrect");
        }

        var refused = await api.Post("/api/auth/change-password", new { currentPassword = "abc123", newPassword = GoodPassword }, token: token);
        await ShouldBeTheSlowDownAnswer(refused, 60, "Too many attempts. Try again in 1 minute.");

        // Still signed in: the same token is accepted (403 = "known user, not an admin"; a dead session would be 401)
        var stats = new HttpRequestMessage(HttpMethod.Get, "/api/auth/admin/stats");
        stats.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await api.Http.SendAsync(stats)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // And logging in is unaffected by the change-password wait
        (await api.Login("skater@example.test", "abc123")).StatusCode.Should().Be(HttpStatusCode.OK);

        api.Clock.Advance(TimeSpan.FromMinutes(1));
        var ok = await api.Post("/api/auth/change-password", new { currentPassword = "abc123", newPassword = GoodPassword }, token: token);
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ChangePassword_ASevenCharacterNewPassword_Is400WithTheReason()
    {
        await using var api = await TestApi.Start();
        await api.AddUser("skater@example.test", "abc123");
        var token = (await Json(await api.Login("skater@example.test", "abc123"))).GetProperty("token").GetString();

        var response = await api.Post("/api/auth/change-password", new { currentPassword = "abc123", newPassword = "seven77" }, token: token);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("Password must be at least 8 characters.");
    }

    // =====================================================================
    // Development
    // =====================================================================

    [Fact]
    public async Task InDevelopment_WithNoProxy_LimitsStillWorkAgainstTheLoopbackAddress()
    {
        await using var api = await TestApi.Start("Development");
        await api.AddUser("skater@example.test", "abc123");

        for (var i = 0; i < 5; i++) await ShouldBeWrongCredentials(await api.Login("skater@example.test", "wrong", from: null));

        (await api.Login("skater@example.test", "abc123", from: null)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }
}
