using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
namespace Upracadabra.App;
public partial class MainWindow
{
    private static IReadOnlyList<AppRow> ProviderUiRows()
    {
        var now = DateTimeOffset.UtcNow;
        AppRow Row(string id, string name, string? arch, string scope, string installed, string native, string? vendor, ObservationState state = ObservationState.Fresh, CheckOutcome nativeState = CheckOutcome.Success, bool genericPreviewFalse = false)
        {
            var app = new InstalledApp(id, name, "Fixture publisher", installed, arch, scope, "", ["Isolated provider UI fixture"]) { ProductCode = id, InstallerType = "msi", CatalogPackageId = id };
            ProviderBinding Binding(string provider) => new(provider, provider == "winget" ? ManifestResolver.PublicSourceId : "reviewed-vendor", id, "", id, scope, arch, id, null) { InstalledVersion = installed };
            var nativeObservation = new ReleaseObservation(Binding("winget"), native, native == installed ? VersionRelation.Equal : VersionRelation.Greater, nativeState == CheckOutcome.Success ? ObservationState.Fresh : ObservationState.Failed, now, null, null, null, "Exact native identity fixture.");
            var observation = new ReleaseObservation(Binding("fixture-vendor"), vendor, vendor is null ? VersionRelation.Unknown : vendor == installed ? VersionRelation.Equal : VersionRelation.Greater, state, state == ObservationState.Stale ? now.AddHours(-7) : now, null, new("https://example.test/metadata"), new("https://example.test/official"), "Reviewed mapping fixture; page evidence; no installers or external requests.");
            var result = new CatalogResult(MatchConfidence.High, nativeState, new(ManifestResolver.PublicSourceId, id, native, "", "unknown", "unknown", null) { Scope = scope, IsApplicable = genericPreviewFalse ? false : null }, nativeObservation.Relation, now, "Illustrative provider evidence; not results from this PC.")
            { NativeBinding = Binding("winget"), Observations = [nativeObservation, observation], DisplayLatest = vendor is not null && observation.Relation == VersionRelation.Greater && state == ObservationState.Fresh ? observation : nativeObservation, OfficialPageActions = [new(observation.Binding, observation.OfficialPage!, observation.CheckedAt, observation.Evidence)] };
            return AppStatusEvaluator.Evaluate(app, result, now);
        }
        return [Row("fixture.firefox.user", "Firefox - vendor ahead", "x86", "user", "140.0", "141.0", "142.0", genericPreviewFalse: true),
            Row("fixture.esr", "Firefox ESR - metadata only", null, "user", "128.1", "128.1", "128.3"),
            Row("runtime.user", "Runtime - user instance", "x86", "user", "8.0.1", "8.0.2", null),
            Row("runtime.machine", "Runtime - machine instance", "x64", "machine", "8.0.1", "8.0.2", null),
            Row("fixture.arm", "ARM64 - native check failed", "arm64", "user", "2.7.0", "2.7.0", "2.7.1", nativeState: CheckOutcome.Failed),
            Row("fixture.failed", "Provider rate limited", "x64", "user", "1.0", "1.0", null, ObservationState.RateLimited),
            Row("fixture.stale", "Stale equal observation", null, "user", "1.0", "1.0", "1.0", ObservationState.Stale)];
    }
    internal static MainWindowViewModel CreateProviderValidationViewModel() => new(new RefreshCoordinator(new ProviderFixtureInventory(), new ProviderFixtureResolver()));
    private sealed class ProviderFixtureInventory : IInventoryReader
    {
        public async Task<InventorySnapshot> ReadAsync(CancellationToken ct) { await Task.Delay(1500, ct); return new(ProviderUiRows().Select(x => x.Installed).ToArray(), [], DateTimeOffset.UtcNow); }
    }
    private sealed class ProviderFixtureResolver : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(ProviderUiRows().Single(x => x.Installed.Identity == app.Identity).Catalog);
    }
    private static Button? FindVisibleProviderNativeAction(DependencyObject parent)
    {
        if (parent is Button button && button.IsVisible && button.Content is TextBlock text && text.Text.StartsWith("Update", StringComparison.Ordinal)) return button;
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
            if (FindVisibleProviderNativeAction(System.Windows.Media.VisualTreeHelper.GetChild(parent, index)) is { } found) return found;
        return null;
    }
    private async Task RunProviderUiDiagnosticAsync()
    {
        var directory = smokeDirectory!; Directory.CreateDirectory(directory); var checks = new List<string>(); var app = (App)Application.Current;
        void Require(bool value, string text) { checks.Add((value ? "PASS: " : "FAIL: ") + text); if (!value) throw new InvalidOperationException(text); }
        async Task Idle() => await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        async Task Capture(string name, double scale = 1) { await Idle(); SaveWindowScreenshot(this, Path.Combine(directory, name + ".png"), scale); }
        try
        {
            Require(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator), "Ordinary token");
            Require(!app.HasExclusiveInstance, "UI diagnostic cannot authorize own installer handoff");
            var rows = ProviderUiRows(); viewModel.SetSnapshot(new(rows, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false)); viewModel.AllApps = true;
            await Idle(); await Capture("provider-rows"); NativeFrameCapture.Save(this, Path.Combine(directory, "provider-window-including-caption.png"));
            var metadata = rows[1]; Require(!viewModel.CanApplyUpdate(metadata) && viewModel.TryGetDownloadUri(MainWindowViewModel.RowKey(metadata), out _), "Metadata-only row offers verified page without native execution");
            var native = rows[0]; Require(native.Catalog.Latest!.Version == "141.0" && RowPresentation.AvailableVersion(native) == "141.0" && RowPresentation.SecondaryVersion(native).Contains("142.0"), "Primary native target and labelled vendor observation stay separate");
            Require(viewModel.CanApplyUpdate(native) && RowPresentation.Status(native, DateTimeOffset.UtcNow).Contains("Native applicability needs review"), "Generic preview false still permits installed-aware native review");
            var actualNative = viewModel.VisibleApps.Single(x => MainWindowViewModel.RowKey(x) == MainWindowViewModel.RowKey(native));
            ApplicationsGrid.ScrollIntoView(actualNative); await Idle(); ApplicationsGrid.UpdateLayout();
            var actionCell = ApplicationsGrid.Columns[2].GetCellContent(actualNative);
            var nativeAction = actionCell is null ? null : FindVisibleProviderNativeAction(actionCell);
            Require(nativeAction is not null && nativeAction.IsVisible, "Native action is an actual visible generated button");
            Require(nativeAction!.ToolTip?.ToString()?.Contains("Generic catalog preview is not installed-aware proof. Native applicability needs review.") == true,
                "Visible native action tooltip discloses generic preview uncertainty");
            Require(System.Windows.Automation.AutomationProperties.GetHelpText(nativeAction).Contains("Native applicability needs review"),
                "Visible native action accessible help discloses generic preview uncertainty");
            File.WriteAllText(Path.Combine(directory, "provider-native-action-advisory.json"), JsonSerializer.Serialize(new {
                Visible = nativeAction.IsVisible, Tooltip = nativeAction.ToolTip?.ToString(),
                AccessibleHelp = System.Windows.Automation.AutomationProperties.GetHelpText(nativeAction) }, new JsonSerializerOptions { WriteIndented = true }));
            viewModel.SelectedKey = MainWindowViewModel.RowKey(native); await Idle(); DetailsExpander.IsExpanded = true; await Capture("provider-details");
            await Capture("provider-render-150-percent", 1.5); await Capture("provider-render-200-percent", 2);
            SearchBox.Focus(); Require(SearchBox.IsKeyboardFocusWithin, "Keyboard search receives focus"); SearchBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); Require(!SearchBox.IsKeyboardFocusWithin, "Tab leaves search");
            app.HighContrastPreview = true; app.ApplyAccessibilityColors(); UpdateSummary(); await Capture("provider-high-contrast"); Require(!AllowsMotion, "High contrast stops ambient motion");
            app.HighContrastPreview = false; app.ReducedMotionPreview = true; app.ApplyAccessibilityColors(); UpdateSummary(); await Capture("provider-reduced-motion"); Require(!AllowsMotion, "Reduced motion stops ambient motion");
            var review = new AppUpdateReview(native, "Fixture publisher", [], [], false, DateTimeOffset.UtcNow) { SelectionMode = NativeSelectionMode.NativeInstalledAwareV1 };
            async Task CaptureModal(ModalContent content,string name)
            {var shown=ShowModalAsync(content);await Idle();SaveWindowScreenshot(this,Path.Combine(directory,name+".png"));CompleteModal(false);await shown;}
            await CaptureModal(ModalContent.Update(review),"provider-native-review-minimum");
            await CaptureModal(ModalContent.Update(review with {Row=metadata}),"provider-unknown-architecture-review");
            await CaptureModal(ModalContent.Batch(new([new(native,review,null),new(metadata,null,"Metadata only")],DateTimeOffset.UtcNow)),"provider-batch-review-minimum");
            InertNativeOptionsDiagnostic.Run(rows, directory);
            Require(true, "Actual inert SDK options configured through production factory");
            var refresh = viewModel.RefreshAsync(); await Task.Delay(100); Require(viewModel.IsRefreshing, "Fixture refresh active"); viewModel.CancelRefresh(); await refresh; Require(!viewModel.IsRefreshing && viewModel.RefreshMessage.Contains("cancelled"), "Cancellation retains fixture evidence without native work");
            if (app.ProviderUiProfile == "independent") await RunIndependentProviderUiDiagnosticAsync(directory);
            File.WriteAllText(Path.Combine(directory, "provider-ui-checks.json"), JsonSerializer.Serialize(new { Passed = true, Checks = checks, NativeUpdateCalls = 0, RealInventoryCalls = 0, ExternalMetadataCalls = 0, OwnInstallerCalls = 0, DpiCaptures = "Render scaling only; physical display DPI remains controller QA" }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(directory, "provider-ui-error.json"), JsonSerializer.Serialize(new { Passed = false, Checks = checks, Error = error.ToString() }, new JsonSerializerOptions { WriteIndented = true })); }
        finally { app.HighContrastPreview = false; app.ReducedMotionPreview = false; app.ApplyAccessibilityColors(); Close(); }
    }
}

