using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

public sealed record ProviderBinding(string ProviderId, string SourceId, string PackageId, string? Channel,
    string InstalledIdentity, string? Scope, string? Architecture, string? ProductCode, string? PackageFamilyName)
{
    // Channel above remains the ORIGINAL installed snapshot channel for Binds.
    public string? ReleaseChannel { get; init; }
    public bool IndependentIdentity { get; init; }
    public bool BindIdentityEvidence { get; init; }
    public InstalledInstanceCorrelation? InstanceCorrelation { get; init; }
    public bool ComparisonSupported { get; init; }
    public string? InstalledName { get; init; }
    public string? InstalledPublisher { get; init; }
    private IReadOnlyList<string> observedChannels = Array.Empty<string>();
    public IReadOnlyList<string> ObservedChannels
    {
        get => observedChannels;
        init => observedChannels = InstalledIdentityEvidence.CopyChannels(value);
    }
    private IReadOnlyList<InstalledIdentityEvidence> identityEvidence = Array.Empty<InstalledIdentityEvidence>();
    public IReadOnlyList<InstalledIdentityEvidence> IdentityEvidence
    {
        get => identityEvidence;
        init => identityEvidence = InstalledIdentityEvidence.Copy(value);
    }
    public string? InstalledVersion { get; init; }
    public bool Binds(InstalledApp app) => InstalledIdentity == app.Identity && Scope == app.Scope && Architecture == app.Architecture
        && ProductCode == app.ProductCode && PackageFamilyName == app.PackageFamilyName && Channel == app.Channel && InstalledVersion == app.InstalledVersion
        && InstanceCorrelation == app.InstanceCorrelation
        && (!(IndependentIdentity || BindIdentityEvidence) || !app.IdentityEvidenceIncomplete && (!IndependentIdentity || !app.ConflictingVersions)
            && InstalledName == app.Name && InstalledPublisher == app.Publisher
            && IdentityEvidence.SequenceEqual(app.IdentityEvidence) && ObservedChannels.SequenceEqual(app.ObservedChannels));
}
public enum ObservationState { Fresh, Cached, Stale, Failed, RateLimited }
public sealed record ReleaseObservation(ProviderBinding Binding, string? Version, VersionRelation Relation,
    ObservationState State, DateTimeOffset CheckedAt, DateTimeOffset? PublishedAt, Uri? MetadataUri,
    Uri? OfficialPage, string Evidence)
{
    // A local scan can offer a separate review. Persisted inventory and feed
    // data must never grant the ability to launch a publisher's installer.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LocalSetupVerified { get; init; }
    public bool IsFresh(DateTimeOffset now) => State is ObservationState.Fresh or ObservationState.Cached
        && CheckedAt <= now && now - CheckedAt <= TimeSpan.FromHours(6);
}
public sealed record OfficialPageAction(ProviderBinding Binding, Uri Page, DateTimeOffset CheckedAt, string Evidence);
public sealed record MetadataMapping(string NativeSourceId, string NativePackageId, string NativeChannel,
    string ProviderId, string SourceId, string PackageId, Uri OfficialPage);
public interface IReleaseMetadataProvider
{
    string ProviderId { get; }
    Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken cancellationToken);
}
public interface ICatalogResolverWithSourceIsolation : ICatalogResolver
{
    Task<CatalogResult> ResolveAfterSourceFailureAsync(InstalledApp installed, CancellationToken cancellationToken);
}
public interface ICatalogRefreshLifecycle
{
    void BeginRefresh(CancellationToken cancellationToken);
}
public interface IProgressCatalogResolver : ICatalogResolverWithSourceIsolation
{
    Task<CatalogResult> ResolveWithProgressAsync(InstalledApp installed, bool nativeSourceAvailable,
        IProgress<CatalogResult> progress, CancellationToken cancellationToken);
}
