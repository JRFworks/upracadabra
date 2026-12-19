using System.Globalization;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.Catalog;
using static Upracadabra.Core.Providers.DesktopProductIndex;

namespace Upracadabra.Core.Providers;

// No response supplies a destination or executable. The registry proof selects one of these fixed endpoints.
public sealed class DesktopReleases(BoundedMetadataClient client) : IReleaseMetadataProvider
{
    public const string Id = "desktop-releases";
    public string ProviderId => Id;
    private sealed record Source(string Feed, string Page, string? Repository = null);
    private static Source GitHub(string repository, string page) =>
        new($"https://api.github.com/repos/{repository}/releases/latest", page, repository);

    private static readonly Dictionary<string, Source> Sources = new(StringComparer.Ordinal)
    {
        [Git] = GitHub("git-for-windows/git", "https://gitforwindows.org/"),
        [Bitwarden] = new("https://api.github.com/repos/bitwarden/clients/releases?per_page=10",
            "https://bitwarden.com/download/", "bitwarden/clients"),
        [Edge] = new("https://edgeupdates.microsoft.com/api/products",
            "https://support.microsoft.com/en-us/edge/getting-the-latest-microsoft-edge-update-just-got-easier"),
        [PowerToys] = GitHub("microsoft/PowerToys", "https://learn.microsoft.com/en-us/windows/powertoys/general"),
        [PowerShell] = new("https://raw.githubusercontent.com/PowerShell/PowerShell/master/tools/metadata.json",
            "https://learn.microsoft.com/en-us/powershell/scripting/install/install-powershell-on-windows"),
        [VirtualBox] = new("https://download.virtualbox.org/virtualbox/LATEST-STABLE.TXT", "https://www.virtualbox.org/wiki/Downloads"),
        [Upscayl] = GitHub("upscayl/upscayl", "https://github.com/upscayl/upscayl/releases"),
        [DupeGuru] = GitHub("arsenetar/dupeguru", "https://dupeguru.voltaicideas.net/")
    };
    internal static IEnumerable<string> Endpoints => Sources.Values.Select(x => x.Feed);
    internal static bool IsTextEndpoint(Uri url) => url.AbsoluteUri == Sources[PowerShell].Feed || url.AbsoluteUri == Sources[VirtualBox].Feed;
    internal static MetadataMapping? Mapping(string package) => Sources.TryGetValue(package, out var source)
        ? new(ManifestResolver.PublicSourceId, package, "", Id, new Uri(source.Feed).Host, package, new(source.Page)) : null;

    public static bool Comparable(string package, string? release, string? installed)
    {
        if (!NumericReleaseVersion.TryParse(release, false, out var target)
            || !NumericReleaseVersion.TryParse(installed, false, out var local)) return false;
        return package switch
        {
            // Managed Edge can use Extended Stable. Never assume a major upgrade is applicable.
            Edge => local[0] == target[0],
            PowerShell or VirtualBox => local[0] == target[0] && local[1] == target[1],
            _ => Sources.ContainsKey(package)
        };
    }

