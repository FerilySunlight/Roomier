using System.Net.Http;
using System.Text.Json;

namespace Roomier.Core;

/// <param name="Url">The portable .exe of the release. Null when it can't be installed from here, only looked at.</param>
/// <param name="Sha256">GitHub's own checksum of that file, as lowercase hex.</param>
public sealed record Release(Version Version, string? Url, long Size, string? Sha256)
{
    public bool CanInstall => Url != null;
}

/// <summary>
/// Asks GitHub once per launch whether a newer Roomier release exists. Nothing is downloaded or installed until the user
/// says so, and nothing about the PC is sent.
/// </summary>
public static class UpdateCheck
{
    public const string ReleasesPage = "https://github.com/FerilySunlight/Roomier/releases/latest";
    const string Api = "https://api.github.com/repos/FerilySunlight/Roomier/releases/latest";
    const string Downloads = "https://github.com/FerilySunlight/Roomier/releases/download/";
    const string Asset = "Roomier-portable.exe";
    const long MaxSize = 500L << 20;

    /// <summary>"v0.1.9" or "0.1.9" → 0.1.9; anything else → null.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim().TrimStart('v', 'V');
        return Version.TryParse(t, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    public static bool IsNewer(Version latest, Version current) =>
        latest > new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    public static HttpClient Client(Version current)
    {
        var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Roomier/{current.Major}.{current.Minor}.{current.Build}");
        return http;
    }

    /// <summary>The newer release if there is one, otherwise null (also on any network or parse error).</summary>
    public static async Task<Release?> NewerAsync(Version current, CancellationToken ct = default)
    {
        try
        {
            using var http = Client(current);
            http.Timeout = TimeSpan.FromSeconds(10);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return Parse(await http.GetStringAsync(Api, ct)) is { } latest && IsNewer(latest.Version, current) ? latest : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Reads GitHub's answer. The file only counts as installable with a checksum, a sensible size and an address in this
    /// project's own releases; without them the user is sent to the release page instead.
    /// </summary>
    internal static Release? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (ParseTag(Text(root, "tag_name")) is not { } version) return null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                if (Text(a, "name") != Asset) continue;
                long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                if (Text(a, "browser_download_url") is { } url && url.StartsWith(Downloads, StringComparison.Ordinal) && size is > 0 and <= MaxSize &&
                    Text(a, "digest") is { Length: 71 } digest && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest[7..].All(char.IsAsciiHexDigit))
                    return new(version, url, size, digest[7..].ToLowerInvariant());
            }
        return new(version, null, 0, null);

        static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
