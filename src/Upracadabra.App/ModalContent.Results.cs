using System.Windows;
using System.Windows.Controls;
using Upracadabra.Core.AppUpdates;

namespace Upracadabra.App;

internal sealed partial class ModalContent
{
    internal static ModalContent UpdateDetails(BatchUpdateResult result) => Results(result, null);

    internal static ModalContent Results(BatchUpdateResult result, Action<Uri>? open,
        Action<BatchItemOutcome>? reviewOptions=null, Action<BatchItemOutcome>? recheck=null, TimeProvider? timeProvider=null,
        Func<BatchItemOutcome,CompatibilityDecision?>? compatibilityResolver=null, Func<BatchItemOutcome,bool>? pending=null,
        IReadOnlySet<string>? approvedKeys=null, Func<BatchItemOutcome,string?>? confirmedAfterCheck=null)
    {
        var clock = timeProvider ?? TimeProvider.System;
        // The coordinator also records apps that couldn't be prepared. Keep those
        // diagnostics available without increasing the count the user approved.
        bool Included(BatchItemOutcome item) => approvedKeys is null ||
            approvedKeys.Contains(Core.Inventory.InstalledInstanceKey.For(item.Row.Installed));
        var outcomes = result.Items.Where(Included).Select(item =>
            (Item:item, Display:confirmedAfterCheck?.Invoke(item) is { } installed
                ? new OutcomeDisplay("Version confirmed", $"Windows now reports {installed}.", "Good", Updated:true)
                : Describe(item, pending?.Invoke(item) == true))).ToArray();
        var updated = outcomes.Count(x => x.Display.Updated);
        var allCancelled = outcomes.Length > 0 && outcomes.All(x => x.Display.Cancelled);
        // A single scan checks all affected apps. Never suggest scanning over
        // a running installation, a restart, or a pending registration.
        var safeToScan = result.Items.All(item => item.NativeResult?.RestartReported != true &&
            item.Disposition is not (BatchItemDisposition.RestartRequired or BatchItemDisposition.Uncertain
                or BatchItemDisposition.PendingRegistration));
        var offerScan = safeToScan && recheck is null && outcomes.Any(x => !x.Display.Updated &&
            (x.Item.Disposition is BatchItemDisposition.Blocked or BatchItemDisposition.NeedsReview
                or BatchItemDisposition.PendingActivation or BatchItemDisposition.FinishedUnverified
                || x.Item.NativeResult?.Status is "NotUpdated" or "VerificationFailed" or "PublisherChanged" or "PublisherBlocked"));
        var title = outcomes.Length switch
        {
            0 => "Update results",
            1 when updated == 1 => "Update complete",
            1 when allCancelled => "Update canceled",
            1 when outcomes[0].Item.NativeResult?.Status == "PublisherHandoff" => "Finish in the installer",
            1 when outcomes[0].Item.Disposition == BatchItemDisposition.RestartRequired => "Restart required",
            1 when outcomes[0].Item.Disposition == BatchItemDisposition.PendingActivation => "Waiting for Windows",
            1 when MainWindowViewModel.RegistrationRejected(outcomes[0].Item) => "Check needed",
            1 => "Update needs attention",
            _ when allCancelled => "Updates canceled",
            _ when updated == outcomes.Length => $"{updated} apps updated",
            _ => $"{updated} of {outcomes.Length} apps updated"
        };
        var modal = new ModalContent(title, "Check now", "Close", confirmation:offerScan)
            { PreferredWidth=606, IsUpdatePanel=true };
        if (offerScan)
        {
            modal.ConfirmButton.SetResourceReference(BackgroundProperty, "Gold");
            modal.ConfirmButton.SetResourceReference(ForegroundProperty, "OnAccent");
            modal.ConfirmButton.FontWeight = FontWeights.SemiBold;
        }

        if (outcomes.Length > 1 && !allCancelled && updated < outcomes.Length)
        {
            modal.Add(BatchSummary(outcomes.Select(x => (x.Item, x.Display.Updated)), includeUpdated:false), 14, true);
        }
        // Problems come first, but successful installations remain part of the receipt.
        foreach (var (item, display) in outcomes.OrderBy(x => x.Display.Updated)) AddRow(item, display);
        var skipped = result.Items.Where(item => !Included(item)).ToArray();
        if (skipped.Length != 0)
        {
            modal.Add("Outside this update", 14, true);
            foreach (var item in skipped) AddRow(item, new("Skipped", "This app wasn’t ready for review.", "Muted"));
        }
        return modal;

        void AddRow(BatchItemOutcome item, OutcomeDisplay display)
        {
            var card = new UpdateAppCard(item, display.Status, display.Message, display.Color, () => OutcomeDetails(item), display.Updated);
            if (!display.Updated && !MainWindowViewModel.RegistrationRejected(item)
                && item.Disposition is (BatchItemDisposition.Failed or BatchItemDisposition.Blocked or BatchItemDisposition.NeedsReview))
            {
                if (reviewOptions is not null && compatibilityResolver?.Invoke(item) is not null)
                {
                    var review = LinkButton("Review options");
                    review.Click += (_, _) => reviewOptions(item);
                    card.Options.Children.Add(review);
                }
                else if (safeToScan && recheck is not null)
                {
                    var check = LinkButton("Check now");
                    check.Click += (_, _) => recheck(item);
                    card.Options.Children.Add(check);
                }
                if (open is not null && item.GetOfficialPage(clock.GetUtcNow()) is { } page)
                    card.Options.Children.Add(OfficialPageButton(item, page, open, clock));
            }
            modal.Body.Children.Add(card);
        }
    }