    private sealed record Release(string Version, DateTimeOffset? Published = null);
    public async Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken token)
    {
        var package = binding.PackageId;
        if (!binding.IndependentIdentity || !binding.ComparisonSupported || binding.ProviderId != Id
            || binding.ReleaseChannel != "stable" || binding.InstalledVersion != installedVersion
            || !NumericReleaseVersion.TryParse(installedVersion, false, out _)
            || !Sources.TryGetValue(package, out var source) || binding.SourceId != new Uri(source.Feed).Host)
            throw new ArgumentException("Unsupported desktop release binding.");

        var endpoint = new Uri(source.Feed);
        // Admission is independent of the installed version. The cache may serve multiple version lines.
        var doc = await client.GetAsync(endpoint, (bytes, time) => Parse(package, bytes, time).Length > 0, token);
        var failed = new ReleaseObservation(binding, null, VersionRelation.Unknown, doc.State, doc.CheckedAt, null,
            endpoint, null, doc.Evidence);
        if (doc.Body is null || doc.State is not (ObservationState.Fresh or ObservationState.Cached)) return failed;
        var releases = Parse(package, doc.Body, doc.CheckedAt);
        var sameLine = releases.Where(r => Comparable(package, r.Version, installedVersion)).ToList();
        var best = (sameLine.Count > 0 ? sameLine : releases.AsEnumerable())
            .Aggregate((a,b) => NumericReleaseVersion.Compare(b.Version, a.Version) == VersionRelation.Greater ? b : a);
        var relation = sameLine.Count > 0 ? NumericReleaseVersion.Compare(best.Version, installedVersion) : VersionRelation.Unknown;
        return new(binding, best.Version, relation, doc.State, doc.CheckedAt, best.Published, endpoint, new(source.Page),
            sameLine.Count == 0 ? "Different release line. Publisher reference only." :
            "Compared with a public Windows release. The installed updater determines eligibility.");
    }

    private static Release[] Parse(string package, ReadOnlyMemory<byte> body, DateTimeOffset now)
    {
        if (package == VirtualBox)
        {
            if (body.Length > 64) throw new JsonException();
            var version = Encoding.ASCII.GetString(body.Span).TrimEnd('\r','\n');
            return [new(VersionNumber(version, 3))];
        }
        using var json = StrictMetadataJson.Parse(body);
        var root = json.RootElement;
        switch (package)
        {
            case Edge: return [ReadEdge(root, now)];
            case PowerShell:
                var tags = root.GetProperty("LTSReleaseTag");
                if (tags.ValueKind != JsonValueKind.Array || tags.GetArrayLength() > 10) throw new JsonException();
                return tags.EnumerateArray().Select(x => x.GetString() ?? "")
                    .Append(StrictMetadataJson.Text(root, "StableReleaseTag"))
                    .Select(tag => new Release(TaggedVersion(tag, "v"))).ToArray();
            case Bitwarden:
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 10) throw new JsonException();
                // The repository also publishes web, browser and CLI clients.
                return root.EnumerateArray().Where(x => x.GetProperty("draft").ValueKind == JsonValueKind.False
                    && x.GetProperty("prerelease").ValueKind == JsonValueKind.False
                    && StrictMetadataJson.Text(x, "tag_name").StartsWith("desktop-v", StringComparison.Ordinal))
                    .Select(x => ReadGitHub(package, x, now)).ToArray();
            default: return [ReadGitHub(package, root, now)];
        }
    }

    private static Release ReadGitHub(string package, JsonElement root, DateTimeOffset now)
    {
        var repo = Sources[package].Repository!;
        var tag = StrictMetadataJson.Text(root, "tag_name");
        var published = GitHubReleaseProvider.ValidatePublication(root, repo, tag, now);
        var version = package switch
        {
            Git => GitVersion(tag),
            Bitwarden => TaggedVersion(tag, "desktop-v"),
            DupeGuru => VersionNumber(tag, 3),
            _ => TaggedVersion(tag, "v")
        };
        var assets = root.GetProperty("assets");
        if (assets.ValueKind != JsonValueKind.Array || assets.GetArrayLength() > 256) throw new JsonException();
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in assets.EnumerateArray())
        {
            var name = StrictMetadataJson.Text(asset, "name");
            if (StrictMetadataJson.Text(asset, "state") == "uploaded" && asset.GetProperty("size").GetInt64() > 0 &&
                StrictMetadataJson.Text(asset, "browser_download_url") == $"https://github.com/{repo}/releases/download/{tag}/{name}")
                if (!files.Add(name)) throw new JsonException();
        }
        // Published asset names corroborate the Windows version only. No asset is requested.
        bool supported = package switch
        {
            Git => files.Contains($"Git-{version}-64-bit.exe") && files.Contains($"Git-{version}-arm64.exe"),
            Bitwarden => files.Contains($"bit-Bitwarden-Installer-{version}.exe") || files.Contains($"Bitwarden-Installer-{version}.exe"),
            DupeGuru => files.Contains($"dupeGuru_win64_{version}.exe") && files.Contains($"dupeGuru_win32_{version}.exe"),
            Upscayl => files.Contains($"upscayl-{version}-win.exe"),
            PowerToys => new[] { "PowerToysSetup", "PowerToysUserSetup" }.All(name =>
                files.Contains($"{name}-{version}.0-x64.exe") && files.Contains($"{name}-{version}.0-arm64.exe")),
            _ => false
        };
        return supported ? new(version, published) : throw new JsonException("No matching Windows release.");
    }

    private static string GitVersion(string tag)
    {
        var parts = tag.Split(".windows.", StringSplitOptions.None);
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iteration)
            || iteration < 1 || iteration.ToString(CultureInfo.InvariantCulture) != parts[1]) throw new JsonException();
        var version = TaggedVersion(parts[0], "v");
        return iteration == 1 ? version : VersionNumber(version + "." + parts[1], 4);
    }
    private static string TaggedVersion(string tag, string prefix) =>
        tag.StartsWith(prefix, StringComparison.Ordinal) ? VersionNumber(tag[prefix.Length..], 3) : throw new JsonException();
    private static string VersionNumber(string version, int length) =>
        NumericReleaseVersion.TryParse(version, false, out var parts) && parts.Length == length ? version : throw new JsonException();

    private static Release ReadEdge(JsonElement root, DateTimeOffset now)
    {
        var stable = root.EnumerateArray().Single(p => StrictMetadataJson.Text(p, "Product") == "Stable");
        var versions = new Dictionary<string, Release>(StringComparer.Ordinal);
        foreach (var item in stable.GetProperty("Releases").EnumerateArray())
        {
            if (StrictMetadataJson.Text(item, "Platform") != "Windows") continue;
            var arch = StrictMetadataJson.Text(item, "Architecture");
            var version = VersionNumber(StrictMetadataJson.Text(item, "ProductVersion"), 4);
            if (!DateTimeOffset.TryParse(StrictMetadataJson.Text(item, "PublishedTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var published) || published > now ||
                !DateTimeOffset.TryParse(StrictMetadataJson.Text(item, "ExpectedExpiryDate"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var expires) || expires <= now ||
                !versions.TryAdd(arch, new(version, published))) throw new JsonException();
        }
        // A registry view does not prove processor architecture. Require agreement across Windows builds.
        if (!versions.Keys.ToHashSet().SetEquals(["x64", "x86", "arm64"]) ||
            versions.Values.Select(x => x.Version).Distinct().Count() != 1) throw new JsonException();
        return versions["x64"];
    }
}
