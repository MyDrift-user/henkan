using System.Text.Json;
using System.Text.RegularExpressions;

namespace Henkan.Core.Updates;

/// <summary>A file attached to a GitHub release.</summary>
/// <param name="Digest">What GitHub reports as the file's hash, <c>sha256:...</c>, or null.</param>
public sealed record ReleaseAsset(string Name, string Url, long Size, string? Digest);

/// <summary>A release as the GitHub API lists it.</summary>
public sealed record ReleaseInfo(string Tag, VersionNumber Version, bool PreRelease, IReadOnlyList<ReleaseAsset> Assets);

/// <summary>A release worth installing, and the files that vouch for it.</summary>
/// <param name="Setup">The installer.</param>
/// <param name="Checksums">The signed list of file hashes, or null for a release from before there was one.</param>
/// <param name="ChecksumSignature">The signature of that list.</param>
public sealed record UpdateOffer(ReleaseInfo Release, ReleaseAsset Setup, ReleaseAsset? Checksums, ReleaseAsset? ChecksumSignature)
{
    public VersionNumber Version => this.Release.Version;
}

/// <summary>Reads the GitHub releases list and picks the update to offer.</summary>
public static partial class ReleaseFeed
{
    /// <summary>Releases from this version on carry a signed checksum list and a signed installer.</summary>
    public static VersionNumber FirstSignedRelease { get; } = VersionNumber.Parse("0.0.3");

    public static IReadOnlyList<ReleaseInfo> Parse(string json)
    {
        List<ReleaseInfo> releases = [];

        using JsonDocument document = JsonDocument.Parse(json);

        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The release list is not a list.");
        }

        foreach (JsonElement release in document.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || Flag(release, "draft")
                || Text(release, "tag_name") is not { } tag || !VersionNumber.TryParse(tag, out VersionNumber version))
            {
                continue;
            }

            List<ReleaseAsset> assets = [];

            if (release.TryGetProperty("assets", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in list.EnumerateArray())
                {
                    if (Text(asset, "name") is { } name && Text(asset, "browser_download_url") is { } url)
                    {
                        long size = asset.TryGetProperty("size", out JsonElement s) && s.TryGetInt64(out long n) ? n : -1;
                        assets.Add(new ReleaseAsset(name, url, size, Text(asset, "digest")));
                    }
                }
            }

            releases.Add(new ReleaseInfo(tag, version, Flag(release, "prerelease") || version.IsPreRelease, assets));
        }

        return releases;
    }

    /// <summary>
    /// The newest release above <paramref name="current"/> that has an installer, or null.
    /// A release without an installer is skipped rather than ending the search: a newer
    /// release that is still uploading should not hide the one before it.
    /// </summary>
    public static UpdateOffer? Select(IEnumerable<ReleaseInfo> releases, VersionNumber current, bool includePreReleases)
    {
        foreach (ReleaseInfo release in releases.Where(r => r.Version > current && (includePreReleases || !r.PreRelease)).OrderByDescending(r => r.Version))
        {
            ReleaseAsset? setup = release.Assets.FirstOrDefault(a => SetupName().IsMatch(a.Name));

            if (setup is null)
            {
                continue;
            }

            ReleaseAsset? sums = release.Assets.FirstOrDefault(a => a.Name.EndsWith("-checksums.txt", StringComparison.OrdinalIgnoreCase));
            ReleaseAsset? signature = sums is null ? null : release.Assets.FirstOrDefault(a => a.Name.Equals(sums.Name + ".p7s", StringComparison.OrdinalIgnoreCase));
            return new UpdateOffer(release, setup, sums, signature);
        }

        return null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"^Henkan-.+-Setup\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex SetupName();
}
