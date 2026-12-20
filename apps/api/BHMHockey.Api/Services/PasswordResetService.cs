using System.Net;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

/// <summary>
/// Self-service password reset by email.
///
/// Each request mails a link (for tapping) and a 6-digit code (for typing, and
/// for email clients that mangle links). Either one resets the password, once.
/// Only hashes are stored; a request expires after PasswordReset:ExpiryMinutes;
/// a newer request invalidates older ones so only the latest email works.
///
/// A request for an address nobody has an account with is answered exactly the
/// same way, and that address is emailed a short note saying there is no
/// account (see <see cref="SendNoAccountNoticeAsync"/>). Only whoever reads the
/// mailbox learns anything, so the form still gives nothing away.
/// </summary>
public class PasswordResetService : IPasswordResetService
{
    public const string InvalidMessage = "This reset link or code is invalid or has expired. Please request a new one.";

    public const string NoAccountNoticeSubject = "No BHM Hockey account uses this email address";

    // Guest players are stored with made-up addresses at this domain
    // (EventService creates them); nothing is ever sent there
    private const string GuestPlaceholderDomain = "placeholder.bhmhockey";

    // An email address gets a few tries in a window, then goes quiet - enough for
    // "I didn't get it, send again", not enough to flood someone's inbox
    private const int MaxRequestsPerWindow = 3;
    private static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(15);

    // A million possible codes; five guesses per request makes guessing hopeless
    private const int MaxCodeAttempts = 5;

    private readonly AppDbContext _context;
    private readonly IEmailSender _emailSender;
    private readonly IConfiguration _configuration;
    private readonly IAccountSessionService _sessions;
    private readonly ILogger<PasswordResetService> _logger;
    private readonly ILoginThrottle _loginThrottle;
    private readonly INoAccountNoticeLimiter _noAccountNotices;

    public PasswordResetService(
        AppDbContext context,
        IEmailSender emailSender,
        IConfiguration configuration,
        IAccountSessionService sessions,
        ILogger<PasswordResetService> logger,
        ILoginThrottle loginThrottle,
        INoAccountNoticeLimiter noAccountNotices)
    {
        _context = context;
        _emailSender = emailSender;
        _configuration = configuration;
        _sessions = sessions;
        _logger = logger;
        _loginThrottle = loginThrottle;
        _noAccountNotices = noAccountNotices;
    }

    private int ExpiryMinutes =>
        int.TryParse(_configuration["PasswordReset:ExpiryMinutes"], out var minutes) && minutes > 0 ? minutes : 30;

    private string LinkBaseUrl =>
        string.IsNullOrWhiteSpace(_configuration["PasswordReset:LinkBaseUrl"])
            ? "https://bhmhockey.com/reset"
            : _configuration["PasswordReset:LinkBaseUrl"]!;

    public async Task RequestResetAsync(string email)
    {
        var typed = (email ?? string.Empty).Trim();
        var normalized = typed.ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return;
        }

        var user = await _context.Users.FirstOrDefaultAsync(u =>
            u.Email.ToLower() == normalized && u.IsActive && !u.IsGhostPlayer);
        if (user == null)
        {
            // Nobody to reset. A deleted account lands here too: it is not
            // restored and gets no link - it reads as "no account", and signing
            // up again is what sends its owner the restore email.
            //
            // The one exception is a restore already under way: sign-up sent the
            // restore email, and the app's "Send a new email" on that screen
            // comes through here. That person gets the restore email again, not
            // a note saying the account they are bringing back does not exist.
            var beingRestored = await FindAccountBeingRestoredAsync(normalized);
            if (beingRestored != null)
            {
                await IssueAsync(beingRestored, restoresAccount: true);
                return;
            }

            await SendNoAccountNoticeAsync(typed, normalized);
            return;
        }

