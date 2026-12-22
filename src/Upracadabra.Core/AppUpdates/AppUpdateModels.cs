using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.Catalog;

namespace Upracadabra.Core.AppUpdates;

public sealed record UpdateAgreement(string Label, string Text, string Url);
public sealed record AppUpdateReview(AppRow Row, string Publisher, IReadOnlyList<UpdateAgreement> SourceAgreements,
    IReadOnlyList<UpdateAgreement> PackageAgreements, bool SourceConsentRequired, DateTimeOffset CreatedAt)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FirefoxPrivacyGrant? FirefoxPrivacy { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MaterialEffectsDescription? MaterialEffects { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MaterialEffectsGrant? MaterialConsent { get; init; }

    public string Fingerprint => MaterialConsent is not null ? MaterialEffectsPolicy.Hash(new { CanonicalFingerprint, MaterialConsent }) : FirefoxPrivacy is null ? CanonicalFingerprint : FirefoxVendorPolicy.Fingerprint(new { CanonicalFingerprint, FirefoxPrivacy });
    public FirefoxVendorReceipt? VendorReceipt { get; init; }
    public NativeSelectionMode SelectionMode { get; init; }
    public bool RequiresAdministratorApproval {get;init;}
    public string InstallerSignature { get; init; } = "";
    // Consent binds semantic identity and exact text; collection reference identity is irrelevant.
    public string CanonicalFingerprint => MaterialEffects is null ? LegacyCanonicalFingerprint : MaterialEffectsPolicy.Hash(new { LegacyCanonicalFingerprint, MaterialEffects });
    private string LegacyCanonicalFingerprint => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
        Row.Installed.Identity, Row.Installed.InstalledVersion, Row.Installed.ProductCode, Row.Installed.PackageFamilyName,
        Row.Installed.Scope, Row.Installed.Architecture, Row.Installed.InstallerType, Row.Installed.Channel,
        Row.Installed.IdentityEvidence, Row.Installed.IdentityEvidenceIncomplete, Row.Installed.ObservedChannels,
        Row.Installed.InstanceCorrelation, Row.Installed.FirefoxInstallation, Row.Catalog.VendorTarget, VendorReceipt,
        Latest = Row.Catalog.Latest is { } release ? release with { SourceUpdatedAt = null } : null, Row.Catalog.NativeBinding, NativeTargetProof = Row.Catalog.NativeTargetProof?.SemanticFingerprint, Publisher, SourceAgreements, PackageAgreements, SourceConsentRequired, InstallerSignature, SelectionMode, RequiresAdministratorApproval
    }))));
}
public enum AppUpdatePhase { Preparing, Queued, Downloading, Installing, PostInstall, Finished, ApprovalRequested }
public sealed record AppUpdateProgress(AppUpdatePhase Phase, double? Percent = null)
{
    public bool CanCancel => Phase is AppUpdatePhase.Preparing or AppUpdatePhase.Queued or AppUpdatePhase.Downloading or AppUpdatePhase.ApprovalRequested;
    public static AppUpdateProgress FromFraction(AppUpdatePhase phase,double fraction)
    {
        var known = double.IsFinite(fraction) && fraction >= 0 && fraction <= 1
            && (phase == AppUpdatePhase.Downloading || phase == AppUpdatePhase.Installing && fraction > 0);
        return new(phase, known ? fraction * 100 : null);
    }
}
// Display evidence only. This observation never authorizes an installer or a retry.
public sealed record NativeInstallationObservation(string InstalledFingerprint, string PackageId,
    string TargetVersion, string InstalledVersion, VersionRelation ComparedToTarget)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MsiReplacement? Replacement { get; init; }
}

public sealed record AppUpdateResult(bool VerifiedUpdated, string Message, string Status, int? HResult = null,
    uint? InstallerCode = null, bool RestartReported = false, AppUpdatePreparationFailure? PreparationFailure = null)
{
  [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
  public NativeInstallationObservation? Installation { get; init; }
  [System.Text.Json.Serialization.JsonIgnore]
  public PythonSetupCompletion? PythonCompletion { get; init; }
  [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public Guid? AttemptId {get;init;}
  [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? AttemptSnapshotFingerprint {get;init;}
  [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? NativeStatus {get;init;} public bool ReconciliationRequired {get;init;} public bool BatchStopRequested {get;init;} public UpdateCompletionEvidence CompletionEvidence {get;init;} }
public interface IAppUpdateBackend
{
    Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? acceptedSourceTerms, CancellationToken cancellationToken);
    Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken);
}
