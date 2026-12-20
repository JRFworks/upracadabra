using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.Platform.Windows.AppUpdates;

// Native completion is separate from proof of the active installed version.
public static class NativeUpdateVerification
{
    // The installer has already ended. A new read can see registration changes that
    // were still propagating on its return. Never repeat the mutation or overlap reads.
    internal static async Task<AppUpdateResult> CheckRegistrationAsync(NativeInstallOutcome native,
        Func<Task<AppUpdateResult>> read, CancellationToken cancellation,
        TimeProvider? timeProvider = null)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var started = clock.GetTimestamp();
        var result = await read();
        if (native.Status != "Ok" || native.RebootRequired || native.InstallerCode != 0
            || native.HResult is not (null or 0))
            return result;

        foreach (var milliseconds in new[] { 500, 1500, 3000, 5000 })
        {
            var wait = TimeSpan.FromMilliseconds(milliseconds);
            if (result.VerifiedUpdated || result.Status is not ("NotUpdated" or "VerificationFailed")
                || cancellation.IsCancellationRequested || clock.GetElapsedTime(started) + wait > TimeSpan.FromSeconds(15))
                break;
            try { await Task.Delay(wait, clock, cancellation); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
            if (cancellation.IsCancellationRequested || clock.GetElapsedTime(started) >= TimeSpan.FromSeconds(15)) break;
            result = await read();
        }
        return result;
    }

    public static AppUpdateResult Complete(AppRow reviewed,NativeInstallOutcome native,bool verified,
        FreshInstalledUpdateFacts? observed,VersionRelation relation,AppUpdatePreparationFailure? failure)
    {
        var belowTarget=observed is {} factsAtEnd && relation==VersionRelation.Less
            && !string.IsNullOrWhiteSpace(factsAtEnd.Version) && !factsAtEnd.Version.Equals("unknown",StringComparison.OrdinalIgnoreCase)
            && AppUpdateGuards.MatchesReviewedInstallation(reviewed with {
                Installed=reviewed.Installed with {InstalledVersion=factsAtEnd.Version}
            },factsAtEnd);
        // Seeing the exact older installation is a successful observation.
        // A generic verification failure would hide that distinction.
        if (!verified && !belowTarget && failure is null)
            failure = AppUpdatePreparationFailure.FromException(
                new InvalidOperationException("The exact original installation was not verified at the reviewed target."),
                AppUpdatePreparationStage.PostVerification);
        var message=verified ? "Updated version verified. Follow any restart guidance from the installer."
            : belowTarget ? $"The active installed version is {observed!.Version}; the reviewed update is not active. "
                +(observed.InstallerType=="msix"?"Close the app, then Refresh to check again. Package registration may be deferred.":"Refresh to check again before retrying.")
            : "The installed version could not be verified. Refresh to check again.";
        var status=verified || native.Status!="Ok" ? native.Status : belowTarget ? "NotUpdated" : "VerificationFailed";
        // Only interpret Windows Installer codes for a reviewed MSI. Other
        // installer formats can assign the same numbers different meanings.
        var msiRestart = reviewed.Catalog.Latest?.InstallerType is "msi" or "wix"
            && native is { Status: "Ok", HResult: null or 0, InstallerCode: 3010 or 1641 };
        return new(verified,message,status,native.HResult,native.InstallerCode,native.RebootRequired || msiRestart,failure)
        {
            NativeStatus = native.Status,
            BatchStopRequested = msiRestart && native.InstallerCode == 1641,
            CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted,
            // A successor MSI has a different registration and needs full reconciliation.
            Installation = verified && observed is not null && reviewed.Catalog.Latest is { } target
                && NativeUpdatePolicy.VerifyUpdatedInstallation(reviewed, observed, relation)
                ? new(UpdatePlanningRequest.Fingerprint(reviewed.Installed),
                    target.PackageId, target.Version, observed.Version, relation)
                : null
        };
    }
}