    // Use the same dispositions for the inline banner and the modal. A verified
    // update that also requests a restart still counts as exactly one update.
    internal static string BatchSummary(IEnumerable<(BatchItemOutcome Item, bool Updated)> items,
        bool includeUpdated, int excluded = 0)
    {
        int done = 0, wait = 0, restart = 0, skipped = excluded, canceled = 0, failed = 0, check = 0;
        bool needsRestart = false;
        foreach (var (item, updated) in items)
        {
            if (updated)
            {
                done++;
                needsRestart |= item.Disposition == BatchItemDisposition.Updated && item.NativeResult?.RestartReported == true;
                continue;
            }
            switch (item.Disposition)
            {
                case BatchItemDisposition.RestartRequired: restart++; break;
                case BatchItemDisposition.PendingActivation:
                case BatchItemDisposition.PendingRegistration: wait++; break;
                case BatchItemDisposition.Blocked: skipped++; break;
                case BatchItemDisposition.Cancelled when item.NativeResult?.CompletionEvidence == UpdateCompletionEvidence.NoMutation:
                    canceled++; break;
                case BatchItemDisposition.Failed when item.NativeResult?.Status is not ("VerificationFailed" or "NotUpdated"):
                    if (item.NativeResult is { CompletionEvidence: UpdateCompletionEvidence.NoMutation, Status: not "DownloadError" }) skipped++;
                    else failed++;
                    break;
                default: check++; break;
            }
        }
        var parts = new List<string>();
        if (includeUpdated && done > 0) parts.Add($"{done} updated");
        if (restart > 0) parts.Add($"{restart} awaiting restart");
        else if (needsRestart) parts.Add("restart required");
        if (wait > 0) parts.Add($"{wait} waiting for Windows");
        if (skipped > 0) parts.Add($"{skipped} skipped");
        if (failed > 0) parts.Add($"{failed} failed");
        if (canceled > 0) parts.Add($"{canceled} canceled");
        if (check > 0) parts.Add(check == 1 ? "1 needs checking" : $"{check} need checking");
        return string.Join("  ·  ", parts);
    }

    private sealed record OutcomeDisplay(string Status, string Message, string Color="Concern", bool Updated=false, bool Cancelled=false);

    private static OutcomeDisplay? PythonSetupNotice(BatchItemOutcome item)
    {
        if (item is { Disposition: BatchItemDisposition.Failed,
            NativeResult: { Status: PythonWinGetPolicy.Busy, CompletionEvidence: UpdateCompletionEvidence.NoMutation } })
            return new("In use", PythonWinGetPolicy.BusyMessage, "Gold");
        if (item.Row.Catalog.PythonSetup is null || item.NativeResult is not { VerifiedUpdated: false } result)
            return null;
        if (item.Disposition == BatchItemDisposition.PendingRegistration)
            return new("Check needed", PythonSetupPolicy.PendingMessage, "Gold");
        if (item.Disposition != BatchItemDisposition.Failed || result.CompletionEvidence != UpdateCompletionEvidence.NoMutation)
            return null;
        string advice = PythonSetupPolicy.StopReason(result.Status);
        return result.Status switch
        {
            PythonSetupPolicy.InUse => new("In use", advice, "Gold"),
            PythonSetupPolicy.Changed => new("Check needed", advice, "Gold"),
            PythonSetupPolicy.Administrator or "NotStarted" => new("Couldn’t start", advice),
            _ => null
        };
    }

