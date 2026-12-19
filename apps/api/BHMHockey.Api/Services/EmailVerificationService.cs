using System.Net;
using BHMHockey.Api.Data;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace BHMHockey.Api.Services;

public interface IEmailVerificationService
{
    /// <summary>Whether new accounts have to confirm their email (EmailVerification:Required).</summary>
    bool IsRequired { get; }

    /// <summary>Confirmed, or confirmation is not being asked for.</summary>
    bool IsVerified(User user);

    /// <summary>
    /// Emails a confirmation link and code. Never throws for a failed or
    /// rate-limited send: the account exists either way and the app offers
    /// "send a new email". Returns whether an email went out.
    /// </summary>
    Task<bool> SendAsync(User user);

    /// <summary>The app's "send a new email".</summary>
    /// <exception cref="InvalidOperationException">Asked too often, or the email could not be sent</exception>
    Task ResendAsync(Guid userId);

    /// <summary>Confirms with the 6-digit code, for the signed-in account.</summary>
    /// <exception cref="InvalidOperationException">The code is wrong, used or expired</exception>
    Task ConfirmCodeAsync(Guid userId, string code);

    /// <summary>Whether a link token could still confirm an address. Changes nothing.</summary>
    Task<bool> IsLinkLiveAsync(string? token);

    /// <summary>Confirms with the token from the emailed link. False when it is invalid, used or expired.</summary>
    Task<bool> ConfirmLinkAsync(string? token);

    /// <summary>
    /// An admin vouches for the address on one account, named by its exact
    /// email address, when the email never reached the person. The caller has
    /// already been checked to be an admin; this never confirms the admin's
    /// own account.
    /// </summary>
    Task<AdminEmailConfirmation> ConfirmByAdminAsync(string? email, Guid adminUserId);
}

public enum AdminEmailConfirmationOutcome
{
    Confirmed,
    AlreadyConfirmed,
    NotFound,
    AccountDeleted,
    OwnAccount
}

/// <param name="ConfirmationEmailsAttempted">Confirmation emails the server tried to send to this account, ever.</param>
public record AdminEmailConfirmation(
    AdminEmailConfirmationOutcome Outcome,
    DateTime? AccountCreatedAt = null,
    int ConfirmationEmailsAttempted = 0,
    DateTime? LastConfirmationEmailAt = null);

/// <summary>
/// Proof that the email address on an account belongs to the person using it.
///
/// Signing up emails a link (for tapping) and a 6-digit code (for typing into
/// the app). Either one confirms the address, once. Only hashes are stored; a
/// newer email invalidates older ones; a code allows a handful of guesses.
/// A completed email password reset proves the same thing and also counts
/// (PasswordResetService).
/// </summary>
public class EmailVerificationService : IEmailVerificationService
{
    public const string InvalidMessage =
        "That code is not right or has expired. Check the newest email, or ask for a new one.";
    public const string TooManyEmailsMessage =
        "We've already sent a few emails. Check your inbox and spam folder, or try again in 15 minutes.";
    public const string SendFailedMessage =
        "We couldn't send the email just now. Please try again in a few minutes.";

    // Enough for "I didn't get it, send again", not enough to flood an inbox
    private const int MaxEmailsPerWindow = 3;
    private static readonly TimeSpan EmailWindow = TimeSpan.FromMinutes(15);

    // A million possible codes; five guesses per email makes guessing hopeless
    private const int MaxCodeAttempts = 5;

    private readonly AppDbContext _context;
    private readonly IEmailSender _emailSender;
    private readonly IConfiguration _configuration;
    private readonly IAccountSessionService _sessions;
    private readonly ILogger<EmailVerificationService> _logger;

    public EmailVerificationService(
        AppDbContext context,
        IEmailSender emailSender,
        IConfiguration configuration,
        IAccountSessionService sessions,
        ILogger<EmailVerificationService> logger)
    {
        _context = context;
        _emailSender = emailSender;
        _configuration = configuration;
        _sessions = sessions;
        _logger = logger;
    }