        await IssueAsync(user, restoresAccount: false);
    }

    /// <summary>
    /// The deleted account with this address, but only while a restore email
    /// sent by sign-up is still usable. Forgot Password alone never starts one.
    /// </summary>
    private async Task<User?> FindAccountBeingRestoredAsync(string normalized)
    {
        var now = DateTime.UtcNow;
        return await _context.PasswordResetTokens
            .Where(t => t.RestoresAccount && t.UsedAt == null && t.InvalidatedAt == null && t.ExpiresAt > now
                && t.User.Email.ToLower() == normalized && !t.User.IsActive && !t.User.IsGhostPlayer)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => t.User)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Tells the address itself that no account uses it, so the person waiting
    /// for a reset email that will never come finds out why. The caller answers
    /// the same whatever happens in here.
    ///
    /// Anyone can type anyone's address, so this is held back hard: never to
    /// something that is not an email address, never to a guest player's
    /// placeholder, once per address per day and a small number per hour in all
    /// (<see cref="NoAccountNoticeLimiter"/>). No address is written to the log.
    /// </summary>
    private async Task SendNoAccountNoticeAsync(string typed, string normalized)
    {
        if (typed.Length > SignUpValidator.MaxEmailLength || !SignUpValidator.IsValidEmail(typed))
        {
            _logger.LogInformation("Password reset requested for something that is not an email address; nothing sent");
            return;
        }

        var domain = normalized[(normalized.LastIndexOf('@') + 1)..];
        if (domain == GuestPlaceholderDomain
            || domain.EndsWith("." + GuestPlaceholderDomain, StringComparison.Ordinal)
            || await _context.Users.AnyAsync(u => u.Email.ToLower() == normalized && u.IsGhostPlayer))
        {
            _logger.LogInformation("Password reset requested for a guest player's placeholder address; nothing sent");
            return;
        }

        switch (_noAccountNotices.Begin(normalized))
        {
            case NoAccountNoticeDecision.Send:
                break;
            case NoAccountNoticeDecision.AlreadySentToAddress:
                _logger.LogInformation(
                    "No-account notice held back: this address was already sent one in the last {Hours} hours",
                    _noAccountNotices.IntervalPerAddress.TotalHours);
                return;
            case NoAccountNoticeDecision.HourlyCapReached:
                _logger.LogWarning(
                    "No-account notice held back: the limit of {MaxPerHour} an hour across all addresses is used up",
                    _noAccountNotices.MaxPerHour);
                return;
            case NoAccountNoticeDecision.TooManyAddresses:
                _logger.LogWarning(
                    "No-account notice held back: already remembering {Max} addresses",
                    NoAccountNoticeLimiter.MaxTrackedAddresses);
                return;
            default:
                _logger.LogInformation(
                    "No-account notice not sent: switched off (PasswordReset:MaxNoAccountNoticesPerHour is zero)");
                return;
        }

        var (subject, text, html) = BuildNoAccountEmail();
        try
        {
            await _emailSender.SendAsync(typed, subject, text, html);
            _logger.LogInformation("No-account notice sent for a password reset request");
        }
        catch (Exception ex)
        {
            // The caller still answers as always. Only the kind of failure is
            // logged: a mail server's error text can quote the address it refused.
            _noAccountNotices.SendFailed(normalized);
            _logger.LogError("No-account notice could not be sent ({ErrorType})", ex.GetType().Name);
        }
    }

    public async Task RequestAccountRestoreAsync(User deletedAccount)
    {
        if (deletedAccount.IsActive || deletedAccount.IsGhostPlayer)
        {
            return;
        }

        await IssueAsync(deletedAccount, restoresAccount: true);
    }

    private async Task IssueAsync(User user, bool restoresAccount)
    {
        var now = DateTime.UtcNow;
        var windowStart = now - RequestWindow;
        var recentRequests = await _context.PasswordResetTokens
            .CountAsync(t => t.UserId == user.Id && t.CreatedAt > windowStart);
        if (recentRequests >= MaxRequestsPerWindow)
        {
            _logger.LogWarning("Password reset rate limit reached for user {UserId}", user.Id);
            return;
        }

        // Only the newest email should work - an older link sitting in an inbox
        // is one more thing that can leak
        var outstanding = await _context.PasswordResetTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null && t.InvalidatedAt == null)
            .ToListAsync();
        foreach (var previous in outstanding)
        {
            previous.InvalidatedAt = now;
        }

        var token = OneTimeCodes.NewLinkToken();
        var code = OneTimeCodes.NewCode();
        var reset = new PasswordResetToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = Sha256(token),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(ExpiryMinutes),
            RestoresAccount = restoresAccount
        };
        reset.CodeHash = HashCode(reset.Id, code);

        _context.PasswordResetTokens.Add(reset);
        await _context.SaveChangesAsync();

        var link = $"{LinkBaseUrl}?token={Uri.EscapeDataString(token)}";
        var (subject, text, html) = restoresAccount
            ? BuildRestoreEmail(user.FirstName, link, code, ExpiryMinutes)
            : BuildEmail(user.FirstName, link, code, ExpiryMinutes);

        try
        {
            await _emailSender.SendAsync(user.Email, subject, text, html);
            _logger.LogInformation(
                "{Kind} email sent to user {UserId}", restoresAccount ? "Account restore" : "Password reset", user.Id);
        }
        catch (Exception ex)
        {
            // Still answer the caller the same way - a failure here must not
            // become a signal that the address has an account
            _logger.LogError(ex, "Password reset email failed for user {UserId}", user.Id);
        }
    }

    public async Task ConfirmResetAsync(ConfirmPasswordResetRequest request)
    {
        // The rules that need no account (length, common passwords) come first, so
        // a password that can never be accepted does not use up a code attempt
        PasswordPolicy.EnsureAcceptable(request.NewPassword);

        var now = DateTime.UtcNow;
        PasswordResetToken? reset;
        var tookCodeAttempt = false;

        if (!string.IsNullOrWhiteSpace(request.Token))
        {
            var tokenHash = Sha256(request.Token.Trim());
            reset = await _context.PasswordResetTokens
                .Include(t => t.User)
                .FirstOrDefaultAsync(t => t.TokenHash == tokenHash);

            if (reset == null || !IsLive(reset, now))
            {
                throw new InvalidOperationException(InvalidMessage);
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.Email) && !string.IsNullOrWhiteSpace(request.Code))
        {
            var normalized = request.Email.Trim().ToLowerInvariant();
            reset = await _context.PasswordResetTokens
                .Include(t => t.User)
                .Where(t => t.User.Email.ToLower() == normalized
                    && t.UsedAt == null && t.InvalidatedAt == null && t.ExpiresAt > now)
                .OrderByDescending(t => t.CreatedAt)
                .FirstOrDefaultAsync();

            if (reset == null)
            {
                throw new InvalidOperationException(InvalidMessage);
            }

            // Every guess first takes one of the request's attempts, in a single
            // conditional UPDATE whose affected-row count is the answer. Requests sent
            // in parallel therefore cannot all read "attempts remaining" and each get a
            // guess: the database hands out at most MaxCodeAttempts, and a guess that
            // did not get one is refused before its code is even looked at.
            if (!await TryClaimCodeAttemptAsync(reset, now))
            {
                _logger.LogWarning(
                    "Password reset code refused for user {UserId}: no attempts left on this request",
                    reset.UserId);
                throw new InvalidOperationException(InvalidMessage);
            }
            tookCodeAttempt = true;

            if (!CodeMatches(reset, request.Code.Trim()))
            {
                var attempts = await CloseCodeIfExhaustedAsync(reset, now);

                _logger.LogWarning(
                    "Wrong password reset code for user {UserId} (attempt {Attempt} of {Max})",
                    reset.UserId, attempts, MaxCodeAttempts);
                throw new InvalidOperationException(InvalidMessage);
            }
        }
        else
        {
            throw new InvalidOperationException("Provide the token from the reset link, or your email and the 6-digit code");
        }

        var user = reset.User;
        // A deleted account comes back only through the email sent when someone
        // signed up with its address (RestoresAccount) - never through an
        // ordinary "forgot password"
        var restoring = !user.IsActive && reset.RestoresAccount;
        if ((!user.IsActive && !restoring) || user.IsGhostPlayer)
        {
            throw new InvalidOperationException(InvalidMessage);
        }

        // Now the rules that depend on whose account it is (their name, their
        // email). The link or code is not used up, so they can pick again.
        var personalProblem = PasswordPolicy.Check(request.NewPassword, PasswordContext.For(user));
        if (personalProblem != null)
        {
            // The code was right, so this was not a guess: hand its attempt back,
            // or five refused passwords would close a request whose code is known
            if (tookCodeAttempt)
            {
                await ReturnCodeAttemptAsync(reset);
            }
            throw new InvalidOperationException(personalProblem);
        }

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        if (restoring)
        {
            user.IsActive = true;
            _logger.LogInformation("Deleted account {UserId} was restored by email", user.Id);
        }
        // Whoever completes this received the email, so the address is theirs
        user.EmailVerifiedAt ??= now;
        // A reset means the old password may be in someone else's hands: end
        // every token issued so far, on every device
        user.TokenVersion++;
        user.UpdatedAt = now;
        TemporaryPassword.Clear(user);
        // Every device was just signed out, so none should keep being notified
        await DevicePushTokens.RemoveAllAsync(_context, user, now);
        reset.UsedAt = now;

        var others = await _context.PasswordResetTokens
            .Where(t => t.UserId == user.Id && t.Id != reset.Id && t.UsedAt == null && t.InvalidatedAt == null)
            .ToListAsync();
        foreach (var other in others)
        {
            other.InvalidatedAt = now;
        }

        await _context.SaveChangesAsync();
        _sessions.Evict(user.Id);
        // Failed logins against the old password should not delay the new one
        _loginThrottle.ForgetLoginFailures(user.Email);
        _logger.LogInformation("Password reset completed for user {UserId}", user.Id);
    }

    /// <summary>
    /// Takes one code attempt for this request, atomically. On PostgreSQL this is one
    /// statement - UPDATE ... SET FailedAttempts = FailedAttempts + 1 WHERE the row is
    /// still live AND FailedAttempts is under the limit - so the count and the check
    /// cannot be separated by another request: the row lock serializes the guesses and
    /// exactly MaxCodeAttempts of them ever see one row affected. Returns false when no
    /// attempt was left (or the request stopped being live in the meantime).
    ///
    /// The EF in-memory provider (unit tests) has no ExecuteUpdate; there the same rule
    /// is applied to the stored row as it is NOW, not as it was read earlier. Virtual
    /// so a test can stand in for "other requests got there first".
    /// </summary>
    protected virtual async Task<bool> TryClaimCodeAttemptAsync(PasswordResetToken reset, DateTime now)
    {
        if (_context.Database.IsRelational())
        {
            var claimed = await _context.PasswordResetTokens
                .Where(t => t.Id == reset.Id
                    && t.UsedAt == null && t.InvalidatedAt == null && t.ExpiresAt > now
                    && t.FailedAttempts < MaxCodeAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.FailedAttempts, t => t.FailedAttempts + 1));
            return claimed == 1;
        }

        var stored = await _context.PasswordResetTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == reset.Id);
        if (stored == null || !IsLive(stored, now))
        {
            return false;
        }
        reset.FailedAttempts = stored.FailedAttempts + 1;
        await _context.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Gives back the attempt a correct code took, when the reset then stopped for a
    /// reason that has nothing to do with the code. Only reachable with the right
    /// code, so it cannot be used to buy extra guesses.
    /// </summary>
    private async Task ReturnCodeAttemptAsync(PasswordResetToken reset)
    {
        if (_context.Database.IsRelational())
        {
            await _context.PasswordResetTokens
                .Where(t => t.Id == reset.Id && t.UsedAt == null && t.FailedAttempts > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.FailedAttempts, t => t.FailedAttempts - 1));
            return;
        }

        if (reset.FailedAttempts > 0)
        {
            reset.FailedAttempts--;
            await _context.SaveChangesAsync();
        }
    }

    /// <summary>
    /// After a wrong guess: once the attempts are used up the request is closed for
    /// good (InvalidatedAt), as before. Also conditional, so it is safe to run from
    /// several requests at once. Returns the attempts used so far, for the log.
    /// </summary>
    private async Task<int> CloseCodeIfExhaustedAsync(PasswordResetToken reset, DateTime now)
    {
        if (_context.Database.IsRelational())
        {
            await _context.PasswordResetTokens
                .Where(t => t.Id == reset.Id && t.InvalidatedAt == null && t.FailedAttempts >= MaxCodeAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.InvalidatedAt, (DateTime?)now));
            return await _context.PasswordResetTokens.AsNoTracking()
                .Where(t => t.Id == reset.Id).Select(t => t.FailedAttempts).FirstOrDefaultAsync();
        }

        if (reset.FailedAttempts >= MaxCodeAttempts && reset.InvalidatedAt == null)
        {
            reset.InvalidatedAt = now;
            await _context.SaveChangesAsync();
        }
        return reset.FailedAttempts;
    }

    private static bool IsLive(PasswordResetToken reset, DateTime now) =>
        reset.UsedAt == null && reset.InvalidatedAt == null && reset.ExpiresAt > now
        && reset.FailedAttempts < MaxCodeAttempts;

    private static bool CodeMatches(PasswordResetToken reset, string code) =>
        OneTimeCodes.CodeMatches(reset.Id, code, reset.CodeHash);

    private static string HashCode(Guid resetId, string code) => OneTimeCodes.HashCode(resetId, code);

    private static string Sha256(string value) => OneTimeCodes.Sha256(value);

    private static (string Subject, string Text, string Html) BuildRestoreEmail(
        string firstName, string link, string code, int expiryMinutes)
    {
        var name = string.IsNullOrWhiteSpace(firstName) ? "there" : firstName.Trim();
        const string subject = "Bring back your BHM Hockey account";

        var text =
            $"Hi {name},\n\n" +
            "Someone just tried to sign up for BHM Hockey with this email address. " +
            "It belongs to an account that was deleted, and you can bring that account back - " +
            "with its game history, badges and organizations - by choosing a new password.\n\n" +
            $"Tap this link on your phone to choose a new password:\n{link}\n\n" +
            $"Or in the app, choose Forgot Password and enter this code: {code}\n\n" +
            $"The link and code work once and expire in {expiryMinutes} minutes.\n\n" +
            "If this wasn't you, you can ignore this email - the account stays deleted.\n\n" +
            "- BHM Hockey";

        var safeName = WebUtility.HtmlEncode(name);
        var safeLink = WebUtility.HtmlEncode(link);
        var html =
            "<!doctype html><html><body style=\"font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:#1f2328;line-height:1.5;\">" +
            $"<p>Hi {safeName},</p>" +
            "<p>Someone just tried to sign up for BHM Hockey with this email address. It belongs to an account that was deleted, " +
            "and you can bring that account back - with its game history, badges and organizations - by choosing a new password.</p>" +
            $"<p><a href=\"{safeLink}\" style=\"display:inline-block;background:#00D9C0;color:#0D1117;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:600;\">Bring back my account</a></p>" +
            "<p>Or in the app, choose Forgot Password and enter this code:</p>" +
            $"<p style=\"font-size:28px;font-weight:700;letter-spacing:6px;font-family:Menlo,Consolas,monospace;\">{code}</p>" +
            $"<p style=\"color:#59636e;\">The link and code work once and expire in {expiryMinutes} minutes. " +
            "If this wasn't you, you can ignore this email - the account stays deleted.</p>" +
            "<p>- BHM Hockey</p></body></html>";

        return (subject, text, html);
    }

    /// <summary>
    /// For an address with no account. Deliberately carries no link, no code and
    /// nothing about anyone: it can reach a stranger whose address was mistyped.
    /// </summary>
    private static (string Subject, string Text, string Html) BuildNoAccountEmail()
    {
        const string text =
            "Hi,\n\n" +
            "Someone asked to reset the BHM Hockey password for this email address, " +
            "but no BHM Hockey account uses it. So there is no password to reset, and no reset email is coming.\n\n" +
            "If that was you:\n" +
            "- You may have signed up with a different email address. Try Forgot Password again with that one.\n" +
            "- Or create an account: open the app and tap Sign Up.\n\n" +
            "If it wasn't you, you can ignore this email - nothing has changed.\n\n" +
            "- BHM Hockey";

        const string html =
            "<!doctype html><html><body style=\"font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:#1f2328;line-height:1.5;\">" +
            "<p>Hi,</p>" +
            "<p>Someone asked to reset the BHM Hockey password for this email address, " +
            "but no BHM Hockey account uses it. So there is no password to reset, and no reset email is coming.</p>" +
            "<p>If that was you:</p>" +
            "<ul>" +
            "<li>You may have signed up with a different email address. Try Forgot Password again with that one.</li>" +
            "<li>Or create an account: open the app and tap Sign Up.</li>" +
            "</ul>" +
            "<p style=\"color:#59636e;\">If it wasn't you, you can ignore this email - nothing has changed.</p>" +
            "<p>- BHM Hockey</p></body></html>";

        return (NoAccountNoticeSubject, text, html);
    }

    private static (string Subject, string Text, string Html) BuildEmail(
        string firstName, string link, string code, int expiryMinutes)
    {
        var name = string.IsNullOrWhiteSpace(firstName) ? "there" : firstName.Trim();
        const string subject = "Reset your BHM Hockey password";

        var text =
            $"Hi {name},\n\n" +
            "We received a request to reset your BHM Hockey password.\n\n" +
            $"Tap this link on your phone to choose a new password:\n{link}\n\n" +
            $"Or enter this code in the app: {code}\n\n" +
            $"The link and code work once and expire in {expiryMinutes} minutes.\n\n" +
            "If you didn't ask for this, you can ignore this email - your password won't change.\n\n" +
            "- BHM Hockey";

        var safeName = WebUtility.HtmlEncode(name);
        var safeLink = WebUtility.HtmlEncode(link);
        var html =
            "<!doctype html><html><body style=\"font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:#1f2328;line-height:1.5;\">" +
            $"<p>Hi {safeName},</p>" +
            "<p>We received a request to reset your BHM Hockey password.</p>" +
            $"<p><a href=\"{safeLink}\" style=\"display:inline-block;background:#00D9C0;color:#0D1117;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:600;\">Reset password</a></p>" +
            "<p>Or enter this code in the app:</p>" +
            $"<p style=\"font-size:28px;font-weight:700;letter-spacing:6px;font-family:Menlo,Consolas,monospace;\">{code}</p>" +
            $"<p style=\"color:#59636e;\">The link and code work once and expire in {expiryMinutes} minutes. " +
            "If you didn't ask for this, you can ignore this email - your password won't change.</p>" +
            "<p>- BHM Hockey</p></body></html>";

        return (subject, text, html);
    }
}
