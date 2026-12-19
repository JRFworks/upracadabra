using System.Text.Json;
using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.Providers;
public sealed class MozillaReleaseProvider(BoundedMetadataClient client) : IReleaseMetadataProvider
{
    public const string Id = "mozilla";
    public string ProviderId => Id;
    public async Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken cancellationToken)
    {
        if (binding.ProviderId != Id || binding.SourceId != "product-details.mozilla.org" || binding.PackageId is not ("firefox-stable" or "firefox-esr") || (binding.ReleaseChannel is { } channel ? channel != (binding.PackageId == "firefox-esr" ? "esr" : "stable") : binding.Channel != ""))
            throw new ArgumentException("Unreviewed Mozilla product or channel.");
        var payload = await client.GetAsync(BoundedMetadataClient.MozillaEndpoint, Admit, cancellationToken);
        var failure = new ReleaseObservation(binding, null, VersionRelation.Unknown, payload.State, payload.CheckedAt, null,
            BoundedMetadataClient.MozillaEndpoint, null, payload.Evidence);
        if (payload.Body is null) return failure;
        try
        {
            using var document = StrictMetadataJson.Parse(payload.Body); var esr = binding.PackageId == "firefox-esr";
            var version = ReadVersion(document.RootElement, esr);
            return failure with { Version = version, Relation = binding.IndependentIdentity && !binding.ComparisonSupported ? VersionRelation.Unknown : NumericReleaseVersion.Compare(version, installedVersion, esr),
                OfficialPage = new(esr ? "https://www.firefox.com/en-US/download/all/desktop-esr/" : "https://www.firefox.com/en-US/download/all/desktop-release/"),
                Evidence = payload.Evidence + (esr ? " Mozilla FIREFOX_ESR field; ESR product binding." : " Mozilla LATEST_FIREFOX_VERSION field; stable product binding.") };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        { return failure with { State = ObservationState.Failed, Evidence = "Mozilla metadata schema/channel/version rejected." }; }
    }
    private static bool Admit(ReadOnlyMemory<byte> body, DateTimeOffset checkedAt)
    {
        using var document = StrictMetadataJson.Parse(body);
        _ = ReadVersion(document.RootElement, false); _ = ReadVersion(document.RootElement, true); return true;
    }
    private static string ReadVersion(JsonElement root, bool esr)
    {
        var version = StrictMetadataJson.Text(root, esr ? "FIREFOX_ESR" : "LATEST_FIREFOX_VERSION");
        if (esr && !version.EndsWith("esr", StringComparison.Ordinal) || !NumericReleaseVersion.TryParse(version, esr, out _)) throw new JsonException("Unrecognized product release version.");
        return version;
    }
}
