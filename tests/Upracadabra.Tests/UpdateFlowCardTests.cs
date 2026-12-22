using System.Windows;
using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

// WPF shares the compiled card resource across STA threads. Load it in one test at a time.
[Xunit.Collection("WPF update cards")]
public class UpdateFlowCardTests
{
    [Fact]
    public void PrivacyIsReadableOfflineAndOnlyItsTwoExplicitPolicyLinksCanNavigate() => Sta(() =>
    {
        var opened = new List<Uri>();
        var privacy = ModalContent.Privacy(opened.Add);
        Assert.True(privacy.DismissOnBackdrop);
        Assert.Equal("Close", privacy.CancelButton.Content);
        Assert.Empty(opened);
        var paragraphs = privacy.Body.Children.OfType<TextBlock>().ToArray();
        var text = string.Join("\n", paragraphs.Select(p =>
            new System.Windows.Documents.TextRange(p.ContentStart, p.ContentEnd).Text));
        foreach (var part in new[] { "What Upracadabra saves", "Which services", "Microsoft Store", "Decline", "WinGet",
            "GitHub", "Publishers", "Reporting a problem", "raw logs" })
            Assert.Contains(part, text);
        foreach (var marker in new[] { "**", "##", "| ---", "](", "README.md", "https://" })
            Assert.DoesNotContain(marker, text);
        var links = paragraphs.SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Hyperlink>()).ToList();
        Assert.Equal(2, links.Count);
        foreach (var link in links)
            link.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
        Assert.Equal(new[] { "privacy.microsoft.com", "docs.github.com" }, opened.Select(link => link.IdnHost));
    });

    [Fact]
    public void InformationHasOneCenteredCloseAndReviewsKeepTheirSafeDefault() => Sta(() =>
    {
        var review = BatchElevationTests.Review("Example.App");
        var passive = ModalContent.AppDetails(review.Row with { FollowUp = Core.Catalog.PreviousUpdate.Restart },
            DateTimeOffset.UtcNow);
        var receipt = ModalContent.Results(new([new(review.Row, BatchItemDisposition.Updated, "Verified")], 1, false), null);
        foreach (var page in new[] { passive, receipt, ModalContent.Error("Read only") })
        {
            Assert.True(page.DismissOnBackdrop);
            Assert.Equal(Visibility.Collapsed, page.ConfirmButton.Visibility);
            Assert.Equal("Close", page.CancelButton.Content);
            Assert.True(page.CancelButton.IsDefault);
            page.Measure(new Size(500, 480));
            page.Arrange(new Rect(0, 0, 500, 480));
            var center = page.CancelButton.TranslatePoint(new Point(page.CancelButton.ActualWidth / 2, 0), page);
            Assert.InRange(center.X, 249, 251);
            bool? accepted = null;
            page.DismissRequested += answer => accepted = answer;
            page.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(accepted);
        }
        Assert.False(ModalContent.Update(review).DismissOnBackdrop);
        var scan = ModalContent.AppDetails(review.Row with { IsStale = true }, DateTimeOffset.UtcNow);
        Assert.Equal("Check now", scan.ConfirmButton.Content);
        Assert.False(scan.DismissOnBackdrop);
    });

    [Fact]
    public void SingleReviewHasOneExactTargetAndAConservativeDefault() => Sta(() =>
    {
        var review = BatchElevationTests.Review("Git.Git");
        var modal = ModalContent.Update(review);
        Assert.Equal("Review update", modal.Heading);
        Assert.True(modal.CancelButton.IsDefault);
        Assert.False(modal.ConfirmButton.IsDefault);
        Assert.Equal("Update", modal.ConfirmButton.Content);
        var card = Assert.Single(modal.Body.Children.OfType<UpdateAppCard>());
        Assert.Same(review, card.Review);
        Assert.Equal("1.0", card.Installed.Text);
        Assert.Equal("2.0", card.Target.Text);
        Assert.False(card.Disclosure.IsChecked);
        Assert.Empty(card.Diagnostics.Text);
        card.Disclosure.IsChecked = true;
        Assert.Empty(card.Diagnostics.Text);
        card.Technical.IsExpanded = true;
        Assert.Contains("Git.Git", card.Diagnostics.Text);
    });

    [Fact]
    public void ProgressSeparatesPhaseFromQueuePositionAndHideFromCancel() => Sta(() =>
    {
        var row = BatchElevationTests.Review("Fixture.A").Row;
        int cancel = 0, hide = 0;
        var panel = new UpdateProgressContent(() => cancel++, () => hide++);
        try
        {
            panel.Update(row, 2, 3, new(AppUpdatePhase.Downloading,64), false, true, true);
            Assert.Equal("2 of 3", panel.Item.Text);
            Assert.Equal("64%", panel.Percent.Text);
            Assert.Equal(64, panel.Progress.Value);
            Assert.False(panel.Progress.IsIndeterminate);
            Assert.Equal("Cancel", panel.Stop.Content);
            panel.HideButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal((1,0), (hide,cancel));
            panel.Update(row, 2, 3, new(AppUpdatePhase.Installing), false, true, true);
            Assert.Equal("Stop after this app", panel.Stop.Content);
            Assert.Empty(panel.Percent.Text);
            Assert.True(panel.Progress.IsIndeterminate);
            Assert.Equal(Visibility.Visible, panel.Beam.Visibility);
            panel.SetMotion(false);
            Assert.Equal(Visibility.Collapsed, panel.Beam.Visibility);
            panel.Stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal((1,1), (hide,cancel));
            panel.Update(row, 2, 3, new(AppUpdatePhase.Installing), true, true, false);
            Assert.False(panel.Stop.IsEnabled);
        }
        finally { panel.Finish(); }
    });

    [Fact]
    public void ApprovalAndSlowInstallerGuidanceAreDifferentAndNeverRepeatWithoutProgress() => Sta(() =>
    {
        var row = BatchElevationTests.Review().Row;
        var panel = new UpdateProgressContent(() => { }, () => { });
        var hints = 0;
        panel.PromptHint = () => hints++;
        try
        {
            void Report(AppUpdatePhase phase, double? percent = null, bool stopping = false) =>
                panel.Update(row, 1, 1, new(phase, percent), stopping, true, false);
            Report(AppUpdatePhase.ApprovalRequested);
            Assert.Equal("Windows approval requested", panel.Status.Text);
            Assert.Contains("Choose No", panel.Guidance.Text);
            panel.CheckWait(TimeSpan.FromMinutes(1));
            Assert.Equal(0, hints);
            Report(AppUpdatePhase.Downloading, 90);
            panel.CheckWait(TimeSpan.FromSeconds(25));
            Assert.Equal(0, hints);
            Report(AppUpdatePhase.Downloading, 100);
            Assert.Contains("Download complete", panel.Status.Text);
            Assert.Empty(panel.Percent.Text);
            Assert.True(panel.Progress.IsIndeterminate);
            panel.CheckWait(TimeSpan.FromSeconds(7));
            Assert.Equal(0, hints);
            panel.Hidden = true;
            panel.CheckWait(TimeSpan.FromSeconds(8));
            Assert.Contains("Alt+Tab", panel.Guidance.Text);
            Assert.Contains("shield", panel.Guidance.Text);
            Assert.Contains("publisher", panel.Guidance.Text);
            Report(AppUpdatePhase.Downloading, 100);
            panel.CheckWait(TimeSpan.FromSeconds(15));
            Assert.Equal(1, hints);
            Assert.True(panel.ShowingHint);
            Report(AppUpdatePhase.Installing, 100);
            Assert.Equal("Installing…", panel.Status.Text);
            Assert.True(panel.Progress.IsIndeterminate);
            Assert.Empty(panel.Percent.Text);
            Assert.Null(UpdateProgressContent.VisiblePercent(new(AppUpdatePhase.Installing, 100)));
            Assert.Equal(99d, UpdateProgressContent.VisiblePercent(new(AppUpdatePhase.Installing, 99.99)));
            Report(AppUpdatePhase.Installing, 25);
            Assert.False(panel.ShowingHint);
            Assert.Equal("25%", panel.Percent.Text);
            Assert.DoesNotContain("requested", panel.Status.Text);
            panel.CheckWait(TimeSpan.FromSeconds(8));
            Assert.Equal(2, hints);
            Report(AppUpdatePhase.Installing, 25, stopping: true);
            panel.CheckWait(TimeSpan.FromSeconds(25));
            Assert.False(panel.ShowingHint);
            Report(AppUpdatePhase.PostInstall);
            panel.CheckWait(TimeSpan.FromSeconds(25));
            Assert.Equal(2, hints);
            Assert.Contains("Checking", panel.Status.Text);
        }
        finally { panel.Finish(); }
    });

    [Fact]
    public void SingleInstallCannotBeInterruptedAndLateReportsCannotOverwriteVerification() => Sta(() =>
    {
        var row = BatchElevationTests.Review("Fixture.A").Row;
        var panel = new UpdateProgressContent(() => { }, () => { });
        try
        {
            panel.Update(row, 1, 1, new(AppUpdatePhase.Installing,double.NaN), false, false, false);
            Assert.Empty(panel.Item.Text);
            Assert.Empty(panel.Percent.Text);
            Assert.Equal(Visibility.Collapsed, panel.Stop.Visibility);
            panel.CheckInstallations(false);
            panel.Update(row, 1, 1, new(AppUpdatePhase.Downloading,80), false, true, true);
            Assert.True(panel.Checking);
            Assert.Equal("Stop checking", panel.Stop.Content);
            Assert.True(panel.Stop.IsEnabled);
            Assert.Empty(panel.Percent.Text);
            Assert.IsType<UpdateAppCard>(panel.Card.Content);
        }
        finally { panel.Finish(); }
    });

    [Fact]
    public void RejectedIdentityOffersOneExplicitScanWithoutOpeningOldLinksOrShowingStackTraces() => Sta(() =>
    {
        var row = OwnerOutcomeFixtures.WrongCopy();
        var failure = AppUpdatePreparationFailure.FromException(
            new InvalidOperationException("Synthetic private detail. Refresh or use its official page."),
            AppUpdatePreparationStage.InstalledIdentity);
        var item = new BatchItemOutcome(row, BatchItemDisposition.Blocked, failure.Message, PreparationFailure:failure);
        var modal = ModalContent.Results(new([item], 0, false), _ => throw new InvalidOperationException());
        Assert.Equal("Check needed", modal.Heading);
        Assert.Equal("Check now", modal.ConfirmButton.Content);
        Assert.Equal(Visibility.Visible, modal.ConfirmButton.Visibility);
        Assert.True(modal.CancelButton.IsDefault);
        var card = Assert.Single(modal.Body.Children.OfType<UpdateAppCard>());
        Assert.DoesNotContain("official page", card.Advice.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(card.Options.Children);
        card.Disclosure.IsChecked = true;
        card.Technical.IsExpanded = true;
        Assert.Contains("InstalledIdentity", card.Diagnostics.Text);
        Assert.DoesNotContain("Synthetic private detail", card.Diagnostics.Text);
        Assert.DoesNotContain("Refresh", card.Diagnostics.Text, StringComparison.OrdinalIgnoreCase);
        bool? request = null;
        modal.DismissRequested += value => request = value;
        modal.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(request);
    });

    [Fact]
    public void RescanIsHiddenForRestartWaitOrPossibleRunningInstaller() => Sta(() =>
    {
        var row = BatchElevationTests.Review("Fixture.A").Row;
        var second = BatchElevationTests.Review("Fixture.B").Row;
        var recheck = new BatchItemOutcome(row, BatchItemDisposition.PendingActivation, "Waiting");
        var alone = ModalContent.Results(new([recheck], 1, false), null);
        Assert.Equal(Visibility.Visible, alone.ConfirmButton.Visibility);
        foreach (var reason in new[] { BatchItemDisposition.Uncertain, BatchItemDisposition.RestartRequired,
            BatchItemDisposition.PendingRegistration })
        {
            var modal = ModalContent.Results(new([recheck, new(second, reason, "Wait")], 2, false), null);
            Assert.Equal(Visibility.Collapsed, modal.ConfirmButton.Visibility);
            Assert.Equal("Close", modal.CancelButton.Content);
        }
    });

    [Fact]
    public void MixedBatchExplainsRestartAndSkipsWithoutSuggestingAnImmediateRetry() => Sta(() =>
    {
        var runtime = BatchElevationTests.Review("Fixture.Runtime").Row;
        var editor = BatchElevationTests.Review("Fixture.Editor").Row;
        var other = BatchElevationTests.Review("Fixture.Other").Row;
        var skipped = BatchElevationTests.Review("Fixture.Skipped").Row;
        var reboot = new AppUpdateResult(false, "Installer finished.", "VerificationFailed", 0, 3010, true)
        {
            NativeStatus = "Ok", CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted,
            ReconciliationRequired = true
        };
        var failure = new AppUpdatePreparationFailure(AppUpdatePreparationStage.Reconciliation,
            "Couldn’t save the update record. No installer started.", "Unable to write an update record.",
            UpdateErrorOrigin.ManagedPolicy, null, null, []);
        var result = new BatchUpdateResult([
            new(editor, BatchItemDisposition.Updated, "Verified"),
            new(runtime, BatchItemOutcome.Classify(reboot), reboot.Message, reboot) { ConfirmedRow = runtime },
            new(skipped, BatchItemDisposition.Blocked, failure.Message, PreparationFailure:failure),
            new(other, BatchItemDisposition.Updated, "Verified")
        ], 3, false);
        var modal = ModalContent.Results(result, null);
        Assert.Equal("2 of 4 apps updated", modal.Heading);
        Assert.Equal("1 awaiting restart  ·  1 skipped", Assert.Single(modal.Body.Children.OfType<TextBlock>()).Text);
        var cards = modal.Body.Children.OfType<UpdateAppCard>().ToArray();
        Assert.Equal(new[] { "Restart required", "Skipped", "Updated", "Updated" }, cards.Select(c => c.Outcome.Text));
        Assert.Contains("Restart Windows", cards[0].Advice.Text);
        Assert.Contains("No installer started", cards[1].Advice.Text);
        Assert.Equal(Visibility.Collapsed, modal.ConfirmButton.Visibility);
        Assert.Empty(cards[0].Options.Children);
        var withHandler = ModalContent.Results(result, null, recheck: _ => { });
        Assert.All(withHandler.Body.Children.OfType<UpdateAppCard>(), card => Assert.Empty(card.Options.Children));
        cards[0].Disclosure.IsChecked = true;
        cards[0].Technical.IsExpanded = true;
        Assert.Contains("Installer code: 3010", cards[0].Diagnostics.Text);
        Assert.DoesNotContain("VerificationFailed", cards[0].Diagnostics.Text);
        Assert.DoesNotContain("Original scan target", cards[0].Diagnostics.Text);
    });

    [Fact]
    public void NativePythonReviewExplainsTheSystemWideRuntimeForTheVerifiedBundle() => Sta(() =>
    {
        var review = BatchElevationTests.Review(PythonWinGetPolicy.Package);
        var python = PythonMaintenanceTests.Registration(version: "3.14.7", raw: "3.14.7150.0");
        var row = review.Row with { Installed = python, Catalog = review.Row.Catalog with {
            Latest = review.Row.Catalog.Latest! with { Version = "3.14.9" } } };
        var prepared = review with { Row = row, InstallerSignature = "test|manifest:python-passive-v1:test" };
        var card = new UpdateAppCard(prepared);
        Assert.DoesNotContain("all users", new UpdateAppCard(review with { Row = row }).Advice.Text);
        Assert.Contains("all users", RowPresentation.ReviewDetails(prepared));
        Assert.Contains("Close apps using Python 3.14", card.Advice.Text);
        Assert.Contains("all users", card.Advice.Text);
        Assert.Equal("Windows Package Manager", card.Source.Text);
        Assert.DoesNotContain("all users", new UpdateAppCard(review).Advice.Text);

        var progress = new UpdateProgressContent(() => { }, () => { });
        try
        {
            progress.Update(row, 2, 2, new(AppUpdatePhase.Installing), false, false, false);
            progress.CheckWait(TimeSpan.FromMinutes(1));
            Assert.Contains("several minutes", progress.Guidance.Text);
            Assert.Contains("Alt+Tab", progress.Guidance.Text);
        }
        finally { progress.Finish(); }
        var installed = PythonMaintenanceTests.Registration(Guid.NewGuid().ToString("B"), "3.14.9", "3.14.9150.0");
        var receipt = new PythonSetupCompletion(new(Guid.Parse(python.ProductCode!), Guid.NewGuid(), Guid.Parse(installed.ProductCode!),
            "3.14.9", new string('A', 64), new string('B', 64), new string('C', 64)),
            UpdatePlanningRequest.Fingerprint(python), installed, DateTimeOffset.UtcNow);
        var verified = new AppUpdateResult(true, "Installed", "Ok", InstallerCode: 0)
            { NativeStatus = "Ok", CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted, PythonCompletion = receipt };
        var results = ModalContent.Results(new([new(row, BatchItemDisposition.Updated, "Verified", verified) { ConfirmedRow = row }], 1, false), null);
        var resultCard = Assert.Single(results.Body.Children.OfType<UpdateAppCard>());
        Assert.Equal("Python 3.14.9 (64-bit)", resultCard.AppTitle.Text);
        Assert.Contains("3.14.7 → 3.14.9", resultCard.Advice.Text);
    });

    [Fact]
    public void AnInUseInterpreterHasClearNextStepsAndNoFalseFailure() => Sta(() =>
    {
        var row = BatchElevationTests.Review("Fixture.Python").Row;
        var result = new AppUpdateResult(false, "Busy", "PythonRuntimeBusy")
            { CompletionEvidence = UpdateCompletionEvidence.NoMutation };
        var item = new BatchItemOutcome(row, BatchItemOutcome.Classify(result), result.Message, result);
        var modal = ModalContent.Results(new([item], 0, false), null);
        var card = Assert.Single(modal.Body.Children.OfType<UpdateAppCard>());
        Assert.Equal("In use", card.Outcome.Text);
        Assert.Contains("Close apps using Python 3.14", card.Advice.Text);
        Assert.Equal(Visibility.Collapsed, modal.ConfirmButton.Visibility);
    });

    [Fact]
    public void ResultsKeepFailuresFirstAndExcludedAppsOutOfTheCount() => Sta(() =>
    {
        var a = BatchElevationTests.Review("Fixture.A").Row;
        var b = BatchElevationTests.Review("Fixture.B").Row;
        var c = BatchElevationTests.Review("Fixture.C").Row;
        var result = new BatchUpdateResult([
            new(a, BatchItemDisposition.Updated, "Verified", new(true, "OK", "Ok", RestartReported:true)),
            new(b, BatchItemDisposition.Blocked, "Before approval"),
            new(c, BatchItemDisposition.Failed, "Per-app diagnostic", new(false, "Failed", "InstallError", InstallerCode:41))
        ], 2, false);
        var modal = ModalContent.Results(result, null, approvedKeys:new HashSet<string>
            { InstalledInstanceKey.For(a.Installed), InstalledInstanceKey.For(c.Installed) });
        Assert.Equal("1 of 2 apps updated", modal.Heading);
        Assert.Equal("Close", modal.CancelButton.Content);
        var cards = modal.Body.Children.OfType<UpdateAppCard>().ToArray();
        Assert.Equal(new[]{"Failed","Updated","Skipped"}, cards.Select(c => c.Outcome.Text));
        Assert.Contains("restart", cards[1].Advice.Text);
        Assert.All(cards, card => Assert.Empty(card.Diagnostics.Text));
        cards[0].Disclosure.IsChecked = true;
        cards[0].Technical.IsExpanded = true;
        Assert.Contains("Installer code: 41", cards[0].Diagnostics.Text);
        Assert.DoesNotContain("Before approval", cards[0].Diagnostics.Text);
        Assert.Empty(cards[1].Diagnostics.Text);
    });

    [Fact]
    public void ResultsRespectPendingVerificationAndCancellationEvidence() => Sta(() =>
    {
        var row = BatchElevationTests.Review("Fixture.A").Row;
        string Status(BatchItemDisposition disposition, AppUpdateResult? native = null, bool pending = false)
        {
            var modal = ModalContent.Results(new([new(row, disposition, "Message", native)],1,false), null, pending:_ => pending);
            return Assert.Single(modal.Body.Children.OfType<UpdateAppCard>()).Outcome.Text;
        }
        Assert.Equal("Updated", Status(BatchItemDisposition.Updated));
        Assert.Equal("Check needed", Status(BatchItemDisposition.Updated, pending:true));
        Assert.Equal("Check needed", Status(BatchItemDisposition.Updated, new(true,"","Ok"){ReconciliationRequired=true}));
        Assert.Equal("Couldn’t start", Status(BatchItemDisposition.Blocked));
        Assert.Equal("Download failed", Status(BatchItemDisposition.Failed, new(false, "", "DownloadError")
            { CompletionEvidence = UpdateCompletionEvidence.NoMutation }));
        Assert.Equal("Skipped", Status(BatchItemDisposition.Failed, new(false, "", "NotStarted")
            { CompletionEvidence = UpdateCompletionEvidence.NoMutation }));
        Assert.Equal("Waiting for Windows", Status(BatchItemDisposition.PendingRegistration));
        Assert.Equal("Not active yet", Status(BatchItemDisposition.PendingActivation));
        Assert.Equal("Restart required", Status(BatchItemDisposition.RestartRequired));
        Assert.Equal("Unverified", Status(BatchItemDisposition.FinishedUnverified));
        Assert.Equal("May still be running", Status(BatchItemDisposition.Uncertain));
        Assert.Equal("Check needed", Status(BatchItemDisposition.Cancelled));
        Assert.Equal("Canceled", Status(BatchItemDisposition.Cancelled,
            new(false,"","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation}));
    });

    [Theory]
    [InlineData("PythonInUse", "In use", "Close apps using Python 3.15")]
    [InlineData("PythonChanged", "Check needed", "Check now")]
    [InlineData("PythonAdministrator", "Couldn’t start", "Open Upracadabra normally")]
    [InlineData("NotStarted", "Couldn’t start", "No installer started")]
    [InlineData("PendingRegistration", "Check needed", "Check now")]
    public async Task PythonSetupShowsWhySetupDidNotStartOrCouldNotBeVerified(string status, string label, string guidance)
    {
        var row = await PythonMaintenanceTests.VerifiedRow();
        var pending = status == "PendingRegistration";
        var result = new AppUpdateResult(false, "diagnostic text", status, InstallerCode: pending ? 0u : null)
        {
            CompletionEvidence = pending ? UpdateCompletionEvidence.NativeOperationCompleted : UpdateCompletionEvidence.NoMutation
        };
        var item = new BatchItemOutcome(row, BatchItemOutcome.Classify(result), result.Message, result) { ConfirmedRow = row };
        Sta(() =>
        {
            var modal = ModalContent.Results(new([item], 1, false), null);
            var card = Assert.Single(modal.Body.Children.OfType<UpdateAppCard>());
            Assert.Equal(label, card.Outcome.Text);
            Assert.Contains(guidance, card.Advice.Text);
            Assert.DoesNotContain("App Installer", card.Advice.Text);
            Assert.DoesNotContain(result.Message, card.Advice.Text);
        });
    }

    private static void Sta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
