using BHMHockey.Api.Data;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Models.Entities;
using BHMHockey.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace BHMHockey.Api.Services;

public class AuthService : IAuthService
{
    private const string ADMIN_EMAIL = "a@a.com";

    private readonly AppDbContext _context;
    private readonly IConfiguration _configuration;
    private readonly INotificationService _notificationService;
    private readonly IAccountSessionService _sessions;
    private readonly ILogger<AuthService> _logger;
    private readonly ILoginThrottle _loginThrottle;
    private readonly TimeProvider _clock;

    public AuthService(
        AppDbContext context,
        IConfiguration configuration,
        INotificationService notificationService,
        IAccountSessionService sessions,
        ILogger<AuthService> logger,
        ILoginThrottle loginThrottle,
        TimeProvider clock)
    {
        _context = context;
        _configuration = configuration;
        _notificationService = notificationService;
        _sessions = sessions;
        _logger = logger;
        _loginThrottle = loginThrottle;
        _clock = clock;
    }

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request)
    {
        // Sign-up rules: a usable email (trimmed), a name, an acceptable password
        request = SignUpValidator.Validate(request);

        // Check if user already exists (including deactivated accounts)
        var existingUser = await _context.Users.FirstOrDefaultAsync(u => u.Email == request.Email);
        if (existingUser != null)
        {
            // Same error message whether active or deactivated to not leak account status
            throw new InvalidOperationException("User with this email already exists");
        }

        // Hash password
        var passwordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        // Create user
        var user = new User
        {
            Email = request.Email,
            PasswordHash = passwordHash,
            FirstName = request.FirstName,
            LastName = request.LastName,
            PhoneNumber = request.PhoneNumber,
            Positions = request.Positions,
            VenmoHandle = VenmoHandleValidator.Normalize(request.VenmoHandle), // throws InvalidOperationException (400) unless a Venmo username; blank -> null
            Role = "Player"
        };

        _context.Users.Add(user);
        await _context.SaveChangesAsync();

        // Generate tokens
        var token = GenerateJwtToken(user);
        var refreshToken = GenerateRefreshToken();

        var userDto = MapToUserDto(user);
        return new AuthResponse(token, refreshToken, userDto);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request)
    {
        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Email == request.Email);

        // Sign-up stores the email trimmed, so stray spaces around what was typed
        // (keyboards add them) must not stop it being found. Exact match wins.
        var trimmedEmail = request.Email?.Trim();
        if (user == null && trimmedEmail != request.Email)
        {
            user = await _context.Users.FirstOrDefaultAsync(u => u.Email == trimmedEmail);
        }

        // One answer, after the same amount of work, for an unknown email, a guest
        // player, and a wrong password - see PasswordVerifier
        if (!PasswordVerifier.Matches(request.Password, user))
        {
            throw new UnauthorizedAccessException("Invalid email or password");
        }

        if (!user.IsActive)
        {
            throw new UnauthorizedAccessException("This account has been deleted");
        }

        // Only someone holding the temporary password gets this far
        if (TemporaryPassword.IsExpired(user, _clock.GetUtcNow().UtcDateTime))
        {
            throw new UnauthorizedAccessException(TemporaryPassword.ExpiredMessage);
        }

        var token = GenerateJwtToken(user);
        var refreshToken = GenerateRefreshToken();

        var userDto = new AccountUserDto(MapToUserDto(user), user.MustChangePassword);
        return new AuthResponse(token, refreshToken, userDto);
    }

    public Task<AuthResponse> RefreshTokenAsync(string refreshToken)
    {
        // Simplified refresh token logic for Phase 1
        // In production, store refresh tokens in database
        return Task.FromException<AuthResponse>(new NotImplementedException("Refresh token functionality will be implemented in next iteration"));
    }

    public async Task LogoutAsync(Guid userId, string? tokenId, DateTime? tokenExpiresAtUtc)
    {
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null)
        {
            _logger.LogWarning("Logout for user {UserId} who no longer exists", userId);
            return;
        }

        var now = DateTime.UtcNow;

        // End this one token. The account's other devices hold tokens with
        // other ids and stay signed in.
        if (string.IsNullOrEmpty(tokenId) || tokenId.Length > MaxTokenIdLength)
        {
            // Every token this API has issued carries an id, so this is not
            // expected; without one there is nothing to end individually.
            _logger.LogWarning("Logout for user {UserId} with a token that has no usable id; it was not revoked", userId);
        }
        else if (!await _context.RevokedTokens.AnyAsync(r => r.Jti == tokenId))
        {
            _context.RevokedTokens.Add(new RevokedToken
            {
                Jti = tokenId,
                UserId = userId,
                // Kept until the token would have expired anyway, then purged
                ExpiresAt = tokenExpiresAtUtc ?? now.AddMinutes(JwtSettings.MaxExpiryMinutes),
                RevokedAt = now
            });
        }

        // Stop this account's notifications reaching the device that just
        // signed out. There is one push token per account, so this also
        // silences any other device the account is signed in on until that
        // device next registers its token (it does so when the app starts).
        if (user.PushToken != null)
        {
            user.PushToken = null;
            user.UpdatedAt = now;
        }

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException) when (tokenId != null && IsAlreadyRevoked(tokenId))
        {
            // Two logouts of the same token raced; the other one did the work
        }

        _sessions.Evict(userId);
    }

    private const int MaxTokenIdLength = 64;

    private bool IsAlreadyRevoked(string tokenId) =>
        _context.RevokedTokens.AsNoTracking().Any(r => r.Jti == tokenId);

    public async Task<AdminPasswordResetResponse> AdminResetPasswordAsync(Guid userId)
    {
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);

        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        if (!user.IsActive)
        {
            throw new InvalidOperationException("Cannot reset password for deactivated account");
        }

        // Generate a random temporary password
        var temporaryPassword = TemporaryPassword.Generate();
        var temporaryLifetime = LoginSecurityOptions.TemporaryPasswordLifetime(_configuration);

        // Hash and save. Whoever was signed in with the old password is signed out.
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(temporaryPassword);
        user.TokenVersion++;
        user.UpdatedAt = DateTime.UtcNow;
        TemporaryPassword.MarkIssued(user, _clock.GetUtcNow().UtcDateTime, temporaryLifetime);

        await _context.SaveChangesAsync();
        _sessions.Evict(user.Id);

        // Failed attempts against the old password should not delay the new one
        _loginThrottle.ForgetLoginFailures(user.Email);

        return new AdminPasswordResetResponse(
            user.Id,
            user.Email,
            temporaryPassword,
            TemporaryPassword.IssuedMessage(temporaryLifetime)
        );
    }

    public async Task<List<AdminUserSearchResult>> SearchUsersAsync(string query)
    {
        var queryLower = query.ToLower();
        var users = await _context.Users
            .Where(u =>
                u.Email.ToLower().Contains(queryLower) ||
                u.FirstName.ToLower().Contains(queryLower) ||
                u.LastName.ToLower().Contains(queryLower))
            .OrderBy(u => u.LastName)
            .ThenBy(u => u.FirstName)
            .Take(20)
            .Select(u => new AdminUserSearchResult(
                u.Id,
                u.Email,
                u.FirstName,
                u.LastName,
                u.Role,
                u.IsActive
            ))
            .ToListAsync();

        return users;
    }

    public async Task<string> ChangePasswordAsync(Guid userId, ChangePasswordRequest request)
    {
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);

        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        // Slow down guessing of the current password (a 429, never a 401)
        var attempt = _loginThrottle.BeginCurrentPasswordCheck(userId);
        if (!attempt.Allowed)
        {
            throw new TooManyAttemptsException(attempt.RetryAfter);
        }

        // Verify current password
        if (!PasswordVerifier.Matches(request.CurrentPassword, user))
        {
            throw new InvalidOperationException("Current password is incorrect");
        }
        _loginThrottle.CurrentPasswordVerified(userId);

        // Validate new password
        PasswordPolicy.EnsureAcceptable(request.NewPassword, PasswordContext.For(user, request.CurrentPassword));

        // Hash and save new password. Bumping the token version ends every
        // token issued so far, on every device, including the one making this
        // request - which is why a fresh token is handed back for it.
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        user.TokenVersion++;
        user.UpdatedAt = DateTime.UtcNow;
        TemporaryPassword.Clear(user);

        await _context.SaveChangesAsync();
        _sessions.Evict(user.Id);

        return GenerateJwtToken(user);
    }

    public async Task<ForgotPasswordResponse> ForgotPasswordAsync(ForgotPasswordRequest request)
    {
        // Find the user requesting password reset
        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == request.Email.ToLower() && u.IsActive);

        // Always return success message to prevent email enumeration
        var successMessage = "If an account exists with this email, Adil Patel will reach out to help you reset your password.";

        if (user == null)
        {
            // Don't reveal if email exists or not
            return new ForgotPasswordResponse(successMessage);
        }

        // Find admin user to notify
        var admin = await _context.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == ADMIN_EMAIL.ToLower() && u.IsActive);

        if (admin != null && !string.IsNullOrEmpty(admin.PushToken))
        {
            // Send push notification to admin
            await _notificationService.SendPushNotificationAsync(
                admin.PushToken,
                "Password Reset Request",
                $"{user.FirstName} {user.LastName} ({user.Email}) needs a password reset",
                new { type = "password_reset_request", userEmail = user.Email, userId = user.Id.ToString() },
                admin.Id,
                "password_reset_request"
            );
        }

        return new ForgotPasswordResponse(successMessage);
    }

    public async Task<AdminStatsResponse> GetAdminStatsAsync()
    {
        var totalUsers = await _context.Users.CountAsync();
        var activeUsers = await _context.Users.CountAsync(u => u.IsActive);

        return new AdminStatsResponse(totalUsers, activeUsers);
    }

    public async Task<AdminUpdateRoleResponse> UpdateUserRoleAsync(Guid userId, string newRole)
    {
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);

        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        if (!user.IsActive)
        {
            throw new InvalidOperationException("Cannot update role for deactivated account");
        }

        var previousRole = user.Role;

        if (previousRole == newRole)
        {
            throw new InvalidOperationException($"User is already a {newRole}");
        }

        user.Role = newRole;
        user.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        // The role is read from the account on every request, so the user's
        // existing tokens pick this up on their next request - no new login.
        _sessions.Evict(user.Id);

        return new AdminUpdateRoleResponse(
            user.Id,
            user.Email,
            previousRole,
            newRole,
            $"Successfully updated {user.FirstName} {user.LastName} from {previousRole} to {newRole}"
        );
    }

    public async Task<string> GetUserRoleAsync(Guid userId)
    {
        var user = await _context.Users
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => u.Role)
            .FirstOrDefaultAsync();

        return user ?? "Player";
    }

    private string GenerateJwtToken(User user)
    {
        var jwtSecret = _configuration["Jwt:Secret"];
        if (string.IsNullOrWhiteSpace(jwtSecret))
        {
            // Empty string counts as missing - a zero-length key would fail signing
            throw new InvalidOperationException("JWT Secret not configured");
        }
        var issuer = _configuration["Jwt:Issuer"];
        var audience = _configuration["Jwt:Audience"];
        var expiryMinutes = JwtSettings.GetExpiryMinutes(_configuration);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            // Informational only: requests are authorized against the account's
            // current role, not this copy of it
            new Claim(ClaimTypes.Role, user.Role),
            // Identifies this one token, so logging out can end it alone
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            // Must still match the account's TokenVersion when the token is used
            new Claim(SessionClaims.TokenVersion, user.TokenVersion.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer32)
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(expiryMinutes),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private string GenerateRefreshToken()
    {
        // Simplified for Phase 1
        return Guid.NewGuid().ToString();
    }

    private UserDto MapToUserDto(User user)
    {
        return new UserDto(
            user.Id,
            user.Email,
            user.FirstName,
            user.LastName,
            user.PhoneNumber,
            user.Positions,
            user.VenmoHandle,
            user.Role,
            user.CreatedAt,
            null, // Badges
            0,    // TotalBadgeCount
            user.IsGhostPlayer,
            user.DLeagueTeam
        );
    }
}
