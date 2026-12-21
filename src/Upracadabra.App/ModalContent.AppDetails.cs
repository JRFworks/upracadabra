using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;

namespace Upracadabra.App;

// The dialog proposes a destination, never a launch permission. Recheck the
// displayed row, destination and busy state after dismissal.
internal enum DetailRoute { None, Review, SelfUpdate, Page, Store, CreativeCloud, Scan, WindowsUpdate }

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
        if (RowPresentation.CanReviewHere(row, now)) return new(DetailRoute.Review, RowPresentation.NativeActionLabel(row));
        if (RowPresentation.OpensStore(row, now)) return new(DetailRoute.Store, "Update in Store");
        if (RowPresentation.UsesCreativeCloud(row, now)) return new(DetailRoute.CreativeCloud, "Open Creative Cloud");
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
            ? null : ProviderPagePolicy.GetAction(row, now)?.Page ?? ProductPagePolicy.Sanitize(row, now);
}

internal sealed partial class ModalContent
{
    internal static ModalContent AppDetails(AppRow row, DateTimeOffset now, Action<Uri>? openProduct = null)
    {
        var action = AppDetailsAction.For(row, now);
        var title = RowPresentation.Title(row, now);
        var panel = new ModalContent("App details for " + title, action.Label, "Close",
            confirmation: action.Route != DetailRoute.None, showHeading: false) { PreferredWidth = 500 };
        var header = new DockPanel { Margin = new(0, 0, 0, 18) };
        header.Children.Add(new AppBadge { DataContext = row, Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top,
            Margin = new(0, 1, 14, 0) });
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(Label(title, 20, "Ink", true));
        if (!string.IsNullOrWhiteSpace(row.Installed.Publisher))
            name.Children.Add(Label(row.Installed.Publisher, 13, "Muted"));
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
        Grid.SetColumn(right, 1);
        versions.Children.Add(right);
        var box = new Border { Child = versions, Padding = new(14, 11, 10, 12), CornerRadius = new(10), Margin = new(0, 0, 0, 14) };
        box.SetResourceReference(BackgroundProperty, "Surface");
        panel.Body.Children.Add(box);
        panel.Add(RowDetailsFormatter.NextStep(row, now), 14);
        if (action.Page is { } page)
        {
            panel.Add("Opens " + page.IdnHost + " in your browser", 13, true);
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
        table.ColumnDefinitions.Add(new() { Width = GridLength.Auto, MaxWidth = 150 });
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
        var copy = new Button { Content = "Copy details", HorizontalAlignment = HorizontalAlignment.Left,
            MinHeight = 30, Padding = new(10, 4, 10, 4), Margin = new(0, 0, 8, 0), FontSize = 13 };
        AutomationProperties.SetName(copy, "Copy technical details for " + title);
        copy.SetResourceReference(ForegroundProperty, "Gold");
        copy.Click += (_, e) => { e.Handled = true; TryCopy(copy, () => RowDetailsFormatter.Facts(row, now)); };
        tools.Children.Add(copy);
        if (openProduct is not null && AppDetailsAction.ProductPage(row, now) is { } product && product != action.Page)
        {
            var link = new Button { Content = "Publisher website  ↗", ToolTip = product.AbsoluteUri,
                FontSize = 13, Padding = new(6), HorizontalAlignment = HorizontalAlignment.Left };
            link.SetResourceReference(ForegroundProperty, "Gold");
            AutomationProperties.SetName(link, "Open publisher website at " + product.IdnHost);
            link.Click += (_, e) => { e.Handled = true; openProduct(product); };
            tools.Children.Add(link);
        }
        technical.Children.Add(tools);
        panel.Body.Children.Add(Disclosure("Technical details", technical));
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
        static StackPanel Version(string caption, string value, bool accent)
        {
            var part = new StackPanel { Margin = new(0, 0, 8, 0) };
            part.Children.Add(Label(caption, 12, "Muted"));
            part.Children.Add(Label(value, 15, accent ? "Good" : "Ink", true));
            return part;
        }
    }
}
