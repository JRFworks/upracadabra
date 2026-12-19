using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

// These pages describe public releases. No HTML link, process name or installer
// from a response is used. The installed major version is a hard boundary.
public sealed class AdobeReleases(BoundedMetadataClient client) : IReleaseMetadataProvider
{
    public const string Id = "adobe-release-notes";
    public string ProviderId => Id;
    public static readonly Uri Instructions = new("https://helpx.adobe.com/creative-cloud/apps/manage-apps/creative-cloud-apps/check-for-app-updates.html");
    private sealed record Product(string Title, string Path, string Prefix = "version");
    private static readonly Dictionary<string,Product> Products = new()
    {
        ["LRCC"] = new("Adobe Lightroom desktop", "lightroom/desktop/introduction/release-notes"),
        ["ILST"] = new("Adobe Illustrator on desktop", "illustrator/desktop/new-features/release-notes","Illustrator"),
        ["PPRO"] = new("Adobe Premiere desktop", "premiere/desktop/whats-new/release-notes"),
        ["AME"] = new("Adobe Media Encoder", "media-encoder/desktop/introduction/release-notes"),
        ["PHSP"] = new("Adobe Photoshop on desktop", "photoshop/desktop/whats-new/photoshop-on-desktop-release-notes")
    };

    internal static Uri Endpoint(string id) => new($"https://helpx.adobe.com/{Products[id].Path}.html");
    internal static IEnumerable<string> Endpoints => Products.Keys.Select(id => Endpoint(id).AbsoluteUri);

