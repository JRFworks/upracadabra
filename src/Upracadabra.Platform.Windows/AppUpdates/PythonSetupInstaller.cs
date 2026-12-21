using System.Security.Principal;
using Upracadabra.Core.Providers;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Platform.Windows.AppUpdates;

internal sealed record PythonSuccessor(PythonInstallation Installation, InstalledApp Registration);

internal sealed class PythonSetupInstaller(string storage, IPythonSetupSource source) : IPythonSetupInstaller
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(40)
    };

    public Task<AppUpdateResult> RunAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct) =>
        Task.Run(() => RunCoreAsync(review, progress, ct), CancellationToken.None);

    private async Task<AppUpdateResult> RunCoreAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
    {
        bool started = false;
        uint? code = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            PythonSetupBackend.RequireReview(review);
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return NoStart("Open Upracadabra normally to update Python.");
            var row = review.Row;
            var target = row.Catalog.PythonSetup!;
            var installed = WindowsPublisherReleases.PythonVersion(row.Installed.Name, row.Installed.InstalledVersion)!;
            if (!Ready(PythonInstallationReader.Read(target.Original, installed), target))
                return NoStart("Close apps using Python 3.15, then try again.");
            using var stage = new PythonSetupStage(storage, target.Version);
            using (var download = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                download.CancelAfter(TimeSpan.FromMinutes(3));
                await stage.FetchAsync(Client, target, progress, download.Token);
            }

            progress.Report(new(AppUpdatePhase.Preparing));
            using (var check = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                check.CancelAfter(TimeSpan.FromSeconds(25));
                using var http = new BoundedMetadataClient(maxBytes: 1048576);
                var latest = await new WindowsPublisherReleases(http).ObserveAsync(row.Catalog.DisplayLatest!.Binding,
                    row.Installed.InstalledVersion, check.Token);
                if (latest.State != ObservationState.Fresh || latest.Version != target.Version || latest.Relation != VersionRelation.Greater
                    || await source.CheckAsync(row.Installed, target.Version, check.Token).WaitAsync(check.Token) != target)
                    return NoStart("The Python update changed. Select Check now.");
            }
            stage.Verify(target);
            PythonSetupBackend.RequireReview(review);
            if (!Ready(PythonInstallationReader.Read(target.Original, installed), target))
                return NoStart("Close apps using Python 3.15, then try again.");
            ct.ThrowIfCancellationRequested();

            // As-invoker, with no Upracadabra elevation. The signed bootstrapper
            // detects its own upgrade and handles any Windows approval prompts.
            code = await OwnedVendorInstaller.RunAsync(stage.Executable, PythonSetupPolicy.Arguments,
                Path.GetDirectoryName(stage.Executable)!, () =>
                {
                    stage.Started = started = true;
                    progress.Report(new(AppUpdatePhase.Installing));
                }, _ => { });
            stage.Completed = true;
            progress.Report(new(AppUpdatePhase.PostInstall));
            return await VerifyAsync(row, code.Value, token => ObserveAsync(target, token));
        }
        catch (OperationCanceledException) when (!started && ct.IsCancellationRequested)
        {
            return NoStart("Python update canceled.") with { Status = "Cancelled" };
        }
        catch (Exception error)
        {
            if (!started) return NoStart("Couldn’t verify Python Setup. No installer started.") with { HResult = error.HResult };
            return new(false, "Couldn’t confirm the Python update. Check Python Setup before trying again.",
                "Unverified", error.HResult, code)
            {
                CompletionEvidence = code.HasValue ? UpdateCompletionEvidence.NativeOperationCompleted : UpdateCompletionEvidence.Unknown,
                ReconciliationRequired = true
            };
        }
    }

    private static AppUpdateResult NoStart(string reason) => new(false, reason, "NotStarted")
        { CompletionEvidence = UpdateCompletionEvidence.NoMutation };

    private static bool Ready(PythonInstallation current, PythonSetupProof target)
    {
        if (current.Product != target.Original || current.Family != target.Family || current.Layout != target.Layout
            || current.Registration != target.Registration) throw new InvalidOperationException("Python changed.");
        return PythonUseCheck.Idle([Path.Combine(current.Root, "python.exe"), Path.Combine(current.Root, "pythonw.exe"),
            Path.Combine(current.Root, "python315.dll")]);
    }

    private static async Task<PythonSuccessor?> ObserveAsync(PythonSetupProof target, CancellationToken ct)
    {
        var current = PythonInstallationReader.Read(target.Product, target.Version);
        var snapshot = await new InventoryReader([new WinGetInventorySource(), new RegistryInventorySource()]).ReadAsync(ct);
        if (!snapshot.Complete || snapshot.Apps.Any(a => Guid.TryParse(a.ProductCode, out var id) && id == target.Original))
            return null;
        var matches = snapshot.Apps.Where(a => Guid.TryParse(a.ProductCode, out var id) && id == target.Product).ToArray();
        return matches is [var successor] ? new(current, successor) : null;
    }

    internal static bool Matches(PythonSetupProof proof, PythonSuccessor after) =>
        after.Installation.Product == proof.Product && after.Installation.Family == proof.Family
        && after.Installation.Layout == proof.Layout && PythonSetupPolicy.IsSuccessor(proof, after.Registration);

    internal static async Task<AppUpdateResult> VerifyAsync(AppRow row, uint exit, Func<CancellationToken, Task<PythonSuccessor?>> read)
    {
        const UpdateCompletionEvidence ended = UpdateCompletionEvidence.NativeOperationCompleted;
        if (exit is 3010 or 1641)
            return new(false, "Restart Windows to finish the Python update.", "NotUpdated", InstallerCode: exit, RestartReported: true)
                { CompletionEvidence = ended, NativeStatus = "Ok" };
        if (exit is 1223 or 1602 or 0x800704C7 or 0x80070642)
            return new(false, "Python Setup was canceled.", "Cancelled", InstallerCode: exit) { CompletionEvidence = ended };
        if (exit != 0)
            return new(false, "Python Setup couldn’t complete the update.", "InstallError", InstallerCode: exit)
                { CompletionEvidence = ended };

        // Setup has exited. Allow delayed registration, but require both the signed
        // runtime in the same directory and its unique new Windows registration.
        var proof = row.Catalog.PythonSetup!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        foreach (int pause in new[] { 0, 500, 1000, 2000, 4000, 6000 })
        {
            try
            {
                await Task.Delay(pause, timeout.Token);
                if (await read(timeout.Token).WaitAsync(timeout.Token) is not { } after || !Matches(proof, after)) continue;
                return new(true, $"Python {proof.Version} is installed.", "Ok", InstallerCode: exit)
                {
                    CompletionEvidence = ended,
                    PythonCompletion = new(proof, UpdatePlanningRequest.Fingerprint(row.Installed), after.Registration, DateTimeOffset.UtcNow)
                };
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { break; }
            catch (Exception) { /* Files and registry keys can become visible at different times. */ }
        }
        return new(false, "Python Setup finished. Select Check now to verify the new installation.",
            "PendingRegistration", InstallerCode: exit) { CompletionEvidence = ended };
    }
}
