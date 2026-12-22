using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace WPods.Core;

// A manual browser hand-off. The updater for the upstream service must never run from Parity.
internal sealed record ParityRelease(string Version, bool Preview, string Summary)
{
    public const string Index = "https://github.com/owenawsong/parity/releases";
    public string Page => Index + "/tag/v" + Version;
}

internal static class ParityReleases
{
    private const string Feed = "https://api.github.com/repos/owenawsong/parity/releases?per_page=100";
    private static readonly Version ReviewedAssetsSince = new(0, 33, 1);
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 2 * 1024 * 1024,
    };

    public static async Task<ParityRelease?> LatestAsync(bool preview, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
        request.Headers.UserAgent.ParseAdd("Parity-Desktop");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return Select(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false), preview);
    }

    public static string State(ParityRelease? release, Version installed) =>
        release == null ? "empty" : Compare(release, installed) switch
        {
            > 0 => "available",
            < 0 => "ahead",
            _ => "current"
        };

    public static bool IsNewer(ParityRelease release, Version installed) => Compare(release, installed) > 0;

    private static int Compare(ParityRelease release, Version installed)
    {
        Version candidate = new(release.Version);
        return new Version(candidate.Major, candidate.Minor, candidate.Build, Math.Max(0, candidate.Revision)).CompareTo(
            new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build), Math.Max(0, installed.Revision)));
    }

    internal static ParityRelease? Select(ReadOnlyMemory<byte> payload, bool preview)
    {
        using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 20 });
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Release list expected.");
        ParityRelease? newest = null;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("draft", out var draft) ||
                draft.ValueKind != JsonValueKind.False || !item.TryGetProperty("prerelease", out var beta) ||
                beta.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || (beta.GetBoolean() && !preview) ||
                Text(item, "tag_name") is not { Length: >= 6 and <= 24 } tag || tag[0] != 'v' ||
                !Version.TryParse(tag.AsSpan(1), out var version) || version.Build < 0 || tag != "v" + version ||
                version.Major > 65535 || version.Minor > 65535 || version.Build > 65535 || version.Revision > 65535 ||
                !IsPublished(item) ||
                !item.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;

            if (!HasReleaseAssets(assets, version)) continue;
            var candidate = new ParityRelease(version.ToString(), beta.GetBoolean(), Summary(Text(item, "body")));
            if (newest == null || IsNewer(candidate, new Version(newest.Version))) newest = candidate;
        }
        return newest;
    }

    private static bool IsPublished(JsonElement item)
    {
        if (!item.TryGetProperty("published_at", out var published) ||
            published.ValueKind != JsonValueKind.String || published.GetString() is not { Length: >= 20 } date)
            return false;
        // GitHub supplies ISO 8601 timestamps. Require time and a timezone as well as a valid date.
        return date[10] == 'T' && date[13] == ':' && date[16] == ':' &&
            (date.EndsWith('Z') || (date.Length >= 25 && date[^6] is '+' or '-' && date[^3] == ':')) &&
            published.TryGetDateTimeOffset(out _);
    }

    private static bool HasReleaseAssets(JsonElement assets, Version version)
    {
        string setup = $"Parity-{version}-Setup-x64.exe";
        string checksum = setup + ".sha256";
        string source = $"Parity-{version}-source.zip";
        bool reviewed = version >= ReviewedAssetsSince;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || Text(asset, "name") is not { Length: > 0 } name ||
                string.IsNullOrWhiteSpace(name) || !names.Add(name))
                return false;
            if (name != setup && name != checksum && (!reviewed || name != source)) continue;
            if (Text(asset, "state") != "uploaded" ||
                !asset.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number ||
                !length.TryGetInt64(out long size) || size <= 0) return false;
            if (!reviewed) continue;

            // Allow the release to grow while rejecting empty, implausible or incomplete uploads.
            bool reasonableSize = name == setup ? size is >= 1_048_576 and <= 1_073_741_824 :
                name == checksum ? size is >= 80 and <= 1024 :
                size is >= 1024 and <= 1_073_741_824;
            if (!reasonableSize || Text(asset, "digest") is not { Length: 71 } digest ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest.Skip(7).All(Uri.IsHexDigit))
                return false;
        }
        return names.Contains(setup) && names.Contains(checksum) && (!reviewed || names.Contains(source));
    }

    private static string? Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Summary(string? body)
    {
        // Plain text only. Links, HTML and formatting are left on GitHub.
        if (body == null) return "";
        using var lines = new StringReader(body);
        while (lines.ReadLine() is { } raw)
        {
            string line = raw.TrimStart(' ', '#', '*', '-').Trim();
            if (line.Length is < 8 or > 150 || line.Contains("://", StringComparison.Ordinal) ||
                line.AsSpan().IndexOfAny("<>[\u0060]*") >= 0 ||
                line.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format)) continue;
            return line;
        }
        return "";
    }
}
