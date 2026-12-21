using System.Runtime.CompilerServices;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;

namespace Upracadabra.Core.AppUpdates;

public interface IPythonSetupInstaller
{
    Task<AppUpdateResult> RunAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct);
}

public sealed class PythonSetupBackend(IPythonSetupSource source, IPythonSetupInstaller installer, UpdateAttemptCoordinator attempts)
    : IAppUpdateBackend
{
    private readonly ConditionalWeakTable<AppUpdateReview, string> issued = new();

    public async Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? accepted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (accepted is { Count: > 0 } || row.Catalog.PythonSetup is not { } target
            || !AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow)) throw Changed();
        await attempts.EnsureCanPrepareAsync(row.Installed, ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            if (await source.CheckAsync(row.Installed, target.Version, deadline.Token).WaitAsync(deadline.Token) != target)
                throw Changed();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw Changed(ex); }
        var review = new AppUpdateReview(row, PythonSetupPolicy.Publisher, [], [], false, DateTimeOffset.UtcNow)
        {
            RequiresAdministratorApproval = true, SelectionMode = NativeSelectionMode.PythonSetupV1,
            InstallerSignature = Signature(row, target)
        };
        RequireReview(review);
        issued.Add(review, review.Fingerprint);
        return review;
    }

    private static string Signature(AppRow row, PythonSetupProof target) => MaterialEffectsPolicy.Hash(new
    {
        Installation = UpdatePlanningRequest.Fingerprint(row.Installed), Target = target,
        PythonSetupPolicy.Adapter, PythonSetupPolicy.Source, PythonSetupPolicy.Package,
        PythonSetupPolicy.Arguments, Url = PythonSetupPolicy.Installer(target.Version).AbsoluteUri
    });

    public static void RequireReview(AppUpdateReview review)
    {
        var now = DateTimeOffset.UtcNow;
        if (review.SelectionMode != NativeSelectionMode.PythonSetupV1 || !review.RequiresAdministratorApproval
            || review.CreatedAt > now || now - review.CreatedAt > TimeSpan.FromMinutes(5)
            || review.Publisher != PythonSetupPolicy.Publisher || review.SourceConsentRequired || review.SourceAgreements.Count != 0
            || review.PackageAgreements.Count != 0 || review.VendorReceipt is not null || review.FirefoxPrivacy is not null
            || review.MaterialEffects is not null || review.MaterialConsent is not null || review.Row.Catalog.PythonSetup is not { } proof
            || !AppUpdateEligibility.CanReview(review.Row, now) || review.InstallerSignature != Signature(review.Row, proof)) throw Changed();
    }

    public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
    {
        if (!issued.TryGetValue(review, out var fingerprint) || fingerprint != review.Fingerprint || !issued.Remove(review))
            throw Changed();
        RequireReview(review);
        var app = review.Row.Installed;
        var candidate = Attempt(app, review.Row.Catalog.PythonSetup!.Version, review.CreatedAt);
        var request = new UpdatePlanningRequest(app, candidate.Goal, new(UpdateOwnershipState.NoSupportedManager,
            candidate.SnapshotFingerprint, candidate.CheckedAt));
        return await attempts.ExecuteAsync(request, candidate, () => installer.RunAsync(review, progress, ct), ct);
    }

    // The journal records the ARP scope of the original, not an install scope.
    // No path, action token or reusable execution proof is written to disk.
    private static UpdatePlanCandidate Attempt(InstalledApp app, string version, DateTimeOffset at) =>
        new(PythonSetupPolicy.Adapter, UpdatePlanningRequest.Fingerprint(app),
            new(PythonSetupPolicy.Package, version, "3.15-64", ReleaseAuthority.OfficialVendor),
            PythonSetupPolicy.Source, PythonSetupPolicy.Package, version, app.InstalledVersion!, app.Scope, app.Architecture,
            VersionRelation.Greater, UpdateExecutionAuthority.VendorSameInstallation, at);

    public static bool ValidAttempt(InstalledApp app, UpdatePlanCandidate candidate, DateTimeOffset started) =>
        PythonSetupPolicy.IsRegistration(app) && PythonSetupPolicy.Stable(candidate.PackageVersion)
        && Version.Parse(candidate.PackageVersion) > Version.Parse(Providers.WindowsPublisherReleases.PythonVersion(app.Name, app.InstalledVersion)!)
        && candidate.CheckedAt <= started && started - candidate.CheckedAt <= TimeSpan.FromMinutes(5)
        && candidate == Attempt(app, candidate.PackageVersion, candidate.CheckedAt);

    private static AppUpdatePreparationException Changed(Exception? error = null) => new(new(AppUpdatePreparationStage.ManifestBinding,
        "Couldn’t verify the Python update. Select Check now to try again.",
        "The installation, publisher release or WinGet installer could not be confirmed.",
        UpdateErrorOrigin.ManagedPolicy, null, error?.HResult, []), error);
}
