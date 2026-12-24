#if !STORE_PACKAGE
using System.ComponentModel;
using System.Diagnostics;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using static Upracadabra.Core.Providers.WindowsPublisherReleases;

namespace Upracadabra.Platform.Windows.AppUpdates;

// Individual, interactive handoffs only. They aren't WinGet targets and
// cannot be submitted to a batch or the administrator worker.
internal sealed class PublisherSetup(string storage)
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(40) };

    internal Task<AppUpdateResult> RunAsync(AppRow row, IProgress<AppUpdateProgress> progress, CancellationToken token) =>
        Task.Run(() => RunCoreAsync(row, progress, token));

    private async Task<AppUpdateResult> RunCoreAsync(AppRow row, IProgress<AppUpdateProgress> progress, CancellationToken token)
    {
        var started = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (IndividualSetup(row, DateTimeOffset.UtcNow) is not { } offer || !PublisherInstallation.CanUse(offer.Binding))
                return Changed();
            var nvidia = offer.Binding.PackageId == NvidiaApp;
            using var stage = nvidia ? new NvidiaSetupStage(storage, offer.Version!) : null;
            if (stage is not null)
            {
                using var download = CancellationTokenSource.CreateLinkedTokenSource(token);
                download.CancelAfter(TimeSpan.FromMinutes(5));
                await stage.FetchAsync(Client, progress, download.Token);
                progress.Report(new(AppUpdatePhase.Preparing));
            }

            if (!await RecheckSetupAsync(offer, BuildToolsChannel.IsStable, token)) return Changed();
            token.ThrowIfCancellationRequested();
            if (IndividualSetup(row, DateTimeOffset.UtcNow) != offer || !PublisherInstallation.CanUse(offer.Binding))
                return Changed();

            token.ThrowIfCancellationRequested();
            stage?.Verify();
            Process? process = null;
            bool Launch(ProcessStartInfo request)
            {
                token.ThrowIfCancellationRequested();
                progress.Report(new(AppUpdatePhase.Installing));
                process = Process.Start(request);
                return started = process is not null;
            }

            // No elevation verb or silent options. NVIDIA's signed setup
            // requests Windows approval itself. Visual Studio uses its own UI.
            if (stage is not null)
                Launch(new(stage.Executable) { UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory });
            else if (offer.Binding.PackageId == BuildTools)
                PublisherInstallation.WithVisualStudio(offer.Binding.ProductCode!, offer.Binding.InstalledVersion!, Launch);
            if (process is null) return Changed();

            uint exit;
            using (process)
            {
                // Never kill an installer or remove its files on cancellation.
                await process.WaitForExitAsync();
                exit = unchecked((uint)process.ExitCode);
            }
            progress.Report(new(AppUpdatePhase.PostInstall));
            return await VerifyAfterExitAsync(row, offer, exit, () => PublisherInstallation.ReadVersion(offer.Binding),
                () => Task.Delay(TimeSpan.FromSeconds(2)));
        }
        catch (OperationCanceledException) when (!started && token.IsCancellationRequested) { return Cancelled(); }
        catch (Win32Exception ex) when (!started && ex.NativeErrorCode == 1223) { return Cancelled(); }
        catch (Exception ex)
        {
            return started ? Handoff() : new(false, "Setup could not be verified or opened. Use the publisher’s page or try Check now.",
                "PublisherBlocked", ex.HResult) { CompletionEvidence = UpdateCompletionEvidence.NoMutation };
        }
    }

    internal static async Task<AppUpdateResult> VerifyAfterExitAsync(AppRow row, ReleaseObservation offer, uint exit,
        Func<string?> readVersion, Func<Task> wait)
    {
        if (exit is 1602 or 1223) return new(false, "Setup was canceled.", "Cancelled", InstallerCode: exit);
        if (exit is not (0 or 3010 or 1641))
            return new(false, "The installer reported a problem. Check the installer before trying again.", "PublisherError", InstallerCode: exit);
        var restart = exit is 3010 or 1641;
        for (int i = 0; i < 5; i++)
        {
            if (i != 0) await wait();
            string? installed;
            try { installed = readVersion(); }
            catch (Exception) { continue; } // During setup, the registry and files may be replaced separately.
            if (!NumericReleaseVersion.TryParse(installed, false, out var parts)
                || (offer.Binding.PackageId == NvidiaApp ? parts is not [11, _, _, > 0] : parts is not [18, _, _]))
                continue;
            var relation = NumericReleaseVersion.Compare(installed, offer.Version);
            if (relation is not (VersionRelation.Equal or VersionRelation.Greater)) continue;
            return new(true, "Confirmed the new version of this installation.", "Ok", InstallerCode: exit, RestartReported: restart)
            {
                CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted,
                Installation = new(UpdatePlanningRequest.Fingerprint(row.Installed), offer.Binding.PackageId,
                    offer.Version!, installed!, relation)
            };
        }
        if (restart)
            return new(false, "Restart Windows, then select Check now.", "PublisherRestart", InstallerCode: exit, RestartReported: true);
        return Handoff();
    }

    private static AppUpdateResult Handoff() => new(false,
        "Finish in the publisher’s installer, then select Check now.", "PublisherHandoff") { ReconciliationRequired = true };
    private static AppUpdateResult Changed() => new(false,
        "The installation or release could not be confirmed. Select Check now before trying again.", "PublisherChanged")
        { CompletionEvidence = UpdateCompletionEvidence.NoMutation };
    private static AppUpdateResult Cancelled() => new(false, "Update canceled.", "Cancelled")
        { CompletionEvidence = UpdateCompletionEvidence.NoMutation };
}
#endif
