namespace BHMHockey.Api.Models.DTOs;

public record RegisterRequest(
    string Email,
    string Password,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    Dictionary<string, string>? Positions,
    string? VenmoHandle
);

public record LoginRequest(
    string Email,
    string Password
);

public record AuthResponse(
    string Token,
    string RefreshToken,
    UserDto User
);

public record RefreshTokenRequest(
    string RefreshToken
);

public record AdminPasswordResetResponse(
    Guid UserId,
    string Email,
    string TemporaryPassword,
    string Message
);

public record AdminUserSearchResult(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string Role,
    bool IsActive
);

public record AdminUpdateRoleRequest(
    string Role
);

public record AdminUpdateRoleResponse(
    Guid UserId,
    string Email,
    string PreviousRole,
    string NewRole,
    string Message
);

public record ChangePasswordRequest(
    string CurrentPassword,
    string NewPassword
);

// Token is a fresh login token for the device that made the change. Changing a
// password ends every earlier token, this device's included; an app that reads
// Token stays signed in, an older app that ignores it is sent to the login screen.
public record ChangePasswordResponse(
    string Message,
    string Token
);

public record ForgotPasswordRequest(
    string Email
);

public record ForgotPasswordResponse(
    string Message
);

public record AdminStatsResponse(
    int TotalUsers,
    int ActiveUsers
);

/// <summary>
/// Start a password reset. The response never says whether the email has an
/// account, so this can't be used to check who is registered.
/// </summary>
public record PasswordResetRequest(string Email);

/// <summary>
/// Finish a password reset with EITHER the token from the emailed link, OR the
/// email address plus the 6-digit code from the same email.
/// </summary>
public record ConfirmPasswordResetRequest(
    string NewPassword,
    string? Token = null,
    string? Email = null,
    string? Code = null
);

public record PasswordResetMessageResponse(string Message);

/// <summary>The 6-digit code from the "confirm your email" email.</summary>
public record ConfirmEmailRequest(string Code);

public record EmailVerificationResponse(string Message, bool EmailVerified);

/// <summary>The exact email address of the account an admin is vouching for.</summary>
public record AdminConfirmEmailRequest(string? Email);

/// <param name="ConfirmationEmailsAttempted">Confirmation emails the server tried to send to this account, ever.</param>
public record AdminConfirmEmailResponse(
    bool EmailVerified,
    bool AlreadyConfirmed,
    DateTime AccountCreatedAt,
    int ConfirmationEmailsAttempted,
    DateTime? LastConfirmationEmailAt,
    string Message
);
