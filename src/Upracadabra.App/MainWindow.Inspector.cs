using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

public partial class MainWindow
{
    private UpdatePlan? displayedPlan;
    private AppRow? detailRow;
    private string? detailBatchStatus;
    private bool expandedDetails;
    private bool showPlan, panelClosed;
    private readonly Dictionary<AppRow,CheckBox> planChecks = new(ReferenceEqualityComparer.Instance);

    private static string Apps(int count) => count == 1 ? "1 app" : $"{count} apps";

    private void UpdateListHeading()
    {
        var count = viewModel.UpdateCount;
        var review = viewModel.ReviewCount;
        HeadingText.Text = viewModel.ShowingSavedList ? "Saved apps" : viewModel.AllApps ? "All apps"
            : activeUpdateProgress is { Checking: true } ? "Checking installed versions"
            : activeUpdateProgress is not null ? "Updating apps"
            : review > 0 ? count == 0 ? $"{Apps(review)} to check" : $"{count} {(count == 1 ? "update" : "updates")} · {review} to check"
            : count == 0 ? "App updates"
            : count == 1 ? "1 update available" : $"{count} updates available";
        if (activeUpdateProgress is null && (viewModel.SourceFilter != UpdateSource.All || viewModel.CanClearSearch))
        {
            var total = viewModel.UpdatesOnly ? count + review : viewModel.AllAppsCount;
            var noun = viewModel.UpdatesOnly && review == 0 ? (total == 1 ? "update" : "updates")
                : viewModel.ShowingSavedList ? (total == 1 ? "saved app" : "saved apps")
                : total == 1 ? "app" : "apps";
            HeadingText.Text = $"{viewModel.GridRows.Count} of {total} {noun}";
        }
        UpdateSearchShortcut();
        FilterLabel.Text = viewModel.SourceFilter switch
        {
            UpdateSource.WinGet => "WinGet",
            UpdateSource.Store => "Store",
            UpdateSource.Publisher => "Publishers",
            UpdateSource.Other => "Other",
            _ => "Filter"
        };
        AutomationProperties.SetName(FilterButton, "Filter by source, " +
            (viewModel.SourceFilter == UpdateSource.All ? "all sources" : FilterLabel.Text));
        UpdateSortLabels();
        var primaryScan = viewModel.ShowingSavedList || count + review == 0;
        RefreshButton.SetResourceReference(BackgroundProperty, primaryScan ? "Gold" : "Raised");
        RefreshButton.SetResourceReference(ForegroundProperty, primaryScan ? "OnAccent" : "Ink");
        RefreshButton.SetResourceReference(BorderBrushProperty, primaryScan ? "Gold" : "Line");
        TitleAction.Width = new(viewModel.ShowingSavedList ? 0 : StatusColumn.Width.Value);
        AvailableSort.Visibility = ActionSort.Visibility = viewModel.ShowingSavedList ? Visibility.Collapsed : Visibility.Visible;
        ListFrame.VerticalAlignment = viewModel.GridRows.Count > 0 ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        UpdateIconWidth();
    }

