using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;

namespace Upracadabra.App;

// The dialog proposes a destination, never a launch permission. Recheck the
// displayed row, destination and busy state after dismissal.
internal enum DetailRoute { None, Review, PublisherSetup, SelfUpdate, Page, Store, CreativeCloud, OpenApp, Scan, WindowsUpdate }

internal sealed record AppDetailsAction(DetailRoute Route, string Label, Uri? Page = null)
{
    internal static AppDetailsAction For(AppRow row, DateTimeOffset now)
    {
        if (row.IsStale) return new(DetailRoute.Scan, "Check now");
        if (row.FollowUp == PreviousUpdate.Restart || row.SharedOfficeUpdate || row.SharedRuntimeListedSeparately)
            return new(DetailRoute.None, "");
        if (row.OwnRelease is { } own)
        {
            if (RowPresentation.CanReviewOwnUpdate(row, now)) return new(DetailRoute.SelfUpdate, "Update");
            if (!own.IsFresh(now) || row.Status == AppStatus.CheckFailed) return new(DetailRoute.Scan, "Check now");
            return new(DetailRoute.None, "");
        }
        if (RowPresentation.CanReviewPublisher(row, now)) return new(DetailRoute.PublisherSetup, "Update");
        if (RowPresentation.CanReviewHere(row, now)) return new(DetailRoute.Review, RowPresentation.NativeActionLabel(row));
        if (RowPresentation.OpensStore(row, now)) return new(DetailRoute.Store, "Update in Store");
        if (RowPresentation.UsesCreativeCloud(row, now)) return new(DetailRoute.CreativeCloud, "Open Creative Cloud");
        if (RowPresentation.LocalClient(row, now) is { } client) return new(DetailRoute.OpenApp, RowPresentation.ClientLabel(client));
        if (RowPresentation.GetPageUri(row, now) is { } page)
            return new(DetailRoute.Page, RowPresentation.PageActionLabel(row, now) + "  ↗", page);
        if (RowPresentation.IsDesktopPreview(row)) return new(DetailRoute.None, "");
        if (row.Status == AppStatus.Unmatched && !row.Catalog.IdentityConflict &&
            Core.Inventory.InstalledComponent.Identify(row.Installed) is { UsesWindowsUpdate: true })
            return new(DetailRoute.WindowsUpdate, "Windows Update");
        if (row.Status == AppStatus.Unmatched && row.Catalog.Store is { IsCached: false, DesktopIssue: DesktopCatalogIssue.TermsRequired })
            return new(DetailRoute.Scan, "Check now");
        if (row.Status is AppStatus.CheckFailed or AppStatus.NotChecked ||
            row.Catalog.Store is { IsCached: false, Outcome: StoreCheckOutcome.Failed } && row.Status == AppStatus.Unmatched ||
            row.Status == AppStatus.UnknownVersion && row.Catalog.RuntimeDownload is not null)
            return new(DetailRoute.Scan, "Check now");
        return new(DetailRoute.None, "");
    }

    internal static Uri? ProductPage(AppRow row, DateTimeOffset now) =>
        row.IsStale || row.Catalog.IdentityConflict || row.Installed.ConflictingVersions || row.Installed.HasConflictingKnownChannels
            ? null : RowPresentation.NeedsFirefoxReview(row, now) ||
                RowPresentation.LocalClient(row, now) == Platform.Windows.AppUpdates.UpdateClient.Firefox ? FirefoxReleaseEvidence.Guide
            : ProviderPagePolicy.GetAction(row, now)?.Page ?? ProductPagePolicy.Sanitize(row, now)
                ?? ComponentSupport(row, now);

    internal static Uri? ComponentSupport(AppRow row, DateTimeOffset now) =>
        row is { Status: AppStatus.Unmatched, IsStale: false, Catalog.IdentityConflict: false }
        && !AppStatusEvaluator.IsStale(row.Catalog, now)
            ? Core.Inventory.InstalledComponent.Identify(row.Installed)?.SupportPage : null;
}

