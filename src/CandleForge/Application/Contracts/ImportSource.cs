using System.Text.RegularExpressions;

namespace CandleForge.Application.Contracts;

public sealed record ImportSource
{
    public string Origin { get; }
    public string ContentSha256 { get; }
    public string? PublishedSha256 { get; }
    public string ChecksumStatus => PublishedSha256 is null ? "Unavailable" : "Published";

    public ImportSource(string origin, string contentSha256, string? publishedSha256 = null)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment) || uri.AbsoluteUri.Length > 2048)
            throw new ArgumentException("Source origin must be an HTTP(S) URL without credentials or a fragment.", nameof(origin));
        Origin = uri.AbsoluteUri;
        ContentSha256 = ValidateHash(contentSha256);
        PublishedSha256 = publishedSha256 is null ? null : ValidateHash(publishedSha256);
        if (PublishedSha256 is not null && PublishedSha256 != ContentSha256)
            throw new ArgumentException("Published checksum differs from the source content identity.", nameof(publishedSha256));
    }

    private static string ValidateHash(string hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        if (!Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Source identity must be a SHA-256 hexadecimal digest.", nameof(hash));
        return hash.ToLowerInvariant();
    }
}
