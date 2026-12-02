namespace BHMHockey.Api.Security;

/// <summary>
/// The "EmailVerification" section of configuration.
///
/// Required (default true): a new account must confirm its email address
/// before it can do anything but look around (see EmailVerificationGate), and
/// signing up with a deleted account's email sends a "bring it back" email
/// instead of reactivating on the spot. Set EmailVerification__Required=false
/// to switch all of that off - the escape hatch for when email delivery is
/// down, because while it is on nobody new can get going without an email.
/// </summary>
public static class EmailVerificationSettings
{
    // The confirmation page is served by this API (EmailVerificationController),
    // so the link needs nothing but the API's own public address
    public const string DefaultLinkBaseUrl =
        "https://bhmhockey-mb3md.ondigitalocean.app/api/auth/email-verification/confirm";

    public static bool IsRequired(IConfiguration configuration) =>
        !bool.TryParse(configuration["EmailVerification:Required"], out var required) || required;

    public static int ExpiryMinutes(IConfiguration configuration) =>
        int.TryParse(configuration["EmailVerification:ExpiryMinutes"], out var minutes) && minutes > 0
            ? minutes
            : 1440;

    public static string LinkBaseUrl(IConfiguration configuration) =>
        string.IsNullOrWhiteSpace(configuration["EmailVerification:LinkBaseUrl"])
            ? DefaultLinkBaseUrl
            : configuration["EmailVerification:LinkBaseUrl"]!;

    /// <summary>What the apps are told: confirmed, or confirmation is not being asked for.</summary>
    public static bool IsVerified(IConfiguration configuration, Models.Entities.User user) =>
        user.EmailVerifiedAt != null || !IsRequired(configuration);
}
