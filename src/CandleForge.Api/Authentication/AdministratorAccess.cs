using System.Security.Claims;

namespace CandleForge.Api.Authentication;

public static class AdministratorAccess
{
    public const string ConsumerTenant = "9188040d-6c67-4c5b-b112-36a304b66dad";
    public const string Issuer = $"https://login.microsoftonline.com/{ConsumerTenant}/v2.0";

    public static string? Subject(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        var issuers = user.FindAll("iss").ToArray();
        var subjects = user.FindAll("sub").ToArray();
        return issuers.Length == 1 && issuers[0].Value == Issuer && subjects.Length == 1 &&
            !string.IsNullOrWhiteSpace(subjects[0].Value) ? subjects[0].Value : null;
    }

    public static bool IsAdministrator(ClaimsPrincipal user, AdminAuthenticationOptions options) =>
        options.Enabled && Subject(user) is { } subject &&
        options.AdminSubjects.Contains(subject, StringComparer.Ordinal);
}
