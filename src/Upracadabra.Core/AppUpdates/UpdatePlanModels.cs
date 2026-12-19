using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.AppUpdates;

public enum UpdateAdapterKind { WinGet, Scoop, Chocolatey, Vendor }
public enum ReleaseAuthority { OfficialVendor, CommunityCatalog, CommunityReport, Unverified }
public enum UpdateOwnershipState { NoSupportedManager, Managed, Unknown, Conflict }
public enum UpdateExecutionAuthority { NativeInstalledBinding, ExistingManagerOwnership, SupportedMigration, VendorSameInstallation }
public enum UpdatePlanProbeState { Eligible, Unavailable, NotApplicable, NotOwned, RequiresConsent, CompatibilityReviewRequired, Indeterminate, Failed }
public enum UpdatePlanOutcome { Ready, RequiresConsent, CompatibilityReviewRequired, NoEligibleRoute, ReconciliationRequired }
public enum UpdateAttemptState { NotStarted, MayHaveChangedInstallation }
public enum UpdateVersionKind { SoftwareProduct, NativePackage }
public enum UpdatePlanConsentKind { Source, Package }

// Product releases and manager package versions are deliberately distinct.
public sealed record UpdateProductGoal(string ProductId, string Version, string Channel, ReleaseAuthority Authority)
{ public UpdateVersionKind VersionKind { get; init; } = UpdateVersionKind.SoftwareProduct; }
public sealed record UpdateOwnershipEvidence(UpdateOwnershipState State, string SnapshotFingerprint,
    DateTimeOffset CheckedAt, string? AdapterId = null, string? SourceId = null, string? PackageId = null);
public sealed record UpdatePlanCandidate(string AdapterId, string SnapshotFingerprint, UpdateProductGoal Goal,
    string SourceId, string PackageId, string PackageVersion, string InstalledProductVersion,
    string? Scope, string? Architecture, VersionRelation Relation, UpdateExecutionAuthority ExecutionAuthority,
    DateTimeOffset CheckedAt)
{ [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public FirefoxVendorReceipt? VendorReceipt { get; init; } }
public sealed record UpdatePlanConsentDetails(string AdapterId, string SnapshotFingerprint, UpdateProductGoal Goal,
    string SourceId, string PackageId, UpdatePlanConsentKind Kind, IReadOnlyList<UpdateAgreement> Terms, DateTimeOffset CheckedAt);
public sealed record UpdatePlanProbe(UpdatePlanProbeState State, string Reason,
    UpdatePlanCandidate? Candidate = null)
{
    public UpdatePlanCandidate? AlternativeTarget { get; init; }
    public UpdatePlanConsentDetails? Consent { get; init; }
    public AppUpdatePreparationFailure? PreparationFailure { get; init; }
    public CompatibilityDecision? Compatibility { get; init; }
}
public sealed record UpdatePlanAttempt(string AdapterId, UpdateAdapterKind Kind, UpdatePlanProbeState State, string Reason)
{ public AppUpdatePreparationFailure? PreparationFailure { get; init; } }
public sealed record UpdatePlanResult(UpdatePlanOutcome Outcome, UpdatePlanCandidate? Candidate,
    IReadOnlyList<UpdatePlanAttempt> Attempts)
{
    public CompatibilityDecision? Compatibility { get; init; }
    public IReadOnlyList<UpdatePlanCandidate> Alternatives { get; init; } = [];
    public UpdatePlanConsentDetails? Consent { get; init; }
}

public sealed class UpdatePlanningRequest
{
    public UpdatePlanningRequest(InstalledApp installed, UpdateProductGoal goal, UpdateOwnershipEvidence ownership,
        UpdateAttemptState priorAttempt = UpdateAttemptState.NotStarted)
    {
        // Freeze mutable collection inputs before any adapter sees the request.
        Installed = installed with { Origins = Array.AsReadOnly(installed.Origins.ToArray()),
            ObservedVersions = Array.AsReadOnly(installed.ObservedVersions.ToArray()) };
        Goal = goal; Ownership = ownership; PriorAttempt = priorAttempt;
        SnapshotFingerprint = Fingerprint(Installed);
    }
    public InstalledApp Installed { get; }
    public UpdateProductGoal Goal { get; }
    public UpdateOwnershipEvidence Ownership { get; }
    public UpdateAttemptState PriorAttempt { get; }
    public string SnapshotFingerprint { get; }
    public static string Fingerprint(InstalledApp installed) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(installed))));
}

// Preparation only. No shell, download, install, agreement acceptance or Apply authority.
// Concrete adapters must independently establish their evidence; DTOs are not receipts.
public interface IUpdatePlanAdapter
{
    string Id { get; }
    UpdateAdapterKind Kind { get; }
    Task<UpdatePlanProbe> PreparePlanAsync(UpdatePlanningRequest request, CancellationToken cancellationToken);
}
