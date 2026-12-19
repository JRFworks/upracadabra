using System.Text.Json;
using System.Globalization;
using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.Providers;
public sealed class GitHubReleaseProvider(BoundedMetadataClient client) : IReleaseMetadataProvider
{
    public const string Id = "github-releases";
    public string ProviderId => Id;
    private static readonly IReadOnlyDictionary<string,string> Pages=new Dictionary<string,string>(StringComparer.Ordinal){
        ["keepassxreboot/keepassxc"]="https://keepassxc.org/download/",["notepad-plus-plus/notepad-plus-plus"]="https://notepad-plus-plus.org/downloads/",
        ["microsoft/PowerToys"]="https://learn.microsoft.com/en-us/windows/powertoys/install",
        ["PowerShell/PowerShell"]="https://learn.microsoft.com/en-us/powershell/scripting/install/install-powershell-on-windows"};
    public async Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken cancellationToken)
    {
        if (binding.ProviderId != Id || binding.SourceId != "github.com" || !Pages.ContainsKey(binding.PackageId) || (binding.ReleaseChannel is { } channel ? channel != "stable" : binding.Channel != ""))
            throw new ArgumentException("Unreviewed GitHub repository or channel.");
        var endpoint = new Uri($"https://api.github.com/repos/{binding.PackageId}/releases/latest");
        var payload = await client.GetAsync(endpoint, (body, checkedAt) => {
            using var document = StrictMetadataJson.Parse(body); _ = ReadRelease(document.RootElement, binding.PackageId, checkedAt); return true;
        }, cancellationToken);
        var failure = new ReleaseObservation(binding, null, VersionRelation.Unknown, payload.State, payload.CheckedAt, null, endpoint, null, payload.Evidence);
        if (payload.Body is null) return failure;
        try
        {
            using var document = StrictMetadataJson.Parse(payload.Body); var root = document.RootElement;
            var (version, published) = ReadRelease(root, binding.PackageId, payload.CheckedAt);
            return failure with { Version = version, Relation = binding.IndependentIdentity && !binding.ComparisonSupported ? VersionRelation.Unknown : NumericReleaseVersion.Compare(version, installedVersion), PublishedAt = published,
                OfficialPage = new(Pages[binding.PackageId]),
                Evidence = payload.Evidence + " Stable release/tag and fixed repository validated; assets are not acquisition authority." };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return failure with { State = ObservationState.Failed, Evidence = "GitHub release repository/schema/channel/version rejected." }; }
    }
    private static (string Version, DateTimeOffset PublishedAt) ReadRelease(JsonElement root, string packageId, DateTimeOffset checkedAt)
    {
        var tag = StrictMetadataJson.Text(root, "tag_name"); var version = tag.StartsWith('v') ? tag[1..] : tag;
        if (!NumericReleaseVersion.TryParse(version, false, out _)) throw new JsonException("Invalid release version.");
        return (version, ValidatePublication(root, packageId, tag, checkedAt));
    }
    internal static DateTimeOffset ValidatePublication(JsonElement root, string packageId, string tag, DateTimeOffset checkedAt)
    {
        if (root.GetProperty("draft").ValueKind != JsonValueKind.False || root.GetProperty("prerelease").ValueKind != JsonValueKind.False
            || !root.GetProperty("id").TryGetInt64(out var releaseId) || releaseId <= 0
            || StrictMetadataJson.Text(root, "url") != $"https://api.github.com/repos/{packageId}/releases/{releaseId}"
            || StrictMetadataJson.Text(root, "html_url") != $"https://github.com/{packageId}/releases/tag/{tag}")
            throw new JsonException("Release is not a stable release from the fixed repository.");
        if (!DateTimeOffset.TryParse(StrictMetadataJson.Text(root, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var published) || published > checkedAt)
            throw new JsonException("Release publication timestamp invalid.");
        return published;
    }
}
