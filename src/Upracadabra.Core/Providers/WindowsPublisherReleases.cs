using System.Text.Json;
using System.Text.RegularExpressions;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

// These are publisher observations only. Nothing from a feed becomes an installer,
// a command argument, a network destination or permission to install.
public sealed partial class WindowsPublisherReleases(BoundedMetadataClient client,
    Func<string, string, string?>? officeChannel = null, Func<string, string, bool>? stableBuildTools = null,
    Func<ProviderBinding, bool>? localSetup = null) : IReleaseMetadataProvider
{
    public const string Id = "windows-publisher-releases";
    public const string Office = "office-click-to-run";
    public const string Python = "pythoncore";
    public string ProviderId => Id;
    internal static readonly Uri OfficeFeed = new("https://clients.config.office.net/releases/v1.0/filelist/channels");
    internal static readonly Uri PythonFeed = new("https://www.python.org/ftp/python/index-windows.json");
    public static readonly Uri OfficeGuide = new("https://support.microsoft.com/en-us/office/lifecycle/officeinstall/how-to-update-microsoft-365-or-office-for-windows");
    public static readonly Uri PythonGuide = new("https://www.python.org/downloads/windows/");

    // Match the bundle's signed release numbering convention from CPython's
    // PCbuild/python.props and Tools/msi/msi.props. Previews use other suffixes.
    [GeneratedRegex(@"\APython (3\.[1-9][0-9]?\.(?:0|[1-9][0-9]?)) \((32-bit|64-bit|ARM64)\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex PythonBundle();

    public static string? PythonVersion(string name, string? raw)
    {
        var match = PythonBundle().Match(name);
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var release)
            || release.Minor < 10 || release.Build > 65
            || raw != $"3.{release.Minor}.{1000 * release.Build + 150}.0") return null;
        return release.ToString();
    }

    // Derive a page only from the selected stable Windows release. Ignore the
    // feed's download links and keep each series and architecture independent.
    internal static Uri? PythonReleasePage(string? version, string? channel)
    {
        if (!Version.TryParse(version, out var release) || release.ToString() != version ||
            release is not { Major: 3, Minor: >= 10 and <= 99, Build: >= 0 and <= 65, Revision: -1 }) return null;
        var series = release.ToString(2);
        if (channel != series + "-64" && channel != series + "-32" && channel != series + "-arm64") return null;
        return new Uri($"https://www.python.org/downloads/release/python-{version.Replace(".", "")}/");
    }

    [GeneratedRegex(@"\A(O365HomePremRetail|O365ProPlusRetail|O365BusinessRetail|VisioProRetail|ProjectProRetail) - ([a-z]{2}-[a-z]{2})\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OfficeProduct();

    internal static MetadataMapping? Mapping(InstalledApp app)
    {
        if (app.Scope is not ("user" or "machine") || app.InstallerType is not ("exe" or "msi") || app.PackageFamilyName is not null
            || app.InstanceCorrelation is not null || app.Channel is not (null or "") || app.ObservedChannels.Any(c => c != "")
            || app.IdentityEvidenceIncomplete || app.ConflictingVersions || app.HasConflictingKnownChannels
            || app.ObservedVersions.Any(v => v != app.InstalledVersion) || app.UniqueRegistration() is not { View: "64" or "32" } key
            || app.ProductCode is null || app.IdentityEvidence.Count is < 1 or > 3
            || app.IdentityEvidence.Any(w => !w.IsBounded || w.Scope != app.Scope || w.Publisher != app.Publisher ||
                w.Name != app.Name || w.Version != app.InstalledVersion || w.Kind is not ("registry" or "winget-arp"))) return null;
        var arp = app.IdentityEvidence.Where(w => w.Kind == "winget-arp").ToArray();
        if (arp.Length > 1 || (app.CatalogPackageId != null) != (arp.Length == 1)) return null;
        if (arp.Length == 1)
        {
            var prefix = app.Scope == "machine" ? "Machine" : "User";
            if (!arp[0].Key.Equals(app.CatalogPackageId, StringComparison.OrdinalIgnoreCase)
                || !app.IdentityEvidence.Where(w => w.Kind == "registry").Any(w =>
                    arp[0].Key.Equals($@"ARP\{prefix}\{(w.View == "64" ? "X64" : "X86")}\{w.Key}", StringComparison.OrdinalIgnoreCase)))
                return null;
        }

        if (arp.Length == 1 && app.Scope == "machine" && app.IdentityEvidence.Count == 2 &&
            key.Key.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase) &&
            DesktopListing(app, key) is { } listing) return listing;

        if (app.InstallerType != "exe") return null;
        if (app.Publisher == "Python Software Foundation" && PythonVersion(app.Name, app.InstalledVersion) is { } visible
            && Guid.TryParse(key.Key, out var product) && product != Guid.Empty
            && Guid.TryParse(app.ProductCode, out var code) && product == code)
        {
            string variant = PythonBundle().Match(app.Name).Groups[2].Value switch
            { "64-bit" => "64", "32-bit" => "32", _ => "arm64" };
            if (app.Architecture is not null && app.Architecture != (variant switch
                { "64" => "x64", "32" => "x86", _ => "arm64" })) return null;
            var line = Version.Parse(visible).ToString(2);
            return new(Python, Python, $"{line}-{variant}", Id, PythonFeed.Host, Python, PythonGuide);
        }

        if (app is not { Publisher: "Microsoft Corporation", Scope: "machine" } || key.View != "64" ||
            !key.Key.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase) || !OfficeBuild(app.InstalledVersion)) return null;
        var office = OfficeProduct().Match(key.Key);
        if (!office.Success) return null;
        var title = office.Groups[1].Value.ToUpperInvariant() switch
        {
            "O365HOMEPREMRETAIL" => "Microsoft 365",
            "O365PROPLUSRETAIL" => "Microsoft 365 Apps for enterprise",
            "O365BUSINESSRETAIL" => "Microsoft 365 Apps for business",
            "VISIOPRORETAIL" => "Microsoft Visio",
            "PROJECTPRORETAIL" => "Microsoft Project",
            _ => null
        };
        return title is not null && app.Name == $"{title} - {office.Groups[2].Value}"
            ? new(Office, Office, "click-to-run", Id, OfficeFeed.Host, Office, OfficeGuide) : null;
    }

    private static bool OfficeBuild(string? raw) =>
        Version.TryParse(raw, out var v) && v is { Major: 16, Minor: 0, Build: > 0 and <= 65535, Revision: >= 0 and <= 65535 }
        && v.ToString() == raw;

    // A shared cache entry must be valid for the feed, independently of which
    // installed product requested it first.
    internal static Dictionary<string, string> Parse(Uri feed, ReadOnlyMemory<byte> body)
    {
        using var document = StrictMetadataJson.Parse(body);
        var root = document.RootElement;
        var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entries = feed == OfficeFeed ? root : feed == PythonFeed ? root.GetProperty("versions") : throw new JsonException();
        if (entries.GetArrayLength() is < 1 or > 512) throw new JsonException();
        foreach (var item in entries.EnumerateArray())
        {
            string Text(string key) => StrictMetadataJson.Text(item, key);
            if (feed == OfficeFeed)
            {
                if (Text("name") is not ("Current" or "MonthlyEnterprise" or "SemiAnnual")) continue;
                var channel = ChannelIdentifier(Text("baseUrl"));
                var version = Text("latestUpdateVersion");
                var updates = item.GetProperty("updates");
                if (channel is null || !OfficeBuild(version) || updates.GetArrayLength() is < 1 or > 100
                    || !updates.EnumerateArray().Any(x => StrictMetadataJson.Text(x, "legacyVersion") == version
                        && StrictMetadataJson.Text(x, "build") == version[5..])
                    || !results.TryAdd(channel, version)) throw new JsonException();
                continue;
            }
            if (!Text("id").StartsWith("pythoncore-", StringComparison.Ordinal)) continue;
            string tag = Text("tag");
            var release = Text("sort-version");
            if (!Version.TryParse(release, out var versionNumber) || versionNumber.Major != 3 ||
                versionNumber.Revision != -1 || versionNumber.Build < 0 || versionNumber.ToString() != release) continue;
            var line = versionNumber.ToString(2);
            if (tag != line + "-64" && tag != line + "-32" && tag != line + "-arm64") continue;
            if (Text("company") != "PythonCore" || Text("id") != "pythoncore-" + tag ||
                Text("executable") != @".\python.exe" || item.GetProperty("schema").GetInt32() != 1 ||
                !results.TryAdd(tag, release)) throw new JsonException();
        }
        return results;
    }

    // The CDN URL is a local channel identifier only. It is never requested.
    public static string? ChannelIdentifier(string? text)
    {
        const string prefix = "officecdn.microsoft.com/pr/";
        if (text is null || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !text.Equals($"{uri.Scheme}://{prefix}{uri.Segments.LastOrDefault()}", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(uri.Segments.LastOrDefault(), "D", out var id) || id == Guid.Empty) return null;
        return id.ToString("D");
    }

    public async Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Listings.TryGetValue(binding.PackageId, out var listing))
            return await ObserveListingAsync(binding, installedVersion, listing, token);
        bool office = binding.PackageId == Office;
        Uri feed = office ? OfficeFeed : PythonFeed;
        if (binding.ProviderId != Id || !binding.IndependentIdentity || binding.SourceId != feed.Host ||
            binding.PackageId is not (Office or Python) || binding.InstalledVersion != installedVersion ||
            installedVersion is null || binding.ProductCode is null) throw new ArgumentException("Unrecognized product.");
        string? channel = office ? officeChannel?.Invoke(binding.ProductCode, installedVersion) : binding.ReleaseChannel;
        if (channel is null)
            return new(binding, null, VersionRelation.Unknown, ObservationState.Failed, DateTimeOffset.UtcNow, null,
                null, null, "The active update channel could not be verified.");
        var doc = await client.GetAsync(feed, (bytes, _) => Parse(feed, bytes).Count > 0, token);
        string? latest = null;
        if (doc.Body is not null && doc.State is ObservationState.Fresh or ObservationState.Cached)
            Parse(feed, doc.Body).TryGetValue(channel, out latest);
        if (office && channel != officeChannel?.Invoke(binding.ProductCode, installedVersion)) latest = null;
        string? installed = office ? installedVersion : PythonVersion(binding.InstalledName ?? "", installedVersion);
        return new(binding, latest, NumericReleaseVersion.Compare(latest, installed), doc.State, doc.CheckedAt, null,
            feed, latest is null ? null : office ? OfficeGuide : PythonReleasePage(latest, channel),
            latest is null ? "The publisher did not confirm a release for this installation."
                : office ? "Microsoft lists this build for the active Office channel. Office controls rollout."
                : "Python lists this Windows release for the installed series and variant.");
    }
}
