namespace BHMHockey.Api.Services;

/// <summary>
/// Shows enough of an email address to tell two people with the same name apart
/// without giving the address away: the first character and the domain are kept,
/// the rest of the local part is replaced ("j•••@gmail.com").
/// </summary>
public static class EmailMask
{
    private const string Hidden = "•••";

    public static string Mask(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        var at = email.LastIndexOf('@');
        if (at <= 0)
        {
            // Not an address we can split - show nothing of it
            return Hidden;
        }

        return email[..1] + Hidden + email[at..];
    }
}
