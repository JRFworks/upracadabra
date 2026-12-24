using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using Upracadabra.Core.Refresh;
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
        var inventory = new SignatureInventory();
        var vm = new MainWindowViewModel(new RefreshCoordinator(inventory, inventory));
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
        async Task Capture(string state, int width = 0, int height = 0, double scale = 1)
        {
            await Layout(width, height);
            var area = window.WindowArea;
            foreach (var row in DialogPreviewChildren(window.ApplicationsGrid).OfType<DataGridRow>())
                Require(row.MinHeight is >= 44 and <= 60, "Inventory row minimum was outside the supported range.");
            var bitmap = new RenderTargetBitmap((int)Math.Round(area.ActualWidth * scale), (int)Math.Round(area.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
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

        bool HasSeparateHeader() => DialogPreviewChildren(window.ApplicationsGrid).OfType<Border>()
            .Any(b => b.Name == "SeparateHeader" && b.IsVisible);
        static void CheckSwitch(CheckBox box)
        {
            FrameworkElement Part(string name) => (FrameworkElement)box.Template.FindName(name, box);
            var knob = Part("Knob");
            var rail = Part("Rail");
            var offset = knob.TranslatePoint(new Point(), rail);
            Require(Math.Abs(knob.ActualWidth - knob.ActualHeight) < .1 && knob.ActualWidth >= 15.9
                && offset.Y >= 3 && offset.Y + knob.ActualHeight <= rail.ActualHeight - 3
                && offset.X >= 3 && offset.X + knob.ActualWidth <= rail.ActualWidth - 3
                && (box.IsChecked == true ? offset.X > rail.ActualWidth / 2 : offset.X < rail.ActualWidth / 2)
                && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(knob) is null,
                $"The switch thumb is clipped at {VisualTreeHelper.GetDpi(knob).DpiScaleX:P0} scaling.");
        }

        await Layout();
        // Measure the production template at each pixel scale, with the focus
        // ring visible, without giving the offscreen window keyboard focus.
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var box = new CheckBox { Style = window.ShowAdditionalAppsSwitch.Style, UseLayoutRounding = true };
            VisualTreeHelper.SetRootDpi(box, new DpiScale(scale, scale));
            box.ApplyTemplate();
            ((Border)box.Template.FindName("SwitchFocus", box)).SetCurrentValue(VisibilityProperty, Visibility.Visible);
            foreach (bool enabled in new[] { false, true })
            {
                box.IsChecked = enabled;
                box.Measure(new Size(320, 36));
                box.Arrange(new Rect(0, 0, 320, 36));
                box.UpdateLayout();
                CheckSwitch(box);
            }
        }
        if (!app.IsHighContrast) await window.CheckLogoRecyclingAsync(rows.Single(r => r.Installed.Name == "Spotify"));
        var chrome = vm.GridRows.Single(r => r.Installed.Name == "Google Chrome");
        vm.SelectedKey = MainWindowViewModel.RowKey(chrome);
        await Capture("Compact", 1040, 624);
        var copyWriter = ModalContent.WriteClipboard;
        string? copied = null;
        try
        {
            ModalContent.WriteClipboard = value => copied = value;
            var panel = (ModalContent)window.DetailHost.Content;
            var details = panel.Body.Children.OfType<Expander>().Single(e => Equals(e.Header, "Technical details"));
            var copy = (Button)details.Tag;
            Require(!details.IsExpanded && copy.IsVisible && copy.TranslatePoint(new(), details).X > details.ActualWidth / 2,
                "The collapsed details header does not expose a right-side copy action.");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(copied == RowDetailsFormatter.Facts(chrome, DateTimeOffset.UtcNow) && !details.IsExpanded, "Wrong app was copied.");
            details.IsExpanded = true;
            await Layout();
            Require(copy.IsVisible, "Expanding hid the details copy icon.");
        }
        finally { ModalContent.WriteClipboard = copyWriter; }
        await Capture("Light", 1440, 900);
        Require(window.BatchTitle.IsVisible && HasSeparateHeader(), "Mixed update groups lost their labels.");
        var settings = ModalContent.Settings(vm, true);
        var openSettings = window.ShowModalAsync(settings);
        await Capture("Settings");
        foreach (var option in settings.Body.Children.OfType<CheckBox>()) CheckSwitch(option);
        var confirmation = settings.Body.Children.OfType<CheckBox>().Single(c => c.Content as string == "Confirm individual updates");
        Require(confirmation.IsChecked == true, "Individual updates should start with review enabled.");
        confirmation.IsChecked = false;
        Require(!vm.Options.ConfirmIndividualUpdates, "The confirmation setting was not applied immediately.");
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
        Require(window.ColumnTitles.IsVisible && window.AppDetailsButton.IsVisible, "Small windows lost app details or sorting.");
        window.AppDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Layout();
        Require(window.currentModal is not null, "App details could not be opened in compact mode.");
        window.CompleteModal(false);
        await Layout();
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
        Require(window.BatchBar.IsVisible && !window.BatchTitle.IsVisible && !HasSeparateHeader(),
            "The batch-only view needs selection controls without group headings.");
        await Capture("Selection-only");
        await CancelReview(1);
        var individual = vm.GridRows.Single();
        var direct = new SignatureUpdateBackend();
        var oneClick = window.ReviewAndApplyAppUpdateAsync(individual, new(direct), individualAction: true);
        await Layout();
        Require(direct.Prepares == 2 && direct.Applies == 1 && window.currentModal is not null,
            "One click should recheck the target, start just one update, then show results.");
        window.CompleteModal(false);
        await oneClick.WaitAsync(TimeSpan.FromSeconds(4));
        await Layout();
        async Task RequireReview(bool terms, bool fromPlan)
        {
            var guarded = new SignatureUpdateBackend(terms);
            var pending = fromPlan ? window.RunPlanAsync(vm.Plan, new(guarded), new(guarded)) :
                window.ReviewAndApplyAppUpdateAsync(individual, new(guarded), individualAction: true);
            await Layout();
            Require(guarded.Prepares == 1 && guarded.Applies == 0 && window.currentModal?.IsUpdatePanel == true,
                "A required review was bypassed.");
            window.currentModal!.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(guarded.Applies == 0, "Cancel started an update.");
        }
        await RequireReview(terms: false, fromPlan: true);
        await RequireReview(terms: true, fromPlan: false);
        Require(vm.TrySaveOptions(vm.Options with { ConfirmIndividualUpdates = true }), "Could not restore confirmations.");
        await RequireReview(terms: false, fromPlan: false);
        vm.SearchText = "";
        vm.SourceFilter = UpdateSource.Store;
        await Layout();
        Require(vm.GridRows.Count == 1 && vm.Plan.Selected.Count == 0 && !window.BatchBar.IsVisible && !HasSeparateHeader(),
            "The filtered Store row retained a batch or a redundant heading.");
        Require(window.HeadingText.Text == "1 of 7 updates", "Filtered updates did not show the visible count.");
        window.AppUpdateBanner.Visibility = Visibility.Collapsed;
        vm.AllApps = true;
        await Capture("Filtered", 1152, 720);
        Require(window.HeadingText.Text == "1 of 24 apps" && vm.TotalCount == 24, "Source count replaced the inventory total.");
        vm.SearchText = "No such app";
        await Layout();
        Require(window.HeadingText.Text == "0 of 24 apps" && !vm.GridRows.Any(), "A filtered search miscounted rows.");
        vm.SearchText = "";
        vm.SourceFilter = UpdateSource.All;
        window.lastBatchResult = null;
        window.AppUpdateBanner.Visibility = Visibility.Collapsed;
        vm.AllApps = true;
        await Capture("All-apps", 1152, 720);
        Require(vm.GridRows.Count == 24 && !window.BatchBar.IsVisible, "All apps did not show the entire sample.");
        var titles = new[] { window.ApplicationSort, window.InstalledSort, window.AvailableSort, window.ActionSort };
        foreach (var title in titles.Skip(1).Append(titles[0]))
        {
            foreach (var arrow in new[] { "↑", "↓" })
            {
                title.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Layout();
                Require(titles.Single(t => ((string)t.Content).EndsWith(arrow, StringComparison.Ordinal)) == title
                    && titles.Where(t => t != title).All(t => ((string)t.Content).IndexOfAny(['↑', '↓']) < 0),
                    "The sort arrow did not follow the chosen column.");
                Require(title.HorizontalAlignment == HorizontalAlignment.Left, "Unaligned heading");
                if (title == window.AvailableSort)
                {
                    var now = DateTimeOffset.UtcNow;
                    Require(vm.GridRows.Take(6).All(r => RowPresentation.HasVisibleAvailableVersion(r, now))
                        && RowPresentation.StoreConfirmationOnly(vm.GridRows[6], now)
                        && vm.GridRows.Skip(7).All(r => !RowPresentation.HasVisibleAvailableVersion(r, now)),
                        "Visible versions, Store confirmations and blank cells were mixed.");
                    if (arrow == "↓") await Capture("Sorted");
                }
            }
        }
        Require(window.ApplicationsGrid.ContextMenu is null && window.HeadingText.Text == "All apps", "Obsolete sort menu or stale filter.");
        vm.SetSort(AppSortColumn.Name, false);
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
        // A fresh startup scan with no offers, including a realistically long list.
        window.panelClosed = window.showPlan = false;
        vm.UpdatesOnly = true;
        vm.SelectedKey = null;
        window.AppUpdateBanner.Visibility = Visibility.Collapsed;
        await Layout(1100, 660);
        inventory.HoldScan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanning = vm.InitializeAsync();
        try
        {
            await Capture("Checking");
            Require(vm.RefreshOperationActive, "The pending scan finished unexpectedly.");
            foreach (var tab in new[] { window.UpdatesToggle, window.AllAppsToggle })
            {
                var badge = (Border)tab.Template.FindName("Count", tab);
                var title = (AccessText)tab.Template.FindName("TabLabel", tab);
                var center = title.TranslatePoint(new(title.ActualWidth / 2, 0), tab).X;
                Require(badge.Visibility == Visibility.Collapsed && Math.Abs(center - tab.ActualWidth / 2) < 1.5,
                    "A hidden badge displaced the tab text.");
            }
        }
        finally { inventory.HoldScan.TrySetResult(); }
        await scanning;
        var notice = window.ShowStartupResultAsync();
        await Capture("No-updates");
        Require(vm.AllApps && vm.UpdateCount == 0 && vm.TotalCount == 260 && window.currentModal?.Heading == "No updates found",
            $"Empty startup did not switch to All apps ({vm.RefreshMessage}, {vm.TotalCount}, {vm.UnresolvedCount}, {window.currentModal?.Heading}).");
        window.CompleteModal(false);
        await notice;
        await Capture("Long-list");
        var scroll = DialogPreviewChildren(window.ApplicationsGrid).OfType<ScrollBar>()
            .Single(bar => bar.Orientation == Orientation.Vertical && bar.IsVisible);
        var thumb = DialogPreviewChildren(scroll).OfType<Thumb>().Single();
        Require(thumb.ActualHeight >= 33 && scroll.ActualWidth >= 14, $"Clipped long-list thumb {thumb.ActualHeight}/{scroll.ActualWidth}");
        var track = (Track)scroll.Template.FindName("PART_Track", scroll);
        var viewer = DialogPreviewChildren(window.ApplicationsGrid).OfType<ScrollViewer>().First();
        viewer.ScrollToBottom();
        await Layout();
        Require(viewer.VerticalOffset > 0 && viewer.VerticalOffset >= viewer.ScrollableHeight - 1, "End of inventory not reachable.");
        Require(track.Thumb.TranslatePoint(new(0, track.Thumb.ActualHeight), track).Y <= track.ActualHeight + 1, "Bottom thumb is cropped.");
        viewer.ScrollToTop();
        await Layout();
        Require(thumb.TranslatePoint(new(), track).Y < 1, "The handle did not return to the top.");
        Require(Equals(window.RefreshButton.Background, window.FindResource("Gold")), "Check now is not the primary action.");
        inventory.Unmatched = true;
        vm.UpdatesOnly = true;
        await vm.RefreshAsync();
        await Layout();
        Require(vm.UpdatesOnly && !window.ModalActive, "A manual check changed tabs or raised a startup dialog.");
        await Capture("Empty-updates", 1040, 624);
        Require(window.EmptyText.IsVisible && window.EmptyText.Text == "No updates found.",
            "A normal empty result still warns about routine coverage gaps.");
        var partial = window.ShowStartupResultAsync();
        await Layout();
        Require(window.currentModal?.Heading == "No updates found" &&
            window.currentModal.Body.Children.OfType<TextBlock>().Any(label => label.Text ==
                "You are up to date on all apps we were able to check! See scan details for more information."),
            "The partial scan did not describe its coverage.");
        window.CompleteModal(false);
        await partial;
        try
        {
            ModalContent.WriteClipboard = value => copied = value;
            window.ScanDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Capture("Scan");
            var dialog = window.currentModal!;
            var coverage = dialog.Body.Children.OfType<Expander>().Single(e => Equals(e.Header, "Scan coverage"));
            Require(!coverage.IsExpanded && !((StackPanel)coverage.Content).IsVisible, "Coverage was not collapsed.");
            coverage.IsExpanded = true;
            await Capture("Coverage");
            Require(((StackPanel)coverage.Content).IsVisible, "Scan coverage did not expand.");
            var copy = DialogPreviewChildren(dialog).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Copy scan details to clipboard");
            Require(copy.IsVisible && copy.TranslatePoint(new(), dialog).X > dialog.ActualWidth * .75
                && copy.TranslatePoint(new(), dialog).Y < 10, "Scan copy icon is not in the heading.");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(copied != null && copied.Contains("No matching source") && copied.Contains("Scan time")
                && copied.Contains("Version results including hidden items") && copied.Contains("Source records")
                && copied.Contains("260") && !copied.Contains("Example app"),
                "The scan copy did not match the full aggregate report.");
            window.CompleteModal(false);
            await Layout();
        }
        finally { ModalContent.WriteClipboard = copyWriter; }
        Require(vm.AllApps && vm.TotalCount == 260 && vm.GridRows.Count == 234 && !vm.ShowAdditionalApps
            && window.ShowAdditionalAppsSwitch.IsVisible && window.AllAppsToggle.Tag is 234,
            "The default view or badge included unmatched entries.");
        await Capture("Inventory", 1152, 720);
        CheckSwitch(window.ShowAdditionalAppsSwitch);
        var focus = (Border)window.ShowAdditionalAppsSwitch.Template.FindName("SwitchFocus", window.ShowAdditionalAppsSwitch);
        focus.SetCurrentValue(VisibilityProperty, Visibility.Visible);
        await Capture("Inventory-focused", 1040, 624, 1.5);
        CheckSwitch(window.ShowAdditionalAppsSwitch);
        Require(vm.TrySaveOptions(vm.Options with { DarkMode = true }), "Could not test the dark inventory.");
        await Capture("Inventory-compact", 600, 480);
        Require(vm.TrySaveOptions(vm.Options with { DarkMode = false }), "Could not restore the light inventory.");
        window.ShowAdditionalAppsSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        await Capture("Inventory-expanded", 1152, 720);
        CheckSwitch(window.ShowAdditionalAppsSwitch);
        focus.ClearValue(VisibilityProperty);
        Require(vm.GridRows.Count == 260 && vm.TotalCount == 260 && window.AllAppsToggle.Tag is 260,
            "The full inventory or badge did not return.");
        vm.SourceFilter = UpdateSource.Other;
        await Layout();
        Require(window.HeadingText.Text == "26 of 260 apps", "Wrong count in expanded filtered view.");
        window.ShowAdditionalAppsSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        await Capture("Inventory-filtered", 660, 480);
        Require(vm.EmptyMessage.Contains("26 hidden matches") && vm.AllApps && vm.GridRows.Count == 0 && window.HeadingText.Text == "0 of 234 apps"
            && window.ShowAdditionalAppsSwitch.IsVisible && window.ShowAdditionalAppsSwitch.ActualWidth < window.ListFrame.ActualWidth,
            "Filtering lost the switch or changed tabs.");
        vm.SourceFilter = UpdateSource.All;
        vm.UpdatesOnly = true;
        var stamp = DateTimeOffset.UtcNow;
        var clients = MainWindowViewModel.AttachLocalClients(new([await IndependentProviderUiFixtures.FirefoxClientAsync(),
            IndependentProviderUiFixtures.ResolveClient()], [], stamp, stamp, true), DateTimeOffset.UtcNow, _ => true, default);
        var firefox = clients.Rows[0];
        Load(clients.Rows);
        vm.SelectedKey = MainWindowViewModel.RowKey(clients.Rows[1]);
        await Capture("Built-in", 1040, 624);
        Require(vm.GridRows.Count == 2 && vm.UpdateCount == 1 && vm.ReviewCount == 1 &&
            vm.GridRows.All(row => AppDetailsAction.For(row, DateTimeOffset.UtcNow).Route == DetailRoute.OpenApp),
            "Local app actions changed the confirmed count or still link to a browser.");
        var labels = DialogPreviewChildren(window.ApplicationsGrid).OfType<TextBlock>()
            .Where(block => block.IsVisible).Select(block => block.Text).ToArray();
        Require(labels.Contains("Open Firefox") && labels.Contains("Open Resolve"), "Missing client launch buttons.");
        Load([firefox]);
        await Layout();
        Require(!vm.OpenStartupInventory() && window.HeadingText.Text == "1 app to check"
            && vm.Plan.SeparateHeading == "Check manually" && vm.UpdatesOnly && !HasSeparateHeader(),
            "A lone manual check disappeared or retained a group heading.");
        Load([firefox, IndependentProviderUiFixtures.PublisherOffer(true), IndependentProviderUiFixtures.PublisherOffer(false),
            rows.Single(r => r.Installed.Name == "Spotify"), rows.Single(r => r.Installed.Name == "Microsoft Edge")]);
        vm.SetSort(AppSortColumn.Name, false);
        vm.SelectedKey = MainWindowViewModel.RowKey(firefox);
        await Capture("Publisher-compact", 600, 480);
        await Capture("Publisher-actions", 1152, 720);
        Require(!window.InventoryOptions.IsVisible && !window.BatchBar.IsVisible && vm.Plan.SeparateCount == 5
            && window.HeadingText.Text == "4 updates · 1 to check" && vm.UpdateCount == 4 && vm.ReviewCount == 1,
            "A channel check was treated as a confirmed or automatic update.");
        Require(!HasSeparateHeader(), "An all-separate list repeated the update count as a group.");
        // Windows may cap the size of an offscreen HWND to the test monitor.
        // Host the real content at a fixed size independent of that limit.
        var viewport = new Canvas();
        var area = window.WindowArea;
        window.Content = viewport;
        viewport.Children.Add(area);
        area.Width = 5120 / 1.5;
        area.Height = 1440;
        await Capture("Ultrawide", scale: 1.5);
        var workspace = window.Workspace;
        var margin = workspace.TranslatePoint(new Point(), window.ParentSurface).X;
        Require(Math.Abs(area.ActualWidth * 1.5 - 5120) <= 1 && Math.Abs(area.ActualHeight * 1.5 - 2160) <= 1
            && workspace.ActualWidth is >= 1599 and <= 1601 && Math.Abs(2 * margin + workspace.ActualWidth - window.ParentSurface.ActualWidth) <= 2
            && window.ListFrame.ActualWidth <= 1200 && window.Inspector.IsVisible
            && Math.Abs(window.HeaderRow.TranslatePoint(new Point(), window.ParentSurface).X - margin) < 2
            && window.NativeConstellation.ActualWidth == window.ParentSurface.ActualWidth
            && window.HeaderArtwork.ActualWidth <= 1729
            && window.WindowControls.TranslatePoint(new Point(window.WindowControls.ActualWidth, 0), window.WindowArea).X
                >= window.WindowArea.ActualWidth - 6, "Ultrawide controls lost their alignment.");
        window.panelClosed = true;
        window.UpdateDetailsVisibility();
        await Layout();
        Require(!window.Inspector.IsVisible && Math.Abs(window.ListFrame.ActualWidth - workspace.ActualWidth) < 2
            && !HasSeparateHeader(), "Closing details stretched the list or restored a redundant header.");
        window.panelClosed = false;
        viewport.Children.Remove(area);
        area.ClearValue(WidthProperty);
        area.ClearValue(HeightProperty);
        window.Content = area;
        await Layout(1152, 720);
        if (!UpdateDistribution.IsStore)
        {
            var offers = vm.GridRows.Where(r => r.Catalog.DisplayLatest?.LocalSetupVerified == true).ToArray();
            Require(offers.Length == 2, "Publisher preflight should find exactly two verified copies.");
            foreach (var row in offers)
            {
                Require(AppDetailsAction.For(row, DateTimeOffset.UtcNow).Route == DetailRoute.PublisherSetup,
                    "The publisher offer did not reach individual review.");
                vm.SelectedKey = MainWindowViewModel.RowKey(row);
                var publisherReview = ModalContent.PublisherSetup(row);
                var showing = window.ShowModalAsync(publisherReview);
                await Capture(row.Catalog.DisplayLatest!.Binding.PackageId == WindowsPublisherReleases.BuildTools ?
                    "Build-tools" : "Nvidia", 1152, 720);
                if (row.Catalog.DisplayLatest.Binding.PackageId == WindowsPublisherReleases.BuildTools)
                    await Capture("Build-tools-compact", 600, 480);
                Require(publisherReview.ConfirmButton.IsVisible && publisherReview.CancelButton.IsVisible, "A publisher review action is missing.");
                window.CompleteModal(false);
                Require(!await showing, "Dismissal approved an installer.");
                if (row.Catalog.DisplayLatest.Binding.PackageId != WindowsPublisherReleases.NvidiaApp) continue;
                var setup = new AppUpdateResult(false, "Sample handoff", "PublisherHandoff") { ReconciliationRequired = true };
                var handoff = ModalContent.UpdateDetails(new([new BatchItemOutcome(row, BatchItemOutcome.Classify(setup),
                    setup.Message, setup) { ConfirmedRow = row }], 1, false));
                var finish = window.ShowModalAsync(handoff);
                await Capture("Publisher-handoff", 1152, 720);
                Require(handoff.Heading == "Finish in the installer" && !handoff.ConfirmButton.IsVisible,
                    "An early setup exit must not claim success or offer an immediate retry.");
                window.CompleteModal(false);
                await finish;
            }
        }
        await Layout(1152, 720);
        app.ReducedMotionPreview = false;
        window.UpdateSummary();
        await Layout();
        if (window.AllowsMotion)
        {
            Require(window.AmbientMotionRunning, "Light mode failed to start the header.");
            await Task.Delay(850);
            Require(window.headerLights!.Children.OfType<Image>().Any(x => x.Opacity > .05), "Light mode did not advance.");
            await Capture("Motion");
            // Wait through a real pass and its rest on the composition clock.
            await Task.Delay(TimeSpan.FromSeconds(HeaderLights.Cycle));
            Require(window.headerLights.Children.OfType<Image>().Any(x => x.Opacity > .05),
                "The next light-mode pass did not start.");
            await Layout(660, 480);
            Require(!window.AmbientMotionRunning, "Narrow header still runs animations.");
            await Layout(1100, 660);
            Require(window.AmbientMotionRunning, "The header failed to resume at normal width.");
            var scan = window.ShowModalAsync(new ModalContent("Test", confirmation: false));
            await Layout();
            Require(!window.AmbientMotionRunning, "A modal retained the animation clock.");
            window.CompleteModal(false);
            await scan;
            await Layout();
            Require(window.AmbientMotionRunning, "Dismissing a dialog failed to resume the header.");
            foreach (bool dark in new[] { true, false })
            {
                Require(vm.TrySaveOptions(vm.Options with { DarkMode = dark }), "Theme change failed.");
                await Layout();
                Require(window.AmbientMotionRunning, "Changing themes stopped the header.");
            }
            Require(vm.TrySaveOptions(vm.Options with { Animations = false }) && !window.AmbientMotionRunning, "Motion toggle did not pause.");
            Require(vm.TrySaveOptions(vm.Options with { Animations = true }) && window.AmbientMotionRunning, "Motion toggle did not resume.");
        }
        File.WriteAllText(Path.Combine(directory, "motion.txt"), window.AllowsMotion ? "Verified" : "Reduced motion enabled");
        app.HighContrastPreview = true;
        app.ApplyAccessibilityColors();
        window.UpdateSummary();
        await Capture("Contrast");
        window.Close();
    }

    private async Task CheckLogoRecyclingAsync(AppRow sample)
    {
        static BitmapSource Pixel(byte red)
        {
            var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[] { 30, 40, red, 255 }, 4);
            image.Freeze();
            return image;
        }
        static byte Red(AppBadge badge)
        {
            // Read the actual drawing in cell coordinates, independent of the
            // surrounding dialog's layout offset and the window's opacity.
            var drawing = VisualTreeHelper.GetDrawing(badge);
            if (drawing?.Children.OfType<ImageDrawing>().SingleOrDefault()?.ImageSource is not BitmapSource image)
                throw new InvalidOperationException("The recycled badge did not draw a logo.");
            var color = new byte[4];
            image.CopyPixels(color, 4, 0);
            return color[2];
        }
        var first = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = AppBadge.Logos;
        var proof = sample.Installed.IdentityEvidence[0] with { PublisherIdentity = "CN=Example" };
        var row = sample with { Installed = sample.Installed with { IdentityEvidence = [proof] } };
        var second = row with { Installed = row.Installed with { InstalledVersion = "2.0.0.0",
            IdentityEvidence = [proof with { Version = "2.0.0.0", FullName = proof.FullName!.Replace("1.281.426.0", "2.0.0.0") }] } };
        var key = PackageLogoKey.For(row)!;
        var badge = new AppBadge { DataContext = row, Width = 48, Height = 48 };
        var dialog = new ModalContent("Icon recycling", confirmation: false);
        dialog.Body.Children.Add(badge);
        // No real package lookups. Complete the two versions in reverse order.
        AppBadge.Logos = new((requested, _) =>
        {
            if (requested != key) return Task.FromResult<BitmapSource?>(Pixel(180));
            reading.TrySetResult();
            return first.Task;
        });
        var open = ShowModalAsync(dialog);
        try
        {
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(3));
            badge.DataContext = second;
            await AppBadge.Logos.GetAsync(PackageLogoKey.For(second)!);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            if (Red(badge) != 180) throw new InvalidOperationException("New logo did not appear.");
            first.SetResult(Pixel(225));
            await AppBadge.Logos.GetAsync(key);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            if (Red(badge) != 180) throw new InvalidOperationException("Late result replaced another app's logo.");
            badge.DataContext = row;
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            if (Red(badge) != 225) throw new InvalidOperationException("Scrolling back failed to reuse a loaded logo.");
        }
        finally
        {
            first.TrySetResult(null);
            AppBadge.Logos = original;
            CompleteModal(false);
            await open;
        }
    }

    private sealed class SignatureUpdateBackend(bool terms = false) : IAppUpdateBackend
    {
        public int Prepares, Applies;
        public Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? source, CancellationToken ct)
        {
            Prepares++;
            var review = row.Catalog.NativeTargetProof is null ? NativeScanFixture.Prepared(row) :
                new AppUpdateReview(row, row.Installed.Publisher, [], [], false, DateTimeOffset.UtcNow)
                { SelectionMode = NativeSelectionMode.NativeInstalledAwareV1 };
            if (terms) review = review with { PackageAgreements = [new("Test terms", "Synthetic example", "")] };
            return Task.FromResult(review);
        }
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
        {
            Applies++;
            return Task.FromResult(new AppUpdateResult(false, "Simulation ended.", "Cancelled")
                { CompletionEvidence = UpdateCompletionEvidence.NoMutation });
        }
    }

    private sealed class SignatureInventory : IInventoryReader, ICatalogResolver
    {
        public bool Unmatched { get; set; }
        public TaskCompletionSource? HoldScan { get; set; }
        public async Task<InventorySnapshot> ReadAsync(CancellationToken ct)
        {
            if (HoldScan is { } hold) await hold.Task.WaitAsync(ct);
            return new InventorySnapshot(Enumerable.Range(1, 260).Select(i => new InstalledApp($"Demo.{i}", $"Example app {i:000}",
                "Sample publisher", "1.2.0", "x64", "user", "", ["Fixture"])).ToArray(), [], DateTimeOffset.UtcNow);
        }

        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) =>
            Task.FromResult(Unmatched && app.Identity.EndsWith('5')
                ? new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "Fixture")
                : new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
                    new(ManifestResolver.PublicSourceId, app.Identity, "1.2.0", "", "x64", "exe", null),
                    VersionRelation.Equal, DateTimeOffset.UtcNow, "Fixture"));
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
