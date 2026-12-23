using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;
using Upracadabra.Tests;

namespace Upracadabra.App;

public partial class MainWindow
{
    // Offscreen, synthetic only. This code is omitted from both distributable builds.
    internal static async Task VerifySignatureAsync(string directory)
    {
        var app = (App)Application.Current;
        var vm = CreateMockupValidationViewModel();
        var rows = SignatureRows();
        void Load(IEnumerable<AppRow> data) => vm.SetSnapshot(new(data.ToArray(), [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        var current = Enumerable.Range(1, 17).Select(i =>
        {
            var row = SampleOffer($"Demo.Editor{i}", $"Text editor {i:D2}", "Sample publisher", "1.1", "1.1");
            return row with { Status = AppStatus.NoNewerCatalogVersion, Catalog = row.Catalog with { Relation = VersionRelation.Equal } };
        });
        Load(rows.Concat(current));
        var window = new MainWindow(vm, null, null, presentationOnly: true)
        {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Opacity = 0
        };
        window.SourceInitialized += (_, _) => { window.Left = -14000; window.Top = -14000; };
        window.Show();
        async Task Layout(int width = 0, int height = 0)
        {
            if (width > 0) { window.Width = width; window.Height = height; }
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        }
        async Task Capture(string state, int width = 0, int height = 0)
        {
            await Layout(width, height);
            var area = window.WindowArea;
            foreach (var row in DialogPreviewChildren(window.ApplicationsGrid).OfType<DataGridRow>())
                Require(row.MinHeight is >= 44 and <= 60, "Inventory row minimum was outside the supported range.");
            var bitmap = new RenderTargetBitmap((int)area.ActualWidth, (int)area.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(area);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, "Signature-" + state + ".png"));
            encoder.Save(file);
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        await Layout();
        var chrome = vm.GridRows.Single(r => r.Installed.Name == "Google Chrome");
        vm.SelectedKey = MainWindowViewModel.RowKey(chrome);
        await Capture("Compact", 1040, 624);
        await Capture("Light", 1440, 900);
        var settings = ModalContent.Settings(vm, true);
        var openSettings = window.ShowModalAsync(settings);
        await Capture("Settings");
        var theme = settings.Body.Children.OfType<CheckBox>().Single(c => c.Content as string == "Dark mode");
        theme.IsChecked = true;
        window.CompleteModal(false);
        await openSettings;
        await Capture("Dark");
        Require(vm.Options.DarkMode && window.UpdateAllButton.IsEnabled, "Settings did not restore the list actions.");
        Require(vm.TrySaveOptions(vm.Options with { DarkMode = false }), "Could not switch back to light mode.");
        var about = window.ShowAboutAsync();
        await Capture("About");
        window.CompleteModal(false);
        await about;
        await Capture("Small", 600, 480);
        await Layout(1040, 624);
        Require(vm.Plan.Selected.Count == 4, "Unexpected eligible rows: " + string.Join(", ", vm.Plan.Selected.Select(x => x.Installed.Name)));
        Require(vm.SelectedRow == chrome, "Selection changed during resize to " + vm.SelectedRow?.Installed.Name);
        window.NextApp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Layout();
        Require(!ReferenceEquals(window.detailRow, chrome), "Next app did not change selection.");
        window.PreviousApp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Layout();
        Require(ReferenceEquals(window.detailRow, chrome), "Previous app did not restore selection.");
        var toggle = DialogPreviewChildren(window.ApplicationsGrid).OfType<CheckBox>()
            .Single(c => c.IsVisible && ReferenceEquals(c.DataContext, chrome));
        toggle.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        window.PlanTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Capture("Plan");
        Require(window.PlanHost.IsVisible && window.planChecks.Count == 4 && window.planChecks[chrome].IsChecked == false, "Plan selection out of sync.");
        vm.SearchText = "Google Chrome";
        await Layout();
        Require(!window.UpdateAllButton.IsEnabled && vm.Plan.Selected.Count == 0, "Hidden selection was included.");
        vm.SearchText = "";
        await Layout();
        Require(window.ReviewLabel.Text == "Review 3 apps", "Search did not restore the plan.");
        var backend = new OwnerAcceptanceBackend();
        async Task CancelReview(int count)
        {
            var prepared = backend.Prepares;
            var operation = window.RunPlanAsync(vm.Plan, new(backend), new(backend));
            await Layout();
            var review = window.currentModal;
            Require(review is { IsUpdatePanel: true } && review.Body.Children.OfType<UpdateAppCard>().Count() == count
                && backend.Prepares - prepared == count && !window.AppUpdateBanner.IsVisible, "Wrong number or presentation of prepared items.");
            Require(!window.HeadingText.Text.StartsWith("Updating", StringComparison.Ordinal), "No updates are running during review.");
            await Capture(count > 1 ? "Subset" : "Single");
            if (count > 1)
            {
                await Capture("Batch", 1440, 900);
                Require(window.FlowTitle.IsVisible && review!.ConfirmButton.IsVisible, "The wide review lost its heading or actions.");
                await Layout(1040, 624);
            }
            review!.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await operation.WaitAsync(TimeSpan.FromSeconds(4));
            Require(backend.Applies == 0 && window.UpdateAllButton.IsEnabled && !vm.HasUpdateCommand, "Cancel did not return safely.");
        }
        await CancelReview(3);
        vm.SearchText = "Git";
        await Layout();
        await CancelReview(1);
        vm.SearchText = "";
        vm.SourceFilter = UpdateSource.Store;
        await Layout();
        Require(vm.GridRows.Count == 1 && vm.Plan.Selected.Count == 0 && !window.BatchBar.IsVisible, "Store filter included a batch.");
        vm.SourceFilter = UpdateSource.All;
        vm.AllApps = true;
        await Capture("All-apps", 1152, 720);
        Require(vm.GridRows.Count == 24 && !window.BatchBar.IsVisible, "All apps did not show the entire sample.");
        vm.UpdatesOnly = true;
        vm.IncludeInPlan(null, true);
        window.PlanTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Load(rows.Concat(Enumerable.Range(1, 20).Select(i => SampleOffer($"Demo.Office{i}", $"Office utility {i:D2}", "Sample publisher", "1.1", "1.2"))));
        await Capture("Long-plan", 1220, 730);
        Require(window.PlanScroll.ScrollableHeight > 0 && window.PlanReview.IsVisible, "Long queue cannot be scrolled independently.");
        var chosen = vm.ResolvePlan(vm.Plan);
        Require(chosen.Count == 24, "Unexpected selection count.");
        var page = ModalContent.Batch(new(chosen.Select(r => new BatchReviewItem(r, new(r, r.Installed.Publisher, [], [], false, DateTimeOffset.UtcNow), null)).ToArray(), DateTimeOffset.UtcNow));
        var review = window.ShowModalAsync(page);
        await Capture("Review");
        Require(window.FlowPresenter.Content == page && page.ConfirmButton.IsVisible && !window.BatchBar.IsEnabled, "Review is not docked.");
        await Capture("Review-small", 600, 480);
        Require(window.ModalPresenter.Content == page && page.ConfirmButton.IsVisible, "Review did not survive a resize.");
        await Layout(1040, 624);
        Require(window.FlowPresenter.Content == page, "Review did not return.");
        window.CompleteModal(false);
        Require(!await review, "Review should be declined.");
        var terms = ModalContent.Update(new(chosen[0], "Sample", [], [new("Sample terms", "For testing only.", "")], false, DateTimeOffset.UtcNow));
        var pending = window.ShowModalAsync(terms);
        await Layout();
        Require(!terms.ConfirmButton.IsEnabled, "Terms defaulted to accepted.");
        terms.Acceptances.Values.Single().IsChecked = true;
        await Layout(740, 540);
        await Layout(1040, 624);
        Require(terms.ConfirmButton.IsEnabled && terms.CaptureLegalAcceptances().Count == 1, "Terms were reset on resize.");
        window.CompleteModal(false);
        await pending;
        var progress = new UpdateProgressContent(() => { }, window.HideUpdateProgress);
        window.activeUpdateProgress = progress;
        progress.SetQueue(chosen);
        window.PresentUpdateProgress();
        progress.Update(chosen[0], 1, 24, new(AppUpdatePhase.Preparing), false, true, false);
        await Layout();
        for (int i = 1; i < 17; i++)
            progress.Update(chosen[i], i + 1, 24, new(AppUpdatePhase.Downloading, 63), false, true, false);
        await Capture("Progress");
        var lastOffset = progress.QueueScroll.VerticalOffset;
        window.HideUpdateProgress();
        await Layout();
        Require(progress.Hidden && window.BatchResultsButton.IsVisible && window.FlowPresenter.Content is null, "Unable to hide progress.");
        window.BatchResultsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Layout();
        Require(!progress.Hidden && window.FlowPresenter.Content == progress, "Unable to restore progress.");
        Require(progress.QueueScroll.VerticalOffset > 0 && progress.HideButton.IsVisible, "Progress did not follow the current app.");
        Require(progress.QueueScroll.VerticalOffset >= lastOffset - 1, "Lost the active position after restoring progress.");
        progress.Finish();
        window.activeUpdateProgress = null;
        window.DetachUpdateHost(progress);
        var results = ModalContent.UpdateDetails(new(chosen.Select(r => new BatchItemOutcome(r, BatchItemDisposition.Updated, "Version verified.") { ConfirmedRow = r }).ToArray(), chosen.Count, false));
        var closed = window.ShowModalAsync(results);
        await Capture("Results");
        window.CompleteModal(false);
        await closed;
        Require(window.ApplicationsGrid.IsEnabled && window.PlanHost.IsEnabled, "List did not recover after results.");
        app.HighContrastPreview = true;
        app.ApplyAccessibilityColors();
        window.UpdateSummary();
        await Capture("Contrast");
        window.Close();
    }

    private static AppRow SampleOffer(string id, string name, string publisher, string version, string target)
    {
        const string source = ManifestResolver.PublicSourceId;
        var installed = new InstalledApp(id, name, publisher, version, "x64", "machine", "", ["Fixture"])
            { ProductCode = id, InstallerType = "msi" };
        if (id is "Git.Git" or "Bitwarden.Bitwarden")
        {
            var key = id == "Git.Git" ? "Git_is1" : "173a9bac-6f0d-50c4-8202-4744c69d091a";
            var parsed = RegistryInventoryParser.Parse(new(key, name, version, publisher, "machine", "64", false, ""))!;
            var code = parsed.ProductCode ?? key.ToLowerInvariant();
            var local = $@"ARP\Machine\X64\{key}";
            var native = new InstalledApp($"product:{code}:machine", name, publisher, version, null, "machine", "", ["WinGet installed catalog"])
            {
                CatalogPackageId = local, ProductCode = code, InstallerType = "exe",
                IdentityEvidence = [new("winget-arp", local, name, publisher, version, "machine")]
            };
            installed = InventoryReader.Merge([parsed, native]).Single();
        }
        var binding = new ProviderBinding("winget", source, id, installed.Channel, installed.Identity,
            installed.Scope, installed.Architecture, installed.ProductCode, installed.PackageFamilyName)
        {
            BindIdentityEvidence = true, InstalledName = name, InstalledPublisher = publisher, InstalledVersion = version,
            IdentityEvidence = installed.IdentityEvidence, ObservedChannels = installed.ObservedChannels, InstanceCorrelation = installed.InstanceCorrelation
        };
        var catalog = new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
            new(source, id, target, "", "x64", installed.InstallerType!, null) { Scope = "machine", IsApplicable = true },
            VersionRelation.Greater, DateTimeOffset.UtcNow, "Fixture")
            { NativeBinding = binding, ProductPage = id == "Google.Chrome" ? new("https://www.google.com/chrome/") : null };
        return NativeScanFixture.Available(new(installed, catalog, AppStatus.UpdateAvailable, false));
    }

    private static AppRow[] SignatureRows()
    {
        const string family = "SpotifyAB.SpotifyMusic_0123456789abc";
        const string full = "SpotifyAB.SpotifyMusic_1.281.426.0_x64__0123456789abc";
        var installed = new InstalledApp("family:" + family + ":user", "Spotify", "Spotify AB", "1.281.426.0", "x64", "user", "", ["Fixture"])
        {
            PackageFamilyName = family, InstallerType = "msix",
            IdentityEvidence = [new("msix", family, "SpotifyAB.SpotifyMusic", "Spotify AB", "1.281.426.0", "user", FullName: full, Architecture: "x64")]
        };
        var store = new StoreAssessment(StoreCheckOutcome.UpdateAvailable, "microsoft-store-cli-scoped-v1", "22608.1401.7.0",
            UpdatePlanningRequest.Fingerprint(installed), StoreIdentityKind.MsixFamily, family, full, "1.281.426.0", "user",
            "x64", DateTimeOffset.UtcNow, "Fixture") { ProductPage = new("https://apps.microsoft.com/detail/9ABC01234567") };
        var catalog = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "Fixture") { Store = store };
        var python = SampleOffer("Python.Python.3.15", "Python 3.15", "Python Software Foundation", "3.15.0", "3.15.2");
        var copy = python.Catalog.InstalledCopy!;
        var assessment = copy.UpdateAssessment!;
        python = python with { Catalog = python.Catalog with { InstalledCopy = copy with
            { UpdateAssessment = assessment with { Installer = assessment.Installer! with { Access = InstallerAccess.Unconfirmed } } } } };
        var edge = SampleOffer("Microsoft.Edge", "Microsoft Edge", "Microsoft Corporation", "148.0.3967.54", "148.0.3967.75");
        var guide = new Uri("https://support.microsoft.com/en-us/edge/getting-the-latest-microsoft-edge-update-just-got-easier");
        var edgeBinding = edge.Catalog.NativeBinding! with { ProviderId = DesktopReleases.Id, SourceId = "edgeupdates.microsoft.com" };
        var release = new ReleaseObservation(edgeBinding, edge.Catalog.Latest!.Version, VersionRelation.Greater,
            ObservationState.Fresh, DateTimeOffset.UtcNow, null, null, guide, "Fixture");
        return [
            SampleOffer("Bitwarden.Bitwarden", "Bitwarden", "Bitwarden Inc.", "2026.8.0", "2026.8.2"),
            SampleOffer("Git.Git", "Git", "The Git Development Community", "2.53.0", "2.54.1"),
            SampleOffer("Google.Chrome", "Google Chrome", "Google LLC", "148.0.7778.96", "148.0.7778.126"),
            SampleOffer("Microsoft.VisualStudioCode", "Visual Studio Code", "Microsoft Corporation", "1.112.0", "1.112.3"),
            python,
            new(installed, catalog, AppStatus.UpdateAvailable, false),
            edge with { Catalog = edge.Catalog with { InstalledCopy = null, DisplayLatest = release,
                Observations = [release], OfficialPageActions = [new(edgeBinding, guide, release.CheckedAt, "Fixture")] } }
        ];
    }
}
