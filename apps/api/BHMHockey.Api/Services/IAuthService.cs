using BHMHockey.Api.Models.DTOs;

namespace BHMHockey.Api.Services;

public interface IAuthService
{
    Task<AuthResponse> RegisterAsync(RegisterRequest request);
    Task<AuthResponse> LoginAsync(LoginRequest request);
    Task<AuthResponse> RefreshTokenAsync(string refreshToken);

    /// <summary>
    /// Ends the one token that made the request and clears the account's push
    /// token. Other devices signed in to the account are not signed out.
    /// </summary>
    Task LogoutAsync(Guid userId, string? tokenId, DateTime? tokenExpiresAtUtc);

    Task<AdminPasswordResetResponse> AdminResetPasswordAsync(Guid userId);
    Task<List<AdminUserSearchResult>> SearchUsersAsync(string query);

    /// <summary>
    /// Changes the password and ends every token issued so far. Returns a fresh
    /// token so the device that made the change can stay signed in.
    /// </summary>
    Task<string> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, string? currentTokenId = null);

    Task<ForgotPasswordResponse> ForgotPasswordAsync(ForgotPasswordRequest request);
    Task<AdminStatsResponse> GetAdminStatsAsync();
    Task<AdminUpdateRoleResponse> UpdateUserRoleAsync(Guid userId, string newRole);
    Task<string> GetUserRoleAsync(Guid userId);
}
