using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FragClips.Core.Updates;

public readonly record struct SemanticVersion(int Major, int Minor, int Patch, string? PreRelease) : IComparable<SemanticVersion>
{
    public static bool TryParse(string? raw, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        var plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus];

        string? pre = null;
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            pre = text[(dash + 1)..].Trim();
            text = text[..dash];
        }

        var parts = text.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
            return false;
        var patch = 0;
        if (parts.Length >= 3 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch))
            return false;

        version = new SemanticVersion(major, minor, patch, string.IsNullOrEmpty(pre) ? null : pre);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;
        if (PreRelease is null && other.PreRelease is null) return 0;
        if (PreRelease is null) return 1;       // 0.2.0 > 0.2.0-alpha
        if (other.PreRelease is null) return -1;
        var left = PreRelease.Split('.');
        var right = other.PreRelease.Split('.');
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var leftNumeric = left[i].Length > 0 && left[i].All(char.IsAsciiDigit);
            var rightNumeric = right[i].Length > 0 && right[i].All(char.IsAsciiDigit);
            if (leftNumeric && rightNumeric)
            {
                var a = left[i].TrimStart('0');
                var b = right[i].TrimStart('0');
                cmp = a.Length.CompareTo(b.Length);
                if (cmp == 0) cmp = string.Compare(a, b, StringComparison.Ordinal);
            }
            else if (leftNumeric != rightNumeric) cmp = leftNumeric ? -1 : 1;
            else cmp = string.Compare(left[i], right[i], StringComparison.Ordinal);
            if (cmp != 0) return cmp;
        }
        return left.Length.CompareTo(right.Length);
    }

    public override string ToString() => PreRelease is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{PreRelease}";
}

public sealed record UpdateRelease(
    string TagName,
    SemanticVersion Version,
    string Title,
    string Notes,
    string PageUrl,
    string? InstallerUrl,
    string? InstallerFileName,
    long InstallerBytes,
    string? ExpectedSha256,
    string? Sha256AssetUrl);

public static partial class GitHubReleaseParser
{
    public const string DefaultRepository = "yulianocuevas/FragClips";

    private static readonly string[] AllowedDownloadHosts =
    [
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,64}/[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex RepoSlugRegex();

    [GeneratedRegex(@"(?:sha-?256\s*[:=]\s*)?([a-fA-F0-9]{64})\b", RegexOptions.IgnoreCase)]
    private static partial Regex Sha256Regex();

    public static bool IsValidRepositorySlug(string? slug) =>
        !string.IsNullOrWhiteSpace(slug) && RepoSlugRegex().IsMatch(slug.Trim());

    public static string NormalizeRepositorySlug(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            text = text["https://github.com/".Length..];
        else if (text.StartsWith("http://github.com/", StringComparison.OrdinalIgnoreCase))
            text = text["http://github.com/".Length..];
        text = text.Trim('/');
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            text = text[..^4];
        var segments = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2)
            text = $"{segments[0]}/{segments[1]}";
        if (!IsValidRepositorySlug(text))
            throw new ArgumentException("Usa el formato usuario/repositorio de GitHub (por ejemplo: TuUsuario/FragClips).");
        return text;
    }

    public static bool IsAllowedHttpsUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        var host = uri.Host;
        return AllowedDownloadHosts.Any(h =>
            host.Equals(h, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
    }

    public static string? ExtractSha256(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Sha256Regex().Match(text);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static UpdateRelease? ParseLatestReleaseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var element = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().FirstOrDefault()
            : doc.RootElement;
        if (element.ValueKind != JsonValueKind.Object) return null;

        var tag = element.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
        if (!SemanticVersion.TryParse(tag, out var version)) return null;

        var title = element.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString())
            ? nameEl.GetString()!.Trim()
            : $"FragClips {version}";
        var body = element.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "").Trim() : "";
        var pageUrl = element.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? "") : "";
        if (!IsAllowedHttpsUrl(pageUrl)) return null;

        string? installerUrl = null;
        string? installerName = null;
        long installerBytes = 0;
        string? expectedSha256 = null;
        string? shaAssetUrl = null;

        if (element.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var an) ? an.GetString() : null;
                var dl = asset.TryGetProperty("browser_download_url", out var au) ? au.GetString() : null;
                var size = asset.TryGetProperty("size", out var asz) && asz.TryGetInt64(out var bytes) ? bytes : 0;
                if (string.IsNullOrWhiteSpace(name) || !IsAllowedHttpsUrl(dl)) continue;

                if (installerUrl is null && name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    installerUrl = dl;
                    installerName = Path.GetFileName(name);
                    installerBytes = size;
                    if (asset.TryGetProperty("digest", out var dig) && dig.ValueKind == JsonValueKind.String)
                    {
                        var digestText = dig.GetString() ?? "";
                        if (digestText.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            expectedSha256 = ExtractSha256(digestText[7..]);
                    }
                }
                else if (shaAssetUrl is null && (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)
                         || name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)))
                {
                    shaAssetUrl = dl;
                }
            }
            if (installerName is not null)
            {
                // A release can also carry sources/checksums. Prefer the MSI's exact companion.
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.TryGetProperty("name", out var name) &&
                        string.Equals(name.GetString(), installerName + ".sha256", StringComparison.OrdinalIgnoreCase) &&
                        asset.TryGetProperty("browser_download_url", out var url) && IsAllowedHttpsUrl(url.GetString()))
                    { shaAssetUrl = url.GetString(); break; }
                }
            }
        }

        expectedSha256 ??= ExtractSha256(body);

        return new UpdateRelease(tag!, version, title, body, pageUrl, installerUrl, installerName, installerBytes, expectedSha256, shaAssetUrl);
    }
}