    public bool IsRequired => EmailVerificationSettings.IsRequired(_configuration);

    public bool IsVerified(User user) => EmailVerificationSettings.IsVerified(_configuration, user);

    public async Task<bool> SendAsync(User user)
    {
        var outcome = await IssueAsync(user);
        return outcome == SendOutcome.Sent;
    }

    public async Task ResendAsync(Guid userId)
    {
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null || !user.IsActive || user.IsGhostPlayer)
        {
            throw new InvalidOperationException("User not found");
        }

        if (user.EmailVerifiedAt != null)
        {
            return; // nothing to confirm; the caller reports it as confirmed
        }

        switch (await IssueAsync(user))
        {
            case SendOutcome.RateLimited:
                throw new InvalidOperationException(TooManyEmailsMessage);
            case SendOutcome.Failed:
                throw new InvalidOperationException(SendFailedMessage);
        }
    }

    private enum SendOutcome { Sent, RateLimited, Failed }

    private async Task<SendOutcome> IssueAsync(User user)
    {
        var now = DateTime.UtcNow;
        var windowStart = now - EmailWindow;
        var recent = await _context.EmailVerificationTokens
            .CountAsync(t => t.UserId == user.Id && t.CreatedAt > windowStart);
        if (recent >= MaxEmailsPerWindow)
        {
            _logger.LogWarning("Email confirmation rate limit reached for user {UserId}", user.Id);
            return SendOutcome.RateLimited;
        }

        // Only the newest email works
        var outstanding = await _context.EmailVerificationTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null && t.InvalidatedAt == null)
            .ToListAsync();
        foreach (var previous in outstanding)
        {
            previous.InvalidatedAt = now;
        }

        var expiryMinutes = EmailVerificationSettings.ExpiryMinutes(_configuration);
        var token = OneTimeCodes.NewLinkToken();
        var code = OneTimeCodes.NewCode();
        var row = new EmailVerificationToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = OneTimeCodes.Sha256(token),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(expiryMinutes)
        };
        row.CodeHash = OneTimeCodes.HashCode(row.Id, code);

        _context.EmailVerificationTokens.Add(row);
        await _context.SaveChangesAsync();

        var link = $"{EmailVerificationSettings.LinkBaseUrl(_configuration)}?token={Uri.EscapeDataString(token)}";
        var (subject, text, html) = BuildEmail(user.FirstName, link, code, expiryMinutes);

        try
        {
            await _emailSender.SendAsync(user.Email, subject, text, html);
            _logger.LogInformation("Email confirmation sent to user {UserId}", user.Id);
            return SendOutcome.Sent;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Email confirmation could not be sent to user {UserId}", user.Id);
            return SendOutcome.Failed;
        }
    }

    public async Task ConfirmCodeAsync(Guid userId, string code)
    {
        var now = DateTime.UtcNow;
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null || !user.IsActive || user.IsGhostPlayer)
        {
            throw new InvalidOperationException(InvalidMessage);
        }

        if (user.EmailVerifiedAt != null)
        {
            return; // already confirmed, e.g. by the link a moment ago
        }

        var row = await _context.EmailVerificationTokens
            .Where(t => t.UserId == userId && t.UsedAt == null && t.InvalidatedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync();
        if (row == null)
        {
            throw new InvalidOperationException(InvalidMessage);
        }

        // Every guess takes one of the email's attempts first, atomically, so
        // guesses sent in parallel cannot all pass the "attempts left" check
        if (!await TryClaimCodeAttemptAsync(row, now))
        {
            _logger.LogWarning("Email confirmation code refused for user {UserId}: no attempts left", userId);
            throw new InvalidOperationException(InvalidMessage);
        }

        if (!OneTimeCodes.CodeMatches(row.Id, (code ?? string.Empty).Trim(), row.CodeHash))
        {
            await CloseIfExhaustedAsync(row, now);
            _logger.LogWarning("Wrong email confirmation code for user {UserId}", userId);
            throw new InvalidOperationException(InvalidMessage);
        }

        await MarkVerifiedAsync(user, row, now);
    }

    public async Task<bool> IsLinkLiveAsync(string? token)
    {
        var row = await FindByLinkTokenAsync(token);
        return row != null && IsLive(row, DateTime.UtcNow) && row.User.IsActive && !row.User.IsGhostPlayer;
    }

    public async Task<bool> ConfirmLinkAsync(string? token)
    {
        var now = DateTime.UtcNow;
        var row = await FindByLinkTokenAsync(token);
        if (row == null || !row.User.IsActive || row.User.IsGhostPlayer)
        {
            return false;
        }

        if (row.UsedAt != null && row.User.EmailVerifiedAt != null)
        {
            return true; // the button pressed twice
        }

        if (!IsLive(row, now))
        {
            return false;
        }

        await MarkVerifiedAsync(row.User, row, now);
        return true;
    }

    public async Task<AdminEmailConfirmation> ConfirmByAdminAsync(string? email, Guid adminUserId)
    {
        var normalized = (email ?? string.Empty).Trim().ToLower();
        if (normalized.Length == 0 || normalized.Length > 320)
        {
            return new AdminEmailConfirmation(AdminEmailConfirmationOutcome.NotFound);
        }

        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalized && !u.IsGhostPlayer);
        if (user == null)
        {
            _logger.LogWarning("Admin {AdminId} tried to confirm an address no account uses", adminUserId);
            return new AdminEmailConfirmation(AdminEmailConfirmationOutcome.NotFound);
        }

        var emails = await _context.EmailVerificationTokens
            .Where(t => t.UserId == user.Id)
            .Select(t => t.CreatedAt)
            .ToListAsync();
        AdminEmailConfirmation Result(AdminEmailConfirmationOutcome outcome) => new(
            outcome, user.CreatedAt, emails.Count, emails.Count == 0 ? null : emails.Max());

        if (!user.IsActive)
        {
            _logger.LogWarning("Admin {AdminId} tried to confirm deleted account {UserId}", adminUserId, user.Id);
            return Result(AdminEmailConfirmationOutcome.AccountDeleted);
        }

        if (user.Id == adminUserId)
        {
            _logger.LogWarning("Admin {AdminId} tried to confirm their own address", adminUserId);
            return Result(AdminEmailConfirmationOutcome.OwnAccount);
        }

        if (user.EmailVerifiedAt != null)
        {
            return Result(AdminEmailConfirmationOutcome.AlreadyConfirmed);
        }

        var now = DateTime.UtcNow;
        user.EmailVerifiedAt = now;
        user.UpdatedAt = now;

        // The emails already sent have nothing left to confirm
        var outstanding = await _context.EmailVerificationTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null && t.InvalidatedAt == null)
            .ToListAsync();
        foreach (var row in outstanding)
        {
            row.InvalidatedAt = now;
        }

        await _context.SaveChangesAsync();
        // The gate reads the cached account state; make it see this at once
        _sessions.Evict(user.Id);
        _logger.LogWarning("Email address confirmed for user {UserId} by admin {AdminId}, without the email", user.Id, adminUserId);
        return Result(AdminEmailConfirmationOutcome.Confirmed);
    }

    private async Task<EmailVerificationToken?> FindByLinkTokenAsync(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }

        var hash = OneTimeCodes.Sha256(token.Trim());
        return await _context.EmailVerificationTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash);
    }

    private async Task MarkVerifiedAsync(User user, EmailVerificationToken row, DateTime now)
    {
        user.EmailVerifiedAt ??= now;
        user.UpdatedAt = now;
        row.UsedAt = now;

        var others = await _context.EmailVerificationTokens
            .Where(t => t.UserId == user.Id && t.Id != row.Id && t.UsedAt == null && t.InvalidatedAt == null)
            .ToListAsync();
        foreach (var other in others)
        {
            other.InvalidatedAt = now;
        }

        await _context.SaveChangesAsync();
        // The gate reads the cached account state; make it see this at once
        _sessions.Evict(user.Id);
        _logger.LogInformation("Email address confirmed for user {UserId}", user.Id);
    }

    private static bool IsLive(EmailVerificationToken row, DateTime now) =>
        row.UsedAt == null && row.InvalidatedAt == null && row.ExpiresAt > now;

    /// <summary>
    /// Takes one code attempt, atomically (one conditional UPDATE on PostgreSQL;
    /// the in-memory test provider applies the same rule to the stored row).
    /// </summary>
    private async Task<bool> TryClaimCodeAttemptAsync(EmailVerificationToken row, DateTime now)
    {
        if (_context.Database.IsRelational())
        {
            var claimed = await _context.EmailVerificationTokens
                .Where(t => t.Id == row.Id
                    && t.UsedAt == null && t.InvalidatedAt == null && t.ExpiresAt > now
                    && t.FailedAttempts < MaxCodeAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.FailedAttempts, t => t.FailedAttempts + 1));
            return claimed == 1;
        }

        if (!IsLive(row, now) || row.FailedAttempts >= MaxCodeAttempts)
        {
            return false;
        }
        row.FailedAttempts++;
        await _context.SaveChangesAsync();
        return true;
    }

    private async Task CloseIfExhaustedAsync(EmailVerificationToken row, DateTime now)
    {
        if (_context.Database.IsRelational())
        {
            await _context.EmailVerificationTokens
                .Where(t => t.Id == row.Id && t.InvalidatedAt == null && t.FailedAttempts >= MaxCodeAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.InvalidatedAt, (DateTime?)now));
            return;
        }

        if (row.FailedAttempts >= MaxCodeAttempts && row.InvalidatedAt == null)
        {
            row.InvalidatedAt = now;
            await _context.SaveChangesAsync();
        }
    }

    private static string Lifetime(int minutes) =>
        minutes % 1440 == 0 ? (minutes == 1440 ? "24 hours" : $"{minutes / 1440} days")
        : minutes % 60 == 0 ? (minutes == 60 ? "1 hour" : $"{minutes / 60} hours")
        : $"{minutes} minutes";

    private static (string Subject, string Text, string Html) BuildEmail(
        string firstName, string link, string code, int expiryMinutes)
    {
        var name = string.IsNullOrWhiteSpace(firstName) ? "there" : firstName.Trim();
        var lifetime = Lifetime(expiryMinutes);
        const string subject = "Confirm your email for BHM Hockey";

        var text =
            $"Hi {name},\n\n" +
            "Welcome to BHM Hockey. Please confirm this is your email address.\n\n" +
            $"Enter this code in the app: {code}\n\n" +
            $"Or open this link and press Confirm:\n{link}\n\n" +
            $"The code and link work once and expire in {lifetime}.\n\n" +
            "If you didn't create a BHM Hockey account, you can ignore this email.\n\n" +
            "- BHM Hockey";

        var safeName = WebUtility.HtmlEncode(name);
        var safeLink = WebUtility.HtmlEncode(link);
        var html =
            "<!doctype html><html><body style=\"font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:#1f2328;line-height:1.5;\">" +
            $"<p>Hi {safeName},</p>" +
            "<p>Welcome to BHM Hockey. Please confirm this is your email address.</p>" +
            "<p>Enter this code in the app:</p>" +
            $"<p style=\"font-size:28px;font-weight:700;letter-spacing:6px;font-family:Menlo,Consolas,monospace;\">{code}</p>" +
            $"<p>Or <a href=\"{safeLink}\" style=\"display:inline-block;background:#00D9C0;color:#0D1117;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:600;\">Confirm email</a></p>" +
            $"<p style=\"color:#59636e;\">The code and link work once and expire in {lifetime}. " +
            "If you didn't create a BHM Hockey account, you can ignore this email.</p>" +
            "<p>- BHM Hockey</p></body></html>";

        return (subject, text, html);
    }
}
