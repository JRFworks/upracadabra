using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

internal partial class UpdateAppCard : UserControl
{
    internal AppUpdateReview? Review { get; }

    private UpdateAppCard(AppRow row)
    {
        InitializeComponent();
        SizeChanged += (_, args) =>
        {
            if (!args.WidthChanged || args.PreviousSize.Width > 0 && (args.PreviousSize.Width < 425) == (args.NewSize.Width < 425)) return;
            bool compact = args.NewSize.Width < 425;
            Tile.BorderThickness = compact ? new(0, 1, 0, 0) : new(1);
            Tile.CornerRadius = compact ? new(0) : new(8);
            Margin = compact ? new(0) : new(0, 0, 0, 6);
            Disclosure.Padding = compact ? new(1, 9, 1, 9) : new(11, 8, 11, 8);
            Icon.VerticalAlignment = compact ? VerticalAlignment.Top : VerticalAlignment.Center;
            More.Margin = compact ? new(10, 0, 10, 10) : new(61, 0, 20, 12);
            Arrow.Margin = compact ? new(6, 0, 0, 0) : new(14, 0, 2, 0);
            Icon.Width = Icon.Height = compact ? 25 : 36;
            Icon.Margin = new(0, compact ? 2 : 0, compact ? 10 : 12, 0);
            AppTitle.FontSize = compact ? 14 : 16;
            Grid.SetColumnSpan(AppTitle, compact ? 2 : 1);
            foreach (var label in new[] { Versions, Outcome })
            {
                Grid.SetRow(label, compact ? 1 : 0);
                Grid.SetColumn(label, compact ? 0 : 1);
                Grid.SetColumnSpan(label, compact ? 2 : 1);
                label.FontSize = compact ? 13 : 14;
                label.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                label.TextAlignment = compact ? TextAlignment.Left : TextAlignment.Right;
            }
            Advice.FontSize = compact ? 12 : 13;
        };
        var release = SelectedExecutionTarget.For(row);
        Badge.DataContext = row;
        AppTitle.Text = RowPresentation.Title(row, DateTimeOffset.UtcNow);
        Installed.Text = RowPresentation.InstalledVersion(row);
        Target.Text = release?.Version ?? "Unavailable";
        Publisher.Text = string.IsNullOrWhiteSpace(row.Installed.Publisher) ? "Unknown" : row.Installed.Publisher;
        if (row.Catalog.DisplayLatest is { LocalSetupVerified: true } publisher)
        {
            Source.Text = RowDetailsFormatter.SetupName(row);
            Target.Text = publisher.Version;
        }
        else Source.Text = row.Catalog.PythonSetup is not null ? "python.org" : row.Catalog.VendorTarget is null ? "Windows Package Manager" : "Publisher";
        AutomationProperties.SetHelpText(Disclosure, "Show or hide update details");
        AutomationProperties.SetName(Technical, "Technical details for " + AppTitle.Text);
    }

    internal static UpdateAppCard OwnUpdate(AppRow row)
    {
        var card = new UpdateAppCard(row);
        card.Target.Text = row.OwnRelease!.Version;
        card.Source.Text = "GitHub Releases";
        card.Advice.Text = "Upracadabra will close when Setup is ready. Windows may ask for permission.";
        AutomationProperties.SetName(card.Disclosure, $"{card.AppTitle.Text}, {card.Installed.Text} to {card.Target.Text}. {card.Advice.Text}");
        card.Technical.Expanded += (_, _) => card.Diagnostics.Text = RowDetailsFormatter.Facts(row, DateTimeOffset.UtcNow);
        return card;
    }

    internal static UpdateAppCard PublisherSetup(AppRow row)
    {
        var card = new UpdateAppCard(row);
        card.Advice.Text = RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow);
        AutomationProperties.SetName(card.Disclosure, $"{card.AppTitle.Text}, {card.Installed.Text} to {card.Target.Text}. {card.Advice.Text}");
        card.Technical.Expanded += (_, _) => card.Diagnostics.Text = RowDetailsFormatter.Facts(row, DateTimeOffset.UtcNow);
        return card;
    }

    internal static string? BeforeUpdating(AppRow row) => row.Catalog.PythonSetup is not null
        ? "Close apps using Python 3.15. Python Setup will update this copy for all users. Windows may ask for approval more than once."
        : row.Catalog.Latest?.PackageId switch
        {
            "Google.Chrome" => "Save your work and close Chrome.",
            "Microsoft.VisualStudioCode" => "Save your files and close Visual Studio Code.",
            "Python.Python.3.14" => "Close apps using Python 3.14.",
            var id => DesktopUpgrade.Notice(id)
        };

    internal UpdateAppCard(AppUpdateReview review) : this(review.Row)
    {
        Review = review;
        Advice.Text = PythonWinGetPolicy.ReviewedPatch(review)
            ? "Close apps using Python 3.14. This update applies to all users."
            : BeforeUpdating(review.Row) ?? "";
        if (Advice.Text.Length == 0) Advice.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(review.Publisher)) Publisher.Text = review.Publisher;
        AutomationProperties.SetName(Disclosure, $"{AppTitle.Text}, {Installed.Text} to {Target.Text}. {Advice.Text}");
        Technical.Expanded += (_, _) => Diagnostics.Text = RowPresentation.ReviewDetails(review);
    }

    internal static UpdateAppCard InProgress(AppRow row)
    {
        var card = new UpdateAppCard(row);
        card.Disclosure.IsHitTestVisible = card.Disclosure.Focusable = false;
        card.Arrow.Visibility = card.Advice.Visibility = Visibility.Collapsed;
        if (SelectedExecutionTarget.For(row) is null && row.Catalog.DisplayLatest?.LocalSetupVerified != true) card.Versions.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(card.Disclosure, $"{card.AppTitle.Text}, {card.Installed.Text} to {card.Target.Text}");
        AutomationProperties.SetHelpText(card.Disclosure, "");
        return card;
    }

    internal UpdateAppCard(BatchItemOutcome item, string status, string guidance, string color, Func<string> details, bool updated)
        : this(item.ConfirmedRow ?? item.Row)
    {
        // A completed patch can change the registered product name. Keep the
        // original name in diagnostics and show the verified copy on the card.
        if (updated && item.NativeResult is { VerifiedUpdated: true, PythonCompletion: { } python }
            && item.ConfirmedRow is { } approved && approved.InstallationLabel is null
            && (approved.Catalog.PythonSetup == python.Proof && PythonSetupPolicy.IsSuccessor(python.Proof, python.Successor)
                || approved.Catalog.Latest is { } target
                    && PythonWinGetPolicy.Matches(python.Proof, approved.Installed, python.Successor, target)))
        {
            AppTitle.Text = python.Successor.Name;
            AutomationProperties.SetName(Technical, "Technical details for " + AppTitle.Text);
        }
        Versions.Visibility = Visibility.Collapsed;
        Outcome.Visibility = Visibility.Visible;
        Outcome.Text = status;
        Outcome.SetResourceReference(TextBlock.ForegroundProperty, color);
        Advice.Text = guidance;
        if (guidance.Length == 0) Advice.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(Disclosure, $"{AppTitle.Text}. {status}. {guidance}");
        Technical.Expanded += (_, _) => Diagnostics.Text = details();
        TechnicalBody.Children.Add(ModalContent.CopyButton("Copy update details", details));
    }
}
