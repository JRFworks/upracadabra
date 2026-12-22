using System.Text.Json;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class InstallationRegistrationTests
{
    private static AppRow Offer(string scope = "machine") => new(
        new InstalledApp("product:fixture:" + scope, "Editor", "Fixture", "1.0", null, scope, "", ["fixture"])
            { ProductCode = "fixture", InstallerType = "exe" },
        new(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "Fixture.Editor", "2.0", "", "unknown", "exe", null) { Scope = scope },
            VersionRelation.Greater, DateTimeOffset.UtcNow, "fixture"),
        AppStatus.UpdateAvailable, false);

    private static AppUpdateResult Observe(AppRow row, string version, VersionRelation relation, bool matches = true)
    {
        var facts = new FreshInstalledUpdateFacts(version, "", row.Installed.Scope!, "unknown", "exe", matches);
        return NativeUpdateVerification.Complete(row, new("Ok"),
            NativeUpdatePolicy.VerifyUpdatedInstallation(row, facts, relation), facts, relation, null);
    }

    private static BatchItemOutcome Outcome(AppRow row, AppUpdateResult result) =>
        new(row, BatchItemOutcome.Classify(result), result.Message, result) { ConfirmedRow = row };

    [Fact]
    public async Task DelayedRegistrationRetriesReadsOnlyAndCarriesActualVersionThroughTheHelper()
    {
        var row = Offer();
        var clock = new ManualClock();
        int starts = 0, reads = 0;
        var run = NativeUpdateOperationRunner.RunAsync(_ =>
        {
            starts++;
            return new(Task.FromResult(new NativeInstallOutcome("Ok")), () => null, () => throw new Exception());
        }, outcome => NativeUpdateVerification.CheckRegistrationAsync(outcome, () => Task.FromResult(++reads switch
        {
            1 => Observe(row, "1.0", VersionRelation.Less),
            2 => Observe(row, "2.0.1", VersionRelation.Greater, matches: false),
            _ => Observe(row, "2.0.1", VersionRelation.Greater)
        }), default, clock), new Progress<AppUpdateProgress>(), default);
        Assert.False(run.IsCompleted);
        Assert.Equal(1, reads);
        await AdvanceUntilDone(clock, run);
        var result = JsonSerializer.Deserialize<AppUpdateResult>(JsonSerializer.Serialize(await run))!;
        Assert.True(result.VerifiedUpdated);
        Assert.Equal("2.0.1", result.Installation?.InstalledVersion);
        Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted, result.CompletionEvidence);
        Assert.Equal(1, starts);
        Assert.Equal(3, reads);
    }

    [Fact]
    public async Task InstallerSuccessAndUnverifiedRegistrationRemainDistinctForTheLocalJournal()
    {
        var row = Offer();
        var run = await NativeUpdateOperationRunner.RunAsync(
            _ => new(Task.FromResult(new NativeInstallOutcome("Ok", 0, 0)), () => null, () => { }),
            _ => Task.FromResult(Observe(row, "1.0", VersionRelation.Less)),
            new Progress<AppUpdateProgress>(), default);
        Assert.Equal("Ok", run.NativeStatus);
        Assert.Equal("NotUpdated", run.Status);
        Assert.False(run.VerifiedUpdated);
        Assert.Null(run.Installation);
    }

    [Fact]
    public async Task AConflictingInstallationNeverBecomesSuccessAfterTheRetryBudget()
    {
        var row = Offer();
        var clock = new ManualClock();
        var reads = 0;
        var task = NativeUpdateVerification.CheckRegistrationAsync(new("Ok"), () =>
        {
            reads++;
            return Task.FromResult(Observe(row, "2.0", VersionRelation.Equal, matches: false));
        }, default, clock);
        await AdvanceUntilDone(clock, task);
        var result = await task;
        Assert.False(result.VerifiedUpdated);
        Assert.Null(result.Installation);
        Assert.Equal("VerificationFailed", result.Status);
        Assert.Equal(5, reads);
    }

    [Theory]
    [InlineData("Ok", true, 0)]
    [InlineData("InstallError", false, 1)]
    [InlineData("Ok", false, 1602)]
    public async Task NoPollingOnFailureCancellationOrRestart(string status, bool reboot, int installerCode)
    {
        var row = Offer();
        var reads = 0;
        var task = NativeUpdateVerification.CheckRegistrationAsync(new(status, 0, (uint)installerCode, reboot),
            () => { reads++; return Task.FromResult(Observe(row, "1.0", VersionRelation.Less)); }, default, new ManualClock());
        Assert.True(task.IsCompletedSuccessfully);
        Assert.False((await task).VerifiedUpdated);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task StoppingDuringBackoffPreservesInstallerCompletion()
    {
        var row = Offer();
        using var stop = new CancellationTokenSource();
        var observed = Observe(row, "1.0", VersionRelation.Less);
        var run = NativeUpdateVerification.CheckRegistrationAsync(new("Ok"),
            () => Task.FromResult(observed), stop.Token, new ManualClock());
        Assert.False(run.IsCompleted);
        stop.Cancel();
        Assert.Same(observed, await run.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task MixedReviewKeepsTheSuccessfulCopyAndRetiresOnlyTheRejectedRegistration()
    {
        var updated = Offer();
        var changed = Offer("user");
        var scan = new Scan();
        var vm = new MainWindowViewModel(new(scan, scan)) { AllApps = true };
        var time = DateTimeOffset.UtcNow.AddMinutes(-2);
        vm.SetSnapshot(new([updated, changed], [], time, time, true));
        var failure = AppUpdatePreparationFailure.FromException(new InvalidOperationException("Changed"),
            AppUpdatePreparationStage.InstalledIdentity);
        var result = new BatchUpdateResult([
            Outcome(updated, Observe(updated, "2.0.1", VersionRelation.Greater)),
            new(changed, BatchItemDisposition.Blocked, failure.Message, PreparationFailure:failure)], 1, false);
        await vm.RefreshAfterCompletedUpdatesAsync(result);
        vm.ReevaluateFreshness();
        Assert.Equal(0, scan.Calls);
        Assert.Equal(0, vm.UpdateCount);
        Assert.Equal(2, vm.TotalCount);
        Assert.Equal("2.0.1", Assert.Single(vm.VisibleApps, x => x.Installed.Scope == "machine").Installed.InstalledVersion);
        var stale = Assert.Single(vm.VisibleApps, x => x.Installed.Scope == "user");
        Assert.Equal("1.0", stale.Installed.InstalledVersion);
        Assert.True(stale.IsStale);
        Assert.Equal("Check needed", RowPresentation.Status(stale, time));
        var fields = RowDetailsFormatter.Fields(stale, time);
        Assert.Contains(("Last seen", "1.0"), fields);
        Assert.DoesNotContain(fields, field => field.Label is "Installed" or "Available");
        vm.StopDependencyChecks();
    }

    [Fact]
    public async Task VerifiedMsiReplacementSurvivesTransportAndRetiresOnlyTheReviewedRegistration()
    {
        var oldCode = Guid.NewGuid().ToString("B").ToUpperInvariant();
        var newCode = Guid.NewGuid().ToString("B").ToUpperInvariant();
        var family = Guid.NewGuid().ToString("B");
        var offer = Offer();
        var row = offer with { Installed = offer.Installed with {
            Identity = "product:" + oldCode + ":machine", ProductCode = oldCode, InstallerType = "msi" } };
        var before = new MsiUpgradeIdentity(oldCode, family, "Editor", "Fixture", "1.0", "x64", "machine");
        var after = new NativeSuccessorObservation(ManifestResolver.PublicSourceId, "Fixture.Editor", newCode,
            new("2.0", "", "machine", "x64", "msi", true),
            before with { ProductCode = newCode, Version = "2.0" }, 1, 1, false, false,
            VersionRelation.Equal, VersionRelation.Greater);
        Assert.True(NativeSuccessorPolicy.Verify(row, before, after));
        foreach (var code in new[] { Guid.Empty.ToString("B"), Guid.Parse(oldCode).ToString("D") })
            Assert.False(NativeSuccessorPolicy.Verify(row, before, after with {
                ProductCode = code, MsiIdentity = after.MsiIdentity! with { ProductCode = code } }));
        Assert.False(NativeSuccessorPolicy.Verify(row, before with { UpgradeCode = Guid.Empty.ToString("B") },
            after with { MsiIdentity = after.MsiIdentity! with { UpgradeCode = Guid.Empty.ToString("B") } }));
        Assert.False(NativeSuccessorPolicy.Verify(row, before,
            after with { Facts = after.Facts with { Architecture = "x86" } }));
        var verified = NativeUpdateVerification.Complete(row, new("Ok", 0, 0),
            NativeSuccessorPolicy.Verify(row, before, after), null, VersionRelation.Unknown, null,
            replacement: new(before, after));
        var result = JsonSerializer.Deserialize<AppUpdateResult>(JsonSerializer.Serialize(verified))!;
        var item = Outcome(row, result);
        var replacement = Assert.IsType<AppRow>(CompletedInstallation.Project(item, row));
        Assert.Equal(newCode, replacement.Installed.ProductCode);
        Assert.False(CompletedInstallation.CanReplace([row, replacement], 0, replacement));
        var mismatched = result with { Installation = result.Installation! with {
            Replacement = new(before, after with { OriginalRegistrationPresent = true }) } };
        Assert.Null(CompletedInstallation.Project(Outcome(row, mismatched), row));
        Assert.Null(CompletedInstallation.Project(Outcome(row, result with { ReconciliationRequired = true }), row));
        Assert.False(NativeUpdateVerification.Complete(row, new("Ok"), true, null,
            VersionRelation.Unknown, null, replacement: new(before, after with { RelatedInstalledProducts = 2 })).VerifiedUpdated);
        Assert.Equal("product:" + newCode + ":machine", replacement.Installed.Identity);
        Assert.Equal("2.0", replacement.Installed.InstalledVersion);
        Assert.Equal("x64", replacement.Installed.Architecture);
        Assert.Null(replacement.Catalog.InstalledCopy);
        Assert.Null(replacement.Catalog.Latest!.InstallerUri);
        Assert.False(AppUpdateEligibility.CanReview(replacement, DateTimeOffset.UtcNow));
        var other = Offer("user");
        var scan = new Scan();
        var vm = new MainWindowViewModel(new(scan, scan)) { AllApps = true };
        var last = DateTimeOffset.UtcNow.AddMinutes(-2);
        vm.SetSnapshot(new([row, other], [], last, last, true));
        await vm.RefreshAfterCompletedUpdatesAsync(new([item], 1, false));
        Assert.Equal(0, scan.Calls);
        Assert.False(vm.IsCompletionPending(row));
        Assert.Equal(2, vm.TotalCount);
        Assert.Equal(1, vm.UpdateCount);
        Assert.Equal(newCode, Assert.Single(vm.VisibleApps, x => x.Installed.Scope == "machine").Installed.ProductCode);
        Assert.Equal("fixture", Assert.Single(vm.VisibleApps, x => x.Installed.Scope == "user").Installed.ProductCode);
        vm.StopDependencyChecks();
    }

    [Fact]
    public async Task VerifiedCopyReplacesOnlyItsOldOfferWithoutScanningOtherAppsOrAdvancingLastChecked()
    {
        var row = Offer();
        var other = Offer("user");
        var scan = new Scan();
        var vm = new MainWindowViewModel(new(scan, scan)) { AllApps = true };
        var time = DateTimeOffset.UtcNow.AddMinutes(-2);
        vm.SetSnapshot(new([row, other], [], time, time, true));
        var before = vm.LastCheckedAt;
        var outcome = Outcome(row, Observe(row, "2.0.1", VersionRelation.Greater));
        await vm.RefreshAfterCompletedUpdatesAsync(new([outcome], 1, false));
        Assert.Equal(0, scan.Calls);
        Assert.Equal(before, vm.LastCheckedAt);
        Assert.False(vm.IsCompletionPending(row));
        Assert.False(vm.RefreshOperationActive);
        var updated = Assert.Single(vm.VisibleApps, x => x.Installed.Scope == "machine");
        Assert.Equal("2.0.1", updated.Installed.InstalledVersion);
        Assert.Equal(AppStatus.InstalledNewer, updated.Status);
        Assert.False(AppUpdateEligibility.CanReview(updated, DateTimeOffset.UtcNow));
        vm.UpdatesOnly = true;
        Assert.Equal("user", Assert.Single(vm.VisibleApps).Installed.Scope);
        vm.StopDependencyChecks();
    }

    [Fact]
    public async Task APartialBatchRetiresStaleActionsWithoutReportingAnUnconfirmedCopyAsUpdated()
    {
        var first = Offer();
        var second = Offer("user");
        var scan = new Scan();
        var vm = new MainWindowViewModel(new(scan, scan)) { AllApps = true };
        var time = DateTimeOffset.UtcNow;
        vm.SetSnapshot(new([first, second], [], time, time, true));
        var result = new BatchUpdateResult([Outcome(first, Observe(first, "2.0.0", VersionRelation.Equal)),
            Outcome(second, Observe(second, "1.0", VersionRelation.Less) with { ReconciliationRequired = true })], 2, false);
        await vm.RefreshAfterCompletedUpdatesAsync(result);
        Assert.Equal(0, scan.Calls);
        Assert.Equal(1, result.UpdatedCount);
        Assert.Equal(2, vm.VisibleApps.Count);
        var waiting = Assert.Single(vm.VisibleApps, x => x.Installed.Scope == "user");
        Assert.True(waiting.IsStale);
        Assert.Equal("1.0", waiting.Installed.InstalledVersion);
        Assert.Equal(AppStatus.NotChecked, waiting.Status);
        Assert.False(AppUpdateEligibility.CanReview(waiting, time));
        vm.StopDependencyChecks();
    }

    [Fact]
    public void DifferentCopyChangedOfferAndSuccessorWithoutSameCopyEvidenceCannotBeProjected()
    {
        var row = Offer();
        var result = Observe(row, "2.0", VersionRelation.Equal);
        Assert.Null(CompletedInstallation.Project(Outcome(row, result with { Installation = null }), row));
        Assert.Null(CompletedInstallation.Project(Outcome(row, Observe(Offer("user"), "2.0", VersionRelation.Equal)), row));
        Assert.Null(CompletedInstallation.Project(Outcome(row, result), row with
            { Catalog = row.Catalog with { Latest = row.Catalog.Latest! with { Version = "3.0" } } }));
        Assert.Null(CompletedInstallation.Project(Outcome(row, result with { ReconciliationRequired = true }), row));
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("old-scan", false)]
    [InlineData("other-scope", false)]
    [InlineData("missing-comparison", false)]
    [InlineData("installer-error", false)]
    [InlineData("missing-proof", false)]
    public async Task LaterScanMustProveTheExactCopyAndTargetWithoutRewritingHistory(string scenario, bool confirmed)
    {
        var row = Offer();
        var scan = new Scan();
        var vm = new MainWindowViewModel(new(scan, scan)) { AllApps = true };
        var before = DateTimeOffset.UtcNow.AddMinutes(-2);
        vm.SetSnapshot(new([row], [], before, before, true));
        var original = Observe(row, "1.0", VersionRelation.Less) with { ReconciliationRequired = true };
        var item = Outcome(row, original);
        await vm.RefreshAfterCompletedUpdatesAsync(new([item], 1, false));
        Assert.Null(vm.ConfirmedAfterCheck(item));
        var now = DateTimeOffset.UtcNow;
        var scope = scenario == "other-scope" ? "user" : "machine";
        var updated = Offer(scope);
        var app = updated.Installed with { InstalledVersion = "2.0.123" };
        var copy = NativeScanFixture.Copy(app, updated.Catalog.Latest!, mappedVersion: "2.0");
        if (scenario == "missing-comparison")
            copy = copy with { UpdateAssessment = copy.UpdateAssessment! with { VersionComparisons = [] } };
        var current = updated with { Installed = app, Status = AppStatus.NoNewerCatalogVersion,
            Catalog = updated.Catalog with { InstalledCopy = scenario == "missing-proof" ? null : copy,
                Relation = VersionRelation.Equal, CheckedAt = now } };
        vm.SetSnapshot(new([current], [], scenario == "old-scan" ? before : now, DateTimeOffset.UtcNow, true));
        if (scenario == "installer-error") item = Outcome(row, original with { Status = "InstallError" });
        Assert.Equal(confirmed ? "2.0.123" : null, vm.ConfirmedAfterCheck(item));
        Assert.True(item.NativeResult!.ReconciliationRequired);
        Assert.False(item.NativeResult.VerifiedUpdated);
        vm.StopDependencyChecks();
    }

    [Theory]
    [InlineData(0, true, "exe", true, false)]
    [InlineData(3010, false, "msi", true, false)]
    [InlineData(1641, false, "wix", true, true)]
    [InlineData(3010, false, "exe", false, false)]
    [InlineData(1602, false, "msi", false, false)]
    public void RestartNeedsNativeEvidenceAndNeverCountsAsAnActiveVersion(
        int code, bool flag, string type, bool restart, bool stopBatch)
    {
        var row = Offer();
        var release = NativeUpdatePolicy.ForNativeSelection(row.Catalog.Latest!, "machine");
        Assert.Equal("unknown", release.InstallerType);
        row = row with { Catalog = row.Catalog with { Latest = release } };
        var proof = new NativeInstallerAccess.Inspection(
            new(release.PackageId, release.Version, release.Channel, InstallerAccess.Standard), type);
        Assert.NotNull(AppUpdateGuards.NativeManifestFingerprint(release, Manifest(type), out var msi));
        var result = NativeUpdateVerification.Complete(row, new("Ok", 0, (uint)code, flag), false,
            new("1.0", "", "machine", "unknown", "exe", true), VersionRelation.Less, null, proof.SupportsMsiCodes(msi));
        Assert.Equal(restart, result.RestartReported);
        Assert.Equal(stopBatch, result.BatchStopRequested);
        Assert.Equal(restart, BatchItemOutcome.Classify(result) == BatchItemDisposition.RestartRequired);
        Assert.False(result.VerifiedUpdated);
        Assert.Null(result.Installation);
        Assert.NotEqual(BatchItemDisposition.PendingActivation, BatchItemOutcome.Classify(result));
    }

    [Theory]
    [InlineData("x86", true)]
    [InlineData("x64", true)]
    [InlineData("nested", true)]
    [InlineData("wrong-code", false)]
    [InlineData("wrong-publisher", false)]
    [InlineData("wrong-scope", false)]
    [InlineData("other-package", false)]
    [InlineData("override", false)]
    [InlineData("mixed", false)]
    [InlineData("wrong-family", false)]
    [InlineData("wrong-architecture", false)]
    [InlineData("other-type", false)]
    [InlineData("auth", false)]
    [InlineData("other-status", false)]
    [InlineData("native-error", false)]
    [InlineData("initiated", false)]
    public void VisualRuntimeRequiresReviewedBundleAndSuccessfulRestartCode(string variant, bool restart)
    {
        var arch = variant == "x64" ? "x64" : "x86";
        var row = Offer(variant == "wrong-scope" ? "user" : "machine");
        var package = variant == "other-package" ? "Other.Editor" : $"Microsoft.VCRedist.2015+.{arch}";
        var release = row.Catalog.Latest! with { PackageId = package, Version = "14.60.12345.0", InstallerType = "unknown" };
        var app = row.Installed with { ProductCode = Guid.NewGuid().ToString("B"), InstalledVersion = "14.59.12345.0",
            Name = $"Microsoft Visual C++ v14 Redistributable ({arch}) - 14.59.12345",
            Publisher = variant == "wrong-publisher" ? "Other" : "Microsoft Corporation" };
        row = row with { Installed = app, Catalog = row.Catalog with { Latest = release } };
        var family = variant == "wrong-family" ? Guid.NewGuid().ToString("B") : VCRuntimeServicingPolicy.UpgradeCode(arch);
        var yaml = $"PackageIdentifier: {package}\nPackageVersion: {release.Version}\nManifestType: installer\n"
            + $"InstallerType: burn\nScope: machine\nProductCode: '{Guid.NewGuid():B}'\n"
            + $"AppsAndFeaturesEntries:\n- UpgradeCode: '{family}'\n"
            + (variant == "nested" ? "" : $"InstallerSuccessCodes: [{(variant == "wrong-code" ? 999 : 3010)}]\n")
            + $"Installers:\n- Architecture: {(variant == "wrong-architecture" ? "arm64" : arch)}\n"
            + $"  InstallerUrl: https://download.visualstudio.microsoft.com/download/pr/fixture/VC_redist.{arch}.exe\n"
            + $"  InstallerSha256: {new string('B', 64)}\n"
            + (variant switch {
                "nested" => "  InstallerSuccessCodes: [3010]\n",
                "override" => "  InstallerSuccessCodes: [1234]\n",
                "auth" => "  Authentication: {}\n",
                "mixed" => "- Architecture: x86\n  InstallerType: exe\n",
                _ => ""
            });
        var selection = new NativeInstallerAccess.Inspection(
            new(package, release.Version, release.Channel, InstallerAccess.SelfElevating), variant == "other-type" ? "exe" : "burn");
        var native = new NativeInstallOutcome(variant == "other-status" ? "InstallError" : "Ok",
            variant == "native-error" ? -1 : null, variant == "initiated" ? 1641u : 3010u);
        native = NativeUpdateVerification.WithRuntimeRestart(native, selection.SupportsRuntimeRestart(app, release, yaml));
        var result = NativeUpdateVerification.Complete(row, native, false, null, VersionRelation.Unknown, null);
        Assert.Equal(restart, result.RestartReported);
        Assert.Equal(restart, BatchItemOutcome.Classify(result) == BatchItemDisposition.RestartRequired);
        Assert.False(result.VerifiedUpdated);
        Assert.False(result.BatchStopRequested);
        if (restart)
        {
            Assert.Contains("Restart Windows", result.Message);
            Assert.DoesNotContain("Refresh", result.Message);
            Assert.Null(result.PreparationFailure);
        }
    }

    private static string Manifest(string type) =>
        $"PackageIdentifier: Fixture.Editor\nPackageVersion: 2.0\nManifestType: installer\nInstallerType: {type}\nInstallers:\n"
        + $"- Architecture: x64\n  InstallerSha256: {new string('A',64)}\n  InstallerUrl: https://downloads.example.org/editor.msi\n";

    [Fact]
    public void MixedOrUnknownInstallersDoNotInferRebootFromAnExitCode()
    {
        var release = Offer().Catalog.Latest!;
        var mixed = Manifest("msi") + "- Architecture: x86\n  InstallerType: exe\n"
            + $"  InstallerSha256: {new string('1',64)}\n  InstallerUrl: https://downloads.example.org/setup.exe\n";
        Assert.NotNull(AppUpdateGuards.NativeManifestFingerprint(release, mixed, out var msi));
        Assert.False(msi);
        var preview = new NativeInstallerAccess.Inspection(
            new(release.PackageId, release.Version, release.Channel, InstallerAccess.Standard), "msi");
        Assert.False(preview.SupportsMsiCodes(msi));
        Assert.False((preview with { Type = "exe" }).SupportsMsiCodes(true));
        Assert.False((preview with { Check = preview.Check with { Access = InstallerAccess.Unconfirmed } }).SupportsMsiCodes(true));
        var old = Offer();
        old = old with { Catalog = old.Catalog with { Latest = release with { InstallerType = "msi" } } };
        Assert.False(NativeUpdateVerification.Complete(old, new("Ok", 0, 3010), false, null,
            VersionRelation.Unknown, null).RestartReported);
    }

    [Fact]
    public void UnknownAndFailedEvidenceCannotLookLikePendingActivation()
    {
        var result = Observe(Offer(), "1.0", VersionRelation.Less);
        Assert.Equal(BatchItemDisposition.PendingActivation, BatchItemOutcome.Classify(result));
        foreach (var invalid in new[] { result with { HResult = -1 }, result with { InstallerCode = 1 },
            result with { NativeStatus = null }, result with { Status = "InstallError" },
            result with { CompletionEvidence = UpdateCompletionEvidence.NoMutation },
            Observe(Offer(), "1.0", VersionRelation.Unknown), Observe(Offer(), "1.0", VersionRelation.Less, false) })
            Assert.NotEqual(BatchItemDisposition.PendingActivation, BatchItemOutcome.Classify(invalid));
    }

    [Fact]
    public void HeldAttemptSurvivesRefreshUntilTheSameInstallationIsProvenOrReviewed()
    {
        var row = NativeScanFixture.Available(Offer());
        var now = DateTimeOffset.UtcNow;
        var release = row.Catalog.Latest!;
        var target = new UpdatePlanCandidate("winget", UpdatePlanningRequest.Fingerprint(row.Installed),
            new(release.PackageId, release.Version, release.Channel, ReleaseAuthority.CommunityCatalog),
            release.SourceId, release.PackageId, release.Version, "1.0", "machine", null, VersionRelation.Greater,
            UpdateExecutionAuthority.NativeInstalledBinding, now.AddMinutes(-3));
        UpdateJournalReadResult Attempts(bool restart) => new(UpdateJournalState.NeedsReconciliation,
            [new(Guid.NewGuid(), row.Installed, target, now.AddMinutes(-2), now.AddMinutes(-1),
                UpdateCompletionEvidence.NativeOperationCompleted, new("Ok", 0, 0, restart))], "");
        var uptime = TimeSpan.FromHours(1);
        Assert.Equal(PreviousUpdate.None, InstallFollowUp.For(row, null, now, uptime));
        Assert.Equal(PreviousUpdate.None, InstallFollowUp.For(Offer("user"), Attempts(true), now, uptime));
        Assert.Equal(PreviousUpdate.Restart, InstallFollowUp.For(row, Attempts(true), now, uptime));
        Assert.Equal(PreviousUpdate.ReviewIndividually, InstallFollowUp.For(row, Attempts(false), now, uptime));
        Assert.Equal(PreviousUpdate.ReviewIndividually, InstallFollowUp.For(row, Attempts(true), now, TimeSpan.FromSeconds(5)));
        var next = NativeScanFixture.Available(row with
        {
            Installed = row.Installed with { InstalledVersion = "2.0" },
            Catalog = row.Catalog with { Latest = release with { Version = "3.0" } }
        });
        Assert.Equal(PreviousUpdate.None, InstallFollowUp.For(next, Attempts(false), now, uptime));
        Assert.False(RowPresentation.CanReviewHere(row with { FollowUp = PreviousUpdate.Restart }, now));
        Assert.Equal("Review again", RowPresentation.NativeActionLabel(row with { FollowUp = PreviousUpdate.ReviewIndividually }));
        Assert.DoesNotContain("FollowUp", JsonSerializer.Serialize(row with { FollowUp = PreviousUpdate.Restart }));
    }

    private static async Task AdvanceUntilDone(ManualClock clock, Task task)
    {
        for (var i = 0; i < 100 && !task.IsCompleted; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5);
        }
        Assert.True(task.IsCompleted);
    }

    private sealed class Scan : IInventoryReader, ICatalogResolver
    {
        public int Calls;
        public Task<InventorySnapshot> ReadAsync(CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow));
        }
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) => throw new InvalidOperationException();
    }
}