    // Match the publisher, registry view, Adobe SAP code, product name, and
    // version-bearing registration together. A display-name match is insufficient.
    public static string? ProductCode(InstalledApp app)
    {
        if (app is not { Publisher:"Adobe Inc.", Scope:"machine", InstallerType:"exe", PackageFamilyName:null }
            || app.IdentityEvidenceIncomplete || app.ConflictingVersions || app.HasConflictingKnownChannels
            || app.Channel is not (null or "") || app.ObservedChannels.Any(x => x != "")
            || !NumericReleaseVersion.TryParse(app.InstalledVersion,false,out var version)) return null;
        var registry = app.IdentityEvidence.Where(w => w.Kind=="registry").ToArray();
        if (registry.Length!=1 || registry[0].View!="32") return null;
        var key = registry[0].Key;
        if (!key.Equals(app.ProductCode,StringComparison.OrdinalIgnoreCase) ||
            app.IdentityEvidence.Any(w => w.Name!=app.Name || w.Version!=app.InstalledVersion ||
                w.Scope!="machine" || w.Publisher!=app.Publisher ||
                !(w.Kind=="registry" || w.Kind=="winget-arp" && w.Key==@"ARP\Machine\X86\"+key))) return null;
        var id = key.Split('_')[0];
        if (id=="PHSPBETA")
            return app.Name=="Adobe Photoshop (Beta)" && key==$"{id}_{version[0]}_{version[1]}" ? id : null;
        if (key!=id+"_"+app.InstalledVersion!.Replace('.','_')) return null;
        var expected = id switch
        {
            "LRCC" => "Adobe Lightroom",
            "ILST" => $"Adobe Illustrator {version[0]+1996}",
            "PPRO" => $"Adobe Premiere Pro {version[0]+2000}",
            "AME" => $"Adobe Media Encoder {version[0]+2000}",
            "PHSP" => $"Adobe Photoshop {version[0]+1999}",
            _ => null
        };
        return expected==app.Name ? id : null;
    }

    internal static MetadataMapping? Mapping(InstalledApp app)
    {
        if (ProductCode(app) is not { } id || !Products.ContainsKey(id)) return null;
        return new("adobe",id,"",Id,"helpx.adobe.com",id,Endpoint(id));
    }

    private static MatchCollection Matches(string html, string pattern) =>
        Regex.Matches(html,pattern,RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(350));

    internal static string[] Parse(string id, ReadOnlyMemory<byte> bytes, DateTimeOffset now)
    {
        if (!Products.TryGetValue(id,out var product) || bytes.Length is 0 or > 1048576) return [];
        try
        {
            var html = new UTF8Encoding(false,true).GetString(bytes.Span);
            var canonical = Matches(html,"<link rel=\"canonical\" href=\"([^\"]+)\"\\s*/?>");
            var title = Matches(html,"<h1 class=\"page-title\">([^<]+)</h1>");
            var modified = Matches(html,"<meta name=\"lastModifiedDate\" content=\"([^\"]+)\"\\s*/?>");
            if (canonical.Count!=1 || canonical[0].Groups[1].Value!=Endpoint(id).AbsoluteUri ||
                title.Count!=1 || title[0].Groups[1].Value!=product.Title+" release notes" ||
                modified.Count!=1 || !DateTimeOffset.TryParseExact(modified[0].Groups[1].Value,
                    "yyyy-MM-dd'T'HH:mm:ss.FFF'Z'",CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var date)
                || date>now.AddDays(1) || date<now.AddMonths(-6) ||
                !html.TrimEnd().EndsWith("</html>",StringComparison.OrdinalIgnoreCase)) return [];
            // Only the dated release headings or the exact latest-release statement
            // count. Ignore archive links, scripts, feature prose and other products.
            var text = Regex.Replace(html,@"(?is)<!--.*?-->|<script\b[^>]*>.*?</script>|<style\b[^>]*>.*?</style>",
                "", RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(300));
            const string month=@"([A-Z][a-z]+ 20[0-9]{2})";
            const string number=@"([0-9]+(?:\.[0-9]+){1,3})";
            var pattern=id=="AME"
                ? @"<p>The latest "+month+@" release \(version "+number+@"\) of Adobe Media Encoder [^<]+</p>"
                : @"<h2>"+month+@" \("+product.Prefix+" "+number+@"\)</h2>";
            var hits=Matches(text,pattern);
            if (hits.Count is 0 or > 60 || id=="AME" && hits.Count!=1) return [];
            var versions=new List<string>();
            foreach(Match hit in hits)
            {
                var value=hit.Groups[2].Value;
                if (!DateTime.TryParseExact(hit.Groups[1].Value,"MMMM yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out var published)
                    || published>now.UtcDateTime || !NumericReleaseVersion.TryParse(value,false,out _)) return [];
                versions.Add(value);
            }
            return versions.ToArray();
        }
        catch (Exception ex) when (ex is DecoderFallbackException or RegexMatchTimeoutException) { return []; }
    }

    public async Task<ReleaseObservation> ObserveAsync(ProviderBinding binding,string? installedVersion,CancellationToken token)
    {
        var id=binding.PackageId;
        if (binding.ProviderId!=Id || binding.SourceId!="helpx.adobe.com" || !binding.IndependentIdentity ||
            !Products.ContainsKey(id) || binding.InstalledVersion!=installedVersion ||
            !NumericReleaseVersion.TryParse(installedVersion,false,out var installed)) throw new ArgumentException("Unrecognized Adobe product.");
        var url=Endpoint(id);
        var doc=await client.GetAsync(url,(body,at)=>Parse(id,body,at).Length>0,token);
        string? best=null;
        if (doc.Body is not null && doc.State is ObservationState.Fresh or ObservationState.Cached)
            foreach(var version in Parse(id,doc.Body,doc.CheckedAt))
                if (NumericReleaseVersion.TryParse(version,false,out var parts) && parts[0]==installed[0]
                    && (best is null || NumericReleaseVersion.Compare(version,best)==VersionRelation.Greater)) best=version;
        return new(binding,best,NumericReleaseVersion.Compare(best,installedVersion),doc.State,doc.CheckedAt,null,url,
            best is null ? null : url,best is null ? "No confirmed release on this Adobe version line." :
            "Adobe desktop release notes for this major version. Creative Cloud determines availability for this installation.");
    }
}
