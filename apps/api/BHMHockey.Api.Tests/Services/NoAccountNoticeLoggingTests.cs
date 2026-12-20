using BHMHockey.Api.Data;
using BHMHockey.Api.Services;
using BHMHockey.Api.Tests.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Services;

/// <summary>
/// What the server writes to its log when a reset is asked for an address with
/// no account. These are addresses of people who may never have used the app,
/// so none of it may name them - not even when the mail server's own error
/// message does.
/// </summary>
public class NoAccountNoticeLoggingTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly RecordingLogger _log = new();
    private readonly FailingEmailSender _email = new();
    private readonly PasswordResetService _sut;

    public NoAccountNoticeLoggingTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        _sut = new PasswordResetService(
            _context, _email, TestSecurity.NoSettings(), Mock.Of<IAccountSessionService>(), _log, TestSecurity.NewThrottle(),
            TestSecurity.NewNoticeLimiter(settings: new() { ["PasswordReset:MaxNoAccountNoticesPerHour"] = "2" }));
    }

    public void Dispose() => _context.Dispose();

    private sealed class RecordingLogger : ILogger<PasswordResetService>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            // The exception too: a logger prints it in full
            Lines.Add((logLevel, formatter(state, exception) + " " + exception));
    }

    /// <summary>Fails the way a mail server does: quoting the address it would not accept.</summary>
    private sealed class FailingEmailSender : IEmailSender
    {
        public bool Fail { get; set; }
        public int Sent { get; private set; }

        public Task SendAsync(string toAddress, string subject, string textBody, string htmlBody, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new InvalidOperationException($"550 5.1.1 <{toAddress}>: Recipient address rejected");
            Sent++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task NoPath_WritesTheAddressToTheLog()
    {
        var typed = new[]
        {
            "casey.winger@example.test",                      // sent
            "casey.winger@example.test",                      // held back: already sent today
            "jordan.blueliner@example.test",                  // sent
            "riley.netminder@example.test",                   // held back: hourly cap (2 here)
            "ghost_feedface@placeholder.bhmhockey",           // guest placeholder
            "sam.centre at example.test",                     // not an email address
        };
        foreach (var address in typed)
        {
            await _sut.RequestResetAsync(address);
        }
        _email.Sent.Should().Be(2);

        var lines = _log.Lines.Select(l => l.Text).ToList();
        lines.Should().HaveCount(typed.Length, "every outcome is logged");
        foreach (var fragment in new[] { "casey", "winger", "jordan", "blueliner", "riley", "netminder", "feedface", "sam.centre", "example.test", "@" })
        {
            lines.Should().NotContain(l => l.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        }

        _log.Lines.Should().Contain(l => l.Level == LogLevel.Information && l.Text.Contains("notice sent"));
        _log.Lines.Should().Contain(l => l.Level == LogLevel.Information && l.Text.Contains("already sent one in the last 24 hours"));
        _log.Lines.Should().Contain(l => l.Level == LogLevel.Warning && l.Text.Contains("limit of 2 an hour"));
    }

    [Fact]
    public async Task AFailedSend_IsLoggedAsAnError_WithoutTheMailServersWords()
    {
        _email.Fail = true;

        await _sut.RequestResetAsync("casey.winger@example.test");

        var line = _log.Lines.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Error);
        line.Text.Should().Contain("could not be sent").And.Contain(nameof(InvalidOperationException));
        line.Text.Should().NotContain("casey").And.NotContain("@").And.NotContain("Recipient");
    }
}