internal sealed partial class ModalContent
{
    internal static ModalContent AppDetails(AppRow row, DateTimeOffset now, Action<Uri>? openProduct = null,
        bool inline = false, bool roomy = false, string? batchStatus = null)
    {
        var action = AppDetailsAction.For(row, now);
        var title = RowPresentation.Title(row, now);
        var panel = new ModalContent("App details for " + title, action.Label, "Close",
            confirmation: action.Route != DetailRoute.None, showHeading: false) { PreferredWidth = 500 };
        if (inline)
        {
            panel.footer.Visibility = Visibility.Collapsed;
            panel.CancelButton.IsDefault = false;
            panel.Body.Margin = roomy ? new(22, 21, 22, 14) : new(15, 13, 15, 10);
        }
        var header = new DockPanel { Margin = new(0, 0, 0, inline && !roomy ? 11 : 18) };
        var badge = new Viewbox { Child = new AppBadge { DataContext = row, Width = 48, Height = 48 },
            Width = roomy ? 58 : inline ? 39 : 48, VerticalAlignment = VerticalAlignment.Top,
            Margin = roomy ? new(0, 0, 0, 10) : new(0, 1, 12, 0) };
        if (roomy) DockPanel.SetDock(badge, Dock.Top);
        header.Children.Add(badge);
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(Label(title, roomy ? 22 : inline ? 17 : 20, "Ink", true));
        if (!string.IsNullOrWhiteSpace(row.Installed.Publisher))
            name.Children.Add(Label(row.Installed.Publisher, 13, "Muted"));
        if (roomy) foreach (TextBlock text in name.Children) text.TextAlignment = TextAlignment.Center;
        header.Children.Add(name);
        panel.Body.Children.Add(header);

        var versions = new Grid();
        versions.ColumnDefinitions.Add(new());
        versions.ColumnDefinitions.Add(new());
        versions.Children.Add(Version(row.IsStale ? "Last seen" : "Installed", RowPresentation.InstalledVersion(row), false));
        var offer = !row.IsStale && RowPresentation.HasVisibleAvailableVersion(row, now);
        var reference = RowPresentation.IsIndependentReference(row, now) && !RowPresentation.CanReviewHere(row, now);
        var status = row.IsStale ? "Check needed" : RowPresentation.Status(row, now);
        var right = Version(offer ? reference ? "Publisher release" : "Available" : "Status",
            offer ? RowPresentation.AvailableVersion(row, now) : status, offer && !reference);
        if (inline)
        {
            right.Margin = new(0);
            foreach (TextBlock text in right.Children) text.TextAlignment = TextAlignment.Right;
        }
        Grid.SetColumn(right, 1);
        versions.Children.Add(right);
        var box = new Border { Child = versions, Padding = new(14, 11, 10, 12), CornerRadius = new(10), Margin = new(0, 0, 0, 14) };
        if (inline)
        {
            box.Padding = new(0, roomy ? 15 : 9, 0, roomy ? 15 : 9);
            box.CornerRadius = new(0);
            box.BorderThickness = new(0, 1, 0, 1);
            box.Margin = new(0, 0, 0, roomy ? 14 : 8);
            box.SetResourceReference(BorderBrushProperty, "SubtleLine");
        }
        else box.SetResourceReference(BackgroundProperty, "Surface");
        panel.Body.Children.Add(box);
        if (inline)
        {
            var source = MainWindowViewModel.SourceOf(row, now);
            var sourceLabel = source switch
            {
                UpdateSource.Store => "Microsoft Store",
                UpdateSource.WinGet => "WinGet",
                UpdateSource.Publisher when row.OwnRelease is not null => "GitHub Releases",
                UpdateSource.Publisher when row.Catalog.PythonSetup is not null => "python.org",
                UpdateSource.Publisher => "Publisher",
                _ => null
            };
            if (!row.IsStale && sourceLabel is not null) Fact("Source", sourceLabel);
            if (row.Installed.Scope is "machine" or "user") Fact("Installed for", row.Installed.Scope == "machine" ? "All users" : "Current user");
            if (!row.IsStale && row.Status == AppStatus.UpdateAvailable)
                Fact("Batch update", batchStatus ?? (Core.AppUpdates.AppUpdateEligibility.CanBatch(row, now) ? "Eligible" : "Separate"));
            var before = action.Route == DetailRoute.Review ? UpdateAppCard.BeforeUpdating(row) : null;
            var note = new StackPanel();
            if (before is not null) note.Children.Add(Label("ⓘ  Before updating", 13, "Gold", true));
            var body = Label(before ?? RowDetailsFormatter.NextStep(row, now), roomy ? 14 : 13, "Ink");
            body.Margin = new(0, before is null ? 0 : 4, 0, 0);
            note.Children.Add(body);
            var frame = new Border { CornerRadius = new(8), Padding = new(12, 10, 12, 10),
                Margin = new(0, roomy ? 13 : 8, 0, 6), Child = note };
            frame.SetResourceReference(BackgroundProperty, "HighlightRow");
            panel.Body.Children.Add(frame);

            void Fact(string key, string value)
            {
                var fact = new DockPanel { Margin = new(0, roomy ? 7 : 4, 0, roomy ? 7 : 4) };
                var label = Label(key, roomy ? 14 : 13, "Muted");
                label.Margin = new(0, 0, 8, 0);
                fact.Children.Add(label);
                var answer = Label(value == "Included" ? "✓  Included" : value, roomy ? 14 : 13, value == "Included" ? "Good" : "Ink", true);
                answer.TextAlignment = TextAlignment.Right;
                fact.Children.Add(answer);
                panel.Body.Children.Add(fact);
            }
        }
        else panel.Add(RowDetailsFormatter.NextStep(row, now), 14);
        if (action.Page is { } page)
        {
            if (!inline) panel.Add("Opens " + page.IdnHost + " in your browser", 13, true);
            panel.ConfirmButton.ToolTip = page.AbsoluteUri;
            AutomationProperties.SetHelpText(panel.ConfirmButton, page.IdnHost);
        }
        if (action.Route != DetailRoute.None)
        {
            panel.ConfirmButton.SetResourceReference(BackgroundProperty, "Gold");
            panel.ConfirmButton.SetResourceReference(ForegroundProperty, "OnAccent");
            panel.ConfirmButton.FontWeight = FontWeights.SemiBold;
            panel.ConfirmButton.Padding = new(16, 8, 16, 8);
        }
        if (row.Related.Count > 0)
            panel.Body.Children.Add(Disclosure(RowDetailsFormatter.RelatedHeading(row),
                Label(RowDetailsFormatter.RelatedText(row), 13, "Muted")));

        var fields = RowDetailsFormatter.Fields(row, now);
        var technical = new StackPanel();
        var table = new Grid { Margin = new(0, 4, 0, 3) };
        table.ColumnDefinitions.Add(new() { Width = GridLength.Auto, MaxWidth = inline ? 95 : 150 });
        table.ColumnDefinitions.Add(new());
        foreach (var field in fields)
        {
            var index = table.RowDefinitions.Count;
            table.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var key = Label(field.Label, 13, "Muted");
            key.Margin = new(0, 2, 18, 2);
            var value = Label(field.Value, 13, "Ink");
            value.Margin = new(0, 2, 0, 2);
            Grid.SetRow(key, index);
            Grid.SetRow(value, index);
            Grid.SetColumn(value, 1);
            table.Children.Add(key);
            table.Children.Add(value);
        }
        technical.Children.Add(table);
        var tools = new WrapPanel { Margin = new(0, 6, 0, 0) };
        if (openProduct is not null && AppDetailsAction.ProductPage(row, now) is { } product && (inline || product != action.Page))
        {
            var support = product == AppDetailsAction.ComponentSupport(row, now);
            var siteLabel = support ? "Publisher support" : "Publisher website";
            var link = new Button { Content = siteLabel + "  ↗", ToolTip = product.AbsoluteUri,
                FontSize = 13, Padding = new(6), HorizontalAlignment = HorizontalAlignment.Left };
            link.SetResourceReference(ForegroundProperty, "Gold");
            AutomationProperties.SetName(link, siteLabel + " at " + product.IdnHost);
            link.Click += (_, e) => { e.Handled = true; openProduct(product); };
            if (inline || support)
            {
                link.FontWeight = FontWeights.SemiBold;
                link.Background = System.Windows.Media.Brushes.Transparent;
                link.BorderThickness = new(0);
                link.BorderBrush = System.Windows.Media.Brushes.Transparent;
                link.MinHeight = 28;
                link.Padding = new(0, 5, 0, 5);
                panel.Body.Children.Add(link);
            }
            else tools.Children.Add(link);
        }
        if (tools.Children.Count > 0) technical.Children.Add(tools);
        var disclosure = Disclosure("Technical details", technical);
        var copy = CopyButton("Copy technical details for " + title, () => RowDetailsFormatter.Facts(row, now));
        copy.Margin = new(4, 0, 0, 0);
        disclosure.Tag = copy;
        panel.Body.Children.Add(disclosure);
        return panel;

        static Expander Disclosure(string heading, UIElement content)
        {
            var expander = new Expander { Header = heading, Content = content, FontSize = 13, Margin = new(0, 6, 0, 0) };
            expander.SetResourceReference(StyleProperty, "DetailToggle");
            AutomationProperties.SetName(expander, heading);
            return expander;
        }
        static TextBlock Label(string text, double size, string color, bool bold = false)
        {
            var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            line.SetResourceReference(TextBlock.ForegroundProperty, color);
            return line;
        }
        StackPanel Version(string caption, string value, bool accent)
        {
            var part = new StackPanel { Margin = new(0, 0, 8, 0) };
            part.Children.Add(Label(caption, 12, "Muted"));
            part.Children.Add(Label(value, inline && !roomy ? 13 : 15, accent ? "Gold" : "Ink", true));
            return part;
        }
    }
}
