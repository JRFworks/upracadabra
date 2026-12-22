using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.Platform.Windows.AppUpdates;

// Native completion is separate from proof of the active installed version.
public static class NativeUpdateVerification
{
    internal static NativeInstallOutcome WithRuntimeRestart(NativeInstallOutcome native, bool declared) =>
        declared && native is { Status: "Ok", HResult: null or 0, InstallerCode: 3010 }
            ? native with { RebootRequired = true } : native;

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
        FreshInstalledUpdateFacts? observed,VersionRelation relation,AppUpdatePreparationFailure? failure,
        bool supportsMsiCodes = false, MsiReplacement? replacement = null)
    {
        if (replacement is not null)
        {
            verified = verified && observed is null && replacement.Project(reviewed) is not null;
            if (verified)
            {
                observed = replacement.After.Facts;
                relation = replacement.After.ComparedToTarget;
            }
        }
        var belowTarget=observed is {} factsAtEnd && relation==VersionRelation.Less
            && !string.IsNullOrWhiteSpace(factsAtEnd.Version) && !factsAtEnd.Version.Equals("unknown",StringComparison.OrdinalIgnoreCase)
            && AppUpdateGuards.MatchesReviewedInstallation(reviewed with {
                Installed=reviewed.Installed with {InstalledVersion=factsAtEnd.Version}
            },factsAtEnd);
        var msiRestart = supportsMsiCodes
            && native is { Status: "Ok", HResult: null or 0, InstallerCode: 3010 or 1641 };
        var restartPending = !verified && (native.RebootRequired || msiRestart)
            && native is { Status: "Ok", HResult: null or 0, InstallerCode: 0 or 3010 or 1641 };
        // Seeing an older registration or waiting for a requested restart
        // is not itself a diagnostic error. Keep genuine read errors.
        if (!verified && !belowTarget && !restartPending && failure is null)
            failure = AppUpdatePreparationFailure.FromException(
                new InvalidOperationException("The exact original installation was not verified at the reviewed target."),
                AppUpdatePreparationStage.PostVerification);
        var message=verified ? "Updated version verified."
            : restartPending ? "The installer finished. Restart Windows, then select Check now to confirm the version."
            : belowTarget ? $"The active version is {observed!.Version}. "
                +(observed.InstallerType=="msix"?"Close the app, then select Check now.":"Select Check now before trying again.")
            : "The installed version could not be verified. Select Check now to try again.";
        var status=verified || native.Status!="Ok" ? native.Status : belowTarget ? "NotUpdated" : "VerificationFailed";
        return new(verified,message,status,native.HResult,native.InstallerCode,native.RebootRequired || msiRestart,failure)
        {
            NativeStatus = native.Status,
            BatchStopRequested = msiRestart && native.InstallerCode == 1641,
            CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted,
            // Never present a successor as an in-place change of the old key.
            Installation = verified && observed is not null && reviewed.Catalog.Latest is { } target
                && NativeUpdatePolicy.VerifyUpdatedInstallation(reviewed, observed, relation)
                ? new(UpdatePlanningRequest.Fingerprint(reviewed.Installed),
                    target.PackageId, target.Version, observed.Version, relation) { Replacement = replacement }
                : null
        };
    }
}