    private void UpdateDetailsVisibility()
    {
        if (viewModel is null || headerClosing || viewModel.RefreshOperationActive) return;
        var plan = viewModel.Plan;
        var changed = !ReferenceEquals(plan, displayedPlan);
        displayedPlan = plan;
        var count = plan.Selected.Count;
        var total = plan.Eligible.Count;
        var ready = viewModel.AreUpdateActionsEnabled && !ownUpdates.BlocksOtherUpdates && !ModalActive;
        var hasPlan = total > 0;
        var label = count > 0 ? $"Review {Apps(count)}" : "Choose apps";
        ReviewLabel.Text = label;
        PlanReview.Content = label;
        AutomationProperties.SetName(UpdateAllButton, label);
        UpdateAllButton.ToolTip = count > 0 ? "Review the checked updates in this list." : "Check at least one app first.";
        IncludeAll.IsEnabled = ready;
        IncludeAll.IsChecked = count == 0 ? false : count == total ? true : null;
        PlanReview.IsEnabled = UpdateAllButton.IsEnabled = ready && count > 0;
        BatchBar.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
        BatchTitle.Visibility = plan.HasGroups ? Visibility.Visible : Visibility.Collapsed;
        BatchSource.Text = !plan.HasGroups || count != total ? $"{count} of {total} selected"
            : plan.Eligible.All(r => r.Catalog.VendorTarget is null) ? "·   WinGet" : Apps(total);
        if (!hasPlan) showPlan = false;
        var row = viewModel.HasVisibleSelection ? viewModel.SelectedRow : viewModel.GridRows.FirstOrDefault();
        var panel = Wide && !panelClosed && row is not null;
        AppDetailsButton.Visibility = viewModel.HasVisibleSelection && !panel ? Visibility.Visible : Visibility.Collapsed;
        AppDetailsButton.IsEnabled = ready;
        SetInspectorWidth(panel || FlowPresenter.Content is not null);
        if (!panel || FlowPresenter.Content is not null)
        {
            if (!panel) ClearInspector();
            return;
        }

        // Select the first visible item once a list has settled. Do not touch
        // the model's selection when a query temporarily hides that item.
        if (row is not null && viewModel.SelectedKey is null && !showPlan && !projectingSelection && ready)
        {
            viewModel.SelectedKey = MainWindowViewModel.RowKey(row);
            return;
        }
        PanelNavigation.Visibility = showPlan ? Visibility.Collapsed : Visibility.Visible;
        PreviousApp.IsEnabled = ready && !ReferenceEquals(row, viewModel.GridRows.FirstOrDefault());
        NextApp.IsEnabled = ready && !ReferenceEquals(row, viewModel.GridRows.LastOrDefault());
        DetailsTab.IsChecked = !showPlan;
        PlanTab.IsChecked = showPlan;
        PlanTab.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
        PlanTab.Content = $"Update plan ({count})";
        PlanHost.Visibility = showPlan ? Visibility.Visible : Visibility.Collapsed;
        DetailHost.Visibility = showPlan ? Visibility.Collapsed : Visibility.Visible;
        if (showPlan)
        {
            if (changed || planChecks.Count == 0) ShowPlan(plan);
            foreach (var box in planChecks.Values) box.IsEnabled = ready;
            return;
        }
        ClearPlan();
        if (row is null) return;
        var status = !plan.CanInclude(row) ? null : plan.Includes(row) ? "Included" : "Not selected";
        var roomy = ParentSurface.ActualHeight >= 775 && ParentSurface.ActualWidth >= 1160;
        if (!ReferenceEquals(detailRow, row) || detailBatchStatus != status || expandedDetails != roomy)
        {
            expandedDetails = roomy;
            detailRow = row;
            detailBatchStatus = status;
            DetailHost.Content = CreateInspector(row, status);
        }
        DetailHost.IsEnabled = ready;
    }

