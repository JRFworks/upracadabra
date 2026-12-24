using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.Catalog;

public enum MatchConfidence { None, Ambiguous, High }
public enum CheckOutcome { Success, Unmatched, Ambiguous, Failed, NotChecked }
public enum AppStatus { UpdateAvailable, NoNewerCatalogVersion, InstalledNewer, Unmatched, Ambiguous, UnknownVersion, CheckFailed, NotChecked, NoNewerDownload }
public enum DownloadKind { Installer, OfficialPage, StorePage, Unavailable }
public sealed record DownloadLink(DownloadKind Kind, Uri? Uri, string Reason);
public sealed record InstallationFacts(string Architecture, string Scope, string InstallerType, string Evidence);
public sealed record RuntimeDownload(string Architecture, string? Version, DateTimeOffset CheckedAt);
public interface IRuntimeDownloadSource
{
    Task<RuntimeDownload> ReadRuntimeDownloadAsync(string architecture, CancellationToken token);
}
public sealed record CatalogResult(MatchConfidence Confidence, CheckOutcome Outcome, ReleaseMetadata? Latest,
    VersionRelation Relation, DateTimeOffset CheckedAt, string Evidence)
{
    // Presentation hint for this scan. Launch always requires new local evidence.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LocalAppVerified { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Upracadabra.Core.AppUpdates.PythonSetupProof? PythonSetup { get; init; }
    public Upracadabra.Core.AppUpdates.FirefoxVendorTarget? VendorTarget { get; init; }
    public InstalledCopyAssessment? InstalledCopy { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public InstalledServicingAssessment? Servicing { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public RuntimeDownload? RuntimeDownload { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Upracadabra.Core.Store.StoreAssessment? Store { get; init; }
    public bool InstalledCopyUnresolved => InstalledCopy is { State: not InstalledCopyState.Exact };
    public Upracadabra.Core.AppUpdates.NativeUpdateTargetProof? NativeTargetProof { get; init; }
    public bool CandidatesComparable { get; init; } = true;
    public bool IdentityConflict { get; init; }
    public ProviderBinding? NativeBinding { get; init; }
    public IReadOnlyList<ReleaseObservation> Observations { get; init; } = [];
    public ReleaseObservation? DisplayLatest { get; init; }
    public IReadOnlyList<OfficialPageAction> OfficialPageActions { get; init; } = [];
    public Uri? ProductPage {get;init;}
    public DownloadLink Link { get; init; } = new(DownloadKind.Unavailable, null, "No verified installer metadata.");
}
public interface ICatalogResolver { Task<CatalogResult> ResolveAsync(InstalledApp installed, CancellationToken cancellationToken); }
public interface IReadOnlyCatalog
{
    Task<InstalledServicingAssessment?> AssessServicingAsync(InstalledApp app, string sourceId, string packageId, CancellationToken cancellationToken) => Task.FromResult<InstalledServicingAssessment?>(null);
    Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app, string sourceId, string packageId, CancellationToken cancellationToken) => Task.FromResult<InstalledCopyAssessment?>(null);
    Task<IReadOnlyList<string>> FindIdentityAsync(string? productCode, string? packageFamilyName, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string sourceId, string packageId, string architecture, CancellationToken cancellationToken);
    VersionRelation CompareVersions(ReleaseMetadata candidate, string installedVersion);
    Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata candidate, string scope, string installerType, CancellationToken cancellationToken);
    Task<InstallationFacts?> ResolveInstallationFactsAsync(InstalledApp app, IReadOnlyList<ReleaseMetadata> releases, CancellationToken cancellationToken) => Task.FromResult<InstallationFacts?>(null);
    Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken cancellationToken) => Task.FromResult<Uri?>(null);
    Task<Uri?> GetProductPageAsync(ReleaseMetadata release,CancellationToken cancellationToken)=>Task.FromResult<Uri?>(null);
}
public enum PreviousUpdate { None, ReviewIndividually, Restart }
public sealed record AppRow(InstalledApp Installed, CatalogResult Catalog, AppStatus Status, bool IsStale)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Updates.OwnReleaseObservation? OwnRelease { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public PreviousUpdate FollowUp { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<RelatedRegistration> Related { get; init; } = [];
    // Computed for the current inventory view only. Never persisted or used to redirect an update.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? FrameworkRelease { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SharedRuntimeReason { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SharedRuntimeListedSeparately => SharedRuntimeReason is not null;
    [System.Text.Json.Serialization.JsonIgnore]
    public string? InstallationLabel { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SharedOfficeUpdate { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> OfficeProducts { get; init; } = [];
    public bool NoCompatibleInstaller => Catalog.Latest?.IsApplicable == false;
}
public sealed record RelatedRegistration(AppRow Row, bool OtherVersion);
// Display associations never modify provider bindings, give authority to
// install or remove a registration from the scan.
public sealed record InventoryLink(string OwnerKey, string MemberKey, bool OtherVersion);
public sealed record AppSnapshot(IReadOnlyList<AppRow> Rows, IReadOnlyList<string> CoverageWarnings,
    DateTimeOffset StartedAt, DateTimeOffset CompletedAt, bool Complete)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<InventoryLink> InventoryLinks { get; init; } = [];
    // Presentation only. A scan must establish its own InventoryLinks.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<InventoryLink> SavedGroups { get; internal init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Store.StoreListSummary? StoreList { get; init; }
}
