namespace CandleForge.Api.Authentication;

public sealed class AdminAuthenticationOptions
{
    public const string SectionName = "AdminAuthentication";
    public bool Enabled { get; set; }
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string PublicOrigin { get; set; } = "";
    public string DataProtectionKeysPath { get; set; } = "";

    /// <summary>
    /// 
    /// </summary>
    public string[] AdminSubjects { get; set; } = Array.Empty<string>();

    public static bool IsValidOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;

    public static bool IsExternalKeyDirectory(string path, string contentRoot)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) return false;
        var relative = Path.GetRelativePath(contentRoot, path);
        return Path.IsPathFullyQualified(relative) || relative == ".." ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }
}
