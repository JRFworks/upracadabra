using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

// Fallbacks for unbound desktop registrations. The requests are identical
// across PCs. A response supplies version numbers only, never an installer.
public sealed partial class WindowsPublisherReleases
{
    public const string NvidiaApp = "nvidia-app", GHub = "logitech-ghub",
        BuildTools = "visual-studio-build-tools", Resolve = "davinci-resolve", WindowsSdk = "windows-sdk";
    internal const int CombinedLimit = 2 * 1024 * 1024;
    internal static readonly Uri ResolveFeed = new("https://www.blackmagicdesign.com/api/support/us/downloads.json");
    // Public software category on Logitech's G HUB download page.
    private const string SoftwareLabel = "websoftware=01M904DJQSPSPDXN7M5ZJEMPZ7";
    private sealed record Listing(Uri Feed, Uri Page);
    private static readonly Uri NvidiaPage = new("https://www.nvidia.com/en-us/software/nvidia-app/");
    private static readonly Uri StudioHistory = new("https://learn.microsoft.com/en-us/visualstudio/releases/2026/release-history");
    private static readonly Uri SdkDownloads = new("https://learn.microsoft.com/en-us/windows/apps/windows-sdk/downloads");
    private static readonly Dictionary<string, Listing> Listings = new(StringComparer.Ordinal)
    {
        [WindowsSdk] = new(SdkDownloads, SdkDownloads),
        [NvidiaApp] = new(NvidiaPage, NvidiaPage),
        [GHub] = new(new("https://support.logi.com/api/v2/help_center/en-us/articles.json?label_names=webcontent=productdownload," +
            SoftwareLabel + "&sort_by=created_at&sort_order=desc&per_page=10"),
            new("https://support.logi.com/hc/en-us/articles/360025298133-Logitech-G-HUB")),
        [BuildTools] = new(StudioHistory, new("https://learn.microsoft.com/en-us/visualstudio/install/update-visual-studio")),
        [Resolve] = new(ResolveFeed, new("https://www.blackmagicdesign.com/support/family/davinci-resolve-and-fusion"))
    };
    internal static IEnumerable<string> ListingEndpoints => Listings.Values.Select(x => x.Feed.AbsoluteUri);
    internal static bool IsListingPage(Uri url) => url == NvidiaPage || url == StudioHistory || url == SdkDownloads;

