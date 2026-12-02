using System.Text.RegularExpressions;
using BHMHockey.Api.Models.DTOs;

namespace BHMHockey.Api.Security;

/// <summary>
/// Checks a sign-up before an account is created: a usable email address, a
/// name, and a password that passes <see cref="PasswordPolicy"/>.
///
/// The email is trimmed and nothing more. Its case is left exactly as typed,
/// and how login finds an account by email is not this class's business.
/// </summary>
public static class SignUpValidator
{
    public const int MaxEmailLength = 255;  // Users.Email column
    public const int MaxNameLength = 100;   // Users.FirstName / LastName columns

    public const string EmailRequiredMessage = "Email is required.";
    public const string EmailInvalidMessage = "Enter a valid email address.";
    public const string EmailTooLongMessage = "Email address is too long.";
    public const string FirstNameRequiredMessage = "First name is required.";
    public const string LastNameRequiredMessage = "Last name is required.";
    public const string NameTooLongMessage = "Names can be at most 100 characters.";

    // something@something.something, no spaces - the same shape the app checks
    private static readonly Regex EmailShape = new(
        @"^[^\s@]+@[^\s@.]+(\.[^\s@.]+)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    /// <summary>
    /// The request with its email trimmed, or an InvalidOperationException
    /// carrying a sentence for the user (a 400 in the controller).
    /// </summary>
    public static RegisterRequest Validate(RegisterRequest request)
    {
        var email = (request.Email ?? string.Empty).Trim();
        if (email.Length == 0)
        {
            throw new InvalidOperationException(EmailRequiredMessage);
        }

        if (email.Length > MaxEmailLength)
        {
            throw new InvalidOperationException(EmailTooLongMessage);
        }

        if (!IsValidEmail(email))
        {
            throw new InvalidOperationException(EmailInvalidMessage);
        }

        if (string.IsNullOrWhiteSpace(request.FirstName))
        {
            throw new InvalidOperationException(FirstNameRequiredMessage);
        }

        if (string.IsNullOrWhiteSpace(request.LastName))
        {
            throw new InvalidOperationException(LastNameRequiredMessage);
        }

        if (request.FirstName.Length > MaxNameLength || request.LastName.Length > MaxNameLength)
        {
            throw new InvalidOperationException(NameTooLongMessage);
        }

        PasswordPolicy.EnsureAcceptable(
            request.Password, new PasswordContext(email, request.FirstName, request.LastName));

        return request with { Email = email };
    }

    public static bool IsValidEmail(string email)
    {
        try
        {
            return EmailShape.IsMatch(email);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