    private static OutcomeDisplay? PublisherNotice(BatchItemOutcome item) =>
        item.Row.Catalog.DisplayLatest?.LocalSetupVerified != true ? null : item.NativeResult?.Status switch
        {
            "PublisherHandoff" => new("Setup opened", $"Finish in {RowDetailsFormatter.SetupName(item.Row)}, then select Check now.", "Gold"),
            "PublisherChanged" => new("Check needed", "Couldn’t confirm this copy and the latest release. Select Check now.", "Gold"),
            "PublisherBlocked" => new("Couldn’t start", "Setup couldn’t be verified or opened. Use the publisher’s page or try Check now."),
            "PublisherError" => new("Check setup", $"Review {RowDetailsFormatter.SetupName(item.Row)} before trying again."),
            _ => null
        };

    internal static string? SetupGuidance(BatchItemOutcome item) => (PublisherNotice(item) ?? PythonSetupNotice(item))?.Message;

    private static OutcomeDisplay Describe(BatchItemOutcome item, bool pending)
    {
        var native = item.NativeResult;
        var row = item.ConfirmedRow ?? item.Row;
        var version = native?.Installation?.InstalledVersion ?? SelectedExecutionTarget.For(row)?.Version;
        var display = PublisherNotice(item) ?? PythonSetupNotice(item) ?? item.Disposition switch
        {
            BatchItemDisposition.Updated when pending || native?.ReconciliationRequired == true =>
                new OutcomeDisplay("Check needed", "The update finished. Check the installed version before retrying."),
            BatchItemDisposition.Updated => new OutcomeDisplay("Updated",
                version is null ? "Installation verified." : $"{RowPresentation.InstalledVersion(row)} → {version}", "Good", Updated:true),
            BatchItemDisposition.PendingActivation => new OutcomeDisplay("Not active yet",
                "The installer finished. Close the app and use Check now to confirm the new version.", "Gold"),
            BatchItemDisposition.RestartRequired => new OutcomeDisplay("Restart required",
                "The installer finished. Restart Windows, then select Check now.", "Gold"),
            BatchItemDisposition.PendingRegistration => new OutcomeDisplay("Waiting for Windows",
                "App Installer is registering. Upracadabra checks again automatically.", "Gold"),
            BatchItemDisposition.Uncertain => new OutcomeDisplay("May still be running", "Wait for the installer before trying again."),
            BatchItemDisposition.FinishedUnverified => new OutcomeDisplay("Unverified", "Check the installed version before trying again."),
            BatchItemDisposition.Cancelled when native?.CompletionEvidence == UpdateCompletionEvidence.NoMutation =>
                new OutcomeDisplay("Canceled", "No installer started.", "Muted", Cancelled:true),
            BatchItemDisposition.Cancelled => new OutcomeDisplay("Check needed", "Cancellation was requested. Check the app before retrying."),
            BatchItemDisposition.NeedsReview => new OutcomeDisplay("Review again", "The update changed. Check for updates again."),
            BatchItemDisposition.Blocked when MainWindowViewModel.RegistrationRejected(item)
                || item.PreparationFailure?.Stage == AppUpdatePreparationStage.Reconciliation =>
                new OutcomeDisplay("Skipped", item.PreparationFailure!.Message),
            BatchItemDisposition.Blocked => new OutcomeDisplay("Couldn’t start",
                item.PreparationFailure?.Message ?? "Check for updates again before retrying."),
            BatchItemDisposition.Failed when native is { Status: "DownloadError", CompletionEvidence: UpdateCompletionEvidence.NoMutation } =>
                new OutcomeDisplay("Download failed", "The installer couldn’t download. Check your connection and try again."),
            BatchItemDisposition.Failed when native?.CompletionEvidence == UpdateCompletionEvidence.NoMutation =>
                new OutcomeDisplay("Skipped", "No installer started. Select Check now before trying again."),
            BatchItemDisposition.Failed when native?.Status == "NotUpdated" =>
                new OutcomeDisplay("Not active yet", "Windows still shows an older version. Use Check now before retrying."),
            BatchItemDisposition.Failed when native?.Status == "VerificationFailed" =>
                new OutcomeDisplay("Check needed", "The installer finished. Use Check now to confirm the installed version."),
            _ => new OutcomeDisplay("Failed", "The installer couldn’t finish. Check the details before trying again.")
        };
        if (native?.RestartReported == true && item.Disposition != BatchItemDisposition.RestartRequired)
            display = display with { Message = display.Message + " A restart was requested." };
        return display;
    }
}
