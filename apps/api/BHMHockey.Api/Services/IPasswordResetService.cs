using BHMHockey.Api.Models.DTOs;

namespace BHMHockey.Api.Services;

public interface IPasswordResetService
{
    /// <summary>
    /// Email a reset link and code to the account with this address, if there is
    /// one. If there is none, the address is emailed a short note saying so
    /// (within limits - see NoAccountNoticeLimiter). Returns the same way whether
    /// or not an account exists, is rate limited, or the email fails - the
    /// caller always answers identically.
    /// </summary>
    Task RequestResetAsync(string email);

    /// <summary>
    /// Someone signed up with the email of a deleted account: email that address
    /// a link and code that bring the account back once a new password is chosen.
    /// Rate limited and failure-tolerant like <see cref="RequestResetAsync"/>.
    /// </summary>
    Task RequestAccountRestoreAsync(BHMHockey.Api.Models.Entities.User deletedAccount);

    /// <summary>
    /// Set a new password using the link token, or the email plus code.
    /// </summary>
    /// <exception cref="InvalidOperationException">The token or code is invalid, used, expired, or the password is too short</exception>
    Task ConfirmResetAsync(ConfirmPasswordResetRequest request);
}