    private void SetInspectorWidth(bool open)
    {
        var width = open ? Math.Clamp(Math.Round((ParentSurface.ActualWidth - 1040) * .18 + 302), 294, 412) : 0;
        PanelWidth.Width = new(width);
        PanelGap.Width = new(open ? Math.Clamp(Math.Round(ParentSurface.ActualWidth * .014), 14, 22) : 0);
        Inspector.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNavigateApp(object sender, RoutedEventArgs e)
    {
        if (ModalActive || !viewModel.AreUpdateActionsEnabled || detailRow is null) return;
        var rows = viewModel.GridRows;
        var index = 0;
        while (index < rows.Count && !ReferenceEquals(rows[index], detailRow)) index++;
        if (index == rows.Count) return;
        index += sender == PreviousApp ? -1 : 1;
        if (index < 0 || index >= rows.Count) return;
        viewModel.SelectedKey = MainWindowViewModel.RowKey(rows[index]);
        ApplicationsGrid.ScrollIntoView(rows[index]);
    }

    private void OnClosePanel(object sender, RoutedEventArgs e)
    {
        panelClosed = true;
        showPlan = false;
        UpdateDetailsVisibility();
        ApplicationsGrid.Focus();
    }

    private void OnPanelDetails(object sender, RoutedEventArgs e)
    {
        showPlan = false;
        UpdateDetailsVisibility();
    }

    private void OnPanelPlan(object sender, RoutedEventArgs e)
    {
        showPlan = true;
        UpdateDetailsVisibility();
    }

    private void OnIncludeAll(object sender, RoutedEventArgs e)
    {
        if (displayedPlan is { } plan && ReferenceEquals(plan, viewModel.Plan))
            viewModel.IncludeInPlan(null, plan.Selected.Count < plan.Eligible.Count);
    }

    private void OnIncludeRow(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: AppRow row } box)
            viewModel.IncludeInPlan(row, box.IsChecked == true);
    }

    private ModalContent CreateInspector(AppRow row, string? batch)
    {
        var key = MainWindowViewModel.RowKey(row);
        var now = DateTimeOffset.UtcNow;
        var action = AppDetailsAction.For(row, now);
        var content = ModalContent.AppDetails(row, now, expected =>
        {
            if (headerClosing || ModalActive || !ReferenceEquals(detailRow, row)) return;
            if (viewModel.TryGetProductPageUri(key, out var page) && page == expected) OpenUri(expected);
        }, inline: true, roomy: expandedDetails, batchStatus: batch);
        if (action.Route is DetailRoute.Scan or DetailRoute.WindowsUpdate)
        {
            var link = ModalContent.LinkButton(action.Label);
            link.Click += async (_, _) =>
            {
                if (headerClosing || ModalActive || !ReferenceEquals(detailRow, row) ||
                    !viewModel.CanUseDetailsAction(row, action) || IsHarness || presentationOnly) return;
                if (action.Route == DetailRoute.Scan) await viewModel.RefreshAsync();
                else await OpenExternalAsync(row, action);
            };
            content.Body.Children.Insert(content.Body.Children.Count - 1, link);
        }
        return content;
    }

    private void ClearPlan()
    {
        if (planChecks.Count == 0) return;
        planChecks.Clear();
        PlanList.Children.Clear();
    }

    private void ClearInspector()
    {
        ClearPlan();
        detailRow = null;
        DetailHost.Content = null;
    }

    private void ShowPlan(UpdatePlan plan)
    {
        var count = plan.Selected.Count;
        PlanCount.Text = $"{count} of {plan.Eligible.Count} selected";
        var prep = plan.Selected.Count(r => UpdateAppCard.BeforeUpdating(r) is not null);
        PlanNotice.Text = prep switch
        {
            0 => "Check the apps you want to update together.",
            1 => "1 app has instructions before you start.",
            _ => $"{prep} apps have instructions before you start."
        };
        if (!planChecks.Keys.SequenceEqual(BatchUpdateCoordinator.OrderForConfirmation(plan.Eligible), ReferenceEqualityComparer.Instance))
        {
            ClearPlan();
            foreach (var row in BatchUpdateCoordinator.OrderForConfirmation(plan.Eligible))
            {
                var title = RowPresentation.Title(row, DateTimeOffset.UtcNow);
                var check = new CheckBox { DataContext = row, Style = (Style)FindResource("PlanCheck"), VerticalAlignment = VerticalAlignment.Top };
                check.Click += OnIncludeRow;
                AutomationProperties.SetName(check, "Include " + title);
                planChecks.Add(row, check);
                var item = new DockPanel { Margin = new(0, 8, 4, 8) };
                item.Children.Add(check);
                item.Children.Add(new Viewbox { Child = new AppBadge { DataContext = row, Width = 48, Height = 48 },
                    Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Top, Margin = new(1, 4, 10, 0) });
                var labels = new StackPanel();
                labels.Children.Add(Line(title, "Ink", 14, FontWeights.SemiBold));
                labels.Children.Add(Line($"{RowPresentation.InstalledVersion(row)}  →  {RowPresentation.AvailableVersion(row, DateTimeOffset.UtcNow)}", "Muted", 13));
                if (UpdateAppCard.BeforeUpdating(row) is { } advice)
                    labels.Children.Add(Line(advice, "Concern", 12));
                item.Children.Add(labels);
                var frame = new Border { Child = item, BorderThickness = new(0, 1, 0, 0) };
                frame.SetResourceReference(BorderBrushProperty, "SubtleLine");
                PlanList.Children.Add(frame);
            }
            PlanScroll.ScrollToTop();
        }
        foreach (var (row, check) in planChecks) check.IsChecked = plan.Includes(row);

        static TextBlock Line(string text, string brush, double size, FontWeight? weight = null)
        {
            var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
                Margin = new(0, 2, 0, 0), FontWeight = weight ?? FontWeights.Normal };
            line.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return line;
        }
    }
}
