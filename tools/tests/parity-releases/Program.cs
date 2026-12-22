using System.Text.Json;
using WPods.Core;

static void Require(bool value, string message)
{
    if (!value) throw new InvalidDataException(message);
}

static object Asset(string name, long size, string state = "uploaded",
    string? digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef") =>
    new { name, size, state, digest };

static object[] ReleaseAssets(string version, string state = "uploaded", long bytes = 174_000_000, string? other = null) =>
    [
        Asset("Parity-" + (other ?? version) + "-Setup-x64.exe", bytes, state),
        Asset("Parity-" + version + "-Setup-x64.exe.sha256", 96),
        Asset("Parity-" + version + "-source.zip", 12_000_000),
    ];

static object Release(string version, bool beta = false, bool draft = false, string state = "uploaded",
    long bytes = 174_000_000, string? other = null, string? body = null,
    string? published = "2026-12-22T03:21:00Z", object[]? assets = null) => new
{
    tag_name = "v" + version, prerelease = beta, draft, body, published_at = published,
    html_url = "https://invalid.example/ignored", assets = assets ?? ReleaseAssets(version, state, bytes, other)
};
static ParityRelease? Pick(bool beta, params object[] items) =>
    ParityReleases.Select(JsonSerializer.SerializeToUtf8Bytes(items), beta);
var preview = Release("0.33.0", true, body: "### Better calls\r\n\r\n[bad](https://invalid.example)");
var stable = Release("0.32.10", body: "<em>skip me</em>\nTrimmed first line");
var mixed = new[] { Release("0.32.9"), Release("1.0.0", draft: true), preview, stable, Release("0.32.2") };
var offered = Pick(true, mixed);
Require(ParityReleases.State(null, new Version(0, 32, 10)) == "empty" &&
    ParityReleases.State(offered, new Version(0, 33, 0, 0)) == "current" &&
    ParityReleases.State(Pick(false, mixed), new Version(0, 33, 0)) == "ahead" &&
    ParityReleases.State(offered, new Version(0, 32, 10)) == "available",
    "Preview opt-in, stable rollback guard or normalized version status failed.");
Require(offered?.Page == "https://github.com/owenawsong/parity/releases/tag/v0.33.0" &&
    offered.Preview && offered.Summary == "Better calls", "Preview link, channel or notes mismatch.");
Require(Pick(false, mixed) is { Version: "0.32.10", Summary: "Trimmed first line" }, "Numeric stable channel selection failed.");
Require(Pick(false, preview) == null && Pick(true) == null, "An empty channel offered an update.");
Require(Pick(true, Release("0.32.3", other: "0.32.4"), Release("1.0.1", state: "starter"),
    Release("1.0.0", bytes: 0), Release("0.34.0", assets: []),
    Release("0.99.1/../redirect"), Release("1.4"), Release("1.1.2-evil"), Release("1.1.02"), Release("70000.1.1")) == null,
    "Incomplete uploads or malformed release tags were accepted.");
Require(!ParityReleases.IsNewer(offered!, new Version(0, 33, 0, 0)) &&
    !ParityReleases.IsNewer(offered!, new Version(0, 34, 0)) &&
    ParityReleases.IsNewer(Pick(true, Release("0.33.0.1"))!, new Version(0, 33, 0)), "Patch revision comparison failed.");

var oldRelease = new
{
    tag_name = "v0.19.7", draft = false, prerelease = false, published_at = "2026-11-18T12:34:56Z",
    assets = new[]
    {
        new { name = "Parity-0.19.7-Setup-x64.exe", state = "uploaded", size = 166_000_000L },
        new { name = "Parity-0.19.7-Setup-x64.exe.sha256", state = "uploaded", size = 94L },
    }
};
Require(Pick(false, oldRelease) is { Version: "0.19.7" }, "Legacy GitHub asset schema should remain supported.");
Require(Pick(false, Release("0.33.1", published: "2026-12-22T03:21:00.000+00:00")) is { Version: "0.33.1" },
    "A complete modern release with an explicit UTC offset should be offered.");
Require(Pick(true, Release("0.33.1", true), oldRelease) is { Version: "0.33.1", Preview: true } &&
    Pick(false, Release("0.33.1", true), oldRelease) is { Version: "0.19.7" }, "Modern preview channel behavior changed.");

foreach (string? invalidDate in new[] { null, "", "2026", "2026-12-22", "2026-12-22T03:21:00",
    "2026-02-30T03:21:00Z", "2026-12-22T03:21:00+99:99", "2026-12-22T03:21+00:00" })
    Require(Pick(true, Release("0.33.1", published: invalidDate), oldRelease) is { Version: "0.19.7" },
        "An invalid publication date was accepted.");
Require(Pick(true, new { oldRelease.tag_name, oldRelease.draft, oldRelease.prerelease, oldRelease.assets }) == null,
    "Missing publication date was accepted.");

string installer = "Parity-0.33.1-Setup-x64.exe", checksum = installer + ".sha256", source = "Parity-0.33.1-source.zip";
object[] modernAssets = ReleaseAssets("0.33.1");
object[] incompleteAssets = [modernAssets[0], modernAssets[1]];
Require(Pick(true, Release("0.33.1", assets: incompleteAssets)) == null, "A modern release without a source ZIP was accepted.");
Require(Pick(true, Release("0.33.1", assets: [.. incompleteAssets, Asset("Parity-0.33.0-source.zip", 12_000_000)])) == null,
    "A mismatched source version was accepted.");
Require(Pick(true, Release("0.33.1", assets: [.. modernAssets, modernAssets[0]])) == null &&
    Pick(true, Release("0.33.1", assets: [.. modernAssets, Asset(checksum, 0, "starter")])) == null &&
    Pick(true, Release("0.33.1", assets: [.. modernAssets, Asset("notes.txt", 5), Asset("notes.txt", 5)])) == null &&
    Pick(true, Release("0.19.7", assets: [.. ReleaseAssets("0.19.7"), Asset("Parity-0.19.7-Setup-x64.exe", 0)])) == null,
    "Duplicate exact asset names were accepted.");
Require(Pick(true, Release("0.33.1", assets: [.. modernAssets, Asset("", 5)])) == null &&
    Pick(true, Release("0.33.1", assets: [.. modernAssets, 123])) == null,
    "Malformed asset records were accepted.");

foreach (var (index, name, size) in new[] { (0, installer, 174_000_000L), (1, checksum, 96L), (2, source, 12_000_000L) })
{
    foreach (string? digest in new[] { null, "", "sha256:123", "md5:" + new string('a', 64), "sha256:" + new string('q', 64) })
    {
        var assets = (object[])modernAssets.Clone();
        assets[index] = Asset(name, size, digest: digest);
        Require(Pick(true, Release("0.33.1", assets: assets), oldRelease) is { Version: "0.19.7" },
            "A modern release with an invalid digest was accepted.");
    }
    var pending = (object[])modernAssets.Clone();
    pending[index] = Asset(name, size, state: "starter");
    Require(Pick(true, Release("0.33.1", assets: pending)) == null, "An incomplete modern asset upload was accepted.");
}
foreach (var (index, name, size) in new[] { (0, installer, 0L), (0, installer, 1_000_000L), (0, installer, 1_073_741_825L),
    (1, checksum, 79L), (1, checksum, 1025L), (2, source, 1023L), (2, source, 1_073_741_825L) })
{
    var assets = (object[])modernAssets.Clone();
    assets[index] = Asset(name, size);
    Require(Pick(true, Release("0.33.1", assets: assets)) == null, "An implausible modern asset size was accepted.");
}
Require(Pick(true, Release("0.33.1", assets: [Asset(installer, 200_000_000, digest: "sha256:" + new string('A', 64)),
    Asset(checksum, 100), Asset(source, 15_000_000)])) is { Version: "0.33.1" },
    "A complete release with valid changed sizes and uppercase digest hex was rejected.");

try { ParityReleases.Select("{}"u8.ToArray(), true); throw new Exception("Invalid response presented as success."); }
catch (JsonException) { }
if (args.Contains("--live"))
{
    var live = await ParityReleases.LatestAsync(true, CancellationToken.None);
    Require(live != null, "The public preview feed returned no complete release.");
    Console.WriteLine("Latest published preview or stable " + live!.Page);
}
Console.WriteLine("Manual Parity update checks passed for both channels, tags, assets, download page and errors.");