    // The caller already matched the registry and WinGet ARP witnesses to
    // the same key, name, publisher, installed version, scope and registry view.
    private static MetadataMapping? DesktopListing(InstalledApp app, InstalledIdentityEvidence key)
    {
        if (app.Architecture is not (null or "x64") || app.InstalledVersion is not { } raw) return null;
        var guid = Guid.TryParseExact(key.Key, "B", out var product) && product != Guid.Empty;
        var parts = NumericReleaseVersion.TryParse(raw, false, out var values) ? values : [];
        var id = (app.Name, app.Publisher, app.InstallerType, key.View) switch
        {
            ("Logitech G HUB", "Logitech", "exe", "64") when guid && parts is [>= 2020 and <= 2099, _, > 0] => GHub,
            (_, "NVIDIA Corporation", "exe", "64") when app.Name == "NVIDIA App " + raw && parts is [11, _, _, > 0]
                && key.Key.EndsWith("_Display.NvApp", StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(key.Key[..^"_Display.NvApp".Length], "B", out var driver) && driver != Guid.Empty => NvidiaApp,
            (_, "Microsoft Corporation", "exe", "32") when guid && SdkVersion(raw) is { } sdk &&
                app.Name == "Windows Software Development Kit - Windows " + sdk => WindowsSdk,
            ("Visual Studio Build Tools 2026", "Microsoft Corporation", "exe", "32") when parts is [18, _, _]
                && key.Key.Length == 8 && key.Key.All(char.IsAsciiHexDigit) => BuildTools,
            ("DaVinci Resolve" or "DaVinci Resolve Studio", "Blackmagic Design", "msi", "64")
                when guid && ResolveVersion(raw) is not null => Resolve,
            _ => null
        };
        if (id is null) return null;
        var source = Listings[id];
        return new(id, id, "stable", Id, source.Feed.Host, id, source.Page);
    }

    private async Task<ReleaseObservation> ObserveListingAsync(ProviderBinding binding, string? installed,
        Listing source, CancellationToken token)
    {
        var id = binding.PackageId;
        if (binding is not { ProviderId: Id, IndependentIdentity: true, ComparisonSupported: true,
            ReleaseChannel: "stable", Scope: "machine", ProductCode: { } code }
            || binding.SourceId != source.Feed.Host || installed is null || binding.InstalledVersion != installed)
            throw new ArgumentException("Unrecognized publisher listing.");
        if (id == BuildTools && stableBuildTools?.Invoke(code, installed) != true)
            return new(binding, null, VersionRelation.Unknown, ObservationState.Failed, DateTimeOffset.UtcNow,
                null, null, null, "Visual Studio Setup did not confirm the Stable channel.");

        Dictionary<string,string>? releases = null;
        var doc = await client.GetAsync(source.Feed, (bytes, at) =>
            (releases = ParseListing(id, bytes, at)).Count != 0, token);
        string? latest = null;
        if (doc.Body is not null && doc.State is ObservationState.Fresh or ObservationState.Cached)
        {
            releases ??= ParseListing(id, doc.Body, doc.CheckedAt);
            var key = id switch
            {
                Resolve => ResolveBuild(installed)?.ToString(),
                WindowsSdk => installed,
                _ => "stable"
            };
            if (key is not null) releases.TryGetValue(key, out latest);
        }
        if (id == BuildTools && latest is not null && stableBuildTools?.Invoke(code, installed) != true)
            latest = null;
        var comparison = NumericReleaseVersion.Compare(latest, ListingVersion(id, installed));
        return new(binding, latest, comparison, doc.State, doc.CheckedAt, null, source.Feed,
            latest is null ? null : source.Page,
            latest is null ? "No matching Windows release was verified." :
                id == WindowsSdk ? "Installed and latest SDK builds in the same Windows SDK release series." :
                id == Resolve ? "Matching Windows releases for this major version in both Resolve editions." :
                "Stable Windows release from the publisher's catalog.")
        {
            LocalSetupVerified = !AppUpdates.UpdateDistribution.IsStore && comparison == VersionRelation.Greater
                && id is BuildTools or NvidiaApp && localSetup?.Invoke(binding) == true
        };
    }

    // A review requires the exact, still-current installation and independent
    // publisher observation. The launcher repeats the machine checks at use.
    public static ReleaseObservation? IndividualSetup(AppRow row, DateTimeOffset now)
    {
        if (AppUpdates.UpdateDistribution.IsStore || row.IsStale || row.Status != AppStatus.UpdateAvailable
            || row.FollowUp != PreviousUpdate.None || row.OwnRelease is not null || row.SharedOfficeUpdate
            || row.SharedRuntimeListedSeparately || row.Catalog.IdentityConflict
            || row.Catalog is not { NativeBinding: null, VendorTarget: null, PythonSetup: null,
                Latest: null, Confidence: MatchConfidence.None, Outcome: CheckOutcome.Unmatched,
                DisplayLatest: { State: ObservationState.Fresh, LocalSetupVerified: true, Relation: VersionRelation.Greater, Version: { } version,
                    Binding: { ProviderId: Id, PackageId: BuildTools or NvidiaApp, ReleaseChannel: "stable",
                        IndependentIdentity: true, ComparisonSupported: true, ProductCode: not null } binding } release }
            || !release.IsFresh(now) || !binding.Binds(row.Installed)
            || Store.StorePreferencePolicy.GetOpinion(row, now) is Store.StoreCheckOutcome.Current or Store.StoreCheckOutcome.UpdateAvailable
            || Mapping(row.Installed) is not { } mapping || mapping.PackageId != binding.PackageId
            || binding.SourceId != mapping.SourceId || release.OfficialPage != mapping.OfficialPage
            || release.MetadataUri != Listings[binding.PackageId].Feed
            || !NumericReleaseVersion.TryParse(version, false, out var parts)
            || (binding.PackageId == NvidiaApp ? parts is not [11, _, _, > 0] : parts is not [18, _, _])
            || NumericReleaseVersion.Compare(version, row.Installed.InstalledVersion) != VersionRelation.Greater
            || ProviderPagePolicy.GetAction(row, now, x => x == release) is null) return null;
        return release;
    }

    public static async Task<bool> RecheckSetupAsync(ReleaseObservation reviewed,
        Func<string, string, bool> stableBuildTools, CancellationToken token)
    {
        if (reviewed.Binding.PackageId is not (BuildTools or NvidiaApp)) return false;
        using var fresh = BoundedMetadataClient.ForDesktopCatalogs();
        var provider = new WindowsPublisherReleases(fresh, stableBuildTools: stableBuildTools);
        var current = await provider.ObserveAsync(reviewed.Binding, reviewed.Binding.InstalledVersion, token);
        return current is { State: ObservationState.Fresh, Relation: VersionRelation.Greater }
            && current.Version == reviewed.Version && current.MetadataUri == reviewed.MetadataUri;
    }

    internal static Dictionary<string,string> ParseListing(string id, ReadOnlyMemory<byte> body, DateTimeOffset now)
    {
        if (!Listings.TryGetValue(id, out var source) || body.IsEmpty ||
            body.Length > (id == Resolve ? CombinedLimit : 1048576)) return [];
        try
        {
            if (id == Resolve) return Blackmagic(body, now);
            if (id == GHub) return Logitech(body, now);
            var html = new UTF8Encoding(false, true).GetString(body.Span);
            if (!html.TrimEnd().EndsWith("</html>", StringComparison.OrdinalIgnoreCase)) return [];
            var text = Regex.Replace(html, @"(?is)<!--.*?-->|<script\b[^>]*>.*?</script>|<style\b[^>]*>.*?</style>",
                "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300));
            var canonical = Matches(text, """<link rel="canonical" href="([^"]+)"\s*/?>""");
            if (canonical.Count != 1 || canonical[0].Groups[1].Value != source.Feed.AbsoluteUri) return [];
            if (id == WindowsSdk) return SdkReleases(text, now);
            string? version = id == NvidiaApp ? Nvidia(text) : Studio(text, now);
            return version is null ? [] : new() { ["stable"] = version };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or
            FormatException or DecoderFallbackException or RegexMatchTimeoutException or OverflowException)
        {
            return [];
        }
    }

    private static MatchCollection Matches(string text, string pattern) =>
        Regex.Matches(text, pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(350));

    private static string? Nvidia(string text)
    {
        if (!text.Contains("<title>Download NVIDIA App for Gamers and Creators | NVIDIA</title>", StringComparison.Ordinal)) return null;
        // Read only the version repeated in the official Windows x64 button.
        // Ignore the separate ARM64 button, drivers and release highlight prose.
        const string number = @"(11\.[0-9]+\.[0-9]+\.[0-9]+)";
        var hits = Matches(text, @"<a\s+class=""cmp-teaser__action-link nv-teaser-button\s*""[^<>]*\shref=""https://us\.download\.nvidia\.com/nvapp/client/" +
            number + "/x64/NVIDIA_app_v" + number + @"_x64\.exe"">\s*Windows\s*</a>");
        if (hits.Count != 1) return null;
        var version = hits[0].Groups[1].Value;
        return version == hits[0].Groups[2].Value && NumericReleaseVersion.TryParse(version, false, out _) ? version : null;
    }

    public static string? ListingVersion(string id, string? raw) => id switch
    {
        Resolve => ResolveVersion(raw),
        WindowsSdk => SdkVersion(raw),
        _ => raw
    };

    // The Windows SDK bootstrapper uses 10.1 in DisplayVersion. The release
    // name and the published table use 10.0 with the same build and revision.
    private static string? SdkVersion(string? raw) => Version.TryParse(raw, out var build) &&
        build is { Major: 10, Minor: 1, Build: 26100 or 28000, Revision: > 0 } && build.ToString() == raw
            ? new Version(10, 0, build.Build, build.Revision).ToString() : null;

    private static Dictionary<string,string> SdkReleases(string text, DateTimeOffset now)
    {
        if (!text.Contains("<title>Windows SDK downloads - Windows apps | Microsoft Learn</title>", StringComparison.Ordinal)) return [];
        var result = new Dictionary<string,string>();
        var preview = text.IndexOf("<h2 id=\"preview-releases\">", StringComparison.Ordinal);
        if (preview < 0) return [];
        var supported = text[..preview];
        foreach (var line in new[] { "26100", "28000" })
        {
            var heading = $"<h2 id=\"windows-11--{line}-versions\">Windows 11 — {line} versions</h2>";
            var start = supported.IndexOf(heading, StringComparison.Ordinal);
            if (start < 0 || start != supported.LastIndexOf(heading, StringComparison.Ordinal)) continue;
            var end = supported.IndexOf("</table>", start, StringComparison.Ordinal);
            if (end < 0) continue;
            var table = supported[start..end];
            var rows = Matches(table, @"<tr>\s*<td><strong>Windows SDK for Windows 11 \(10\.0\." + line +
                @"\.([1-9][0-9]*)\)</strong> <br> ([A-Za-z]+ [0-9]{4}) <br> <a href=""release-notes#build-100" + line +
                @"([0-9]+)"" data-linktype=""relative-path"">Release notes</a></td>\s*<td><a href=""(?:https:)?//go\.microsoft\.com/fwlink/\?linkid=[0-9]+"" data-linktype=""external"">Installer</a>[^<]*<br> <a href=""(?:https:)?//go\.microsoft\.com/fwlink/\?linkid=[0-9]+"" data-linktype=""external"">ISO</a></td>\s*</tr>");
            if (rows.Count == 0 || Matches(table, "<tr>").Count != rows.Count + 1) continue;
            var revisions = new HashSet<int>();
            foreach (Match row in rows)
            {
                if (row.Groups[1].Value != row.Groups[3].Value || !int.TryParse(row.Groups[1].Value, out var revision) ||
                    !revisions.Add(revision) || !DateTime.TryParseExact(row.Groups[2].Value, "MMMM yyyy", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var published) || published > now.UtcDateTime) return [];
            }
            var latest = $"10.0.{line}.{revisions.Max()}";
            foreach (var revision in revisions) result[$"10.1.{line}.{revision}"] = latest;
        }
        return result;
    }

    private static string? Studio(string text, DateTimeOffset now)
    {
        if (!text.Contains("<strong>Visual Studio Release History</strong>", StringComparison.Ordinal)) return null;
        var rows = Matches(text, @"<tr>\s*<td>Stable</td>\s*<td>(18\.[0-9]+\.[0-9]+)</td>\s*<td>([^<]+)</td>\s*<td>([^\r\n]+)</td>\s*<td>[0-9]+\.[0-9]+</td>\s*</tr>");
        if (rows.Count == 0 || Matches(text, "<td>Stable</td>").Count != rows.Count) return null;
        Version? latest = null;
        foreach (Match row in rows)
        {
            var version = row.Groups[1].Value;
            if (!DateTime.TryParseExact(row.Groups[2].Value, "MMMM d, yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || date > now.UtcDateTime ||
                !Version.TryParse(version, out var release) || release.ToString() != version ||
                Matches(row.Groups[3].Value, @"<a href=""https://download\.visualstudio\.microsoft\.com/download/pr/" +
                    @"[a-fA-F0-9-]+/[a-fA-F0-9]+/vs_BuildTools\.exe"" data-linktype=""external"">Build Tools</a>").Count != 1)
                return null;
            if (latest is null || release > latest) latest = release;
        }
        return latest?.ToString();
    }

    private static Dictionary<string,string> Logitech(ReadOnlyMemory<byte> bytes, DateTimeOffset now)
    {
        using var doc = StrictMetadataJson.Parse(bytes);
        var root = doc.RootElement;
        var articles = root.GetProperty("articles");
        if (root.GetProperty("page").GetInt32() != 1 || articles.GetArrayLength() is < 1 or > 10 ||
            StrictMetadataJson.Text(root, "sort_by") != "created_at" || StrictMetadataJson.Text(root, "sort_order") != "desc") return [];
        string? latest = null;
        DateTime newest = default;
        foreach (var article in articles.EnumerateArray())
        {
            var tags = article.GetProperty("label_names").EnumerateArray().Select(x => x.GetString()).ToHashSet();
            if (!tags.Contains("webos=windows-Windows-11") && !tags.Contains("webos=windows-Windows-10")) continue;
            if (!tags.Contains(SoftwareLabel) || !tags.Contains("webcontent=productdownload") ||
                article.GetProperty("draft").ValueKind != JsonValueKind.False ||
                StrictMetadataJson.Text(article, "title") != "Logitech G HUB" || StrictMetadataJson.Text(article, "locale") != "en-us" ||
                StrictMetadataJson.Text(article, "html_url") != $"https://support.logi.com/hc/en-us/articles/{article.GetProperty("id").GetInt64()}-Logitech-G-HUB") return [];
            // Require a shared Windows 10/11 stable download. A separate OS
            // channel must be reviewed before it can be compared.
            if (!tags.Contains("webos=windows-Windows-11") || !tags.Contains("webos=windows-Windows-10")) return [];
            var body = StrictMetadataJson.Text(article, "body");
            var fields = Matches(body, @"<b><span>Software Version: </span></b>(20[0-9]{2}\.[0-9]+\.[0-9]+)</li>\s*<li>\s*" +
                @"<b><span>Last Update: </span></b>([0-9-]+)</li>\s*<li>\s*<b><span>OS: </span></b>Windows 10, Windows 11</li>");
            if (fields.Count != 1 || Matches(body, "Software Version:").Count != 1 ||
                !DateTime.TryParseExact(fields[0].Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                date > now.UtcDateTime || !NumericReleaseVersion.TryParse(fields[0].Groups[1].Value, false, out _)) return [];
            var version = fields[0].Groups[1].Value;
            if (date == newest && version != latest) return [];
            if (date > newest) (newest, latest) = (date, version);
        }
        return latest is not null && newest >= now.UtcDateTime.AddMonths(-12) ? new() { ["stable"] = latest } : [];
    }

    // Windows packs the patch and a zero-padded build together. Also accept
    // the older zero-prefixed patch spelling. The catalog must confirm the
    // precise four-part build in both editions before suggesting an update.
    public static string? ResolveVersion(string? installed) => ResolveBuild(installed)?.ToString(3);

    public static Version? ResolveBuild(string? installed)
    {
        if (installed is null || installed.Length > 16) return null;
        var hits = Matches(installed, @"\A([1-9][0-9])\.(0|[1-9][0-9]?)\.(?:(0|[1-9][0-9]?)0|0([1-9]))([0-9]{3})\z");
        if (hits.Count != 1) return null;
        var part = hits[0].Groups;
        int Number(int index) => int.Parse(part[index].Value, CultureInfo.InvariantCulture);
        return Number(5) == 0 ? null : new Version(Number(1), Number(2), Number(part[3].Success ? 3 : 4), Number(5));
    }

    private static Dictionary<string,string> Blackmagic(ReadOnlyMemory<byte> bytes, DateTimeOffset now)
    {
        using var doc = StrictMetadataJson.Parse(bytes);
        var list = doc.RootElement.GetProperty("downloads");
        if (list.GetArrayLength() is < 1 or > 4096) return [];
        var incomplete = new HashSet<int>();
        var stable = new HashSet<(bool Studio, Version Version, int Build)>();
        foreach (var item in list.EnumerateArray())
        {
            if (!item.TryGetProperty("urls", out var urls) || !urls.TryGetProperty("Windows", out var windows)) continue;
            foreach (var file in windows.EnumerateArray())
            {
                if (!file.TryGetProperty("product", out var product) ||
                    product.GetString() is not ("davinci-resolve" or "davinci-resolve-studio") ||
                    file.GetProperty("beta").GetInt32() != 255) continue;
                bool studio = product.GetString() == "davinci-resolve-studio";
                int major = file.GetProperty("major").GetInt32(), minor = file.GetProperty("minor").GetInt32(),
                    patch = file.GetProperty("releaseNum").GetInt32(), build = file.GetProperty("buildNum").GetInt32();
                if (major is < 19 or > 99) continue;
                var title = (studio ? "DaVinci Resolve Studio " : "DaVinci Resolve ") + major;
                var download = title + "." + minor + (patch != 0 ? "." + patch : "");
                var name = StrictMetadataJson.Text(item, "name");
                var date = item.GetProperty("numericDate").GetInt64();
                if (minor is < 0 or > 99 || patch is < 0 or > 99 || build is < 1 or > 999 ||
                    StrictMetadataJson.Text(item, "type") != "Product Release" ||
                    StrictMetadataJson.Text(item, "typeDisplay") != "Software Update" ||
                    StrictMetadataJson.Text(item, "id") != StrictMetadataJson.Text(file, "releaseId") ||
                    !Guid.TryParseExact(StrictMetadataJson.Text(file, "releaseId"), "N", out var id) || id == Guid.Empty ||
                    date <= 0 || date > now.ToUnixTimeMilliseconds() ||
                    StrictMetadataJson.Text(file, "downloadTitle") != download ||
                    (name != download && name != download + " Update" && !(minor == 0 && patch == 0 && name == title)))
                {
                    incomplete.Add(major);
                    continue;
                }
                stable.Add((studio, new(major, minor, patch), build));
            }
        }
        var result = new Dictionary<string,string>();
        // Shared MSI branding can conceal the edition. Both catalogs must
        // agree on the installed build and newest patch within that major.
        foreach (var series in stable.GroupBy(x => x.Version.Major))
        {
            var free = series.Where(x => !x.Studio).Max(x => x.Version);
            var studio = series.Where(x => x.Studio).Max(x => x.Version);
            if (incomplete.Contains(series.Key) || free is null || free != studio ||
                series.Where(x => x.Version == free).Select(x => x.Build).Distinct().Count() != 1) continue;
            foreach (var entry in series.Where(x => !x.Studio && stable.Contains((true, x.Version, x.Build))))
            {
                var release = entry.Version;
                result[new Version(release.Major, release.Minor, release.Build, entry.Build).ToString()] = free.ToString();
            }
        }
        return result;
    }
}
