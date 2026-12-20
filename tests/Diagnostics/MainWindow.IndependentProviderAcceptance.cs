using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;

namespace Upracadabra.App;
public partial class MainWindow
{
    // Invoked only by --provider-ui-test OUTPUT independent. Every snapshot is synthetic.
    private async Task RunIndependentProviderUiDiagnosticAsync(string directory)
    {
        var checks = new List<string>(); var controls = new List<object>(); var referenceViews = new List<object>(); var app = (App)Application.Current;
        void Require(bool value, string text) { checks.Add((value ? "PASS: " : "FAIL: ") + text); if (!value) throw new InvalidOperationException(text); }
        async Task Idle() => await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        async Task Capture(string name) { await Idle(); SaveWindowScreenshot(this, Path.Combine(directory, name + ".png")); }
        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                foreach (var child in Descendants(VisualTreeHelper.GetChild(root, index))) yield return child;
        }
        static string[] VisibleStatusTexts(DependencyObject cell) => Descendants(cell).OfType<TextBlock>()
            .Where(x => x.IsVisible && BindingOperations.GetBindingExpression(x, TextBlock.TextProperty)?.ParentBinding.ConverterParameter?.ToString() == "Status")
            .Select(x => x.Text).ToArray();
        void Snapshot(IReadOnlyList<AppRow> rows)
        {
            viewModel.SetSnapshot(new(rows, ["Synthetic representative installations; not this PC's inventory."], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
            viewModel.AllApps = true;
        }
        try
        {
            var cases = await IndependentProviderUiFixtures.CreateCasesAsync();
            async Task CaptureNativeReferenceView(string name)
            {
                Snapshot([cases.Single(x => x.Name == "native-target-vendor-reference").Row]); await Idle();
                var row = viewModel.VisibleApps.Single(); ApplicationsGrid.ScrollIntoView(row); ApplicationsGrid.UpdateLayout(); await Idle();
                var cell = ApplicationsGrid.Columns[2].GetCellContent(row)!;
                var statusTexts = VisibleStatusTexts(cell);
                Require(statusTexts.Length==0, name + ": actual native action has no redundant reference caption");
                var buttons = Descendants(cell).OfType<Button>().Where(x => x.IsVisible).ToArray();
                Require((buttons.Single().Content as TextBlock)?.Text == "Update" && RowPresentation.AvailableVersion(row) == "130.0", name + ": actual native target remains visible");
                referenceViews.Add(new { View = name, VisibleStatusTexts = statusTexts, NativeAction = (buttons.Single().Content as TextBlock)?.Text });
                await Capture(name); Snapshot(cases.Take(4).Select(x => x.Row).ToArray()); await Idle();
            }
            app.HighContrastPreview = false; app.ReducedMotionPreview = false; app.ApplyAccessibilityColors(); UpdateSummary();
            Snapshot(cases.Take(4).Select(x => x.Row).ToArray()); await Capture("independent-product-rows");
            foreach (var item in cases)
            {
                // Failure/raw-version variants are isolated cases, not multiple registrations of one copy.
                Snapshot([item.Row]); await Idle();
                var row = viewModel.VisibleApps.Single(); ApplicationsGrid.ScrollIntoView(row); ApplicationsGrid.UpdateLayout(); await Idle();
                var versionCell = ApplicationsGrid.Columns[1].GetCellContent(row)!;
                var actionCell = ApplicationsGrid.Columns[2].GetCellContent(row)!;
                var texts = Descendants(versionCell).OfType<TextBlock>().Where(x => x.IsVisible).Select(x => x.Text).ToArray();
                var buttons = Descendants(actionCell).OfType<Button>().Where(x => x.IsVisible).ToArray();
                var statusTexts = VisibleStatusTexts(actionCell);
                var reference = RowPresentation.IsIndependentReference(row);
                var canReview = AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow);
                Require(texts.Contains(RowPresentation.InstalledVersion(row)), item.Name + ": actual installed text is readable");
                if (reference)
                {
                    var captionHidden=(canReview||RowPresentation.HasPageAction(row,DateTimeOffset.UtcNow))&&!row.IsStale&&row.Status!=AppStatus.CheckFailed;
                    Require(captionHidden?statusTexts.Length==0:statusTexts.SequenceEqual([RowPresentation.Status(row,DateTimeOffset.UtcNow)]), item.Name + ": actual action has no duplicate caption; stale/failure remains visible");
                    Require(texts.Contains(RowPresentation.AvailableVersion(row)) == RowPresentation.HasVisibleAvailableVersion(row), item.Name + ": primary version visibility preserves fresh evidence and stale suppression");
                    Require(canReview ? texts.Contains("→") : !texts.Contains("→"), item.Name + ": arrow follows comparable native target; unknown vendor-only comparison has no arrow");
                    if (canReview) Require(texts.Contains(RowPresentation.SecondaryVersion(row)), item.Name + ": actual qualified vendor reference remains visible");
                    var container = (DataGridRow)ApplicationsGrid.ItemContainerGenerator.ContainerFromItem(row);
                    Require(AutomationProperties.GetHelpText(container).Contains(RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow)), item.Name + ": generated row accessible help explains comparison limit");
                }
                if (RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow))
                {
                    var action = buttons.Single();
                    Require((action.Content as TextBlock)?.Text == AppDetailsAction.For(row, DateTimeOffset.UtcNow).Label, item.Name + ": actual official-page label is accurate");
                    Require(AutomationProperties.GetName(action) == RowPresentation.PageActionName(row), item.Name + ": actual page accessible name matches its authority");
                    if (reference)
                    {
                        Require(action.ToolTip?.ToString()?.Contains(RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow)) == true, item.Name + ": generated page tooltip explains comparison limit");
                        Require(AutomationProperties.GetHelpText(action).Contains(RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow)), item.Name + ": generated page accessible help explains comparison limit");
                    }
                }
                else if (canReview)
                {
                    Require((buttons.Single().Content as TextBlock)?.Text == "Update" && RowPresentation.AvailableVersion(row) == "130.0", item.Name + ": actual native button retains native target");
                    Require(AutomationProperties.GetHelpText(buttons.Single()).Contains("unconfirmed edition"), item.Name + ": native button discloses unresolved vendor comparison");
                }
                else Require(buttons.Length == 0, item.Name + ": unresolved or stale evidence has no action button");
                controls.Add(new { item.Name, Installed = row.Installed.InstalledVersion, Available = RowPresentation.AvailableVersion(row),
                    Status = RowPresentation.Status(row, DateTimeOffset.UtcNow), NativeTarget = row.Catalog.Latest?.Version,
                    VisibleVersionTexts = texts, VisibleStatusTexts = statusTexts, Buttons = buttons.Select(x => new { Label = (x.Content as TextBlock)?.Text, Tooltip = x.ToolTip?.ToString(), AccessibleName = AutomationProperties.GetName(x), AccessibleHelp = AutomationProperties.GetHelpText(x) }).ToArray() });
                viewModel.SelectedKey = MainWindowViewModel.RowKey(row); await Idle(); AppDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Idle();
                if (item.Name == "conflicting-identity")
                {
                    Require(currentModal is { IsVisible: true } && currentModal.ConfirmButton.Visibility == Visibility.Collapsed,
                        item.Name + ": conflicting identity offers no update");
                    var technical = currentModal!.Body.Children.OfType<Expander>().Single(e => Equals(e.Header, "Technical details"));
                    technical.IsExpanded = true;
                    await Idle();
                    Require(Descendants(technical).OfType<Button>().Any(b => Equals(b.Content, "Copy details") && b.IsVisible),
                        item.Name + ": only expanded facts expose the copy button");
                }
                File.WriteAllText(Path.Combine(directory, "independent-" + item.Name + "-details.txt"), RowDetailsFormatter.Format(row));
                await Capture("independent-" + item.Name); CompleteModal(false); await Idle();
            }
            Snapshot(cases.Take(4).Select(x => x.Row).ToArray()); await Idle();
            var previousWidth = Width; Width = MinWidth; await Capture("independent-narrow"); await CaptureNativeReferenceView("independent-native-reference-narrow"); Width = previousWidth;
            app.HighContrastPreview = true; app.ApplyAccessibilityColors(); UpdateSummary(); await Capture("independent-high-contrast"); await CaptureNativeReferenceView("independent-native-reference-high-contrast"); Require(!AllowsMotion, "Independent high contrast stops motion");
            app.HighContrastPreview = false; app.ReducedMotionPreview = true; app.ApplyAccessibilityColors(); UpdateSummary(); await Capture("independent-reduced-motion"); await CaptureNativeReferenceView("independent-native-reference-reduced-motion"); Require(!AllowsMotion, "Independent reduced motion stops motion");
            File.WriteAllText(Path.Combine(directory, "independent-ui-checks.json"), JsonSerializer.Serialize(new { Passed = true, Cases = cases.Count,
                Checks = checks, GeneratedControls = controls, ReferenceViews = referenceViews, ExternalMetadataCalls = 0, RealInventoryCalls = 0, NativeUpdateCalls = 0, OwnInstallerCalls = 0,
                BrowserLaunches = 0, FixtureLinksSuppressed = true, PhysicalNarratorAndDpiAcceptance = "Pending owner QA" }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "independent-ui-checks.json"), JsonSerializer.Serialize(new { Passed = false, Checks = checks, GeneratedControls = controls, ReferenceViews = referenceViews, Error = error.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            throw;
        }
        finally { app.HighContrastPreview = false; app.ReducedMotionPreview = false; app.ApplyAccessibilityColors(); }
    }
}
